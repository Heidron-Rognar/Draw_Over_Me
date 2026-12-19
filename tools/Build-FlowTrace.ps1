#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the FlowTrace Revit add-in, one output folder per Revit year.

.DESCRIPTION
    Called by update.cmd --source and by CI. Produces:

        addin\artifacts\Revit2024\      build output (used by --source deployment)
        dist\Revit2024\                 staged package
        dist\FlowTrace-Revit2024-x.y.z.zip      release asset (+ .sha256)

.EXAMPLE
    tools\Build-FlowTrace.ps1 -Revit 2024,2025 -Package
#>
[CmdletBinding()]
param(
    [string[]]$Revit,
    [string]$Configuration = 'Release',
    [string]$Version,
    [string]$RevitApiVersion,
    [switch]$Package,
    [string]$RevitApiDir
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $repoRoot 'addin\FlowTrace.sln'
if (-not (Test-Path $solution)) {
    throw "Solution not found: $solution"
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    $versionFile = Join-Path $repoRoot 'VERSION'
    if (Test-Path $versionFile) {
        $Version = (Get-Content $versionFile -Raw).Trim()
    } else {
        $Version = '0.0.0'
    }
}

$years = @()
if ($null -eq $Revit -or $Revit.Count -eq 0) {
    $years = @(2024)
} else {
    foreach ($value in $Revit) {
        foreach ($piece in ($value -split '[,;\s]+')) {
            if ([string]::IsNullOrWhiteSpace($piece)) { continue }
            $parsed = 0
            if ([int]::TryParse($piece, [ref]$parsed)) { $years += $parsed }
        }
    }
}
if ($years.Count -eq 0) { $years = @(2024) }

function Get-BuildTool {
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($dotnet) {
        return @{ Kind = 'dotnet'; Path = $dotnet.Source }
    }

    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vswhere) {
        $msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
        if ($msbuild -and (Test-Path $msbuild)) {
            return @{ Kind = 'msbuild'; Path = $msbuild }
        }
    }
    return $null
}

$tool = Get-BuildTool
if ($null -eq $tool) {
    throw 'Neither the .NET SDK (dotnet) nor MSBuild was found. Install the .NET 8 SDK: https://dotnet.microsoft.com/download'
}

Write-Host ''
Write-Host "  FlowTrace build $Version" -ForegroundColor White
Write-Host "  using $($tool.Kind): $($tool.Path)" -ForegroundColor DarkGray
Write-Host "  Revit: $($years -join ', ')   configuration: $Configuration" -ForegroundColor DarkGray
Write-Host ''

$distRoot = Join-Path $repoRoot 'dist'
$failed = @()

foreach ($year in $years) {
    Write-Host "  > Revit $year" -ForegroundColor Cyan

    $arguments = @()
    if ($tool.Kind -eq 'dotnet') {
        $arguments += 'build'
        $arguments += $solution
        $arguments += '-c'
        $arguments += $Configuration
        $arguments += '--nologo'
        $arguments += '-v'
        $arguments += 'minimal'
    } else {
        $arguments += $solution
        $arguments += "/p:Configuration=$Configuration"
        $arguments += '/v:minimal'
        $arguments += '/nologo'
    }
    $arguments += "-p:RevitVersion=$year"
    $arguments += "-p:FlowTraceVersion=$Version"
    if (-not [string]::IsNullOrWhiteSpace($RevitApiVersion)) {
        $arguments += "-p:RevitApiVersion=$RevitApiVersion"
    }
    if (-not [string]::IsNullOrWhiteSpace($RevitApiDir)) {
        $arguments += "-p:RevitApiDir=$RevitApiDir"
    }

    & $tool.Path @arguments
    if ($LASTEXITCODE -ne 0) {
        Write-Host "  x Build failed for Revit $year" -ForegroundColor Red
        $failed += $year
        continue
    }

    $artifact = Join-Path $repoRoot ("addin\artifacts\Revit" + $year)
    $assembly = Join-Path $artifact 'FlowTrace.Revit.dll'
    if (-not (Test-Path $assembly)) {
        Write-Host "  x Build output missing: $assembly" -ForegroundColor Red
        $failed += $year
        continue
    }

    $staged = Join-Path (Join-Path $distRoot ("Revit" + $year)) ''
    if (Test-Path $staged) { Remove-Item -Path $staged -Recurse -Force }
    New-Item -ItemType Directory -Path $staged -Force | Out-Null
    Copy-Item -Path (Join-Path $artifact '*') -Destination $staged -Recurse -Force
    Set-Content -Path (Join-Path $staged 'VERSION') -Value $Version -Encoding UTF8
    Write-Host "  + staged $staged" -ForegroundColor Green

    if ($Package) {
        if (-not (Test-Path $distRoot)) { New-Item -ItemType Directory -Path $distRoot -Force | Out-Null }
        $zipName = "FlowTrace-Revit$year-$Version.zip"
        $zipPath = Join-Path $distRoot $zipName
        if (Test-Path $zipPath) { Remove-Item -Path $zipPath -Force }
        Compress-Archive -Path (Join-Path $staged '*') -DestinationPath $zipPath -CompressionLevel Optimal

        $hash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
        Set-Content -Path ($zipPath + '.sha256') -Value "$hash  $zipName" -Encoding ASCII
        Write-Host "  + packaged $zipName ($hash)" -ForegroundColor Green
    }
}

Write-Host ''
if ($failed.Count -gt 0) {
    Write-Host "  x Failed: $($failed -join ', ')" -ForegroundColor Red
    exit 1
}
Write-Host '  Build complete.' -ForegroundColor Green
exit 0
