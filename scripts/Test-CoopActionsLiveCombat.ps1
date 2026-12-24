<#
.SYNOPSIS
    Visible dual-client live test for SilkConnect.CoopActions daily co-op actions (non-G-key)
    and live enemy / Boss combat closure (SilkConnect 0.2.5+ / Silksong 1.1.33502).
.DESCRIPTION
    Launches two visible normal 1280x720 default-muted (F7 focus audio toggle) game windows on the
    fixed Host and Guest slots with -BossRanking enabled, snapshots & restores isolated saves via
    before-test.dat, and verifies 7 real-gameplay scenarios live:

    Act I - Tut_02 terrace & Bone_03 live Bone Goomba Large:
      1. 互相碰针 (Friendly Needle Clash): facing horizontal slashes trigger spark/audio, 0 HP lost, 0 silk gained.
      2. 合奏共鸣 (Needolin Duet): dual Needolin performance within 5u links on both peers.
      3. 救援茧蠕动 + 轻蹦/晃动 + 破茧演出 (Rescue Cocoon Crawl, Hop/Wiggle & Rebirth): downed Guest crawls
         right (verified on Host's SilkConnectRescueCocoon_* position), hops & wiggles across the wire,
         and triggers dual-side rebirth bursts when rescued by Host's native needle slash.
      4. 双面绣实战夹击 (Double Stitch vs live Bone_03 Bone Goomba Large): Host Pale Nails + Guest opposite-flank
         Thread Storm flanking a live 30 HP Bone Goomba Large triggers DoubleStitch and authoritative 4/4/6 cuts.

    Act II - Bone_East_12 Lace Boss1 (entered natively via Bone_East_01 -> Bone_East_12 left1, full 250 HP):
      5. 双生蚕茧实战挡伤 (Twin Cocoon Live Shared Shield): un-invincible Host & Guest bind next to Lace Boss1;
         real DamageHero hit is absorbed by the shared shield (granted=True / shieldBroken).
      6. 风暴共御真挡击反三刀 (Storm Guard Live Melee Counter): Host Thread Storm + Guest Cross Stitch
         intercepts Lace Boss1's real parriable sword slash (canClashTink=true) and executes counter-slashes.
      7. Boss 房组合技权威结算 + 双端血量零分叉 + F1 伤害榜 (Boss Authority & Ranking Closure): Twin Storm
         & Rune Surge strike Lace Boss1 through SilkConnectApi.Combat.TryApplyCoopDamage;
         verifies Host HP == Guest HP and [ranking] credits both SilkHost and SilkGuest.
#>
[CmdletBinding()]
param(
    [string]$SilkConnectRepo = '',
    [string]$HostProfile = 'Host',
    [string]$GuestProfile = 'Guest',
    [ValidateRange(1024, 65535)][int]$Port = 27297,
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

function Wait-LogSince([string]$profile, [string]$pattern, [int]$timeoutSeconds = 20) {
    $manifest = $manifests[$profile]
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSeconds)
    do {
        if (!(Get-Process -Id $manifest.pid -ErrorAction SilentlyContinue)) {
            throw "Profile $profile exited early. Log: $($manifest.liveBepInExLog)"
        }
        $hit = Find-LogSince $profile $pattern
        if ($hit) { return $hit }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing evidence in $profile (since line $($logOffsets[$profile])) for '$pattern'. Log: $($manifest.liveBepInExLog)"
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

function Send-RoomChat([string]$profile, [string]$text) {
    $null = Invoke-RoomRpc $manifests[$profile] 'legacy' @{ target = '@room-chat'; argument = $text } 20
}

function Equip-Skills([string]$hostSkill, [string]$guestSkill, [bool]$invincible = $true, [int]$health = 7) {
    $hState = @{
        crest  = @{ id = 'Hunter'; tools = @{ '3' = $hostSkill } }
        stats  = @{ masks = 7; health = $health; extraSilk = 9; silk = 18 }
        cheats = @{ invincible = $invincible }
    }
    $gState = @{
        crest  = @{ id = 'Hunter'; tools = @{ '3' = $guestSkill } }
        stats  = @{ masks = 7; health = $health; extraSilk = 9; silk = 18 }
        cheats = @{ invincible = $invincible }
    }
    Apply-BothStates $hState $gState
}

function Build-MoveSteps([double]$curX, [double]$targetX, [string]$faceDir) {
    $steps = [Collections.Generic.List[hashtable]]::new()
    $dx = $targetX - $curX
    if ([Math]::Abs($dx) -gt 0.45) {
        if ($dx -gt 0) {
            $steps.Add(@{ ms = 3200; keys = @('Right'); stopWhen = @{ xGte = [Math]::Round($targetX, 2) } })
        } else {
            $steps.Add(@{ ms = 3200; keys = @('Left');  stopWhen = @{ xLte = [Math]::Round($targetX, 2) } })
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
    Write-Host ("  Positions ({0}) -> Host x={1:F2}, Guest x={2:F2}" -f $sceneName, [double]$hq2.hero.x, [double]$gq2.hero.x)
}

function Run-PairInput([string]$sceneName, [array]$hostSteps, [array]$guestSteps, [int]$timeoutSec = 25) {
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $manifests[$HostProfile];  Method = 'input.route'; Params = @{ scene = $sceneName; steps = $hostSteps };  TimeoutSeconds = $timeoutSec },
        @{ RunData = $manifests[$GuestProfile]; Method = 'input.route'; Params = @{ scene = $sceneName; steps = $guestSteps }; TimeoutSeconds = $timeoutSec }
    )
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

    # Clear independent traversal gate fixture, keep Boss encounter gates and entry 100% native.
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

function Read-Lace([string]$profile) {
    $q = Query-Client $profile @{ nameRegex = '^Lace Boss1$'; components = @('HealthManager', 'PlayMakerFSM'); includeInactive = $true; limit = 2 }
    if (@($q.objects).Count -lt 1) { return $null }
    return $q.objects[0]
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
        & $debug -Profile $cfg.Profile -Load -Slot $cfg.SaveSlot | Out-Host
        Wait-LogSince $cfg.Profile 'event=hero\.ready .*ready=true' 25 | Out-Host

        # Pre-unlock all 6 Silk Skills + Needolin + movement abilities + bindCutscenePlayed=true BEFORE joining.
        $baseUnlock = @{
            abilities   = @{
                'Swift Step' = $true; 'Needolin' = $true; 'Drifter''s Cloak' = $true;
                'Faydown Cloak' = $true; 'Cling Grip' = $true
            }
            silkSkills  = @('Silkspear', 'Thread Storm', 'Cross Stitch', 'Sharpdart', 'Rune Rage', 'Pale Nails')
            crest       = @{ id = 'Hunter'; tools = @{ '3' = 'Thread Sphere' } }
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

    Write-Host "`n================ ACT I: DAILY CO-OP ACTIONS & LIVE CRAWLER (Tut_02) ================"
    Write-Host "Tip: Focus either game window and press F7 to toggle live game audio."

    # -------------------------------------------------------------------------
    # [1/7] 互相碰针 (Friendly Needle Clash)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [1/7] 互相碰针 (Friendly Needle Clash) ==="
    Apply-BothStates @{ stats = @{ health = 5; silk = 6 }; cheats = @{ invincible = $false } } `
                     @{ stats = @{ health = 5; silk = 6 }; cheats = @{ invincible = $false } }
    Start-Sleep -Milliseconds 400
    $clashEvidence = $null
    $hBefore = $null; $gBefore = $null
    $clashSteps = @(
        @{ ms = 140; keys = @('Attack') }, @{ ms = 360; keys = @() },
        @{ ms = 140; keys = @('Attack') }, @{ ms = 360; keys = @() },
        @{ ms = 140; keys = @('Attack') }, @{ ms = 250; keys = @() }
    )
    for ($cTry = 1; $cTry -le 2; $cTry++) {
        Position-Pair 'Tut_02' -hostX 135.5 -guestX 138.8 -hostFace 'Right' -guestFace 'Left'
        $hBefore = (Query-Client $HostProfile @{ playerDataFields = @('health', 'silk') }).playerData
        $gBefore = (Query-Client $GuestProfile @{ playerDataFields = @('health', 'silk') }).playerData
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Run-PairInput 'Tut_02' $clashSteps $clashSteps
        $clashEvidence = Find-LogSince $HostProfile '\[coop-actions\] friendly-clash\.(hit|remote)'
        if (!$clashEvidence) { $clashEvidence = Find-LogSince $GuestProfile '\[coop-actions\] friendly-clash\.(hit|remote)' }
        if ($clashEvidence) { break }
    }
    if (!$clashEvidence) { $clashEvidence = Wait-LogSince $GuestProfile '\[coop-actions\] friendly-clash\.(hit|remote)' 4 }
    Write-Host $clashEvidence
    $hAfter = (Query-Client $HostProfile @{ playerDataFields = @('health', 'silk') }).playerData
    $gAfter = (Query-Client $GuestProfile @{ playerDataFields = @('health', 'silk') }).playerData
    if ([int]$hAfter.health -ne [int]$hBefore.health -or [int]$gAfter.health -ne [int]$gBefore.health) {
        throw "Friendly clash damaged a player! Host=$($hBefore.health)->$($hAfter.health) Guest=$($gBefore.health)->$($gAfter.health)"
    }
    if ([int]$hAfter.silk -ne [int]$hBefore.silk -or [int]$gAfter.silk -ne [int]$gBefore.silk) {
        throw "Friendly clash granted silk! Host=$($hBefore.silk)->$($hAfter.silk) Guest=$($gBefore.silk)->$($gAfter.silk)"
    }
    $results.Add('[PASS] 1/7 互相碰针 (Friendly Needle Clash: 0 dmg, 0 silk)')
    Pause-View

    # -------------------------------------------------------------------------
    # [2/7] 合奏共鸣 (Needolin Duet)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [2/7] 合奏共鸣 (Needolin Duet) ==="
    Apply-BothStates @{ stats = @{ health = 7; silk = 18 }; cheats = @{ invincible = $true } } `
                     @{ stats = @{ health = 7; silk = 18 }; cheats = @{ invincible = $true } }
    Position-Pair 'Tut_02' -hostX 136.0 -guestX 139.0 -hostFace 'Right' -guestFace 'Left'
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Run-PairInput 'Tut_02' `
        @(@{ ms = 1800; keys = @('Needolin') }, @{ ms = 200; keys = @() }) `
        @(@{ ms = 1800; keys = @('Needolin') }, @{ ms = 200; keys = @() })
    Wait-LogSince $HostProfile  '\[coop-actions\] duet\.active links=1 performers=2' 10 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] duet\.active links=1 performers=2' 10 | Out-Host
    $results.Add('[PASS] 2/7 合奏共鸣 (Needolin Duet: dual-side link verified)')
    Pause-View

    # -------------------------------------------------------------------------
    # [3/7] 救援茧蠕动 + 轻蹦/晃动 + 破茧演出 (Rescue Cocoon Crawl + Nudge + Rebirth)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [3/7] 救援茧蠕动 + 轻蹦/晃动 + 破茧演出 (Rescue Cocoon Crawl + Rebirth) ==="
    Position-Pair 'Tut_02' -hostX 135.5 -guestX 138.0 -hostFace 'Right' -guestFace 'Right'
    Apply-HeroState $GuestProfile 2 @{ cheats = @{ invincible = $false }; stats = @{ health = 1; silk = 9 } }
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-RoomChat $GuestProfile '/screscue probe damage 10 1'
    Wait-LogSince $GuestProfile '\[rescue\] client\.down serial=1 scene=Tut_02' 15 | Out-Host
    Wait-LogSince $HostProfile  '\[rescue\] server\.down .*serial=1 scene=Tut_02 life=Down' 15 | Out-Host
    Start-Sleep -Milliseconds 500

    $cocoonBefore = (Query-Client $HostProfile @{ nameRegex = '^SilkConnectRescueCocoon_' }).objects | Select-Object -First 1
    if (!$cocoonBefore) { throw 'Rescue cocoon did not spawn on Host.' }
    $cocoonX0 = [double]$cocoonBefore.x
    Write-Host ("  Cocoon initial X on Host = {0:F2}" -f $cocoonX0)

    # Downed Guest crawls right, hops (Up), and wiggles (Attack)
    $null = Invoke-RoomRpc $manifests[$GuestProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 900; keys = @('Right') }, @{ ms = 150; keys = @() },
        @{ ms = 150; keys = @('Up') },    @{ ms = 320; keys = @() },
        @{ ms = 150; keys = @('Attack') },@{ ms = 320; keys = @() }
    ) } 20
    Wait-LogSince $GuestProfile '\[coop-actions\] cocoon\.crawl ' 10 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] cocoon\.nudge .*kind=Hop' 10 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] cocoon\.nudge .*kind=Wiggle' 10 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] cocoon\.remoteNudge .*kind=Hop' 10 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] cocoon\.remoteNudge .*kind=Wiggle' 10 | Out-Host

    Start-Sleep -Milliseconds 350
    $cocoonAfter = (Query-Client $HostProfile @{ nameRegex = '^SilkConnectRescueCocoon_' }).objects | Select-Object -First 1
    $cocoonX1 = [double]$cocoonAfter.x
    Write-Host ("  Cocoon crawled X on Host = {0:F2} -> {1:F2} (delta={2:F2})" -f $cocoonX0, $cocoonX1, ($cocoonX1 - $cocoonX0))
    if (($cocoonX1 - $cocoonX0) -lt 0.25) {
        throw "Cocoon did not visibly move right on Host (delta=$($cocoonX1 - $cocoonX0))."
    }

    # Host rescues Guest via native needle slash -> triggers Rebirth burst on BOTH peers!
    Send-RoomChat $HostProfile '/screscue probe slash'
    Wait-LogSince $HostProfile '\[rescue\] server\.cocoonStruck .*serial=1' 10 | Out-Host
    Start-Sleep -Milliseconds 350
    Send-RoomChat $HostProfile '/screscue probe slash'
    Wait-LogSince $GuestProfile '\[rescue\] client\.revived kind=needle serial=1' 12 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] cocoon\.rebirth .*local=True' 10 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] cocoon\.rebirth .*local=False' 10 | Out-Host
    $null = Invoke-RoomRpc $manifests[$GuestProfile] 'wait.until' @{ timeoutMs = 12000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 18
    $results.Add('[PASS] 3/7 救援茧蠕动 + 轻蹦/晃动 + 破茧演出 (Cocoon Crawl, Nudge & Rebirth)')
    Pause-View

    # -------------------------------------------------------------------------
    # [4/7] 双面绣实战夹击 (Double Stitch vs live Bone_03 Bone Goomba Large — 30 HP, awake, ground-locked, chest-height!)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [4/7] 双面绣实战夹击 (Double Stitch vs live Bone_03 Bone Goomba Large) ==="
    Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                     @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }
    $null = Invoke-RoomRpc $manifests[$HostProfile]  'legacy' @{ target = 'Bone_03'; argument = 'left4'; slot = 1 } 40
    $null = Invoke-RoomRpc $manifests[$GuestProfile] 'legacy' @{ target = 'Bone_03'; argument = 'left4'; slot = 2 } 40
    $null = Invoke-RoomRpc $manifests[$HostProfile]  'wait.until' @{ timeoutMs = 15000; scene = 'Bone_03'; ready = $true; heroCanInput = $true } 20
    $null = Invoke-RoomRpc $manifests[$GuestProfile] 'wait.until' @{ timeoutMs = 15000; scene = 'Bone_03'; ready = $true; heroCanInput = $true } 20
    Start-Sleep -Milliseconds 600
    # Host casts Pale Nails (0ms lag between authoritative enemy ctr and hitPoint pt!) while Guest casts Thread Storm on the opposite flank!
    Equip-Skills 'Silk Boss Needle' 'Thread Sphere' -invincible $true -health 7

    $doubleStitchOk = $false
    for ($try = 1; $try -le 4; $try++) {
        $qBugs = Query-Client $HostProfile @{ nameRegex = '^Bone Goomba Large'; components = @('HealthManager'); limit = 8 }
        $bug = $qBugs.objects | Where-Object {
            $_.health -and !$_.health.dead -and [int]$_.health.hp -ge 6 -and [double]$_.y -ge 33.0 -and [double]$_.y -le 42.0
        } | Select-Object -First 1
        if (!$bug) {
            if ($try -lt 4) {
                Write-Host "  Bone Goomba Large died on previous attempt; cycling Tut_02 -> Bone_03/left4 to respawn..."
                $null = Invoke-RoomRpc $manifests[$HostProfile]  'legacy' @{ target = 'Tut_02'; argument = 'right1'; slot = 1 } 40
                $null = Invoke-RoomRpc $manifests[$GuestProfile] 'legacy' @{ target = 'Tut_02'; argument = 'right1'; slot = 2 } 40
                $null = Invoke-RoomRpc $manifests[$HostProfile]  'wait.until' @{ timeoutMs = 15000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 20
                $null = Invoke-RoomRpc $manifests[$GuestProfile] 'wait.until' @{ timeoutMs = 15000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 20
                $null = Invoke-RoomRpc $manifests[$HostProfile]  'legacy' @{ target = 'Bone_03'; argument = 'left4'; slot = 1 } 40
                $null = Invoke-RoomRpc $manifests[$GuestProfile] 'legacy' @{ target = 'Bone_03'; argument = 'left4'; slot = 2 } 40
                $null = Invoke-RoomRpc $manifests[$HostProfile]  'wait.until' @{ timeoutMs = 15000; scene = 'Bone_03'; ready = $true; heroCanInput = $true } 20
                $null = Invoke-RoomRpc $manifests[$GuestProfile] 'wait.until' @{ timeoutMs = 15000; scene = 'Bone_03'; ready = $true; heroCanInput = $true } 20
                Start-Sleep -Milliseconds 500
                Equip-Skills 'Silk Boss Needle' 'Thread Sphere' -invincible $true -health 7
                continue
            }
            $diag = ($qBugs.objects | ForEach-Object { "$($_.name)($([Math]::Round([double]$_.x,1)),$([Math]::Round([double]$_.y,1)) hp=$($_.health.hp) dead=$($_.health.dead))" }) -join ', '
            throw "No live Bone Goomba Large found in Bone_03/left4 for Double Stitch. Found: $diag"
        }
        $tx0 = [double]$bug.x
        # Bone_03/left4 exact verified geometry (Run 68-71):
        # Upper ledge (0..10, y=37), vertical step wall at x=10.0, lower floor (10..15, y=35).
        # Host(Nails) at hx0=6.3 (lands ~7.05 -> flatter dir=(+0.93,-0.35) so idx=1 & idx=2 always flank while beetle has >15 HP,
        # and LoS clears (10.0,37.0) by +0.46u) and Guest(Storm) at gx0=12.80 (lands ~12.22, RIGHT of ctr=11.32 so Thread Storm pins
        # Bone Goomba Large against x=10.0 wall -> dist=2.30u <= 2.50u, angle <= 50deg, rel=Free, clear=True, flanks=True!).
        $hx0 = 6.3; $hFace = 'Right'
        $gx0 = 12.80; $gFace = 'Left'
        Write-Host ("  Attempt {0}: target={1} hp={2} pos=({3:F2},{4:F2}), Host(Nails)={5:F2}, Guest(Storm)={6:F2}" -f $try, $bug.name, $bug.health.hp, $tx0, [double]$bug.y, $hx0, $gx0)
        Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                         @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }
        Position-Pair 'Bone_03' -hostX $hx0 -guestX $gx0 -hostFace $hFace -guestFace $gFace
        Mark-Log $HostProfile; Mark-Log $GuestProfile

        # 1) Host casts Pale Nails rightward (hits at ~1.38..1.58s with 0ms lag between authoritative ctr & pt!)
        $nailWatch = [Diagnostics.Stopwatch]::StartNew()
        $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Bone_03'; steps = @(
            @{ ms = 160; keys = @('QuickCast') }, @{ ms = 40; keys = @() }
        ) } 15

        # 2) At t=1040ms, Guest opens 4-pulse Thread Storm in place at x~12.22 (active by ~1260ms, 120ms before idx=1 hits, keeping beetle alive >> 50ms!)
        $remainMs = 1040 - [int]$nailWatch.ElapsedMilliseconds
        if ($remainMs -gt 20) { Start-Sleep -Milliseconds $remainMs }
        $stormSteps = @(
            @{ ms = 150; keys = @('QuickCast') }, @{ ms = 120; keys = @() },
            @{ ms = 150; keys = @('QuickCast') }, @{ ms = 120; keys = @() },
            @{ ms = 150; keys = @('QuickCast') }, @{ ms = 120; keys = @() },
            @{ ms = 150; keys = @('QuickCast') }, @{ ms = 800; keys = @() }
        )
        $null = Invoke-RoomRpc $manifests[$GuestProfile] 'input.route' @{ scene = 'Bone_03'; steps = $stormSteps } 20

        $dsBegin = Find-LogSince $HostProfile '\[coop-actions\] combo\.begin form=DoubleStitch'
        $dsBurst = Find-LogSince $HostProfile '\[coop-actions\] double-stitch\.burst'
        if ($dsBegin -and $dsBurst) {
            Write-Host $dsBegin
            Write-Host $dsBurst
            $doubleStitchOk = $true
            break
        }
    }
    if (!$doubleStitchOk) { throw 'Double Stitch did not trigger and burst against live Bone_03 Bone Goomba Large within 4 attempts.' }
    $results.Add('[PASS] 4/7 双面绣实战夹击 (Double Stitch flanked live Bone_03 Bone Goomba Large + authoritative cuts)')
    Pause-View

    # =========================================================================
    # ACT II: NATIVE LACE BOSS1 ARENA (Bone_East_01 -> Bone_East_12 left1)
    # =========================================================================
    Write-Host "`n================ ACT II: NATIVE LACE BOSS1 LIVE COMBAT (Bone_East_12) ================"
    # Set silk=0 during native entry so QuickCast dialogue-skip pulses never cast Thread Storm on Lace before Act II begins!
    Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 0 } } `
                     @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 0 } }
    Write-Host "  Entering Bone_East_12 via native Docks transition (Host first for Boss authority, then Guest)..."
    Enter-LaceNative $HostProfile 1
    Enter-LaceNative $GuestProfile 2
    Start-Sleep -Milliseconds 1000
    Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                     @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }

    $laceH0 = Read-Lace $HostProfile
    $laceG0 = Read-Lace $GuestProfile
    if (!$laceH0 -or !$laceG0) { throw 'Lace Boss1 not found on both peers in Bone_East_12.' }
    Write-Host ("  Lace Boss1 live -> Host hp={0} x={1:F2}, Guest hp={2} x={3:F2}" -f $laceH0.health.hp, [double]$laceH0.x, $laceG0.health.hp, [double]$laceG0.x)

    # -------------------------------------------------------------------------
    # [5/7] 双生蚕茧实战挡伤 (Twin Cocoon Shared Shield vs Lace Boss1)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [5/7] 双生蚕茧实战挡伤 (Twin Cocoon Shared Shield vs Lace Boss1) ==="
    $shieldClaimed = $false
    for ($try = 1; $try -le 8; $try++) {
        $lace = Read-Lace $HostProfile
        $bx = [Math]::Max(91.0, [Math]::Min(104.0, [double]$lace.x))
        # Stand ~1.9u off Lace (and safely away from the right edge) so Bind starts cleanly before she lunges in!
        $hx = $bx - 1.9
        $gx = $bx + 1.9
        Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 4; silk = 18 } } `
                         @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 4; silk = 18 } }
        Position-Pair 'Bone_East_12' -hostX $hx -guestX $gx -hostFace 'Right' -guestFace 'Left'
        Apply-BothStates @{ cheats = @{ invincible = $false }; stats = @{ masks = 7; health = 4; silk = 18 } } `
                         @{ cheats = @{ invincible = $false }; stats = @{ masks = 7; health = 4; silk = 18 } }
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Run-PairInput 'Bone_East_12' `
            @(@{ ms = 220; keys = @('Cast') }, @{ ms = 1800; keys = @() }) `
            @(@{ ms = 220; keys = @('Cast') }, @{ ms = 1800; keys = @() })
        $claimLog = Find-LogSince $HostProfile '\[coop-actions\] twin-cocoon\.(hostClaim .*granted=True|shieldBroken .*brokenSide=[12]|burst .*brokenSide=[12])'
        if ($claimLog) {
            Write-Host $claimLog
            $shieldClaimed = $true
            break
        }
        Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 4; silk = 18 } } `
                         @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 4; silk = 18 } }
    }
    if (!$shieldClaimed) { throw 'Twin Cocoon live shared shield did not absorb a Lace Boss1 hit.' }
    Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                     @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }
    $results.Add('[PASS] 5/7 双生蚕茧实战挡伤 (Twin Cocoon Shared Shield absorbed real Lace Boss1 hit)')
    Pause-View

    # -------------------------------------------------------------------------
    # [6/7] 风暴共御真挡击反三刀 (Storm Guard Real Melee Counter-Slash vs Lace Boss1)
    # -------------------------------------------------------------------------
    Write-Host "`n=== [6/7] 风暴共御真挡击反三刀 (Storm Guard Live Melee Counter vs Lace Boss1) ==="
    Equip-Skills 'Thread Sphere' 'Parry' -invincible $true -health 7
    $stormGuardCounterOk = $false
    for ($try = 1; $try -le 12; $try++) {
        $lace = Read-Lace $HostProfile
        if (!$lace -or $lace.health.dead -or [int]$lace.health.hp -le 0) { throw 'Lace died before Storm Guard counter.' }
        $bx = [Math]::Max(90.5, [Math]::Min(105.0, [double]$lace.x))
        # Stand ~1.35u off Lace on both sides (2.7u apart <= 6u) while invincible during positioning & windup-wait
        # so Lace NEVER pre-hits/staggers either player or puts them in 1.3s damage i-frames before StormGuard opens!
        $hx = [Math]::Max(88.5, $bx - 1.35)
        $gx = [Math]::Min(107.0, $bx + 1.35)
        Write-Host ("  Attempt {0}: Lace x={1:F2}, Host(Storm)={2:F2}, Guest(Parry)={3:F2}" -f $try, $bx, $hx, $gx)
        Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                         @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }
        Position-Pair 'Bone_East_12' -hostX $hx -guestX $gx -hostFace 'Right' -guestFace 'Left'

        # Stay invincible while waiting up to 3.5s for Lace's real fast melee windup (not J Slash air jump or Counter Stance!)
        $waitWindup = [DateTime]::UtcNow.AddMilliseconds(3500)
        $laceState = ''
        $laceHitReady = $false
        do {
            $lPoll = Read-Lace $HostProfile
            $ctrl = if ($lPoll) { $lPoll.fsms | Where-Object name -ceq 'Control' | Select-Object -First 1 } else { $null }
            $laceState = if ($ctrl) { [string]$ctrl.state } else { '' }
            if ($laceState -match '^(Charge Antic|ComboSlash 1|Hop To Charge|Hop To Combo|CrossSlash Antic|RapidSlash Charge|Downstab Antic)$') {
                $laceHitReady = $true
                break
            }
            Start-Sleep -Milliseconds 50
        } while ([DateTime]::UtcNow -lt $waitWindup)

        # Charge Antic / CrossSlash lunge covers ~10u straight through us; only skip if Lace is out of attack reach!
        $lNow = Read-Lace $HostProfile
        $maxReach = if ($laceState -match '^(Charge Antic|Hop To Charge|CrossSlash Antic)$') { 11.0 } else { 5.2 }
        if ($lNow -and [Math]::Abs([double]$lNow.x - $bx) -gt $maxReach) {
            Write-Host ("    Lace out of reach at x={0:F2} (state='{1}', maxReach={2}); re-centering..." -f [double]$lNow.x, $laceState, $maxReach)
            continue
        }
        Write-Host "    Triggering StormGuard on Lace state='$laceState' (matched=$laceHitReady)"
        # Turn off invincibility RIGHT as the melee swing starts so players have zero prior damage i-frames!
        Apply-BothStates @{ cheats = @{ invincible = $false }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                         @{ cheats = @{ invincible = $false }; stats = @{ masks = 7; health = 7; silk = 18 } }
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        # Host starts extended Thread Storm at t=0ms (AirSphere Attack begins ~220ms);
        # Guest starts Cross Stitch (Parry) at t=+240ms so wind.At <= stitch.At holds 100% (opens 0.8s StormGuard window)!
        Run-PairInput 'Bone_East_12' `
            @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 1100; keys = @() }) `
            @(@{ ms = 240; keys = @() }, @{ ms = 180; keys = @('QuickCast') }, @{ ms = 1500; keys = @() })
        $sgCounter = Find-LogSince $HostProfile '\[coop-actions\] storm-guard\.counter'
        $sgSlash   = Find-LogSince $HostProfile '\[coop-actions\] storm-guard\.slash'
        if ($sgCounter -and $sgSlash) {
            Write-Host $sgCounter
            Write-Host $sgSlash
            $stormGuardCounterOk = $true
            break
        }
    }
    if (!$stormGuardCounterOk) { throw 'Storm Guard did not intercept a real Lace Boss1 melee slash and execute counter-cuts within 12 attempts.' }
    Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                     @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }
    $results.Add('[PASS] 6/7 风暴共御真挡击反三刀 (Storm Guard intercepted Lace Boss1 sword + follow-up slashes)')
    Pause-View

    # -------------------------------------------------------------------------
    # [7/7] Boss 房组合技权威结算 + 双端血量零分叉 + F1 伤害榜
    # -------------------------------------------------------------------------
    Write-Host "`n=== [7/7] Boss 房组合技权威结算 + 双端血量零分叉 + F1 伤害榜 (Lace Boss1) ==="
    Apply-BothStates @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } } `
                     @{ cheats = @{ invincible = $true }; stats = @{ masks = 7; health = 7; silk = 18 } }
    $hpInitialBoss = [int]$laceH0.health.hp
    $laceBefore = Read-Lace $HostProfile
    $hpBeforeBoss = if (!$laceBefore -or $laceBefore.health.dead) { 0 } else { [int]$laceBefore.health.hp }
    Write-Host "  Lace Boss1 HP: entry=$hpInitialBoss, before barrage=$hpBeforeBoss"

    if ($hpBeforeBoss -gt 0) {
        # Execute Twin Storm right on Lace Boss1
        Equip-Skills 'Thread Sphere' 'Thread Sphere' -invincible $true -health 7
        $bx = [Math]::Max(89.0, [Math]::Min(107.0, [double](Read-Lace $HostProfile).x))
        Position-Pair 'Bone_East_12' -hostX ($bx - 1.2) -guestX ($bx + 1.2) -hostFace 'Right' -guestFace 'Left'
        Run-PairInput 'Bone_East_12' `
            @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 1200; keys = @() }) `
            @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 1200; keys = @() })

        $laceMid = Read-Lace $HostProfile
        if ($laceMid -and !$laceMid.health.dead -and [int]$laceMid.health.hp -gt 0) {
            # Execute Rune Surge (Thread Storm + Silk Bomb) right on Lace Boss1
            Equip-Skills 'Thread Sphere' 'Silk Bomb' -invincible $true -health 7
            $bx = [Math]::Max(89.0, [Math]::Min(107.0, [double]$laceMid.x))
            Position-Pair 'Bone_East_12' -hostX ($bx - 1.0) -guestX ($bx + 1.5) -hostFace 'Right' -guestFace 'Left'
            Run-PairInput 'Bone_East_12' `
                @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 2500; keys = @() }) `
                @(@{ ms = 180; keys = @() }, @{ ms = 180; keys = @('QuickCast') }, @{ ms = 2600; keys = @() })
        }
        Start-Sleep -Milliseconds 800
    }

    $comboHitLine = Select-String -LiteralPath $manifests[$HostProfile].liveBepInExLog -Pattern '\[coop-actions\] combo\.hit enemy=Lace Boss1' | Select-Object -Last 1
    if (!$comboHitLine) { throw 'No authoritative [coop-actions] combo.hit enemy=Lace Boss1 recorded!' }
    Write-Host "  $($comboHitLine.Line)"

    # Verify Boss HP decreased from entry AND Host HP == Guest HP (zero authority divergence!)
    $hpSynced = $false
    $hostBossHp = -1; $guestBossHp = -1
    $deadlineHp = [DateTime]::UtcNow.AddSeconds(8)
    do {
        $lh = Read-Lace $HostProfile
        $lg = Read-Lace $GuestProfile
        $hostBossHp  = if (!$lh -or $lh.health.dead) { 0 } else { [int]$lh.health.hp }
        $guestBossHp = if (!$lg -or $lg.health.dead) { 0 } else { [int]$lg.health.hp }
        if ($hostBossHp -lt $hpInitialBoss -and $hostBossHp -eq $guestBossHp) {
            $hpSynced = $true; break
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadlineHp)
    if (!$hpSynced) {
        throw "Boss HP did not sync cleanly! initial=$hpInitialBoss host=$hostBossHp guest=$guestBossHp"
    }
    Write-Host "  [PASS] Lace Boss1 HP settled identically on both peers: $hpInitialBoss -> Host=$hostBossHp, Guest=$guestBossHp"

    # Verify F1 Boss Ranking credited BOTH SilkHost and SilkGuest!
    $rankingLine = Select-String -LiteralPath $manifests[$HostProfile].liveBepInExLog -Pattern '\[ranking\] epoch=' | Select-Object -Last 1
    if (!$rankingLine -or $rankingLine.Line -notmatch 'SilkHost=(\d+)' -or $rankingLine.Line -notmatch 'SilkGuest=(\d+)') {
        throw "Boss ranking log did not include both SilkHost and SilkGuest. Last: $($rankingLine.Line)"
    }
    $hostDmg = [int]([regex]::Match($rankingLine.Line, 'SilkHost=(\d+)').Groups[1].Value)
    $guestDmg = [int]([regex]::Match($rankingLine.Line, 'SilkGuest=(\d+)').Groups[1].Value)
    Write-Host "  $($rankingLine.Line)"
    if ($hostDmg -le 0 -or $guestDmg -le 0) {
        throw "Expected both SilkHost ($hostDmg) and SilkGuest ($guestDmg) > 0 in Boss ranking!"
    }
    $results.Add("[PASS] 7/7 Boss 房权威结算 + 双端血量同步 ($hpInitialBoss -> $hostBossHp) + F1 伤害榜 (SilkHost=$hostDmg, SilkGuest=$guestDmg)")

    foreach ($p in @($HostProfile, $GuestProfile)) {
        $bad = @(Select-String -LiteralPath $manifests[$p].liveBepInExLog -Pattern 'SilkConnect CoopActions.*(Error|Exception)|CoopActions.*Exception')
        if ($bad.Count -gt 0) { throw "Runtime exception in $p log: $($bad[0].Line)" }
    }

    Write-Host "`n================ ALL 7 LIVE ACTIONS & BOSS COMBAT TESTS PASSED ================"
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
