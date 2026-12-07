<#
.SYNOPSIS
    Builds, tests and publishes Audio Converter as a self-contained win-x64 Release folder.

.DESCRIPTION
    1. Ensures the pinned FFmpeg build is present (scripts\Get-FFmpeg.ps1).
    2. Runs the full test suite (unit + real-FFmpeg integration tests) unless -SkipTests.
    3. Publishes to artifacts\publish\win-x64 (self-contained .NET runtime, ReadyToRun, bundled FFmpeg).

    Requires a .NET 10 SDK (on PATH, or the per-user install in %LOCALAPPDATA%\Microsoft\dotnet).
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [string]$Runtime = 'win-x64',
    [string]$Output
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $Output) { $Output = Join-Path $repoRoot "artifacts\publish\$Runtime" }

function Get-Dotnet {
    $candidates = @()
    $onPath = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($onPath) { $candidates += $onPath.Source }
    $candidates += (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe')
    $candidates += (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe')
    foreach ($candidate in $candidates | Select-Object -Unique) {
        if ((Test-Path $candidate) -and (& $candidate --list-sdks 2>$null | Select-String -Pattern '^10\.')) { return $candidate }
    }
    throw 'A .NET 10 SDK was not found. Install it from https://dotnet.microsoft.com/download/dotnet/10.0'
}

$dotnet = Get-Dotnet
$env:DOTNET_ROOT = Split-Path $dotnet -Parent
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
Write-Host "Using $dotnet ($(& $dotnet --version))"

& (Join-Path $PSScriptRoot 'Get-FFmpeg.ps1')

Push-Location $repoRoot
try {
    if (-not $SkipTests) {
        & $dotnet test (Join-Path $repoRoot 'tests\AudioConverter.Tests\AudioConverter.Tests.csproj') -c Release
        if ($LASTEXITCODE -ne 0) { throw "Tests failed (exit code $LASTEXITCODE)." }
    }

    if (Test-Path $Output) { Remove-Item -LiteralPath $Output -Recurse -Force }
    & $dotnet publish (Join-Path $repoRoot 'src\AudioConverter.App\AudioConverter.App.csproj') `
        -c Release -r $Runtime --self-contained true `
        -p:PublishReadyToRun=true -p:DebugType=None -p:DebugSymbols=false `
        -o $Output
    if ($LASTEXITCODE -ne 0) { throw "Publish failed (exit code $LASTEXITCODE)." }
}
finally {
    Pop-Location
}

foreach ($required in 'AudioConverter.exe', 'ffmpeg\ffmpeg.exe', 'ffmpeg\ffprobe.exe', 'ffmpeg\LICENSE.txt', 'THIRD-PARTY-NOTICES.md') {
    if (-not (Test-Path (Join-Path $Output $required))) { throw "Publish output is missing $required" }
}

$size = (Get-ChildItem -LiteralPath $Output -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Published to {0} ({1:N0} MB)" -f $Output, ($size / 1MB))
