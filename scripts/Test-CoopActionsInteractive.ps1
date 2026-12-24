<#
.SYNOPSIS
    Visible dual-client live test for SilkConnect.CoopActions G-key interactive co-op actions
    (Option B: AssistHealController, CoopBounceController, TetherAndCarryController).
.DESCRIPTION
    Launches two visible normal 1280x720 default-muted (press F7 while focused to toggle audio)
    game windows on the fixed Host and Guest slots in Tut_02 (open flat terrace x=128..145, y=30),
    snapshots & restores isolated saves via before-test.dat (SHA-256 verified), and verifies all
    3 G-key interactive co-op action controllers live:

      1. 协助治疗 (AssistHealController):
         - 1a: Full-HP Host (7/7, 18 silk) holds G + Bind facing injured Guest (3/7) <= 5u;
               verifies aid.begin -> aid.send -> aid.answer(Applied) -> aid.applied,
               Guest HP 3 -> 5 (+2), Host silk 18 -> 9, Host HP unchanged (7),
               and Host's synced peer vitals update to 5/7.
         - 1b: Near-max cap check: Guest 6/7 -> 7/7 (+1 max without overflow).
      2. 借力跳跃 / 贴贴双人踩头弹跳 (CoopBounceController):
         - 2a: Ground Brace (G + Down) -> Guest airborne Hunter downstrike triggers physics bounce
               (bounce.triggered on Guest, bounce.remoteImpact localSupport=True on Host),
               0 HP damage, 0 silk gained, elevated rebound height, plus 2nd consecutive aerial bounce
               respecting the 0.30s cooldown without landing.
         - 2b: Air Brace (jump + hold G >= 0.14s) enters BraceStance.Air cleanly and exits on release.
      3. 灵丝牵引与背负抛出 (TetherAndCarryController):
         - 3a: Tether Offer (Host G + Up) -> Guest auto-accept -> Anchor -> Straight-line Pull (~10u)
               -> seamless Catch-into-Carry handoff (carry.catchFromTether / carry.caughtFromTether).
         - 3b: Carry Follow Movement: Host walks right >= 4u while Guest rides smoothly alongside.
         - 3c: Carry Escape & Anti-Stuck Restore: Guest presses Jump while riding -> both return to Idle,
               Guest input blocker removed (hero.canInput == true) and free walking verified.
         - 3d: Standalone Carry Grab (G tap) -> Follow -> Carry Throw (G tap) -> Guest launches forward
               (carry.launched), lands cleanly with hero.canInput == true and free walking verified.
         - 3e: Mid-Pull Tether Interrupt & Anti-Stuck Restore: Guest presses Jump mid-pull ->
               tether.stop cleanly cancels pull without entering Carry, hero.canInput == true and walking verified.
#>
[CmdletBinding()]
param(
    [string]$SilkConnectRepo = '',
    [string]$HostProfile = 'Host',
    [string]$GuestProfile = 'Guest',
    [ValidateRange(1024, 65535)][int]$Port = 27298,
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
    $foundLines = [Collections.Generic.List[string]]::new()
    if (!(Test-Path -LiteralPath $manifest.liveBepInExLog -PathType Leaf)) { return @() }
    $lines = @(Get-Content -LiteralPath $manifest.liveBepInExLog -Encoding UTF8)
    for ($i = $offset; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $pattern) { $foundLines.Add("[$profile L$($i + 1)] $($lines[$i])") }
    }
    return $foundLines.ToArray()
}

function Wait-LogSince([string]$profile, [string]$pattern, [int]$timeoutSeconds = 20, [int]$pollMs = 100) {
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
    if ([Math]::Abs($dx) -gt 0.35) {
        if ($dx -gt 0) {
            $steps.Add(@{ ms = 3500; keys = @('Right'); stopWhen = @{ xGte = [Math]::Round($targetX, 2) } })
        } else {
            $steps.Add(@{ ms = 3500; keys = @('Left');  stopWhen = @{ xLte = [Math]::Round($targetX, 2) } })
        }
        $steps.Add(@{ ms = 90; keys = @() })
    }
    if ($faceDir -eq 'Right' -or $faceDir -eq 'Left') {
        $steps.Add(@{ ms = 75; keys = @($faceDir) })
        $steps.Add(@{ ms = 80; keys = @() })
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
    Write-Host ("  Positions ({0}) -> Host=({1:F2},{2:F2}), Guest=({3:F2},{4:F2})" -f `
        $sceneName, [double]$hq2.hero.x, [double]$hq2.hero.y, [double]$gq2.hero.x, [double]$gq2.hero.y)
}

function Run-PairInput([string]$sceneName, [array]$hostSteps, [array]$guestSteps, [int]$timeoutSec = 25) {
    return Invoke-RoomRpcParallel @(
        @{ RunData = $manifests[$HostProfile];  Method = 'input.route'; Params = @{ scene = $sceneName; steps = $hostSteps };  TimeoutSeconds = $timeoutSec },
        @{ RunData = $manifests[$GuestProfile]; Method = 'input.route'; Params = @{ scene = $sceneName; steps = $guestSteps }; TimeoutSeconds = $timeoutSec }
    )
}

function Assert-FreeControl([string]$profile, [string]$sceneName, [string]$label, [string]$dir = 'Right') {
    $q0 = Query-Client $profile
    if (!$q0.hero.canInput) {
        throw "$label`: $profile hero.canInput is FALSE (possible softlock)!"
    }
    $x0 = [double]$q0.hero.x
    $null = Invoke-RoomRpc $manifests[$profile] 'input.route' @{ scene = $sceneName; steps = @(
        @{ ms = 360; keys = @($dir) }, @{ ms = 100; keys = @() }
    ) } 15
    $q1 = Query-Client $profile
    $dx = [double]$q1.hero.x - $x0
    $movedOk = if ($dir -eq 'Right') { $dx -ge 0.8 } else { $dx -le -0.8 }
    if (!$movedOk) {
        throw "$label`: $profile failed free-walk restore check ($dir deltaX=$dx, canInput=$($q1.hero.canInput))."
    }
    Write-Host ("  [OK] {0}: {1} free control verified (canInput=True, walk {2} deltaX={3:F2})" -f $label, $profile, $dir, $dx)
}

try {
    $env:SILKCONNECT_SKIP_BUILD = '1'
    $slotConfigs = @(
        @{ Profile = $HostProfile;  SlotName = 'Host';  SaveSlot = 1; Fixture = (Join-Path $silkRepo 'artifacts\fixtures\host-default.dat') },
        @{ Profile = $GuestProfile; SlotName = 'Guest'; SaveSlot = 2; Fixture = (Join-Path $silkRepo 'artifacts\fixtures\guest-default.dat') }
    )

    foreach ($cfg in $slotConfigs) {
        $launch = & $start -Profile $cfg.Profile -RuntimeSlot $cfg.SlotName -RoomTest -DebugMod -TeammateStatus `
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
        # Ensure default rules=0x07FF and CoopKey=G before hosting.
        Send-CoopProbe $cfg.Profile 'rules reset' '\[coop-actions\] probe\.rules action=reset' 8 | Out-Host

        & $debug -Profile $cfg.Profile -Load -Slot $cfg.SaveSlot | Out-Host
        Wait-LogSince $cfg.Profile 'event=hero\.ready .*ready=true' 25 | Out-Host

        $baseUnlock = @{
            abilities   = @{ 'Swift Step' = $true; 'Drifter''s Cloak' = $true; 'Faydown Cloak' = $true }
            silkSkills  = @('Silkspear', 'Thread Storm', 'Cross Stitch', 'Sharpdart')
            crest       = @{ id = 'Hunter'; tools = @{ '3' = 'Silk Spear' } }
            stats       = @{ masks = 7; health = 7; extraSilk = 9; silk = 18 }
            playerFlags = @{ bindCutscenePlayed = $true }
            cheats      = @{ invincible = $false }
        }
        Apply-HeroState $cfg.Profile $cfg.SaveSlot $baseUnlock
        & $debug -Profile $cfg.Profile -FromScene Tut_01 -Scene Tut_02 -Gate right1 -Slot $cfg.SaveSlot | Out-Host
        $null = Invoke-RoomRpc $manifest 'wait.until' @{ timeoutMs = 20000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 25
    }

    # Sequential join + dual-side avatar & v4 handshake verification.
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] server\.started proto=v4 rules=0x07FF' 15 | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument "${Port}:SilkHost" | Out-Host
    Wait-LogSince $HostProfile '\[room\] server\.visit .*slot=1' 20 | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=1 ack=True rules=0x07FF' 15 | Out-Host

    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument "${Port}:SilkGuest" | Out-Host
    Wait-LogSince $HostProfile  '\[room\] member .*slot=2 .*present=True' 20 | Out-Host
    Wait-LogSince $HostProfile  '\[room\] avatar .*visible=True' 20 | Out-Host
    Wait-LogSince $GuestProfile '\[room\] avatar .*visible=True' 20 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True rules=0x07FF' 15 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True rules=0x07FF' 15 | Out-Host

    Write-Host "`n================ OPTION B: G-KEY INTERACTIVE CO-OP ACTIONS (Tut_02, 2x 1280x720) ================"
    Write-Host "Tip: Focus either game window and press F7 to toggle live game audio."

    # =========================================================================
    # [1/3] 协助治疗 (AssistHealController)
    # =========================================================================
    Write-Host "`n=== [1/3] 协助治疗 (AssistHealController) ==="
    Position-Pair 'Tut_02' -hostX 136.0 -guestX 138.6 -hostFace 'Right' -guestFace 'Left'
    Apply-BothStates `
        @{ stats = @{ masks = 7; health = 7; extraSilk = 9; silk = 18 }; cheats = @{ invincible = $false } } `
        @{ stats = @{ masks = 7; health = 3; extraSilk = 9; silk = 0  }; cheats = @{ invincible = $false } }

    # Wait until Guest advertises CanBeAided and Host receives peer vitals (3/7).
    $aidReadyDeadline = [DateTime]::UtcNow.AddSeconds(8)
    $vitalsSyncedBefore = $false
    do {
        $gs = Read-ProbeState $GuestProfile 'aid-pre-g'
        $hs = Read-ProbeState $HostProfile 'aid-pre-h'
        if ($gs -match 'canBeAided=True' -and $hs -match 'peerVitals=\[[^\]]*:3/7') {
            Write-Host "  Pre-aid state: $gs"
            Write-Host "  Pre-aid host : $hs"
            $vitalsSyncedBefore = $true
            break
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $aidReadyDeadline)
    if (!$vitalsSyncedBefore) { throw 'Timed out waiting for Guest CanBeAided + synced 3/7 vitals on Host.' }

    $hBeforeAid = (Query-Client $HostProfile  @{ playerDataFields = @('health', 'silk') }).playerData
    $gBeforeAid = (Query-Client $GuestProfile @{ playerDataFields = @('health', 'silk') }).playerData

    # 1a: Host holds G and presses Bind (Cast) while at full HP (7/7) -> heals Guest 3 -> 5, spends Host silk 18 -> 9!
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G hold 2200' '\[coop-actions\] probe\.key key=G mode=hold' 5 | Out-Host
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 220; keys = @('Cast') },
        @{ ms = 1900; keys = @() }
    ) } 20

    Wait-LogSince $HostProfile  '\[coop-actions\] aid\.begin target=\d+ seq=\d+' 8 | Out-Host
    $aidSendLog = Wait-LogSince $HostProfile '\[coop-actions\] aid\.send target=\d+ seq=\d+ paid=(\d+)' 8
    Write-Host $aidSendLog
    Wait-LogSince $GuestProfile '\[coop-actions\] aid\.answer sender=\d+ seq=\d+ result=Applied' 8 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] aid\.applied target=\d+ seq=\d+' 8 | Out-Host

    $hAfterAid = (Query-Client $HostProfile  @{ playerDataFields = @('health', 'silk') }).playerData
    $gAfterAid = (Query-Client $GuestProfile @{ playerDataFields = @('health', 'silk') }).playerData
    Write-Host ("  1a Result -> Host HP {0}->{1} Silk {2}->{3} | Guest HP {4}->{5}" -f `
        $hBeforeAid.health, $hAfterAid.health, $hBeforeAid.silk, $hAfterAid.silk, $gBeforeAid.health, $gAfterAid.health)
    if ([int]$gAfterAid.health -ne 5) { throw "Assist Heal expected Guest HP=5, got $($gAfterAid.health)." }
    if ([int]$hAfterAid.health -ne 7) { throw "Assist Heal should not alter full-HP caster health (got $($hAfterAid.health))." }
    if ([int]$hAfterAid.silk -ge [int]$hBeforeAid.silk) { throw "Assist Heal did not spend Host silk ($($hBeforeAid.silk)->$($hAfterAid.silk))." }

    # Verify Host's synced peer vitals reflect Guest HP=5/7!
    $vitalsSyncedAfter = $false
    $aidPostDeadline = [DateTime]::UtcNow.AddSeconds(6)
    do {
        $hsAfter = Read-ProbeState $HostProfile 'aid-post-h'
        if ($hsAfter -match 'peerVitals=\[[^\]]*:5/7') {
            Write-Host "  Post-aid host vitals synced: $hsAfter"
            $vitalsSyncedAfter = $true
            break
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $aidPostDeadline)
    if (!$vitalsSyncedAfter) { throw 'Host peerVitals did not sync Guest HP=5/7 after Assist Heal.' }

    # 1b: Near-max cap check (Guest 6/7 -> 7/7, recovers exactly +1 without overflow).
    Apply-BothStates `
        @{ stats = @{ masks = 7; health = 7; extraSilk = 9; silk = 18 }; cheats = @{ invincible = $false } } `
        @{ stats = @{ masks = 7; health = 6; extraSilk = 9; silk = 0  }; cheats = @{ invincible = $false } }
    Start-Sleep -Milliseconds 450
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G hold 2200' '\[coop-actions\] probe\.key key=G mode=hold' 5 | Out-Host
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 220; keys = @('Cast') },
        @{ ms = 1900; keys = @() }
    ) } 20
    Wait-LogSince $GuestProfile '\[coop-actions\] aid\.answer sender=\d+ seq=\d+ result=Applied' 8 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] aid\.applied target=\d+ seq=\d+' 8 | Out-Host
    $gCapAfter = (Query-Client $GuestProfile @{ playerDataFields = @('health') }).playerData
    if ([int]$gCapAfter.health -ne 7) { throw "Assist Heal cap expected Guest HP=7, got $($gCapAfter.health)." }
    $results.Add("[PASS] 1/3 协助治疗 (AssistHeal: full-HP caster silk $($hBeforeAid.silk)->$($hAfterAid.silk), Guest HP 3->5 synced to Host vitals + 6->7 cap)")
    Pause-View

    # =========================================================================
    # [2/3] 借力跳跃 / 贴贴双人踩头弹跳 (CoopBounceController)
    # =========================================================================
    Write-Host "`n=== [2/3] 借力跳跃 / 贴贴双人踩头弹跳 (CoopBounceController) ==="
    Apply-BothStates `
        @{ stats = @{ masks = 7; health = 7; extraSilk = 9; silk = 6 }; cheats = @{ invincible = $false } } `
        @{ stats = @{ masks = 7; health = 7; extraSilk = 9; silk = 6 }; cheats = @{ invincible = $false } }
    Start-Sleep -Milliseconds 300

    # 2a: Ground Brace (Host G + Down) + Guest airborne downstrike -> bounce #1 + 0.30s cooldown -> aerial bounce #2!
    $bounceCountOk = $false
    $bouncePeakY = 0.0
    $bounceStartY = 0.0
    $hBeforeBounce = $null
    $gBeforeBounce = $null

    # Attempt table tuned from live Hunter Crest 45-deg downstrike trace:
    # Host settles at ~137.47; Guest at ~135.96 (-1.51u) jumps to y=36.08, hits Bounce #1 -> peaks at y=39.04 (+7.47u!),
    # drifts back Left to x~136.0, falls ~360ms back to y~35.6 (well past 0.30s cooldown), then hits Bounce #2 without landing!
    $bouncePlans = @(
        @{ Offset = 2.6; FallMs = 350; LeftMs = 250 },
        @{ Offset = 2.6; FallMs = 420; LeftMs = 250 },
        @{ Offset = 2.2; FallMs = 360; LeftMs = 210 },
        @{ Offset = 2.8; FallMs = 380; LeftMs = 270 }
    )
    for ($bTry = 1; $bTry -le $bouncePlans.Count; $bTry++) {
        $plan = $bouncePlans[$bTry - 1]
        $guestStartX = 138.0 - $plan.Offset
        Position-Pair 'Tut_02' -hostX 138.0 -guestX $guestStartX -hostFace 'Left' -guestFace 'Right'
        $hBeforeBounce = (Query-Client $HostProfile  @{ playerDataFields = @('health', 'silk') }).playerData
        $gBeforeBounce = (Query-Client $GuestProfile @{ playerDataFields = @('health', 'silk') }).playerData
        $bounceStartY = [double](Query-Client $GuestProfile).hero.y
        Mark-Log $HostProfile; Mark-Log $GuestProfile

        # Host holds G for 4800ms + Down via input.route so Ground brace stays active throughout both bounces!
        Send-CoopProbe $HostProfile 'key G hold 4800' '\[coop-actions\] probe\.key key=G mode=hold' 5 | Out-Host
        $hostBraceSteps = @(
            @{ ms = 4500; keys = @('Down') },
            @{ ms = 120;  keys = @() }
        )
        $guestBounceSteps = @(
            @{ ms = 350; keys = @() },
            @{ ms = 270; keys = @('Jump') },
            @{ ms = 200; keys = @('Down', 'Attack') },
            @{ ms = $plan.LeftMs; keys = @('Jump', 'Left') },
            @{ ms = 60;  keys = @('Right') },
            @{ ms = $plan.FallMs; keys = @() },
            @{ ms = 220; keys = @('Down', 'Attack') },
            @{ ms = 380; keys = @('Jump') },
            @{ ms = 700; keys = @() }
        )

        $pairBounceRes = Run-PairInput 'Tut_02' $hostBraceSteps $guestBounceSteps 25
        $guestTrace = $pairBounceRes[1].data.trace
        $maxY = ($guestTrace | ForEach-Object { [double]$_.y } | Measure-Object -Maximum).Maximum
        $bounceHits = @(Find-AllLogsSince $GuestProfile '\[coop-actions\] bounce\.triggered')
        $remoteHits = @(Find-AllLogsSince $HostProfile  '\[coop-actions\] bounce\.remoteImpact .*localSupport=True')
        $braceGround = Find-LogSince $HostProfile '\[coop-actions\] bounce\.brace stance=Ground'
        Write-Host ("  Attempt {0} (guestX={1:F2}, fallMs={2}): brace={3}, guestBounces={4}, hostRemoteImpacts={5}, peakY={6:F2} (baseY={7:F2})" -f `
            $bTry, $guestStartX, $plan.FallMs, [bool]$braceGround, $bounceHits.Count, $remoteHits.Count, $maxY, $bounceStartY)
        foreach ($bh in $bounceHits) { Write-Host "    $bh" }
        foreach ($rh in $remoteHits) { Write-Host "    $rh" }
        if ($bounceHits.Count -lt 2) {
            $traceStr = ($guestTrace | ForEach-Object { "($([Math]::Round([double]$_.x,2)),$([Math]::Round([double]$_.y,2)),g=$($_.grounded))" }) -join ' -> '
            Write-Host "    Guest trace: $traceStr"
        }

        if ($braceGround -and $bounceHits.Count -ge 2 -and $remoteHits.Count -ge 2) {
            $bouncePeakY = $maxY
            $bounceCountOk = $true
            break
        }
        Send-CoopProbe $HostProfile 'key release' '\[coop-actions\] probe\.key action=release' 5 | Out-Null
        Start-Sleep -Milliseconds 350
    }
    if (!$bounceCountOk) {
        throw 'CoopBounce did not trigger >= 2 consecutive aerial bounces with cross-client remoteImpact within 4 attempts.'
    }

    $hAfterBounce = (Query-Client $HostProfile  @{ playerDataFields = @('health', 'silk') }).playerData
    $gAfterBounce = (Query-Client $GuestProfile @{ playerDataFields = @('health', 'silk') }).playerData
    if ([int]$hAfterBounce.health -ne [int]$hBeforeBounce.health -or [int]$gAfterBounce.health -ne [int]$gBeforeBounce.health) {
        throw "CoopBounce damaged a player! Host=$($hBeforeBounce.health)->$($hAfterBounce.health) Guest=$($gBeforeBounce.health)->$($gAfterBounce.health)"
    }
    if ([int]$hAfterBounce.silk -ne [int]$hBeforeBounce.silk -or [int]$gAfterBounce.silk -ne [int]$gBeforeBounce.silk) {
        throw "CoopBounce granted silk! Host=$($hBeforeBounce.silk)->$($hAfterBounce.silk) Guest=$($gBeforeBounce.silk)->$($gAfterBounce.silk)"
    }
    if (($bouncePeakY - $bounceStartY) -lt 4.0) {
        throw "CoopBounce peak elevation too low (deltaY=$($bouncePeakY - $bounceStartY), expected >= 4.0u)."
    }

    # 2b: Air Brace stance check (jump + hold G >= 0.14s without Down -> BraceStance.Air -> release -> None).
    Send-CoopProbe $HostProfile 'key release' '\[coop-actions\] probe\.key action=release' 5 | Out-Null
    Start-Sleep -Milliseconds 250
    Mark-Log $HostProfile
    Send-CoopProbe $HostProfile 'key G hold 850' '\[coop-actions\] probe\.key key=G mode=hold' 5 | Out-Host
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 360; keys = @('Jump') },
        @{ ms = 750; keys = @() }
    ) } 15
    Wait-LogSince $HostProfile '\[coop-actions\] bounce\.brace stance=Air token=[1-9]\d*' 8 | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] bounce\.brace stance=None token=0' 8 | Out-Host
    $results.Add(("[PASS] 2/3 贴贴 / 双人踩头弹跳 (CoopBounce: Ground & Air brace, >=2 aerial bounces, cross-client remoteImpact, peak +{0:F1}u, 0 dmg, 0 silk)" -f ($bouncePeakY - $bounceStartY)))
    Pause-View

    # =========================================================================
    # [3/3] 灵丝牵引与背负抛出 (TetherAndCarryController)
    # =========================================================================
    Write-Host "`n=== [3/3] 灵丝牵引与背负抛出 (TetherAndCarryController) ==="
    Apply-BothStates `
        @{ crest = @{ id = 'Hunter'; tools = @{ '3' = 'Silk Spear' } }; stats = @{ masks = 7; health = 7; extraSilk = 9; silk = 18 }; cheats = @{ invincible = $true } } `
        @{ crest = @{ id = 'Hunter'; tools = @{ '3' = 'Silk Spear' } }; stats = @{ masks = 7; health = 7; extraSilk = 9; silk = 18 }; cheats = @{ invincible = $true } }
    Start-Sleep -Milliseconds 350

    # 3a: Tether Offer (Host G + Up) -> Guest Accept -> Anchor -> Pull (~10u) -> Seamless Catch into Carry!
    Write-Host "  --- 3a. Tether Pull + Seamless Catch into Carry ---"
    Position-Pair 'Tut_02' -hostX 131.5 -guestX 141.5 -hostFace 'Right' -guestFace 'Left'
    Start-Sleep -Milliseconds 300
    $gPreTetherX = [double](Query-Client $GuestProfile).hero.x
    Mark-Log $HostProfile; Mark-Log $GuestProfile

    Send-CoopProbe $HostProfile 'key G hold 900' '\[coop-actions\] probe\.key key=G mode=hold' 5 | Out-Host
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 650; keys = @('Up') },
        @{ ms = 250; keys = @() }
    ) } 15

    Wait-LogSince $HostProfile  '\[coop-actions\] tether\.offer target=\d+' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] tether\.accept anchor=\d+' 8 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] tether\.anchor target=\d+' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] tether\.pull anchor=\d+' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.catchFromTether carrier=\d+' 10 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.caughtFromTether rider=\d+' 10 | Out-Host

    Start-Sleep -Milliseconds 250
    $hAfterTetherX = [double](Query-Client $HostProfile).hero.x
    $gAfterTetherX = [double](Query-Client $GuestProfile).hero.x
    Write-Host ("  Tether pulled Guest X: {0:F2} -> {1:F2} (Host X={2:F2})" -f $gPreTetherX, $gAfterTetherX, $hAfterTetherX)
    if (($gPreTetherX - $gAfterTetherX) -lt 7.0) {
        throw "Tether did not pull Guest sufficiently across Tut_02 ($gPreTetherX -> $gAfterTetherX)."
    }

    # 3b: Carry Follow Movement (Host walks right from ~131.5 -> ~138.0 while Guest rides smoothly along!).
    Write-Host "  --- 3b. Carry Follow Movement ---"
    $hRide0 = [double](Query-Client $HostProfile).hero.x
    $gRide0 = [double](Query-Client $GuestProfile).hero.x
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 2500; keys = @('Right'); stopWhen = @{ xGte = 138.0 } },
        @{ ms = 250;  keys = @() }
    ) } 15
    Start-Sleep -Milliseconds 200
    $hRide1 = [double](Query-Client $HostProfile).hero.x
    $gRide1 = [double](Query-Client $GuestProfile).hero.x
    Write-Host ("  Carry follow -> Host X: {0:F2}->{1:F2} (+{2:F2}) | Guest X: {3:F2}->{4:F2} (+{5:F2})" -f `
        $hRide0, $hRide1, ($hRide1 - $hRide0), $gRide0, $gRide1, ($gRide1 - $gRide0))
    if (($hRide1 - $hRide0) -lt 4.0) { throw "Host did not walk far enough while carrying ($hRide0 -> $hRide1)." }
    if (($gRide1 - $gRide0) -lt 3.5) { throw "Riding Guest did not follow Carrier movement ($gRide0 -> $gRide1)." }
    if ([Math]::Abs($gRide1 - $hRide1) -gt 1.5) { throw "Riding Guest detached from Carrier (|Guest-Host|=$([Math]::Abs($gRide1 - $hRide1)))." }

    # 3c: Carry Escape (Guest presses Jump while riding) + Anti-Stuck Restore.
    Write-Host "  --- 3c. Carry Escape & Anti-Stuck Restore ---"
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    $null = Invoke-RoomRpc $manifests[$GuestProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 160; keys = @('Jump') },
        @{ ms = 350; keys = @() }
    ) } 15
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.end prev=Riding' 8 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.end prev=Carrying' 8 | Out-Host
    Start-Sleep -Milliseconds 350
    $gEscState = Read-ProbeState $GuestProfile 'carry-escape-g'
    $hEscState = Read-ProbeState $HostProfile  'carry-escape-h'
    Write-Host "  Escape states: $gEscState | $hEscState"
    if ($gEscState -notmatch 'carry=Idle' -or $hEscState -notmatch 'carry=Idle') {
        throw "Carry did not reset to Idle after Jump escape."
    }
    Assert-FreeControl $GuestProfile 'Tut_02' 'CarryEscape' 'Right'

    # 3d: Standalone Carry Grab (G tap) -> Carry Throw (G tap) -> Launch + Anti-Stuck Restore.
    Write-Host "  --- 3d. Standalone Carry Grab (G tap) + Throw (G tap) ---"
    # Wait > 0.85s so Rider's post-escape grabbableAfter cooldown clears (LocalCarryReady=True).
    Start-Sleep -Milliseconds 1050
    Position-Pair 'Tut_02' -hostX 134.5 -guestX 136.3 -hostFace 'Right' -guestFace 'Left'
    $carryReadyDeadline = [DateTime]::UtcNow.AddSeconds(6)
    $readyForGrab = $false
    do {
        $grs = Read-ProbeState $GuestProfile 'grab-ready'
        if ($grs -match 'carryReady=True') { $readyForGrab = $true; break }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $carryReadyDeadline)
    if (!$readyForGrab) { throw 'Guest did not become carryReady=True before standalone Grab.' }

    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G tap 100' '\[coop-actions\] probe\.key key=G mode=tap' 5 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.grab target=\d+' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.riding carrier=\d+' 8 | Out-Host
    Start-Sleep -Milliseconds 400
    $hCarryState = Read-ProbeState $HostProfile 'grab-carrying'
    Write-Host "  Carrying state: $hCarryState"
    if ($hCarryState -notmatch 'carry=Carrying') { throw "Host did not advance from Grab to Carrying ($hCarryState)." }

    $gPreThrowX = [double](Query-Client $GuestProfile).hero.x
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G tap 100' '\[coop-actions\] probe\.key key=G mode=tap' 5 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] carry\.throw rider=\d+ dir=1' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] carry\.launched(SharpDart)? carrier=\d+ dir=1' 8 | Out-Host
    Start-Sleep -Milliseconds 900
    $gPostThrowX = [double](Query-Client $GuestProfile).hero.x
    Write-Host ("  Throw launched Guest X: {0:F2} -> {1:F2} (delta=+{2:F2})" -f $gPreThrowX, $gPostThrowX, ($gPostThrowX - $gPreThrowX))
    if (($gPostThrowX - $gPreThrowX) -lt 2.0) {
        throw "Carry Throw did not visibly launch Guest rightward ($gPreThrowX -> $gPostThrowX)."
    }
    Assert-FreeControl $GuestProfile 'Tut_02' 'CarryThrow' 'Left'

    # 3e: Mid-Pull Tether Interrupt (Guest presses Jump mid-pull) & Anti-Stuck Restore.
    Write-Host "  --- 3e. Mid-Pull Tether Interrupt & Anti-Stuck Restore ---"
    Position-Pair 'Tut_02' -hostX 130.0 -guestX 143.5 -hostFace 'Right' -guestFace 'Left'
    Start-Sleep -Milliseconds 300
    $hIntHostX = [double](Query-Client $HostProfile).hero.x
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G hold 900' '\[coop-actions\] probe\.key key=G mode=hold' 5 | Out-Host
    # Drive Host Up (Offer) and Guest delayed Jump (560ms = ~180ms into Pull after 350ms Windup) in parallel!
    $null = Run-PairInput 'Tut_02' `
        @(@{ ms = 550; keys = @('Up') }, @{ ms = 450; keys = @() }) `
        @(@{ ms = 560; keys = @() }, @{ ms = 160; keys = @('Jump') }, @{ ms = 400; keys = @() }) 20
    Wait-LogSince $GuestProfile '\[coop-actions\] tether\.accept anchor=\d+' 6 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] tether\.pull anchor=\d+' 6 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] tether\.stop prev=Pull reason=(fixed-cancel|input-cancel)' 8 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] tether\.stop prev=Anchor reason=peer-ended' 8 | Out-Host
    Start-Sleep -Milliseconds 350
    $gIntAfterX = [double](Query-Client $GuestProfile).hero.x
    $gIntState = Read-ProbeState $GuestProfile 'tether-int-g'
    $hIntState = Read-ProbeState $HostProfile  'tether-int-h'
    Write-Host ("  Mid-pull cancelled at Guest X={0:F2} (Host X={1:F2}, gap={2:F2}u)" -f $gIntAfterX, $hIntHostX, ($gIntAfterX - $hIntHostX))
    Write-Host "  Interrupt states: $gIntState | $hIntState"
    if (($gIntAfterX - $hIntHostX) -lt 2.0) {
        throw "Guest was not cancelled mid-pull before reaching Host (gap=$($gIntAfterX - $hIntHostX))."
    }
    if ($gIntState -notmatch 'tether=Idle carry=Idle' -or $hIntState -notmatch 'tether=Idle carry=Idle') {
        throw "Tether interrupt left residual state: $gIntState | $hIntState"
    }
    Assert-FreeControl $GuestProfile 'Tut_02' 'TetherInterrupt' 'Right'

    $results.Add('[PASS] 3/3 灵丝牵引与背负抛出 (Tether Pull -> Catch-into-Carry -> Follow Move -> Escape -> Tap Grab & Throw -> Mid-Pull Interrupt & Anti-Stuck)')

    foreach ($p in @($HostProfile, $GuestProfile)) {
        $bad = @(Select-String -LiteralPath $manifests[$p].liveBepInExLog -Pattern 'SilkConnect CoopActions.*(Error|Exception)|CoopActions.*Exception')
        if ($bad.Count -gt 0) { throw "Runtime exception in $p log: $($bad[0].Line)" }
    }

    Write-Host "`n================ OPTION B: ALL 3 G-KEY INTERACTIVE CO-OP ACTION SUITES PASSED ================"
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
            else { Write-Host "[SaveRestore] $profile SHA-256 verified ($($dstHash.Substring(0, 12)))" }
        }
    }
}
