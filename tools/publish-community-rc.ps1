[CmdletBinding()]
param(
    [string]$Label = (Get-Date -Format "yyyyMMdd-HHmm")
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))

# NativeAOT locates the linker via vcvarsall.bat, which calls vswhere.exe by bare name.
# Without the VS Installer folder on PATH its error text leaks into the link command.
$vsInstallerDir = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer"
if ((Test-Path -LiteralPath (Join-Path $vsInstallerDir "vswhere.exe")) -and
    -not (($env:PATH -split ';') -contains $vsInstallerDir)) {
    $env:PATH = "$vsInstallerDir;$env:PATH"
}
$publishRoot = Join-Path $repoRoot "publish\community-rc"
$stagingRoot = Join-Path $publishRoot "staging"
$packageRoot = Join-Path $stagingRoot "FlowLing"
$appRoot = Join-Path $packageRoot "app"
$launcherRoot = Join-Path $stagingRoot "launcher"
$zipName = "FlowLing-rc-$Label-win-x64.zip"
$zipPath = Join-Path $publishRoot $zipName
$hashPath = $zipPath + ".sha256"
$manifestPath = Join-Path $publishRoot "FlowLing-rc-$Label-win-x64.manifest.json"
$supportedUiCultures = @(
    "zh-CN", "zh-TW", "en-US", "es-ES", "pt-BR", "ru-RU",
    "fr-FR", "de-DE", "ja-JP", "ko-KR", "it-IT"
)

if (!$publishRoot.StartsWith((Join-Path $repoRoot "publish"), [StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to publish outside the repository publish directory: $publishRoot"
}

if (Test-Path -LiteralPath $stagingRoot) {
    Remove-Item -LiteralPath $stagingRoot -Recurse -Force
}
New-Item -ItemType Directory -Path $appRoot -Force | Out-Null
New-Item -ItemType Directory -Path $publishRoot -Force | Out-Null

Push-Location $repoRoot
try {
    foreach ($culture in $supportedUiCultures) {
        $resourcePath = Join-Path $repoRoot "src\FlowLing.App\Resources\Strings.$culture.xaml"
        if (!(Test-Path -LiteralPath $resourcePath -PathType Leaf)) {
            throw "Required UI localization resource is missing: Strings.$culture.xaml"
        }
    }

    dotnet test "src\FlowLing.Tests\FlowLing.Tests.csproj" -c Release --logger "console;verbosity=minimal"
    if ($LASTEXITCODE -ne 0) { throw "Release tests failed." }

    dotnet publish "src\FlowLing.App\FlowLing.App.csproj" `
        -c Release -r win-x64 --self-contained true `
        -p:ContinuousIntegrationBuild=true `
        -o $appRoot
    if ($LASTEXITCODE -ne 0) { throw "FlowLing.App publish failed." }

    dotnet publish "src\FlowLing.Launcher\FlowLing.Launcher.csproj" `
        -c Release -r win-x64 --self-contained true `
        -p:ContinuousIntegrationBuild=true `
        -o $launcherRoot
    if ($LASTEXITCODE -ne 0) { throw "FlowLing.Launcher publish failed." }

    $launcherPath = Join-Path $launcherRoot "FlowLing.exe"
    if (!(Test-Path -LiteralPath $launcherPath -PathType Leaf)) {
        throw "NativeAOT launcher output is missing: $launcherPath"
    }
    Copy-Item -LiteralPath $launcherPath -Destination (Join-Path $packageRoot "FlowLing.exe") -Force
}
finally {
    Pop-Location
}

Get-ChildItem -LiteralPath $packageRoot -Recurse -File |
    Where-Object { $_.Extension -in @(".pdb", ".xml") } |
    Remove-Item -Force

$readme = Get-Content -LiteralPath (Join-Path $PSScriptRoot "README.community-rc.txt") -Raw -Encoding UTF8
[IO.File]::WriteAllText(
    (Join-Path $packageRoot "README.txt"),
    $readme,
    [Text.UTF8Encoding]::new($false))

$expectedTopLevel = @("app", "FlowLing.exe", "README.txt")
$actualTopLevel = Get-ChildItem -LiteralPath $packageRoot -Force |
    ForEach-Object Name |
    Sort-Object
if (Compare-Object ($expectedTopLevel | Sort-Object) $actualTopLevel) {
    throw "Unexpected top-level package layout: $($actualTopLevel -join ', ')"
}

$requiredFiles = @(
    "FlowLing.exe",
    "README.txt",
    "app\FlowLing.App.exe",
    "app\FlowLing.App.dll",
    "app\FlowLing.App.deps.json",
    "app\FlowLing.App.runtimeconfig.json",
    "app\FlowLing.Core.dll",
    "app\FlowLing.UiaWorker.exe",
    "app\FlowLing.UiaWorker.dll",
    "app\FlowLing.UiaWorker.deps.json",
    "app\FlowLing.UiaWorker.runtimeconfig.json"
)
foreach ($relativePath in $requiredFiles) {
    if (!(Test-Path -LiteralPath (Join-Path $packageRoot $relativePath) -PathType Leaf)) {
        throw "Required release file is missing: $relativePath"
    }
}

$forbiddenFiles = Get-ChildItem -LiteralPath $packageRoot -Recurse -Force |
    Where-Object {
        $_.Name -match '\.(pdb|user|suo|cache|log)$' -or
        $_.Name -ieq "config.json" -or
        $_.Name -ieq "diagnostics"
    }
if ($forbiddenFiles) {
    throw "Forbidden release artifacts found: $($forbiddenFiles.FullName -join ', ')"
}

$mainWindowXaml = Get-Content -LiteralPath (Join-Path $repoRoot "src\FlowLing.App\Windows\MainWindow.xaml") -Raw
$mainWindowCode = Get-Content -LiteralPath (Join-Path $repoRoot "src\FlowLing.App\Windows\MainWindow.xaml.cs") -Raw
$accountToken = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String("6LSm5Y+3"))
$loginToken = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String("55m75b2V"))
foreach ($forbiddenProductToken in @("DiagnosticsTab", $accountToken, $loginToken)) {
    if ($mainWindowXaml.Contains($forbiddenProductToken) -or $mainWindowCode.Contains($forbiddenProductToken)) {
        throw "Community main panel contains forbidden product token: $forbiddenProductToken"
    }
}

if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
if (Test-Path -LiteralPath $hashPath) { Remove-Item -LiteralPath $hashPath -Force }
if (Test-Path -LiteralPath $manifestPath) { Remove-Item -LiteralPath $manifestPath -Force }

Compress-Archive -LiteralPath $packageRoot -DestinationPath $zipPath -CompressionLevel Optimal

$zipEntries = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    if ($zipEntries.Entries.Count -eq 0 -or
        $zipEntries.Entries.Where({
            !$_.FullName.Replace("\", "/").StartsWith("FlowLing/", [StringComparison]::Ordinal)
        }).Count -gt 0) {
        throw "ZIP contains entries outside the FlowLing root directory."
    }
}
finally {
    $zipEntries.Dispose()
}

$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($hashPath, "$hash *$zipName`n", [Text.UTF8Encoding]::new($false))

$files = Get-ChildItem -LiteralPath $packageRoot -Recurse -File
$sourceStatus = @(git -C $repoRoot status --porcelain)
$manifest = [ordered]@{
    label = $Label
    builtAtUtc = [DateTimeOffset]::UtcNow.ToString("O")
    sourceCommit = (git -C $repoRoot rev-parse HEAD).Trim()
    repositoryDirty = $sourceStatus.Count -gt 0
    sourceStatus = $sourceStatus
    sdk = (dotnet --version).Trim()
    runtime = "net10.0-windows"
    rid = "win-x64"
    selfContained = $true
    diagnosticsEnabledByDefault = $false
    fileCount = $files.Count
    unpackedBytes = ($files | Measure-Object Length -Sum).Sum
    zipFile = $zipName
    zipSha256 = $hash
    requiredFiles = $requiredFiles
    supportedUiCultures = $supportedUiCultures
}
[IO.File]::WriteAllText(
    $manifestPath,
    ($manifest | ConvertTo-Json -Depth 4),
    [Text.UTF8Encoding]::new($false))

Write-Output "RC package: $zipPath"
Write-Output "SHA-256: $hash"
Write-Output "Manifest: $manifestPath"
