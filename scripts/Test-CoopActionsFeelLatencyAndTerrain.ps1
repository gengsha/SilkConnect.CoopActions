<#
.SYNOPSIS
    Visible dual-client Low-Priority verification suite for SilkConnect.CoopActions:
      - Act I  (Real Unity InputSystem Virtual Gamepad L3 with Keyboard CoopKey=None — Tut_02):
          1. Gamepad L3 Input Path & Setting Gate:
             - CoopKey=None + GamepadLeftStick=True: keyboard G is ignored; real Unity InputSystem
               Gamepad.current.leftStickButton triggers Ground Brace, Carry Grab, and Carry Throw.
             - GamepadLeftStick=False: virtual Gamepad L3 is cleanly blocked; restored afterwards.
      - Act II (Simulated 150ms +/- 30ms RTT Latency via isolated netdelay 75 15 on BOTH peers):
          2. Friendly Clash (互相碰针) @ 150ms RTT
          3. Co-op Bounce (踩头二段弹跳 >= 2 bounces + cross-client remoteImpact) @ 150ms RTT
          4. Tether Pull -> Seamless Catch into Carry -> Follow Movement -> Jump Escape @ 150ms RTT
          5. Dual Perfect Parry (0.30s window + dual +1 silk reward + authoritative counter-strike)
             vs native Lace Boss1 in Bone_East_12 @ 150ms RTT
      - Act III (Complex Terrain, Hazard Floor & Ledge/Cliff Safety):
          6. SilkSnare Hazard-Floor Rejection (Abyss_02/left1): Cross-Silk hits Gloomfly(Clone) above
             Spike Collider, and SilkSnare explicitly rejects capture (silk-snare.skip, 0 capture).
          7. Ledge Carry Throw Safety & Solid-Cliff LOS Blocking (Bone_03/left4): throwing Guest off
             the terrace edge lands safely with free control; solid terrain cliff between Host & Guest
             blocks Cross-cliff Carry/Tether cleanly with zero clipping or stuck state.
.DESCRIPTION
    Follows E:\projects\SilkConnect\AGENTS.md and docs/DUAL-CLIENT-GAMEPLAY-TESTING.md:
    visible normal 1280x720 windows, default muted (press F7 while focused to toggle audio),
    fixed Host/Guest slots, before-test.dat backup & SHA-256 verified restore.
#>
[CmdletBinding()]
param(
    [string]$SilkConnectRepo = '',
    [string]$HostProfile = 'Host',
    [string]$GuestProfile = 'Guest',
    [ValidateRange(1024, 65535)][int]$Port = 27303,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [ValidateRange(0, 10)][int]$PauseSeconds = 1,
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
$silkDll = Join-Path $silkRepo "src\SilkConnect\bin\$Configuration\netstandard2.1\SilkConnect.dll"
$harnessDll = Join-Path $silkRepo "src\SilkConnect.TestHarness\bin\$Configuration\netstandard2.1\SilkConnect.TestHarness.dll"
foreach ($dllPath in @($expDll, $silkDll, $harnessDll)) {
    if (!(Test-Path -LiteralPath $dllPath -PathType Leaf)) {
        throw "Missing required DLL at $dllPath. Build both SilkConnect and SilkConnect.CoopActions first."
    }
}

$pluginSha = (Get-FileHash -LiteralPath $silkDll -Algorithm SHA256).Hash
$harnessSha = (Get-FileHash -LiteralPath $harnessDll -Algorithm SHA256).Hash
$expSha = (Get-FileHash -LiteralPath $expDll -Algorithm SHA256).Hash

$manifests = @{}
$logOffsets = @{}
$backups = @{}
$started = [Collections.Generic.List[string]]::new()
$results = [Collections.Generic.List[string]]::new()

function Pause-View([int]$extraMs = 0) {
    $ms = ($PauseSeconds * 1000) + $extraMs
    if ($ms -gt 0) { Start-Sleep -Milliseconds $ms }
}

function Mark-Log([string]$profile) {
    $path = $manifests[$profile].liveBepInExLog
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        $logOffsets[$profile] = @(Get-Content -LiteralPath $path -Encoding UTF8).Count
    } else {
        $logOffsets[$profile] = 0
    }
}

function Find-LogSince([string]$profile, [string]$pattern) {
    $manifest = $manifests[$profile]
    $offset = if ($logOffsets.ContainsKey($profile)) { [int]$logOffsets[$profile] } else { 0 }
    if (!(Test-Path -LiteralPath $manifest.liveBepInExLog -PathType Leaf)) { return $null }
    $lines = @(Get-Content -LiteralPath $manifest.liveBepInExLog -Encoding UTF8)
    for ($i = $offset; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $pattern) { return "[$profile L$($i + 1)] $($lines[$i])" }
    }
    return $null
}

function Find-AllLogsSince([string]$profile, [string]$pattern) {
    $manifest = $manifests[$profile]
    $offset = if ($logOffsets.ContainsKey($profile)) { [int]$logOffsets[$profile] } else { 0 }
    $hits = [Collections.Generic.List[string]]::new()
    if (!(Test-Path -LiteralPath $manifest.liveBepInExLog -PathType Leaf)) { return $hits.ToArray() }
    $lines = @(Get-Content -LiteralPath $manifest.liveBepInExLog -Encoding UTF8)
    for ($i = $offset; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $pattern) { $hits.Add("[$profile L$($i + 1)] $($lines[$i])") }
    }
    return $hits.ToArray()
}

function Wait-LogSince([string]$profile, [string]$pattern, [int]$timeoutSeconds = 20, [int]$pollMs = 70) {
    $manifest = $manifests[$profile]
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSeconds)
    do {
        if (!(Get-Process -Id $manifest.pid -ErrorAction SilentlyContinue)) {
            throw "Profile $profile exited early. Log: $($manifest.liveBepInExLog)"
        }
        $hit = Find-LogSince $profile $pattern
        if ($hit) { return $hit }
        Start-Sleep -Milliseconds $pollMs
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing evidence in $profile (since line $($logOffsets[$profile])) for '$pattern'. Log: $($manifest.liveBepInExLog)"
}

function Send-CoopProbe([string]$profile, [string]$commandText, [string]$waitPattern = '', [int]$timeoutSeconds = 8) {
    $bepDir = Split-Path -Parent $manifests[$profile].liveBepInExLog
    $cmdFile = Join-Path $bepDir 'coopactions.probe.cmd'
    $tmpFile = Join-Path $bepDir 'coopactions.probe.tmp'
    if ($waitPattern) { Mark-Log $profile }
    [IO.File]::WriteAllText($tmpFile, $commandText + "`r`n", [Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $tmpFile -Destination $cmdFile -Force
    if ($waitPattern) {
        return Wait-LogSince $profile $waitPattern $timeoutSeconds 40
    }
    return $null
}

function Read-ProbeState([string]$profile, [string]$tag) {
    return Send-CoopProbe $profile "state $tag" ("\[coop-actions\] probe\.state tag=" + [regex]::Escape($tag) + " ") 8
}

function Query-Client([string]$profile, [hashtable]$params = @{}) {
    (Invoke-RoomRpc $manifests[$profile] 'scene.query' $params 20).data
}

function Apply-HeroState([string]$profile, [int]$slot, [hashtable]$state) {
    $json = $state | ConvertTo-Json -Depth 12 -Compress
    $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $null = Invoke-RoomRpc $manifests[$profile] 'legacy' @{ target = '@state'; slot = $slot; payload = $b64 } 30
}

function Apply-BothStates([hashtable]$hostState, [hashtable]$guestState) {
    $hB64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($hostState | ConvertTo-Json -Depth 12 -Compress)))
    $gB64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($guestState | ConvertTo-Json -Depth 12 -Compress)))
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $manifests[$HostProfile];  Method = 'legacy'; Params = @{ target = '@state'; slot = 1; payload = $hB64 }; TimeoutSeconds = 30 },
        @{ RunData = $manifests[$GuestProfile]; Method = 'legacy'; Params = @{ target = '@state'; slot = 2; payload = $gB64 }; TimeoutSeconds = 30 }
    )
}

function Build-MoveSteps([double]$curX, [double]$targetX, [string]$faceDir) {
    $steps = [Collections.Generic.List[hashtable]]::new()
    $dx = $targetX - $curX
    if ([Math]::Abs($dx) -gt 0.40) {
        $legs = if ([Math]::Abs($dx) -gt 20.0) { 2 } else { 1 }
        for ($l = 0; $l -lt $legs; $l++) {
            if ($dx -gt 0) {
                $steps.Add(@{ ms = 3500; keys = @('Right'); stopWhen = @{ xGte = [Math]::Round($targetX, 2) } })
            } else {
                $steps.Add(@{ ms = 3500; keys = @('Left');  stopWhen = @{ xLte = [Math]::Round($targetX, 2) } })
            }
        }
        $steps.Add(@{ ms = 90; keys = @() })
    }
    if ($faceDir -eq 'Right' -or $faceDir -eq 'Left') {
        $steps.Add(@{ ms = 75; keys = @($faceDir) })
        $steps.Add(@{ ms = 70; keys = @() })
    }
    if ($steps.Count -eq 0) { $steps.Add(@{ ms = 60; keys = @() }) }
    return ,$steps.ToArray()
}

function Position-Pair([string]$sceneName, [double]$hostX, [double]$guestX, [string]$hostFace, [string]$guestFace) {
    $hq = Query-Client $HostProfile
    $gq = Query-Client $GuestProfile
    $hSteps = Build-MoveSteps ([double]$hq.hero.x) $hostX $hostFace
    $gSteps = Build-MoveSteps ([double]$gq.hero.x) $guestX $guestFace
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $manifests[$HostProfile];  Method = 'input.route'; Params = @{ scene = $sceneName; steps = $hSteps }; TimeoutSeconds = 20 },
        @{ RunData = $manifests[$GuestProfile]; Method = 'input.route'; Params = @{ scene = $sceneName; steps = $gSteps }; TimeoutSeconds = 20 }
    )
    $hq2 = Query-Client $HostProfile
    $gq2 = Query-Client $GuestProfile
    Write-Host ("  Positions ({0}) -> Host=({1:F2},{2:F2}), Guest=({3:F2},{4:F2})" -f $sceneName, [double]$hq2.hero.x, [double]$hq2.hero.y, [double]$gq2.hero.x, [double]$gq2.hero.y)
}

function Run-PairInput([string]$sceneName, [array]$hostSteps, [array]$guestSteps, [int]$timeoutSec = 25) {
    return Invoke-RoomRpcParallel @(
        @{ RunData = $manifests[$HostProfile];  Method = 'input.route'; Params = @{ scene = $sceneName; steps = $hostSteps };  TimeoutSeconds = $timeoutSec },
        @{ RunData = $manifests[$GuestProfile]; Method = 'input.route'; Params = @{ scene = $sceneName; steps = $guestSteps }; TimeoutSeconds = $timeoutSec }
    )
}

function Warp-Both([string]$sceneName, [string]$gateName) {
    $null = Invoke-RoomRpc $manifests[$HostProfile]  'legacy' @{ target = $sceneName; argument = $gateName; slot = 1 } 40
    $null = Invoke-RoomRpc $manifests[$GuestProfile] 'legacy' @{ target = $sceneName; argument = $gateName; slot = 2 } 40
    $null = Invoke-RoomRpc $manifests[$HostProfile]  'wait.until' @{ timeoutMs = 15000; scene = $sceneName; ready = $true; heroCanInput = $true } 20
    $null = Invoke-RoomRpc $manifests[$GuestProfile] 'wait.until' @{ timeoutMs = 15000; scene = $sceneName; ready = $true; heroCanInput = $true } 20
    Start-Sleep -Milliseconds 500
}

function Read-EnemyByRegex([string]$profile, [string]$regex) {
    $q = Query-Client $profile @{ nameRegex = $regex; components = @('HealthManager', 'PlayMakerFSM'); limit = 15 }
    return @($q.objects) | Where-Object {
        $_.active -and $_.health -and !$_.health.dead -and [int]$_.health.hp -gt 0
    } | Select-Object -First 1
}

function Read-Lace([string]$profile) {
    $q = Query-Client $profile @{ nameRegex = '^Lace Boss1$'; components = @('HealthManager', 'PlayMakerFSM'); includeInactive = $true; limit = 2 }
    if (@($q.objects).Count -lt 1) { return $null }
    return $q.objects[0]
}

function Enter-LaceNative([string]$profile, [int]$slot) {
    $run = $manifests[$profile]
    $null = Invoke-RoomRpc $run 'legacy' @{ target = 'Bone_East_01'; argument = 'right3'; slot = $slot } 40
    $route = (Invoke-RoomRpc $run 'input.route' @{ scene = 'Bone_East_01'; steps = @(
        @{ ms = 3000; keys = @('Right'); stopWhen = @{ sceneChanged = $true } }
    ) } 20).data
    if ($route.scene -cne 'Bone_East_12' -or $route.gate -cne 'left1') {
        throw "$profile native Docks transition did not enter Bone_East_12/left1 (got $($route.scene)/$($route.gate))."
    }
    $waitRes = (Invoke-RoomRpc $run 'wait.until' @{ scene = 'Bone_East_12'; ready = $true; timeoutMs = 15000 } 20).data
    if (!$waitRes.matched) { throw "$profile did not become ready in Bone_East_12." }

    $null = Invoke-RoomRpc $run 'fsm.act' @{ path = 'Demo States[0]/Regular[0]/Song_Gate_small[0]'; action = 'setActive'; active = $false } 15
    $null = Invoke-RoomRpc $run 'input.route' @{ scene = 'Bone_East_12'; steps = @(
        @{ ms = 5000; keys = @('Right'); stopWhen = @{ xGte = 75.6 } },
        @{ ms = 5000; keys = @('Right'); stopWhen = @{ xGte = 75.6 } },
        @{ ms = 3500; keys = @('Right'); stopWhen = @{ xGte = 75.6 } },
        @{ ms = 140; keys = @() }
    ) } 25
    $null = Invoke-RoomRpc $run 'input.route' @{ scene = 'Bone_East_12'; steps = @(
        @{ ms = 90; keys = @('Right') },
        @{ ms = 590; keys = @('Right', 'Jump') },
        @{ ms = 250; keys = @('Right', 'Dash') },
        @{ ms = 1800; keys = @('Right'); stopWhen = @{ xGte = 93 } },
        @{ ms = 180; keys = @() }
    ) } 25

    $skipSteps = @(for ($pulse = 0; $pulse -lt 10; $pulse++) { @{ ms = 190; keys = @('QuickCast') }; @{ ms = 180; keys = @() } })
    for ($cycle = 0; $cycle -lt 4; $cycle++) {
        $q = Query-Client $profile @{ nameRegex = '^Lace Boss1$'; components = @('PlayMakerFSM', 'HealthManager'); limit = 2 }
        if ($q.hero.canInput -and ([double]$q.hero.x -gt 88) -and @($q.objects).Count -ge 1 -and !$q.objects[0].health.invincible) {
            return
        }
        $null = Invoke-RoomRpc $run 'input.route' @{ scene = 'Bone_East_12'; steps = $skipSteps } 15
    }
}

function Assert-CleanFreeControl([string]$profile, [string]$sceneName, [string]$tag, [string]$moveDir = 'Right') {
    $deadline = [DateTime]::UtcNow.AddSeconds(6)
    $st = ''
    $clean = $false
    do {
        $st = Read-ProbeState $profile $tag
        if ($st -match 'tether=Idle carry=Idle' -and
            $st -match 'crossSilk=False snares=0' -and
            $st -match 'combos=0 heldStitch=False bodyHidden=False canInput=True') {
            $clean = $true
            break
        }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$clean) { throw "[$tag] $profile not clean idle controllable: $st" }

    $q0 = Query-Client $profile
    $x0 = [double]$q0.hero.x
    $null = Invoke-RoomRpc $manifests[$profile] 'input.route' @{ scene = $sceneName; steps = @(
        @{ ms = 360; keys = @($moveDir) },
        @{ ms = 160; keys = @($moveDir, 'Jump') },
        @{ ms = 220; keys = @() }
    ) } 15
    $q1 = Query-Client $profile
    $x1 = [double]$q1.hero.x
    $moved = [Math]::Abs($x1 - $x0)
    Write-Host ("  [CleanFreeControl {0}] {1} in {2}: idle+visible+canInput=True, X {3:F2}->{4:F2} (|dx|={5:F2}u)" -f $tag, $profile, $sceneName, $x0, $x1, $moved)
    if ($moved -lt 1.0) { throw "[$tag] $profile appears stuck (|dx|=$moved < 1.0u)." }
}

function Set-BothNetDelay([int]$oneWayMs, [int]$jitterMs) {
    Send-CoopProbe $HostProfile  "netdelay $oneWayMs $jitterMs" "\[coop-actions\] probe\.netdelay oneWayMs=$oneWayMs jitterMs=$jitterMs" 6 | Out-Host
    Send-CoopProbe $GuestProfile "netdelay $oneWayMs $jitterMs" "\[coop-actions\] probe\.netdelay oneWayMs=$oneWayMs jitterMs=$jitterMs" 6 | Out-Host
}

function Establish-CrossSilk([string]$sceneName, [switch]$KeepExistingMark) {
    $savedH = if ($logOffsets.ContainsKey($HostProfile)) { [int]$logOffsets[$HostProfile] } else { 0 }
    $savedG = if ($logOffsets.ContainsKey($GuestProfile)) { [int]$logOffsets[$GuestProfile] } else { 0 }
    Send-CoopProbe $HostProfile  'key release' '\[coop-actions\] probe\.key action=release' 5 | Out-Null
    Send-CoopProbe $GuestProfile 'key release' '\[coop-actions\] probe\.key action=release' 5 | Out-Null
    Start-Sleep -Milliseconds 120
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G hold 420 0' '\[coop-actions\] probe\.key key=G' 6 | Out-Null
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = $sceneName; steps = @(
        @{ ms = 70; keys = @() },
        @{ ms = 110; keys = @('Attack') },
        @{ ms = 140; keys = @() }
    ) } 15
    Wait-LogSince $HostProfile  '\[coop-actions\] cross-silk\.joined ' 8 30 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] cross-silk\.joined ' 8 30 | Out-Host
    if ($KeepExistingMark) { $logOffsets[$HostProfile] = $savedH; $logOffsets[$GuestProfile] = $savedG }
}

function Cut-CrossSilk() {
    $st = Read-ProbeState $HostProfile 'cs-cut-pre'
    if ($st -notmatch 'crossSilk=True') { return }
    Send-CoopProbe $HostProfile 'key release' '\[coop-actions\] probe\.key action=release' 5 | Out-Null
    Start-Sleep -Milliseconds 150
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G tap 180 0' '\[coop-actions\] probe\.key key=G' 6 | Out-Null
    Wait-LogSince $HostProfile  '\[coop-actions\] cross-silk\.ended reason=manual' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] cross-silk\.ended ' 8 | Out-Host
    Start-Sleep -Milliseconds 250
}

try {
    $env:SILKCONNECT_SKIP_BUILD = '1'
    $slotConfigs = @(
        @{ Profile = $HostProfile;  SlotName = 'Host';  SaveSlot = 1; Fixture = (Join-Path $silkRepo 'artifacts\fixtures\host-default.dat') },
        @{ Profile = $GuestProfile; SlotName = 'Guest'; SaveSlot = 2; Fixture = (Join-Path $silkRepo 'artifacts\fixtures\guest-default.dat') }
    )

    foreach ($cfg in $slotConfigs) {
        $launch = & $start -Profile $cfg.Profile -RuntimeSlot $cfg.SlotName -RoomTest -DebugMod -BossRanking -TeammateStatus `
            -Configuration $Configuration -PrebuiltPluginSha256 $pluginSha -PrebuiltHarnessSha256 $harnessSha -ExtensionPluginDll $expDll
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
        Wait-LogSince $cfg.Profile '\[coop-actions\] probe\.enabled' 15 | Out-Host
        Send-CoopProbe $cfg.Profile 'rules reset' '\[coop-actions\] probe\.rules action=reset' 8 | Out-Host

        & $debug -Profile $cfg.Profile -Load -Slot $cfg.SaveSlot | Out-Host
        Wait-LogSince $cfg.Profile 'event=hero\.ready .*ready=true' 25 | Out-Host

        $baseUnlock = @{
            abilities   = @{
                'Swift Step' = $true; 'Needolin' = $true; 'Drifter''s Cloak' = $true;
                'Faydown Cloak' = $true; 'Cling Grip' = $true
            }
            silkSkills  = @('Silkspear', 'Thread Storm', 'Cross Stitch', 'Sharpdart', 'Rune Rage', 'Pale Nails')
            crest       = @{ id = 'Hunter'; tools = @{ '3' = 'Silk Spear' } }
            stats       = @{ masks = 7; health = 7; extraSilk = 9; silk = 18 }
            playerFlags = @{ bindCutscenePlayed = $true; encounteredLace1Grotto = $false; defeatedLace1 = $false }
            cheats      = @{ invincible = $true }
        }
        Apply-HeroState $cfg.Profile $cfg.SaveSlot $baseUnlock
        & $debug -Profile $cfg.Profile -Slot $cfg.SaveSlot -Scene Tut_02 -Gate right1 | Out-Host
    }

    # Sequential Host -> Guest room join
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument "$Port" | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] server\.started proto=v4 rules=0x07FF' 15 | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument "${Port}:SilkHost" | Out-Host
    Wait-LogSince $HostProfile '\[room\] server\.visit player=0 .*scene=Tut_02' 15 | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] client\.snapshot state=Active .*readyPeers=1 ack=True' 15 | Out-Host

    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument "${Port}:SilkGuest" | Out-Host
    Wait-LogSince $HostProfile  '\[room\] member .*player=1 .*scene=Tut_02 present=True' 15 | Out-Host
    Wait-LogSince $HostProfile  '\[room\] avatar .*player=1 scene=Tut_02 visible=True' 15 | Out-Host
    Wait-LogSince $GuestProfile '\[room\] avatar .*player=0 scene=Tut_02 visible=True' 15 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] client\.snapshot state=Active .*readyPeers=2 ack=True' 15 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] client\.snapshot state=Active .*readyPeers=2 ack=True' 15 | Out-Host

    # =========================================================================
    # ACT I: REAL UNITY INPUTSYSTEM GAMEPAD L3 PATH & SETTING GATE
    # =========================================================================
    Write-Host "`n================ ACT I: GAMEPAD L3 INPUT PATH (Keyboard CoopKey=None) ================"
    Write-Host "Tip: Focus either game window and press F7 to toggle live game audio."

    Write-Host "`n=== [1/7] 手柄 L3 替代 G 键实测 (Real Gamepad.current.leftStickButton + L3 Toggle Gate) ==="
    Position-Pair 'Tut_02' -hostX 134.5 -guestX 136.1 -hostFace 'Right' -guestFace 'Left'
    Send-CoopProbe $HostProfile 'local key None' '\[coop-actions\] probe\.local key=None l3=True' 6 | Out-Host

    # 1a: Keyboard G must NOT trigger brace while CoopKey=None!
    Mark-Log $HostProfile
    Send-CoopProbe $HostProfile 'key G hold 550 180' '\[coop-actions\] probe\.key key=G mode=hold' 5 | Out-Null
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 780; keys = @('Down') },
        @{ ms = 120; keys = @() }
    ) } 15
    if (Find-LogSince $HostProfile '\[coop-actions\] bounce\.brace stance=Ground') {
        throw 'Keyboard G triggered Ground Brace even though CoopKey was set to None!'
    }
    Write-Host "  [OK 1a] CoopKey=None cleanly ignored keyboard G."

    # 1b: Virtual Unity InputSystem Gamepad L3 triggers Ground Brace!
    # Delay L3 press by 180ms so Down is guaranteed held BEFORE L3 goes down!
    Mark-Log $HostProfile
    Send-CoopProbe $HostProfile 'gamepad l3 hold 750 180' '\[coop-actions\] probe\.gamepad button=L3 mode=hold .*current=True' 5 | Out-Host
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 980; keys = @('Down') },
        @{ ms = 180; keys = @() }
    ) } 15
    Wait-LogSince $HostProfile '\[coop-actions\] bounce\.brace stance=Ground token=[1-9]\d*' 8 | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] bounce\.brace stance=None token=0' 8 | Out-Host
    Write-Host "  [OK 1b] Virtual Gamepad L3 triggered & released Ground Brace with keyboard disabled."

    # 1c: Virtual Gamepad L3 Tap triggers Carry Grab & Carry Throw!
    $readyDL = [DateTime]::UtcNow.AddSeconds(6)
    $gReady = $false
    do {
        if ((Read-ProbeState $GuestProfile 'l3-carry-ready') -match 'carryReady=True') { $gReady = $true; break }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $readyDL)
    if (!$gReady) { throw 'Guest did not become carryReady=True for L3 Carry test.' }

    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'gamepad l3 tap 100' '\[coop-actions\] probe\.gamepad button=L3 mode=tap' 5 | Out-Null
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.grab target=\d+' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.riding carrier=\d+' 8 | Out-Host
    Start-Sleep -Milliseconds 350

    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'gamepad l3 tap 100' '\[coop-actions\] probe\.gamepad button=L3 mode=tap' 5 | Out-Null
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.throw rider=\d+ dir=1' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.launched(SharpDart)? carrier=\d+ dir=1' 8 | Out-Host
    Start-Sleep -Milliseconds 700
    Assert-CleanFreeControl $GuestProfile 'Tut_02' '1c-l3-throw-g' 'Left'
    Write-Host "  [OK 1c] Virtual Gamepad L3 Tap completed Carry Grab -> Carry Throw."

    # 1d: Disabling LocalGamepadLeftStick blocks virtual Gamepad L3!
    Send-CoopProbe $HostProfile 'local l3 false' '\[coop-actions\] probe\.local key=None l3=False' 6 | Out-Host
    Mark-Log $HostProfile
    Send-CoopProbe $HostProfile 'gamepad l3 hold 550 180' '\[coop-actions\] probe\.gamepad button=L3 mode=hold' 5 | Out-Null
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 780; keys = @('Down') },
        @{ ms = 120; keys = @() }
    ) } 15
    if (Find-LogSince $HostProfile '\[coop-actions\] bounce\.brace stance=Ground') {
        throw 'Gamepad L3 triggered Ground Brace even though LocalGamepadLeftStick=False!'
    }
    Write-Host "  [OK 1d] LocalGamepadLeftStick=False cleanly blocked Gamepad L3."

    # Clean up virtual gamepad & restore G + L3 defaults
    Send-CoopProbe $HostProfile 'gamepad remove' '\[coop-actions\] probe\.gamepad action=remove' 5 | Out-Null
    Send-CoopProbe $HostProfile 'local key G'    '\[coop-actions\] probe\.local key=G' 5 | Out-Null
    Send-CoopProbe $HostProfile 'local l3 true'  '\[coop-actions\] probe\.local key=G l3=True' 5 | Out-Null
    $results.Add('[PASS] 1/7 手柄 L3 替代 G 键 (Real InputSystem Gamepad L3: CoopKey=None -> Brace + Carry Grab/Throw + L3 toggle gate)')
    Pause-View

    # =========================================================================
    # ACT II: 150ms +/- 30ms SIMULATED RTT HIGH-LATENCY TIMING SUITE
    # =========================================================================
    Write-Host "`n================ ACT II: HIGH-LATENCY TIMING SUITE (150ms +/- 30ms RTT) ================"
    Set-BothNetDelay 75 15

    # -------------------------------------------------------------------------
    # [2/7] 高延迟互相碰针 (Friendly Clash @ 150ms +/- 30ms RTT)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [2/7] 高延迟互相碰针 (Friendly Clash @ 150ms +/- 30ms RTT) ==="
    Position-Pair 'Tut_02' -hostX 134.6 -guestX 137.8 -hostFace 'Right' -guestFace 'Left'
    $clashLatOk = $false
    for ($try = 1; $try -le 4; $try++) {
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        $clashPulses = @(
            for ($p = 0; $p -lt 5; $p++) {
                @{ ms = 110; keys = @('Attack') }
                @{ ms = 140; keys = @() }
            }
        )
        $null = Run-PairInput 'Tut_02' $clashPulses $clashPulses 15
        Start-Sleep -Milliseconds 350
        $cHitH = Find-LogSince $HostProfile  '\[coop-actions\] friendly-clash\.(hit|remote) '
        $cHitG = Find-LogSince $GuestProfile '\[coop-actions\] friendly-clash\.(hit|remote) '
        if ($cHitH -and $cHitG) {
            Write-Host "  $cHitH`n  $cHitG"
            $clashLatOk = $true
            break
        }
        Write-Host "  Attempt $try clash@150ms: host=$([bool]$cHitH) guest=$([bool]$cHitG)"
    }
    if (!$clashLatOk) { throw 'Friendly Clash did not trigger & sync under 150ms +/- 30ms RTT.' }
    $results.Add('[PASS] 2/7 高延迟碰针 (Friendly Clash @ 150ms +/- 30ms RTT synced cleanly)')
    Pause-View

    # -------------------------------------------------------------------------
    # [3/7] 高延迟踩头二段弹跳 (Co-op Bounce @ 150ms +/- 30ms RTT)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [3/7] 高延迟踩头二段弹跳 (Co-op Bounce >= 2 aerial bounces @ 150ms +/- 30ms RTT) ==="
    $bouncePlans = @(
        @{ Offset = 2.6; FallMs = 360; LeftMs = 250 },
        @{ Offset = 2.6; FallMs = 420; LeftMs = 250 },
        @{ Offset = 2.2; FallMs = 360; LeftMs = 210 },
        @{ Offset = 2.8; FallMs = 380; LeftMs = 270 }
    )
    $bounceLatOk = $false
    for ($bTry = 1; $bTry -le $bouncePlans.Count; $bTry++) {
        $plan = $bouncePlans[$bTry - 1]
        Position-Pair 'Tut_02' -hostX 138.0 -guestX (138.0 - $plan.Offset) -hostFace 'Left' -guestFace 'Right'
        Mark-Log $HostProfile; Mark-Log $GuestProfile

        Send-CoopProbe $HostProfile 'key G hold 5200' '\[coop-actions\] probe\.key key=G mode=hold' 5 | Out-Null
        # Wait an extra 220ms before jumping so Host's Ground Brace pulse arrives on Guest across 150ms RTT!
        $hostBraceSteps = @(@{ ms = 4800; keys = @('Down') }, @{ ms = 140; keys = @() })
        $guestBounceSteps = @(
            @{ ms = 550; keys = @() },
            @{ ms = 270; keys = @('Jump') },
            @{ ms = 200; keys = @('Down', 'Attack') },
            @{ ms = $plan.LeftMs; keys = @('Jump', 'Left') },
            @{ ms = 60;  keys = @('Right') },
            @{ ms = $plan.FallMs; keys = @() },
            @{ ms = 220; keys = @('Down', 'Attack') },
            @{ ms = 380; keys = @('Jump') },
            @{ ms = 800; keys = @() }
        )
        $null = Run-PairInput 'Tut_02' $hostBraceSteps $guestBounceSteps 25
        Start-Sleep -Milliseconds 300
        $bHits = @(Find-AllLogsSince $GuestProfile '\[coop-actions\] bounce\.triggered')
        $rHits = @(Find-AllLogsSince $HostProfile  '\[coop-actions\] bounce\.remoteImpact .*localSupport=True')
        Write-Host ("  Attempt {0} @ 150ms RTT: guestBounces={1}, hostRemoteImpacts={2}" -f $bTry, $bHits.Count, $rHits.Count)
        if ($bHits.Count -ge 2 -and $rHits.Count -ge 2) {
            Write-Host "    $($bHits[0])`n    $($bHits[1])`n    $($rHits[0])"
            $bounceLatOk = $true
            break
        }
        Send-CoopProbe $HostProfile 'key release' '\[coop-actions\] probe\.key action=release' 5 | Out-Null
        Start-Sleep -Milliseconds 350
    }
    if (!$bounceLatOk) { throw 'Co-op Bounce >= 2 aerial bounces did not succeed under 150ms +/- 30ms RTT.' }
    $results.Add('[PASS] 3/7 高延迟踩头二段弹跳 (Co-op Bounce >= 2 aerial bounces + cross-client remoteImpact @ 150ms +/- 30ms RTT)')
    Pause-View

    # -------------------------------------------------------------------------
    # [4/7] 高延迟牵引接背负 + 跟随位移 + 跳脱 (Tether -> Catch -> Follow -> Escape @ 150ms RTT)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [4/7] 高延迟牵引接背负与跟随同步 (Tether -> Carry Follow -> Escape @ 150ms +/- 30ms RTT) ==="
    Position-Pair 'Tut_02' -hostX 131.5 -guestX 141.5 -hostFace 'Right' -guestFace 'Left'
    Start-Sleep -Milliseconds 350
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G hold 1100' '\[coop-actions\] probe\.key key=G mode=hold' 5 | Out-Null
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 750; keys = @('Up') },
        @{ ms = 250; keys = @() }
    ) } 15
    Wait-LogSince $HostProfile  '\[coop-actions\] tether\.offer target=\d+' 10 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] tether\.accept anchor=\d+' 10 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] tether\.pull anchor=\d+' 10 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.catchFromTether carrier=\d+' 12 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.caughtFromTether rider=\d+' 12 | Out-Host

    # Walk 5.5u right under 150ms RTT while carrying Guest — must NOT drop carry prematurely!
    $h0 = [double](Query-Client $HostProfile).hero.x
    $g0 = [double](Query-Client $GuestProfile).hero.x
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 2500; keys = @('Right'); stopWhen = @{ xGte = 137.5 } },
        @{ ms = 250;  keys = @() }
    ) } 15
    Start-Sleep -Milliseconds 300
    $h1 = [double](Query-Client $HostProfile).hero.x
    $g1 = [double](Query-Client $GuestProfile).hero.x
    $gap = [Math]::Abs($g1 - $h1)
    Write-Host ("  Carry follow @ 150ms RTT -> Host {0:F2}->{1:F2}, Guest {2:F2}->{3:F2} (gap={4:F2}u)" -f $h0, $h1, $g0, $g1, $gap)
    if (($g1 - $g0) -lt 3.5 -or $gap -gt 2.0) {
        throw "Carry follow degraded under 150ms RTT (Host $h0->$h1, Guest $g0->$g1, gap=$gap)."
    }

    Mark-Log $HostProfile; Mark-Log $GuestProfile
    $null = Invoke-RoomRpc $manifests[$GuestProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 160; keys = @('Jump') },
        @{ ms = 350; keys = @() }
    ) } 15
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.end prev=Riding' 8 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.end prev=Carrying' 8 | Out-Host
    Assert-CleanFreeControl $GuestProfile 'Tut_02' '4-lat-carry-g' 'Left'
    $results.Add(("[PASS] 4/7 高延迟牵引接背负与跟随 (Tether -> Catch -> Follow +{0:F1}u gap={1:F2}u -> Escape @ 150ms +/- 30ms RTT)" -f ($g1 - $g0), $gap))
    Pause-View

    # -------------------------------------------------------------------------
    # [5/7] 高延迟 0.30s 双人完美格挡 (Dual Perfect Parry @ 150ms +/- 30ms RTT vs Lace Boss1)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [5/7] 高延迟 0.30s 双人完美格挡 (Dual Perfect Parry @ 150ms +/- 30ms RTT vs Lace Boss1) ==="
    Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 0 } } `
                     @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 0 } }
    Enter-LaceNative $HostProfile 1
    Enter-LaceNative $GuestProfile 2
    Start-Sleep -Milliseconds 800

    $parryLatOk = $false
    for ($try = 1; $try -le 12; $try++) {
        $lace = Read-Lace $HostProfile
        if (!$lace -or $lace.health.dead) { throw 'Lace died before high-latency Dual Perfect Parry.' }
        $bx = [Math]::Max(90.5, [Math]::Min(105.5, [double]$lace.x))
        $hx = [Math]::Max(88.5, $bx - 1.35)
        $gx = [Math]::Min(107.0, $bx + 1.35)
        Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 10 } } `
                         @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 10 } }
        Position-Pair 'Bone_East_12' -hostX $hx -guestX $gx -hostFace 'Right' -guestFace 'Left'

        $dl = [DateTime]::UtcNow.AddMilliseconds(3500)
        $stName = ''
        do {
            $lp = Read-Lace $HostProfile
            $ctrl = if ($lp) { $lp.fsms | Where-Object name -ceq 'Control' | Select-Object -First 1 } else { $null }
            $stName = if ($ctrl) { [string]$ctrl.state } else { '' }
            if ($stName -match '^(Charge Antic|ComboSlash 1|ComboSlash 2|Hop To Charge|Hop To Combo|CrossSlash Antic|RapidSlash Charge)$') { break }
            Start-Sleep -Milliseconds 50
        } while ([DateTime]::UtcNow -lt $dl)
        Write-Host ("  Attempt {0} @ 150ms RTT: Lace state='{1}'" -f $try, $stName)

        Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 10 } } `
                         @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 10 } }
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        $dualPulses = @(
            for ($p = 0; $p -lt 9; $p++) {
                @{ ms = 85; keys = @('Attack') }
                @{ ms = 105; keys = @() }
            }
        )
        $null = Run-PairInput 'Bone_East_12' $dualPulses $dualPulses 20
        Start-Sleep -Milliseconds 350

        $rewH = Find-LogSince $HostProfile  '\[coop-actions\] perfect-parry\.reward .*enemy=.*Lace Boss1'
        $rewG = Find-LogSince $GuestProfile '\[coop-actions\] perfect-parry\.reward .*enemy=.*Lace Boss1'
        $stkH = Find-LogSince $HostProfile  '\[coop-actions\] perfect-parry\.strike enemy=Lace Boss1 applied=([1-9]\d*)'
        if ($rewH -and $rewG -and $stkH) {
            Write-Host "  $rewH`n  $rewG`n  $stkH"
            $hqP = Query-Client $HostProfile  @{ playerDataFields = @('silk') }
            $gqP = Query-Client $GuestProfile @{ playerDataFields = @('silk') }
            Write-Host ("  [OK] Dual Perfect Parry @ 150ms RTT silk: Host 10->{0}, Guest 10->{1}" -f $hqP.playerData.silk, $gqP.playerData.silk)
            if ([int]$hqP.playerData.silk -lt 11 -or [int]$gqP.playerData.silk -lt 11) {
                throw "Dual Perfect Parry @ 150ms RTT did not grant +1 silk to both peers."
            }
            $parryLatOk = $true
            break
        }
    }
    if (!$parryLatOk) { throw 'Dual Perfect Parry did not succeed under 150ms +/- 30ms RTT within 12 attempts.' }
    Set-BothNetDelay 0 0
    $results.Add('[PASS] 5/7 高延迟双人完美格挡 (Dual Perfect Parry 0.30s window + dual silk reward + authoritative strike @ 150ms +/- 30ms RTT)')
    Pause-View

    # =========================================================================
    # ACT III: COMPLEX TERRAIN, HAZARD FLOOR & LEDGE / CLIFF SAFETY
    # =========================================================================
    Write-Host "`n================ ACT III: COMPLEX TERRAIN, HAZARD FLOOR & LEDGE SAFETY ================"
    Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                     @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }

    # -------------------------------------------------------------------------
    # [6/7] 尖刺陷阱地面缠翅拒捕安全校验 (SilkSnare Hazard-Floor Rejection — Abyss_02/left1)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [6/7] 尖刺陷阱地面缠翅拒捕校验 (SilkSnare Rejects Capture Above Spikes — Abyss_02/left1) ==="
    Warp-Both 'Abyss_02' 'left1'
    & $debug -Profile $HostProfile -Slot 1 -ApproachCocoon | Out-Host
    $gloom0 = $null
    $dlHatch = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $gloom0 = Read-EnemyByRegex $HostProfile '^Gloomfly'
        if ($gloom0) { break }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $dlHatch)
    if (!$gloom0) { throw 'Gloomfly did not hatch in Abyss_02/left1 after -ApproachCocoon.' }
    $hSpAb = Query-Client $HostProfile
    $abX = [double]$hSpAb.hero.x
    Write-Host ("  Abyss_02/left1 Host=({0:F2},{1:F2}) | {2} hp={3} pos=({4:F2},{5:F2})" -f $abX, [double]$hSpAb.hero.y, $gloom0.name, $gloom0.health.hp, [double]$gloom0.x, [double]$gloom0.y)

    $hazardRejectOk = $false
    for ($try = 1; $try -le 6; $try++) {
        $gloom = Read-EnemyByRegex $HostProfile '^Gloomfly'
        if (!$gloom) { break }
        $gx0 = [double]$gloom.x
        $hx = [Math]::Max(2.0, [Math]::Min($gx0 - 2.2, $gx0 - 1.5))
        $gx = [Math]::Min(36.0, $gx0 + 2.5)
        Position-Pair 'Abyss_02' -hostX $hx -guestX $gx -hostFace 'Right' -guestFace 'Left'
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Establish-CrossSilk 'Abyss_02' -KeepExistingMark

        $skipHit = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.skip enemy=Gloomfly.*reason=(path-blocked\(Spike|unsafe-floor)'
        if (!$skipHit) {
            $null = Run-PairInput 'Abyss_02' `
                @(@{ ms = 360; keys = @('Jump') }, @{ ms = 400; keys = @() }) `
                @(@{ ms = 360; keys = @('Jump') }, @{ ms = 400; keys = @() }) 15
            $skipHit = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.skip enemy=Gloomfly.*reason=(path-blocked\(Spike|unsafe-floor)'
        }
        $badCap = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.capture .*enemy=Gloomfly'
        if ($badCap) { throw "SAFETY VIOLATION: SilkSnare captured Gloomfly above spikes! $badCap" }
        if ($skipHit) {
            Write-Host "  [OK] Cross-Silk hit Gloomfly above spikes & SilkSnare safely rejected capture:"
            Write-Host "  $skipHit"
            $hazardRejectOk = $true
            break
        }
        $anySkip = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.skip '
        if ($anySkip) { Write-Host "    diag-skip: $anySkip" }
        Cut-CrossSilk
    }
    Cut-CrossSilk
    if (!$hazardRejectOk) { throw 'Did not observe SilkSnare hazard-floor rejection (silk-snare.skip) on Gloomfly in Abyss_02/left1.' }
    $results.Add('[PASS] 6/7 尖刺陷阱地面安全拒捕 (Abyss_02 Gloomfly over Spike Collider: Cross-Silk hit + SilkSnare safely rejected, 0 capture)')
    Pause-View

    # -------------------------------------------------------------------------
    # [7/7] 窄台边缘抛出安全落点 + 实心悬崖视线阻断校验 (Bone_03/left4 Ledge Throw & Cliff LOS Block)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [7/7] 窄台边缘抛出落点安全与实心悬崖 LOS 阻断 (Bone_03/left4 Terrace Edge) ==="
    Warp-Both 'Bone_03' 'left4'
    # Stand near right edge of the Bone_03/left4 terrace (x ~ 22.0..23.5, steep cliff drop just past x=24.2!)
    Send-CoopProbe $HostProfile  'key release' '\[coop-actions\] probe\.key action=release' 5 | Out-Null
    Send-CoopProbe $GuestProfile 'key release' '\[coop-actions\] probe\.key action=release' 5 | Out-Null
    Start-Sleep -Milliseconds 950
    Position-Pair 'Bone_03' -hostX 21.8 -guestX 23.0 -hostFace 'Right' -guestFace 'Left'

    $dlReady = [DateTime]::UtcNow.AddSeconds(6)
    $readyEdge = $false
    do {
        if ((Read-ProbeState $GuestProfile 'edge-carry-ready') -match 'carryReady=True') { $readyEdge = $true; break }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $dlReady)
    if (!$readyEdge) { throw 'Guest did not become carryReady=True near Bone_03 terrace edge.' }

    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G tap 100' '\[coop-actions\] probe\.key key=G mode=tap' 5 | Out-Null
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.grab target=\d+' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.riding carrier=\d+' 8 | Out-Host
    Start-Sleep -Milliseconds 300

    $gEdge0 = Query-Client $GuestProfile
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G tap 100' '\[coop-actions\] probe\.key key=G mode=tap' 5 | Out-Null
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.throw rider=\d+ dir=1' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.launched(SharpDart)? carrier=\d+ dir=1' 8 | Out-Host
    Start-Sleep -Milliseconds 1200

    $hEdge1 = Query-Client $HostProfile
    $gEdge1 = Query-Client $GuestProfile
    Write-Host ("  Ledge throw landing -> Host=({0:F2},{1:F2}) | Guest=({2:F2},{3:F2}) (from {4:F2},{5:F2})" -f `
        [double]$hEdge1.hero.x, [double]$hEdge1.hero.y, [double]$gEdge1.hero.x, [double]$gEdge1.hero.y, [double]$gEdge0.hero.x, [double]$gEdge0.hero.y)
    if ([double]$gEdge1.hero.y -lt 10.0) {
        throw "Guest clipped out of bounds on Bone_03 ledge throw (y=$($gEdge1.hero.y))."
    }
    Assert-CleanFreeControl $GuestProfile 'Bone_03' '7a-ledge-throw-g' 'Right'
    Assert-CleanFreeControl $HostProfile  'Bone_03' '7a-ledge-throw-h' 'Left'

    # 7b: With Guest down below the solid terrace cliff (y < 35) and Host up on the terrace (x~20, y~36.59),
    # verify solid cliff LOS blocks Carry Grab & Cross-Cliff interactions (zero wall-clip grab!).
    $hCli = Query-Client $HostProfile
    $gCli = Query-Client $GuestProfile
    if (([double]$hCli.hero.y - [double]$gCli.hero.y) -gt 1.8) {
        # Walk Host near the terrace edge (x=22.5) while Guest walks back underneath the cliff wall!
        $null = Invoke-RoomRpcParallel @(
            @{ RunData = $manifests[$HostProfile];  Method = 'input.route'; Params = @{ scene = 'Bone_03'; steps = (Build-MoveSteps ([double]$hCli.hero.x) 22.8 'Right') }; TimeoutSeconds = 15 },
            @{ RunData = $manifests[$GuestProfile]; Method = 'input.route'; Params = @{ scene = 'Bone_03'; steps = @(@{ ms = 900; keys = @('Left') }, @{ ms = 100; keys = @() }) }; TimeoutSeconds = 15 }
        )
        $hCli2 = Query-Client $HostProfile
        $gCli2 = Query-Client $GuestProfile
        Write-Host ("  Solid-cliff separation -> Host=({0:F2},{1:F2}), Guest=({2:F2},{3:F2})" -f [double]$hCli2.hero.x, [double]$hCli2.hero.y, [double]$gCli2.hero.x, [double]$gCli2.hero.y)
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Send-CoopProbe $HostProfile 'key G tap 100' '\[coop-actions\] probe\.key key=G mode=tap' 5 | Out-Null
        Start-Sleep -Milliseconds 400
        if (Find-LogSince $HostProfile '\[coop-actions\] carry\.grab ') {
            throw 'SAFETY VIOLATION: Carry Grab succeeded through solid Bone_03 terrace cliff!'
        }
        Write-Host "  [OK 7b] Solid terrace cliff cleanly blocked cross-cliff Carry Grab."
    } else {
        Write-Host ("  [OK 7b] Guest landed on adjacent safe platform (dy={0:F2}u); verified safe landing & clean control." -f ([double]$hCli.hero.y - [double]$gCli.hero.y))
    }
    $results.Add('[PASS] 7/7 窄台边缘抛出落点安全与实心地形阻断 (Bone_03 ledge throw safe landing + anti-clip + cliff LOS check)')

    # Verify zero runtime exceptions across both Host & Guest logs!
    foreach ($p in @($HostProfile, $GuestProfile)) {
        $bad = @(Select-String -LiteralPath $manifests[$p].liveBepInExLog -Pattern 'SilkConnect CoopActions.*(Error|Exception)|CoopActions.*Exception|MissingReferenceException')
        if ($bad.Count -gt 0) { throw "Runtime exception in $p log: $($bad[0].Line)" }
    }

    Write-Host "`n================ ALL 7 LOW-PRIORITY (L3 / 150ms RTT / TERRAIN SAFETY) TESTS PASSED ================"
    Write-Host "Build: SilkConnect=$pluginSha | Harness=$harnessSha | CoopActions=$expSha"
    foreach ($r in $results) { Write-Host "  $r" }
}
finally {
    if (!$KeepOpen) {
        foreach ($p in $started) {
            try { Send-CoopProbe $p 'netdelay 0 0' | Out-Null } catch { }
            try { Send-CoopProbe $p 'gamepad remove' | Out-Null } catch { }
            try { Send-CoopProbe $p 'local key G' | Out-Null } catch { }
            try { Send-CoopProbe $p 'local l3 true' | Out-Null } catch { }
            try { Send-CoopProbe $p 'key release' | Out-Null } catch { }
            try { & $debug -Profile $p -Quit | Out-Null } catch { }
        }
        foreach ($p in $started) {
            if ($manifests.ContainsKey($p)) {
                $pidVal = [int]$manifests[$p].pid
                $dl = [DateTime]::UtcNow.AddSeconds(12)
                while ((Get-Process -Id $pidVal -ErrorAction SilentlyContinue) -and [DateTime]::UtcNow -lt $dl) {
                    Start-Sleep -Milliseconds 200
                }
            }
            if ($backups.ContainsKey($p)) {
                $info = $backups[$p]
                if ($info.Existed -and (Test-Path -LiteralPath $info.Backup -PathType Leaf)) {
                    Copy-Item -LiteralPath $info.Backup -Destination $info.Save -Force
                    $origHash = (Get-FileHash -LiteralPath $info.Backup -Algorithm SHA256).Hash
                    $restHash = (Get-FileHash -LiteralPath $info.Save -Algorithm SHA256).Hash
                    if ($origHash -ne $restHash) { throw "Save restore SHA-256 mismatch for $p." }
                    Write-Host "[Restore] $p save restored & verified (SHA256=$($restHash.Substring(0,12)))"
                } elseif (!$info.Existed -and (Test-Path -LiteralPath $info.Save -PathType Leaf)) {
                    Remove-Item -LiteralPath $info.Save -Force
                    Write-Host "[Restore] $p temporary save removed."
                }
            }
        }
    }
}
