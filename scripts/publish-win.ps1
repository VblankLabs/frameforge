<#
.SYNOPSIS
    Publishes a self-contained portable win-x64 release of FrameForge in publish/win-x64/
    and creates publish/FrameForge-1.1.0-win-x64-portable.zip.
    Includes FrameForge.exe, .NET 9 runtime, libmpv-2.dll, ffmpeg.exe, ffprobe.exe, OpenAL Soft, and licenses.
#>
[CmdletBinding()]
param(
    [string]$Version = "1.1.0",
    [switch]$SkipZip
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Set-Location $repoRoot

& (Join-Path $PSScriptRoot "fetch-native-deps.ps1")

$outDir = Join-Path $repoRoot "publish\win-x64"
if (Test-Path $outDir) { Remove-Item -Path $outDir -Recurse -Force }

dotnet publish src/FrameForge.App/FrameForge.App.csproj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $outDir

if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# Copy legal & documentation files into distribution root
foreach ($doc in @("LICENSE", "THIRD-PARTY-LICENSES.txt", "README.md")) {
    $src = Join-Path $repoRoot $doc
    if (Test-Path $src) { Copy-Item $src (Join-Path $outDir $doc) -Force }
}

# Sanity-check required native binaries
foreach ($rel in @("FrameForge.exe", "native\win-x64\libmpv-2.dll", "native\win-x64\ffmpeg.exe", "native\win-x64\ffprobe.exe")) {
    $full = Join-Path $outDir $rel
    if (-not (Test-Path $full)) { throw "Missing required release file: $full" }
}

$totalMB = [math]::Round(((Get-ChildItem $outDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 1)
Write-Host "[OK] Portable FrameForge build ready at $outDir ($totalMB MB)" -ForegroundColor Green

if (-not $SkipZip) {
    $zipPath = Join-Path $repoRoot "publish\FrameForge-$Version-win-x64-portable.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Compress-Archive -Path (Join-Path $outDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
    $zipMB = [math]::Round(((Get-Item $zipPath).Length / 1MB), 1)
    Write-Host "[OK] Release archive created: $zipPath ($zipMB MB)" -ForegroundColor Green
}
