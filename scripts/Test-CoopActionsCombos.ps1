<#
.SYNOPSIS
    Visible dual-client live Silk Combo showcase & integration test for SilkConnect.CoopActions.
.DESCRIPTION
    Launches two visible normal 1280x720 default-muted (press F7 while focused to toggle audio)
    game windows on the fixed Host and Guest slots in Tut_01 (flat open ground x=32..62, y=3.0),
    backs up and restores both saves via before-test.dat, and triggers 9 real 2-player Silk Combos
    using native hero inputs (Cast / QuickCast / movement) and SilkConnect.CoopActions v4 sync:
      1. Twin Cocoon (双生蚕茧)
      2. Twin Storm + Extend + Final Wave (双生风暴 · 千丝绞杀)
      3. Storm Corridor (风暴走廊 · 万丝穿梭)
      4. Storm Echo -> Echo Twin (残丝接续 · 回响风暴)
      5. Pierce (穿云破阵)
      6. Spiral Lance (贯天螺旋矛)
      7. Rune Surge (万象归墟)
      8. Storm Guard (风暴共御)
      9. Silk Web (天罗地网)
#>
[CmdletBinding()]
param(
    [string]$SilkConnectRepo = '',
    [string]$HostProfile = 'Host',
    [string]$GuestProfile = 'Guest',
    [ValidateRange(1024, 65535)][int]$Port = 27295,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [ValidateRange(0, 10)][int]$PauseSeconds = 2,
    [switch]$KeepOpen
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($SilkConnectRepo)) {
    $SilkConnectRepo = Join-Path $PSScriptRoot '..\..\SilkConnect'
}
$expRepo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$silkRepo = (Resolve-Path -LiteralPath $SilkConnectRepo).Path
$start = Join-Path $silkRepo 'scripts\Start-Debug.ps1'
$debug = Join-Path $silkRepo 'scripts\Invoke-DebugWarp.ps1'
. (Join-Path $silkRepo 'scripts\RoomTestSession.ps1')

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
$results = [Collections.Generic.List[string]]::new()

function Mark-Log([string]$profile) {
    $path = $manifests[$profile].liveBepInExLog
    $logOffsets[$profile] = if (Test-Path -LiteralPath $path -PathType Leaf) {
        @(Get-Content -LiteralPath $path -Encoding UTF8).Count
    } else { 0 }
}

function Wait-LogSince([string]$profile, [string]$pattern, [int]$timeoutSeconds = 20) {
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
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting in $profile (since L$offset) for '$pattern'. Log: $($manifest.liveBepInExLog)"
}

function Apply-HeroState([string]$profile, [int]$slot, [hashtable]$state) {
    $json = $state | ConvertTo-Json -Depth 12 -Compress
    $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $null = Invoke-RoomRpc $manifests[$profile] 'legacy' @{ target = '@state'; slot = $slot; payload = $b64 } 30
}

function Apply-BothStates([hashtable]$hostState, [hashtable]$guestState) {
    $hb64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($hostState | ConvertTo-Json -Depth 12 -Compress)))
    $gb64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($guestState | ConvertTo-Json -Depth 12 -Compress)))
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $manifests[$HostProfile];  Method = 'legacy'; TimeoutSeconds = 30; Params = @{ target = '@state'; slot = 1; payload = $hb64 } },
        @{ RunData = $manifests[$GuestProfile]; Method = 'legacy'; TimeoutSeconds = 30; Params = @{ target = '@state'; slot = 2; payload = $gb64 } }
    )
}

function Get-HeroX([string]$profile) {
    $q = (Invoke-RoomRpc $manifests[$profile] 'scene.query' @{} 20).data
    return [double]$q.hero.x
}

function Move-HeroToX([string]$profile, [double]$targetX, [string]$face = '') {
    $curX = Get-HeroX $profile
    $steps = [Collections.Generic.List[hashtable]]::new()
    if ($curX -gt $targetX + 0.35) {
        $steps.Add(@{ ms = 3500; keys = @('Left'); stopWhen = @{ xLte = $targetX } })
    } elseif ($curX -lt $targetX - 0.35) {
        $steps.Add(@{ ms = 3500; keys = @('Right'); stopWhen = @{ xGte = $targetX } })
    }
    if ($face -eq 'Right') {
        $steps.Add(@{ ms = 60; keys = @('Right') })
    } elseif ($face -eq 'Left') {
        $steps.Add(@{ ms = 60; keys = @('Left') })
    }
    if ($steps.Count -eq 0) { return }
    $steps.Add(@{ ms = 120; keys = @() })
    $null = Invoke-RoomRpc $manifests[$profile] 'input.route' @{ scene = 'Tut_01'; steps = $steps.ToArray() } 25
}

function Position-Pair([double]$hostX, [double]$guestX, [string]$hostFace = '', [string]$guestFace = '') {
    $hx = Get-HeroX $HostProfile
    $gx = Get-HeroX $GuestProfile
    $hSteps = [Collections.Generic.List[hashtable]]::new()
    $gSteps = [Collections.Generic.List[hashtable]]::new()

    if ($hx -gt $hostX + 0.35) { $hSteps.Add(@{ ms = 3500; keys = @('Left');  stopWhen = @{ xLte = $hostX } }) }
    elseif ($hx -lt $hostX - 0.35) { $hSteps.Add(@{ ms = 3500; keys = @('Right'); stopWhen = @{ xGte = $hostX } }) }
    if ($hostFace -in @('Left', 'Right')) { $hSteps.Add(@{ ms = 60; keys = @($hostFace) }) }

    if ($gx -gt $guestX + 0.35) { $gSteps.Add(@{ ms = 3500; keys = @('Left');  stopWhen = @{ xLte = $guestX } }) }
    elseif ($gx -lt $guestX - 0.35) { $gSteps.Add(@{ ms = 3500; keys = @('Right'); stopWhen = @{ xGte = $guestX } }) }
    if ($guestFace -in @('Left', 'Right')) { $gSteps.Add(@{ ms = 60; keys = @($guestFace) }) }

    $specs = [Collections.Generic.List[object]]::new()
    if ($hSteps.Count -gt 0) {
        $hSteps.Add(@{ ms = 100; keys = @() })
        $specs.Add(@{ RunData = $manifests[$HostProfile]; Method = 'input.route'; TimeoutSeconds = 25; Params = @{ scene = 'Tut_02'; steps = $hSteps.ToArray() } })
    }
    if ($gSteps.Count -gt 0) {
        $gSteps.Add(@{ ms = 100; keys = @() })
        $specs.Add(@{ RunData = $manifests[$GuestProfile]; Method = 'input.route'; TimeoutSeconds = 25; Params = @{ scene = 'Tut_02'; steps = $gSteps.ToArray() } })
    }
    if ($specs.Count -gt 0) { $null = Invoke-RoomRpcParallel $specs.ToArray() }
    Write-Host ("  Positions -> Host x={0:F2}, Guest x={1:F2}" -f (Get-HeroX $HostProfile), (Get-HeroX $GuestProfile))
}

function Run-PairInput([object[]]$hostSteps, [object[]]$guestSteps) {
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $manifests[$HostProfile];  Method = 'input.route'; TimeoutSeconds = 25; Params = @{ scene = 'Tut_02'; steps = $hostSteps } },
        @{ RunData = $manifests[$GuestProfile]; Method = 'input.route'; TimeoutSeconds = 25; Params = @{ scene = 'Tut_02'; steps = $guestSteps } }
    )
}

function Equip-Skills([string]$hostSkill, [string]$guestSkill, [int]$health = 7) {
    Apply-BothStates `
        @{ crest = @{ id = 'Hunter'; tools = @{ '3' = $hostSkill } };  stats = @{ health = $health; silk = 18 } } `
        @{ crest = @{ id = 'Hunter'; tools = @{ '3' = $guestSkill } }; stats = @{ health = $health; silk = 18 } }
}

function Pause-View([int]$extraMs = 0) {
    $totalMs = ($PauseSeconds * 1000) + $extraMs
    if ($totalMs -gt 0) { Start-Sleep -Milliseconds $totalMs }
}

try {
    $env:SILKCONNECT_SKIP_BUILD = '1'
    $slotConfigs = @(
        @{ Profile = $HostProfile;  SlotName = 'Host';  SaveSlot = 1; Fixture = (Join-Path $silkRepo 'artifacts\fixtures\host-default.dat') },
        @{ Profile = $GuestProfile; SlotName = 'Guest'; SaveSlot = 2; Fixture = (Join-Path $silkRepo 'artifacts\fixtures\guest-default.dat') }
    )

    foreach ($cfg in $slotConfigs) {
        $launch = & $start -Profile $cfg.Profile -RuntimeSlot $cfg.SlotName -RoomTest -DebugMod `
            -Configuration $Configuration -PrebuiltPluginSha256 $pluginSha -PrebuiltHarnessSha256 $harnessSha `
            -ExtensionPluginDll $expDll
        $launch | Out-Host
        $started.Add($cfg.Profile)
        $manifestLine = $launch | Where-Object { $_ -like 'Run manifest: *' } | Select-Object -Last 1
        if (!$manifestLine) { throw "Failed to parse run manifest for $($cfg.Profile)." }
        $manifest = Get-Content -Raw -LiteralPath $manifestLine.Substring('Run manifest: '.Length) | ConvertFrom-Json
        $manifests[$cfg.Profile] = $manifest
        $logOffsets[$cfg.Profile] = 0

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

        Wait-LogSince $cfg.Profile '\[coop-actions\] wired to SilkConnect\.Api v1' 20 | Out-Host
        & $debug -Profile $cfg.Profile -Load -Slot $cfg.SaveSlot | Out-Host
        Wait-LogSince $cfg.Profile 'event=hero\.ready .*ready=true' 25 | Out-Host

        # Pre-unlock all 6 Silk Skills, Swift Step & bindCutscenePlayed=true BEFORE warping to Tut_02
        # so the Tut_01 intro cutscene and shared-progress popups never interrupt live combos.
        $baseUnlock = @{
            abilities   = @{ 'Swift Step' = $true }
            silkSkills  = @('Silkspear', 'Thread Storm', 'Cross Stitch', 'Sharpdart', 'Rune Rage', 'Pale Nails')
            stats       = @{ masks = 7; health = 4; extraSilk = 9; silk = 18 }
            playerFlags = @{ bindCutscenePlayed = $true }
            cheats      = @{ invincible = $true }
        }
        Apply-HeroState $cfg.Profile $cfg.SaveSlot $baseUnlock
        & $debug -Profile $cfg.Profile -FromScene Tut_01 -Scene Tut_02 -Gate right1 -Slot $cfg.SaveSlot | Out-Host
        $null = Invoke-RoomRpc $manifest 'wait.until' @{ timeoutMs = 20000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 25
    }

    # Connect Host & Guest cleanly on Tut_02's open flat terrace (x = 128..145, y = 30.0)
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument "${Port}:SilkHost" | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] server\.started proto=v4' 15 | Out-Host

    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument "${Port}:SilkGuest" | Out-Host
    Wait-LogSince $HostProfile '\[room\] member .*slot=2 .*present=True' 20 | Out-Host
    Wait-LogSince $GuestProfile '\[room\] avatar .*visible=True' 20 | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True' 15 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True' 15 | Out-Host

    Write-Host "`n================ SILK COMBO LIVE SHOWCASE (Tut_02, 2x 1280x720) ================"
    Write-Host "Tip: Focus either game window and press F7 to toggle live game audio."

    # -------------------------------------------------------------------------
    # [1/9] Twin Cocoon (双生蚕茧)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [1/9] 双生蚕茧 (Twin Cocoon) ==="
    Position-Pair -hostX 136.0 -guestX 139.0 -hostFace 'Right' -guestFace 'Left'
    Apply-BothStates @{ stats = @{ health = 4; silk = 18 } } @{ stats = @{ health = 4; silk = 18 } }
    Mark-Log $HostProfile
    Run-PairInput `
        @(@{ ms = 220; keys = @('Cast') }, @{ ms = 1800; keys = @() }) `
        @(@{ ms = 220; keys = @('Cast') }, @{ ms = 1800; keys = @() })
    Wait-LogSince $HostProfile '\[coop-actions\] twin-cocoon\.live' 10 | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] twin-cocoon\.burst' 10 | Out-Host
    $results.Add('[PASS] 1/9 双生蚕茧 (Twin Cocoon)')
    Pause-View

    # -------------------------------------------------------------------------
    # [2/9] Twin Storm + Extend + Final Wave (双生风暴 · 千丝绞杀)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [2/9] 双生风暴 · 千丝绞杀 (Twin Storm + Extend + Final Wave) ==="
    Equip-Skills 'Thread Sphere' 'Thread Sphere'
    Position-Pair -hostX 136.0 -guestX 139.0 -hostFace 'Right' -guestFace 'Left'
    Mark-Log $HostProfile
    Run-PairInput `
        @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 1200; keys = @() }) `
        @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 1200; keys = @() })
    Wait-LogSince $HostProfile '\[coop-actions\] combo\.begin form=Storm .*echo=False' 10 | Out-Host
    $results.Add('[PASS] 2/9 双生风暴 · 千丝绞杀 (Twin Storm)')
    Pause-View

    # -------------------------------------------------------------------------
    # [3/9] Storm Corridor (风暴走廊 · 万丝穿梭, > 6u)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [3/9] 风暴走廊 · 万丝穿梭 (Storm Corridor, > 6u) ==="
    Equip-Skills 'Thread Sphere' 'Thread Sphere'
    Position-Pair -hostX 132.0 -guestX 141.0 -hostFace 'Right' -guestFace 'Left'
    Mark-Log $HostProfile
    Run-PairInput `
        @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 1200; keys = @() }) `
        @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 1200; keys = @() })
    Wait-LogSince $HostProfile '\[coop-actions\] combo\.begin form=Corridor .*echo=False' 10 | Out-Host
    $results.Add('[PASS] 3/9 风暴走廊 · 万丝穿梭 (Storm Corridor)')
    Pause-View

    # -------------------------------------------------------------------------
    # [4/9] Storm Echo -> Echo Twin (残丝接续 · 回响风暴)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [4/9] 残丝接续 · 回响风暴 (Storm Echo -> Echo Twin) ==="
    Equip-Skills 'Thread Sphere' 'Thread Sphere'
    Position-Pair -hostX 136.0 -guestX 139.5 -hostFace 'Right' -guestFace 'Left'
    Mark-Log $HostProfile
    # Host casts unextended Thread Storm (ends ~0.8s, leaves 0.8s Storm Echo); Guest starts at 1.05s into the Echo!
    Run-PairInput `
        @(@{ ms = 150; keys = @('QuickCast') }, @{ ms = 2100; keys = @() }) `
        @(@{ ms = 1050; keys = @() }, @{ ms = 180; keys = @('QuickCast') }, @{ ms = 1100; keys = @() })
    Wait-LogSince $HostProfile '\[coop-actions\] combo\.begin form=Storm .*echo=True' 10 | Out-Host
    $results.Add('[PASS] 4/9 残丝接续 · 回响风暴 (Storm Echo)')
    Pause-View

    # -------------------------------------------------------------------------
    # [5/9] Pierce (穿云破阵: Thread Storm + Sharpdart through storm)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [5/9] 穿云破阵 (Pierce: Thread Storm + Sharpdart) ==="
    Equip-Skills 'Thread Sphere' 'Silk Charge'
    Position-Pair -hostX 138.0 -guestX 133.0 -hostFace 'Left' -guestFace 'Right'
    Mark-Log $HostProfile
    Run-PairInput `
        @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 1300; keys = @() }) `
        @(@{ ms = 260; keys = @() }, @{ ms = 180; keys = @('QuickCast') }, @{ ms = 1300; keys = @() })
    Wait-LogSince $HostProfile '\[coop-actions\] combo\.begin form=Pierce' 10 | Out-Host
    $results.Add('[PASS] 5/9 穿云破阵 (Pierce)')
    Pause-View

    # -------------------------------------------------------------------------
    # [6/9] Spiral Lance (贯天螺旋矛: Thread Storm + Silkspear through storm)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [6/9] 贯天螺旋矛 (Spiral Lance: Thread Storm + Silkspear) ==="
    Equip-Skills 'Thread Sphere' 'Silk Spear'
    Position-Pair -hostX 138.0 -guestX 132.5 -hostFace 'Left' -guestFace 'Right'
    Mark-Log $HostProfile
    Run-PairInput `
        @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 1400; keys = @() }) `
        @(@{ ms = 260; keys = @() }, @{ ms = 180; keys = @('QuickCast') }, @{ ms = 1400; keys = @() })
    Wait-LogSince $HostProfile '\[coop-actions\] combo\.begin form=Lance' 10 | Out-Host
    $results.Add('[PASS] 6/9 贯天螺旋矛 (Spiral Lance)')
    Pause-View

    # -------------------------------------------------------------------------
    # [7/9] Rune Surge (万象归墟: Thread Storm + Rune Rage)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [7/9] 万象归墟 (Rune Surge: Thread Storm + Rune Rage) ==="
    Equip-Skills 'Thread Sphere' 'Silk Bomb'
    Position-Pair -hostX 136.0 -guestX 139.5 -hostFace 'Right' -guestFace 'Left'
    Mark-Log $HostProfile
    Run-PairInput `
        @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 2600; keys = @() }) `
        @(@{ ms = 200; keys = @() }, @{ ms = 180; keys = @('QuickCast') }, @{ ms = 2700; keys = @() })
    Wait-LogSince $HostProfile '\[coop-actions\] combo\.begin form=RuneSurge' 10 | Out-Host
    $results.Add('[PASS] 7/9 万象归墟 (Rune Surge)')
    Pause-View 1500

    # -------------------------------------------------------------------------
    # [8/9] Storm Guard (风暴共御: Thread Storm + Cross Stitch stance)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [8/9] 风暴共御 (Storm Guard: Thread Storm + Cross Stitch) ==="
    Equip-Skills 'Thread Sphere' 'Parry'
    Position-Pair -hostX 136.0 -guestX 139.5 -hostFace 'Right' -guestFace 'Left'
    Mark-Log $HostProfile
    Run-PairInput `
        @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 1300; keys = @() }) `
        @(@{ ms = 240; keys = @() }, @{ ms = 180; keys = @('QuickCast') }, @{ ms = 1300; keys = @() })
    Wait-LogSince $HostProfile '\[coop-actions\] combo\.begin form=StormGuard' 10 | Out-Host
    $results.Add('[PASS] 8/9 风暴共御 (Storm Guard)')
    Pause-View

    # -------------------------------------------------------------------------
    # [9/9] Silk Web (天罗地网: Dual Silkspear within 0.5s)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [9/9] 天罗地网 (Silk Web: Dual Silk Skills within 0.5s) ==="
    Equip-Skills 'Silk Spear' 'Silk Spear'
    Position-Pair -hostX 134.0 -guestX 140.0 -hostFace 'Right' -guestFace 'Left'
    Mark-Log $HostProfile
    Run-PairInput `
        @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 2600; keys = @() }) `
        @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 2600; keys = @() })
    Wait-LogSince $HostProfile '\[coop-actions\] combo\.begin form=Web' 10 | Out-Host
    $results.Add('[PASS] 9/9 天罗地网 (Silk Web)')
    Pause-View

    foreach ($p in @($HostProfile, $GuestProfile)) {
        $bad = @(Select-String -LiteralPath $manifests[$p].liveBepInExLog -Pattern 'SilkConnect CoopActions.*(Error|Exception)|CoopActions.*Exception')
        if ($bad.Count -gt 0) { throw "Runtime exception in $p log: $($bad[0].Line)" }
    }

    Write-Host "`n================ ALL 9 SILK COMBOS VERIFIED LIVE ================"
    foreach ($line in $results) { Write-Host $line }
    Write-Host "Build: Silksong 1.1.33502 / SilkConnect SHA256=$pluginSha / CoopActions SHA256=$expSha"

    if ($KeepOpen) {
        Write-Host "Windows left open (-KeepOpen). Press Enter to quit and restore saves..."
        [void](Read-Host)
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
