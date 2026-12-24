<#
.SYNOPSIS
    Visible dual-client live test for SilkConnect.CoopActions F8 extension settings menu,
    real-time Host rules bitmask sync, and gameplay permission interception & recovery (Option C).
.DESCRIPTION
    Launches two visible normal 1280x720 default-muted (press F7 while focused to toggle audio)
    game windows on the fixed Host and Guest slots in Tut_02, snapshots & restores isolated saves
    via before-test.dat (SHA-256 verified), and verifies Option C end-to-end:

      Act I - Offline F8 Extension Page Display & Toggling (Host):
        - Opens F8 -> SilkConnectExtensionScreen_org.silkconnect.coopactions.
        - Verifies permanent JadeWithinInk/SSMP attribution notice, offline status banner, and all 13 settings rows.
        - Toggles Local settings (CoopKey G -> H -> G, Gamepad L3 On -> Off -> On) and verifies live state.
        - Toggles HostRule CoopDuet -> Off, Master -> Off (verifies child non-editable & raw choice preserved) -> On.

      Act II - Connected Synced Display & Locked HostRule Enforcement (Host & Guest):
        - Host starts with rules=0x05FF (CoopDuet=false); Guest joins and receives client.snapshot rules=0x05FF.
        - Opens F8 extension sub-page on BOTH Host & Guest while connected:
          * Verifies Guest displays Host's synced CoopDuet=关闭 (overriding Guest's local config) with (已锁定).
          * Verifies attempting to toggle locked HostRule while connected is refused on both peers.
          * Verifies Local CoopKey remains editable while connected (G -> H -> G).

      Act III - Real-Time Host Rules Bitmask Sync, Gameplay Interception & Recovery:
        1. CoopDuet (0x05FF blocked -> 0x07FF recovered): Needolin duet intercepted then recovers.
        2. CoopClash (0x07BF blocked -> 0x07FF recovered): Friendly needle clash intercepted then recovers.
        3. CoopAid (0x07F7 blocked -> 0x07FF recovered): G + Bind Assist Heal intercepted then recovers.
        4. CoopSilkCombos (0x03FF blocked -> 0x07FF recovered): Twin Cocoon intercepted then recovers.
        5. MasterEnabled (0x07FE blocked -> 0x07FF recovered): Master switch deactivates session, updates
           F8 status banner, blocks Duet & Clash, then restores full operation cleanly.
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

function Invoke-NativeUi([string]$profile, [string]$action) {
    return (Invoke-RoomRpc $manifests[$profile] 'legacy' @{ target = '@native-ui'; argument = $action } 20).data
}

function Wait-NativeScreen([string]$profile, [string]$screenName, [int]$timeoutSec = 12) {
    $deadline = [DateTime]::UtcNow.AddSeconds($timeoutSec)
    do {
        $st = Invoke-NativeUi $profile 'status'
        $scr = @($st.screens | Where-Object { $_.name -eq $screenName -and $_.groups[0].alpha -ge 0.99 })
        if (!$st.fading -and $scr.Count -eq 1) { return $scr[0] }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for native screen '$screenName' on $profile."
}

function Open-ExtensionPage([string]$profile) {
    $null = Invoke-NativeUi $profile 'settings-open'
    $settingsScr = Wait-NativeScreen $profile 'SilkConnectSettingsMenuScreen' 12
    $entry = @($settingsScr.selectables | Where-Object name -EQ 'ExtensionEntry_org.silkconnect.coopactions')
    if ($entry.Count -ne 1) { throw "Missing ExtensionEntry_org.silkconnect.coopactions in F8 settings on $profile." }
    $null = Invoke-NativeUi $profile 'select:ExtensionEntry_org.silkconnect.coopactions'
    $null = Invoke-NativeUi $profile 'submit'
    return Wait-NativeScreen $profile 'SilkConnectExtensionScreen_org.silkconnect.coopactions' 12
}

function Close-SettingsMenu([string]$profile) {
    $null = Invoke-NativeUi $profile 'settings-close'
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        $st = Invoke-NativeUi $profile 'status'
        if (!$st.settingsOpen -and !$st.fading) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    $null = Invoke-RoomRpc $manifests[$profile] 'wait.until' @{ timeoutMs = 10000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 15
}

function Get-ExtOption($extScreen, [string]$optionName) {
    $opt = @($extScreen.options | Where-Object name -EQ $optionName)
    if ($opt.Count -ne 1) { throw "Missing option '$optionName' on extension screen." }
    return $opt[0]
}

function Get-ExtOptionValue($extScreen, [string]$optionName) {
    return ([string](Get-ExtOption $extScreen $optionName).valueText).Trim()
}

function Get-ExtLabel($extScreen, [string]$labelName) {
    $lbl = @($extScreen.labels | Where-Object name -EQ $labelName)
    if ($lbl.Count -lt 1) { throw "Missing label '$labelName' on extension screen." }
    return $lbl[0]
}

function Move-ExtOption([string]$profile, [string]$optionName, [string]$dir) {
    $null = Invoke-NativeUi $profile "select:$optionName"
    $null = Invoke-NativeUi $profile "move:$dir"
    Start-Sleep -Milliseconds 150
    return Wait-NativeScreen $profile 'SilkConnectExtensionScreen_org.silkconnect.coopactions' 8
}

function Set-HostRuleFlagAndSync([string]$flagName, [bool]$value, [string]$expectedHex) {
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    $valStr = $value.ToString().ToLowerInvariant()
    Send-CoopProbe $HostProfile "rules flag $flagName $valStr" "\[coop-actions\] probe\.rules action=flag name=$flagName" 8 | Out-Host
    Wait-LogSince $HostProfile  "\[coop-actions\] server\.rulesUpdated rules=$expectedHex" 8 | Out-Host
    Wait-LogSince $HostProfile  "\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True rules=$expectedHex" 8 | Out-Host
    Wait-LogSince $GuestProfile "\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True rules=$expectedHex" 8 | Out-Host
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
}

function Run-PairInput([string]$sceneName, [array]$hostSteps, [array]$guestSteps, [int]$timeoutSec = 25) {
    $null = Invoke-RoomRpcParallel @(
        @{ RunData = $manifests[$HostProfile];  Method = 'input.route'; Params = @{ scene = $sceneName; steps = $hostSteps };  TimeoutSeconds = $timeoutSec },
        @{ RunData = $manifests[$GuestProfile]; Method = 'input.route'; Params = @{ scene = $sceneName; steps = $guestSteps }; TimeoutSeconds = $timeoutSec }
    )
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
        Send-CoopProbe $cfg.Profile 'rules reset' '\[coop-actions\] probe\.rules action=reset' 8 | Out-Host

        & $debug -Profile $cfg.Profile -Load -Slot $cfg.SaveSlot | Out-Host
        Wait-LogSince $cfg.Profile 'event=hero\.ready .*ready=true' 25 | Out-Host

        $baseUnlock = @{
            abilities   = @{ 'Needolin' = $true }
            stats       = @{ masks = 7; health = 7; extraSilk = 9; silk = 18 }
            playerFlags = @{ bindCutscenePlayed = $true }
            cheats      = @{ invincible = $false }
        }
        Apply-HeroState $cfg.Profile $cfg.SaveSlot $baseUnlock
        & $debug -Profile $cfg.Profile -FromScene Tut_01 -Scene Tut_02 -Gate right1 -Slot $cfg.SaveSlot | Out-Host
        $null = Invoke-RoomRpc $manifest 'wait.until' @{ timeoutMs = 20000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 25
    }

    Write-Host "`n================ ACT I: OFFLINE F8 EXTENSION PAGE & TOGGLING (Host) ================"
    $extHostOff = Open-ExtensionPage $HostProfile

    # 1. Verify permanent JadeWithinInk/SSMP attribution, offline status banner, and all 13 settings rows.
    $attr = Get-ExtLabel $extHostOff 'ExtensionAttributionNotice'
    if ($attr.text -notlike '*JadeWithinInk/SSMP*') { throw "Attribution notice missing JadeWithinInk/SSMP: $($attr.text)" }
    $banner = Get-ExtLabel $extHostOff 'ExtStatusBanner'
    if ($banner.text -notlike '*离线状态*') { throw "Offline status banner mismatch: $($banner.text)" }

    $expectedOptionNames = @(
        'ExtSetting_coopactions.key',
        'ExtSetting_coopactions.gamepadL3',
        'ExtSetting_coopactions.master',
        'ExtSetting_coopactions.bounce',
        'ExtSetting_coopactions.tether',
        'ExtSetting_coopactions.aid',
        'ExtSetting_coopactions.carry',
        'ExtSetting_coopactions.cocoonCrawl',
        'ExtSetting_coopactions.clash',
        'ExtSetting_coopactions.guard',
        'ExtSetting_coopactions.crossSilk',
        'ExtSetting_coopactions.duet',
        'ExtSetting_coopactions.silkCombos'
    )
    foreach ($optName in $expectedOptionNames) {
        $o = Get-ExtOption $extHostOff $optName
        if ([string]::IsNullOrWhiteSpace($o.valueText)) { throw "Empty valueText for $optName." }
    }
    Write-Host "  [OK] All 13 CoopActions F8 settings rows + attribution banner + offline status verified."

    # 2. Toggle Local CoopKey (G -> H -> G) & Gamepad L3 (开启 -> 关闭 -> 开启) via real F8 MenuOptionHorizontal events.
    if ((Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.key') -notlike 'G*') {
        throw "Expected initial CoopKey G, got '$(Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.key')'"
    }
    $extHostOff = Move-ExtOption $HostProfile 'ExtSetting_coopactions.key' 'Right'
    if ((Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.key') -ne 'H') {
        throw "Expected CoopKey H after move:Right, got '$(Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.key')'"
    }
    $stKeyH = Read-ProbeState $HostProfile 'ui-key-h'
    if ($stKeyH -notmatch 'key=H\b') { throw "CoopActionsSettings did not apply key=H ($stKeyH)." }
    $extHostOff = Move-ExtOption $HostProfile 'ExtSetting_coopactions.key' 'Left'
    if ((Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.key') -notlike 'G*') {
        throw "Expected CoopKey G after move:Left, got '$(Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.key')'"
    }

    $extHostOff = Move-ExtOption $HostProfile 'ExtSetting_coopactions.gamepadL3' 'Left'
    if ((Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.gamepadL3') -ne '关闭') {
        throw "Expected Gamepad L3 关闭, got '$(Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.gamepadL3')'"
    }
    $extHostOff = Move-ExtOption $HostProfile 'ExtSetting_coopactions.gamepadL3' 'Right'
    if ((Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.gamepadL3') -ne '开启') {
        throw "Expected Gamepad L3 开启, got '$(Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.gamepadL3')'"
    }

    # 3. Toggle HostRule CoopDuet OFF via F8 UI, then test Master OFF locks children & preserves raw choices.
    $extHostOff = Move-ExtOption $HostProfile 'ExtSetting_coopactions.duet' 'Left'
    if ((Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.duet') -ne '关闭') {
        throw "Expected CoopDuet 关闭 in offline F8 UI, got '$(Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.duet')'"
    }
    $extHostOff = Move-ExtOption $HostProfile 'ExtSetting_coopactions.master' 'Left'
    if ((Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.master') -ne '关闭') {
        throw "Expected Master 关闭 in offline F8 UI, got '$(Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.master')'"
    }
    # Child rule must refuse edits while Master is OFF:
    $extHostOff = Move-ExtOption $HostProfile 'ExtSetting_coopactions.clash' 'Left'
    if ((Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.clash') -ne '开启') {
        throw "Child rule CoopClash should remain non-editable (开启) while Master is OFF, got '$(Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.clash')'"
    }
    # Turn Master back ON -> CoopDuet raw choice (关闭) must be preserved!
    $extHostOff = Move-ExtOption $HostProfile 'ExtSetting_coopactions.master' 'Right'
    if ((Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.master') -ne '开启' -or
        (Get-ExtOptionValue $extHostOff 'ExtSetting_coopactions.duet') -ne '关闭') {
        throw "Master ON did not preserve raw CoopDuet=关闭."
    }
    Write-Host "  [OK] Offline F8 Local & HostRule toggles + Master child-gating verified (configured CoopDuet=false -> 0x05FF)."
    Close-SettingsMenu $HostProfile
    $results.Add('[PASS] Act I: F8 扩展页 13 项配置展示、来源声明、本机按键/L3 切换与离线房主规则切换')
    Pause-View

    # =========================================================================
    # ACT II: SEQUENTIAL JOIN + CONNECTED SYNCED F8 DISPLAY & LOCKING
    # =========================================================================
    Write-Host "`n================ ACT II: CONNECTED BITMASK SYNC (0x05FF) & F8 LOCKING ================"
    & $debug -Profile $HostProfile -RoomAction Host -RoomArgument $Port | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] server\.started proto=v4 rules=0x05FF' 15 | Out-Host
    & $debug -Profile $HostProfile -RoomAction Join -RoomArgument "${Port}:SilkHost" | Out-Host
    Wait-LogSince $HostProfile '\[room\] server\.visit .*slot=1' 20 | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=1 ack=True rules=0x05FF' 15 | Out-Host

    & $debug -Profile $GuestProfile -RoomAction Join -RoomArgument "${Port}:SilkGuest" | Out-Host
    Wait-LogSince $HostProfile  '\[room\] member .*slot=2 .*present=True' 20 | Out-Host
    Wait-LogSince $HostProfile  '\[room\] avatar .*visible=True' 20 | Out-Host
    Wait-LogSince $GuestProfile '\[room\] avatar .*visible=True' 20 | Out-Host
    Wait-LogSince $HostProfile  '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True rules=0x05FF' 15 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] client\.snapshot state=Active hostProto=v4 readyPeers=2 ack=True rules=0x05FF' 15 | Out-Host

    # Inspect Guest F8 extension page while connected:
    $extGuestOn = Open-ExtensionPage $GuestProfile
    $gBanner = Get-ExtLabel $extGuestOn 'ExtStatusBanner'
    if ($gBanner.text -notlike '*已同步房主合作玩法规则*' -or $gBanner.text -notlike '*2*') {
        throw "Guest connected status banner mismatch: $($gBanner.text)"
    }
    $gDuetVal = Get-ExtOptionValue $extGuestOn 'ExtSetting_coopactions.duet'
    if ($gDuetVal -ne '关闭') {
        throw "Guest F8 UI should reflect Host synced CoopDuet=关闭, got '$gDuetVal'"
    }
    $gLockedLabels = @($extGuestOn.labels | Where-Object { $_.text -like '*合奏共鸣*' -and $_.text -like '*(已锁定)*' })
    if ($gLockedLabels.Count -lt 1) { throw "Guest F8 UI did not mark HostRule CoopDuet as (已锁定)." }
    # Attempt to change locked HostRule on Guest -> must be refused!
    $extGuestOn = Move-ExtOption $GuestProfile 'ExtSetting_coopactions.duet' 'Right'
    if ((Get-ExtOptionValue $extGuestOn 'ExtSetting_coopactions.duet') -ne '关闭') {
        throw "Locked HostRule CoopDuet was illegally modified on connected Guest!"
    }
    # Local CoopKey on connected Guest MUST remain editable!
    $extGuestOn = Move-ExtOption $GuestProfile 'ExtSetting_coopactions.key' 'Right'
    if ((Get-ExtOptionValue $extGuestOn 'ExtSetting_coopactions.key') -ne 'H') {
        throw "Local CoopKey should stay editable on connected Guest! Got '$(Get-ExtOptionValue $extGuestOn 'ExtSetting_coopactions.key')'"
    }
    $gKeyState = Read-ProbeState $GuestProfile 'guest-conn-key-h'
    if ($gKeyState -notmatch 'key=H\b') { throw "Connected Guest CoopKey did not switch to H ($gKeyState)." }
    $extGuestOn = Move-ExtOption $GuestProfile 'ExtSetting_coopactions.key' 'Left'
    Close-SettingsMenu $GuestProfile

    # Inspect Host F8 extension page while hosting:
    $extHostOn = Open-ExtensionPage $HostProfile
    $hBanner = Get-ExtLabel $extHostOn 'ExtStatusBanner'
    if ($hBanner.text -notlike '*房主已启用合作玩法拓展包*' -or $hBanner.text -notlike '*2*') {
        throw "Host connected status banner mismatch: $($hBanner.text)"
    }
    $extHostOn = Move-ExtOption $HostProfile 'ExtSetting_coopactions.duet' 'Right'
    if ((Get-ExtOptionValue $extHostOn 'ExtSetting_coopactions.duet') -ne '关闭') {
        throw "Locked HostRule CoopDuet was illegally modified in F8 UI while hosting!"
    }
    Close-SettingsMenu $HostProfile
    Write-Host "  [OK] Connected F8 UI displays synced 0x05FF rules, enforces (已锁定) on HostRules, keeps Local key editable."
    $results.Add('[PASS] Act II: 联机态 0x05FF 规则位同步展示、HostRule 锁定拦截与本机快捷键即时可调')
    Pause-View

    # =========================================================================
    # ACT III: LIVE RULES BITMASK SYNC -> GAMEPLAY INTERCEPTION & RECOVERY
    # =========================================================================
    Write-Host "`n================ ACT III: LIVE RULES SYNC, INTERCEPTION & RECOVERY ================"

    # --- [1/5] CoopDuet (0x05FF blocked -> 0x07FF recovered) ---
    Write-Host "`n--- [1/5] CoopDuet: 0x05FF 拦截 -> 0x07FF 恢复 ---"
    Position-Pair 'Tut_02' -hostX 136.0 -guestX 138.8 -hostFace 'Right' -guestFace 'Left'
    Apply-BothStates @{ stats = @{ masks = 7; health = 7; extraSilk = 9; silk = 18 }; cheats = @{ invincible = $true } } `
                     @{ stats = @{ masks = 7; health = 7; extraSilk = 9; silk = 18 }; cheats = @{ invincible = $true } }
    Start-Sleep -Milliseconds 400
    Write-Host ("  Pre-blocked Host : " + (Read-ProbeState $HostProfile  'pre-duet-off-h'))
    Write-Host ("  Pre-blocked Guest: " + (Read-ProbeState $GuestProfile 'pre-duet-off-g'))
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Run-PairInput 'Tut_02' `
        @(@{ ms = 1800; keys = @('Needolin') }, @{ ms = 300; keys = @() }) `
        @(@{ ms = 1800; keys = @('Needolin') }, @{ ms = 300; keys = @() })
    if ((Find-LogSince $HostProfile '\[coop-actions\] duet\.active') -or (Find-LogSince $GuestProfile '\[coop-actions\] duet\.active')) {
        throw 'CoopDuet triggered while disabled (rules=0x05FF)!'
    }
    Write-Host "  [OK] CoopDuet=false intercepted Needolin Duet on both peers."

    Set-HostRuleFlagAndSync 'CoopDuet' $true '0x07FF'
    $duetRecovered = $false
    for ($dTry = 1; $dTry -le 2; $dTry++) {
        Position-Pair 'Tut_02' -hostX 136.0 -guestX 138.8 -hostFace 'Right' -guestFace 'Left'
        Apply-BothStates @{ stats = @{ health = 7; silk = 18 }; cheats = @{ invincible = $true } } `
                         @{ stats = @{ health = 7; silk = 18 }; cheats = @{ invincible = $true } }
        Start-Sleep -Milliseconds 900
        $null = Invoke-RoomRpc $manifests[$HostProfile]  'wait.until' @{ timeoutMs = 8000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 12
        $null = Invoke-RoomRpc $manifests[$GuestProfile] 'wait.until' @{ timeoutMs = 8000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 12
        Write-Host (("  Pre-recov[{0}] Host : " -f $dTry) + (Read-ProbeState $HostProfile  "pre-duet-on-h-$dTry"))
        Write-Host (("  Pre-recov[{0}] Guest: " -f $dTry) + (Read-ProbeState $GuestProfile "pre-duet-on-g-$dTry"))
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Run-PairInput 'Tut_02' `
            @(@{ ms = 120; keys = @() }, @{ ms = 1800; keys = @('Needolin') }, @{ ms = 300; keys = @() }) `
            @(@{ ms = 120; keys = @() }, @{ ms = 1800; keys = @('Needolin') }, @{ ms = 300; keys = @() })
        $dh = Find-LogSince $HostProfile  '\[coop-actions\] duet\.active links=1 performers=2'
        $dg = Find-LogSince $GuestProfile '\[coop-actions\] duet\.active links=1 performers=2'
        if ($dh -and $dg) {
            Write-Host "  $dh"
            Write-Host "  $dg"
            $duetRecovered = $true
            break
        }
        Write-Host "  Duet attempt $dTry did not match both peers yet (h=$([bool]$dh), g=$([bool]$dg)); retrying..."
    }
    if (!$duetRecovered) { throw 'CoopDuet did not recover after re-enabling 0x07FF!' }
    $results.Add('[PASS] Rule 1/5 CoopDuet: 0x05FF 拦截 -> 实时同步 0x07FF 恢复')

    # --- [2/5] CoopClash (0x07BF blocked -> 0x07FF recovered) ---
    Write-Host "`n--- [2/5] CoopClash: 0x07BF 拦截 -> 0x07FF 恢复 ---"
    Set-HostRuleFlagAndSync 'CoopClash' $false '0x07BF'
    Position-Pair 'Tut_02' -hostX 135.6 -guestX 138.6 -hostFace 'Right' -guestFace 'Left'
    $clashSteps = @(
        @{ ms = 140; keys = @('Attack') }, @{ ms = 320; keys = @() },
        @{ ms = 140; keys = @('Attack') }, @{ ms = 320; keys = @() },
        @{ ms = 140; keys = @('Attack') }, @{ ms = 220; keys = @() }
    )
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Run-PairInput 'Tut_02' $clashSteps $clashSteps
    if ((Find-LogSince $HostProfile '\[coop-actions\] friendly-clash\.(hit|remote)') -or
        (Find-LogSince $GuestProfile '\[coop-actions\] friendly-clash\.(hit|remote)')) {
        throw 'CoopClash triggered while disabled (rules=0x07BF)!'
    }
    Write-Host "  [OK] CoopClash=false intercepted Friendly Needle Clash on both peers."

    Set-HostRuleFlagAndSync 'CoopClash' $true '0x07FF'
    $clashRecovered = $null
    for ($cTry = 1; $cTry -le 2; $cTry++) {
        Position-Pair 'Tut_02' -hostX 135.6 -guestX 138.6 -hostFace 'Right' -guestFace 'Left'
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Run-PairInput 'Tut_02' $clashSteps $clashSteps
        $clashRecovered = Find-LogSince $HostProfile '\[coop-actions\] friendly-clash\.(hit|remote)'
        if (!$clashRecovered) { $clashRecovered = Find-LogSince $GuestProfile '\[coop-actions\] friendly-clash\.(hit|remote)' }
        if ($clashRecovered) { break }
    }
    if (!$clashRecovered) { throw 'CoopClash did not recover after re-enabling 0x07FF!' }
    Write-Host "  $clashRecovered"
    $results.Add('[PASS] Rule 2/5 CoopClash: 0x07BF 拦截 -> 实时同步 0x07FF 恢复')

    # --- [3/5] CoopAid (0x07F7 blocked -> 0x07FF recovered) ---
    Write-Host "`n--- [3/5] CoopAid: 0x07F7 拦截 -> 0x07FF 恢复 ---"
    Set-HostRuleFlagAndSync 'CoopAid' $false '0x07F7'
    Position-Pair 'Tut_02' -hostX 136.0 -guestX 138.6 -hostFace 'Right' -guestFace 'Left'
    Apply-BothStates `
        @{ stats = @{ masks = 7; health = 7; extraSilk = 9; silk = 18 }; cheats = @{ invincible = $false } } `
        @{ stats = @{ masks = 7; health = 3; extraSilk = 9; silk = 0  }; cheats = @{ invincible = $false } }
    Start-Sleep -Milliseconds 450
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G hold 2100' '\[coop-actions\] probe\.key key=G mode=hold' 5 | Out-Host
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 220; keys = @('Cast') }, @{ ms = 1800; keys = @() }
    ) } 20
    $gHpBlocked = [int](Query-Client $GuestProfile @{ playerDataFields = @('health') }).playerData.health
    if ($gHpBlocked -ne 3 -or (Find-LogSince $HostProfile '\[coop-actions\] aid\.(begin|send|applied)')) {
        throw "CoopAid was not intercepted while disabled (rules=0x07F7, Guest HP=$gHpBlocked)!"
    }
    Write-Host "  [OK] CoopAid=false intercepted G + Bind Assist Heal (Guest HP stayed 3)."

    Set-HostRuleFlagAndSync 'CoopAid' $true '0x07FF'
    Apply-BothStates `
        @{ stats = @{ masks = 7; health = 7; extraSilk = 9; silk = 18 }; cheats = @{ invincible = $false } } `
        @{ stats = @{ masks = 7; health = 3; extraSilk = 9; silk = 0  }; cheats = @{ invincible = $false } }
    $aidReadyDeadline = [DateTime]::UtcNow.AddSeconds(6)
    do {
        $gsAid = Read-ProbeState $GuestProfile 'aid-recov-pre'
        if ($gsAid -match 'canBeAided=True') { break }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $aidReadyDeadline)
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Send-CoopProbe $HostProfile 'key G hold 2100' '\[coop-actions\] probe\.key key=G mode=hold' 5 | Out-Host
    $null = Invoke-RoomRpc $manifests[$HostProfile] 'input.route' @{ scene = 'Tut_02'; steps = @(
        @{ ms = 220; keys = @('Cast') }, @{ ms = 1800; keys = @() }
    ) } 20
    Wait-LogSince $HostProfile  '\[coop-actions\] aid\.applied target=\d+ seq=\d+' 8 | Out-Host
    Wait-LogSince $GuestProfile '\[coop-actions\] aid\.answer sender=\d+ seq=\d+ result=Applied' 8 | Out-Host
    $gHpRecov = [int](Query-Client $GuestProfile @{ playerDataFields = @('health') }).playerData.health
    if ($gHpRecov -ne 5) { throw "CoopAid recovery expected Guest HP=5, got $gHpRecov." }
    $results.Add('[PASS] Rule 3/5 CoopAid: 0x07F7 拦截 -> 实时同步 0x07FF 恢复 (Guest HP 3->5)')

    # --- [4/5] CoopSilkCombos (0x03FF blocked -> 0x07FF recovered) ---
    Write-Host "`n--- [4/5] CoopSilkCombos: 0x03FF 拦截 -> 0x07FF 恢复 ---"
    Set-HostRuleFlagAndSync 'CoopSilkCombos' $false '0x03FF'
    Position-Pair 'Tut_02' -hostX 136.0 -guestX 138.8 -hostFace 'Right' -guestFace 'Left'
    Apply-BothStates @{ stats = @{ masks = 7; health = 4; silk = 18 }; cheats = @{ invincible = $true } } `
                     @{ stats = @{ masks = 7; health = 4; silk = 18 }; cheats = @{ invincible = $true } }
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Run-PairInput 'Tut_02' `
        @(@{ ms = 220; keys = @('Cast') }, @{ ms = 1700; keys = @() }) `
        @(@{ ms = 220; keys = @('Cast') }, @{ ms = 1700; keys = @() })
    if ((Find-LogSince $HostProfile '\[coop-actions\] twin-cocoon\.live') -or
        (Find-LogSince $GuestProfile '\[coop-actions\] twin-cocoon\.live')) {
        throw 'Twin Cocoon combo triggered while CoopSilkCombos=false (0x03FF)!'
    }
    Write-Host "  [OK] CoopSilkCombos=false intercepted Twin Cocoon combo on both peers."

    Set-HostRuleFlagAndSync 'CoopSilkCombos' $true '0x07FF'
    Apply-BothStates @{ stats = @{ masks = 7; health = 4; silk = 18 }; cheats = @{ invincible = $true } } `
                     @{ stats = @{ masks = 7; health = 4; silk = 18 }; cheats = @{ invincible = $true } }
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Run-PairInput 'Tut_02' `
        @(@{ ms = 220; keys = @('Cast') }, @{ ms = 1800; keys = @() }) `
        @(@{ ms = 220; keys = @('Cast') }, @{ ms = 1800; keys = @() })
    Wait-LogSince $HostProfile '\[coop-actions\] twin-cocoon\.live' 8 | Out-Host
    Wait-LogSince $HostProfile '\[coop-actions\] twin-cocoon\.burst' 8 | Out-Host
    $results.Add('[PASS] Rule 4/5 CoopSilkCombos: 0x03FF 拦截 -> 实时同步 0x07FF 恢复 (Twin Cocoon)')

    # --- [5/5] MasterEnabled (0x07FE master OFF -> UI status + all blocked -> 0x07FF recovered) ---
    Write-Host "`n--- [5/5] MasterEnabled: 0x07FE 总开关关闭拦截 -> 0x07FF 全局恢复 ---"
    Set-HostRuleFlagAndSync 'MasterEnabled' $false '0x07FE'
    $gMasterOffState = Read-ProbeState $GuestProfile 'master-off-g'
    if ($gMasterOffState -notmatch 'active=False rules=0x07FE') {
        throw "Guest did not deactivate when MasterEnabled=false ($gMasterOffState)."
    }

    # Verify Guest F8 extension page banner updates live to master-disabled notice!
    $extGuestMasterOff = Open-ExtensionPage $GuestProfile
    $gMasterBanner = Get-ExtLabel $extGuestMasterOff 'ExtStatusBanner'
    if ($gMasterBanner.text -notlike '*关闭合作玩法总开关*') {
        throw "Guest F8 banner did not reflect MasterEnabled=false: $($gMasterBanner.text)"
    }
    Close-SettingsMenu $GuestProfile

    # Both Needolin Duet & Friendly Clash must be blocked while MasterEnabled=false!
    Position-Pair 'Tut_02' -hostX 135.8 -guestX 138.6 -hostFace 'Right' -guestFace 'Left'
    Apply-BothStates @{ stats = @{ masks = 7; health = 7; extraSilk = 9; silk = 18 }; cheats = @{ invincible = $true } } `
                     @{ stats = @{ masks = 7; health = 7; extraSilk = 9; silk = 18 }; cheats = @{ invincible = $true } }
    Start-Sleep -Milliseconds 350
    Mark-Log $HostProfile; Mark-Log $GuestProfile
    Run-PairInput 'Tut_02' `
        @(@{ ms = 1500; keys = @('Needolin') }, @{ ms = 300; keys = @() }, @{ ms = 140; keys = @('Attack') }, @{ ms = 220; keys = @() }) `
        @(@{ ms = 1500; keys = @('Needolin') }, @{ ms = 300; keys = @() }, @{ ms = 140; keys = @('Attack') }, @{ ms = 220; keys = @() })
    if ((Find-LogSince $HostProfile '\[coop-actions\] (duet\.active|friendly-clash\.)') -or
        (Find-LogSince $GuestProfile '\[coop-actions\] (duet\.active|friendly-clash\.)')) {
        throw 'Co-op action triggered while MasterEnabled=false (0x07FE)!'
    }
    Write-Host "  [OK] MasterEnabled=false deactivated session, updated F8 banner, and blocked Duet + Clash."

    Set-HostRuleFlagAndSync 'MasterEnabled' $true '0x07FF'
    $masterRecovered = $false
    for ($mTry = 1; $mTry -le 2; $mTry++) {
        Position-Pair 'Tut_02' -hostX 136.0 -guestX 138.8 -hostFace 'Right' -guestFace 'Left'
        Apply-BothStates @{ stats = @{ health = 7; silk = 18 }; cheats = @{ invincible = $true } } `
                         @{ stats = @{ health = 7; silk = 18 }; cheats = @{ invincible = $true } }
        Start-Sleep -Milliseconds 900
        $null = Invoke-RoomRpc $manifests[$HostProfile]  'wait.until' @{ timeoutMs = 8000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 12
        $null = Invoke-RoomRpc $manifests[$GuestProfile] 'wait.until' @{ timeoutMs = 8000; scene = 'Tut_02'; ready = $true; heroCanInput = $true } 12
        Mark-Log $HostProfile; Mark-Log $GuestProfile
        Run-PairInput 'Tut_02' `
            @(@{ ms = 120; keys = @() }, @{ ms = 1800; keys = @('Needolin') }, @{ ms = 300; keys = @() }) `
            @(@{ ms = 120; keys = @() }, @{ ms = 1800; keys = @('Needolin') }, @{ ms = 300; keys = @() })
        $mh = Find-LogSince $HostProfile  '\[coop-actions\] duet\.active links=1 performers=2'
        $mg = Find-LogSince $GuestProfile '\[coop-actions\] duet\.active links=1 performers=2'
        if ($mh -and $mg) {
            Write-Host "  $mh"
            Write-Host "  $mg"
            $masterRecovered = $true
            break
        }
        Write-Host "  Master recovery duet attempt $mTry did not match yet (h=$([bool]$mh), g=$([bool]$mg)); retrying..."
    }
    if (!$masterRecovered) { throw 'MasterEnabled recovery did not restore Needolin Duet!' }
    $results.Add('[PASS] Rule 5/5 MasterEnabled: 0x07FE 总开关停用+F8状态同步+全局拦截 -> 实时同步 0x07FF 恢复')

    # Reset config defaults cleanly on both clients.
    Send-CoopProbe $HostProfile  'rules reset' '\[coop-actions\] probe\.rules action=reset' 8 | Out-Null
    Send-CoopProbe $GuestProfile 'rules reset' '\[coop-actions\] probe\.rules action=reset' 8 | Out-Null

    foreach ($p in @($HostProfile, $GuestProfile)) {
        $bad = @(Select-String -LiteralPath $manifests[$p].liveBepInExLog -Pattern 'SilkConnect CoopActions.*(Error|Exception)|CoopActions.*Exception')
        if ($bad.Count -gt 0) { throw "Runtime exception in $p log: $($bad[0].Line)" }
    }

    Write-Host "`n================ OPTION C: ALL SETTINGS MENU & LIVE RULES SYNC TESTS PASSED ================"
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
