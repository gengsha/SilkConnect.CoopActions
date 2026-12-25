# Provenance: Adapted from SilkConnect (scripts/GamePath.ps1, GPL-3.0-only; originally
# adapted from HollowConnect v0.3.3, GPL-3.0-only) for SilkConnect.CoopActions.
# Detects Hollow Knight: Silksong directories, validates BepInEx 5 and SilkConnect >= 0.2.5.
# Must remain compatible with Windows PowerShell 5.1 and pure ASCII.
param(
    [switch]$List,
    [string]$Inspect,
    [string]$MinimumSilkConnectVersion = '',
    [ValidateSet('Json', 'Pairs')][string]$Format = 'Json'
)

$script:DefaultMinimumSilkConnectVersion = '0.2.5'
$script:DefaultSilkConnectDownloadUrl = 'https://github.com/gengsha/SilkConnect/releases/latest'
$script:DefaultSilkConnectRepoUrl = 'https://github.com/gengsha/SilkConnect'

function Get-PackageDefaults {
    $result = [pscustomobject]@{
        MinimumSilkConnectVersion = $script:DefaultMinimumSilkConnectVersion
        SilkConnectDownloadUrl    = $script:DefaultSilkConnectDownloadUrl
        SilkConnectRepoUrl        = $script:DefaultSilkConnectRepoUrl
    }
    $manifestPath = Join-Path $PSScriptRoot 'manifest.json'
    if (Test-Path -LiteralPath $manifestPath -PathType Leaf) {
        try {
            $m = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($m.minimumSilkConnectVersion) {
                $result.MinimumSilkConnectVersion = [string]$m.minimumSilkConnectVersion
            }
            if ($m.silkConnectDownloadUrl) {
                $result.SilkConnectDownloadUrl = [string]$m.silkConnectDownloadUrl
            }
            if ($m.silkConnectRepoUrl) {
                $result.SilkConnectRepoUrl = [string]$m.silkConnectRepoUrl
            }
        } catch { }
    }
    return $result
}

function Get-Sha256Hex {
    param([string]$FilePath)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::Open($FilePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
        try {
            $bytes = $sha.ComputeHash($stream)
            return ([BitConverter]::ToString($bytes)).Replace('-', '')
        } finally {
            $stream.Dispose()
        }
    } finally {
        $sha.Dispose()
    }
}

function Test-ReparsePoint {
    param([string]$Path)
    if (!(Test-Path -LiteralPath $Path)) { return $false }
    $item = Get-Item -LiteralPath $Path -Force
    return (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)
}

function Copy-Tree {
    param(
        [string]$SourceDir,
        [string]$DestDir,
        [string[]]$ExcludeFileNames = @()
    )
    if (!(Test-Path -LiteralPath $SourceDir -PathType Container)) { return }
    [void][IO.Directory]::CreateDirectory($DestDir)
    foreach ($file in [IO.Directory]::GetFiles($SourceDir)) {
        $name = [IO.Path]::GetFileName($file)
        if ($ExcludeFileNames.Count -gt 0 -and ($ExcludeFileNames -icontains $name)) { continue }
        $target = Join-Path $DestDir $name
        if ([IO.File]::Exists($target)) {
            $attrs = [IO.File]::GetAttributes($target)
            if (($attrs -band [IO.FileAttributes]::ReadOnly) -ne 0) {
                [IO.File]::SetAttributes($target, ($attrs -band (-bnot [IO.FileAttributes]::ReadOnly)))
            }
        }
        [IO.File]::Copy($file, $target, $true)
    }
    foreach ($sub in [IO.Directory]::GetDirectories($SourceDir)) {
        if (Test-ReparsePoint $sub) { continue }
        $name = [IO.Path]::GetFileName($sub)
        Copy-Tree -SourceDir $sub -DestDir (Join-Path $DestDir $name) -ExcludeFileNames $ExcludeFileNames
    }
}

function Expand-ZipSafe {
    param(
        [string]$ZipPath,
        [string]$DestinationDir
    )
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [void][IO.Directory]::CreateDirectory($DestinationDir)
    $destRoot = [IO.Path]::GetFullPath($DestinationDir)
    if (!$destRoot.EndsWith('\')) { $destRoot = $destRoot + '\' }
    $zip = [IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        foreach ($entry in $zip.Entries) {
            $rel = $entry.FullName.Replace('/', '\')
            if ([string]::IsNullOrWhiteSpace($rel)) { continue }
            $target = [IO.Path]::GetFullPath((Join-Path $DestinationDir $rel))
            if (!$target.StartsWith($destRoot, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Archive entry escapes target directory: $($entry.FullName)"
            }
            if ($entry.FullName.EndsWith('/')) {
                [void][IO.Directory]::CreateDirectory($target)
                continue
            }
            $parent = [IO.Path]::GetDirectoryName($target)
            if ($parent) { [void][IO.Directory]::CreateDirectory($parent) }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
        }
    } finally {
        $zip.Dispose()
    }
}

function Test-SilksongDirectory {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    return (Test-Path -LiteralPath (Join-Path $Path 'Hollow Knight Silksong.exe') -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $Path 'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll') -PathType Leaf)
}

function Get-SilksongInstallations {
    param([string[]]$SteamRoots)
    $roots = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    if ($PSBoundParameters.ContainsKey('SteamRoots')) {
        foreach ($candidate in $SteamRoots) {
            if ($candidate) { [void]$roots.Add($candidate) }
        }
    } else {
        foreach ($registry in @(
            @{ Path = 'HKCU:\Software\Valve\Steam'; Name = 'SteamPath' },
            @{ Path = 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam'; Name = 'InstallPath' },
            @{ Path = 'HKLM:\SOFTWARE\Valve\Steam'; Name = 'InstallPath' }
        )) {
            $value = Get-ItemProperty -LiteralPath $registry.Path -Name $registry.Name -ErrorAction SilentlyContinue
            if ($value -and $value.($registry.Name)) { [void]$roots.Add($value.($registry.Name)) }
        }
        foreach ($programs in @(${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
            if ($programs) { [void]$roots.Add((Join-Path $programs 'Steam')) }
        }
        foreach ($process in @(Get-Process -Name steam -ErrorAction SilentlyContinue)) {
            try {
                if ($process.Path) { [void]$roots.Add((Split-Path -Parent $process.Path)) }
            } catch { }
        }
    }
    $libraries = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($steamRoot in $roots) {
        [void]$libraries.Add($steamRoot)
        foreach ($vdf in @(
            (Join-Path $steamRoot 'steamapps\libraryfolders.vdf'),
            (Join-Path $steamRoot 'config\libraryfolders.vdf')
        )) {
            if (!(Test-Path -LiteralPath $vdf -PathType Leaf)) { continue }
            $text = Get-Content -LiteralPath $vdf -Raw -Encoding UTF8
            foreach ($match in [regex]::Matches($text, '"(?:path|\d+)"\s*"((?:\\.|[^"\\])*)"')) {
                $library = $match.Groups[1].Value.Replace('\\', '\').Replace('\"', '"')
                if ([IO.Path]::IsPathRooted($library) -and (Test-Path -LiteralPath $library -PathType Container)) {
                    [void]$libraries.Add($library)
                }
            }
        }
    }
    $games = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($library in $libraries) {
        $common = Join-Path $library 'steamapps\common'
        $candidates = @((Join-Path $common 'Hollow Knight Silksong'))
        $appManifest = Join-Path $library 'steamapps\appmanifest_1030300.acf'
        if (Test-Path -LiteralPath $appManifest -PathType Leaf) {
            $match = [regex]::Match((Get-Content -LiteralPath $appManifest -Raw -Encoding UTF8), '"installdir"\s*"([^"\r\n]+)"')
            if ($match.Success) {
                $directory = $match.Groups[1].Value
                if ($directory -ne '.' -and $directory -ne '..' -and $directory -notmatch '[/\\:]') {
                    $candidates += Join-Path $common $directory
                }
            }
        }
        foreach ($candidate in $candidates) {
            if (Test-SilksongDirectory $candidate) {
                [void]$games.Add((Resolve-Path -LiteralPath $candidate).ProviderPath)
            }
        }
    }
    $games | Sort-Object
}

function Resolve-SilksongDirectory {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) {
        $games = @(Get-SilksongInstallations)
        if ($games.Count -ne 1) {
            throw 'Game location is ambiguous or unavailable. Use the installer to choose Hollow Knight Silksong.exe, or supply -GamePath.'
        }
        $Path = $games[0]
    }
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        if ([IO.Path]::GetFileName($Path) -ine 'Hollow Knight Silksong.exe') {
            throw 'Select Hollow Knight Silksong.exe or its containing directory.'
        }
        $Path = Split-Path -Parent (Resolve-Path -LiteralPath $Path).ProviderPath
    }
    if (!(Test-SilksongDirectory $Path)) {
        throw 'This directory does not contain Hollow Knight Silksong and its Managed assemblies.'
    }
    (Resolve-Path -LiteralPath $Path).ProviderPath.TrimEnd('\')
}

function Assert-SilksongStopped {
    param([string]$Path)
    $executable = [IO.Path]::GetFullPath((Join-Path $Path 'Hollow Knight Silksong.exe'))
    $hasThreadCount = $true
    try {
        $candidates = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='Hollow Knight Silksong.exe'" -ErrorAction Stop)
    } catch {
        $hasThreadCount = $false
        $candidates = @(Get-Process -Name 'Hollow Knight Silksong' -ErrorAction SilentlyContinue)
    }
    foreach ($process in $candidates) {
        # Windows can retain an exited process handle while zero threads remain.
        if ($hasThreadCount -and $null -ne $process.ThreadCount -and $process.ThreadCount -eq 0) { continue }
        $processId = if ($hasThreadCount) { $process.ProcessId } else { $process.Id }
        if (!$hasThreadCount) {
            try { if ($process.HasExited -eq $true) { continue } } catch { }
        }
        $runningPath = $null
        if ($hasThreadCount) { $runningPath = $process.ExecutablePath }
        if (!$runningPath) {
            try { $runningPath = (Get-Process -Id $processId -ErrorAction Stop).Path } catch { }
        }
        if ($runningPath -and [IO.Path]::GetFullPath($runningPath) -ieq $executable) {
            throw "Close Hollow Knight: Silksong in the selected directory before installing or uninstalling. PID: $processId; executable: $runningPath"
        }
        if (!$runningPath) {
            throw "Cannot verify whether Silksong process PID $processId belongs to the selected directory. Check Task Manager and close it first (or run the installer as administrator). Selected executable: $executable"
        }
    }
}

function Get-FilePeVersion {
    param([string]$FilePath)
    if (!(Test-Path -LiteralPath $FilePath -PathType Leaf)) { return $null }
    try {
        $vi = [Diagnostics.FileVersionInfo]::GetVersionInfo($FilePath)
        if ($null -eq $vi) { return $null }
        $fourPart = '{0}.{1}.{2}.{3}' -f $vi.FileMajorPart, $vi.FileMinorPart, $vi.FileBuildPart, $vi.FilePrivatePart
        $product = if ($vi.ProductVersion) { $vi.ProductVersion.Trim() } else { '' }
        $productName = if ($vi.ProductName) { $vi.ProductName.Trim() } else { '' }
        $originalName = if ($vi.OriginalFilename) { $vi.OriginalFilename.Trim() } else { '' }
        return [pscustomobject]@{
            FileVersion      = $fourPart
            Major            = [int]$vi.FileMajorPart
            Minor            = [int]$vi.FileMinorPart
            Build            = [int]$vi.FileBuildPart
            Private          = [int]$vi.FilePrivatePart
            ProductVersion   = $product
            ProductName      = $productName
            OriginalFilename = $originalName
        }
    } catch {
        return $null
    }
}

function Parse-VersionSpec {
    param([string]$VersionText)
    if ([string]::IsNullOrWhiteSpace($VersionText)) { return $null }
    $trimmed = $VersionText.Trim()
    # Strip optional leading 'v' and SemVer build metadata '+...'
    if ($trimmed.StartsWith('v', [StringComparison]::OrdinalIgnoreCase)) {
        $trimmed = $trimmed.Substring(1)
    }
    $plusIdx = $trimmed.IndexOf('+')
    if ($plusIdx -ge 0) {
        $trimmed = $trimmed.Substring(0, $plusIdx).Trim()
    }
    $m = [regex]::Match($trimmed, '^(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:-([0-9A-Za-z.-]+))?$')
    if (!$m.Success) { return $null }
    $major = [int]$m.Groups[1].Value
    $minor = [int]$m.Groups[2].Value
    $patch = if ($m.Groups[3].Success) { [int]$m.Groups[3].Value } else { 0 }
    $rev = if ($m.Groups[4].Success) { [int]$m.Groups[4].Value } else { 0 }
    $pre = if ($m.Groups[5].Success) { $m.Groups[5].Value } else { '' }

    $display = if ($rev -gt 0) {
        "$major.$minor.$patch.$rev"
    } else {
        "$major.$minor.$patch"
    }
    if ($pre) { $display = "$display-$pre" }

    return [pscustomobject]@{
        Major      = $major
        Minor      = $minor
        Patch      = $patch
        Revision   = $rev
        Prerelease = $pre
        Display    = $display
    }
}

function Resolve-AssemblyVersionSpec {
    param([pscustomobject]$PeInfo)
    if ($null -eq $PeInfo) { return $null }
    $prodSpec = Parse-VersionSpec $PeInfo.ProductVersion
    if ($null -ne $prodSpec -and ($prodSpec.Major -gt 0 -or $prodSpec.Minor -gt 0 -or $prodSpec.Patch -gt 0 -or $prodSpec.Revision -gt 0)) {
        return $prodSpec
    }
    if ($PeInfo.Major -gt 0 -or $PeInfo.Minor -gt 0 -or $PeInfo.Build -gt 0 -or $PeInfo.Private -gt 0) {
        $fileText = if ($PeInfo.Private -gt 0) {
            '{0}.{1}.{2}.{3}' -f $PeInfo.Major, $PeInfo.Minor, $PeInfo.Build, $PeInfo.Private
        } else {
            '{0}.{1}.{2}' -f $PeInfo.Major, $PeInfo.Minor, $PeInfo.Build
        }
        return Parse-VersionSpec $fileText
    }
    return $null
}

function Compare-VersionSpec {
    param(
        [pscustomobject]$Left,
        [pscustomobject]$Right
    )
    if ($Left.Major -ne $Right.Major) { return [Math]::Sign($Left.Major - $Right.Major) }
    if ($Left.Minor -ne $Right.Minor) { return [Math]::Sign($Left.Minor - $Right.Minor) }
    if ($Left.Patch -ne $Right.Patch) { return [Math]::Sign($Left.Patch - $Right.Patch) }
    if ($Left.Revision -ne $Right.Revision) { return [Math]::Sign($Left.Revision - $Right.Revision) }
    $leftHasPre = ![string]::IsNullOrEmpty($Left.Prerelease)
    $rightHasPre = ![string]::IsNullOrEmpty($Right.Prerelease)
    if (!$leftHasPre -and !$rightHasPre) { return 0 }
    if ($leftHasPre -and !$rightHasPre) { return -1 }
    if (!$leftHasPre -and $rightHasPre) { return 1 }
    return [string]::Compare($Left.Prerelease, $Right.Prerelease, [StringComparison]::OrdinalIgnoreCase)
}

function Find-FilesByNameSafe {
    param(
        [string]$RootDir,
        [string]$FileName
    )
    $found = New-Object 'System.Collections.Generic.List[string]'
    if (!(Test-Path -LiteralPath $RootDir -PathType Container)) { return @() }
    $stack = New-Object 'System.Collections.Generic.Stack[string]'
    $stack.Push($RootDir)
    while ($stack.Count -gt 0) {
        $dir = $stack.Pop()
        try {
            foreach ($file in [IO.Directory]::GetFiles($dir)) {
                if ([IO.Path]::GetFileName($file) -ieq $FileName) {
                    $found.Add($file)
                }
            }
            foreach ($sub in [IO.Directory]::GetDirectories($dir)) {
                if (Test-ReparsePoint $sub) { continue }
                $stack.Push($sub)
            }
        } catch { }
    }
    return @($found | Sort-Object)
}

function Get-CoopActionsEnvironmentStatus {
    param(
        [string]$Path,
        [string]$MinimumSilkConnectVersion = ''
    )
    $defaults = Get-PackageDefaults
    if ([string]::IsNullOrWhiteSpace($MinimumSilkConnectVersion)) {
        $MinimumSilkConnectVersion = $defaults.MinimumSilkConnectVersion
    }
    $minSpec = Parse-VersionSpec $MinimumSilkConnectVersion
    if ($null -eq $minSpec) {
        throw "Invalid MinimumSilkConnectVersion specification: $MinimumSilkConnectVersion"
    }

    $bepDir = Join-Path $Path 'BepInEx'
    $pluginsDir = Join-Path $bepDir 'plugins'
    $coreDir = Join-Path $bepDir 'core'
    $winhttp = Join-Path $Path 'winhttp.dll'
    $doorstopIni = Join-Path $Path 'doorstop_config.ini'
    $doorstopVer = Join-Path $Path '.doorstop_version'
    $hasBepDir = Test-Path -LiteralPath $bepDir -PathType Container
    $hasWinhttp = Test-Path -LiteralPath $winhttp -PathType Leaf
    $hasDoorstopIni = Test-Path -LiteralPath $doorstopIni -PathType Leaf
    $hasDoorstopVer = Test-Path -LiteralPath $doorstopVer -PathType Leaf
    $hasBackup = Test-Path -LiteralPath (Join-Path $Path '.SilkConnectCoopActionsBackups\latest.txt') -PathType Leaf

    # Check existing CoopActions installation regardless of prerequisite state.
    $coopMatches = @(Find-FilesByNameSafe -RootDir $pluginsDir -FileName 'SilkConnect.CoopActions.dll')
    $hasCoopActions = $coopMatches.Count -gt 0
    $detectedCoopVersion = ''
    if ($hasCoopActions) {
        $coopVi = Get-FilePeVersion $coopMatches[0]
        $coopSpec = Resolve-AssemblyVersionSpec $coopVi
        if ($coopSpec) { $detectedCoopVersion = $coopSpec.Display }
    }

    $gameRootPrefix = $Path.TrimEnd('\') + '\'
    $toRel = {
        param([string]$full)
        if ($full.StartsWith($gameRootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
            return $full.Substring($gameRootPrefix.Length).Replace('\', '/')
        }
        return $full.Replace('\', '/')
    }

    # 1. Inspect BepInEx baseline (accepts any healthy BepInEx 5 so future SilkConnect updates work).
    $bepStatus = 'OK'
    $bepReason = 'OK'
    $bepVersion = ''
    if (!$hasBepDir -and !$hasWinhttp -and !$hasDoorstopIni -and !$hasDoorstopVer) {
        $bepStatus = 'MissingBepInEx'
        $bepReason = 'NotInstalled'
    } else {
        $bep6Marker = $null
        foreach ($name in @('BepInEx.Core.dll', 'BepInEx.Unity.Mono.dll', 'BepInEx.Unity.IL2CPP.dll')) {
            $p = Join-Path $coreDir $name
            if (Test-Path -LiteralPath $p -PathType Leaf) { $bep6Marker = $p; break }
        }
        if ($bep6Marker) {
            $vi6 = Get-FilePeVersion $bep6Marker
            $bepVersion = if ($vi6 -and $vi6.ProductVersion) { $vi6.ProductVersion } elseif ($vi6 -and $vi6.FileVersion -ne '0.0.0.0') { $vi6.FileVersion } else { '6.x' }
            $bepStatus = 'IncompatibleBepInEx'
            $bepReason = 'BepInEx6Detected'
        } else {
            $coreDll = Join-Path $coreDir 'BepInEx.dll'
            if (!(Test-Path -LiteralPath $coreDll -PathType Leaf)) {
                $bepStatus = 'IncompatibleBepInEx'
                $bepReason = 'MissingBepInExCoreDll'
            } else {
                $viCore = Get-FilePeVersion $coreDll
                if ($null -eq $viCore -or $viCore.FileVersion -eq '0.0.0.0') {
                    $bepStatus = 'IncompatibleBepInEx'
                    $bepReason = 'UnreadableBepInExDll'
                } else {
                    $bepVersion = $viCore.FileVersion
                    if ($viCore.Major -ne 5) {
                        $bepStatus = 'IncompatibleBepInEx'
                        $bepReason = 'UnsupportedBepInExMajor'
                    } elseif (!$hasWinhttp) {
                        $bepStatus = 'IncompatibleBepInEx'
                        $bepReason = 'MissingWinhttpDll'
                    } elseif (!$hasDoorstopIni) {
                        $bepStatus = 'IncompatibleBepInEx'
                        $bepReason = 'MissingDoorstopConfig'
                    } else {
                        $iniText = Get-Content -LiteralPath $doorstopIni -Raw -Encoding UTF8 -ErrorAction SilentlyContinue
                        $hasEnabled = ($iniText -imatch '(?m)^\s*enabled\s*=\s*true\s*$')
                        if (!$hasEnabled) {
                            $bepStatus = 'IncompatibleBepInEx'
                            $bepReason = 'DoorstopConfigInvalid'
                        }
                    }
                }
            }
        }
    }

    # 2. Locate and inspect SilkConnect.dll under BepInEx\plugins.
    $scMatches = @(Find-FilesByNameSafe -RootDir $pluginsDir -FileName 'SilkConnect.dll')
    $scRelPaths = @($scMatches | ForEach-Object { & $toRel $_ })
    $scPathDisplay = $scRelPaths -join ', '
    $detectedScVersion = ''

    $status = 'Ready'
    $reason = 'OK'

    if ($bepStatus -ne 'OK') {
        $status = $bepStatus
        $reason = $bepReason
        if ($scMatches.Count -eq 1) {
            $scSpecHint = Resolve-AssemblyVersionSpec (Get-FilePeVersion $scMatches[0])
            if ($scSpecHint) { $detectedScVersion = $scSpecHint.Display }
        }
    } elseif ($scMatches.Count -eq 0) {
        $status = 'MissingSilkConnect'
        $reason = 'SilkConnectNotFound'
    } elseif ($scMatches.Count -gt 1) {
        $status = 'DuplicateSilkConnect'
        $reason = 'DuplicateSilkConnectDll'
    } else {
        $scVi = Get-FilePeVersion $scMatches[0]
        $scSpec = Resolve-AssemblyVersionSpec $scVi
        if ($null -eq $scSpec) {
            $status = 'SilkConnectUnreadable'
            $reason = 'UnreadableSilkConnectVersion'
        } else {
            $detectedScVersion = $scSpec.Display
            $cmp = Compare-VersionSpec -Left $scSpec -Right $minSpec
            if ($cmp -lt 0) {
                $status = 'SilkConnectTooOld'
                if ($scSpec.Major -eq $minSpec.Major -and $scSpec.Minor -eq $minSpec.Minor -and
                    $scSpec.Patch -eq $minSpec.Patch -and $scSpec.Revision -eq $minSpec.Revision -and
                    ![string]::IsNullOrEmpty($scSpec.Prerelease)) {
                    $reason = 'PrereleaseBelowMinimum'
                } else {
                    $reason = 'VersionTooOld'
                }
            }
        }
    }

    return [pscustomobject]@{
        Status                     = $status
        Reason                     = $reason
        MinimumSilkConnectVersion  = $minSpec.Display
        DetectedSilkConnectVersion = $detectedScVersion
        SilkConnectPath            = $scPathDisplay
        DetectedBepInExVersion     = $bepVersion
        HasCoopActions             = $hasCoopActions
        DetectedCoopActionsVersion = $detectedCoopVersion
        HasInstallerBackup         = $hasBackup
        SilkConnectDownloadUrl     = $defaults.SilkConnectDownloadUrl
        SilkConnectRepoUrl         = $defaults.SilkConnectRepoUrl
    }
}

if ($List) {
    Get-SilksongInstallations
}
if ($Inspect) {
    $resolved = Resolve-SilksongDirectory $Inspect
    $info = Get-CoopActionsEnvironmentStatus -Path $resolved -MinimumSilkConnectVersion $MinimumSilkConnectVersion
    if ($Format -eq 'Pairs') {
        Write-Output ("STATUS=" + $info.Status)
        Write-Output ("REASON=" + $info.Reason)
        Write-Output ("MINIMUM_SILKCONNECT=" + $info.MinimumSilkConnectVersion)
        Write-Output ("DETECTED_SILKCONNECT=" + $info.DetectedSilkConnectVersion)
        Write-Output ("SILKCONNECT_PATH=" + $info.SilkConnectPath)
        Write-Output ("DETECTED_BEPINEX=" + $info.DetectedBepInExVersion)
        Write-Output ("HAS_COOPACTIONS=" + $info.HasCoopActions)
        Write-Output ("DETECTED_COOPACTIONS=" + $info.DetectedCoopActionsVersion)
        Write-Output ("HAS_BACKUP=" + $info.HasInstallerBackup)
        Write-Output ("DOWNLOAD_URL=" + $info.SilkConnectDownloadUrl)
        Write-Output ("REPO_URL=" + $info.SilkConnectRepoUrl)
    } else {
        $info | ConvertTo-Json -Depth 4 -Compress
    }
}
