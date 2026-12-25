# Provenance: Adapted from SilkConnect (scripts/Uninstall.ps1, GPL-3.0-only; originally
# adapted from HollowConnect v0.3.3, GPL-3.0-only) for SilkConnect.CoopActions.
# Removes ONLY SilkConnect.CoopActions files while preserving SilkConnect, BepInEx,
# other mods, and current personal saves.
# Must remain compatible with Windows PowerShell 5.1 and pure ASCII.
param(
    [string]$GamePath,
    [string]$BackupPath
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'GamePath.ps1')

$game = Resolve-SilksongDirectory $GamePath
Assert-SilksongStopped $game

$backupRoot = Join-Path $game '.SilkConnectCoopActionsBackups'
$pointerPath = Join-Path $backupRoot 'latest.txt'
$explicitBackup = $PSBoundParameters.ContainsKey('BackupPath') -and ![string]::IsNullOrWhiteSpace($BackupPath)

if (!$explicitBackup) {
    if (Test-Path -LiteralPath $pointerPath -PathType Leaf) {
        $BackupPath = (Get-Content -LiteralPath $pointerPath -Raw -Encoding UTF8).Trim()
    } else {
        # Fallback: support uninstalling a manually extracted SilkConnect.CoopActions.dll.
        $pluginsDir = Join-Path $game 'BepInEx\plugins'
        $foundDlls = @(Find-FilesByNameSafe -RootDir $pluginsDir -FileName 'SilkConnect.CoopActions.dll')
        if ($foundDlls.Count -eq 0) {
            Write-Output "SilkConnect.CoopActions is not currently installed in '$game'. Nothing to uninstall."
            return
        }
        $manualArchive = Join-Path $backupRoot ('manual-uninstall-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
        [void][IO.Directory]::CreateDirectory($manualArchive)
        $gameRootPrefix = $game.TrimEnd('\') + '\'
        foreach ($dll in $foundDlls) {
            if (Test-ReparsePoint $dll) {
                throw "Refusing to remove linked plugin file (reparse point): $dll"
            }
            $relWin = $dll.Substring($gameRootPrefix.Length)
            $archFile = Join-Path $manualArchive $relWin
            [void][IO.Directory]::CreateDirectory((Split-Path -Parent $archFile))
            Move-Item -LiteralPath $dll -Destination $archFile
        }
        Write-Output "Removed manually installed SilkConnect.CoopActions files (archived to $manualArchive). SilkConnect, BepInEx, other mods, and saves were preserved."
        return
    }
}

if (!(Test-Path -LiteralPath $BackupPath -PathType Container)) {
    throw "Backup directory not found: $BackupPath"
}
$BackupPath = (Resolve-Path -LiteralPath $BackupPath).ProviderPath
if (!$explicitBackup) {
    $backupRootFull = (Resolve-Path -LiteralPath $backupRoot).ProviderPath.TrimEnd('\') + '\'
    if (!$BackupPath.StartsWith($backupRootFull, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The backup pointer is outside this game directory.'
    }
}

$recordPath = Join-Path $BackupPath 'install-record.json'
if (!(Test-Path -LiteralPath $recordPath -PathType Leaf)) {
    throw "Backup is missing install-record.json: $recordPath"
}
$record = Get-Content -LiteralPath $recordPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($record.game -ine $game) {
    throw 'Backup belongs to another game directory.'
}

$archiveDir = Join-Path $BackupPath ('uninstall-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$removedPluginsDir = Join-Path $archiveDir 'removed-plugins'
$origPluginsDir = Join-Path $BackupPath 'original-plugins'
[void][IO.Directory]::CreateDirectory($archiveDir)

foreach ($file in @($record.installedFiles)) {
    $rel = [string]$file.path
    if ($rel -notmatch '^BepInEx/plugins/[a-zA-Z0-9_.-]+(?:/[a-zA-Z0-9_.-]+)*$' -or $rel.Contains('..')) {
        throw "Invalid file path in install-record.json: $rel"
    }
    $relWin = $rel.Replace('/', '\')
    $current = Join-Path $game $relWin
    if (Test-Path -LiteralPath $current -PathType Leaf) {
        if (Test-ReparsePoint $current) {
            throw "Refusing to remove linked plugin file (reparse point): $current"
        }
        $archFile = Join-Path $removedPluginsDir $relWin
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $archFile))
        Move-Item -LiteralPath $current -Destination $archFile
    }
    if ($file.existed) {
        $origFile = Join-Path $origPluginsDir $relWin
        if (Test-Path -LiteralPath $origFile -PathType Leaf) {
            [void][IO.Directory]::CreateDirectory((Split-Path -Parent $current))
            [IO.File]::Copy($origFile, $current, $true)
        }
    }
}

foreach ($dupRel in @($record.movedDuplicateFiles)) {
    if ([string]::IsNullOrWhiteSpace($dupRel)) { continue }
    $dupStr = [string]$dupRel
    if ($dupStr -notmatch '^BepInEx/plugins/[a-zA-Z0-9_.-]+(?:/[a-zA-Z0-9_.-]+)*$' -or $dupStr.Contains('..')) {
        throw "Invalid duplicate file path in install-record.json: $dupStr"
    }
    $dupWin = $dupStr.Replace('/', '\')
    $origDup = Join-Path (Join-Path $origPluginsDir 'duplicates') $dupWin
    $dst = Join-Path $game $dupWin
    if (Test-Path -LiteralPath $origDup -PathType Leaf) {
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dst))
        [IO.File]::Copy($origDup, $dst, $true)
    }
}

if (!$explicitBackup -and (Test-Path -LiteralPath $pointerPath -PathType Leaf)) {
    Move-Item -LiteralPath $pointerPath -Destination (Join-Path $archiveDir 'previous-latest.txt')
}

Write-Output "Removed SilkConnect.CoopActions and preserved SilkConnect, BepInEx, other mods, and saves. Save backups remain in $BackupPath\saves."
