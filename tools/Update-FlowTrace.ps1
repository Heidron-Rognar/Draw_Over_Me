#Requires -Version 5.1
<#
.SYNOPSIS
    FlowTrace updater: install, update, roll back or remove the Revit add-in.

.DESCRIPTION
    One entry point for the whole lifecycle. Run it through update.cmd (recommended) or directly:

        update.cmd                     install or update to the latest release
        update.cmd --check             is there a newer release? (exit code 2 = yes)
        update.cmd --source            rebuild from this checkout and deploy (dev loop)
        update.cmd --rollback          go back to the previously installed version
        update.cmd --uninstall         remove manifests (and files with --force)
        update.cmd --revit 2024,2025   limit the operation to specific years
        update.cmd --version 0.1.0     install a specific release

.EXIT CODES
    0 success / up to date
    1 error
    2 update available (only with -Check)
    3 nothing to do (no Revit found, or already installed)
#>
[CmdletBinding()]
param(
    [switch]$Check,
    [switch]$Install,
    [switch]$Source,
    [switch]$Rollback,
    [switch]$Uninstall,
    [switch]$Prerelease,
    [switch]$Force,
    [switch]$NoHashCheck,
    [switch]$NoPull,
    [switch]$Json,
    [string[]]$Revit,
    [string]$Version = 'latest',
    [string]$LocalZip,
    [switch]$Help
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$script:RepoRoot = Split-Path -Parent $PSScriptRoot
$script:Result = [ordered]@{
    action      = 'update'
    fromVersion = $null
    toVersion   = $null
    revitYears  = @()
    changed     = @()
    skipped     = @()
    warnings    = @()
}

# ---------------------------------------------------------------- output helpers

function Write-Head([string]$text) {
    if ($Json) { return }
    Write-Host ''
    Write-Host "  $text" -ForegroundColor White
    Write-Host ('  ' + ('-' * $text.Length)) -ForegroundColor DarkGray
}
function Write-Step([string]$text) { if (-not $Json) { Write-Host "  > $text" -ForegroundColor Cyan } }
function Write-Ok([string]$text) { if (-not $Json) { Write-Host "  + $text" -ForegroundColor Green } }
function Write-Skip([string]$text) { if (-not $Json) { Write-Host "  = $text" -ForegroundColor DarkGray } }
function Write-Note([string]$text) { if (-not $Json) { Write-Host "  . $text" -ForegroundColor Gray } }
function Write-Warn([string]$text) {
    $script:Result.warnings += $text
    if (-not $Json) { Write-Host "  ! $text" -ForegroundColor Yellow }
}
function Write-Fail([string]$text) {
    if (-not $Json) { Write-Host "  x $text" -ForegroundColor Red }
}

function Exit-With([int]$code) {
    if ($Json) {
        $script:Result | ConvertTo-Json -Depth 6
    }
    exit $code
}

# Objects that come out of ConvertFrom-Json (the state file, the release API) may legitimately lack
# a property: a fresh state.json has no 'installed' entry for 2026 yet. Under StrictMode 2.0 that is
# a hard error, and enumerating the properties of an EMPTY object raises "The property 'Name' cannot
# be found on this object" - which aborted the very first install. These helpers ask the same
# question without ever touching a property that might not be there.
function Get-PropertyNames($Object) {
    $names = @()
    if ($null -eq $Object) { return $names }
    foreach ($property in $Object.PSObject.Properties) { $names += $property.Name }
    return $names
}

function Test-HasProperty($Object, [string]$Name) {
    if ($null -eq $Object) { return $false }
    foreach ($property in $Object.PSObject.Properties) {
        if ($property.Name -eq $Name) { return $true }
    }
    return $false
}

function Get-PropertyValue($Object, [string]$Name) {
    if (-not (Test-HasProperty -Object $Object -Name $Name)) { return $null }
    return $Object.$Name
}

function Remove-PropertyValue($Object, [string]$Name) {
    if (-not (Test-HasProperty -Object $Object -Name $Name)) { return }
    $Object.PSObject.Properties.Remove($Name)
}

function Resolve-PathString([string]$value) {
    if ([string]::IsNullOrWhiteSpace($value)) { return $value }
    return [Environment]::ExpandEnvironmentVariables($value)
}

function Show-Usage {
    Write-Host ''
    Write-Host '  FlowTrace updater' -ForegroundColor White
    Write-Host '  -----------------' -ForegroundColor DarkGray
    Write-Host ''
    Write-Host '  update.cmd                       install or update to the latest release'
    Write-Host '  update.cmd --check               report only (exit 2 when an update exists)'
    Write-Host '  update.cmd --install             same as no arguments'
    Write-Host '  update.cmd --source              update to origin/main, rebuild with dotnet, deploy'
    Write-Host '  Update-FlowTrace.cmd --source     double-click edition that tracks origin/main (asks Y)'
    Write-Host '  update.cmd --rollback            restore the previously installed version'
    Write-Host '  update.cmd --uninstall           remove the Revit manifests'
    Write-Host '  update.cmd --uninstall --force   also delete every downloaded version'
    Write-Host ''
    Write-Host '  Options' -ForegroundColor White
    Write-Host '    --revit 2024,2025     restrict to these Revit years'
    Write-Host '    --version 0.1.0       install a specific release instead of latest'
    Write-Host '    --prerelease          allow pre-release builds'
    Write-Host '    --force               reinstall even when the version matches'
    Write-Host '    --no-hash-check       skip SHA-256 verification (not recommended)'
    Write-Host '    --no-pull             with --source: build the checkout as-is (no fetch, no switch)'
    Write-Host '    --local-zip <path>    install from a zip you already have'
    Write-Host '    --json                machine readable output'
    Write-Host ''
    Write-Host '  After updating, restart Revit. Versions are installed side by side, so a'
    Write-Host '  running Revit keeps working and the next start picks up the new build.'
    Write-Host ''
}

# ---------------------------------------------------------------- configuration

function Get-Config {
    $path = Join-Path $script:RepoRoot 'flowtrace.json'
    $defaults = [pscustomobject]@{
        name             = 'FlowTrace'
        repository       = 'Heidron-Rognar/Draw_Over_Me'
        assetPattern     = 'FlowTrace-Revit{revit}-{version}.zip'
        supportedRevit   = @(2022, 2023, 2024, 2025, 2026)
        defaultRevit     = @(2024)
        manifestName     = 'FlowTrace.addin'
        assemblyName     = 'FlowTrace.Revit.dll'
        addinId          = '0f4e5c1a-5b7d-4b0e-9a67-2c9f0d3a71b5'
        fullClassName    = 'FlowTrace.App'
        installRoot      = '%LOCALAPPDATA%\FlowTrace\addins'
        revitAddinsRoot  = '%APPDATA%\Autodesk\Revit\Addins'
        statePath        = '%LOCALAPPDATA%\FlowTrace\state.json'
        hashAssetSuffix  = '.sha256'
    }
    if (-not (Test-Path $path)) {
        return $defaults
    }
    $loaded = Get-Content -Path $path -Raw | ConvertFrom-Json
    foreach ($name in Get-PropertyNames $defaults) {
        if (-not (Test-HasProperty -Object $loaded -Name $name)) {
            $loaded | Add-Member -NotePropertyName $name -NotePropertyValue $defaults.$name
        }
    }
    return $loaded
}

function Get-StartupVersion {
    $versionFile = Join-Path $script:RepoRoot 'VERSION'
    if (Test-Path $versionFile) {
        return (Get-Content $versionFile -Raw).Trim()
    }
    return '0.0.0'
}

# ---------------------------------------------------------------- Revit discovery

function ConvertTo-YearList {
    param([string[]]$Values)
    $years = @()
    if ($null -eq $Values) { return $years }
    foreach ($value in $Values) {
        if ([string]::IsNullOrWhiteSpace($value)) { continue }
        foreach ($piece in ($value -split '[,;\s]+')) {
            $parsed = 0
            if ([int]::TryParse($piece.Trim(), [ref]$parsed)) {
                $years += $parsed
            } else {
                Write-Warn "Ignoring '$piece' - not a Revit year."
            }
        }
    }
    return $years
}

function Get-RevitYears {
    param($Config, [int[]]$Requested)

    $supported = @()
    foreach ($year in $Config.supportedRevit) { $supported += [int]$year }

    if ($Requested -and $Requested.Count -gt 0) {
        $wanted = @()
        foreach ($year in $Requested) {
            if ($supported -contains [int]$year) { $wanted += [int]$year }
            else { Write-Warn "Revit $year is not in supportedRevit (flowtrace.json); ignoring it." }
        }
        return $wanted
    }

    $found = @()
    foreach ($key in @('HKLM:\SOFTWARE\Autodesk\Revit', 'HKLM:\SOFTWARE\WOW6432Node\Autodesk\Revit')) {
        if (-not (Test-Path $key)) { continue }
        foreach ($child in Get-ChildItem -Path $key -ErrorAction SilentlyContinue) {
            if ($child.PSChildName -match '^(20\d{2})$') {
                $year = [int]$child.PSChildName
                if (($supported -contains $year) -and -not ($found -contains $year)) { $found += $year }
            }
        }
    }

    if ($found.Count -eq 0) {
        $programFiles = @($env:ProgramFiles, ${env:ProgramFiles(x86)})
        foreach ($root in $programFiles) {
            if ([string]::IsNullOrWhiteSpace($root)) { continue }
            $autodesk = Join-Path $root 'Autodesk'
            if (-not (Test-Path $autodesk)) { continue }
            foreach ($dir in Get-ChildItem -Path $autodesk -Directory -ErrorAction SilentlyContinue) {
                if ($dir.Name -match 'Revit\s+(20\d{2})') {
                    $year = [int]$Matches[1]
                    if (($supported -contains $year) -and -not ($found -contains $year)) { $found += $year }
                }
            }
        }
    }

    if ($found.Count -eq 0) {
        $fallback = @()
        foreach ($year in $Config.defaultRevit) { $fallback += [int]$year }
        Write-Warn "No Revit installation detected. Falling back to the configured default: $($fallback -join ', ')."
        return $fallback
    }

    return @($found | Sort-Object)
}

# ---------------------------------------------------------------- GitHub releases

function Initialize-Tls {
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    } catch {
        Write-Note 'Could not force TLS 1.2; older Windows may need the .NET update from Windows Update.'
    }
}

function Get-Releases {
    param($Config, [switch]$AllowPrerelease)

    Initialize-Tls
    $uri = "https://api.github.com/repos/$($Config.repository)/releases?per_page=20"
    $headers = @{ 'User-Agent' = 'FlowTrace-Updater'; 'Accept' = 'application/vnd.github+json' }
    $releases = Invoke-RestMethod -Uri $uri -Headers $headers -Method Get
    $result = @()
    foreach ($release in $releases) {
        if ($release.draft) { continue }
        if ($release.prerelease -and -not $AllowPrerelease) { continue }
        $result += $release
    }
    return $result
}

function Get-Release {
    param($Config, [string]$Wanted, [switch]$AllowPrerelease)

    if ($Wanted -and $Wanted -ne 'latest') {
        $tag = $Wanted
        if ($tag -notmatch '^v') { $tag = "v$tag" }
        Initialize-Tls
        $uri = "https://api.github.com/repos/$($Config.repository)/releases/tags/$tag"
        $headers = @{ 'User-Agent' = 'FlowTrace-Updater'; 'Accept' = 'application/vnd.github+json' }
        try {
            return Invoke-RestMethod -Uri $uri -Headers $headers -Method Get
        } catch {
            $releases = @(Get-Releases -Config $Config -AllowPrerelease:$AllowPrerelease)
            foreach ($release in $releases) {
                if ($release.tag_name.TrimStart('v') -eq $Wanted) { return $release }
            }
            return $null
        }
    }

    # Wrap in @(): with a single published release, PowerShell unrolls the array on return and
    # $all would be a PSCustomObject, whose .Count does not exist (that is the "property 'Count'
    # cannot be found" failure).
    $all = @(Get-Releases -Config $Config -AllowPrerelease:$AllowPrerelease)
    if ($all.Count -eq 0) { return $null }
    return $all[0]
}

# Builds the release description from the public download URLs, so an update still works when the
# GitHub API is blocked, rate limited or behind a proxy. Only possible when the version is known.
function Get-ReleaseFromTagUrl {
    param($Config, [string]$Version)

    $clean = ([string]$Version).TrimStart('v')
    if ([string]::IsNullOrWhiteSpace($clean)) { return $null }

    $tag = "v$clean"
    $base = "https://github.com/$($Config.repository)/releases/download/$tag"
    $assets = @()
    foreach ($year in @($Config.supportedRevit)) {
        $name = ([string]$Config.assetPattern).Replace('{revit}', [string]$year).Replace('{version}', $clean)
        $assets += [pscustomobject]@{
            name                 = $name
            browser_download_url = "$base/$name"
            size                 = 0
        }
        $assets += [pscustomobject]@{
            name                 = "$name$($Config.hashAssetSuffix)"
            browser_download_url = "$base/$name$($Config.hashAssetSuffix)"
            size                 = 0
        }
    }

    return [pscustomobject]@{
        tag_name = $tag
        name     = "FlowTrace $tag"
        assets   = $assets
    }
}

function Get-ReleaseVersion($Release) {
    if ($null -eq $Release) { return $null }
    return ([string]$Release.tag_name).TrimStart('v')
}

function Get-ReleaseAsset {
    param($Release, $Config, [int]$Year)

    if ($null -eq $Release) { return $null }
    $version = Get-ReleaseVersion $Release
    $wanted = $Config.assetPattern.Replace('{revit}', [string]$Year).Replace('{version}', $version)

    foreach ($asset in $Release.assets) {
        if ($asset.name -eq $wanted) { return $asset }
    }
    foreach ($asset in $Release.assets) {
        if ($asset.name -like "*Revit$Year*.zip") { return $asset }
    }
    return $null
}

function Get-ReleaseHashAsset {
    param($Release, $Config, $Asset)
    if ($null -eq $Release -or $null -eq $Asset) { return $null }
    $suffix = [string]$Config.hashAssetSuffix
    foreach ($candidate in $Release.assets) {
        if ($candidate.name -eq ($Asset.name + $suffix)) { return $candidate }
    }
    return $null
}

function Save-RemoteFile {
    param([string]$Uri, [string]$Destination)
    Initialize-Tls
    $headers = @{ 'User-Agent' = 'FlowTrace-Updater' }
    Invoke-WebRequest -Uri $Uri -Headers $headers -OutFile $Destination -UseBasicParsing
}

# ---------------------------------------------------------------- install layout

function Get-State {
    param($Config)
    $path = Resolve-PathString $Config.statePath
    $state = [pscustomobject]@{
        schemaVersion = 1
        installed     = [pscustomobject]@{}
        previous      = [pscustomobject]@{}
    }
    if (Test-Path $path) {
        try {
            $state = Get-Content $path -Raw | ConvertFrom-Json
        } catch {
            Write-Warn "State file is unreadable and will be recreated: $path"
        }
    }
    if (-not (Test-HasProperty -Object $state -Name 'installed') -or $null -eq (Get-PropertyValue $state 'installed')) {
        $state | Add-Member -NotePropertyName installed -NotePropertyValue ([pscustomobject]@{}) -Force
    }
    if (-not (Test-HasProperty -Object $state -Name 'previous') -or $null -eq (Get-PropertyValue $state 'previous')) {
        $state | Add-Member -NotePropertyName previous -NotePropertyValue ([pscustomobject]@{}) -Force
    }
    return $state
}

function Save-State {
    param($Config, $State)
    $path = Resolve-PathString $Config.statePath
    $folder = Split-Path -Parent $path
    if (-not (Test-Path $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }
    $State | ConvertTo-Json -Depth 8 | Set-Content -Path $path -Encoding UTF8
}

function Get-InstallDir {
    param($Config, [int]$Year, [string]$Version)
    $root = Resolve-PathString $Config.installRoot
    return (Join-Path (Join-Path $root ([string]$Year)) $Version)
}

function Get-ManifestPath {
    param($Config, [int]$Year)
    $root = Resolve-PathString $Config.revitAddinsRoot
    return (Join-Path (Join-Path $root ([string]$Year)) $Config.manifestName)
}

function Write-Manifest {
    param($Config, [int]$Year, [string]$AssemblyPath, [string]$Version)

    $manifestPath = Get-ManifestPath -Config $Config -Year $Year
    $folder = Split-Path -Parent $manifestPath
    if (-not (Test-Path $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }

    $escapedAssembly = [System.Security.SecurityElement]::Escape($AssemblyPath)
    $xml = @"
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>$($Config.name) $Version</Name>
    <Assembly>$escapedAssembly</Assembly>
    <AddInId>$($Config.addinId)</AddInId>
    <FullClassName>$($Config.fullClassName)</FullClassName>
    <VendorId>FLWTRC</VendorId>
    <VendorDescription>FlowTrace - trace imported HVAC CAD into native ducts and chilled water pipes</VendorDescription>
  </AddIn>
</RevitAddIns>
"@
    Set-Content -Path $manifestPath -Value $xml -Encoding UTF8
    return $manifestPath
}

function Remove-Manifest {
    param($Config, [int]$Year)
    $manifestPath = Get-ManifestPath -Config $Config -Year $Year
    if (Test-Path $manifestPath) {
        Remove-Item -Path $manifestPath -Force
        return $true
    }
    return $false
}

# ---------------------------------------------------------------- install operations

function Install-FromZip {
    param($Config, [int]$Year, [string]$ZipPath, [string]$Version)

    $target = Get-InstallDir -Config $Config -Year $Year -Version $Version
    if (Test-Path $target) {
        Remove-Item -Path $target -Recurse -Force
    }
    New-Item -ItemType Directory -Path $target -Force | Out-Null

    $staging = Join-Path ([System.IO.Path]::GetTempPath()) ("flowtrace-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $staging -Force | Out-Null
    try {
        Expand-Archive -Path $ZipPath -DestinationPath $staging -Force

        # A zip may contain a single top level folder; flatten it.
        $items = @(Get-ChildItem -Path $staging)
        $source = $staging
        if ($items.Count -eq 1 -and $items[0].PSIsContainer) {
            $source = $items[0].FullName
        }
        Copy-Item -Path (Join-Path $source '*') -Destination $target -Recurse -Force
    } finally {
        if (Test-Path $staging) { Remove-Item -Path $staging -Recurse -Force -ErrorAction SilentlyContinue }
    }

    $assembly = Join-Path $target $Config.assemblyName
    if (-not (Test-Path $assembly)) {
        throw "Installed package is missing $($Config.assemblyName) in $target"
    }
    return $target
}

function Test-AssetHash {
    param($Release, $Config, $Asset, [string]$FilePath)

    if ($NoHashCheck) {
        Write-Skip 'Hash check skipped by request.'
        return $true
    }
    $hashAsset = Get-ReleaseHashAsset -Release $Release -Config $Config -Asset $Asset
    if ($null -eq $hashAsset) {
        Write-Warn "No $($Config.hashAssetSuffix) published for $($Asset.name); install cannot be verified."
        return $true
    }

    $hashFile = Join-Path ([System.IO.Path]::GetTempPath()) ($hashAsset.name + '.' + [Guid]::NewGuid().ToString('N'))
    try {
        Save-RemoteFile -Uri $hashAsset.browser_download_url -Destination $hashFile
        $expectedRaw = (Get-Content -Path $hashFile -Raw).Trim()
        $expected = ($expectedRaw -split '\s+')[0].ToLowerInvariant()
        $actual = (Get-FileHash -Path $FilePath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($expected -ne $actual) {
            Write-Fail "SHA-256 mismatch for $($Asset.name)"
            Write-Note "expected $expected"
            Write-Note "actual   $actual"
            return $false
        }
        Write-Ok 'SHA-256 verified.'
        return $true
    } finally {
        if (Test-Path $hashFile) { Remove-Item -Path $hashFile -Force -ErrorAction SilentlyContinue }
    }
}

function Install-Release {
    param($Config, $Release, [int[]]$Years, [switch]$IsForced)

    $state = Get-State -Config $Config
    $version = Get-ReleaseVersion $Release
    $script:Result.toVersion = $version

    foreach ($year in $Years) {
        Write-Head "Revit $year"

        $current = Get-PropertyValue $state.installed ([string]$year)
        $currentVersion = Get-PropertyValue $current 'version'
        if ($null -ne $currentVersion) {
            $script:Result.fromVersion = $currentVersion
        }

        if ($null -ne $currentVersion -and $currentVersion -eq $version -and -not $IsForced) {
            Write-Skip "$($Config.name) $version already installed."
            $script:Result.skipped += $year
            continue
        }

        $asset = Get-ReleaseAsset -Release $Release -Config $Config -Year $year
        if ($null -eq $asset) {
            Write-Warn "Release $version has no package for Revit $year."
            $script:Result.skipped += $year
            continue
        }

        $tempZip = Join-Path ([System.IO.Path]::GetTempPath()) $asset.name
        Write-Step "Downloading $($asset.name) ($([math]::Round($asset.size / 1MB, 1)) MB)"
        Save-RemoteFile -Uri $asset.browser_download_url -Destination $tempZip

        if (-not (Test-AssetHash -Release $Release -Config $Config -Asset $asset -FilePath $tempZip)) {
            Remove-Item -Path $tempZip -Force -ErrorAction SilentlyContinue
            throw "Refusing to install $($asset.name): the download did not match its published hash."
        }

        Write-Step "Installing to $(Get-InstallDir -Config $Config -Year $year -Version $version)"
        $target = Install-FromZip -Config $Config -Year $year -ZipPath $tempZip -Version $version
        Remove-Item -Path $tempZip -Force -ErrorAction SilentlyContinue

        $assembly = Join-Path $target $Config.assemblyName
        $manifest = Write-Manifest -Config $Config -Year $year -AssemblyPath $assembly -Version $version

        if ($null -ne $current) {
            $state.previous | Add-Member -NotePropertyName ([string]$year) -NotePropertyValue $current -Force
        }
        $record = [pscustomobject]@{
            version      = $version
            path         = $target
            manifest     = $manifest
            installedUtc = (Get-Date).ToUniversalTime().ToString('o')
        }
        $state.installed | Add-Member -NotePropertyName ([string]$year) -NotePropertyValue $record -Force
        Save-State -Config $Config -State $state

        Write-Ok "$($Config.name) $version ready for Revit $year."
        $script:Result.changed += $year
    }
}

function Install-FromArtifacts {
    param($Config, [int[]]$Years, [string]$Version)

    $state = Get-State -Config $Config
    foreach ($year in $Years) {
        Write-Head "Revit $year"
        $folder = Join-Path (Join-Path $script:RepoRoot 'addin\artifacts') ("Revit" + $year)
        if (-not (Test-Path $folder)) {
            Write-Warn "No build output for Revit $year ($folder). Run: tools\Build-FlowTrace.ps1 -Revit $year"
            $script:Result.skipped += $year
            continue
        }

        $target = Get-InstallDir -Config $Config -Year $year -Version $Version
        if (Test-Path $target) { Remove-Item -Path $target -Recurse -Force }
        New-Item -ItemType Directory -Path $target -Force | Out-Null
        Copy-Item -Path (Join-Path $folder '*') -Destination $target -Recurse -Force

        $assembly = Join-Path $target $Config.assemblyName
        if (-not (Test-Path $assembly)) {
            Write-Warn "Build output for Revit $year does not contain $($Config.assemblyName)."
            $script:Result.skipped += $year
            continue
        }

        $manifest = Write-Manifest -Config $Config -Year $year -AssemblyPath $assembly -Version $Version
        $current = Get-PropertyValue $state.installed ([string]$year)
        if ($null -ne $current) {
            $state.previous | Add-Member -NotePropertyName ([string]$year) -NotePropertyValue $current -Force
        }
        $record = [pscustomobject]@{
            version      = $Version
            path         = $target
            manifest     = $manifest
            installedUtc = (Get-Date).ToUniversalTime().ToString('o')
        }
        $state.installed | Add-Member -NotePropertyName ([string]$year) -NotePropertyValue $record -Force
        Save-State -Config $Config -State $state

        Write-Ok "Deployed local build $Version for Revit $year."
        $script:Result.changed += $year
    }
}

function Invoke-SourceCheck {
    # -Check with -Source: has origin/main moved since this checkout? Used by the double-click
    # updater so the Y prompt only appears when main actually has new commits.
    Write-Head 'Main check'
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
        throw 'git was not found on PATH, so --source cannot track main.'
    }
    $gitDir = Join-Path $script:RepoRoot '.git'
    if (-not (Test-Path $gitDir)) {
        throw "$($script:RepoRoot) is not a git checkout, so --source cannot track main."
    }

    Push-Location $script:RepoRoot
    try {
        Write-Step 'Fetching origin...'
        # No 2>&1 on any git call: Windows PowerShell 5.1 turns redirected native stderr into
        # terminating NativeCommandError records under $ErrorActionPreference = 'Stop' - git
        # prints normal progress ("From https://...") on stderr, which aborted the update.
        & git fetch --quiet origin
        if ($LASTEXITCODE -ne 0) {
            throw 'git fetch origin failed - check the network and that the remote is named origin.'
        }

        $head = (& git rev-parse --verify HEAD | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($head)) {
            throw 'git rev-parse HEAD failed.'
        }
        $main = (& git rev-parse --verify origin/main | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($main)) {
            throw 'origin/main was not found - does the remote have a main branch?'
        }

        $behindText = (& git rev-list --count "HEAD..$main" | Out-String).Trim()
        $behind = 0
        if ($behindText -match '^[0-9]+$') { $behind = [int]$behindText }

        $shortHead = $head.Substring(0, [Math]::Min(7, $head.Length))
        $shortMain = $main.Substring(0, [Math]::Min(7, $main.Length))
        $script:Result.fromVersion = $shortHead
        $script:Result.toVersion = $shortMain

        Write-Note "Checkout:    $shortHead"
        Write-Note "origin/main: $shortMain"
        if ($behind -gt 0) {
            Write-Ok "origin/main is $behind commit(s) ahead - an update is available."
            return $true
        }
        Write-Ok 'Your checkout already has the latest main.'
        return $false
    } finally {
        Pop-Location
    }
}

function Invoke-SourceBuild {
    param($Config, [int[]]$Years)

    $version = Get-StartupVersion
    $buildScript = Join-Path $PSScriptRoot 'Build-FlowTrace.ps1'
    if (-not (Test-Path $buildScript)) {
        throw "Missing $buildScript"
    }

    if (-not $NoPull -and (Get-Command git -ErrorAction SilentlyContinue)) {
        $gitDir = Join-Path $script:RepoRoot '.git'
        if (Test-Path $gitDir) {
            Write-Step 'Updating to origin/main (use --no-pull to build the checkout as-is).'
            Push-Location $script:RepoRoot
            try {
                # No 2>&1 - see the note in Invoke-SourceCheck (PS 5.1 + EAP Stop).
                & git fetch --quiet origin
                if ($LASTEXITCODE -ne 0) {
                    Write-Warn 'git fetch failed; building the checkout as it is.'
                } else {
                    $branch = (& git rev-parse --abbrev-ref HEAD | Out-String).Trim()
                    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($branch)) {
                        Write-Warn 'Could not read the current branch; building the checkout as it is.'
                    } else {
                        if ($branch -ne 'main') {
                            Write-Note "On branch '$branch' - switching to main."
                            & git checkout main
                            if ($LASTEXITCODE -ne 0) {
                                Write-Warn "git checkout main failed (local changes?); building '$branch' as it is."
                            } else {
                                $branch = 'main'
                            }
                        }
                        if ($branch -eq 'main') {
                            & git pull --quiet --ff-only origin main
                            if ($LASTEXITCODE -ne 0) {
                                Write-Warn 'git pull failed; building the checkout as it is.'
                            }
                        }
                    }
                }
            } finally {
                Pop-Location
            }
        }
    }

    Write-Step "Building $($Config.name) $version for Revit $($Years -join ', ')"
    # Run the build in its own process: its `exit` must not terminate this script,
    # and we need a real exit code to decide whether to deploy.
    & powershell.exe -NoProfile -NoLogo -ExecutionPolicy Bypass -File $buildScript -Revit ($Years -join ',') -Version $version
    if ($LASTEXITCODE -ne 0) {
        throw 'Build failed. Nothing was deployed.'
    }

    Install-FromArtifacts -Config $Config -Years $Years -Version $version
    $script:Result.toVersion = $version
}

function Invoke-Rollback {
    param($Config, [int[]]$Years)

    $state = Get-State -Config $Config
    foreach ($year in $Years) {
        Write-Head "Revit $year"
        $previous = Get-PropertyValue $state.previous ([string]$year)
        if ($null -eq $previous) {
            Write-Warn "No previous version recorded for Revit $year."
            $script:Result.skipped += $year
            continue
        }
        $previousVersion = Get-PropertyValue $previous 'version'
        $previousPath = Get-PropertyValue $previous 'path'
        $assembly = Join-Path $previousPath $Config.assemblyName
        if ([string]::IsNullOrWhiteSpace($previousPath) -or -not (Test-Path $assembly)) {
            Write-Warn "Previous version $previousVersion is no longer on disk ($previousPath)."
            $script:Result.skipped += $year
            continue
        }

        $current = Get-PropertyValue $state.installed ([string]$year)
        Write-Manifest -Config $Config -Year $year -AssemblyPath $assembly -Version $previousVersion | Out-Null
        $state.installed | Add-Member -NotePropertyName ([string]$year) -NotePropertyValue $previous -Force
        $state.previous | Add-Member -NotePropertyName ([string]$year) -NotePropertyValue $current -Force
        Save-State -Config $Config -State $state

        Write-Ok "Rolled back Revit $year to $previousVersion."
        $script:Result.changed += $year
    }
}

function Invoke-Uninstall {
    param($Config, [int[]]$Years)

    $state = Get-State -Config $Config
    foreach ($year in $Years) {
        Write-Head "Revit $year"
        if (Remove-Manifest -Config $Config -Year $year) {
            Write-Ok 'Manifest removed.'
        } else {
            Write-Skip 'No manifest installed.'
        }
        Remove-PropertyValue $state.installed ([string]$year)
        Remove-PropertyValue $state.previous ([string]$year)
        $script:Result.changed += $year
    }
    Save-State -Config $Config -State $state

    if ($Force) {
        $root = Resolve-PathString $Config.installRoot
        if (Test-Path $root) {
            Remove-Item -Path $root -Recurse -Force
            Write-Ok "Deleted $root"
        }
    } else {
        Write-Note 'Downloaded versions are kept. Add --force to delete them too.'
    }
}

function Invoke-Check {
    param($Config, $Release, [int[]]$Years)

    $state = Get-State -Config $Config
    $latest = Get-ReleaseVersion $Release
    $script:Result.toVersion = $latest
    Write-Head 'Version check'
    Write-Note "Published: $latest"

    $updateNeeded = $false
    foreach ($year in $Years) {
        $installed = $null
        $entry = Get-PropertyValue $state.installed ([string]$year)
        if ($null -ne $entry) { $installed = Get-PropertyValue $entry 'version' }
        if ($null -eq $installed) {
            Write-Note "Revit $year : not installed (available: $latest)"
            $updateNeeded = $true
            continue
        }
        $script:Result.fromVersion = $installed
        $comparison = Compare-VersionStrings -Left $latest -Right $installed
        if ($comparison -gt 0) {
            Write-Note "Revit $year : $installed -> $latest (update available)"
            $updateNeeded = $true
        } else {
            Write-Note "Revit $year : $installed (up to date)"
        }
    }

    if ($updateNeeded) {
        Write-Ok 'An update is available. Run update.cmd to install it.'
    } else {
        Write-Ok 'Everything is up to date.'
    }
}

function Compare-VersionStrings {
    param([string]$Left, [string]$Right)
    $leftParts = @($Left.Split('.-+') | ForEach-Object { $_ })
    $rightParts = @($Right.Split('.-+') | ForEach-Object { $_ })
    $length = [Math]::Max($leftParts.Count, $rightParts.Count)
    for ($i = 0; $i -lt $length; $i++) {
        $a = 0
        $b = 0
        if ($i -lt $leftParts.Count) { [int]::TryParse($leftParts[$i], [ref]$a) | Out-Null }
        if ($i -lt $rightParts.Count) { [int]::TryParse($rightParts[$i], [ref]$b) | Out-Null }
        if ($a -ne $b) { return ($a - $b) }
    }
    return 0
}

# ---------------------------------------------------------------- main

try {
    # Printed before anything that can fail, so a silent run is unmistakably "the script never
    # started" rather than "the script failed quietly".
    if (-not $Json) {
        Write-Host ''
        Write-Host '  FlowTrace updater' -ForegroundColor White
        Write-Host "  PowerShell $($PSVersionTable.PSVersion)   $PSCommandPath" -ForegroundColor DarkGray
    }

    if ($Help) {
        Show-Usage
        Exit-With 0
    }

    $config = Get-Config
    $requestedYears = @(ConvertTo-YearList -Values $Revit)
    $years = @(Get-RevitYears -Config $config -Requested $requestedYears)
    $script:Result.revitYears = $years

    if ($years.Count -eq 0) {
        Write-Fail 'No Revit years selected, so there is nothing to do.'
        Exit-With 3
    }

    if (-not $Json) {
        Write-Host "  repo: $($config.repository)   revit: $($years -join ', ')" -ForegroundColor DarkGray
    }

    if ($Uninstall) {
        $script:Result.action = 'uninstall'
        Invoke-Uninstall -Config $config -Years $years
        Exit-With 0
    }

    if ($Rollback) {
        $script:Result.action = 'rollback'
        Invoke-Rollback -Config $config -Years $years
        if ($script:Result.changed.Count -eq 0) { Exit-With 3 }
        Exit-With 0
    }

    if ($Check -and $Source) {
        $script:Result.action = 'check'
        if (Invoke-SourceCheck) { Exit-With 2 }
        Exit-With 0
    }

    if ($Source) {
        $script:Result.action = 'source'
        Invoke-SourceBuild -Config $config -Years $years
        Write-Head 'Done'
        Write-Note 'Restart Revit to load the new build.'
        Exit-With 0
    }

    if ($LocalZip) {
        $script:Result.action = 'local-zip'
        if (-not (Test-Path $LocalZip)) { throw "Zip not found: $LocalZip" }
        $localVersion = if ($Version -ne 'latest') { $Version } else { Get-StartupVersion }
        foreach ($year in $years) {
            Write-Head "Revit $year"
            $target = Install-FromZip -Config $config -Year $year -ZipPath (Resolve-Path $LocalZip) -Version $localVersion
            $assembly = Join-Path $target $config.assemblyName
            Write-Manifest -Config $config -Year $year -AssemblyPath $assembly -Version $localVersion | Out-Null
            $state = Get-State -Config $config
            $state.installed | Add-Member -NotePropertyName ([string]$year) -NotePropertyValue ([pscustomobject]@{
                version = $localVersion; path = $target; installedUtc = (Get-Date).ToUniversalTime().ToString('o')
            }) -Force
            Save-State -Config $config -State $state
            Write-Ok "Installed $localVersion from $LocalZip"
            $script:Result.changed += $year
        }
        Exit-With 0
    }

    Write-Step 'Looking up releases on GitHub...'
    $release = $null
    $lookupError = $null
    try {
        $release = Get-Release -Config $config -Wanted $Version -AllowPrerelease:$Prerelease
    } catch {
        $lookupError = $_
    }

    if ($null -eq $release -and $null -ne $lookupError -and $Version -and $Version -ne 'latest') {
        Write-Warn "The GitHub API could not be read: $($lookupError.Exception.Message)"
        Write-Note "Trying the public download URLs for $Version instead."
        $release = Get-ReleaseFromTagUrl -Config $config -Version $Version
    }

    if ($null -eq $release) {
        if ($null -ne $lookupError) {
            Write-Fail "Could not look up releases: $($lookupError.Exception.Message)"
            Write-Note 'Try --version <x.y.z> (skips the API), --local-zip <file> (offline), or --source.'
        } else {
            Write-Fail "No release found for '$Version' in $($config.repository)."
            Write-Note 'Publish a release first (see .github/workflows/release.yml), or use --source.'
        }
        Exit-With 1
    }
    Write-Note "Latest release: $(Get-ReleaseVersion $release)"

    if ($Check) {
        $script:Result.action = 'check'
        Invoke-Check -Config $config -Release $release -Years $years
        $state = Get-State -Config $config
        $latest = Get-ReleaseVersion $release
        $needsUpdate = $false
        foreach ($year in $years) {
            $installed = $null
            $entry = Get-PropertyValue $state.installed ([string]$year)
            if ($null -ne $entry) { $installed = Get-PropertyValue $entry 'version' }
            if ($null -eq $installed -or (Compare-VersionStrings -Left $latest -Right $installed) -gt 0) {
                $needsUpdate = $true
            }
        }
        if ($needsUpdate) { Exit-With 2 }
        Exit-With 0
    }

    $script:Result.action = 'update'
    Install-Release -Config $config -Release $release -Years $years -IsForced:$Force

    Write-Head 'Summary'
    if ($script:Result.changed.Count -gt 0) {
        Write-Ok "Updated Revit: $($script:Result.changed -join ', ')"
        Write-Note 'Restart Revit to load the new build. Running sessions are unaffected.'
    } else {
        Write-Skip 'Nothing changed - already on the latest build.'
    }
    if ($script:Result.warnings.Count -gt 0) {
        foreach ($warning in $script:Result.warnings) { Write-Warn $warning }
    }
    Write-Note "Install root: $(Resolve-PathString $config.installRoot)"
    Write-Note "Manifests:    $(Resolve-PathString $config.revitAddinsRoot)"

    if ($script:Result.changed.Count -eq 0) { Exit-With 0 }
    Exit-With 0
} catch {
    Write-Fail $_.Exception.Message
    if (-not $Json) {
        Write-Note 'If this is a network problem, check the proxy/firewall and try again.'
        Write-Note "Log: $($_.InvocationInfo.PositionMessage)"
    }
    Exit-With 1
}
