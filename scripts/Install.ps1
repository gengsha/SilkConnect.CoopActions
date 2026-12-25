# Provenance: Adapted from SilkConnect (scripts/Install.ps1, GPL-3.0-only; originally
# adapted from HollowConnect v0.3.3, GPL-3.0-only) for SilkConnect.CoopActions.
# Enforces SilkConnect >= 0.2.5 prerequisite before modifying any game files,
# backs up saves and pre-existing expansion files under .SilkConnectCoopActionsBackups,
# supports in-place updates and atomic rollback on error.
# Must remain compatible with Windows PowerShell 5.1 and pure ASCII.
param(
    [string]$GamePath,
    [switch]$StrictGameVersion
)

$ErrorActionPreference = 'Stop'
$package = $PSScriptRoot
. (Join-Path $PSScriptRoot 'GamePath.ps1')

$game = Resolve-SilksongDirectory $GamePath
Assert-SilksongStopped $game

$manifestPath = Join-Path $package 'manifest.json'
if (!(Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw 'Package manifest.json is missing. Extract the full archive before running the installer.'
}
$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$displayVersion = if ($manifest.displayVersion) { [string]$manifest.displayVersion } else { [string]$manifest.version }
$minSilkConnectVersion = if ($manifest.minimumSilkConnectVersion) { [string]$manifest.minimumSilkConnectVersion } else { '0.2.5' }
$downloadUrl = if ($manifest.silkConnectDownloadUrl) { [string]$manifest.silkConnectDownloadUrl } else { 'https://github.com/gengsha/SilkConnect/releases/latest' }
$repoUrl = if ($manifest.silkConnectRepoUrl) { [string]$manifest.silkConnectRepoUrl } else { 'https://github.com/gengsha/SilkConnect' }

if (!$manifest.files -or @($manifest.files).Count -lt 1) {
    throw 'Manifest contains no payload files.'
}
foreach ($entry in $manifest.files) {
    $rel = [string]$entry.path
    if ($rel -notmatch '^BepInEx/plugins/[a-zA-Z0-9_.-]+(?:/[a-zA-Z0-9_.-]+)*$' -or $rel.Contains('..')) {
        throw "Invalid payload path in manifest.json: $rel"
    }
    $srcFile = Join-Path (Join-Path $package 'payload') ($rel.Replace('/', '\'))
    if (!(Test-Path -LiteralPath $srcFile -PathType Leaf)) {
        throw "Missing package payload file: $rel"
    }
    if ((Get-Sha256Hex $srcFile) -cne [string]$entry.sha256) {
        throw "Payload checksum mismatch: $rel"
    }
}

# Enforce SilkConnect >= 0.2.5 prerequisite BEFORE touching game files or creating backups.
$envStatus = Get-CoopActionsEnvironmentStatus -Path $game -MinimumSilkConnectVersion $minSilkConnectVersion
if ($envStatus.Status -ne 'Ready') {
    $detSc = if ($envStatus.DetectedSilkConnectVersion) { $envStatus.DetectedSilkConnectVersion } else { 'none' }
    $detBep = if ($envStatus.DetectedBepInExVersion) { $envStatus.DetectedBepInExVersion } else { 'none' }
    $scPath = if ($envStatus.SilkConnectPath) { $envStatus.SilkConnectPath.Replace(';', ',') } else { 'none' }
    $header = "[SILKCONNECT_PREREQUISITE_FAILED] status=$($envStatus.Status); reason=$($envStatus.Reason); detected=$detSc; minimum=$($envStatus.MinimumSilkConnectVersion); bepinex=$detBep; path=$scPath; downloadUrl=$downloadUrl; repoUrl=$repoUrl"
    $cause = switch ($envStatus.Status) {
        'MissingBepInEx'       { "BepInEx and SilkConnect were not found in '$game'." }
        'IncompatibleBepInEx'  { "BepInEx in '$game' is missing required files or incompatible (detected=$detBep, reason=$($envStatus.Reason))." }
        'MissingSilkConnect'   { "SilkConnect.dll was not found under '$game\BepInEx\plugins'." }
        'DuplicateSilkConnect' { "Multiple copies of SilkConnect.dll were found under '$game\BepInEx\plugins': $scPath." }
        'SilkConnectUnreadable'{ "SilkConnect.dll ($scPath) version metadata is unreadable or corrupted." }
        'SilkConnectTooOld'    { "Installed SilkConnect version $detSc is older than the required minimum $($envStatus.MinimumSilkConnectVersion) (reason=$($envStatus.Reason))." }
        default                { "SilkConnect prerequisite check failed (status=$($envStatus.Status), reason=$($envStatus.Reason))." }
    }
    $detail = $header + "`r`n" +
        "Installation aborted: $cause`r`n" +
        "SilkConnect.CoopActions requires SilkConnect >= $($envStatus.MinimumSilkConnectVersion) (with BepInEx 5) installed first.`r`n" +
        "How to install or update SilkConnect:`r`n" +
        "  1. Download the latest SilkConnect Windows release (>= $($envStatus.MinimumSilkConnectVersion)) from:`r`n" +
        "     $downloadUrl`r`n" +
        "     (Project page: $repoUrl)`r`n" +
        "  2. Extract the archive and run SilkConnect's one-click installer (bundles BepInEx 5 + SSMP + SilkConnect).`r`n" +
        "  3. Return here and run this SilkConnect.CoopActions installer again."
    throw $detail
}

Write-Output "Verified prerequisite: SilkConnect $($envStatus.DetectedSilkConnectVersion) (>= $($envStatus.MinimumSilkConnectVersion)) at $($envStatus.SilkConnectPath) with BepInEx $($envStatus.DetectedBepInExVersion)."

$assemblyPath = Join-Path $game 'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll'
$assemblyHash = Get-Sha256Hex $assemblyPath
$targetGameVersion = if ($manifest.gameVersion) { [string]$manifest.gameVersion } else { '1.1.33502' }
$targetSteamBuild = if ($manifest.steamBuild) { [string]$manifest.steamBuild } else { '27590378' }
if ($manifest.gameAssemblySha256 -and ($assemblyHash -cne [string]$manifest.gameAssemblySha256)) {
    if ($StrictGameVersion) {
        throw "Unsupported game assembly ($assemblyHash). This package targets Silksong $targetGameVersion (Steam build $targetSteamBuild)."
    }
    Write-Output "[GAME_VERSION_WARNING] Assembly-CSharp.dll ($assemblyHash) differs from verified Silksong $targetGameVersion (build $targetSteamBuild). Continuing because CoopActions loads via BepInEx."
} else {
    Write-Output "Verified target game assembly: Silksong $targetGameVersion (Steam build $targetSteamBuild)."
}

# Validate existing CoopActions uninstall baseline pointer (if already installed by this installer).
$backupRoot = Join-Path $game '.SilkConnectCoopActionsBackups'
$pointerPath = Join-Path $backupRoot 'latest.txt'
$originalBackup = $null
if (Test-Path -LiteralPath $pointerPath -PathType Leaf) {
    $originalBackup = (Get-Content -LiteralPath $pointerPath -Raw -Encoding UTF8).Trim()
    if (!(Test-Path -LiteralPath $originalBackup -PathType Container)) {
        throw 'The original installation backup referenced by .SilkConnectCoopActionsBackups\latest.txt is missing. Restore or repair backups before updating.'
    }
    $originalBackup = (Resolve-Path -LiteralPath $originalBackup).ProviderPath
    $backupRootFull = (Resolve-Path -LiteralPath $backupRoot).ProviderPath.TrimEnd('\') + '\'
    if (!$originalBackup.StartsWith($backupRootFull, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The backup pointer is outside this game directory.'
    }
    $originalRecordPath = Join-Path $originalBackup 'install-record.json'
    if (!(Test-Path -LiteralPath $originalRecordPath -PathType Leaf)) {
        throw 'The original installation backup is missing install-record.json.'
    }
    $originalRecord = Get-Content -LiteralPath $originalRecordPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($originalRecord.game -ine $game) {
        throw 'The original backup belongs to another game directory.'
    }
}

$pluginsDir = Join-Path $game 'BepInEx\plugins'
if (Test-ReparsePoint (Join-Path $game 'BepInEx') -or (Test-ReparsePoint $pluginsDir)) {
    throw "Refusing to modify linked BepInEx/plugins path (reparse point): $pluginsDir"
}

# Create unique timestamped backup directory.
[void][IO.Directory]::CreateDirectory($backupRoot)
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$backup = Join-Path $backupRoot $stamp
$suffix = 1
while (Test-Path -LiteralPath $backup) {
    $backup = Join-Path $backupRoot ($stamp + '-' + $suffix)
    $suffix++
}
[void][IO.Directory]::CreateDirectory($backup)

# Back up Silksong saves recursively (allows test override via env var so real personal saves are never touched in tests).
$savePath = if ($env:SILKCONNECT_INSTALLER_SAVE_DIR) {
    $env:SILKCONNECT_INSTALLER_SAVE_DIR
} else {
    Join-Path ([Environment]::GetFolderPath('UserProfile')) 'AppData\LocalLow\Team Cherry\Hollow Knight Silksong'
}
if (Test-Path -LiteralPath $savePath -PathType Container) {
    Copy-Tree -SourceDir $savePath -DestDir (Join-Path $backup 'saves') -ExcludeFileNames @('Player.log', 'Player-prev.log')
}

$origPluginsDir = Join-Path $backup 'original-plugins'
$movedDuplicates = New-Object 'System.Collections.Generic.List[string]'
$writtenPayloadRecords = New-Object 'System.Collections.Generic.List[object]'
$phase = 'Prepare installation'

try {
    $phase = 'Back up existing CoopActions files'
    [void][IO.Directory]::CreateDirectory($pluginsDir)

    # Move aside any duplicate SilkConnect.CoopActions.dll in nested subdirectories under BepInEx\plugins
    # so BepInEx never double-loads the expansion plugin.
    $canonicalCoopPath = [IO.Path]::GetFullPath((Join-Path $pluginsDir 'SilkConnect.CoopActions.dll'))
    $gameRootPrefix = $game.TrimEnd('\') + '\'
    foreach ($dupPath in @(Find-FilesByNameSafe -RootDir $pluginsDir -FileName 'SilkConnect.CoopActions.dll')) {
        if ([IO.Path]::GetFullPath($dupPath) -ieq $canonicalCoopPath) { continue }
        if (Test-ReparsePoint $dupPath) {
            throw "Refusing to move linked duplicate plugin file (reparse point): $dupPath"
        }
        $dupRel = $dupPath.Substring($gameRootPrefix.Length).Replace('\', '/')
        $dupBak = Join-Path (Join-Path $origPluginsDir 'duplicates') ($dupRel.Replace('/', '\'))
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dupBak))
        Move-Item -LiteralPath $dupPath -Destination $dupBak
        $movedDuplicates.Add($dupRel)
    }

    foreach ($entry in $manifest.files) {
        $relWin = ([string]$entry.path).Replace('/', '\')
        $dst = Join-Path $game $relWin
        $existingItem = Get-Item -LiteralPath $dst -Force -ErrorAction SilentlyContinue
        if ($existingItem) {
            if ($existingItem.PSIsContainer -or (($existingItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)) {
                throw "Package file conflicts with an existing directory or link: $dst"
            }
            $bakFile = Join-Path $origPluginsDir $relWin
            [void][IO.Directory]::CreateDirectory((Split-Path -Parent $bakFile))
            [IO.File]::Copy($dst, $bakFile, $true)
        }
    }

    $phase = 'Install SilkConnect.CoopActions payload'
    foreach ($entry in $manifest.files) {
        $rel = [string]$entry.path
        $relWin = $rel.Replace('/', '\')
        $src = Join-Path (Join-Path $package 'payload') $relWin
        $dst = Join-Path $game $relWin
        $dstParent = Split-Path -Parent $dst
        $existed = Test-Path -LiteralPath $dst -PathType Leaf
        [void][IO.Directory]::CreateDirectory($dstParent)
        $writtenPayloadRecords.Add([pscustomobject]@{
            path            = $rel
            existed         = $existed
            installedSha256 = [string]$entry.sha256
        })
        [IO.File]::Copy($src, $dst, $true)
    }

    $phase = 'Verify installed files'
    foreach ($entry in $manifest.files) {
        $rel = [string]$entry.path
        $dst = Join-Path $game ($rel.Replace('/', '\'))
        if (!(Test-Path -LiteralPath $dst -PathType Leaf)) {
            throw "Installed payload missing after copy: $rel"
        }
        $actualHash = Get-Sha256Hex $dst
        if ($actualHash -cne [string]$entry.sha256) {
            throw "Installed payload checksum mismatch for $rel (actual: $actualHash, expected: $($entry.sha256))."
        }
    }

    $phase = 'Write installation record'
    $record = [pscustomobject]@{
        schemaVersion              = 1
        product                    = 'SilkConnect.CoopActions'
        game                       = $game
        version                    = [string]$manifest.version
        displayVersion             = $displayVersion
        detectedSilkConnectVersion = $envStatus.DetectedSilkConnectVersion
        minimumSilkConnectVersion  = $envStatus.MinimumSilkConnectVersion
        installedFiles             = $writtenPayloadRecords.ToArray()
        movedDuplicateFiles        = $movedDuplicates.ToArray()
        originalBackup             = $originalBackup
        installedUtc               = [DateTime]::UtcNow.ToString('o')
    }
    $record | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $backup 'install-record.json') -Encoding UTF8
    if (!$originalBackup) {
        Set-Content -LiteralPath $pointerPath -Value $backup -Encoding UTF8
    }

    Write-Output "Installed SilkConnect.CoopActions $displayVersion (SilkConnect $($envStatus.DetectedSilkConnectVersion) verified). Backup: $backup"
    if ($originalBackup) {
        Write-Output "Original uninstall baseline retained: $originalBackup"
    }
} catch {
    $installError = $_
    $rollbackErrors = New-Object 'System.Collections.Generic.List[string]'

    for ($i = $writtenPayloadRecords.Count - 1; $i -ge 0; $i--) {
        $rec = $writtenPayloadRecords[$i]
        $relWin = ([string]$rec.path).Replace('/', '\')
        $dst = Join-Path $game $relWin
        $bak = Join-Path $origPluginsDir $relWin
        try {
            if ($rec.existed -and (Test-Path -LiteralPath $bak -PathType Leaf)) {
                if (!(Test-Path -LiteralPath $dst -PathType Leaf) -or (Get-Sha256Hex $dst) -cne (Get-Sha256Hex $bak)) {
                    [IO.File]::Copy($bak, $dst, $true)
                }
            } elseif (!$rec.existed -and (Test-Path -LiteralPath $dst -PathType Leaf)) {
                Remove-Item -LiteralPath $dst -Force
            }
        } catch {
            $rollbackErrors.Add("Restore $($rec.path) : $($_.Exception.Message)")
        }
    }

    foreach ($dupRel in $movedDuplicates) {
        $dupWin = $dupRel.Replace('/', '\')
        $srcBak = Join-Path (Join-Path $origPluginsDir 'duplicates') $dupWin
        $dst = Join-Path $game $dupWin
        if (Test-Path -LiteralPath $srcBak -PathType Leaf) {
            try {
                [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dst))
                Move-Item -LiteralPath $srcBak -Destination $dst -Force
            } catch {
                $rollbackErrors.Add("Restore duplicate $dupRel : $($_.Exception.Message)")
            }
        }
    }

    $recoveryMessage = "Installation failed: [$phase] $($installError.Exception.Message)`r`nBackup: $backup"
    if ($rollbackErrors.Count -gt 0) {
        $recoveryMessage += "`r`nRecovery incomplete; close any program holding game files before restoring from backup:`r`n" + ($rollbackErrors -join "`r`n")
    } else {
        $recoveryMessage += "`r`nPre-install files restored."
    }
    try {
        [IO.File]::WriteAllText((Join-Path $backup 'install-failure.txt'), $recoveryMessage, (New-Object Text.UTF8Encoding $true))
    } catch {
        $recoveryMessage += "`r`nCould not save recovery report: $($_.Exception.Message)"
    }
    throw $recoveryMessage
}
