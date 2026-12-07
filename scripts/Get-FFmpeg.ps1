<#
.SYNOPSIS
    Downloads the pinned FFmpeg build bundled with Audio Converter and verifies its SHA-256 hash.

.DESCRIPTION
    Source: gyan.dev Windows builds (linked from https://ffmpeg.org/download.html), via the
    official gyan.dev GitHub release mirror (GyanD/codexffmpeg), which keeps versioned tags.
    Only ffmpeg.exe, ffprobe.exe and the license/readme files are kept.

    Output: <repo>\third_party\ffmpeg\{ffmpeg.exe, ffprobe.exe, LICENSE.txt, README.txt, VERSION.txt}
#>
[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# ---- Pinned build -----------------------------------------------------------------------------
$Version  = '9.1'
$Asset    = "ffmpeg-$Version-essentials_build.zip"
$Url      = "https://github.com/GyanD/codexffmpeg/releases/download/$Version/$Asset"
$Sha256   = 'b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd'
# -----------------------------------------------------------------------------------------------

$repoRoot  = Split-Path -Parent $PSScriptRoot
$cacheDir  = Join-Path $repoRoot '.cache'
$targetDir = Join-Path $repoRoot 'third_party\ffmpeg'
$zipPath   = Join-Path $cacheDir $Asset
$stamp     = Join-Path $targetDir 'VERSION.txt'

if (-not $Force -and (Test-Path $stamp) -and ((Get-Content $stamp -Raw) -match [regex]::Escape($Sha256)) `
        -and (Test-Path (Join-Path $targetDir 'ffmpeg.exe')) -and (Test-Path (Join-Path $targetDir 'ffprobe.exe'))) {
    Write-Host "FFmpeg $Version already present in $targetDir"
    return
}

New-Item -ItemType Directory -Force -Path $cacheDir | Out-Null

function Test-Hash([string]$path) {
    (Test-Path $path) -and ((Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash -ieq $Sha256)
}

if (-not (Test-Hash $zipPath)) {
    Write-Host "Downloading $Url"
    $partial = "$zipPath.download"
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest -Uri $Url -OutFile $partial -UseBasicParsing
    Move-Item -LiteralPath $partial -Destination $zipPath -Force
}
if (-not (Test-Hash $zipPath)) {
    Remove-Item -LiteralPath $zipPath -Force
    throw "SHA-256 mismatch for $Asset. Expected $Sha256. The download was deleted."
}
Write-Host "Verified SHA-256 $Sha256"

$extractDir = Join-Path $cacheDir "ffmpeg-$Version-extract"
if (Test-Path $extractDir) { Remove-Item -LiteralPath $extractDir -Recurse -Force }
Expand-Archive -LiteralPath $zipPath -DestinationPath $extractDir

$root = Get-ChildItem -LiteralPath $extractDir -Directory | Select-Object -First 1
if (-not $root) { throw "Unexpected archive layout in $Asset" }

New-Item -ItemType Directory -Force -Path $targetDir | Out-Null
Copy-Item -LiteralPath (Join-Path $root.FullName 'bin\ffmpeg.exe')  -Destination $targetDir -Force
Copy-Item -LiteralPath (Join-Path $root.FullName 'bin\ffprobe.exe') -Destination $targetDir -Force
Copy-Item -LiteralPath (Join-Path $root.FullName 'LICENSE')         -Destination (Join-Path $targetDir 'LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $root.FullName 'README.txt')      -Destination (Join-Path $targetDir 'README.txt') -Force

@"
FFmpeg $Version (gyan.dev "essentials" build, win64, static, GPLv3)
Source archive: $Url
SHA-256: $Sha256
"@ | Set-Content -LiteralPath $stamp -Encoding UTF8

Remove-Item -LiteralPath $extractDir -Recurse -Force
Write-Host "FFmpeg $Version installed to $targetDir"
