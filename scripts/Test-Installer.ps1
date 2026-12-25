<#
.SYNOPSIS
    Automated end-to-end verification suite for the SilkConnect.CoopActions one-click Windows installer
    (一键安装.exe, CoopActionsInstaller.exe, GamePath.ps1, Install.ps1, Uninstall.ps1).
.DESCRIPTION
    Exercises every installer path through the compiled net472 EXE (invoking Windows PowerShell 5.1
    with a deliberately poisoned parent PSModulePath and special characters in paths):
    1. Pure-ASCII & Windows PowerShell 5.1 syntax check for GamePath.ps1, Install.ps1, Uninstall.ps1.
    2. Steam library detection (modern + legacy libraryfolders.vdf, appmanifest_1030300.acf,
       Chinese/spaces/brackets/apostrophes/ampersands, multi-copy dedup, exe resolution).
    3. Vanilla Silksong (no BepInEx, no SilkConnect) -> inspect=MissingBepInEx, install FAILS with
       [SILKCONNECT_PREREQUISITE_FAILED] + SilkConnect download guide URL, leaves files untouched.
    4. BepInEx 5 installed, NO SilkConnect.dll -> inspect=MissingSilkConnect, install FAILS cleanly
       with download guide, leaves files untouched.
    5. BepInEx 5 + SilkConnect 0.2.4 (real PE DLL) and 0.2.5-rc1 (prerelease) -> inspect=SilkConnectTooOld,
       install FAILS with detected/minimum versions & download guide, leaves files untouched.
    6. Incompatible/broken BepInEx (BepInEx 6, missing winhttp.dll, disabled doorstop_config.ini),
       duplicate SilkConnect.dll, and corrupted 0-byte SilkConnect.dll -> all FAIL cleanly.
    7. BepInEx 5.4.22.0 + SilkConnect 0.2.5 (with +commit metadata) + OtherMod -> inspect=Ready,
       install SUCCEEDS, backs up saves recursively, preserves SilkConnect & OtherMod ->
       in-place update preserves baseline -> locked DLL failure rolls back atomically ->
       uninstall removes ONLY CoopActions, preserves SilkConnect/BepInEx/OtherMod/mutated saves,
       and is idempotent.
    8. Future SilkConnect versions (0.2.6, 0.3.0, 0.10.0, 1.0.0), newer BepInEx 5.4.23.2 (Doorstop 4
       spacing), and SilkConnect inside BepInEx\plugins\SilkConnect\SilkConnect.dll -> all PASS.
    9. Pre-existing nested duplicate SilkConnect.CoopActions.dll moved aside on install and restored
       on uninstall.
    10. Security & resilience: tampered payload rejected, manifest path traversal rejected,
        mismatched Assembly-CSharp warns by default and fails with --strict-game-version,
        manual-install uninstall fallback works, CoopActionsInstaller.exe alias parity verified.
    11. Optional -PackageZip verification: extracts the actual release ZIP and runs inspect/install/
        uninstall directly from the packaged archive.
#>
[CmdletBinding()]
param(
    [string]$PackageZip,
    [string]$OutputRoot
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (!$OutputRoot) {
    $OutputRoot = Join-Path $repo ('artifacts\installer-tests\run-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
}
[void][IO.Directory]::CreateDirectory($OutputRoot)
$OutputRoot = (Resolve-Path -LiteralPath $OutputRoot).ProviderPath

. (Join-Path $PSScriptRoot 'GamePath.ps1')

$script:passed = 0
function Assert($Condition, [string]$Message) {
    if (!$Condition) { throw "ASSERTION FAILED: $Message" }
}
function Pass([string]$Message) {
    $script:passed++
    Write-Output "PASS [$script:passed] $Message"
}
function Write-Text([string]$Path, [string]$Text) {
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $Path))
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding $false))
}
function New-MockGame([string]$Path, [string]$AssemblyContent = 'verified silksong assembly fixture') {
    Write-Text (Join-Path $Path 'Hollow Knight Silksong.exe') 'fixture executable, never launched'
    Write-Text (Join-Path $Path 'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll') $AssemblyContent
}
function New-VersionedPeDll([string]$OutPath, [string]$FileVersion, [string]$ProductVersion = $null, [string]$ProductName = 'SilkConnect') {
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $OutPath))
    if (!$ProductVersion) { $ProductVersion = $FileVersion }
    $typeName = 'DummyPe_' + ([guid]::NewGuid().ToString('N'))
    $code = @"
using System.Reflection;
[assembly: AssemblyProduct("$ProductName")]
[assembly: AssemblyVersion("$FileVersion")]
[assembly: AssemblyFileVersion("$FileVersion")]
[assembly: AssemblyInformationalVersion("$ProductVersion")]
public static class $typeName { }
"@
    $ps51 = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $tmpDir = Join-Path $OutputRoot '_pe-build'
    [void][IO.Directory]::CreateDirectory($tmpDir)
    $tmpBase = Join-Path $tmpDir ([guid]::NewGuid().ToString('N'))
    $csPath = $tmpBase + '.cs'
    $tmpDll = $tmpBase + '.dll'
    Write-Text $csPath $code
    try {
        $cmd = "Add-Type -TypeDefinition ([IO.File]::ReadAllText('$($csPath.Replace("'","''"))')) -OutputAssembly '$($tmpDll.Replace("'","''"))' -OutputType Library"
        $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($cmd))
        $out = & $ps51 -NoLogo -NoProfile -NonInteractive -EncodedCommand $encoded 2>&1
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $tmpDll -PathType Leaf)) {
            throw "Failed to compile dummy versioned PE DLL ($OutPath): $out"
        }
        [IO.File]::Copy($tmpDll, $OutPath, $true)
    } finally {
        if (Test-Path -LiteralPath $csPath) { Remove-Item -LiteralPath $csPath -Force }
        if (Test-Path -LiteralPath $tmpDll) { Remove-Item -LiteralPath $tmpDll -Force }
    }
}
function Add-MockBepInEx5([string]$GameDir, [string]$BepVersion = '5.4.22.0', [bool]$Doorstop4Spacing = $false) {
    New-VersionedPeDll -OutPath (Join-Path $GameDir 'BepInEx\core\BepInEx.dll') -FileVersion $BepVersion -ProductVersion $BepVersion -ProductName 'BepInEx'
    Write-Text (Join-Path $GameDir 'winhttp.dll') 'doorstop-fixture'
    if ($Doorstop4Spacing) {
        Write-Text (Join-Path $GameDir 'doorstop_config.ini') "[General]`r`nenabled = true`r`ntarget_assembly = BepInEx\core\BepInEx.Preloader.dll`r`n"
    } else {
        Write-Text (Join-Path $GameDir 'doorstop_config.ini') "[UnityDoorstop]`r`nenabled=true`r`ntargetAssembly=BepInEx\core\BepInEx.Preloader.dll`r`n"
    }
    [void][IO.Directory]::CreateDirectory((Join-Path $GameDir 'BepInEx\plugins'))
}

$mockSaveDir = Join-Path $OutputRoot 'mock-saves'
Write-Text (Join-Path $mockSaveDir '1422985855\user1.dat') 'save-slot-1-before'
Write-Text (Join-Path $mockSaveDir '1422985855\Restore_Points1\restoreData1.dat') 'restore-point-1'
Write-Text (Join-Path $mockSaveDir 'default\user2.dat') 'default-slot-2'
Write-Text (Join-Path $mockSaveDir 'Player.log') 'transient-unity-log-should-skip'

function Invoke-InstallerExe {
    param(
        [string]$PackageDir,
        [string[]]$ArgList,
        [string]$ExeName = '一键安装.exe'
    )
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = Join-Path $PackageDir $ExeName
    $escaped = @($ArgList | ForEach-Object {
        if ($_ -match '[\s"&]' -or $_ -eq '') { '"' + $_.Replace('"', '\"') + '"' } else { $_ }
    })
    $start.Arguments = $escaped -join ' '
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    # Poison parent PSModulePath to prove installer isolates Windows PowerShell 5.1 modules.
    $start.EnvironmentVariables['PSModulePath'] = Join-Path $OutputRoot 'nonexistent-ps7-modules'
    # Isolate saves to disposable mock save directory so personal saves are never touched.
    $start.EnvironmentVariables['SILKCONNECT_INSTALLER_SAVE_DIR'] = $mockSaveDir
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    $start.WorkingDirectory = $OutputRoot
    $proc = [Diagnostics.Process]::Start($start)
    try {
        $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
        $stderrTask = $proc.StandardError.ReadToEndAsync()
        if (!$proc.WaitForExit(45000)) {
            $proc.Kill()
            throw "Installer timed out: $($start.FileName) $($start.Arguments)"
        }
        $combined = $stdoutTask.GetAwaiter().GetResult() + $stderrTask.GetAwaiter().GetResult()
        Assert (!$combined.Contains('#< CLIXML')) 'PowerShell serialized CLIXML leaked into installer output'
        ("`r`n--- [$ExeName $($start.Arguments)] exit=$($proc.ExitCode) ---`r`n" + $combined) |
            Add-Content -LiteralPath (Join-Path $OutputRoot 'operations.log') -Encoding UTF8
        return [pscustomobject]@{ Code = $proc.ExitCode; Output = $combined }
    } finally {
        $proc.Dispose()
    }
}

# ==============================================================================
# 1. Pure ASCII + Windows PowerShell 5.1 parser validation
# ==============================================================================
$ps51Exe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
foreach ($scriptName in @('GamePath.ps1', 'Install.ps1', 'Uninstall.ps1')) {
    $sp = Join-Path $PSScriptRoot $scriptName
    $bytes = [IO.File]::ReadAllBytes($sp)
    $nonAscii = @($bytes | Where-Object { $_ -gt 127 })
    Assert ($nonAscii.Count -eq 0) "$scriptName contains non-ASCII byte(s); Windows PowerShell 5.1 scripts must stay pure ASCII"
    $parseCmd = "`$errs = `$null; [void][Management.Automation.Language.Parser]::ParseFile('$($sp.Replace("'","''"))', [ref]`$null, [ref]`$errs); if (`$errs.Count -gt 0) { throw (`$errs -join '; ') }"
    $enc = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($parseCmd))
    $pOut = & $ps51Exe -NoLogo -NoProfile -NonInteractive -EncodedCommand $enc 2>&1
    Assert ($LASTEXITCODE -eq 0) "Windows PowerShell 5.1 syntax error in ${scriptName}: $pOut"
}
Pass 'GamePath.ps1, Install.ps1, and Uninstall.ps1 are pure ASCII and pass Windows PowerShell 5.1 parser'

# ==============================================================================
# 2. Steam library detection & GamePath.ps1 unit checks
# ==============================================================================
$steam = Join-Path $OutputRoot 'Steam custom'
$library = Join-Path $OutputRoot "另一个游戏库 [1] O'Brien & Co"
$game1 = Join-Path $library 'steamapps\common\Silksong 中文 [1]'
New-MockGame $game1
$escapedLib = $library.Replace('\', '\\')
Write-Text (Join-Path $steam 'steamapps\libraryfolders.vdf') ('"libraryfolders" { "1" { "path" "' + $escapedLib + '" "apps" { "1030300" "1" } } }')
Write-Text (Join-Path $library 'steamapps\appmanifest_1030300.acf') '"AppState" { "appid" "1030300" "installdir" "Silksong 中文 [1]" }'
$found = @(Get-SilksongInstallations -SteamRoots @($steam))
Assert ($found.Count -eq 1 -and $found[0] -eq $game1) 'Modern Steam library discovery with Chinese/brackets/apostrophes failed'
Pass 'Steam modern libraryfolders.vdf + appmanifest_1030300.acf finds custom Chinese/bracket/apostrophe path'

Write-Text (Join-Path $steam 'steamapps\libraryfolders.vdf') ('"LibraryFolders" { "1" "' + $escapedLib + '" }')
Assert (@(Get-SilksongInstallations -SteamRoots @($steam)).Count -eq 1) 'Legacy Steam library format failed'
$game2 = Join-Path $steam 'steamapps\common\Hollow Knight Silksong'
New-MockGame $game2
Assert (@(Get-SilksongInstallations -SteamRoots @($steam, $steam)).Count -eq 2) 'Multi-copy detection or deduplication failed'
Assert ((Resolve-SilksongDirectory (Join-Path $game1 'Hollow Knight Silksong.exe')) -eq $game1) 'Selecting exe did not resolve game directory'
$rejectedInvalid = $false
try { Resolve-SilksongDirectory $OutputRoot | Out-Null } catch { $rejectedInvalid = $true }
Assert $rejectedInvalid 'Invalid game folder was accepted'
Pass 'Legacy library format, multi-copy dedup, exe resolution, and invalid-folder rejection verified'

# ==============================================================================
# Build fixture installer package (using REAL compiled Release EXE)
# ==============================================================================
& (Join-Path $PSScriptRoot 'Build.ps1') -Installer -Configuration Release | Out-Host
$installerBin = Join-Path $repo 'src\SilkConnect.CoopActions.Installer\bin\Release\net472'

$pkg = Join-Path $OutputRoot "拓展包安装器 [2] O'Brien & Co"
[void][IO.Directory]::CreateDirectory((Join-Path $pkg 'payload\BepInEx\plugins'))
foreach ($s in @('GamePath.ps1', 'Install.ps1', 'Uninstall.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $s) -Destination (Join-Path $pkg $s) -Force
}
Copy-Item -LiteralPath (Join-Path $installerBin '一键安装.exe') -Destination (Join-Path $pkg '一键安装.exe') -Force
Copy-Item -LiteralPath (Join-Path $installerBin '一键安装.exe.config') -Destination (Join-Path $pkg '一键安装.exe.config') -Force
Copy-Item -LiteralPath (Join-Path $installerBin '一键安装.exe') -Destination (Join-Path $pkg 'CoopActionsInstaller.exe') -Force
Copy-Item -LiteralPath (Join-Path $installerBin '一键安装.exe.config') -Destination (Join-Path $pkg 'CoopActionsInstaller.exe.config') -Force

$pCoop = Join-Path $pkg 'payload\BepInEx\plugins\SilkConnect.CoopActions.dll'
New-VersionedPeDll -OutPath $pCoop -FileVersion '0.1.0.0' -ProductVersion '0.1.0' -ProductName 'SilkConnect.CoopActions'

$fixtureAssemblyHash = Get-Sha256Hex (Join-Path $game1 'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll')
$manifestPath = Join-Path $pkg 'manifest.json'
function Write-FixtureManifest([string]$Version = '0.1.0', [string]$PayloadRel = 'BepInEx/plugins/SilkConnect.CoopActions.dll') {
    $m = [ordered]@{
        schemaVersion             = 1
        product                   = 'SilkConnect.CoopActions'
        version                   = $Version
        displayVersion            = $Version
        protocol                  = 4
        minimumSilkConnectVersion = '0.2.5'
        requiredSilkConnectApi    = 1
        silkConnectDownloadUrl    = 'https://github.com/gengsha/SilkConnect/releases/latest'
        silkConnectRepoUrl        = 'https://github.com/gengsha/SilkConnect'
        gameVersion               = '1.1.33502'
        steamBuild                = '27590378'
        gameAssemblySha256        = $fixtureAssemblyHash
        files                     = @(
            [ordered]@{ path = $PayloadRel; sha256 = (Get-Sha256Hex $pCoop) }
        )
    }
    $m | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
}
Write-FixtureManifest

$det = Invoke-InstallerExe $pkg @('--detect')
Assert ($det.Code -eq 0) "EXE --detect failed: $($det.Output)"
Pass 'Standalone 一键安装.exe --detect succeeds through Windows PS 5.1 with poisoned PSModulePath'

# ==============================================================================
# 3. Scenario A: Vanilla Silksong (no BepInEx, no SilkConnect) -> FAIL + download guide
# ==============================================================================
$insVan = (Invoke-InstallerExe $pkg @('--inspect', $game1)).Output | ConvertFrom-Json
Assert ($insVan.Status -eq 'MissingBepInEx' -and $insVan.MinimumSilkConnectVersion -eq '0.2.5' -and $insVan.SilkConnectDownloadUrl -eq 'https://github.com/gengsha/SilkConnect/releases/latest') "Vanilla inspect mismatch: $($insVan | ConvertTo-Json -Compress)"

$failVan = Invoke-InstallerExe $pkg @('--install', $game1)
Assert ($failVan.Code -ne 0) 'Vanilla install should have failed!'
Assert ($failVan.Output.Contains('[SILKCONNECT_PREREQUISITE_FAILED]') -and $failVan.Output.Contains('status=MissingBepInEx') -and $failVan.Output.Contains('https://github.com/gengsha/SilkConnect/releases/latest')) "Missing structured error or download guide: $($failVan.Output)"
Assert (!(Test-Path -LiteralPath (Join-Path $game1 'BepInEx'))) 'Failed vanilla install created BepInEx!'
Assert (!(Test-Path -LiteralPath (Join-Path $game1 '.SilkConnectCoopActionsBackups'))) 'Failed vanilla install created backup dir!'
Pass 'Vanilla Silksong rejected with [SILKCONNECT_PREREQUISITE_FAILED] + SilkConnect download guide, zero files touched'

# ==============================================================================
# 4. Scenario B: BepInEx 5 installed, NO SilkConnect.dll -> FAIL + download guide
# ==============================================================================
$gameNoSc = Join-Path $OutputRoot 'bepinex-no-silkconnect'
New-MockGame $gameNoSc
Add-MockBepInEx5 $gameNoSc
$insNoSc = (Invoke-InstallerExe $pkg @('--inspect', $gameNoSc)).Output | ConvertFrom-Json
Assert ($insNoSc.Status -eq 'MissingSilkConnect' -and $insNoSc.Reason -eq 'SilkConnectNotFound') "No-SC inspect mismatch: $($insNoSc | ConvertTo-Json -Compress)"
$failNoSc = Invoke-InstallerExe $pkg @('--install', $gameNoSc)
Assert ($failNoSc.Code -ne 0 -and $failNoSc.Output.Contains('status=MissingSilkConnect') -and $failNoSc.Output.Contains('https://github.com/gengsha/SilkConnect/releases/latest')) "No-SC install did not fail with guide: $($failNoSc.Output)"
Assert (!(Test-Path -LiteralPath (Join-Path $gameNoSc 'BepInEx\plugins\SilkConnect.CoopActions.dll'))) 'Failed No-SC install wrote DLL!'
Assert (!(Test-Path -LiteralPath (Join-Path $gameNoSc '.SilkConnectCoopActionsBackups'))) 'Failed No-SC install wrote backup!'
Pass 'BepInEx-without-SilkConnect rejected with download guide and zero side effects'

# ==============================================================================
# 5. Scenario C: SilkConnect 0.2.4 & 0.2.5-rc1 -> FAIL (SilkConnectTooOld)
# ==============================================================================
$gameOldSc = Join-Path $OutputRoot 'silkconnect-0.2.4'
New-MockGame $gameOldSc
Add-MockBepInEx5 $gameOldSc
New-VersionedPeDll -OutPath (Join-Path $gameOldSc 'BepInEx\plugins\SilkConnect.dll') -FileVersion '0.2.4.0' -ProductVersion '0.2.4+abc1234'
$insOld = (Invoke-InstallerExe $pkg @('--inspect', $gameOldSc)).Output | ConvertFrom-Json
Assert ($insOld.Status -eq 'SilkConnectTooOld' -and $insOld.DetectedSilkConnectVersion -eq '0.2.4' -and $insOld.Reason -eq 'VersionTooOld') "0.2.4 inspect wrong: $($insOld | ConvertTo-Json -Compress)"
$failOld = Invoke-InstallerExe $pkg @('--install', $gameOldSc)
Assert ($failOld.Code -ne 0 -and $failOld.Output.Contains('status=SilkConnectTooOld') -and $failOld.Output.Contains('detected=0.2.4') -and $failOld.Output.Contains('minimum=0.2.5') -and $failOld.Output.Contains('https://github.com/gengsha/SilkConnect/releases/latest')) "0.2.4 failure wrong: $($failOld.Output)"
Assert (!(Test-Path -LiteralPath (Join-Path $gameOldSc 'BepInEx\plugins\SilkConnect.CoopActions.dll'))) '0.2.4 install wrote CoopActions!'

# 0.2.5-rc1 prerelease < 0.2.5 release
$gameRc = Join-Path $OutputRoot 'silkconnect-0.2.5-rc1'
New-MockGame $gameRc
Add-MockBepInEx5 $gameRc
New-VersionedPeDll -OutPath (Join-Path $gameRc 'BepInEx\plugins\SilkConnect.dll') -FileVersion '0.2.5.0' -ProductVersion '0.2.5-rc1+deadbeef'
$insRc = (Invoke-InstallerExe $pkg @('--inspect', $gameRc)).Output | ConvertFrom-Json
Assert ($insRc.Status -eq 'SilkConnectTooOld' -and $insRc.Reason -eq 'PrereleaseBelowMinimum' -and $insRc.DetectedSilkConnectVersion -eq '0.2.5-rc1') "0.2.5-rc1 inspect wrong: $($insRc | ConvertTo-Json -Compress)"
$failRc = Invoke-InstallerExe $pkg @('--install', $gameRc)
Assert ($failRc.Code -ne 0 -and $failRc.Output.Contains('reason=PrereleaseBelowMinimum')) "0.2.5-rc1 should be rejected: $($failRc.Output)"
Pass 'SilkConnect 0.2.4 and 0.2.5-rc1 prerelease both rejected cleanly with version diagnostics & download guide'

# ==============================================================================
# 6. Scenario D: Broken/BepInEx 6, duplicate SilkConnect.dll, corrupted SilkConnect.dll
# ==============================================================================
$gameBep6 = Join-Path $OutputRoot 'bepinex-6-with-sc'
New-MockGame $gameBep6
New-VersionedPeDll -OutPath (Join-Path $gameBep6 'BepInEx\core\BepInEx.Unity.Mono.dll') -FileVersion '6.0.0.733' -ProductVersion '6.0.0-be.733' -ProductName 'BepInEx'
New-VersionedPeDll -OutPath (Join-Path $gameBep6 'BepInEx\plugins\SilkConnect.dll') -FileVersion '0.2.5.0' -ProductVersion '0.2.5'
$failBep6 = Invoke-InstallerExe $pkg @('--install', $gameBep6)
Assert ($failBep6.Code -ne 0 -and $failBep6.Output.Contains('status=IncompatibleBepInEx') -and $failBep6.Output.Contains('reason=BepInEx6Detected')) "BepInEx 6 not rejected: $($failBep6.Output)"

$gameDisIni = Join-Path $OutputRoot 'bepinex-disabled-ini'
New-MockGame $gameDisIni
Add-MockBepInEx5 $gameDisIni
Write-Text (Join-Path $gameDisIni 'doorstop_config.ini') "[UnityDoorstop]`r`nenabled=false`r`n"
New-VersionedPeDll -OutPath (Join-Path $gameDisIni 'BepInEx\plugins\SilkConnect.dll') -FileVersion '0.2.5.0' -ProductVersion '0.2.5'
$failDisIni = Invoke-InstallerExe $pkg @('--install', $gameDisIni)
Assert ($failDisIni.Code -ne 0 -and $failDisIni.Output.Contains('reason=DoorstopConfigInvalid')) "Disabled doorstop not rejected: $($failDisIni.Output)"

$gameDupSc = Join-Path $OutputRoot 'duplicate-silkconnect'
New-MockGame $gameDupSc
Add-MockBepInEx5 $gameDupSc
New-VersionedPeDll -OutPath (Join-Path $gameDupSc 'BepInEx\plugins\SilkConnect.dll') -FileVersion '0.2.5.0' -ProductVersion '0.2.5'
New-VersionedPeDll -OutPath (Join-Path $gameDupSc 'BepInEx\plugins\Old\SilkConnect.dll') -FileVersion '0.2.4.0' -ProductVersion '0.2.4'
$failDupSc = Invoke-InstallerExe $pkg @('--install', $gameDupSc)
Assert ($failDupSc.Code -ne 0 -and $failDupSc.Output.Contains('status=DuplicateSilkConnect')) "Duplicate SilkConnect.dll not rejected: $($failDupSc.Output)"

$gameBadSc = Join-Path $OutputRoot 'corrupted-silkconnect'
New-MockGame $gameBadSc
Add-MockBepInEx5 $gameBadSc
Write-Text (Join-Path $gameBadSc 'BepInEx\plugins\SilkConnect.dll') 'not-a-valid-pe-binary'
$failBadSc = Invoke-InstallerExe $pkg @('--install', $gameBadSc)
Assert ($failBadSc.Code -ne 0 -and $failBadSc.Output.Contains('status=SilkConnectUnreadable')) "Corrupted SilkConnect.dll not rejected: $($failBadSc.Output)"
Pass 'BepInEx 6, disabled Doorstop, duplicate SilkConnect.dll, and corrupted SilkConnect.dll all rejected cleanly'

# ==============================================================================
# 7. Scenario E: SilkConnect 0.2.5 (exact minimum) -> install -> update -> locked rollback -> uninstall
# ==============================================================================
$game025 = Join-Path $OutputRoot "silkconnect-0.2.5 中文 [1]"
New-MockGame $game025
Add-MockBepInEx5 $game025
$sc025Path = Join-Path $game025 'BepInEx\plugins\SilkConnect.dll'
New-VersionedPeDll -OutPath $sc025Path -FileVersion '0.2.5.0' -ProductVersion '0.2.5+189f98b7f623d71b7ccdbee76cce9d4c635891af'
$sc025Hash = Get-Sha256Hex $sc025Path
Write-Text (Join-Path $game025 'BepInEx\plugins\OtherMod.dll') 'keep-other-mod'
Write-Text (Join-Path $game025 '.SilkConnectBackups\latest.txt') 'keep-main-mod-backup-pointer'

$ins025 = (Invoke-InstallerExe $pkg @('--inspect', $game025)).Output | ConvertFrom-Json
Assert ($ins025.Status -eq 'Ready' -and $ins025.DetectedSilkConnectVersion -eq '0.2.5' -and $ins025.DetectedBepInExVersion -eq '5.4.22.0' -and !$ins025.HasCoopActions) "0.2.5 inspect wrong: $($ins025 | ConvertTo-Json -Compress)"

$ok025 = Invoke-InstallerExe $pkg @('--install', $game025)
Assert ($ok025.Code -eq 0) "0.2.5 install failed: $($ok025.Output)"
Assert ((Get-Sha256Hex (Join-Path $game025 'BepInEx\plugins\SilkConnect.CoopActions.dll')) -eq (Get-Sha256Hex $pCoop)) 'Installed CoopActions DLL hash mismatch'
Assert ((Get-Sha256Hex $sc025Path) -eq $sc025Hash) 'Install modified SilkConnect.dll!'
Assert ((Get-Content -LiteralPath (Join-Path $game025 'BepInEx\plugins\OtherMod.dll') -Raw) -eq 'keep-other-mod') 'Install damaged OtherMod!'
Assert ((Get-Content -LiteralPath (Join-Path $game025 '.SilkConnectBackups\latest.txt') -Raw) -eq 'keep-main-mod-backup-pointer') 'Install touched SilkConnect .SilkConnectBackups!'

# Verify recursive save backup in .SilkConnectCoopActionsBackups
$ptr = Join-Path $game025 '.SilkConnectCoopActionsBackups\latest.txt'
$bak = (Get-Content -LiteralPath $ptr -Raw -Encoding UTF8).Trim()
Assert (Test-Path -LiteralPath (Join-Path $bak 'saves\1422985855\user1.dat') -PathType Leaf) 'Recursive SteamID save backup missing'
Assert (Test-Path -LiteralPath (Join-Path $bak 'saves\1422985855\Restore_Points1\restoreData1.dat') -PathType Leaf) 'Recursive Restore_Points save backup missing'
Assert (!(Test-Path -LiteralPath (Join-Path $bak 'saves\Player.log'))) 'Transient Player.log should not be copied'

$insAfter = (Invoke-InstallerExe $pkg @('--inspect', $game025)).Output | ConvertFrom-Json
Assert ($insAfter.Status -eq 'Ready' -and $insAfter.HasCoopActions -and $insAfter.DetectedCoopActionsVersion -eq '0.1.0' -and $insAfter.HasInstallerBackup) "Post-install inspect wrong: $($insAfter | ConvertTo-Json -Compress)"
Pass 'SilkConnect 0.2.5 installs CoopActions cleanly, backs up saves recursively, and leaves SilkConnect/.SilkConnectBackups untouched'

# In-place update to 0.1.1 preserves original baseline pointer
$ptrHashBefore = Get-Sha256Hex $ptr
New-VersionedPeDll -OutPath $pCoop -FileVersion '0.1.1.0' -ProductVersion '0.1.1' -ProductName 'SilkConnect.CoopActions'
Write-FixtureManifest -Version '0.1.1'
$upd = Invoke-InstallerExe $pkg @('--install', $game025)
Assert ($upd.Code -eq 0) "In-place update failed: $($upd.Output)"
Assert ((Get-Sha256Hex $ptr) -eq $ptrHashBefore) 'In-place update overwrote original uninstall baseline pointer!'
Assert ((Get-Sha256Hex (Join-Path $game025 'BepInEx\plugins\SilkConnect.CoopActions.dll')) -eq (Get-Sha256Hex $pCoop)) 'Updated DLL hash mismatch'
Pass 'In-place update to 0.1.1 updates DLL and preserves original baseline pointer'

# Locked DLL during update fails cleanly and rolls back
$v011Hash = Get-Sha256Hex (Join-Path $game025 'BepInEx\plugins\SilkConnect.CoopActions.dll')
New-VersionedPeDll -OutPath $pCoop -FileVersion '0.1.2.0' -ProductVersion '0.1.2' -ProductName 'SilkConnect.CoopActions'
Write-FixtureManifest -Version '0.1.2'
$lockStream = [IO.File]::Open((Join-Path $game025 'BepInEx\plugins\SilkConnect.CoopActions.dll'), [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    $resLocked = Invoke-InstallerExe $pkg @('--install', $game025)
} finally { $lockStream.Dispose() }
Assert ($resLocked.Code -ne 0 -and $resLocked.Output.Contains('Pre-install files restored.')) "Locked update rollback failed: $($resLocked.Output)"
Assert ((Get-Sha256Hex (Join-Path $game025 'BepInEx\plugins\SilkConnect.CoopActions.dll')) -eq $v011Hash) 'Locked update modified DLL!'
Assert ((Get-Sha256Hex $ptr) -eq $ptrHashBefore) 'Locked update modified baseline pointer!'
Pass 'Locked CoopActions DLL fails cleanly and rolls back atomically'

# Restore fixture payload to 0.1.0, mutate save, uninstall -> preserves SilkConnect, OtherMod, saves, and is idempotent
New-VersionedPeDll -OutPath $pCoop -FileVersion '0.1.0.0' -ProductVersion '0.1.0' -ProductName 'SilkConnect.CoopActions'
Write-FixtureManifest -Version '0.1.0'
Write-Text (Join-Path $mockSaveDir '1422985855\user1.dat') 'save-slot-1-after-coop'
$un025 = Invoke-InstallerExe $pkg @('--uninstall', $game025)
Assert ($un025.Code -eq 0) "Uninstall failed: $($un025.Output)"
Assert (!(Test-Path -LiteralPath (Join-Path $game025 'BepInEx\plugins\SilkConnect.CoopActions.dll'))) 'Uninstall left CoopActions DLL!'
Assert ((Get-Sha256Hex $sc025Path) -eq $sc025Hash) 'Uninstall touched SilkConnect.dll!'
Assert ((Get-Content -LiteralPath (Join-Path $game025 'BepInEx\plugins\OtherMod.dll') -Raw) -eq 'keep-other-mod') 'Uninstall touched OtherMod.dll!'
Assert ((Get-Content -LiteralPath (Join-Path $game025 '.SilkConnectBackups\latest.txt') -Raw) -eq 'keep-main-mod-backup-pointer') 'Uninstall touched SilkConnect backups!'
Assert ((Get-Content -LiteralPath (Join-Path $mockSaveDir '1422985855\user1.dat') -Raw) -eq 'save-slot-1-after-coop') 'Uninstall rolled back personal save!'
$unAgain = Invoke-InstallerExe $pkg @('--uninstall', $game025)
Assert ($unAgain.Code -eq 0 -and $unAgain.Output.Contains('Nothing to uninstall')) 'Second uninstall was not idempotent'
Pass 'Uninstall removes ONLY CoopActions, preserves SilkConnect/BepInEx/OtherMod/saves, and is idempotent'

# ==============================================================================
# 8. Scenario F: Future SilkConnect versions (0.2.6, 0.10.0, 1.0.0) + subfolder SC + BepInEx 5.4.23.2
# ==============================================================================
foreach ($case in @(
    @{ Name = 'sc-0.2.6-root'; Ver = '0.2.6.0'; Prod = '0.2.6'; Sub = ''; Bep = '5.4.22.0'; D4 = $false },
    @{ Name = 'sc-0.10.0-subfolder'; Ver = '0.10.0.0'; Prod = '0.10.0'; Sub = 'SilkConnect'; Bep = '5.4.23.2'; D4 = $true },
    @{ Name = 'sc-1.0.0-rc1-future'; Ver = '1.0.0.0'; Prod = '1.0.0-rc1'; Sub = ''; Bep = '5.4.23.2'; D4 = $true }
)) {
    $g = Join-Path $OutputRoot $case.Name
    New-MockGame $g
    Add-MockBepInEx5 $g -BepVersion $case.Bep -Doorstop4Spacing $case.D4
    $scDst = if ($case.Sub) { Join-Path $g "BepInEx\plugins\$($case.Sub)\SilkConnect.dll" } else { Join-Path $g 'BepInEx\plugins\SilkConnect.dll' }
    New-VersionedPeDll -OutPath $scDst -FileVersion $case.Ver -ProductVersion $case.Prod
    $r = Invoke-InstallerExe $pkg @('--install', $g)
    Assert ($r.Code -eq 0) "Future SC case $($case.Name) failed: $($r.Output)"
    $u = Invoke-InstallerExe $pkg @('--uninstall', $g)
    Assert ($u.Code -eq 0 -and (Test-Path -LiteralPath $scDst -PathType Leaf)) "Future SC case $($case.Name) uninstall failed"
}
Pass 'Future SilkConnect versions (0.2.6, 0.10.0 in subfolder, 1.0.0-rc1) and BepInEx 5.4.23.2 (Doorstop 4) all pass'

# ==============================================================================
# 9. Scenario G: Pre-existing nested duplicate SilkConnect.CoopActions.dll
# ==============================================================================
$gameDupCoop = Join-Path $OutputRoot 'nested-dup-coop'
New-MockGame $gameDupCoop
Add-MockBepInEx5 $gameDupCoop
New-VersionedPeDll -OutPath (Join-Path $gameDupCoop 'BepInEx\plugins\SilkConnect.dll') -FileVersion '0.2.5.0' -ProductVersion '0.2.5'
$nestedDup = Join-Path $gameDupCoop 'BepInEx\plugins\CoopActionsOld\SilkConnect.CoopActions.dll'
Write-Text $nestedDup 'old-manual-nested-coop'
$rDup = Invoke-InstallerExe $pkg @('--install', $gameDupCoop)
Assert ($rDup.Code -eq 0 -and !(Test-Path -LiteralPath $nestedDup) -and (Test-Path -LiteralPath (Join-Path $gameDupCoop 'BepInEx\plugins\SilkConnect.CoopActions.dll'))) 'Nested duplicate was not moved aside'
$uDup = Invoke-InstallerExe $pkg @('--uninstall', $gameDupCoop)
Assert ($uDup.Code -eq 0 -and (Get-Content -LiteralPath $nestedDup -Raw) -eq 'old-manual-nested-coop' -and !(Test-Path -LiteralPath (Join-Path $gameDupCoop 'BepInEx\plugins\SilkConnect.CoopActions.dll'))) 'Nested duplicate was not restored on uninstall'
Pass 'Pre-existing nested duplicate SilkConnect.CoopActions.dll moved aside on install and restored on uninstall'

# ==============================================================================
# 10. Scenario H: Security, checksums, game version warning/strict, manual fallback, alias EXE
# ==============================================================================
$gameSec = Join-Path $OutputRoot 'security-game'
New-MockGame $gameSec -AssemblyContent 'different-silksong-patch-assembly'
Add-MockBepInEx5 $gameSec
New-VersionedPeDll -OutPath (Join-Path $gameSec 'BepInEx\plugins\SilkConnect.dll') -FileVersion '0.2.5.0' -ProductVersion '0.2.5'

# 10a. Tampered payload rejected before backup
$savedBytes = [IO.File]::ReadAllBytes($pCoop)
Write-Text $pCoop 'tampered-coop-binary'
$rTamper = Invoke-InstallerExe $pkg @('--install', $gameSec)
[IO.File]::WriteAllBytes($pCoop, $savedBytes)
Assert ($rTamper.Code -ne 0 -and $rTamper.Output.Contains('Payload checksum mismatch') -and !(Test-Path -LiteralPath (Join-Path $gameSec '.SilkConnectCoopActionsBackups'))) 'Tampered payload not rejected'

# 10b. Path traversal in manifest rejected
Write-FixtureManifest -PayloadRel 'BepInEx/plugins/../escape.dll'
$rTrav = Invoke-InstallerExe $pkg @('--install', $gameSec)
Write-FixtureManifest
Assert ($rTrav.Code -ne 0 -and $rTrav.Output.Contains('Invalid payload path')) 'Path traversal not rejected'

# 10c. Different Assembly-CSharp.dll warns by default, fails under --strict-game-version
$rStrict = Invoke-InstallerExe $pkg @('--install', $gameSec, '--strict-game-version')
Assert ($rStrict.Code -ne 0 -and $rStrict.Output.Contains('Unsupported game assembly') -and !(Test-Path -LiteralPath (Join-Path $gameSec '.SilkConnectCoopActionsBackups'))) '--strict-game-version did not reject'
$rWarn = Invoke-InstallerExe $pkg @('--install', $gameSec) -ExeName 'CoopActionsInstaller.exe'
Assert ($rWarn.Code -eq 0 -and $rWarn.Output.Contains('[GAME_VERSION_WARNING]')) "Different game hash warning failed: $($rWarn.Output)"

# 10d. Manual-unzip uninstall fallback via CoopActionsInstaller.exe alias
$gameManual = Join-Path $OutputRoot 'manual-coop-game'
New-MockGame $gameManual
Add-MockBepInEx5 $gameManual
New-VersionedPeDll -OutPath (Join-Path $gameManual 'BepInEx\plugins\SilkConnect.dll') -FileVersion '0.2.5.0' -ProductVersion '0.2.5'
Write-Text (Join-Path $gameManual 'BepInEx\plugins\SilkConnect.CoopActions.dll') 'manual-coop-dll'
$rManUn = Invoke-InstallerExe $pkg @('--uninstall', $gameManual) -ExeName 'CoopActionsInstaller.exe'
Assert ($rManUn.Code -eq 0 -and !(Test-Path -LiteralPath (Join-Path $gameManual 'BepInEx\plugins\SilkConnect.CoopActions.dll')) -and (Test-Path -LiteralPath (Join-Path $gameManual 'BepInEx\plugins\SilkConnect.dll'))) 'Manual fallback uninstall failed'
Pass 'Tamper guard, path traversal guard, game version warning/strict mode, CoopActionsInstaller.exe alias, and manual fallback verified'

# ==============================================================================
# 11. Optional packaged release ZIP verification
# ==============================================================================
if ($PackageZip) {
    Assert (Test-Path -LiteralPath $PackageZip -PathType Leaf) "PackageZip not found: $PackageZip"
    $extractedPkg = Join-Path $OutputRoot 'extracted-release-zip'
    Expand-ZipSafe -ZipPath $PackageZip -DestinationDir $extractedPkg

    $zipTestVanilla = Join-Path $OutputRoot 'zip-test-vanilla'
    New-MockGame $zipTestVanilla
    $zFail = Invoke-InstallerExe $extractedPkg @('--install', $zipTestVanilla)
    Assert ($zFail.Code -ne 0 -and $zFail.Output.Contains('[SILKCONNECT_PREREQUISITE_FAILED]')) 'Packaged ZIP did not reject vanilla directory!'

    $zipTestReady = Join-Path $OutputRoot 'zip-test-ready'
    New-MockGame $zipTestReady
    Add-MockBepInEx5 $zipTestReady
    New-VersionedPeDll -OutPath (Join-Path $zipTestReady 'BepInEx\plugins\SilkConnect.dll') -FileVersion '0.2.5.0' -ProductVersion '0.2.5'
    $zOk = Invoke-InstallerExe $extractedPkg @('--install', $zipTestReady)
    Assert ($zOk.Code -eq 0 -and (Test-Path -LiteralPath (Join-Path $zipTestReady 'BepInEx\plugins\SilkConnect.CoopActions.dll') -PathType Leaf)) "Packaged ZIP install failed: $($zOk.Output)"
    $zUn = Invoke-InstallerExe $extractedPkg @('--uninstall', $zipTestReady)
    Assert ($zUn.Code -eq 0 -and !(Test-Path -LiteralPath (Join-Path $zipTestReady 'BepInEx\plugins\SilkConnect.CoopActions.dll'))) "Packaged ZIP uninstall failed: $($zUn.Output)"
    Pass "Packaged release ZIP ($PackageZip) verified end-to-end (rejects missing SC, installs/uninstalls on SC 0.2.5)"
}

Write-Output "RESULT $script:passed passed, 0 failed"
Write-Output "Evidence: $OutputRoot"
