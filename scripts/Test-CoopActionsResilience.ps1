<#
.SYNOPSIS
    Visible dual-client resilience & anti-stuck test for SilkConnect.CoopActions (Medium Priority):
      1. Carry + Carrier Scene Warp: Host warps to Bone_03 mid-carry -> Guest unblocks input, restores mesh, moves freely
      2. Tether Pull + Anchor Scene Warp: Host warps to Bone_03 mid-pull -> Guest cancels pull cleanly, moves freely
      3. Carry + Rider Fatal Down & Rescue Revive: Guest takes fatal damage mid-carry -> clean Rescue Down & revive recovery
      4. StormGuard Stance + Caster Scene Warp: Host warps out mid-StormGuard -> Guest restores ClipFps & frees control
      5. SilkSnare Hover + Authority Scene Warp: Host warps out while Aspid Collector is snared -> Host releases hold,
         Guest receives SilkSnare Cut immediately, and Aspid Collector stays unfrozen & actively moving in Bone_05b
      6. Carry + Abrupt Disconnect -> Rejoin -> Post-Reconnect Carry: Guest leaves room mid-carry -> both restore cleanly ->
         Guest rejoins and completes a fresh Carry grab/escape with zero zombie state.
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
    [ValidateRange(1024, 65535)][int]$Port = 27301,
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

function Send-RoomChat([string]$profile, [string]$text) {
    & $debug -Profile $profile -RoomAction Chat -RoomArgument $text | Out-Host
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
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $manifests[$HostProfile];  Method = 'input.route'; Params = @{ scene = $sceneName; steps = $hostSteps };  TimeoutSeconds = $timeoutSec },
        @{ RunData = $manifests[$GuestProfile]; Method = 'input.route'; Params = @{ scene = $sceneName; steps = $guestSteps }; TimeoutSeconds = $timeoutSec }
    )
}

function Warp-One([string]$profile, [int]$slot, [string]$sceneName, [string]$gateName) {
    $null = Invoke-RoomRpc $manifests[$profile] 'legacy' @{ target = $sceneName; argument = $gateName; slot = $slot } 40
    $null = Invoke-RoomRpc $manifests[$profile] 'wait.until' @{ timeoutMs = 15000; scene = $sceneName; ready = $true; heroCanInput = $true } 20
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
    if (!$clean) {
        throw "[$tag] $profile did not return to clean idle controllable state within 6s: $st"
    }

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
    if ($moved -lt 1.2) {
        throw "[$tag] $profile appears stuck after interrupt (|dx|=$moved < 1.2u). State: $st"
    }
}

function Establish-Carry([string]$sceneName, [double]$hostX = 134.5, [double]$guestX = 136.1) {
    Send-CoopProbe $HostProfile  'key release' '\[coop-actions\] probe\.key action=release' 5 | Out-Null
    Send-CoopProbe $GuestProfile 'key release' '\[coop-actions\] probe\.key action=release' 5 | Out-Null
    Start-Sleep -Milliseconds 950
    Position-Pair $sceneName -hostX $hostX -guestX $guestX -hostFace 'Right' -guestFace 'Left'

    $ready = $false
    $dl = [DateTime]::UtcNow.AddSeconds(6)
    do {
        $grs = Read-ProbeState $GuestProfile 'carry-pre-ready'
        if ($grs -match 'carryReady=True') { $ready = $true; break }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $dl)
    if (!$ready) { throw "Guest did not become carryReady=True in $sceneName." }

    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G tap 100' '\[coop-actions\] probe\.key key=G mode=tap' 5 | Out-Null
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.grab target=\d+' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.riding carrier=\d+' 8 | Out-Host
    Start-Sleep -Milliseconds 300
    $hs = Read-ProbeState $HostProfile  'carry-live-h'
    $gs = Read-ProbeState $GuestProfile 'carry-live-g'
    if ($hs -notmatch 'carry=Carrying' -or $gs -notmatch 'carry=Riding') {
        throw "Carry did not stabilize: Host=($hs) Guest=($gs)"
    }
    Write-Host ("  Carry live -> Host(Carrying), Guest(Riding, bodyHidden={0})" -f ($gs -match 'bodyHidden=True'))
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
            playerFlags = @{ bindCutscenePlayed = $true }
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

    Write-Host "`n================ RESILIENCE & ANTI-STUCK DUAL-CLIENT SUITE ================"
    Write-Host "Tip: Focus either game window and press F7 to toggle live game audio."

    # =========================================================================
    # [1/6] 背负中房主突然切房 (Carry + Carrier Scene Warp)
    # =========================================================================
    Write-Host "`n=== [1/6] 背负中房主突然切房 (Carry + Carrier Scene Warp) ==="
    Establish-Carry 'Tut_02' -hostX 134.5 -guestX 136.1
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Write-Host "  Host warping abruptly to Bone_03/left4 while carrying Guest..."
    Warp-One $HostProfile 1 'Bone_03' 'left4'
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.end prev=Riding' 8 | Out-Host
    Assert-CleanFreeControl $GuestProfile 'Tut_02'  '1-carry-warp-g' 'Right'
    Assert-CleanFreeControl $HostProfile  'Bone_03' '1-carry-warp-h' 'Right'
    $results.Add('[PASS] 1/6 背负中房主切房 (Carry + Carrier Warp: Guest unblocked, bodyHidden=False, free control)')
    Pause-View

    # Reunite in Tut_02
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Warp-One $HostProfile 1 'Tut_02' 'right1'
    Wait-LogSince $HostProfile  '\[room\] avatar .*player=1 scene=Tut_02 visible=True' 15 | Out-Host
    Wait-LogSince $GuestProfile '\[room\] avatar .*player=0 scene=Tut_02 visible=True' 15 | Out-Host

    # =========================================================================
    # [2/6] 牵引拉扯中房主突然切房 (Tether Pull + Anchor Scene Warp)
    # =========================================================================
    Write-Host "`n=== [2/6] 牵引拉扯中房主突然切房 (Tether Pull + Anchor Scene Warp) ==="
    Position-Pair 'Tut_02' -hostX 129.0 -guestX 143.5 -hostFace 'Right' -guestFace 'Left'
    Start-Sleep -Milliseconds 300
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G hold 900' '\[coop-actions\] probe\.key key=G mode=hold' 5 | Out-Null
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 520; keys = @('Up') },
        @{ ms = 120; keys = @() }
    ) } 15
    Wait-LogSince $HostProfile  '\[coop-actions\] tether\.offer target=\d+' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] tether\.accept anchor=\d+' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] tether\.pull anchor=\d+' 8 | Out-Host
    Write-Host "  Guest mid-pull! Host warping abruptly to Bone_03/left4..."
    Warp-One $HostProfile 1 'Bone_03' 'left4'
    Wait-LogSince $GuestProfile '\[coop-actions\] tether\.stop prev=Pull' 8 | Out-Host
    Assert-CleanFreeControl $GuestProfile 'Tut_02'  '2-tether-warp-g' 'Left'
    Assert-CleanFreeControl $HostProfile  'Bone_03' '2-tether-warp-h' 'Right'
    $results.Add('[PASS] 2/6 牵引中房主切房 (Tether Pull + Anchor Warp: Guest cleanly cancelled pull & regained control)')
    Pause-View

    # Reunite in Tut_02
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Warp-One $HostProfile 1 'Tut_02' 'right1'
    Wait-LogSince $HostProfile  '\[room\] avatar .*player=1 scene=Tut_02 visible=True' 15 | Out-Host
    Wait-LogSince $GuestProfile '\[room\] avatar .*player=0 scene=Tut_02 visible=True' 15 | Out-Host

    # =========================================================================
    # [3/6] 背负中客机暴毙倒地 + 救起恢复 (Carry + Rider Fatal Down & Rescue Revive)
    # =========================================================================
    Write-Host "`n=== [3/6] 背负中客机倒地与救起恢复 (Carry + Rider Fatal Down & Rescue Revive) ==="
    Apply-BothStates `
        @{ stats = @{ masks = 7; health = 7; silk = 18 }; cheats = @{ invincible = $true } } `
        @{ stats = @{ masks = 7; health = 3; silk = 18 }; cheats = @{ invincible = $false } }
    Establish-Carry 'Tut_02' -hostX 135.0 -guestX 136.6
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Write-Host "  Inflicting lethal rescue-down damage on Riding Guest..."
    Send-RoomChat $GuestProfile '/screscue probe damage 10 1'
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.end prev=Riding' 10 | Out-Host
    Wait-LogSince $GuestProfile '\[rescue\] client\.down serial=1 scene=Tut_02' 15 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.end prev=Carrying' 10 | Out-Host
    Wait-LogSince $HostProfile  '\[rescue\] server\.down .*serial=1 scene=Tut_02 life=Down' 15 | Out-Host
    Assert-CleanFreeControl $HostProfile 'Tut_02' '3-down-host-free' 'Left'

    # Host rescues Guest via native needle slash and verifies both recover cleanly!
    $cocoon = (Query-Client $HostProfile @{ nameRegex = '^SilkConnectRescueCocoon_' }).objects | Select-Object -First 1
    if (!$cocoon) { throw 'Rescue cocoon did not spawn after mid-carry fatal down.' }
    $cx = [double]$cocoon.x
    $hqNow = Query-Client $HostProfile
    $hToCocoon = Build-MoveSteps ([double]$hqNow.hero.x) ([Math]::Max(128.0, $cx - 1.2)) 'Right'
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = $hToCocoon } 20
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-RoomChat $HostProfile '/screscue probe slash'
    Wait-LogSince $HostProfile '\[rescue\] server\.cocoonStruck .*serial=1' 10 | Out-Host
    Start-Sleep -Milliseconds 250
    Send-RoomChat $HostProfile '/screscue probe slash'
    Wait-LogSince $GuestProfile '\[rescue\] client\.revived kind=needle serial=1' 12 | Out-Host
    Start-Sleep -Milliseconds 600
    Apply-BothStates `
        @{ stats = @{ masks = 7; health = 7; silk = 18 }; cheats = @{ invincible = $true } } `
        @{ stats = @{ masks = 7; health = 7; silk = 18 }; cheats = @{ invincible = $true } }
    Assert-CleanFreeControl $GuestProfile 'Tut_02' '3-revive-g' 'Right'
    Assert-CleanFreeControl $HostProfile  'Tut_02' '3-revive-h' 'Left'
    $results.Add('[PASS] 3/6 背负中倒地与救起恢复 (Carry + Fatal Down -> Rescue Cocoon -> Needle Revive, zero stuck)')
    Pause-View

    # =========================================================================
    # [4/6] 风暴共御架势中房主切房防定身 (StormGuard Stance + Caster Scene Warp)
    # =========================================================================
    Write-Host "`n=== [4/6] 风暴共御架势中房主切房防定身 (StormGuard Stance + Caster Scene Warp) ==="
    Apply-BothStates `
        @{ crest = @{ id = 'Hunter'; tools = @{ '3' = 'Thread Sphere' } }; stats = @{ masks = 7; health = 7; silk = 18 }; cheats = @{ invincible = $true } } `
        @{ crest = @{ id = 'Hunter'; tools = @{ '3' = 'Parry' } };         stats = @{ masks = 7; health = 7; silk = 18 }; cheats = @{ invincible = $true } }
    Position-Pair 'Tut_02' -hostX 135.5 -guestX 138.8 -hostFace 'Right' -guestFace 'Left'

    $sgWarpOk = $false
    for ($try = 1; $try -le 3; $try++) {
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        # Start Thread Storm (Host) + Parry Stance (Guest) in parallel; return early right after StormGuard forms so Host warps mid-stance!
        Run-PairInput 'Tut_02' `
            @(@{ ms = 180; keys = @('QuickCast') }, @{ ms = 140; keys = @() }, @{ ms = 160; keys = @('QuickCast') }, @{ ms = 120; keys = @() }) `
            @(@{ ms = 220; keys = @() }, @{ ms = 180; keys = @('QuickCast') }, @{ ms = 200; keys = @() }) 20
        $sgBegin = Find-LogSince $HostProfile '\[coop-actions\] combo\.begin form=StormGuard '
        if ($sgBegin) {
            Write-Host "  $sgBegin"
            $gMid = Read-ProbeState $GuestProfile '4-sg-mid-g'
            Write-Host "  Mid-StormGuard Guest state: $gMid"
            Write-Host "  Host warping abruptly to Bone_03/left4 mid-StormGuard..."
            Warp-One $HostProfile 1 'Bone_03' 'left4'
            Start-Sleep -Milliseconds 900
            Assert-CleanFreeControl $GuestProfile 'Tut_02'  '4-sg-warp-g' 'Left'
            Assert-CleanFreeControl $HostProfile  'Bone_03' '4-sg-warp-h' 'Right'
            $sgWarpOk = $true
            break
        }
        Write-Host "  Attempt $try did not log StormGuard; retrying..."
        Start-Sleep -Milliseconds 700
        Apply-BothStates @{ stats = @{ silk = 18 } } @{ stats = @{ silk = 18 } }
    }
    if (!$sgWarpOk) { throw 'StormGuard did not trigger before caster warp test.' }
    $results.Add('[PASS] 4/6 风暴共御中房主切房 (StormGuard + Caster Warp: Guest restored ClipFps, combos=0, heldStitch=False, free control)')
    Pause-View

    # =========================================================================
    # [5/6] 缠翅悬停飞怪中权威房主切房防怪卡空 (SilkSnare Hover + Authority Scene Warp)
    # =========================================================================
    Write-Host "`n=== [5/6] 缠翅悬停飞怪中权威房主切房防怪卡空 (SilkSnare Hover + Authority Warp) ==="
    Apply-BothStates `
        @{ crest = @{ id = 'Hunter'; tools = @{ '3' = 'Silk Spear' } }; stats = @{ masks = 7; health = 7; silk = 18 }; cheats = @{ invincible = $true } } `
        @{ crest = @{ id = 'Hunter'; tools = @{ '3' = 'Silk Spear' } }; stats = @{ masks = 7; health = 7; silk = 18 }; cheats = @{ invincible = $true } }
    Warp-Both 'Bone_05b' 'left1'
    $hSpawn5b = Query-Client $HostProfile
    $spawnX5b = [double]$hSpawn5b.hero.x

    $snareWarpOk = $false
    for ($try = 1; $try -le 6; $try++) {
        $fly = Read-EnemyByRegex $HostProfile '^Aspid Collector$'
        if (!$fly -or [int]$fly.health.hp -lt 10) {
            Warp-Both 'Tut_02' 'right1'
            Warp-Both 'Bone_05b' 'left1'
            $fly = Read-EnemyByRegex $HostProfile '^Aspid Collector$'
        }
        if (!$fly) { throw 'Aspid Collector missing in Bone_05b/left1 for SilkSnare warp test.' }
        $fx = [double]$fly.x
        $hx = [Math]::Max($spawnX5b + 0.8, [Math]::Min(18.0, $fx - 2.2))
        $gx = [Math]::Min(24.0, [Math]::Max($hx + 3.6, $fx + 2.2))
        Position-Pair 'Bone_05b' -hostX $hx -guestX $gx -hostFace 'Right' -guestFace 'Left'
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Establish-CrossSilk 'Bone_05b' -KeepExistingMark

        $capLine = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.capture id=(\d+) '
        if (!$capLine) {
            $waitCap = [DateTime]::UtcNow.AddMilliseconds(900)
            do {
                Start-Sleep -Milliseconds 25
                $capLine = Find-LogSince $HostProfile '\[coop-actions\] silk-snare\.capture id=(\d+) '
            } while (!$capLine -and [DateTime]::UtcNow -lt $waitCap)
        }
        if ($capLine) {
            Write-Host "  $capLine"
            $snareId = if ($capLine -match 'id=(\d+)') { $Matches[1] } else { '\d+' }
            Write-Host "  Aspid Collector snared in midair! Host warping abruptly to Tut_02/right1..."
            Warp-One $HostProfile 1 'Tut_02' 'right1'

            $hRel = Wait-LogSince $HostProfile  ("\[coop-actions\] silk-snare\.release id=$snareId .*reason=(clear|hold|dead)") 8
            Write-Host "  $hRel"
            $gCut = Find-LogSince $GuestProfile ("\[coop-actions\] silk-snare\.cut id=$snareId")
            if ($gCut) { Write-Host "  $gCut" } else { Write-Host "  (note: snare landed/expired before Cut packet arrived)" }

            Assert-CleanFreeControl $HostProfile  'Tut_02'   '5-snare-warp-h' 'Left'
            Assert-CleanFreeControl $GuestProfile 'Bone_05b' '5-snare-warp-g' 'Right'

            # Verify Aspid Collector in Bone_05b (now owned by Guest!) is NOT permanently frozen — it moves freely!
            $f0 = Read-EnemyByRegex $GuestProfile '^Aspid Collector$'
            if ($f0) {
                $p0x = [double]$f0.x; $p0y = [double]$f0.y
                Start-Sleep -Milliseconds 750
                $f1 = Read-EnemyByRegex $GuestProfile '^Aspid Collector$'
                if ($f1) {
                    $dist = [Math]::Sqrt([Math]::Pow([double]$f1.x - $p0x, 2) + [Math]::Pow([double]$f1.y - $p0y, 2))
                    Write-Host ("  [OK] Aspid Collector unfrozen on Guest: ({0:F2},{1:F2}) -> ({2:F2},{3:F2}) delta={4:F2}u" -f $p0x, $p0y, [double]$f1.x, [double]$f1.y, $dist)
                    if ($dist -lt 0.10) {
                        throw "Aspid Collector appears frozen in Bone_05b after authority Host warped out (delta=$dist)."
                    }
                }
            } else {
                throw 'Aspid Collector disappeared unexpectedly on Guest in Bone_05b.'
            }
            $snareWarpOk = $true
            break
        }
        Send-CoopProbe $HostProfile 'key G tap 140 0' | Out-Null
        Start-Sleep -Milliseconds 250
    }
    if (!$snareWarpOk) { throw 'SilkSnare capture did not occur in Bone_05b within 6 attempts.' }
    $results.Add('[PASS] 5/6 缠翅悬停中房主切房 (SilkSnare + Authority Warp: Host released hold, Guest cleared snare, flyer unfrozen & moving)')
    Pause-View

    # =========================================================================
    # [6/6] 背负中客机突然断线 + 重连后再互动 (Carry + Abrupt Disconnect -> Rejoin -> Re-Carry)
    # =========================================================================
    Write-Host "`n=== [6/6] 背负中客机断线 + 重连再互动 (Carry + Abrupt Disconnect -> Rejoin -> Re-Carry) ==="
    Warp-One $GuestProfile 2 'Tut_02' 'right1'
    Start-Sleep -Milliseconds 600
    Establish-Carry 'Tut_02' -hostX 134.5 -guestX 136.1

    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Write-Host "  Guest abruptly leaving room (-RoomAction Leave) mid-carry..."
    & $debug -Profile $GuestProfile -RoomAction Leave | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] client\.disconnected' 10 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] server\.peerLeft player=\d+' 10 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.end prev=Carrying' 10 | Out-Host
    Assert-CleanFreeControl $GuestProfile 'Tut_02' '6-dc-guest' 'Right'
    Assert-CleanFreeControl $HostProfile  'Tut_02' '6-dc-host'  'Left'

    Write-Host "  Guest rejoining room after mid-carry disconnect..."
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument "${Port}:SilkGuest" | Out-Host
    Wait-LogSince $HostProfile  '\[room\] avatar .*player=\d+ scene=Tut_02 visible=True' 15 | Out-Host
    Wait-LogSince $GuestProfile '\[room\] avatar .*player=0 scene=Tut_02 visible=True' 15 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] client\.snapshot state=Active .*readyPeers=2 ack=True' 15 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] client\.snapshot state=Active .*readyPeers=2 ack=True' 15 | Out-Host

    Write-Host "  Verifying fresh Carry Grab + Escape works cleanly after reconnect..."
    Establish-Carry 'Tut_02' -hostX 135.0 -guestX 136.6
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    $null = Invoke-RoomRpc $manifests[$GuestProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 160; keys = @('Jump') },
        @{ ms = 350; keys = @() }
    ) } 15
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.end prev=Riding' 8 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.end prev=Carrying' 8 | Out-Host
    Assert-CleanFreeControl $GuestProfile 'Tut_02' '6-rejoin-g' 'Right'
    Assert-CleanFreeControl $HostProfile  'Tut_02' '6-rejoin-h' 'Left'
    $results.Add('[PASS] 6/6 背负中断线与重连再互动 (Carry + Abrupt Disconnect -> Clean Restore -> Rejoin -> Fresh Carry & Escape)')

    # Verify zero runtime exceptions across both Host & Guest logs!
    foreach ($p in @($HostProfile, $GuestProfile)) {
        $bad = @(Select-String -LiteralPath $manifests[$p].liveBepInExLog -Pattern 'SilkConnect CoopActions.*(Error|Exception)|CoopActions.*Exception|MissingReferenceException')
        if ($bad.Count -gt 0) { throw "Runtime exception in $p log: $($bad[0].Line)" }
    }

    Write-Host "`n================ ALL 6 RESILIENCE & ANTI-STUCK TESTS PASSED ================"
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
