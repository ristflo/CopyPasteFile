# Builds CopyPasteFile from the source code and installs it for the current user. No administrator rights needed.
# To install a release instead, unpack it and start CopyPasteFile.exe.
#
#   .\install.ps1             install or update
#   .\install.ps1 -CtrlV      also paste with Ctrl+V, and paste the contents of files copied in Explorer
#                             into other programs, using a background program that starts at sign-in;
#                             later updates keep it, and the settings can turn it on or off
#   .\install.ps1 -Uninstall  uninstall, after asking

param([switch]$CtrlV, [switch]$Uninstall)

$ErrorActionPreference = 'Stop'

# Waits for this process only. Start-Process -Wait would also wait for the background program that it starts.
function Invoke-CopyPasteFile([string]$Path, [string]$Argument) {
    $start = New-Object Diagnostics.ProcessStartInfo $Path, $Argument
    $start.UseShellExecute = $false
    $process = [Diagnostics.Process]::Start($start)
    $process.WaitForExit()
    $process.ExitCode
}

if ($Uninstall) {
    $installed = Join-Path $env:LOCALAPPDATA 'Programs\CopyPasteFile\CopyPasteFile.exe'
    if (-not (Test-Path -LiteralPath $installed)) { Write-Host 'CopyPasteFile is not installed.'; return }
    if ((Invoke-CopyPasteFile $installed '/uninstall') -ne 0) { Write-Host 'Nothing was removed.' }
    return
}

& (Join-Path $PSScriptRoot 'build.ps1')
$argument = if ($CtrlV) { '/install-hotkey' } else { '/install' }
if ((Invoke-CopyPasteFile (Join-Path $PSScriptRoot 'build\CopyPasteFile.exe') $argument) -ne 0) { throw 'CopyPasteFile was not installed.' }

Write-Host 'Installed.'
if (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name CopyPasteFile -ErrorAction SilentlyContinue) {
    Write-Host 'Press Ctrl+V in a folder to save what you copied as a file.'
}
if (Test-Path 'HKCU:\Software\Classes\Directory\shell\CopyPasteFile') {
    Write-Host 'Right-click a folder, or an empty area in one, and choose "Paste as file".'
}
Write-Host 'The settings are in the Start menu under "CopyPasteFile". Their page App turns Ctrl+V and the menu entry on or off.'
