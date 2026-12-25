[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$SilkConnectDll,
    [string]$SilksongPath,
    [switch]$Installer,
    [switch]$SkipInstaller
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path

if ($Installer) {
    $installerProj = Join-Path $repo 'src/SilkConnect.CoopActions.Installer/SilkConnect.CoopActions.Installer.csproj'
    Write-Host "[CoopActions] Building Windows installer ($Configuration)..."
    & dotnet build $installerProj -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw "Installer build failed with exit code $LASTEXITCODE." }
    $exe = Join-Path $repo "src/SilkConnect.CoopActions.Installer/bin/$Configuration/net472/一键安装.exe"
    $exeSha = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    Write-Host "[CoopActions] Built installer: $exe (SHA256=$exeSha)"
    return
}

if (!$SilksongPath) { $SilksongPath = $env:SILKSONG_PATH }
if (!$SilksongPath) {
    $candidates = [Collections.Generic.List[string]]::new()
    try {
        $steamPath = (Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -Name SteamPath -ErrorAction SilentlyContinue).SteamPath
        if ($steamPath) {
            $candidates.Add((Join-Path $steamPath 'steamapps\common\Hollow Knight Silksong'))
            $vdf = Join-Path $steamPath 'steamapps\libraryfolders.vdf'
            if (Test-Path -LiteralPath $vdf -PathType Leaf) {
                foreach ($m in [regex]::Matches((Get-Content -LiteralPath $vdf -Raw), '"path"\s+"([^"]+)"')) {
                    $lib = $m.Groups[1].Value -replace '\\\\', '\'
                    $candidates.Add((Join-Path $lib 'steamapps\common\Hollow Knight Silksong'))
                }
            }
        }
    } catch {}
    $candidates.Add('C:\Program Files (x86)\Steam\steamapps\common\Hollow Knight Silksong')
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath (Join-Path $c 'Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll') -PathType Leaf) {
            $SilksongPath = $c
            break
        }
    }
}

$buildArgs = @('build', (Join-Path $repo 'src/SilkConnect.CoopActions/SilkConnect.CoopActions.csproj'), '-c', $Configuration)
if ($SilkConnectDll) { $buildArgs += "-p:SilkConnectDll=$SilkConnectDll" }
if ($SilksongPath) { $buildArgs += "-p:SilksongPath=$SilksongPath" }

Write-Host "[CoopActions] Building plugin ($Configuration)..."
& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) { throw "Plugin build failed with exit code $LASTEXITCODE." }

Write-Host "[CoopActions] Running CoopActionsRules ($Configuration)..."
& dotnet run --project (Join-Path $repo 'tests/CoopActionsRules/CoopActionsRules.csproj') -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "CoopActionsRules failed with exit code $LASTEXITCODE." }

$dll = Join-Path $repo "src/SilkConnect.CoopActions/bin/$Configuration/netstandard2.1/SilkConnect.CoopActions.dll"
$sha = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
Write-Host "[CoopActions] Built: $dll (SHA256=$sha)"

if (!$SkipInstaller) {
    $installerProj = Join-Path $repo 'src/SilkConnect.CoopActions.Installer/SilkConnect.CoopActions.Installer.csproj'
    Write-Host "[CoopActions] Building Windows installer ($Configuration)..."
    & dotnet build $installerProj -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw "Installer build failed with exit code $LASTEXITCODE." }
    $exe = Join-Path $repo "src/SilkConnect.CoopActions.Installer/bin/$Configuration/net472/一键安装.exe"
    $exeSha = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    Write-Host "[CoopActions] Built installer: $exe (SHA256=$exeSha)"
}
