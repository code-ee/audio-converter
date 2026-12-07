<#
.SYNOPSIS
    Uninstalls Audio Converter for the current user.

.DESCRIPTION
    Removes only what Install.ps1 created: the program folder %LOCALAPPDATA%\Programs\Audio Converter (only if it
    carries the installer's marker file), the Start menu shortcut (only if it points to that program), and the
    Settings > Apps entry. Settings/logs in %LOCALAPPDATA%\Audio Converter are kept unless -RemoveUserData is given.
    Converted audio files are never touched.
#>
[CmdletBinding()]
param(
    [switch]$RemoveUserData,
    [switch]$Force,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$AppName = 'Audio Converter'
$MarkerName = 'install-info.json'
$UninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AudioConverter'

$localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
$programsMenu = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
$installDir = Join-Path (Join-Path $localAppData 'Programs') $AppName
$exePath = Join-Path $installDir 'AudioConverter.exe'
$shortcutPath = Join-Path $programsMenu "$AppName.lnk"
$userData = Join-Path $localAppData $AppName

# Don't hold the folder we're about to delete open.
Set-Location -LiteralPath $env:TEMP

$running = @(Get-Process -Name 'AudioConverter' -ErrorAction SilentlyContinue | Where-Object {
    try { $_.Path -and $_.Path.StartsWith($installDir + '\', [StringComparison]::OrdinalIgnoreCase) } catch { $false }
})
if ($running.Count -gt 0) {
    if (-not $Force -and -not $Quiet) { throw 'Audio Converter is running. Close it (or pass -Force) and try again.' }
    $running | ForEach-Object { $_.CloseMainWindow() | Out-Null; if (-not $_.WaitForExit(5000)) { $_.Kill() } }
}

if (Test-Path -LiteralPath $shortcutPath) {
    $shell = New-Object -ComObject WScript.Shell
    $target = $shell.CreateShortcut($shortcutPath).TargetPath
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell) | Out-Null
    if ($target -ieq $exePath) {
        Remove-Item -LiteralPath $shortcutPath -Force
        Write-Host "Removed shortcut $shortcutPath"
    }
    else {
        Write-Warning "Left $shortcutPath in place: it points to '$target', not this installation."
    }
}

if (Test-Path -LiteralPath $installDir) {
    if (Test-Path -LiteralPath (Join-Path $installDir $MarkerName)) {
        Remove-Item -LiteralPath $installDir -Recurse -Force
        Write-Host "Removed $installDir"
    }
    else {
        Write-Warning "Left $installDir in place: it has no installer marker, so it may not belong to Audio Converter."
    }
}

if (Test-Path $UninstallKey) {
    Remove-Item -Path $UninstallKey -Recurse -Force
    Write-Host 'Removed the Settings > Apps entry'
}

if ($RemoveUserData) {
    if (Test-Path -LiteralPath $userData) {
        Remove-Item -LiteralPath $userData -Recurse -Force
        Write-Host "Removed settings and logs in $userData"
    }
}
elseif (Test-Path -LiteralPath $userData) {
    Write-Host "Kept settings and logs in $userData (use -RemoveUserData to delete them)."
}

Write-Host 'Audio Converter has been uninstalled.'
