[CmdletBinding()]
param()

# Builds a FlowLing release with Velopack: FlowLing-win-Setup.exe (per-user installer, no admin),
# FlowLing-win-Portable.zip, and the update feed (releases.win.json + .nupkg) that installed copies read
# from GitHub Releases. The version comes from src\Directory.Build.props only.

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$repoUrl = "https://github.com/CalledDirtyPill/FlowLing"
$packId = "FlowLing"
$channel = "win"
$publishRoot = Join-Path $repoRoot "publish\release"
$stagingRoot = Join-Path $publishRoot "staging"
$releasesRoot = Join-Path $publishRoot "releases"
$supportedUiCultures = @(
    "zh-CN", "zh-TW", "en-US", "es-ES", "pt-BR", "ru-RU",
    "fr-FR", "de-DE", "ja-JP", "ko-KR", "it-IT"
)

# NativeAOT and some SDK tasks find Visual Studio tools through vswhere.exe by bare name.
$vsInstallerDir = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer"
if ((Test-Path -LiteralPath (Join-Path $vsInstallerDir "vswhere.exe")) -and
    -not (($env:PATH -split ';') -contains $vsInstallerDir)) {
    $env:PATH = "$vsInstallerDir;$env:PATH"
}

if (!$publishRoot.StartsWith((Join-Path $repoRoot "publish"), [StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to publish outside the repository publish directory: $publishRoot"
}

Push-Location $repoRoot
try {
    $version = (dotnet msbuild "src\FlowLing.App\FlowLing.App.csproj" -getProperty:Version).Trim()
    if ($LASTEXITCODE -ne 0 -or $version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
        throw "Could not read a SemVer version from Directory.Build.props (got '$version')."
    }
    $isPrerelease = $version.Contains("-")
    Write-Host "FlowLing $version ($(if ($isPrerelease) { 'pre-release' } else { 'stable' }))"

    foreach ($culture in $supportedUiCultures) {
        $resourcePath = Join-Path $repoRoot "src\FlowLing.App\Resources\Strings.$culture.xaml"
        if (!(Test-Path -LiteralPath $resourcePath -PathType Leaf)) {
            throw "Required UI localization resource is missing: Strings.$culture.xaml"
        }
    }

    dotnet tool restore | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "dotnet tool restore failed (vpk)." }

    dotnet test "src\FlowLing.Tests\FlowLing.Tests.csproj" -c Release --logger "console;verbosity=minimal"
    if ($LASTEXITCODE -ne 0) { throw "Release tests failed." }

    if (Test-Path -LiteralPath $stagingRoot) { Remove-Item -LiteralPath $stagingRoot -Recurse -Force }
    if (Test-Path -LiteralPath $releasesRoot) { Remove-Item -LiteralPath $releasesRoot -Recurse -Force }
    New-Item -ItemType Directory -Path $stagingRoot, $releasesRoot -Force | Out-Null

    dotnet publish "src\FlowLing.App\FlowLing.App.csproj" `
        -c Release -r win-x64 --self-contained true `
        -p:ContinuousIntegrationBuild=true `
        -o $stagingRoot
    if ($LASTEXITCODE -ne 0) { throw "FlowLing.App publish failed." }
}
finally {
    Pop-Location
}

Get-ChildItem -LiteralPath $stagingRoot -Recurse -File |
    Where-Object { $_.Extension -in @(".pdb", ".xml") } |
    Remove-Item -Force

$requiredFiles = @(
    "FlowLing.App.exe",
    "FlowLing.App.dll",
    "FlowLing.App.deps.json",
    "FlowLing.App.runtimeconfig.json",
    "FlowLing.Core.dll",
    "Velopack.dll",
    "FlowLing.UiaWorker.exe",
    "FlowLing.UiaWorker.Fast.exe",
    "FlowLing.UiaWorker.Deep.exe",
    "FlowLing.UiaWorker.dll",
    "FlowLing.UiaWorker.deps.json",
    "FlowLing.UiaWorker.runtimeconfig.json"
)
foreach ($relativePath in $requiredFiles) {
    if (!(Test-Path -LiteralPath (Join-Path $stagingRoot $relativePath) -PathType Leaf)) {
        throw "Required release file is missing: $relativePath"
    }
}

$forbiddenFiles = Get-ChildItem -LiteralPath $stagingRoot -Recurse -Force |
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

Push-Location $repoRoot
try {
    # The previous release's full package lets vpk build a delta package, so installed copies download
    # only what changed. The first release has none; that is fine.
    $downloadArgs = @("vpk", "download", "github", "--repoUrl", $repoUrl, "--channel", $channel, "--outputDir", $releasesRoot)
    if ($isPrerelease) { $downloadArgs += "--pre" }
    dotnet @downloadArgs
    if ($LASTEXITCODE -ne 0) { Write-Warning "No previous release downloaded; this release will have no delta package." }

    dotnet vpk pack `
        --packId $packId `
        --packVersion $version `
        --packDir $stagingRoot `
        --mainExe "FlowLing.App.exe" `
        --packTitle "FlowLing" `
        --packAuthors "FlowLing Contributors" `
        --icon "src\FlowLing.App\Assets\Icons\FlowLing.ico" `
        --channel $channel `
        --outputDir $releasesRoot
    if ($LASTEXITCODE -ne 0) { throw "vpk pack failed." }
}
finally {
    Pop-Location
}

$setupPath = Join-Path $releasesRoot "$packId-$channel-Setup.exe"
$portablePath = Join-Path $releasesRoot "$packId-$channel-Portable.zip"
$fullPackage = Join-Path $releasesRoot "$packId-$version-full.nupkg"
foreach ($artifact in @($setupPath, $portablePath, $fullPackage, (Join-Path $releasesRoot "releases.$channel.json"))) {
    if (!(Test-Path -LiteralPath $artifact -PathType Leaf)) {
        throw "Expected Velopack output is missing: $artifact"
    }
}

# The previous release's package was only an input for the delta; it is already on GitHub.
Get-ChildItem -LiteralPath $releasesRoot -Filter "*-full.nupkg" |
    Where-Object { $_.Name -ne (Split-Path $fullPackage -Leaf) } |
    Remove-Item -Force

$sums = foreach ($artifact in @($setupPath, $portablePath)) {
    "$((Get-FileHash -LiteralPath $artifact -Algorithm SHA256).Hash.ToLowerInvariant()) *$(Split-Path $artifact -Leaf)"
}
[IO.File]::WriteAllText((Join-Path $releasesRoot "SHA256SUMS.txt"), ($sums -join "`n") + "`n", [Text.UTF8Encoding]::new($false))

$sourceStatus = @(git -C $repoRoot status --porcelain)
$manifest = [ordered]@{
    version = $version
    prerelease = $isPrerelease
    builtAtUtc = [DateTimeOffset]::UtcNow.ToString("O")
    sourceCommit = (git -C $repoRoot rev-parse HEAD).Trim()
    repositoryDirty = $sourceStatus.Count -gt 0
    sourceStatus = $sourceStatus
    sdk = (dotnet --version).Trim()
    rid = "win-x64"
    selfContained = $true
    assets = @(Get-ChildItem -LiteralPath $releasesRoot -File | ForEach-Object Name | Sort-Object)
    supportedUiCultures = $supportedUiCultures
}
[IO.File]::WriteAllText(
    (Join-Path $publishRoot "manifest.json"),
    ($manifest | ConvertTo-Json -Depth 4),
    [Text.UTF8Encoding]::new($false))

Write-Host ""
Write-Host "Release $version written to $releasesRoot"
Get-ChildItem -LiteralPath $releasesRoot -File | ForEach-Object { Write-Host ("  {0,-40} {1,12:N0} bytes" -f $_.Name, $_.Length) }
