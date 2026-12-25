<#
.SYNOPSIS
    Visible 3-client concurrent, mixed-install, and disconnect/reconnect smoke test for SilkConnect.CoopActions.
.DESCRIPTION
    Launches three visible normal 1280x720 default-muted (F7 audio toggle) game windows on the fixed
    Host, Guest, and ThirdClient slots, backs up and restores all three isolated saves via before-test.dat,
    and verifies:
    - AllThree: F8 extension sub-page + permanent JadeWithinInk/SSMP banner on SilkConnect 0.2.5+,
      3-way v4 handshake (readyPeers=3 ack=True on all 3 clients), same-scene & cross-scene isolation
      (Guest Tut_01 -> Tut_02 -> Tut_01 while Host & ThirdClient stay in Tut_01), and live ThirdClient
      Leave -> readyPeers=2 -> Rejoin -> readyPeers=3 ack=True recovery with zero exceptions.
    - MixedVanillaThird: Host (v4) + Guest (v4) + vanilla SilkConnect 0.2.5 ThirdClient (no expansion DLL).
      Verifies all 3 connect cleanly with zero InvalidAddons, all avatars visible, and Host & Guest stay
      strictly at readyPeers=2 ack=True while vanilla ThirdClient plays unaffected.
#>
[CmdletBinding()]
param(
    [ValidateSet('AllThree', 'MixedVanillaThird')][string]$Mode = 'AllThree',
    [string]$SilkConnectRepo = '',
    [string]$HostProfile = 'Host',
    [string]$GuestProfile = 'Guest',
    [string]$ThirdProfile = 'ThirdClient',
    [ValidateRange(1024, 65535)][int]$Port = 27291,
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
$expSha = (Get-FileHash -LiteralPath $expDll -Algorithm SHA256).Hash

$manifests = @{}
$logOffsets = @{}
$backups = @{}
$started = [Collections.Generic.List[string]]::new()

function Mark-Log([string]$profile) {
    $path = $manifests[$profile].liveBepInExLog
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        $logOffsets[$profile] = @(Get-Content -LiteralPath $path -Encoding UTF8).Count
    } else {
        $logOffsets[$profile] = 0
    }
}

function Wait-LogSince([string]$profile, [string]$pattern, [int]$timeoutSeconds = 25) {
    $manifest = $manifests[$profile]
    $offset = if ($logOffsets.ContainsKey($profile)) { [int]$logOffsets[$profile] } else { 0 }
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSeconds)
    do {
        if (!(Get-Process -Id $manifest.pid -ErrorAction SilentlyContinue)) {
            throw "Profile $profile exited early. Log: $($manifest.liveBepInExLog)"
        }
        if (Test-Path -LiteralPath $manifest.liveBepInExLog -PathType Leaf) {
            $lines = @(Get-Content -LiteralPath $manifest.liveBepInExLog -Encoding UTF8)
            for ($i = $offset; $i -lt $lines.Count; $i++) {
                if ($lines[$i] -match $pattern) {
                    return "[$profile L$($i + 1)] $($lines[$i])"
                }
            }
        }
        Start-Sleep -Milliseconds 180
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing evidence in $profile (since line $offset) for pattern '$pattern'. Log: $($manifest.liveBepInExLog)"
}

try {
    $env:SILKCONNECT_SKIP_BUILD = '1'
    $slotConfigs = @(
        @{ Profile = $HostProfile;  SlotName = 'Host';        SaveSlot = 1; Fixture = (Join-Path $silkRepo 'artifacts\fixtures\host-default.dat');  InstallExt = $true },
        @{ Profile = $GuestProfile; SlotName = 'Guest';       SaveSlot = 2; Fixture = (Join-Path $silkRepo 'artifacts\fixtures\guest-default.dat'); InstallExt = $true },
        @{ Profile = $ThirdProfile; SlotName = 'ThirdClient'; SaveSlot = 3; Fixture = (Join-Path $silkRepo 'artifacts\fixtures\guest-default.dat'); InstallExt = ($Mode -eq 'AllThree') }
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
        $logOffsets[$cfg.Profile] = 0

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
            Wait-LogSince $cfg.Profile '\[coop-actions\] loaded v0\.1\.0 proto=v4 silkConnect=0\.2\.5 game=1\.1\.33502' 20 | Out-Host
            Wait-LogSince $cfg.Profile '\[coop-actions\] wired to SilkConnect\.Api v1' 20 | Out-Host
        }

        if ($Mode -eq 'AllThree' -and $cfg.Profile -eq $HostProfile) {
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
            if (!$openedEntry) { throw 'F8 Settings did not display ExtensionEntry_org.silkconnect.coopactions on SilkConnect 0.2.5.' }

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
            if (!$extScreenOk) { throw 'Extension sub-screen or permanent JadeWithinInk/SSMP attribution banner did not render on SilkConnect 0.2.5.' }
            Write-Host '[CoopActions3P] PASS (UI): F8 extension sub-screen & permanent JadeWithinInk/SSMP banner verified on SilkConnect 0.2.5.'

            $null = Invoke-RoomRpc $manifest 'legacy' @{ target = '@native-ui'; argument = 'settings-close' } 20
            Start-Sleep -Milliseconds 400
        }

        & $debug -Profile $cfg.Profile -Load -Slot $cfg.SaveSlot | Out-Host
        Wait-LogSince $cfg.Profile 'event=hero\.ready .*ready=true' 25 | Out-Host
    }

    # Start room on Host, then join Host, Guest, and ThirdClient with distinct usernames.
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument "${Port}:SilkHost" | Out-Host
    Wait-LogSince $HostProfile '\[room\] server\.visit .*slot=1' 20 | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] server\.started proto=v4' 15 | Out-Host

    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument "${Port}:SilkGuest1" | Out-Host
    Wait-LogSince $HostProfile '\[room\] member .*slot=2 .*present=True' 20 | Out-Host
    Wait-LogSince $GuestProfile '\[room\] avatar .*visible=True' 20 | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True' 15 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True' 15 | Out-Host

    & $debug -Profile $ThirdProfile -RoomAction Join -RoomArgument "${Port}:SilkGuest2" | Out-Host
    Wait-LogSince $HostProfile '\[room\] member .*slot=3 .*present=True' 20 | Out-Host
    Wait-LogSince $ThirdProfile '\[room\] avatar .*visible=True' 20 | Out-Host

    if ($Mode -eq 'AllThree') {
        Wait-LogSince $HostProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=3 ack=True' 15 | Out-Host
        Wait-LogSince $GuestProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=3 ack=True' 15 | Out-Host
        Wait-LogSince $ThirdProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=3 ack=True' 15 | Out-Host
        Write-Host '[CoopActions3P] PASS (3-Way Handshake): All 3 clients active with proto=v4 readyPeers=3 ack=True.'

        # Cross-scene isolation: Guest visits Tut_02 and returns while Host & ThirdClient remain in Tut_01.
        Mark-Log $HostProfile
        & $debug -Profile $GuestProfile -FromScene Tut_01 -Scene Tut_02 -Gate right1 -Slot 2 | Out-Host
        Wait-LogSince $HostProfile '\[room\] member .*slot=2 scene=Tut_02 present=True' 20 | Out-Host
        Mark-Log $HostProfile
        & $debug -Profile $GuestProfile -FromScene Tut_02 -Scene Tut_01 -Gate right1 -Slot 2 | Out-Host
        Wait-LogSince $HostProfile '\[room\] member .*slot=2 scene=Tut_01 present=True' 20 | Out-Host
        Write-Host '[CoopActions3P] PASS (3P Scene Split): Guest Tut_01 -> Tut_02 -> Tut_01 transition isolated cleanly.'

        # Live disconnect & reconnect recovery on ThirdClient.
        Mark-Log $HostProfile
        Mark-Log $GuestProfile
        Mark-Log $ThirdProfile
        & $debug -Profile $ThirdProfile -RoomAction Leave | Out-Host
        Wait-LogSince $ThirdProfile '\[coop-actions\] client\.disconnected' 15 | Out-Host
        Wait-LogSince $HostProfile '\[coop-actions\] server\.peerLeft .*readyPeers=2' 15 | Out-Host
        Wait-LogSince $HostProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True' 15 | Out-Host
        Wait-LogSince $GuestProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True' 15 | Out-Host

        Mark-Log $HostProfile
        Mark-Log $GuestProfile
        Mark-Log $ThirdProfile
        & $debug -Profile $ThirdProfile -RoomAction Join -RoomArgument "${Port}:SilkGuest2" | Out-Host
        Wait-LogSince $HostProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=3 ack=True' 20 | Out-Host
        Wait-LogSince $GuestProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=3 ack=True' 20 | Out-Host
        Wait-LogSince $ThirdProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=3 ack=True' 20 | Out-Host
        Write-Host '[CoopActions3P] PASS (Reconnect): ThirdClient Leave -> readyPeers=2 -> Rejoin -> readyPeers=3 ack=True verified.'
    } else {
        # MixedVanillaThird: wait 2.5s and verify vanilla ThirdClient stays connected with zero InvalidAddons,
        # while Host & Guest remain strictly at readyPeers=2 (never erroneously counting vanilla ThirdClient).
        Start-Sleep -Seconds 3
        $hostPeer3 = @(Select-String -LiteralPath $manifests[$HostProfile].liveBepInExLog -Pattern 'readyPeers=3')
        if ($hostPeer3.Count -gt 0) {
            throw "Mixed room erroneously promoted vanilla ThirdClient into readyPeers=3: $($hostPeer3[0].Line)"
        }
        $thirdInvalid = @(Select-String -LiteralPath $manifests[$ThirdProfile].liveBepInExLog -Pattern 'InvalidAddons|Disconnect')
        if ($thirdInvalid.Count -gt 0) {
            throw "Vanilla ThirdClient suffered addon rejection or disconnect: $($thirdInvalid[0].Line)"
        }
        Write-Host '[CoopActions3P] PASS (MixedVanillaThird): Vanilla SilkConnect 0.2.5 ThirdClient coexisted cleanly with Host & Guest (readyPeers=2, zero InvalidAddons).'
    }

    foreach ($p in @($HostProfile, $GuestProfile, $ThirdProfile)) {
        $bad = @(Select-String -LiteralPath $manifests[$p].liveBepInExLog -Pattern 'SilkConnect CoopActions.*(Error|Exception)|CoopActions.*Exception|InvalidAddons')
        if ($bad.Count -gt 0) { throw "Runtime exception or InvalidAddons in $p log: $($bad[0].Line)" }
    }
    Write-Host "[CoopActions3P] PASS ($Mode): Silksong 1.1.33502 / SilkConnect 0.2.5 / CoopActions SHA256=$expSha verified with zero anomalies."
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
        } elseif (!$info.Existed -and (Test-Path -LiteralPath $info.Save -PathType Leaf)) {
            Remove-Item -LiteralPath $info.Save -Force -ErrorAction SilentlyContinue
        }
    }
}
