#Requires -Version 5.1
<#
.SYNOPSIS
    Puts "Update FlowTrace" in the Start menu so it can be launched by typing its name.

.DESCRIPTION
    Windows Search indexes the Start menu folders properly, which is why a shortcut in
    %APPDATA%\Microsoft\Windows\Start Menu\Programs is findable by name while a random folder on
    the desktop is not. Run it through Update-FlowTrace.cmd --shortcut.
    The shortcut passes --source, so it tracks origin/main (git pull + dotnet build)
    instead of the latest release; git and the .NET SDK must be on PATH.

.PARAMETER Name
    What the entry is called. Default "Update FlowTrace".

.PARAMETER Desktop
    Also drop a copy on the desktop.
#>
[CmdletBinding()]
param(
    [string]$Name = 'Update FlowTrace',
    [switch]$Desktop
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$target = Join-Path $repoRoot 'Update-FlowTrace.cmd'
if (-not (Test-Path $target)) {
    Write-Host "  x Cannot find $target" -ForegroundColor Red
    exit 1
}

$targets = @()
$targets += (Join-Path ([Environment]::GetFolderPath('Programs')) ($Name + '.lnk'))
if ($Desktop) {
    $targets += (Join-Path ([Environment]::GetFolderPath('Desktop')) ($Name + '.lnk'))
}

$icon = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$shell = New-Object -ComObject WScript.Shell

Write-Host ''
Write-Host "  FlowTrace shortcut" -ForegroundColor White

foreach ($path in $targets) {
    $folder = Split-Path -Parent $path
    if (-not (Test-Path $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }

    $shortcut = $shell.CreateShortcut($path)
    $shortcut.TargetPath = $target
    $shortcut.Arguments = '--source'
    $shortcut.WorkingDirectory = $repoRoot
    $shortcut.IconLocation = "$icon,0"
    $shortcut.Description = 'FlowTrace updater - pulls origin/main, builds and updates when you press Y'
    $shortcut.Save()

    Write-Host "  + $path" -ForegroundColor Green
}

Write-Host ''
Write-Host '  Type "flowtrace" (or "update flowtrace") in the Start menu to launch it.' -ForegroundColor Gray
Write-Host '  The shortcut runs Update-FlowTrace.cmd --source: pull origin/main, build, deploy.' -ForegroundColor Gray
Write-Host ''
