[CmdletBinding()]
param(
    [ValidateSet('Both', 'UnilateralGuest', 'UnilateralHost')][string]$Mode = 'Both',
    [string]$SilkConnectRepo = '',
    [string]$HostProfile = 'Host',
    [string]$GuestProfile = 'Guest',
    [ValidateRange(1024, 65535)][int]$Port = 27281,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($SilkConnectRepo)) {
    $SilkConnectRepo = Join-Path $PSScriptRoot '..\..\SilkConnect'
}
$expRepo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$silkRepo = (Resolve-Path -LiteralPath $SilkConnectRepo).Path
$start = Join-Path $silkRepo 'scripts\Start-Debug.ps1'
$debug = Join-Path $silkRepo 'scripts\Invoke-DebugWarp.ps1'
$expDll = Join-Path $expRepo "src\SilkConnect.CoopActions\bin\$Configuration\netstandard2.1\SilkConnect.CoopActions.dll"
if (!(Test-Path -LiteralPath $expDll -PathType Leaf)) {
    throw "Missing expansion DLL at $expDll. Run scripts/Build.ps1 first."
}

$silkDll = Join-Path $silkRepo "src\SilkConnect\bin\$Configuration\netstandard2.1\SilkConnect.dll"
$harnessDll = Join-Path $silkRepo "src\SilkConnect.TestHarness\bin\$Configuration\netstandard2.1\SilkConnect.TestHarness.dll"
$pluginSha = (Get-FileHash -LiteralPath $silkDll -Algorithm SHA256).Hash
$harnessSha = (Get-FileHash -LiteralPath $harnessDll -Algorithm SHA256).Hash

$manifests = @{}
$backups = @{}
$started = [Collections.Generic.List[string]]::new()

function Wait-Log([string]$profile, [string]$pattern, [int]$timeoutSeconds = 25) {
    $manifest = $manifests[$profile]
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSeconds)
    do {
        if (!(Get-Process -Id $manifest.pid -ErrorAction SilentlyContinue)) {
            throw "Profile $profile exited early. Log: $($manifest.liveBepInExLog)"
        }
        $found = @(Select-String -LiteralPath $manifest.liveBepInExLog -Pattern $pattern)
        if ($found.Count -ge 1) { return $found[-1].Line }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing evidence in $profile for pattern '$pattern'. Log: $($manifest.liveBepInExLog)"
}

try {
    $env:SILKCONNECT_SKIP_BUILD = '1'
    $slotConfigs = @(
        @{ Profile = $HostProfile; SlotName = 'Host'; SaveSlot = 1; Fixture = (Join-Path $silkRepo 'artifacts\fixtures\host-default.dat'); InstallExt = ($Mode -in @('Both', 'UnilateralHost')) },
        @{ Profile = $GuestProfile; SlotName = 'Guest'; SaveSlot = 2; Fixture = (Join-Path $silkRepo 'artifacts\fixtures\guest-default.dat'); InstallExt = ($Mode -in @('Both', 'UnilateralGuest')) }
    )

    foreach ($cfg in $slotConfigs) {
        $launchArgs = @{
            Profile = $cfg.Profile
            RuntimeSlot = $cfg.SlotName
            RoomTest = $true
            Configuration = $Configuration
            PrebuiltPluginSha256 = $pluginSha
            PrebuiltHarnessSha256 = $harnessSha
        }
        if ($cfg.InstallExt) { $launchArgs.ExtensionPluginDll = $expDll }

        $launch = & $start @launchArgs
        $launch | Out-Host
        $started.Add($cfg.Profile)
        $manifestLine = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
        if (!$manifestLine) { throw "Failed to parse run manifest for $($cfg.Profile)." }
        $manifest = Get-Content -Raw -LiteralPath $manifestLine.Substring('Run manifest: '.Length) | ConvertFrom-Json
        $manifests[$cfg.Profile] = $manifest

        # Snapshot original save slot under <storage>\default\user<N>.dat before loading fixture.
        $saveDir = Join-Path $manifest.storage 'default'
        $saveFile = Join-Path $saveDir ("user$($cfg.SaveSlot).dat")
        $backupFile = Join-Path (Split-Path -Parent $manifest.unityLog) 'before-test.dat'
        if (Test-Path -LiteralPath $saveFile -PathType Leaf) {
            Copy-Item -LiteralPath $saveFile -Destination $backupFile -Force
            $backups[$cfg.Profile] = @{ Save = $saveFile; Backup = $backupFile; Existed = $true }
        } else {
            $backups[$cfg.Profile] = @{ Save = $saveFile; Backup = $backupFile; Existed = $false }
        }
        if (Test-Path -LiteralPath $cfg.Fixture -PathType Leaf) {
            [void](New-Item -ItemType Directory -Path $saveDir -Force)
            Copy-Item -LiteralPath $cfg.Fixture -Destination $saveFile -Force
        }

        if ($cfg.InstallExt) {
            Wait-Log $cfg.Profile '\[coop-actions\] wired to SilkConnect\.Api v1' 20 | Out-Host
        }

        if ($Mode -eq 'Both' -and $cfg.Profile -eq $HostProfile) {
            . (Join-Path $silkRepo 'scripts\RoomTestSession.ps1')
            $null = Invoke-RoomRpc $manifest 'legacy' @{ target = '@native-ui'; argument = 'settings-open' } 20
            $deadlineUi = [DateTime]::UtcNow.AddSeconds(12)
            $openedEntry = $false
            do {
                $st = (Invoke-RoomRpc $manifest 'legacy' @{ target = '@native-ui'; argument = 'status' } 20).data
                $scr = @($st.screens | Where-Object { $_.name -eq 'SilkConnectSettingsMenuScreen' -and $_.groups[0].alpha -ge 0.99 })
                if ($scr.Count -eq 1 -and @($scr[0].selectables | Where-Object name -EQ 'ExtensionEntry_org.silkconnect.coopactions').Count -eq 1) {
                    $openedEntry = $true; break
                }
                Start-Sleep -Milliseconds 120
            } while ([DateTime]::UtcNow -lt $deadlineUi)
            if (!$openedEntry) { throw 'F8 Settings did not display ExtensionEntry_org.silkconnect.coopactions.' }

            $null = Invoke-RoomRpc $manifest 'legacy' @{ target = '@native-ui'; argument = 'select:ExtensionEntry_org.silkconnect.coopactions' } 20
            $null = Invoke-RoomRpc $manifest 'legacy' @{ target = '@native-ui'; argument = 'submit' } 20
            $deadlineExt = [DateTime]::UtcNow.AddSeconds(12)
            $extScreenOk = $false
            do {
                $st2 = (Invoke-RoomRpc $manifest 'legacy' @{ target = '@native-ui'; argument = 'status' } 20).data
                $extScr = @($st2.screens | Where-Object { $_.name -eq 'SilkConnectExtensionScreen_org.silkconnect.coopactions' -and $_.groups[0].alpha -ge 0.99 })
                if ($extScr.Count -eq 1) {
                    $attr = @($extScr[0].labels | Where-Object { $_.name -eq 'ExtensionAttributionNotice' -and $_.text -like '*JadeWithinInk/SSMP*' })
                    if ($attr.Count -eq 1) { $extScreenOk = $true; break }
                }
                Start-Sleep -Milliseconds 120
            } while ([DateTime]::UtcNow -lt $deadlineExt)
            if (!$extScreenOk) { throw 'Extension native sub-screen or permanent JadeWithinInk/SSMP attribution banner did not render.' }
            Write-Host '[CoopActionsSmoke] PASS (UI): F8 extension sub-screen & permanent JadeWithinInk/SSMP attribution banner verified.'

            $null = Invoke-RoomRpc $manifest 'legacy' @{ target = '@native-ui'; argument = 'settings-close' } 20
            Start-Sleep -Milliseconds 400
        }

        & $debug -Profile $cfg.Profile -Load -Slot $cfg.SaveSlot | Out-Host
        Wait-Log $cfg.Profile 'event=hero\.ready .*ready=true' 25 | Out-Host
    }

    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $HostProfile '\[room\] server\.visit .*slot=1' 20 | Out-Host

    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument $Port | Out-Host
    Wait-Log $HostProfile '\[room\] member .*slot=2 .*present=True' 20 | Out-Host
    Wait-Log $GuestProfile '\[room\] avatar .*visible=True' 20 | Out-Host

    if ($Mode -eq 'Both') {
        Wait-Log $HostProfile '\[coop-actions\] server\.started proto=v4' 15 | Out-Host
        Wait-Log $HostProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2' 15 | Out-Host
        Wait-Log $GuestProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2' 15 | Out-Host

        # Verify zero runtime exceptions during active Phase 1-3 ticking + scene transition reset & return.
        Start-Sleep -Seconds 2
        & $debug -Profile $GuestProfile -FromScene Tut_01 -Scene Tut_02 -Gate right1 -Slot 2 | Out-Host
        Wait-Log $HostProfile '\[room\] member .*slot=2 scene=Tut_02 present=True' 20 | Out-Host
        & $debug -Profile $GuestProfile -FromScene Tut_02 -Scene Tut_01 -Gate right1 -Slot 2 | Out-Host
        Wait-Log $HostProfile '\[room\] member .*slot=2 scene=Tut_01 present=True' 20 | Out-Host
        Start-Sleep -Seconds 1

        foreach ($p in @($HostProfile, $GuestProfile)) {
            $bad = @(Select-String -LiteralPath $manifests[$p].liveBepInExLog -Pattern 'SilkConnect CoopActions.*(Error|Exception)|CoopActions.*Exception')
            if ($bad.Count -gt 0) { throw "Runtime exception in $p CoopActions log: $($bad[0].Line)" }
        }
        Write-Host "[CoopActionsSmoke] PASS (Both): Host & Guest completed v4 handshake (readyPeers=2), active Phase 1-3 tick, and scene transition reset with zero errors."
    } elseif ($Mode -eq 'UnilateralGuest') {
        Wait-Log $GuestProfile '\[coop-actions\] client\.state state=HostMissingOrHibernating' 15 | Out-Host
        Write-Host "[CoopActionsSmoke] PASS (UnilateralGuest): Guest connected cleanly to vanilla SilkConnect Host and hibernated gracefully."
    } elseif ($Mode -eq 'UnilateralHost') {
        Wait-Log $HostProfile '\[coop-actions\] server\.started proto=v4' 15 | Out-Host
        Wait-Log $HostProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=1' 15 | Out-Host
        Write-Host "[CoopActionsSmoke] PASS (UnilateralHost): Vanilla SilkConnect Guest joined expansion Host cleanly; readyPeers=1."
    }
} finally {
    Remove-Item Env:\SILKCONNECT_SKIP_BUILD -ErrorAction SilentlyContinue
    $started.Reverse()
    foreach ($profile in $started) {
        try { & $debug -Profile $profile -Quit | Out-Host }
        catch { Write-Warning "Profile $profile failed to quit cleanly: $($_.Exception.Message)" }
    }
    Start-Sleep -Milliseconds 600
    foreach ($profile in $backups.Keys) {
        $info = $backups[$profile]
        if ($info.Existed -and (Test-Path -LiteralPath $info.Backup -PathType Leaf)) {
            Copy-Item -LiteralPath $info.Backup -Destination $info.Save -Force
            $srcHash = (Get-FileHash -LiteralPath $info.Backup -Algorithm SHA256).Hash
            $dstHash = (Get-FileHash -LiteralPath $info.Save -Algorithm SHA256).Hash
            if ($srcHash -ne $dstHash) { Write-Warning "Save restore hash mismatch for $profile." }
        }
    }
}
