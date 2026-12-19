#Requires -Version 5.1
<#
.SYNOPSIS
    Sanity checks a packaged FlowTrace add-in before it is published or installed.

.DESCRIPTION
    Verifies the zip structure, that the embedded VERSION matches the file name, and that a generated
    add-in manifest is valid XML pointing at the expected class. It deliberately does not load the
    assembly: that requires the Revit API, which only exists on a Revit machine.

.EXAMPLE
    tools\Verify-Package.ps1 -Zip dist\FlowTrace-Revit2024-0.1.0.zip -Revit 2024
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Zip,
    [int]$Revit = 0,
    [string]$ExpectedVersion
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$failures = @()
$notes = @()

function Fail([string]$message) { $script:failures += $message }
function Note([string]$message) { $script:notes += $message }

if (-not (Test-Path $Zip)) {
    Write-Host "  x Package not found: $Zip" -ForegroundColor Red
    exit 1
}

$zipPath = (Resolve-Path $Zip).Path
$fileName = Split-Path -Leaf $zipPath
Write-Host ''
Write-Host "  Verifying $fileName" -ForegroundColor White
Write-Host ''

if ($fileName -match 'FlowTrace-Revit(?<year>20\d{2})-(?<version>[0-9][^-]*)\.zip$') {
    $fileYear = [int]$Matches['year']
    $fileVersion = $Matches['version']
    if ($Revit -gt 0 -and $fileYear -ne $Revit) {
        Fail "File name says Revit $fileYear but -Revit $Revit was requested."
    }
    if ($ExpectedVersion -and $fileVersion -ne $ExpectedVersion) {
        Fail "File name says version $fileVersion but $ExpectedVersion was expected."
    }
    Note "Name looks right: Revit $fileYear, version $fileVersion"
} else {
    Fail "File name does not follow FlowTrace-Revit<year>-<version>.zip: $fileName"
    $fileVersion = $null
}

$staging = Join-Path ([System.IO.Path]::GetTempPath()) ("flowtrace-verify-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging -Force | Out-Null

try {
    Expand-Archive -Path $zipPath -DestinationPath $staging -Force
    $root = $staging
    $top = @(Get-ChildItem -Path $staging)
    if ($top.Count -eq 1 -and $top[0].PSIsContainer) { $root = $top[0].FullName }

    $files = @(Get-ChildItem -Path $root -Recurse -File)
    Note "$($files.Count) file(s) in the package"

    $assembly = Join-Path $root 'FlowTrace.Revit.dll'
    if (-not (Test-Path $assembly)) { Fail 'FlowTrace.Revit.dll is missing.' }
    else { Note 'FlowTrace.Revit.dll present' }

    # Native DWG tag reading needs ACadSharp next to the add-in; without it DWG tags silently degrade.
    $dwgReader = Join-Path $root 'ACadSharp.dll'
    if (-not (Test-Path $dwgReader)) { Fail 'ACadSharp.dll is missing - the add-in cannot read size tags from DWG files.' }
    else { Note 'ACadSharp.dll present (DWG tag reader)' }
    if (Test-Path (Join-Path $root 'THIRD-PARTY-NOTICES-ACadSharp.txt')) { Note 'ACadSharp licence notice present' }
    else { Note 'ACadSharp licence notice not bundled (THIRD-PARTY-NOTICES-ACadSharp.txt).' }

    $versionFile = Join-Path $root 'VERSION'
    if (Test-Path $versionFile) {
        $packaged = (Get-Content $versionFile -Raw).Trim()
        if ($fileVersion -and $packaged -ne $fileVersion) {
            Fail "VERSION says $packaged but the package name says $fileVersion."
        } else {
            Note "VERSION file: $packaged"
        }
    } else {
        Note 'No VERSION file in the package (older layout).'
    }

    $hashFile = "$zipPath.sha256"
    if (Test-Path $hashFile) {
        $expected = ((Get-Content $hashFile -Raw).Trim() -split '\s+')[0].ToLowerInvariant()
        $actual = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($expected -ne $actual) {
            Fail "SHA-256 file does not match the zip (expected $expected, actual $actual)."
        } else {
            Note 'SHA-256 matches the sidecar file'
        }
    } else {
        Note 'No .sha256 sidecar next to the zip.'
    }

    # The manifest is generated at install time; validate the template the same way.
    $template = Join-Path $repoRoot 'addin\FlowTrace.Revit\FlowTrace.addin.template'
    if (Test-Path $template) {
        try {
            [xml]$xml = Get-Content -Path $template -Raw
            $addin = $xml.RevitAddIns.AddIn
            if ($null -eq $addin) { Fail 'Manifest template has no AddIn element.' }
            elseif ($addin.FullClassName -ne 'FlowTrace.App') { Fail "Manifest FullClassName is '$($addin.FullClassName)', expected 'FlowTrace.App'." }
            else { Note 'Manifest template is valid and points at FlowTrace.App' }
        } catch {
            Fail "Manifest template is not valid XML: $($_.Exception.Message)"
        }
    } else {
        Note 'Manifest template not found (skipped).'
    }

    # Segoe/WindowsForms dependent add-ins need the framework at runtime; just record the target.
    $targets = @()
    if (Test-Path (Join-Path $root 'System.Text.Json.dll')) { $targets += 'net48 (System.Text.Json dependency present)' }
    if ($targets.Count -gt 0) { Note "Target hints: $($targets -join ', ')" }
} finally {
    if (Test-Path $staging) { Remove-Item -Path $staging -Recurse -Force -ErrorAction SilentlyContinue }
}

foreach ($note in $notes) { Write-Host "  . $note" -ForegroundColor Gray }
foreach ($failure in $failures) { Write-Host "  x $failure" -ForegroundColor Red }

Write-Host ''
if ($failures.Count -gt 0) {
    Write-Host "  Package check failed ($($failures.Count) problem(s))." -ForegroundColor Red
    exit 1
}
Write-Host '  Package check passed.' -ForegroundColor Green
exit 0
