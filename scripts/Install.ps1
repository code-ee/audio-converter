<#
.SYNOPSIS
    Installs or updates Audio Converter for the current Windows user (no administrator rights needed).

.DESCRIPTION
    - Copies the complete published app to %LOCALAPPDATA%\Programs\Audio Converter (staged, then swapped in, so a
      failed copy never leaves a half-updated install).
    - Creates or updates the Start menu shortcut "Audio Converter.lnk" in the user's Programs folder.
    - Registers an entry under Settings > Apps (HKCU) whose uninstall command runs Uninstall.ps1.
    Folders are resolved through Windows known-folder APIs ([Environment]::GetFolderPath). Settings and logs in
    %LOCALAPPDATA%\Audio Converter and any converted audio are never touched.

.PARAMETER Build
    Run scripts\Publish.ps1 first (tests + Release publish).

.PARAMETER Force
    Close a running copy of the installed app instead of stopping with an error.
#>
[CmdletBinding()]
param(
    [string]$SourceDir,
    [switch]$Build,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $SourceDir) { $SourceDir = Join-Path $repoRoot 'artifacts\publish\win-x64' }
if ($Build) { & (Join-Path $PSScriptRoot 'Publish.ps1') -Output $SourceDir }

$AppName = 'Audio Converter'
$ExeName = 'AudioConverter.exe'
$MarkerName = 'install-info.json'
$UninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AudioConverter'

$localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)   # FOLDERID_LocalAppData
$programsMenu = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)                # FOLDERID_Programs
$programsRoot = Join-Path $localAppData 'Programs'                                                  # FOLDERID_UserProgramFiles
$installDir = Join-Path $programsRoot $AppName
$shortcutPath = Join-Path $programsMenu "$AppName.lnk"
$exePath = Join-Path $installDir $ExeName

# --- Validate the build ----------------------------------------------------------------------------------------
$SourceDir = (Resolve-Path -LiteralPath $SourceDir).Path
foreach ($required in $ExeName, 'ffmpeg\ffmpeg.exe', 'ffmpeg\ffprobe.exe') {
    if (-not (Test-Path -LiteralPath (Join-Path $SourceDir $required))) {
        throw "$SourceDir does not contain $required. Run scripts\Publish.ps1 first (or pass -Build)."
    }
}
$version = (Get-Item -LiteralPath (Join-Path $SourceDir $ExeName)).VersionInfo.ProductVersion

# --- Refuse to overwrite a folder that isn't ours ----------------------------------------------------------------
if ((Test-Path -LiteralPath $installDir) -and -not (Test-Path -LiteralPath (Join-Path $installDir $MarkerName))) {
    if (Get-ChildItem -LiteralPath $installDir -Force | Select-Object -First 1) {
        throw "$installDir exists but was not created by this installer. Move or remove it manually, then try again."
    }
}

# --- Make sure the installed copy isn't running -----------------------------------------------------------------
$running = @(Get-Process -Name 'AudioConverter' -ErrorAction SilentlyContinue | Where-Object {
    try { $_.Path -and $_.Path.StartsWith($installDir + '\', [StringComparison]::OrdinalIgnoreCase) } catch { $false }
})
if ($running.Count -gt 0) {
    if (-not $Force) { throw "Audio Converter is running from $installDir. Close it (or pass -Force) and try again." }
    $running | ForEach-Object { $_.CloseMainWindow() | Out-Null; if (-not $_.WaitForExit(5000)) { $_.Kill() } }
}

# --- Stage, then swap ---------------------------------------------------------------------------------------------
New-Item -ItemType Directory -Force -Path $programsRoot | Out-Null
$suffix = [guid]::NewGuid().ToString('N').Substring(0, 8)
$staging = Join-Path $programsRoot "$AppName.installing-$suffix"
$backup = Join-Path $programsRoot "$AppName.previous-$suffix"

Copy-Item -LiteralPath $SourceDir -Destination $staging -Recurse
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Uninstall.ps1') -Destination (Join-Path $staging 'Uninstall.ps1')
[ordered]@{
    name        = $AppName
    version     = $version
    installedAt = (Get-Date).ToString('o')
    source      = $SourceDir
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $staging $MarkerName) -Encoding UTF8

$hadPrevious = Test-Path -LiteralPath $installDir
try {
    if ($hadPrevious) { Rename-Item -LiteralPath $installDir -NewName (Split-Path $backup -Leaf) }
    Rename-Item -LiteralPath $staging -NewName $AppName
}
catch {
    if ($hadPrevious -and -not (Test-Path -LiteralPath $installDir) -and (Test-Path -LiteralPath $backup)) {
        Rename-Item -LiteralPath $backup -NewName $AppName
    }
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
    throw
}
if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Recurse -Force }

# --- Start menu shortcut (created or updated in place; never duplicated) ----------------------------------------
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exePath
$shortcut.WorkingDirectory = $installDir
$shortcut.IconLocation = "$exePath,0"
$shortcut.Description = 'Convert one audio file to another format'
$shortcut.Save()
[System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell) | Out-Null

# --- Settings > Apps entry ----------------------------------------------------------------------------------------
$uninstallCommand = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$installDir\Uninstall.ps1`""
New-Item -Path $UninstallKey -Force | Out-Null
$size = [int]((Get-ChildItem -LiteralPath $installDir -Recurse -File | Measure-Object Length -Sum).Sum / 1KB)
@{
    DisplayName          = $AppName
    DisplayVersion       = $version
    DisplayIcon          = "$exePath,0"
    Publisher            = 'Audio Converter (personal build)'
    InstallLocation      = $installDir
    UninstallString      = $uninstallCommand
    QuietUninstallString = "$uninstallCommand -Quiet"
    EstimatedSize        = $size
    NoModify             = 1
    NoRepair             = 1
}.GetEnumerator() | ForEach-Object {
    $type = if ($_.Value -is [int]) { 'DWord' } else { 'String' }
    New-ItemProperty -Path $UninstallKey -Name $_.Key -Value $_.Value -PropertyType $type -Force | Out-Null
}

Write-Host "$(if ($hadPrevious) { 'Updated' } else { 'Installed' }) $AppName $version"
Write-Host "  Program:  $exePath"
Write-Host "  Shortcut: $shortcutPath"
Write-Host "  User data (kept on update/uninstall): $(Join-Path $localAppData $AppName)"
