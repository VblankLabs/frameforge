<#
.SYNOPSIS
    Ensures all required win-x64 native binaries exist in native/win-x64/:
      - libmpv-2.dll (official shinchiro/mpv-winbuild-cmake)
      - ffmpeg.exe & ffprobe.exe (copied from local FFmpeg install or downloaded from gyan.dev essentials release)
    OpenAL Soft is provided automatically via Silk.NET.OpenAL.Soft.Native NuGet package.
#>
[CmdletBinding()]
param(
    [string]$TargetDir = "",
    [switch]$ForceDownloadFfmpeg
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($TargetDir)) {
    $TargetDir = Join-Path $PSScriptRoot "..\native\win-x64"
}
New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null
$TargetDir = (Resolve-Path $TargetDir).Path

# 1. libmpv-2.dll
$mpvDll = Join-Path $TargetDir "libmpv-2.dll"
if (Test-Path $mpvDll) {
    Write-Host "[OK] libmpv-2.dll already present at $mpvDll" -ForegroundColor Green
} else {
    Write-Host "[INFO] Fetching latest libmpv x86_64 build from shinchiro/mpv-winbuild-cmake..." -ForegroundColor Cyan
    $downloadHeaders = @{ "User-Agent" = "FrameForge-DepFetcher" }
    $apiHeaders = @{ "User-Agent" = "FrameForge-DepFetcher" }
    if ($env:GITHUB_TOKEN) {
        $apiHeaders["Authorization"] = "Bearer $($env:GITHUB_TOKEN)"
    }
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest" -Headers $apiHeaders
    $asset = $release.assets | Where-Object { $_.name -match '^mpv-dev-x86_64-\d+.*\.7z$' -and $_.name -notmatch 'v3' } | Select-Object -First 1
    if (-not $asset) {
        $asset = $release.assets | Where-Object { $_.name -match '^mpv-dev-x86_64.*\.7z$' } | Select-Object -First 1
    }
    if (-not $asset) {
        throw "Could not find mpv-dev-x86_64 .7z asset in shinchiro/mpv-winbuild-cmake latest release."
    }

    $tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("frameforge-mpv-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null
    try {
        $archivePath = Join-Path $tmpDir $asset.name
        Write-Host "[INFO] Downloading $($asset.name) ($([math]::Round($asset.size / 1MB, 1)) MB)..." -ForegroundColor Cyan
        Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $archivePath -Headers $downloadHeaders

        $sevenZipCmd = Get-Command 7z, 7za -ErrorAction SilentlyContinue | Select-Object -First 1
        $sevenZipExe = if ($sevenZipCmd) {
            $sevenZipCmd.Source
        } elseif (Test-Path "C:\Program Files\7-Zip\7z.exe") {
            "C:\Program Files\7-Zip\7z.exe"
        } else {
            $null
        }

        if ($sevenZipExe) {
            & $sevenZipExe e $archivePath "-o$tmpDir" "libmpv-2.dll" -r -y | Out-Null
            if ($LASTEXITCODE -ne 0) {
                throw "7-Zip extraction failed with exit code $LASTEXITCODE"
            }
        } else {
            tar -xf $archivePath -C $tmpDir
            if ($LASTEXITCODE -ne 0) {
                throw "tar extraction failed with exit code $LASTEXITCODE"
            }
        }

        $extracted = Get-ChildItem -Path $tmpDir -Filter "libmpv-2.dll" -Recurse | Select-Object -First 1
        if (-not $extracted) {
            throw "libmpv-2.dll was not found inside $($asset.name)."
        }
        Copy-Item -Path $extracted.FullName -Destination $mpvDll -Force
        Write-Host "[OK] Installed libmpv-2.dll to $mpvDll" -ForegroundColor Green
    } finally {
        Remove-Item -Path $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# 2. ffmpeg.exe and ffprobe.exe (bundled so end-users need zero external installs)
$ffmpegDest = Join-Path $TargetDir "ffmpeg.exe"
$ffprobeDest = Join-Path $TargetDir "ffprobe.exe"

if ((Test-Path $ffmpegDest) -and (Test-Path $ffprobeDest) -and -not $ForceDownloadFfmpeg) {
    Write-Host "[OK] ffmpeg.exe and ffprobe.exe already bundled in $TargetDir" -ForegroundColor Green
} else {
    # Prefer standalone static binaries from C:\ffmpeg\bin or system PATH (skip Chocolatey tiny shims < 1MB)
    $candidates = @(
        "C:\ffmpeg\bin",
        "C:\ProgramData\chocolatey\lib\ffmpeg\tools\ffmpeg\bin",
        "C:\ProgramData\chocolatey\lib\ffmpeg-full\tools\ffmpeg\bin"
    )
    $foundDir = $null
    if (-not $ForceDownloadFfmpeg) {
        foreach ($dir in $candidates) {
            $ff = Join-Path $dir "ffmpeg.exe"
            $fp = Join-Path $dir "ffprobe.exe"
            if ((Test-Path $ff) -and (Test-Path $fp) -and ((Get-Item $ff).Length -gt 5MB)) {
                $foundDir = $dir
                break
            }
        }
    }

    if ($foundDir) {
        Copy-Item (Join-Path $foundDir "ffmpeg.exe") $ffmpegDest -Force
        Copy-Item (Join-Path $foundDir "ffprobe.exe") $ffprobeDest -Force
        Write-Host "[OK] Bundled standalone ffmpeg.exe & ffprobe.exe from $foundDir" -ForegroundColor Green
    } else {
        Write-Host "[INFO] Downloading official FFmpeg essentials build (win64) from gyan.dev..." -ForegroundColor Cyan
        $tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("frameforge-ffmpeg-" + [Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null
        try {
            $zipPath = Join-Path $tmpDir "ffmpeg-release-essentials.zip"
            Invoke-WebRequest -Uri "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip" -OutFile $zipPath -Headers @{ "User-Agent" = "FrameForge-DepFetcher" }
            Expand-Archive -Path $zipPath -DestinationPath $tmpDir -Force
            $ff = Get-ChildItem -Path $tmpDir -Filter "ffmpeg.exe" -Recurse | Select-Object -First 1
            $fp = Get-ChildItem -Path $tmpDir -Filter "ffprobe.exe" -Recurse | Select-Object -First 1
            if (-not $ff -or -not $fp) { throw "ffmpeg.exe/ffprobe.exe not found in downloaded archive." }
            Copy-Item $ff.FullName $ffmpegDest -Force
            Copy-Item $fp.FullName $ffprobeDest -Force
            Write-Host "[OK] Bundled downloaded ffmpeg.exe & ffprobe.exe into $TargetDir" -ForegroundColor Green
        } finally {
            Remove-Item -Path $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
