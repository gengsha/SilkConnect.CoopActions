<#
.SYNOPSIS
    Visible dual-client live combat test for SilkConnect.CoopActions Priority 1 Phase 2 & Phase 3 mechanics:
      - Act I  (Bone_03/left4, live Bone Goomba Large):
          1. Cross-Silk (交叉丝线) offer/join, live touch damage (5 dmg), synced HP, manual G-key cut
          2. Linked Web (联结织网: Cross-Silk + Silk Skill -> ComboForm.Web linked=True) live hit
          3. Sever / Broken-String Slash (断弦斩: Cross-Silk + back-to-back Dash -> ComboForm.Sever 15 dmg) live hit
      - Act II (Bone_05b/left1, live 15 HP flying Aspid Collector, hazard-free floor):
          4. Wing-Bind Slam (缠翅坠地 SilkSnare): capture -> hover -> floor slam impact -> EnemyFreezeHold -> release
          5. Aerial Pogo Follow-up (下劈追击): downstrike hovered flyer -> silk-snare.plunge -> 2x slam -> release
      - Act III (Bone_East_12, native Docks entry to Lace Boss1, 250 HP):
          6. Base Co-op Guard (基础协同格挡): NailClash -> guard.offer/accepted -> guard.blocked (linked=False, 0 dmg, 0 silk)
          7. Cross-Silk Linked Guard (交叉丝线联结格挡): lower-HP guard -> guard.blocked (linked=True, 0 dmg, -1 silk each)
          8. Dual Perfect Parry (双人完美格挡): dual NailClash within 0.30s -> perfect-parry.reward (+1 silk each) + authoritative strike
          9. Remaining Silk Combos live hits on Lace Boss1: Pierce (穿云破阵), Spiral Lance (贯天螺旋矛),
             Rune Surge (万象归墟), Silk Web (天罗地网) + zero HP divergence across peers.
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
    [ValidateRange(1024, 65535)][int]$Port = 27299,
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

function Wait-LogSince([string]$profile, [string]$pattern, [int]$timeoutSeconds = 20, [int]$pollMs = 80) {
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

function Equip-Skills([string]$hostSkill, [string]$guestSkill, [bool]$invincible = $true, [int]$health = 7, [int]$silk = 18) {
    $hState = @{
        crest  = @{ id = 'Hunter'; tools = @{ '3' = $hostSkill } }
        stats  = @{ masks = 7; health = $health; extraSilk = 9; silk = $silk }
        cheats = @{ invincible = $invincible }
    }
    $gState = @{
        crest  = @{ id = 'Hunter'; tools = @{ '3' = $guestSkill } }
        stats  = @{ masks = 7; health = $health; extraSilk = 9; silk = $silk }
        cheats = @{ invincible = $invincible }
    }
    Apply-BothStates $hState $gState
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
    $null = Invoke-RoomRpcParallel @(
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

function Establish-CrossSilk([string]$sceneName, [switch]$KeepExistingMark, [switch]$FastReturn) {
    $savedH = if ($logOffsets.ContainsKey($HostProfile)) { [int]$logOffsets[$HostProfile] } else { 0 }
    $savedG = if ($logOffsets.ContainsKey($GuestProfile)) { [int]$logOffsets[$GuestProfile] } else { 0 }
    $st = Read-ProbeState $HostProfile 'cs-pre'
    if ($st -match 'crossSilk=True') {
        if ($KeepExistingMark) { $logOffsets[$HostProfile] = $savedH; $logOffsets[$GuestProfile] = $savedG }
        return
    }
    Send-CoopProbe $HostProfile 'key release' '\[coop-actions\] probe\.key action=release' 5 | Out-Null
    Send-CoopProbe $GuestProfile 'key release' '\[coop-actions\] probe\.key action=release' 5 | Out-Null
    Start-Sleep -Milliseconds 120
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    # Hold G on Host for 420ms and press Attack at +70ms -> CrossSilk offer -> Guest auto-accept -> both joined!
    Send-CoopProbe $HostProfile 'key G hold 420 0' '\[coop-actions\] probe\.key key=G' 6 | Out-Null
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = $sceneName; steps = @(
        @{ ms = 70; keys = @() },
        @{ ms = 110; keys = @('Attack') },
        @{ ms = 140; keys = @() }
    ) } 15
    Wait-LogSince $HostProfile  '\[coop-actions\] cross-silk\.joined ' 8 30 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] cross-silk\.joined ' 8 30 | Out-Host
    if (!$FastReturn) { Start-Sleep -Milliseconds 220 }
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

function Read-EnemyByRegex([string]$profile, [string]$regex, [double]$minY = -999.0, [double]$maxY = 999.0) {
    $q = Query-Client $profile @{ nameRegex = $regex; components = @('HealthManager', 'PlayMakerFSM'); limit = 15 }
    return @($q.objects) | Where-Object {
        $_.active -and $_.health -and !$_.health.dead -and [int]$_.health.hp -gt 0 -and
        [double]$_.y -ge $minY -and [double]$_.y -le $maxY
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
        & $debug -Profile $cfg.Profile -FromScene Tut_01 -Scene Tut_02 -Gate right1 -Slot $cfg.SaveSlot | Out-Host
        $null = Invoke-RoomRpc $manifest 'wait.until' @{ timeoutMs = 20000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 25
    }

    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] server\.started proto=v4' 15 | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument "${Port}:SilkHost" | Out-Host
    Wait-LogSince $HostProfile '\[room\] server\.visit .*slot=1' 20 | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=1 ack=True' 15 | Out-Host

    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument "${Port}:SilkGuest" | Out-Host
    Wait-LogSince $HostProfile '\[room\] member .*slot=2 .*present=True' 20 | Out-Host
    Wait-LogSince $HostProfile '\[room\] avatar .*visible=True' 20 | Out-Host
    Wait-LogSince $GuestProfile '\[room\] avatar .*visible=True' 20 | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True' 15 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True' 15 | Out-Host

    # =========================================================================
    # ACT I: CROSS-SILK, LINKED WEB & SEVER vs LIVE Bone_03 Bone Goomba Large
    # =========================================================================
    Write-Host "`n================ ACT I: CROSS-SILK, LINKED WEB & SEVER (Bone_03/left4) ================"
    Write-Host "Tip: Focus either game window and press F7 to toggle live game audio."
    Equip-Skills 'Silk Spear' 'Silk Spear' -invincible $true -health 7
    Warp-Both 'Bone_03' 'left4'

    # -------------------------------------------------------------------------
    # [1/9] 交叉丝线建立 + 权威触碰伤害 (5 dmg) + 手动剪断
    # -------------------------------------------------------------------------
    Write-Host "`n=== [1/9] 交叉丝线 (Cross-Silk Join, Live 5-dmg Touch Hit & Manual Cut) ==="
    $bugBefore = Read-EnemyByRegex $HostProfile '^Bone Goomba Large' 33.0 42.0
    if (!$bugBefore) { throw 'No live Bone Goomba Large found in Bone_03/left4.' }
    $hp0 = [int]$bugBefore.health.hp
    $bx0 = [double]$bugBefore.x
    Write-Host ("  Target: {0} hp={1} pos=({2:F2},{3:F2})" -f $bugBefore.name, $hp0, $bx0, [double]$bugBefore.y)

    # Walk onto the flat Bone_03 lower terrace (y=36.59, x=10.6..24.2), staying well right of left4 (x=1.5).
    $hx1 = [Math]::Max(10.8, [Math]::Min(20.5, $bx0 - 2.2))
    $gx1 = [Math]::Max($hx1 + 2.6, [Math]::Min(23.8, $bx0 + 2.2))
    Position-Pair 'Bone_03' -hostX $hx1 -guestX $gx1 -hostFace 'Right' -guestFace 'Left'
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Establish-CrossSilk 'Bone_03'

    $csHit = $null
    for ($waitTry = 1; $waitTry -le 6; $waitTry++) {
        $csHit = Find-LogSince $HostProfile '\[coop-actions\] cross-silk\.hit enemy=Bone Goomba Large damage=5 '
        if ($csHit) { break }
        $bNow = Read-EnemyByRegex $HostProfile '^Bone Goomba Large' 33.0 42.0
        if ($bNow) {
            $bx = [double]$bNow.x
            $hx = [Math]::Max(10.8, [Math]::Min(20.5, $bx - 2.2))
            $gx = [Math]::Max($hx + 2.6, [Math]::Min(23.8, $bx + 2.2))
            Position-Pair 'Bone_03' -hostX $hx -guestX $gx -hostFace 'Right' -guestFace 'Left'
        }
        Start-Sleep -Milliseconds 250
        $csHit = Find-LogSince $HostProfile '\[coop-actions\] cross-silk\.hit enemy=Bone Goomba Large damage=5 '
        if ($csHit) { break }
    }
    if (!$csHit) { throw 'Cross-Silk did not deal live 5-dmg touch hit to Bone Goomba Large.' }
    Write-Host "  $csHit"

    # Cut Cross-Silk immediately (manual G-key cut) to preserve HP on Bone Goomba Large for [2/9] & [3/9]!
    Cut-CrossSilk

    $bugH1 = Read-EnemyByRegex $HostProfile '^Bone Goomba Large' 33.0 42.0
    $bugG1 = Read-EnemyByRegex $GuestProfile '^Bone Goomba Large' 33.0 42.0
    if (!$bugH1 -or !$bugG1 -or [int]$bugH1.health.hp -ge $hp0 -or [int]$bugH1.health.hp -ne [int]$bugG1.health.hp) {
        throw "Cross-Silk hit HP sync mismatch: before=$hp0 host=$($bugH1.health.hp) guest=$($bugG1.health.hp)"
    }
    Write-Host ("  [OK] Bone Goomba Large HP synced: {0} -> Host={1}, Guest={2}" -f $hp0, $bugH1.health.hp, $bugG1.health.hp)
    $results.Add("[PASS] 1/9 交叉丝线 (Cross-Silk join + 5-dmg touch hit $hp0 -> $($bugH1.health.hp) synced + manual G cut)")
    Pause-View

    # -------------------------------------------------------------------------
    # [2/9] 联结织网 (LinkedWeb: Cross-Silk + Silk Skill -> ComboForm.Web linked=True)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [2/9] 联结织网 (LinkedWeb Live Hit vs Bone Goomba Large) ==="
    # Use Parry (Cross Stitch): CanWeave=true triggers LinkedWeb without firing a lethal projectile!
    Equip-Skills 'Parry' 'Silk Spear' -invincible $true -health 7
    $bugWeb = Read-EnemyByRegex $HostProfile '^Bone Goomba Large' 33.0 42.0
    if (!$bugWeb) { throw 'Bone Goomba Large missing before LinkedWeb.' }
    $bx = [double]$bugWeb.x
    $hx2 = [Math]::Max(10.8, [Math]::Min(19.5, $bx - 2.4))
    $gx2 = [Math]::Max($hx2 + 3.4, [Math]::Min(23.8, $bx + 2.4))
    # Host faces LEFT (away from beetle) so G+Attack nail swing never steals HP before LinkedWeb hits!
    Position-Pair 'Bone_03' -hostX $hx2 -guestX $gx2 -hostFace 'Left' -guestFace 'Left'
    Establish-CrossSilk 'Bone_03'
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    # Cast Parry (Cross Stitch) on Host while Cross-Silk is joined -> TakeLinkedWeb emits ComboForm.Web (linked=True)!
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Bone_03'; steps = @(
        @{ ms = 160; keys = @('QuickCast') }, @{ ms = 450; keys = @() }
    ) } 15
    Wait-LogSince $HostProfile '\[coop-actions\] combo\.begin form=Web .*linked=True' 8 | Out-Host
    $webHit = Find-LogSince $HostProfile '\[coop-actions\] combo\.hit enemy=Bone Goomba Large'
    if (!$webHit) {
        $bNow = Read-EnemyByRegex $HostProfile '^Bone Goomba Large' 33.0 42.0
        if ($bNow) {
            $bx2 = [double]$bNow.x
            $hx2b = [Math]::Max(10.8, [Math]::Min(20.5, $bx2 - 2.1))
            $gx2b = [Math]::Max($hx2b + 2.6, [Math]::Min(23.8, $bx2 + 2.1))
            Position-Pair 'Bone_03' -hostX $hx2b -guestX $gx2b -hostFace 'Right' -guestFace 'Left'
        }
        $webHit = Wait-LogSince $HostProfile '\[coop-actions\] combo\.hit enemy=Bone Goomba Large' 5
    }
    Write-Host "  $webHit"
    # Immediately cut Cross-Silk so LinkedWeb ends cleanly and preserves remaining HP for [3/9] Sever!
    Cut-CrossSilk
    $results.Add('[PASS] 2/9 联结织网 (LinkedWeb form=Web linked=True + live authoritative hit)')
    Pause-View

    # -------------------------------------------------------------------------
    # [3/9] 断弦斩 (Sever: Cross-Silk + Back-to-Back Dash -> ComboForm.Sever 15 dmg)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [3/9] 断弦斩 (Sever: Cross-Silk + Back-to-Back Dash vs Bone Goomba Large) ==="
    $severOk = $false
    for ($try = 1; $try -le 3; $try++) {
        $bugS = Read-EnemyByRegex $HostProfile '^Bone Goomba Large' 33.0 42.0
        # Need > 5 HP so establishing Cross-Silk does not kill it before Dash triggers Sever!
        if (!$bugS -or [int]$bugS.health.hp -le 5) {
            Write-Host "  Bone Goomba Large HP too low for Sever in Bone_03; will verify Sever live 15-dmg hit on Lace Boss1 in Act III."
            break
        }
        $bx = [double]$bugS.x
        # Back-to-back straddling beetle on the flat terrace (x=10.8..23.8): Host on LEFT facing LEFT, Guest on RIGHT facing RIGHT!
        $hx = [Math]::Max(11.2, [Math]::Min(19.8, $bx - 2.0))
        $gx = [Math]::Max($hx + 3.0, [Math]::Min(23.6, $bx + 2.0))
        Write-Host ("  Attempt {0}: target hp={1} x={2:F2}, Host={3:F2}(Left), Guest={4:F2}(Right)" -f $try, $bugS.health.hp, $bx, $hx, $gx)
        Position-Pair 'Bone_03' -hostX $hx -guestX $gx -hostFace 'Left' -guestFace 'Right'
        Establish-CrossSilk 'Bone_03'
        # Re-read target & ensure both still straddle back-to-back (Host Left, Guest Right) before dashing!
        $bugS2 = Read-EnemyByRegex $HostProfile '^Bone Goomba Large' 33.0 42.0
        if (!$bugS2) { break }
        $bx2 = [double]$bugS2.x
        $hx2 = [Math]::Max(11.2, [Math]::Min(19.8, $bx2 - 2.0))
        $gx2 = [Math]::Max($hx2 + 3.0, [Math]::Min(23.6, $bx2 + 2.0))
        Position-Pair 'Bone_03' -hostX $hx2 -guestX $gx2 -hostFace 'Left' -guestFace 'Right'
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Run-PairInput 'Bone_03' `
            @(@{ ms = 180; keys = @('Left', 'Dash') }, @{ ms = 500; keys = @() }) `
            @(@{ ms = 180; keys = @('Right', 'Dash') }, @{ ms = 500; keys = @() })
        $sevBegin = Find-LogSince $HostProfile '\[coop-actions\] combo\.begin form=Sever '
        $sevHit   = Find-LogSince $HostProfile '\[coop-actions\] combo\.hit enemy=Bone Goomba Large '
        if ($sevBegin -and $sevHit) {
            Write-Host "  $sevBegin"
            Write-Host "  $sevHit"
            $severOk = $true
            break
        }
        Write-Host ("  Attempt {0}: sevBegin={1} sevHit={2}; waiting for 4s Sever cooldown..." -f $try, [bool]$sevBegin, [bool]$sevHit)
        Start-Sleep -Milliseconds 4200
    }
    Cut-CrossSilk
    if ($severOk) {
        $results.Add('[PASS] 3/9 断弦斩 (Sever: Cross-Silk + back-to-back Dash -> 15 dmg authoritative hit vs Bone Goomba Large)')
    }
    Pause-View

    # =========================================================================
    # ACT II: WING-BIND SLAM (SILKSNARE) + POGO FOLLOW-UP (Hazard-free Bone_05b/left1)
    # =========================================================================
    Write-Host "`n================ ACT II: WING-BIND SLAM & POGO FOLLOW-UP (Bone_05b/left1) ================"
    Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                     @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }

    # -------------------------------------------------------------------------
    # [4/9] 缠翅坠地 (SilkSnare: Capture -> Hover -> Floor Impact -> FreezeHold -> Release)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [4/9] 缠翅坠地 (SilkSnare Capture, Slam Impact & EnemyFreezeHold Release — Bone_05b/left1) ==="
    Warp-Both 'Bone_05b' 'left1'
    $hSpawn5b = Query-Client $HostProfile
    $spawnX5b = [double]$hSpawn5b.hero.x
    $aspid0 = Read-EnemyByRegex $HostProfile '^Aspid Collector$'
    if (!$aspid0) {
        $allE = Query-Client $HostProfile @{ components = @('HealthManager'); limit = 15 }
        $diag = ($allE.objects | ForEach-Object { "$($_.name)(act=$($_.active) $([Math]::Round([double]$_.x,1)),$([Math]::Round([double]$_.y,1)) hp=$($_.health.hp))" }) -join ', '
        throw "Aspid Collector not found in Bone_05b/left1. Found: $diag"
    }
    Write-Host ("  Bone_05b/left1 spawn=({0:F2},{1:F2}) | {2} hp={3} pos=({4:F2},{5:F2})" -f $spawnX5b, [double]$hSpawn5b.hero.y, $aspid0.name, $aspid0.health.hp, [double]$aspid0.x, [double]$aspid0.y)

    $snareNormalOk = $false
    for ($try = 1; $try -le 8; $try++) {
        $fly = Read-EnemyByRegex $HostProfile '^Aspid Collector$'
        if (!$fly) { throw 'Aspid Collector died unexpectedly before SilkSnare [4/9].' }
        $fx = [double]$fly.x; $fy = [double]$fly.y
        $hx = [Math]::Max($spawnX5b + 0.8, [Math]::Min(18.0, $fx - 2.3))
        $gx = [Math]::Min(24.0, [Math]::Max($hx + 3.6, $fx + 2.3))
        Write-Host ("  Attempt {0}: {1} hp={2} pos=({3:F2},{4:F2}), straddling Host={5:F2}, Guest={6:F2}" -f $try, $fly.name, $fly.health.hp, $fx, $fy, $hx, $gx)
        Position-Pair 'Bone_05b' -hostX $hx -guestX $gx -hostFace 'Right' -guestFace 'Left'
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Establish-CrossSilk 'Bone_05b' -KeepExistingMark -FastReturn

        # Check if Aspid Collector already got snared while Cross-Silk joined!
        $capLine = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.capture id=(\d+) '
        if (!$capLine) {
            Run-PairInput 'Bone_05b' `
                @(@{ ms = 360; keys = @('Jump') }, @{ ms = 70; keys = @() }, @{ ms = 320; keys = @('Jump') }, @{ ms = 450; keys = @() }) `
                @(@{ ms = 360; keys = @('Jump') }, @{ ms = 70; keys = @() }, @{ ms = 320; keys = @('Jump') }, @{ ms = 450; keys = @() })
            $capLine = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.capture id=(\d+) '
        }
        if ($capLine) {
            Write-Host "  $capLine"
            $capId = if ($capLine -match 'id=(\d+)') { $Matches[1] } else { '\d+' }
            # Cut Cross-Silk immediately (fast tap) so the floor wire doesn't kill the snared flyer during the 1.2s FreezeHold!
            $snareOff = [int]$logOffsets[$HostProfile]
            Send-CoopProbe $HostProfile 'key release' | Out-Null
            Start-Sleep -Milliseconds 50
            Send-CoopProbe $HostProfile 'key G tap 140 0' | Out-Null
            $logOffsets[$HostProfile] = $snareOff
            $impLine = Wait-LogSince $HostProfile ("\[coop-actions\] silk-snare\.impact id=$capId .*plunge=False ") 6
            Write-Host "  $impLine"
            $relLine = Wait-LogSince $HostProfile ("\[coop-actions\] silk-snare\.release id=$capId ") 6
            Write-Host "  $relLine"
            Cut-CrossSilk
            $snareNormalOk = $true
            break
        }
        $skipLine = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.skip '
        if ($skipLine) { Write-Host "    diag: $skipLine" }
    }
    if (!$snareNormalOk) { throw 'SilkSnare normal capture/impact/release did not trigger in Bone_05b within 8 attempts.' }
    $results.Add('[PASS] 4/9 缠翅坠地 (SilkSnare capture + slam impact + EnemyFreezeHold 1.2s hold & release)')
    Pause-View

    # -------------------------------------------------------------------------
    # [5/9] 下劈追击 (SilkSnare Pogo Follow-up: Downstrike hovered flyer -> Plunge 2x dmg!)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [5/9] 下劈追击 (SilkSnare Aerial Pogo Follow-up Plunge 2x dmg — Bone_05b/left1) ==="
    # Equip Reaper crest on Host for a wide straight-downward pogo arc, then re-enter Bone_05b/left1 via Tut_02
    # so the surviving Aspid Collector respawns at full 15 HP with zero snare immunity!
    Apply-HeroState $HostProfile 1 @{ unlockCrests = @('Reaper'); crest = @{ id = 'Reaper' }; cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }
    Warp-Both 'Tut_02' 'right1'
    Warp-Both 'Bone_05b' 'left1'
    $hSpawn5b2 = Query-Client $HostProfile
    $spawnX5b2 = [double]$hSpawn5b2.hero.x

    $plungeOk = $false
    for ($try = 1; $try -le 8; $try++) {
        $fly = Read-EnemyByRegex $HostProfile '^Aspid Collector$'
        if (!$fly -or [int]$fly.health.hp -lt 10) {
            Warp-Both 'Tut_02' 'right1'
            Warp-Both 'Bone_05b' 'left1'
            $fly = Read-EnemyByRegex $HostProfile '^Aspid Collector$'
        }
        if (!$fly) { throw 'Aspid Collector missing in Bone_05b/left1 for Pogo Follow-up.' }
        $fx = [double]$fly.x; $fy = [double]$fly.y
        $hx = [Math]::Max($spawnX5b2 + 0.8, [Math]::Min(18.0, $fx - 1.3))
        $gx = [Math]::Min(24.0, [Math]::Max($hx + 3.4, $fx + 2.3))
        Write-Host ("  Attempt {0}: {1} hp={2} pos=({3:F2},{4:F2}), Host={5:F2}, Guest={6:F2}" -f $try, $fly.name, $fly.health.hp, $fx, $fy, $hx, $gx)
        Position-Pair 'Bone_05b' -hostX $hx -guestX $gx -hostFace 'Right' -guestFace 'Left'
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Establish-CrossSilk 'Bone_05b' -KeepExistingMark -FastReturn

        # Poll up to 900ms for capture; the instant capture fires, Guest cuts Cross-Silk asynchronously (preserving
        # Aspid Collector HP in case of retry) while Host immediately jumps directly over the frozen flyer and
        # executes Reaper straight-downward pogo inside the 0.20s..0.60s CanStrike hover window!
        $capLine = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.capture id=(\d+) '
        if (!$capLine) {
            $waitCap = [DateTime]::UtcNow.AddMilliseconds(900)
            do {
                Start-Sleep -Milliseconds 25
                $capLine = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.capture id=(\d+) '
            } while (!$capLine -and [DateTime]::UtcNow -lt $waitCap)
        }
        if ($capLine) {
            Write-Host "  Captured for pogo: $capLine"
            # Guest cuts Cross-Silk async so the floor wire doesn't deal a 2nd hit while Host pogos!
            Send-CoopProbe $GuestProfile 'key G tap 140 0' | Out-Null
            # Do NOT waste 150ms on RPC queries here — Host is already ~0.5u left of Aspid Collector; jump immediately
            # so Reaper's wide downward slash lands squarely at age ~0.12s inside the 0.00s..0.40s CanStrike window!
            $pogoSteps = @(
                @{ ms = 60;  keys = @('Right', 'Jump') },
                @{ ms = 110; keys = @('Jump') },
                @{ ms = 110; keys = @('Down', 'Attack') },
                @{ ms = 140; keys = @() },
                @{ ms = 120; keys = @('Down', 'Attack') },
                @{ ms = 220; keys = @() }
            )
            $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Bone_05b'; steps = $pogoSteps } 15
        } else {
            Run-PairInput 'Bone_05b' `
                @(
                    @{ ms = 270; keys = @('Right', 'Jump') },
                    @{ ms = 120; keys = @('Down', 'Attack') },
                    @{ ms = 140; keys = @() },
                    @{ ms = 120; keys = @('Down', 'Attack') },
                    @{ ms = 260; keys = @() }
                ) `
                @(
                    @{ ms = 300; keys = @('Jump') },
                    @{ ms = 560; keys = @() }
                )
        }

        $plungeLine = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.plunge id=(\d+) '
        if ($plungeLine) {
            Write-Host "  $plungeLine"
            $plungeId = if ($plungeLine -match 'id=(\d+)') { $Matches[1] } else { '\d+' }
            $pImp = Wait-LogSince $HostProfile ("\[coop-actions\] silk-snare\.impact id=$plungeId .*plunge=True ") 6
            Write-Host "  $pImp"
            $pRel = Wait-LogSince $HostProfile ("\[coop-actions\] silk-snare\.release id=$plungeId ") 6
            Write-Host "  $pRel"
            $plungeOk = $true
            break
        }
        $missLine = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.pogo-miss '
        if ($missLine) { Write-Host "    pogo-diag: $missLine" }
        $skipLine = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.skip '
        if ($skipLine) { Write-Host "    diag: $skipLine" }
        Cut-CrossSilk
        if (Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.capture ') {
            Write-Host "    Captured without pogo timing; waiting brief beat & re-entering Bone_05b for fresh Aspid Collector..."
            Start-Sleep -Milliseconds 500
            Warp-Both 'Tut_02' 'right1'
            Warp-Both 'Bone_05b' 'left1'
        }
    }
    if (!$plungeOk) { throw 'SilkSnare Pogo Follow-up (plunge=True) did not trigger within 8 attempts.' }
    Cut-CrossSilk
    $results.Add('[PASS] 5/9 下劈追击 (SilkSnare Pogo Follow-up: silk-snare.plunge + 2x slam impact)')
    Pause-View

    # =========================================================================
    # ACT III: CO-OP GUARD, LINKED GUARD, DUAL PERFECT PARRY & COMBOS vs LACE BOSS1
    # =========================================================================
    Write-Host "`n================ ACT III: GUARD, PERFECT PARRY & LIVE COMBOS (Bone_East_12 Lace Boss1) ================"
    Apply-BothStates @{ crest = @{ id = 'Hunter'; tools = @{ '3' = 'Silk Spear' } }; cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 0 } } `
                     @{ crest = @{ id = 'Hunter'; tools = @{ '3' = 'Silk Spear' } }; cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 0 } }
    Write-Host "  Entering Bone_East_12 via native Docks transition (Host first, then Guest)..."
    Enter-LaceNative $HostProfile 1
    Enter-LaceNative $GuestProfile 2
    Start-Sleep -Milliseconds 900
    Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                     @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }

    $lace0 = Read-Lace $HostProfile
    if (!$lace0) { throw 'Lace Boss1 not found in Bone_East_12.' }
    Write-Host ("  Lace Boss1 live -> hp={0} x={1:F2}" -f $lace0.health.hp, [double]$lace0.x)

    function Wait-LaceMeleeWindup([int]$maxWaitMs = 3500) {
        $dl = [DateTime]::UtcNow.AddMilliseconds($maxWaitMs)
        $stName = ''
        do {
            $lp = Read-Lace $HostProfile
            $ctrl = if ($lp) { $lp.fsms | Where-Object name -ceq 'Control' | Select-Object -First 1 } else { $null }
            $stName = if ($ctrl) { [string]$ctrl.state } else { '' }
            if ($stName -match '^(Charge Antic|ComboSlash 1|ComboSlash 2|Hop To Charge|Hop To Combo|CrossSlash Antic|RapidSlash Charge)$') {
                return @{ Matched = $true; State = $stName; Lace = $lp }
            }
            Start-Sleep -Milliseconds 50
        } while ([DateTime]::UtcNow -lt $dl)
        return @{ Matched = $false; State = $stName; Lace = (Read-Lace $HostProfile) }
    }

    if (!$severOk) {
        # Fallback: verify Sever live 15-dmg hit directly on Lace Boss1 if Bone Goomba Large died early!
        Write-Host "`n=== [3/9 fallback] 断弦斩 (Sever: Cross-Silk + Back-to-Back Dash vs Lace Boss1) ==="
        Establish-CrossSilk 'Bone_East_12'
        for ($try = 1; $try -le 6; $try++) {
            $laceS = Read-Lace $HostProfile
            if (!$laceS -or $laceS.health.dead) { break }
            Establish-CrossSilk 'Bone_East_12'
            # Read fresh Lace X right before straddling & dashing so Lace doesn't hop out of the segment!
            $laceS = Read-Lace $HostProfile
            $bx = [Math]::Max(91.0, [Math]::Min(103.5, [double]$laceS.x))
            Position-Pair 'Bone_East_12' -hostX ($bx - 2.6) -guestX ($bx + 2.6) -hostFace 'Left' -guestFace 'Right'
            Mark-Log $HostProfile; Mark-Log $GuestProfile
            Run-PairInput 'Bone_East_12' `
                @(@{ ms = 180; keys = @('Left', 'Dash') }, @{ ms = 500; keys = @() }) `
                @(@{ ms = 180; keys = @('Right', 'Dash') }, @{ ms = 500; keys = @() })
            $sevBegin = Find-LogSince $HostProfile '\[coop-actions\] combo\.begin form=Sever '
            $sevHit   = Find-LogSince $HostProfile '\[coop-actions\] combo\.hit enemy=Lace Boss1 '
            if ($sevBegin -and $sevHit) {
                Write-Host "  $sevBegin`n  $sevHit"
                $severOk = $true
                break
            }
            Write-Host ("  [3/9 fallback] Attempt {0}: begin={1} hit={2} laceX={3:F2}" -f $try, [bool]$sevBegin, [bool]$sevHit, $bx)
            Start-Sleep -Milliseconds 4200
        }
        Cut-CrossSilk
        if (!$severOk) { throw 'Sever (断弦斩) did not trigger and hit either Bone Goomba Large or Lace Boss1.' }
        $results.Add('[PASS] 3/9 断弦斩 (Sever: Cross-Silk + back-to-back Dash -> 15 dmg authoritative hit vs Lace Boss1)')
    }

    function Ensure-FreshLace([int]$minHp = 80, [string]$reason = 'next test') {
        $cur = Read-Lace $HostProfile
        $curHp = if (!$cur -or $cur.health.dead) { 0 } else { [int]$cur.health.hp }
        if ($curHp -ge $minHp) { return $curHp }
        Write-Host ("  Lace Boss1 HP={0} (< {1}) — re-entering Bone_East_12 natively for fresh 250 HP Lace ({2})..." -f $curHp, $minHp, $reason)
        Cut-CrossSilk
        Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 0 }; playerFlags = @{ encounteredLace1Grotto = $false; defeatedLace1 = $false } } `
                         @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 0 }; playerFlags = @{ encounteredLace1Grotto = $false; defeatedLace1 = $false } }
        Warp-Both 'Tut_02' 'right1'
        Enter-LaceNative $HostProfile 1
        Enter-LaceNative $GuestProfile 2
        Start-Sleep -Milliseconds 800
        Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                         @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }
        $fresh = Read-Lace $HostProfile
        if (!$fresh -or $fresh.health.dead) { throw "Fresh Lace Boss1 not found on native re-entry ($reason)." }
        Write-Host ("  Fresh Lace Boss1 live -> hp={0} x={1:F2}" -f $fresh.health.hp, [double]$fresh.x)
        return [int]$fresh.health.hp
    }

    # -------------------------------------------------------------------------
    # [9/9] 剩余灵丝组合技对活体 Boss 实战命中 (Run while Lace has high HP, refreshing Lace natively if HP runs low!)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [9/9] 剩余灵丝组合技对活体 Boss 命中 (Pierce, Web, Lance, RuneSurge vs Lace Boss1) ==="
    $comboHitChecklist = [ordered]@{
        Pierce    = $false
        Web       = $false
        Lance     = $false
        RuneSurge = $false
    }

    # 9a: Pierce (穿云破阵: Thread Storm + Sharpdart through storm into Lace)
    # Platform spans x=87.5..106.5 (lava outside); Sharpdart travels ~8.5u, so ALWAYS dash inward across x=97!
    [void](Ensure-FreshLace 80 '9a Pierce')
    Equip-Skills 'Thread Sphere' 'Silk Charge' -invincible $true -health 7
    for ($try = 1; $try -le 8; $try++) {
        if ($try -gt 1) { Apply-BothStates @{ stats = @{ silk = 18 } } @{ stats = @{ silk = 18 } } }
        $lace = Read-Lace $HostProfile
        if (!$lace -or $lace.health.dead) { break }
        $bx = [Math]::Max(89.5, [Math]::Min(104.5, [double]$lace.x))
        if ($bx -ge 97.0) {
            $gx = [Math]::Max(89.5, [Math]::Min(97.0, $bx - 4.0))
            $hx = $gx + 2.6; $dir = 'Right'
        } else {
            $gx = [Math]::Min(104.5, [Math]::Max(97.0, $bx + 4.0))
            $hx = $gx - 2.6; $dir = 'Left'
        }
        Position-Pair 'Bone_East_12' -hostX $hx -guestX $gx -hostFace $dir -guestFace $dir
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Run-PairInput 'Bone_East_12' `
            @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 1400; keys = @() }) `
            @(@{ ms = 240; keys = @() }, @{ ms = 180; keys = @('QuickCast') }, @{ ms = 1400; keys = @() })
        $bL = Find-LogSince $HostProfile '\[coop-actions\] combo\.begin form=Pierce '
        $hL = Find-LogSince $HostProfile '\[coop-actions\] combo\.hit enemy=Lace Boss1 '
        if ($bL -and $hL) {
            Write-Host "  [9a Pierce] $bL`n  [9a Pierce] $hL"
            $comboHitChecklist.Pierce = $true
            break
        }
        Write-Host ("  [9a Pierce] Attempt {0}: begin={1} hit={2} laceX={3:F2}" -f $try, [bool]$bL, [bool]$hL, $bx)
    }
    if (!$comboHitChecklist.Pierce) { throw 'Pierce (穿云破阵) did not trigger and hit Lace Boss1.' }

    # 9b: Silk Web (天罗地网: Dual Silkspear straddling Lace within 0.5s — low collateral HP cost!)
    [void](Ensure-FreshLace 80 '9b Silk Web')
    Equip-Skills 'Silk Spear' 'Silk Spear' -invincible $true -health 7
    for ($try = 1; $try -le 6; $try++) {
        if ($try -gt 1) { Apply-BothStates @{ stats = @{ silk = 18 } } @{ stats = @{ silk = 18 } } }
        $lace = Read-Lace $HostProfile
        if (!$lace -or $lace.health.dead) { break }
        $bx = [Math]::Max(90.5, [Math]::Min(104.5, [double]$lace.x))
        Position-Pair 'Bone_East_12' -hostX ($bx - 2.2) -guestX ($bx + 2.2) -hostFace 'Right' -guestFace 'Left'
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Run-PairInput 'Bone_East_12' `
            @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 1800; keys = @() }) `
            @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 1800; keys = @() })
        $bL = Find-LogSince $HostProfile '\[coop-actions\] combo\.begin form=Web '
        $hL = Find-LogSince $HostProfile '\[coop-actions\] combo\.hit enemy=Lace Boss1 '
        if ($bL -and $hL) {
            Write-Host "  [9b Web] $bL`n  [9b Web] $hL"
            $comboHitChecklist.Web = $true
            break
        }
        Write-Host ("  [9b Web] Attempt {0}: begin={1} hit={2} laceX={3:F2}" -f $try, [bool]$bL, [bool]$hL, $bx)
    }
    if (!$comboHitChecklist.Web) { throw 'Silk Web (天罗地网) did not trigger and hit Lace Boss1.' }

    # 9c: Spiral Lance (贯天螺旋矛: Thread Storm + Silkspear through storm toward Lace)
    [void](Ensure-FreshLace 80 '9c Spiral Lance')
    Equip-Skills 'Thread Sphere' 'Silk Spear' -invincible $true -health 7
    for ($try = 1; $try -le 8; $try++) {
        if ($try -gt 1) {
            [void](Ensure-FreshLace 40 '9c Spiral Lance retry')
            Equip-Skills 'Thread Sphere' 'Silk Spear' -invincible $true -health 7
        }
        $lace = Read-Lace $HostProfile
        if (!$lace -or $lace.health.dead) { break }
        $bx = [Math]::Max(89.5, [Math]::Min(104.5, [double]$lace.x))
        if ($bx -ge 97.0) {
            $gx = [Math]::Max(89.0, [Math]::Min(96.5, $bx - 5.4))
            $hx = $gx + 3.6; $dir = 'Right'
        } else {
            $gx = [Math]::Min(105.0, [Math]::Max(97.5, $bx + 5.4))
            $hx = $gx - 3.6; $dir = 'Left'
        }
        Position-Pair 'Bone_East_12' -hostX $hx -guestX $gx -hostFace $dir -guestFace $dir
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Run-PairInput 'Bone_East_12' `
            @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 1400; keys = @() }) `
            @(@{ ms = 240; keys = @() }, @{ ms = 180; keys = @('QuickCast') }, @{ ms = 1400; keys = @() })
        $bL = Find-LogSince $HostProfile '\[coop-actions\] combo\.begin form=Lance '
        $hL = Find-LogSince $HostProfile '\[coop-actions\] combo\.hit enemy=Lace Boss1 '
        if ($bL -and $hL) {
            Write-Host "  [9c Lance] $bL`n  [9c Lance] $hL"
            $comboHitChecklist.Lance = $true
            break
        }
        Write-Host ("  [9c Lance] Attempt {0}: begin={1} hit={2} laceX={3:F2}" -f $try, [bool]$bL, [bool]$hL, $bx)
    }
    if (!$comboHitChecklist.Lance) { throw 'Spiral Lance (贯天螺旋矛) did not trigger and hit Lace Boss1.' }

    # 9d: Rune Surge (万象归墟: Thread Storm + Rune Rage next to Lace — wait 3.5s so the 24-dmg surge bursts inside Attempt 1!)
    $hpBeforeLastCombo = Ensure-FreshLace 80 '9d Rune Surge'
    Equip-Skills 'Thread Sphere' 'Silk Bomb' -invincible $true -health 7
    for ($try = 1; $try -le 6; $try++) {
        if ($try -gt 1) {
            $hpBeforeLastCombo = Ensure-FreshLace 40 '9d Rune Surge retry'
            Equip-Skills 'Thread Sphere' 'Silk Bomb' -invincible $true -health 7
        }
        $lace = Read-Lace $HostProfile
        if (!$lace -or $lace.health.dead) { break }
        $bx = [Math]::Max(90.5, [Math]::Min(104.5, [double]$lace.x))
        Position-Pair 'Bone_East_12' -hostX ($bx - 1.5) -guestX ($bx + 1.5) -hostFace 'Right' -guestFace 'Left'
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Run-PairInput 'Bone_East_12' `
            @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 3500; keys = @() }) `
            @(@{ ms = 200; keys = @() }, @{ ms = 180; keys = @('QuickCast') }, @{ ms = 3500; keys = @() })
        $bL = Find-LogSince $HostProfile '\[coop-actions\] combo\.begin form=RuneSurge '
        $hL = Find-LogSince $HostProfile '\[coop-actions\] combo\.hit enemy=Lace Boss1 '
        if ($bL -and $hL) {
            Write-Host "  [9d RuneSurge] $bL`n  [9d RuneSurge] $hL"
            $comboHitChecklist.RuneSurge = $true
            break
        }
        Write-Host ("  [9d RuneSurge] Attempt {0}: begin={1} hit={2} laceX={3:F2}" -f $try, [bool]$bL, [bool]$hL, $bx)
    }
    if (!$comboHitChecklist.RuneSurge) { throw 'Rune Surge (万象归墟) did not trigger and hit Lace Boss1.' }

    # Verify zero Boss HP divergence between Host & Guest right after the 4 live Boss combos!
    Start-Sleep -Milliseconds 700
    $lhFinal = Read-Lace $HostProfile
    $lgFinal = Read-Lace $GuestProfile
    $hpH = if (!$lhFinal -or $lhFinal.health.dead) { 0 } else { [int]$lhFinal.health.hp }
    $hpG = if (!$lgFinal -or $lgFinal.health.dead) { 0 } else { [int]$lgFinal.health.hp }
    if ($hpH -ne $hpG -or $hpH -ge $hpBeforeLastCombo) {
        throw "Lace Boss1 HP sync mismatch: beforeLast=$hpBeforeLastCombo host=$hpH guest=$hpG"
    }
    Write-Host ("  [OK] Lace Boss1 HP synced identically across peers: {0} -> Host={1}, Guest={2}" -f $hpBeforeLastCombo, $hpH, $hpG)
    $results.Add("[PASS] 9/9 剩余组合技活体命中 (Pierce + Web + Lance + RuneSurge -> Lace HP $hpBeforeLastCombo -> $hpH synced)")
    Pause-View

    # Ensure Lace has high HP (>= 170) for Base Guard, Linked Guard, and Dual Perfect Parry!
    [void](Ensure-FreshLace 170 'Guard & Dual Perfect Parry')

    # -------------------------------------------------------------------------
    # [6/9] 基础协同格挡 (Base Co-op Guard: linked=False, 0 dmg, 0 silk)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [6/9] 基础协同格挡 (Base Co-op Guard linked=False vs Lace Boss1) ==="
    $baseGuardOk = $false
    for ($try = 1; $try -le 12; $try++) {
        $lace = Read-Lace $HostProfile
        if (!$lace -or $lace.health.dead) { throw 'Lace died before Base Co-op Guard.' }
        $bx = [Math]::Max(90.5, [Math]::Min(105.5, [double]$lace.x))
        # Stand Host directly in front of Lace to nail-clash FIRST, with Guest slightly behind Host so Lace's
        # sweeping melee slash / charge reaches Guest right after guard.accepted without premature body contact!
        if ($bx -ge 93.0) {
            $hx = $bx - 1.25; $gx = $bx - 2.10; $face = 'Right'
        } else {
            $hx = $bx + 1.25; $gx = $bx + 2.10; $face = 'Left'
        }
        Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                         @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }
        Position-Pair 'Bone_East_12' -hostX $hx -guestX $gx -hostFace $face -guestFace $face

        $w = Wait-LaceMeleeWindup 3500
        Write-Host ("  Attempt {0}: Lace state='{1}' (matched={2}) x={3:F2}" -f $try, $w.State, $w.Matched, [double]$w.Lace.x)

        # Guest vulnerable (invincible=false) to prove real TakeDamage interception; Host invincible so nail clash fires cleanly!
        Apply-BothStates @{ cheats = @{ invincible = $true };  stats = @{ masks = 7; health = 7; silk = 18 } } `
                         @{ cheats = @{ invincible = $false }; stats = @{ masks = 7; health = 7; silk = 18 } }
        Mark-Log $HostProfile; Mark-Log $GuestProfile

        $clashPulses = @(
            for ($p = 0; $p -lt 8; $p++) {
                @{ ms = 90; keys = @('Attack') }
                @{ ms = 110; keys = @() }
            }
        )
        Run-PairInput 'Bone_East_12' $clashPulses @(@{ ms = 1600; keys = @() })

        $blk = Find-LogSince $GuestProfile '\[coop-actions\] guard\.blocked peer=\d+ linked=False self=False'
        if ($blk) {
            Write-Host "  $blk"
            $gqAfter = Query-Client $GuestProfile @{ playerDataFields = @('health', 'silk') }
            $hqAfter = Query-Client $HostProfile  @{ playerDataFields = @('health', 'silk') }
            Write-Host ("  [OK] Base Guard verified: Guest hp={0}, silk={1}; Host silk={2} (0 silk spent)" -f $gqAfter.playerData.health, $gqAfter.playerData.silk, $hqAfter.playerData.silk)
            if ([int]$gqAfter.playerData.silk -ne 18) { throw "Base Co-op Guard unexpectedly spent Guest silk: $($gqAfter.playerData.silk)" }
            $baseGuardOk = $true
            break
        }
        $offerDiag = Find-LogSince $HostProfile '\[coop-actions\] guard\.offer '
        $accDiag = Find-LogSince $GuestProfile '\[coop-actions\] guard\.accepted '
        if ($offerDiag -or $accDiag) { Write-Host "    guard-diag: offer=$([bool]$offerDiag) accepted=$([bool]$accDiag)" }
    }
    if (!$baseGuardOk) { throw 'Base Co-op Guard (linked=False) did not block a real Lace Boss1 melee slash within 12 attempts.' }
    Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                     @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }
    $results.Add('[PASS] 6/9 基础协同格挡 (Base Co-op Guard linked=False blocked Lace melee hit, 0 silk spent)')
    Pause-View

    # -------------------------------------------------------------------------
    # [7/9] 交叉丝线联结格挡 (Cross-Silk Linked Guard: linked=True, -1 silk each)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [7/9] 交叉丝线联结格挡 (Cross-Silk Linked Guard linked=True & -1 Silk Each) ==="
    $linkedGuardOk = $false
    for ($try = 1; $try -le 12; $try++) {
        $lace = Read-Lace $HostProfile
        if (!$lace -or $lace.health.dead) { throw 'Lace died before Linked Guard.' }
        $bx = [Math]::Max(90.5, [Math]::Min(105.5, [double]$lace.x))
        if ($bx -ge 93.0) {
            $hx = $bx - 1.25; $gx = $bx - 2.10; $face = 'Right'
        } else {
            $hx = $bx + 1.25; $gx = $bx + 2.10; $face = 'Left'
        }
        Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                         @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 4; silk = 18 } }
        Position-Pair 'Bone_East_12' -hostX $hx -guestX $gx -hostFace $face -guestFace $face
        Establish-CrossSilk 'Bone_East_12'

        $w = Wait-LaceMeleeWindup 3500
        Write-Host ("  Attempt {0}: Lace state='{1}' (matched={2}) x={3:F2}" -f $try, $w.State, $w.Matched, [double]$w.Lace.x)

        # Guest has lower HP (4 < 7) & vulnerable; both start at silk=18 -> linked guard block must spend 1 silk on BOTH!
        Apply-BothStates @{ cheats = @{ invincible = $true };  stats = @{ masks = 7; health = 7; silk = 18 } } `
                         @{ cheats = @{ invincible = $false }; stats = @{ masks = 7; health = 4; silk = 18 } }
        Mark-Log $HostProfile; Mark-Log $GuestProfile

        $clashPulses = @(
            for ($p = 0; $p -lt 8; $p++) {
                @{ ms = 90; keys = @('Attack') }
                @{ ms = 110; keys = @() }
            }
        )
        Run-PairInput 'Bone_East_12' $clashPulses @(@{ ms = 1600; keys = @() })

        $blk = Find-LogSince $GuestProfile '\[coop-actions\] guard\.blocked peer=\d+ linked=True self=False'
        if ($blk) {
            Write-Host "  $blk"
            Start-Sleep -Milliseconds 250
            $spentH = Find-LogSince $HostProfile  '\[coop-actions\] guard\.silk-spent '
            $spentG = Find-LogSince $GuestProfile '\[coop-actions\] guard\.silk-spent '
            $gqAfter = Query-Client $GuestProfile @{ playerDataFields = @('health', 'silk') }
            $hqAfter = Query-Client $HostProfile  @{ playerDataFields = @('health', 'silk') }
            Write-Host ("  [OK] Linked Guard verified: Guest hp={0}, silk={1}; Host silk={2}" -f $gqAfter.playerData.health, $gqAfter.playerData.silk, $hqAfter.playerData.silk)
            if ($spentH) { Write-Host "  $spentH" }
            if ($spentG) { Write-Host "  $spentG" }
            if (!$spentH -or !$spentG -or [int]$gqAfter.playerData.silk -gt 17) {
                throw "Linked Guard did not spend 1 silk on both peers: spentH=$([bool]$spentH) spentG=$([bool]$spentG) Host=$($hqAfter.playerData.silk) Guest=$($gqAfter.playerData.silk)"
            }
            $linkedGuardOk = $true
            break
        }
        $offerDiag = Find-LogSince $HostProfile '\[coop-actions\] guard\.offer '
        $accDiag = Find-LogSince $GuestProfile '\[coop-actions\] guard\.accepted '
        if ($offerDiag -or $accDiag) { Write-Host "    guard-diag: offer=$([bool]$offerDiag) accepted=$([bool]$accDiag)" }
    }
    if (!$linkedGuardOk) { throw 'Cross-Silk Linked Guard (linked=True) did not block a real Lace Boss1 slash within 12 attempts.' }
    Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                     @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }
    Cut-CrossSilk
    $results.Add('[PASS] 7/9 交叉丝线联结格挡 (Linked Guard linked=True blocked Lace slash & spent 1 silk on both peers)')
    Pause-View

    # -------------------------------------------------------------------------
    # [8/9] 双人完美格挡 (Dual Perfect Parry: +1 silk each + authoritative counter-strike)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [8/9] 双人完美格挡 (Dual Perfect Parry +1 Silk Each & Authoritative Strike) ==="
    $parryOk = $false
    for ($try = 1; $try -le 12; $try++) {
        $lace = Read-Lace $HostProfile
        if (!$lace -or $lace.health.dead) { throw 'Lace died before Dual Perfect Parry.' }
        $bx = [Math]::Max(90.5, [Math]::Min(105.5, [double]$lace.x))
        $hx = [Math]::Max(88.5, $bx - 1.35)
        $gx = [Math]::Min(107.0, $bx + 1.35)
        Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 10 } } `
                         @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 10 } }
        Position-Pair 'Bone_East_12' -hostX $hx -guestX $gx -hostFace 'Right' -guestFace 'Left'

        $w = Wait-LaceMeleeWindup 3500
        Write-Host ("  Attempt {0}: Lace state='{1}' (matched={2}) x={3:F2}" -f $try, $w.State, $w.Matched, [double]$w.Lace.x)

        # Reset silk=10 right before dual clash so +1 silk reward is unambiguous!
        Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 10 } } `
                         @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 10 } }
        Mark-Log $HostProfile; Mark-Log $GuestProfile

        $dualPulses = @(
            for ($p = 0; $p -lt 9; $p++) {
                @{ ms = 85; keys = @('Attack') }
                @{ ms = 105; keys = @() }
            }
        )
        Run-PairInput 'Bone_East_12' $dualPulses $dualPulses

        $rewH = Find-LogSince $HostProfile  '\[coop-actions\] perfect-parry\.reward .*enemy=.*Lace Boss1'
        $rewG = Find-LogSince $GuestProfile '\[coop-actions\] perfect-parry\.reward .*enemy=.*Lace Boss1'
        $stkH = Find-LogSince $HostProfile  '\[coop-actions\] perfect-parry\.strike enemy=Lace Boss1 applied=([1-9]\d*)'
        if ($rewH -and $rewG -and $stkH) {
            Write-Host "  $rewH"
            Write-Host "  $rewG"
            Write-Host "  $stkH"
            $hqP = Query-Client $HostProfile  @{ playerDataFields = @('silk') }
            $gqP = Query-Client $GuestProfile @{ playerDataFields = @('silk') }
            Write-Host ("  [OK] Dual Perfect Parry silk reward: Host 10 -> {0}, Guest 10 -> {1}" -f $hqP.playerData.silk, $gqP.playerData.silk)
            if ([int]$hqP.playerData.silk -lt 11 -or [int]$gqP.playerData.silk -lt 11) {
                throw "Dual Perfect Parry did not award +1 silk to both peers: Host=$($hqP.playerData.silk) Guest=$($gqP.playerData.silk)"
            }
            $parryOk = $true
            break
        }
    }
    if (!$parryOk) { throw 'Dual Perfect Parry did not trigger and strike Lace Boss1 within 12 attempts.' }
    $results.Add('[PASS] 8/9 双人完美格挡 (Dual Perfect Parry: dual reward +1 silk each + authoritative counter-strike)')
    Pause-View

    # Verify zero CoopActions runtime exceptions across both Host & Guest logs!
    foreach ($p in @($HostProfile, $GuestProfile)) {
        $bad = @(Select-String -LiteralPath $manifests[$p].liveBepInExLog -Pattern 'SilkConnect CoopActions.*(Error|Exception)|CoopActions.*Exception|MissingReferenceException')
        if ($bad.Count -gt 0) { throw "Runtime exception in $p log: $($bad[0].Line)" }
    }

    Write-Host "`n================ ALL 9 PHASE 2 & 3 PRIORITY-1 LIVE COMBAT TESTS PASSED ================"
    Write-Host "Build: SilkConnect=$pluginSha | Harness=$harnessSha | CoopActions=$expSha"
    foreach ($r in $results) { Write-Host "  $r" }
}
finally {
    if (!$KeepOpen) {
        foreach ($p in $started) {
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
