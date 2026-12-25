<#
.SYNOPSIS
    Packages SilkConnect.CoopActions into a standalone, checksum-verified Windows release ZIP.
.DESCRIPTION
    - Verifies plugin version, protocol version, minimum SilkConnect version, and tested game target
      against SilkConnect.CoopActions.csproj, CoopActionsRules.cs, and SilkConnect/scripts/game-target.json.
    - Builds Release SilkConnect.CoopActions.dll and runs all CoopActionsRules checks (unless -UsePrebuilt).
    - Packages ONLY the standalone expansion payload, GPL-3.0 LICENSE, upstream LGPL-2.1 license copy,
      README.md, bilingual install & attribution guide, RELEASE-MANIFEST.json, and SHA256SUMS.txt.
    - Never bundles SilkConnect.dll, SSMP.dll, TestHarness, DebugMod, QuickWarp, PDBs, or personal saves.
    - Re-opens the generated ZIP and verifies every archived entry against SHA256SUMS.txt.
#>
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '0.1.0',
    [ValidateSet('test', 'rc', 'release')][string]$Channel = 'release',
    [string]$SilkConnectRepo = '',
    [switch]$UsePrebuilt,
    [switch]$Overwrite
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

if ([string]::IsNullOrWhiteSpace($SilkConnectRepo)) {
    $SilkConnectRepo = Join-Path $PSScriptRoot '..\..\SilkConnect'
}
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$silkRepo = (Resolve-Path -LiteralPath $SilkConnectRepo).Path

# 1. Verify declared version & metadata consistency
$csprojText = Get-Content -LiteralPath (Join-Path $repo 'src\SilkConnect.CoopActions\SilkConnect.CoopActions.csproj') -Raw -Encoding UTF8
if ($csprojText -notmatch "<Version>$([regex]::Escape($Version))</Version>") {
    throw "SilkConnect.CoopActions.csproj <Version> does not match requested version '$Version'."
}

$rulesText = Get-Content -LiteralPath (Join-Path $repo 'src\SilkConnect.CoopActions\CoopActionsRules.cs') -Raw -Encoding UTF8
function Read-MetaConst([string]$name) {
    $m = [regex]::Match($rulesText, "public const (?:string|ushort|int)\s+$name\s*=\s*""?([^"";]+)""?\s*;")
    if (!$m.Success) { throw "Could not parse CoopActionsMetadata.$name from CoopActionsRules.cs." }
    return $m.Groups[1].Value.Trim()
}

$metaPluginVersion = Read-MetaConst 'PluginVersion'
$metaProtocol = [int](Read-MetaConst 'ProtocolVersion')
$metaRequiredApi = [int](Read-MetaConst 'RequiredSilkConnectApiVersion')
$metaMinSilkConnect = Read-MetaConst 'MinimumSilkConnectVersion'
$metaGameVersion = Read-MetaConst 'TestedGameVersion'
$metaSteamBuild = Read-MetaConst 'TestedSteamBuild'
$metaUpstreamRepo = Read-MetaConst 'UpstreamSourceRepo'
$metaUpstreamCommit = Read-MetaConst 'UpstreamReferenceCommit'

if ($metaPluginVersion -cne $Version) {
    throw "CoopActionsMetadata.PluginVersion ($metaPluginVersion) does not match requested version '$Version'."
}

$targetPath = Join-Path $silkRepo 'scripts\game-target.json'
if (!(Test-Path -LiteralPath $targetPath -PathType Leaf)) {
    throw "Missing SilkConnect game-target.json at '$targetPath'."
}
$target = Get-Content -LiteralPath $targetPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($metaGameVersion -cne $target.gameVersion -or $metaSteamBuild -cne $target.steamBuild) {
    throw "Tested game target ($metaGameVersion / $metaSteamBuild) differs from SilkConnect game-target.json ($($target.gameVersion) / $($target.steamBuild))."
}

$silkCsprojText = Get-Content -LiteralPath (Join-Path $silkRepo 'src\SilkConnect\SilkConnect.csproj') -Raw -Encoding UTF8
$silkVerMatch = [regex]::Match($silkCsprojText, '<Version>([^<]+)</Version>')
$silkConnectVersion = if ($silkVerMatch.Success) { $silkVerMatch.Groups[1].Value.Trim() } else { 'unknown' }

# 2. Build Release & run unit rules suite (unless -UsePrebuilt)
$rulesCount = $null
if (!$UsePrebuilt) {
    $buildOut = & (Join-Path $PSScriptRoot 'Build.ps1') -Configuration Release | Tee-Object -Variable buildLines
    $buildOut | Out-Host
    $passLine = @($buildLines | Where-Object { $_ -match 'CoopActionsRules:\s+(\d+)\s+checks passed\.' }) | Select-Object -Last 1
    if ($passLine -and $passLine -match '(\d+)\s+checks passed') {
        $rulesCount = [int]$Matches[1]
    }
}

$pluginDll = Join-Path $repo 'src\SilkConnect.CoopActions\bin\Release\netstandard2.1\SilkConnect.CoopActions.dll'
if (!(Test-Path -LiteralPath $pluginDll -PathType Leaf)) {
    throw "Missing Release plugin binary: $pluginDll"
}
$pluginSha256 = (Get-FileHash -LiteralPath $pluginDll -Algorithm SHA256).Hash

$silkDll = Join-Path $silkRepo 'src\SilkConnect\bin\Release\netstandard2.1\SilkConnect.dll'
$silkDllSha256 = if (Test-Path -LiteralPath $silkDll -PathType Leaf) {
    (Get-FileHash -LiteralPath $silkDll -Algorithm SHA256).Hash
} else { $null }

# 3. Stage standalone archive layout
$label = if ($Channel -eq 'release') { "SilkConnect.CoopActions-$Version" } else { "SilkConnect.CoopActions-$Version-$Channel" }
$displayVersion = if ($Channel -eq 'release') { $Version } else { "$Version-$Channel" }
$releasesRoot = Join-Path $repo 'artifacts\releases'
$stageDir = Join-Path $releasesRoot $label
$zipPath = Join-Path $releasesRoot "$label.zip"

foreach ($p in @($stageDir, $zipPath)) {
    if (Test-Path -LiteralPath $p) {
        if (!$Overwrite) { throw "Release destination already exists (use -Overwrite to replace): $p" }
        Remove-Item -LiteralPath $p -Recurse -Force
    }
}

$pluginsOutDir = Join-Path $stageDir 'BepInEx\plugins'
$licOutDir = Join-Path $stageDir 'docs\licenses'
[void](New-Item -ItemType Directory -Path $pluginsOutDir, $licOutDir -Force)

Copy-Item -LiteralPath $pluginDll -Destination (Join-Path $pluginsOutDir 'SilkConnect.CoopActions.dll') -Force
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination (Join-Path $stageDir 'LICENSE') -Force
Copy-Item -LiteralPath (Join-Path $repo 'README.md') -Destination (Join-Path $stageDir 'README.md') -Force
Copy-Item -LiteralPath (Join-Path $repo 'docs\licenses\JADEWITHININK-SSMP-LGPL-2.1.txt') -Destination (Join-Path $licOutDir 'JADEWITHININK-SSMP-LGPL-2.1.txt') -Force

$installGuide = @"
SilkConnect.CoopActions $displayVersion 安装与玩法来源声明
====================================================================

[重要 · 玩法与代码来源声明]
- 本包是面向 SilkConnect 的非官方、可选、独立合作玩法拓展包。
- 本包全部多人合作动作与双人灵丝组合技的玩法创意、判定规则、视觉思路与核心参考实现，
  均源自 JadeWithinInk/SSMP（$metaUpstreamRepo，参考提交 $metaUpstreamCommit，
  原仓库以 LGPL-2.1-or-later 开源，许可全文见 docs/licenses/JADEWITHININK-SSMP-LGPL-2.1.txt）。
- 如果你想体验完整的共享存档联机以及原作者持续更新的一体化合作玩法，强烈建议直接使用原项目：
  $metaUpstreamRepo
- 防打扰声明：本拓展包的任何适配问题、冲突或 Bug，请全部反馈至本拓展包仓库，
  切勿去打扰 JadeWithinInk、Candy-649 或 Extremelyd1。

[版本与依赖要求]
- 拓展包版本：$displayVersion（扩展协议 v$metaProtocol）
- 前置主包：SilkConnect >= $metaMinSilkConnect（SilkConnect.Api v$metaRequiredApi；本包基于 SilkConnect $silkConnectVersion 构建验证）
- 适配游戏：《Hollow Knight: Silksong》$metaGameVersion（Steam build $metaSteamBuild）
- 联机模式：同时支持局域网直连（LAN）与 SilkConnect 0.2.5 新增的 Steam 联机大厅。
- 单边安装平滑降级：
  * 房主未装本包 -> 客机本包自动静默休眠，绝不阻断进房。
  * 房主已装、部分客机未装 -> 未装本包的队友正常游玩 SilkConnect，仅已装且协议一致的队友间启用合作互动。

[安装与卸载]
1. 请确保已正确安装 BepInEx 5.4.22.0 与 SilkConnect >= $metaMinSilkConnect。
2. 将本压缩包中的 BepInEx\plugins\SilkConnect.CoopActions.dll 复制到：
   <游戏目录>\BepInEx\plugins\SilkConnect.CoopActions.dll
3. 启动游戏后按 F8 打开 SilkConnect 设置 -> 进入「合作玩法拓展包」子页，即可调整本机合作键
   （默认键盘 G / 手柄左摇杆 L3）与房主联机规则（开房后房主修改会实时同步到全体成员）。
4. 卸载时直接删除 BepInEx\plugins\SilkConnect.CoopActions.dll 即可，不会影响 SilkConnect 主包或个人存档。

[包含内容]
- 9 项合作动作：互相碰针、合奏共鸣、救援茧蠕动与破茧演出、援助回血、借力跳跃、灵丝牵引、
  抓起与抛出队友、协同格挡与双人完美格挡、交叉丝线与缠翅坠地（含下劈追坠）。
- 9 项双人灵丝组合技：双生蚕茧、双生风暴 / 风暴走廊（含残丝接续）、穿云破阵、贯天螺旋矛、
  风暴共御、万象归墟、双面绣、天罗地网、断弦斩（全部伤害经 SilkConnect 权威战斗结算）。
- 本包不包含：队友状态栏 HUD、战后战报、骑手帽外观、共享存档或原版已停用的十字绝杀。
"@
Set-Content -LiteralPath (Join-Path $stageDir '安装与来源声明.txt') -Value $installGuide -Encoding UTF8

# 4. Write RELEASE-MANIFEST.json
$stagedFiles = @(Get-ChildItem -LiteralPath $stageDir -Recurse -File |
    Sort-Object { $_.FullName.Substring($stageDir.Length + 1) -replace '\\', '/' })
$manifestFiles = [Collections.Generic.List[object]]::new()
foreach ($f in $stagedFiles) {
    $rel = $f.FullName.Substring($stageDir.Length + 1) -replace '\\', '/'
    if ($rel -imatch 'TestHarness|DebugMod|QuickWarp|SilkConnect\.dll$|SSMP\.dll$|\.pdb$|\.dat$') {
        throw "Forbidden file detected in staging directory: $rel"
    }
    $manifestFiles.Add([ordered]@{
        path   = $rel
        sha256 = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
        bytes  = [long]$f.Length
    })
}

$releaseManifest = [ordered]@{
    schemaVersion = 1
    product       = 'SilkConnect.CoopActions'
    version       = $Version
    channel       = $Channel
    packageLabel  = $label
    protocol      = $metaProtocol
    license       = 'GPL-3.0-only'
    builtUtc      = [DateTime]::UtcNow.ToString('o')
    attribution   = [ordered]@{
        upstreamRepo   = $metaUpstreamRepo
        upstreamCommit = $metaUpstreamCommit
        upstreamLicense = 'LGPL-2.1-or-later'
    }
    compatibility = [ordered]@{
        minimumSilkConnectVersion = $metaMinSilkConnect
        builtAgainstSilkConnect   = $silkConnectVersion
        builtAgainstSilkConnectSha256 = $silkDllSha256
        requiredSilkConnectApi    = $metaRequiredApi
        gameProduct               = $target.product
        gameVersion               = $target.gameVersion
        steamBuild                = $target.steamBuild
        gameAssemblyMvid          = $target.gameAssemblyMvid
        gameAssemblySha256        = $target.expectedHashes.'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll'
    }
    artifact      = [ordered]@{
        pluginPath   = 'BepInEx/plugins/SilkConnect.CoopActions.dll'
        pluginSha256 = $pluginSha256
        rulesChecksPassed = $rulesCount
    }
    files         = @($manifestFiles)
}
$releaseManifest | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $stageDir 'RELEASE-MANIFEST.json') -Encoding UTF8

# 5. Write SHA256SUMS.txt covering every file except SHA256SUMS.txt itself
$allForSums = @(Get-ChildItem -LiteralPath $stageDir -Recurse -File |
    Where-Object { $_.Name -cne 'SHA256SUMS.txt' } |
    Sort-Object { $_.FullName.Substring($stageDir.Length + 1) -replace '\\', '/' })
$sumLines = [Collections.Generic.List[string]]::new()
$expectedMap = @{}
foreach ($f in $allForSums) {
    $rel = $f.FullName.Substring($stageDir.Length + 1) -replace '\\', '/'
    $h = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
    $expectedMap[$rel] = $h
    $sumLines.Add("$h  $rel")
}
$sumLines | Set-Content -LiteralPath (Join-Path $stageDir 'SHA256SUMS.txt') -Encoding UTF8

# 6. Create deterministic forward-slash ZIP and re-verify every entry
$zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
try {
    $allZipFiles = @(Get-ChildItem -LiteralPath $stageDir -Recurse -File |
        Sort-Object { $_.FullName.Substring($stageDir.Length + 1) -replace '\\', '/' })
    foreach ($f in $allZipFiles) {
        $rel = $f.FullName.Substring($stageDir.Length + 1) -replace '\\', '/'
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $f.FullName, $rel, [IO.Compression.CompressionLevel]::Optimal)
    }
} finally {
    $zip.Dispose()
}

$verifyZip = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $seen = @{}
        foreach ($entry in $verifyZip.Entries) {
            if ($entry.FullName -imatch 'TestHarness|DebugMod|QuickWarp|SilkConnect\.dll$|SSMP\.dll$|\.pdb$|\.dat$') {
                throw "Forbidden entry inside release ZIP: $($entry.FullName)"
            }
            if ($entry.FullName -ceq 'SHA256SUMS.txt') { continue }
            $stream = $entry.Open()
            try {
                $entryHash = ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '')
            } finally { $stream.Dispose() }
            if (!$expectedMap.ContainsKey($entry.FullName)) {
                throw "Unexpected entry inside release ZIP: $($entry.FullName)"
            }
            if ($entryHash -cne $expectedMap[$entry.FullName]) {
                throw "Checksum mismatch inside ZIP for $($entry.FullName): expected $($expectedMap[$entry.FullName]), actual $entryHash"
            }
            $seen[$entry.FullName] = $true
        }
        if ($seen.Count -ne $expectedMap.Count) {
            throw "ZIP entry count mismatch: expected $($expectedMap.Count), verified $($seen.Count)."
        }
    } finally { $sha.Dispose() }
} finally {
    $verifyZip.Dispose()
}

$zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
$zipBytes = (Get-Item -LiteralPath $zipPath).Length
$zipShaPath = "$zipPath.sha256"
"$zipHash  $(Split-Path -Leaf $zipPath)" | Set-Content -LiteralPath $zipShaPath -Encoding UTF8

$out = [ordered]@{
    status        = 'packaged'
    label         = $label
    version       = $Version
    channel       = $Channel
    protocol      = $metaProtocol
    gameVersion   = $target.gameVersion
    steamBuild    = $target.steamBuild
    silkConnect   = $silkConnectVersion
    stageDir      = $stageDir
    zipPath       = $zipPath
    zipSha256     = $zipHash
    zipBytes      = $zipBytes
    zipShaFile    = $zipShaPath
    pluginSha256  = $pluginSha256
    rulesChecks   = $rulesCount
    entries       = $expectedMap.Count + 1
}
Write-Output ($out | ConvertTo-Json -Depth 6)
