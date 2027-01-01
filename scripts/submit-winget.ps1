<#
.SYNOPSIS
    Submits or validates the WinGet package manifest for DevOps Tools Installer.

.DESCRIPTION
    Validates the local WinGet manifest files and optionally submits them to the
    official Microsoft Windows Package Manager Community Repository (microsoft/winget-pkgs).

.PARAMETER Submit
    Submits the manifest directly to microsoft/winget-pkgs using wingetcreate and GitHub auth.

.PARAMETER TestInstall
    Tests installing the package locally using the WinGet manifest.

.EXAMPLE
    .\scripts\submit-winget.ps1
    Validates the manifests.

.EXAMPLE
    .\scripts\submit-winget.ps1 -Submit
    Submits the PR to microsoft/winget-pkgs.
#>

param(
    [switch]$Submit,
    [switch]$TestInstall
)

$ErrorActionPreference = 'Stop'

$version = "3.2.0"
$manifestDir = Join-Path $PSScriptRoot "..\installer\winget\manifests\n\NotHarshhaa\DevOpsToolsInstaller\$version"

if (-not (Test-Path $manifestDir)) {
    Write-Error "Manifest directory not found at $manifestDir"
}

# The installer hash only exists once the release is published. Until then the
# manifest holds zeros; fill in the real hash and date from the GitHub release.
$installerManifest = Join-Path $manifestDir "NotHarshhaa.DevOpsToolsInstaller.installer.yaml"
$yaml = [IO.File]::ReadAllText($installerManifest)
$placeholder = '0' * 64
if ($yaml.Contains($placeholder)) {
    $release = & gh release view "v$version" --repo NotHarshhaa/DevOpsToolsInstaller --json publishedAt,assets 2>$null | ConvertFrom-Json
    $asset = $release.assets | Where-Object name -eq 'DevOpsToolsInstaller_x64_Setup.exe'
    if ($asset.digest -match '^sha256:([0-9a-f]{64})$') {
        $yaml = $yaml.Replace($placeholder, $Matches[1].ToUpper())
        $released = ([datetime]$release.publishedAt).ToUniversalTime().ToString('yyyy-MM-dd')
        $yaml = $yaml -replace '(?m)^ReleaseDate: [\d-]+', "ReleaseDate: $released"
        [IO.File]::WriteAllText($installerManifest, $yaml)
        Write-Host "Filled in the installer hash from release v$version." -ForegroundColor Green
    } elseif ($Submit -or $TestInstall) {
        Write-Error "Release v$version is not published yet, so the installer hash is unknown."
    } else {
        Write-Warning "Release v$version is not published yet. The manifest still has a placeholder hash."
    }
}

Write-Host "==> Validating WinGet manifests for NotHarshhaa.DevOpsToolsInstaller v$version..." -ForegroundColor Cyan
& winget validate --manifest $manifestDir

if ($LASTEXITCODE -ne 0) {
    Write-Error "Manifest validation failed!"
}

Write-Host " Manifest validation succeeded!" -ForegroundColor Green

if ($TestInstall) {
    Write-Host "`n==> Testing local installation via WinGet manifest..." -ForegroundColor Cyan
    & winget install --manifest $manifestDir --accept-source-agreements --accept-package-agreements
}

if ($Submit) {
    Write-Host "`n==> Submitting manifest to microsoft/winget-pkgs..." -ForegroundColor Cyan
    $ghToken = & gh auth token 2>$null
    if (-not $ghToken) {
        Write-Warning "Could not find token from gh CLI. You may be prompted for GitHub credentials."
        & wingetcreate submit $manifestDir --prtitle "New package: NotHarshhaa.DevOpsToolsInstaller version $version"
    } else {
        & wingetcreate submit $manifestDir --token $ghToken --prtitle "New package: NotHarshhaa.DevOpsToolsInstaller version $version"
    }
}
