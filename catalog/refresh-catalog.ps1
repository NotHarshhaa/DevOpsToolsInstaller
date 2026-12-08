# =====================================================================
# refresh-catalog.ps1 — keeps catalog.json fresh and trustworthy.
#
#   1. VERSION REFRESH (default): for every tool hosted on GitHub
#      Releases, queries the upstream "latest release" API and bumps
#      the catalog entry when a newer version exists. Version strings
#      are replaced literally in downloadUrl/fileName (the catalog
#      pins versions in its URLs), and the superseded version is
#      pushed onto previousVersions for the app's version switcher.
#
#   2. CHECKSUM STAMPING (-StampChanged / -StampMissing): downloads
#      the pinned artifact and writes its SHA-256 into the entry so
#      the app's hash verification actually runs. Entries whose URL
#      has no version token (always-latest redirects) are skipped —
#      a checksum for a moving target would be wrong.
#
# Requires pwsh 7+ (System.Text.Json). Authentication:
#   set GITHUB_TOKEN to raise the GitHub API rate limit.
#
# Usage:
#   .\refresh-catalog.ps1                                  # refresh versions
#   .\refresh-catalog.ps1 -StampChanged                    # + checksums for changed tools
#   .\refresh-catalog.ps1 -StampMissing                    # backfill checksums (one-off)
#   .\refresh-catalog.ps1 -Ids kubectl,terraform -StampChanged
#   .\refresh-catalog.ps1 -Sign                            # re-sign after changes
# =====================================================================
[CmdletBinding()]
param(
    [string]$Ids = "",
    [switch]$StampChanged,
    [switch]$StampMissing,
    [switch]$Sign,
    [int]$MaxHistory = 6,
    [string]$KeyPath = ""
)

$ErrorActionPreference = "Stop"
if ($PSVersionTable.PSVersion.Major -lt 7) {
    throw "Please run with pwsh 7+ (System.Text.Json is required)."
}

$catalogPath = Join-Path $PSScriptRoot "catalog.json"
$toolFilter = if ($Ids) { $Ids.Split(',', [System.StringSplitOptions]::TrimEntries) } else { @() }

function Write-Catalog([System.Text.Json.Nodes.JsonNode]$root) {
    # Match the committed format: 2-space indent, UTF-8 no BOM, LF endings.
    $options = [System.Text.Json.JsonSerializerOptions]::new()
    $options.WriteIndented = $true
    # Keep non-ASCII glyphs (iconGlyph) and characters like & unescaped so the
    # rewritten file matches the committed format byte-for-byte when unchanged.
    $options.Encoder = [System.Text.Encodings.Web.JavaScriptEncoder]::UnsafeRelaxedJsonEscaping
    $text = $root.ToJsonString($options).Replace("`r`n", "`n")
    # Restore raw characters for escaped code points (iconGlyph glyphs, &, +, ')
    # so an unchanged catalog rewrites byte-for-byte identical to the committed file.
    $text = [regex]::Replace($text, '(?<!\\)\\u([0-9a-fA-F]{4})', {
        param($m) [char][Convert]::ToInt32($m.Groups[1].Value, 16)
    })
    [IO.File]::WriteAllText($catalogPath, $text, [System.Text.UTF8Encoding]::new($false))
}

function Get-CleanVersion([string]$tag) {
    if ($tag -match '^\d{8}-') { return $tag.Trim() } # e.g. wezterm
    # Strip prefixes before slash or @ (e.g. kustomize/v5.8.3, core@13.3.1)
    $v = $tag -replace '^[a-zA-Z0-9_\-\.]+[/@]', ''
    # Strip leading 'v' or tool name prefix like 'jq-'
    $v = $v -replace '^[a-zA-Z\-]+(?=\d)', ''
    return $v.Trim()
}

function Find-GitHubWindowsAsset($release, [string]$currentFileName, [string]$id) {
    if (-not $release.assets) { return $null }
    
    # Specific per-tool heuristics
    switch ($id) {
        'git' {
            $a = $release.assets | Where-Object { $_.name -match '64-bit\.exe$' -and $_.name -notmatch 'Portable' } | Select-Object -First 1
            if ($a) { return $a }
        }
        'sops' {
            $a = $release.assets | Where-Object { $_.name -match '(?:exe|amd64\.exe)$' -and $_.name -notmatch 'darwin|linux' } | Select-Object -First 1
            if ($a) { return $a }
        }
        'insomnia' {
            $a = $release.assets | Where-Object { $_.name -match '\.exe$' -and $_.name -notmatch 'nsis' } | Select-Object -First 1
            if ($a) { return $a }
        }
        'kustomize' {
            $a = $release.assets | Where-Object { $_.name -match 'windows_amd64\.(?:zip|tar\.gz)$' } | Select-Object -First 1
            if ($a) { return $a }
        }
        'helmfile' {
            $a = $release.assets | Where-Object { $_.name -match 'windows_amd64\.(?:zip|tar\.gz)$' } | Select-Object -First 1
            if ($a) { return $a }
        }
        'eza' {
            $a = $release.assets | Where-Object { $_.name -match 'windows.*gnu\.(?:zip|tar\.gz)$' } | Select-Object -First 1
            if ($a) { return $a }
        }
        'linkerd' {
            $a = $release.assets | Where-Object { $_.name -match 'windows\.exe$|windows-amd64\.exe$' } | Select-Object -First 1
            if ($a) { return $a }
        }
    }

    # General matching for Windows 64-bit binaries / archives
    $nonWindowsOs = 'linux|darwin|openbsd|freebsd|netbsd|android|ios|macos|apple|solaris'
    $nonX64Arch = 'arm64|aarch64|ia32|386|i386|x86\.|armv'
    $metadataExt = '\.blockmap$|\.sha256$|\.sha512$|\.sig$|\.pem$|\.asc$|\.yml$|\.yaml$|\.txt$|\.json$|\.sbom'

    $candidates = @($release.assets | Where-Object {
        $_.name -notmatch $nonWindowsOs -and
        $_.name -notmatch $nonX64Arch -and
        $_.name -notmatch $metadataExt -and
        ($_.name -match 'windows|win64|_win_|win-x64|x86_64-pc-windows|\.exe$|\.msi$' -or
         ($currentFileName -match 'windows' -and $_.name -match 'windows'))
    })

    # If currentFileName had 'windows', candidate must have 'windows' or 'win'
    if ($currentFileName -match 'windows|_win_|win64') {
        $winCandidates = @($candidates | Where-Object { $_.name -match 'windows|_win_|win64|win-x64' })
        if ($winCandidates.Count -gt 0) { $candidates = $winCandidates }
    }

    # Prefer explicit x64/amd64 if multiple
    $x64 = @($candidates | Where-Object { $_.name -match 'amd64|x86_64|x64|win64' })
    if ($x64.Count -gt 0) { $candidates = $x64 }

    # Prefer matching extension (.exe, .zip, .msi, .tar.gz)
    $curExt = if ($currentFileName -match '\.tar\.gz$') { '.tar.gz' } else { [IO.Path]::GetExtension($currentFileName) }
    $matchExt = @($candidates | Where-Object { $_.name.EndsWith($curExt, [System.StringComparison]::OrdinalIgnoreCase) })
    if ($matchExt.Count -gt 0) { $candidates = $matchExt }

    # Keep the same Rust toolchain flavour (ripgrep ships -msvc and -gnu).
    foreach ($flavour in 'msvc', 'gnu') {
        if ($currentFileName -match "-$flavour") {
            $sameFlavour = @($candidates | Where-Object { $_.name -match "-$flavour" })
            if ($sameFlavour.Count -gt 0) { $candidates = $sameFlavour }
        }
    }

    # If still multiple candidates, find the one closest to currentFileName
    if ($candidates.Count -gt 1) {
        if ($currentFileName -match 'setup') {
            $setupMatch = $candidates | Where-Object { $_.name -match 'setup' -and $_.name -notmatch 'airgap' } | Select-Object -First 1
            if ($setupMatch) { return $setupMatch }
        }
        $nonAirgap = @($candidates | Where-Object { $_.name -notmatch 'airgap|offline' })
        if ($nonAirgap.Count -gt 0) { return $nonAirgap[0] }
        return $candidates[0]
    }
    if ($candidates.Count -eq 1) { return $candidates[0] }

    return $null
}

function Get-GitHubRepoFromUrl([string]$url) {
    if ($url -match 'github\.com/([^/]+)/([^/]+)/releases') {
        return @{ Owner = $Matches[1]; Repo = $Matches[2] }
    }
    return $null
}

function Get-ReleaseNotesJson([string]$owner, [string]$repo, [string]$token) {
    if (Get-Command gh -ErrorAction SilentlyContinue) {
        try {
            $json = gh api "/repos/$owner/$repo/releases/latest" 2>$null
            if ($LASTEXITCODE -eq 0 -and $json) {
                return ($json | ConvertFrom-Json)
            }
        } catch {}
    }

    $headers = @{
        'User-Agent' = 'DevOpsToolsInstaller-catalog-bot'
        'Accept'     = 'application/vnd.github+json'
    }
    if ($token) { $headers['Authorization'] = "Bearer $token" }

    try {
        return Invoke-RestMethod -Uri "https://api.github.com/repos/$owner/$repo/releases/latest" `
            -Headers $headers -TimeoutSec 20
    } catch {
        Write-Warning "  upstream check failed for $($owner)/$($repo): $($_.Exception.Message)"
        return $null
    }
}

function Set-ToolVersionHistory($tool, [string]$newVersion, [int]$maxHistory) {
    # Tools may have no previousVersions array yet (e.g. doctl) — read it
    # defensively instead of crashing the whole refresh run.
    $history = @()
    if ($null -ne $tool['previousVersions']) {
        $history = @($tool['previousVersions'].AsArray() | ForEach-Object { [string]$_ })
    }
    # Build an explicit JsonArray: PowerShell cannot bind a multi-element
    # object[] to the JsonObject indexer ("Unable to index into an object of
    # type JsonObject"), which silently aborted whole refresh runs.
    $array = [System.Text.Json.Nodes.JsonArray]::new()
    foreach ($v in (@($newVersion) + $history | Select-Object -Unique | Select-Object -First $maxHistory)) {
        [void]$array.Add([System.Text.Json.Nodes.JsonValue]::Create([string]$v))
    }
    $tool['previousVersions'] = $array
}

function Get-ArtifactSha256([string]$url) {
    $tmp = New-Item -ItemType Directory -Force -Path (Join-Path ([IO.Path]::GetTempPath()) "dti-stamp")
    $file = Join-Path $tmp.FullName ([IO.Path]::GetFileName(([uri]$url).LocalPath))
    try {
        Invoke-WebRequest -Uri $url -OutFile $file -UseBasicParsing -TimeoutSec 600 | Out-Null
        return (Get-FileHash -Path $file -Algorithm SHA256).Hash.ToLower()
    } catch {
        Write-Warning "  checksum stamp failed: $($_.Exception.Message)"
        return $null
    } finally {
        if (Test-Path $file) { Remove-Item $file -Force -ErrorAction SilentlyContinue }
    }
}

function Get-GitHubHeaders {
    $headers = @{
        'User-Agent' = 'DevOpsToolsInstaller-catalog-bot'
        'Accept'     = 'application/vnd.github+json'
    }
    if ($script:token) { $headers['Authorization'] = "Bearer $script:token" }
    return $headers
}

function Get-GitHubLatestTag([string]$repo, [string]$tagPrefix = '') {
    # Latest non-draft, non-prerelease tag of a repo, optionally constrained
    # to a tag prefix (monorepos such as Azure/azure-cli tag several products).
    try {
        if (-not $tagPrefix) {
            $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/latest" -Headers (Get-GitHubHeaders) -TimeoutSec 20
            return [string]$rel.tag_name
        }
        $rels = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases?per_page=30" -Headers (Get-GitHubHeaders) -TimeoutSec 20
        $match = $rels | Where-Object { -not $_.draft -and -not $_.prerelease -and $_.tag_name.StartsWith($tagPrefix) } | Select-Object -First 1
        return [string]$match.tag_name
    } catch {
        Write-Warning "  GitHub lookup failed for $($repo): $($_.Exception.Message)"
        return $null
    }
}

function Get-GitHubAssetDigest([string]$url) {
    # GitHub publishes a SHA-256 digest for every release asset, so pinned
    # GitHub downloads can be stamped without downloading the artifact.
    if ($url -notmatch 'github\.com/([^/]+)/([^/]+)/releases/download/([^/]+)/([^/?#]+)$') { return $null }
    $owner = $Matches[1]; $repo = $Matches[2]
    $tag = [uri]::UnescapeDataString($Matches[3]); $name = [uri]::UnescapeDataString($Matches[4])
    try {
        $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/$owner/$repo/releases/tags/$([uri]::EscapeDataString($tag))" `
            -Headers (Get-GitHubHeaders) -TimeoutSec 20
        $asset = $rel.assets | Where-Object { $_.name -eq $name } | Select-Object -First 1
        if ($asset -and $asset.digest -match '^sha256:([0-9a-f]{64})$') { return $Matches[1] }
    } catch {}
    return $null
}

function Test-UrlAvailable([string]$url) {
    try {
        $resp = Invoke-WebRequest -Uri $url -Method Head -MaximumRedirection 10 -TimeoutSec 30 -UseBasicParsing
        return [int]$resp.StatusCode -lt 400
    } catch {
        # Some CDNs stall or reject HEAD; ask for the first byte instead.
        try {
            $resp = Invoke-WebRequest -Uri $url -Headers @{ Range = 'bytes=0-0' } -MaximumRedirection 10 -TimeoutSec 60 -UseBasicParsing
            return [int]$resp.StatusCode -lt 400
        } catch {
            return $false
        }
    }
}

function Get-ChecksumFromSums([string]$sumsUrl, [string]$fileName) {
    try {
        $sums = [string](Invoke-RestMethod -Uri $sumsUrl -TimeoutSec 20)
        foreach ($line in $sums -split "`n") {
            if ($line -match '^([0-9a-fA-F]{64})\s+\*?(.+?)\s*$' -and $Matches[2] -eq $fileName) {
                return $Matches[1].ToLower()
            }
        }
    } catch {}
    return $null
}

# ── Vendor feeds ────────────────────────────────────────────────────
# Tools that are not version-pinned GitHub release assets. Each feed
# returns @{ Version = ...; Url = ...; FileName = ...; Sha256 = ... }
# (only Version is required; omitted keys leave the entry unchanged) or
# $null when the vendor could not be reached. A new pinned Url is only
# applied after a HEAD request proves it exists.
$VendorFeeds = [ordered]@{
    'golang' = {
        $rel = (Invoke-RestMethod -Uri 'https://go.dev/dl/?mode=json' -TimeoutSec 20) | Where-Object stable | Select-Object -First 1
        $file = $rel.files | Where-Object { $_.os -eq 'windows' -and $_.arch -eq 'amd64' -and $_.kind -eq 'installer' } | Select-Object -First 1
        @{ Version = ($rel.version -replace '^go', ''); Url = "https://go.dev/dl/$($file.filename)"; FileName = $file.filename; Sha256 = $file.sha256 }
    }
    'nodejs' = {
        # Newest LTS line: what most teams standardise on.
        $rel = (Invoke-RestMethod -Uri 'https://nodejs.org/dist/index.json' -TimeoutSec 20) |
            Where-Object { $_.lts -and $_.version -notmatch '-' -and $_.files -contains 'win-x64-msi' } | Select-Object -First 1
        $v = $rel.version -replace '^v', ''
        $file = "node-v$v-x64.msi"
        @{ Version = $v; Url = "https://nodejs.org/dist/v$v/$file"; FileName = $file
           Sha256 = (Get-ChecksumFromSums "https://nodejs.org/dist/v$v/SHASUMS256.txt" $file) }
    }
    'python' = { Get-PythonFeed }
    'ansible' = { Get-PythonFeed }
    'rust' = {
        $toml = [string](Invoke-RestMethod -Uri 'https://static.rust-lang.org/rustup/release-stable.toml' -TimeoutSec 20)
        if ($toml -match "(?m)^version\s*=\s*'([^']+)'") { @{ Version = $Matches[1] } }
    }
    'vscode' = { @{ Version = [string](Invoke-RestMethod -Uri 'https://update.code.visualstudio.com/api/releases/stable' -TimeoutSec 20)[0] } }
    'docker-desktop' = {
        $html = [string](Invoke-WebRequest -Uri 'https://docs.docker.com/desktop/release-notes/' -UseBasicParsing -TimeoutSec 30).Content
        $versions = [regex]::Matches($html, '>(4\.\d+\.\d+)<') | ForEach-Object { [version]$_.Groups[1].Value } | Sort-Object -Descending
        if ($versions) { @{ Version = [string]$versions[0] } }
    }
    'gcloud-cli' = { @{ Version = [string](Invoke-RestMethod -Uri 'https://dl.google.com/dl/cloudsdk/channels/rapid/components-2.json' -TimeoutSec 30).version } }
    'azure-cli' = {
        $tag = Get-GitHubLatestTag 'Azure/azure-cli' 'azure-cli-'
        if ($tag) { @{ Version = ($tag -replace '^azure-cli-', '') } }
    }
    'awscli' = {
        $tags = Invoke-RestMethod -Uri 'https://api.github.com/repos/aws/aws-cli/tags?per_page=20' -Headers (Get-GitHubHeaders) -TimeoutSec 20
        $v = $tags.name | Where-Object { $_ -match '^2\.\d+\.\d+$' } | Sort-Object { [version]$_ } -Descending | Select-Object -First 1
        if ($v) { @{ Version = $v } }
    }
    'oci-cli'  = { $t = Get-GitHubLatestTag 'oracle/oci-cli'; if ($t) { @{ Version = ($t -replace '^v', '') } } }
    'minikube' = { $t = Get-GitHubLatestTag 'kubernetes/minikube'; if ($t) { @{ Version = ($t -replace '^v', '') } } }
    'skaffold' = { $t = Get-GitHubLatestTag 'GoogleContainerTools/skaffold'; if ($t) { @{ Version = ($t -replace '^v', '') } } }
    'dbeaver'  = { $t = Get-GitHubLatestTag 'dbeaver/dbeaver'; if ($t) { @{ Version = $t } } }
    'kind' = {
        $t = Get-GitHubLatestTag 'kubernetes-sigs/kind'
        if ($t) { @{ Version = ($t -replace '^v', ''); Url = "https://kind.sigs.k8s.io/dl/$t/kind-windows-amd64" } }
    }
    'pulumi' = {
        $t = Get-GitHubLatestTag 'pulumi/pulumi'
        if ($t) { @{ Version = ($t -replace '^v', ''); Url = "https://get.pulumi.com/releases/sdk/pulumi-$t-windows-x64.zip" } }
    }
    'grafana' = {
        $t = Get-GitHubLatestTag 'grafana/grafana'
        if ($t) {
            $v = $t -replace '^v', ''
            $pkg = (Invoke-RestMethod -Uri "https://grafana.com/api/downloads/grafana/versions/$v/packages" -TimeoutSec 20).items |
                Where-Object { $_.url -match 'windows_amd64\.msi$' } | Select-Object -First 1
            if ($pkg) { @{ Version = $v; Url = $pkg.url; FileName = 'grafana-windows-amd64.msi'; Sha256 = $pkg.sha256 } }
        }
    }
    'sublime-text' = {
        $build = [string](Invoke-RestMethod -Uri 'https://www.sublimetext.com/updates/4/stable_update_check' -TimeoutSec 20).latest_version
        $file = "sublime_text_build_${build}_x64_setup.exe"
        @{ Version = $build; Url = "https://download.sublimetext.com/$file"; FileName = $file }
    }
    'gitlab-cli' = {
        $rel = (Invoke-RestMethod -Uri 'https://gitlab.com/api/v4/projects/gitlab-org%2Fcli/releases?per_page=1' -TimeoutSec 20) | Select-Object -First 1
        $v = $rel.tag_name -replace '^v', ''
        $link = $rel.assets.links | Where-Object { $_.name -match 'windows_(amd64|x86_64)\.zip$' } | Select-Object -First 1
        if ($link) { @{ Version = $v; Url = $link.url } }
    }
    'putty' = {
        try {
            Invoke-WebRequest -Uri 'https://the.earth.li/~sgtatham/putty/latest/' -MaximumRedirection 0 -UseBasicParsing -TimeoutSec 20 -ErrorAction Stop | Out-Null
        } catch {
            $loc = [string]$_.Exception.Response.Headers.Location
            if ($loc -match '/putty/([0-9.]+)/') { @{ Version = $Matches[1] } }
        }
    }
}

function Get-PythonFeed {
    # Newest Python release that still ships a Windows installer
    # (security-only branches publish source tarballs only).
    $cycles = Invoke-RestMethod -Uri 'https://endoflife.date/api/python.json' -TimeoutSec 20
    foreach ($c in $cycles | Select-Object -First 3) {
        $v = [string]$c.latest
        $file = "python-$v-amd64.exe"
        $url = "https://www.python.org/ftp/python/$v/$file"
        if (Test-UrlAvailable $url) { return @{ Version = $v; Url = $url; FileName = $file } }
    }
    return $null
}

$root = [System.Text.Json.Nodes.JsonNode]::Parse([IO.File]::ReadAllText($catalogPath))
$token = $env:GITHUB_TOKEN
if (-not $token) {
    try {
        $ghToken = (gh auth token 2>$null)
        if ($LASTEXITCODE -eq 0 -and $ghToken) { $token = $ghToken.Trim() }
    } catch {}
}
$updated = @()
$stamped = @()
$index = -1

foreach ($tool in $root.AsArray()) {
    $index++
    $id = [string]$tool['id']
    if ($toolFilter.Count -gt 0 -and $id -notin $toolFilter) { continue }

    $url = [string]$tool['downloadUrl']
    $oldVersion = [string]$tool['version']
    $currentFileName = [string]$tool['fileName']

    # ── 1. JetBrains Tools (IntelliJ IDEA, PyCharm) ──────────────
    if ($id -in @('intellij-idea-community', 'pycharm-community')) {
        $code = if ($id -eq 'intellij-idea-community') { 'IIU' } else { 'PCP' }
        $product = if ($id -eq 'intellij-idea-community') { 'idea' } else { 'python' }
        $prefix = if ($id -eq 'intellij-idea-community') { 'idea' } else { 'pycharm' }
        try {
            $jbRes = Invoke-RestMethod -Uri "https://data.services.jetbrains.com/products/releases?code=$code&latest=true&type=release" -TimeoutSec 15
            $rel = $jbRes.$code[0]
            if ($rel -and $rel.version) {
                $newVersion = [string]$rel.version
                if ($newVersion -ne $oldVersion) {
                    Write-Host "[bump-jetbrains] $id : $oldVersion -> $newVersion"
                    $tool['version'] = $newVersion
                    $newFileName = "$prefix-$newVersion.exe"
                    $newUrl = "https://download.jetbrains.com/$product/$newFileName"
                    $tool['downloadUrl'] = $newUrl
                    $tool['fileName'] = $newFileName
                    try {
                        $shaResp = (Invoke-RestMethod -Uri "$newUrl.sha256" -TimeoutSec 10).Split(' ')[0].Trim().ToLower()
                        if ($shaResp.Length -eq 64) {
                            $tool['sha256'] = $shaResp
                            $stamped += $id
                        }
                    } catch {
                        $tool['sha256'] = ""
                    }
                    Set-ToolVersionHistory $tool $newVersion $MaxHistory
                    $updated += "$id ($oldVersion -> $newVersion)"
                }
            }
        } catch {
            Write-Warning "  JetBrains check failed for $($id): $($_.Exception.Message)"
        }
        continue
    }

    # ── 1b. Vendor feeds (non-GitHub CDNs, language runtimes) ─────
    if ($VendorFeeds.Contains($id)) {
        $feed = $null
        try { $feed = & $VendorFeeds[$id] } catch {
            Write-Warning "  vendor feed failed for $($id): $($_.Exception.Message)"
        }
        $feed = @($feed) | Where-Object { $_ -is [hashtable] } | Select-Object -First 1
        if ($feed -and $feed.Version -and $feed.Version -ne $oldVersion) {
            $isOlder = $false
            try { if ([version]$feed.Version -le [version]$oldVersion) { $isOlder = $true } } catch {}
            if ($isOlder) { continue }

            if ($feed.Url -and $feed.Url -ne $url -and -not (Test-UrlAvailable $feed.Url)) {
                Write-Warning "[skip] $id : $($feed.Version) announced but $($feed.Url) is not downloadable yet."
                continue
            }
            Write-Host "[bump-vendor] $id : $oldVersion -> $($feed.Version)"
            $tool['version'] = [string]$feed.Version
            if ($feed.Url) { $tool['downloadUrl'] = [string]$feed.Url }
            if ($feed.FileName) { $tool['fileName'] = [string]$feed.FileName }
            # A pinned URL gets the vendor checksum (or none); an always-latest
            # URL keeps none — a checksum for a moving target would be wrong.
            $tool['sha256'] = if ($feed.Sha256) { ([string]$feed.Sha256).ToLower() } else { "" }
            if ($feed.Sha256) { $stamped += $id }
            Set-ToolVersionHistory $tool ([string]$feed.Version) $MaxHistory
            $updated += "$id ($oldVersion -> $($feed.Version))"
        }
        continue
    }

    # ── 2. HashiCorp Tools (terraform, packer, vault, consul, nomad, vagrant) ──
    if ($url -match 'releases\.hashicorp\.com/([^/]+)/') {
        $hcTool = $Matches[1]
        try {
            $hcRes = Invoke-RestMethod -Uri "https://api.releases.hashicorp.com/v1/releases/$hcTool/latest" -TimeoutSec 15
            if ($hcRes -and $hcRes.version) {
                $newVersion = [string]$hcRes.version
                if ($newVersion -ne $oldVersion) {
                    Write-Host "[bump-hashicorp] $id : $oldVersion -> $newVersion"
                    $tool['version'] = $newVersion
                    $ext = if ($id -eq 'vagrant') { 'msi' } else { 'zip' }
                    $tool['downloadUrl'] = "https://releases.hashicorp.com/$hcTool/$newVersion/${hcTool}_${newVersion}_windows_amd64.$ext"
                    $tool['fileName'] = "${hcTool}_windows_amd64.$ext"
                    try {
                        $sums = Invoke-RestMethod -Uri "https://releases.hashicorp.com/$hcTool/$newVersion/${hcTool}_${newVersion}_SHA256SUMS" -TimeoutSec 10
                        $match = ($sums -split "`n") | Where-Object { $_ -match "windows_amd64\.$ext" }
                        if ($match -match '^([0-9a-fA-F]{64})') {
                            $tool['sha256'] = $Matches[1].ToLower()
                            $stamped += $id
                        }
                    } catch {
                        $tool['sha256'] = ""
                    }
                    Set-ToolVersionHistory $tool $newVersion $MaxHistory
                    $updated += "$id ($oldVersion -> $newVersion)"
                }
            }
        } catch {
            Write-Warning "  HashiCorp check failed for $($id): $($_.Exception.Message)"
        }
        continue
    }

    # ── 3. Kubernetes kubectl ───────────────────────────────────────
    if ($id -eq 'kubectl') {
        try {
            $latestK8s = (Invoke-RestMethod -Uri "https://dl.k8s.io/release/stable.txt" -TimeoutSec 15).Trim()
            $newVersion = $latestK8s -replace '^v', ''
            if ($newVersion -ne $oldVersion) {
                Write-Host "[bump-k8s] kubectl : $oldVersion -> $newVersion"
                $tool['version'] = $newVersion
                $tool['downloadUrl'] = "https://dl.k8s.io/release/$latestK8s/bin/windows/amd64/kubectl.exe"
                try {
                    $sha = (Invoke-RestMethod -Uri "https://dl.k8s.io/release/$latestK8s/bin/windows/amd64/kubectl.exe.sha256" -TimeoutSec 10).Trim().ToLower()
                    if ($sha.Length -eq 64) {
                        $tool['sha256'] = $sha
                        $stamped += $id
                    }
                } catch {
                    $tool['sha256'] = ""
                }
                Set-ToolVersionHistory $tool $newVersion $MaxHistory
                $updated += "$id ($oldVersion -> $newVersion)"
            }
        } catch {
            Write-Warning "  Kubectl check failed: $($_.Exception.Message)"
        }
        continue
    }

    # ── 4. Helm ────────────────────────────────────────────────────
    if ($id -eq 'helm') {
        try {
            $headers = @{
                'User-Agent' = 'DevOpsToolsInstaller-catalog-bot'
                'Accept'     = 'application/vnd.github+json'
            }
            if ($token) { $headers['Authorization'] = "Bearer $token" }
            $helmRel = Invoke-RestMethod -Uri "https://api.github.com/repos/helm/helm/releases/latest" -Headers $headers -TimeoutSec 15
            if ($helmRel -and $helmRel.tag_name) {
                $newVersion = $helmRel.tag_name -replace '^v', ''
                if ($newVersion -ne $oldVersion) {
                    Write-Host "[bump-helm] helm : $oldVersion -> $newVersion"
                    $tool['version'] = $newVersion
                    $tool['downloadUrl'] = "https://get.helm.sh/helm-v$newVersion-windows-amd64.zip"
                    try {
                        $sha = (Invoke-RestMethod -Uri "https://get.helm.sh/helm-v$newVersion-windows-amd64.zip.sha256" -TimeoutSec 10).Trim().ToLower()
                        if ($sha.Length -eq 64) {
                            $tool['sha256'] = $sha
                            $stamped += $id
                        }
                    } catch {
                        $tool['sha256'] = ""
                    }
                    Set-ToolVersionHistory $tool $newVersion $MaxHistory
                    $updated += "$id ($oldVersion -> $newVersion)"
                }
            }
        } catch {
            Write-Warning "  Helm check failed: $($_.Exception.Message)"
        }
        continue
    }

    # ── 5. Version refresh (GitHub-hosted tools) ────────────────────
    $repo = Get-GitHubRepoFromUrl $url
    if ($repo) {
        $release = Get-ReleaseNotesJson $repo.Owner $repo.Repo $token
        if ($release -and $release.tag_name) {
            $newVersion = Get-CleanVersion $release.tag_name
            $isOlder = $false
            try {
                if ([version]$newVersion -le [version]$oldVersion) { $isOlder = $true }
            } catch {
                if ($newVersion -eq $oldVersion) { $isOlder = $true }
            }

            if (-not $isOlder -and $newVersion -ne $oldVersion) {
                # An explicit versionTemplate is the source of truth for the
                # artifact shape (e.g. PowerShell ships .msi and .zip).
                $template = [string]$tool['versionTemplate']
                $winAsset = $null
                if ($template) {
                    $templUrl = $template.Replace('{version}', $newVersion)
                    $templName = [IO.Path]::GetFileName(([uri]$templUrl).LocalPath)
                    $winAsset = $release.assets | Where-Object { $_.browser_download_url -eq $templUrl -or $_.name -eq $templName } | Select-Object -First 1
                }
                if ($template -and -not $winAsset) {
                    Write-Warning "[skip] $id : $newVersion has no asset matching versionTemplate ($templName) — keeping $oldVersion."
                    continue
                }
                if (-not $winAsset) {
                    $winAsset = Find-GitHubWindowsAsset $release $currentFileName $id
                }
                if ($winAsset) {
                    Write-Host "[bump-asset] $id : $oldVersion -> $newVersion ($($winAsset.name))"
                    $tool['version'] = $newVersion
                    $tool['downloadUrl'] = $winAsset.browser_download_url
                    # Binaries copied to Tools\bin keep their clean command
                    # name (kubeseal.exe) instead of the release asset name.
                    $keepName = ([string]$tool['kind']) -eq 'binary' -and
                        -not $currentFileName.Contains($oldVersion) -and
                        $currentFileName -ne [IO.Path]::GetFileName(([uri]$url).LocalPath)
                    if (-not $keepName) { $tool['fileName'] = $winAsset.name }
                    $tool['sha256'] = if ($winAsset.digest -match '^sha256:([0-9a-f]{64})$') { $Matches[1] } else { "" }
                    if ([string]$tool['sha256']) { $stamped += $id }
                    Set-ToolVersionHistory $tool $newVersion $MaxHistory
                    $updated += "$id ($oldVersion -> $newVersion)"
                }
                elseif ($url.Contains($oldVersion)) {
                    Write-Host "[bump] $id : $oldVersion -> $newVersion"
                    $tool['version'] = $newVersion
                    $tool['downloadUrl'] = $url.Replace($oldVersion, $newVersion)
                    $tool['fileName'] = ([string]$tool['fileName']).Replace($oldVersion, $newVersion)
                    $tool['sha256'] = ""
                    Set-ToolVersionHistory $tool $newVersion $MaxHistory
                    $updated += "$id ($oldVersion -> $newVersion)"
                }
                elseif ($url -match '/releases/latest/(?:download/)?' -or $url -match 'aka\.ms|dl\.k8s\.io|kind\.sigs\.k8s\.io') {
                    Write-Host "[bump-latest] $id : $oldVersion -> $newVersion (URL serves the latest channel)"
                    $tool['version'] = $newVersion
                    Set-ToolVersionHistory $tool $newVersion $MaxHistory
                    $updated += "$id ($oldVersion -> $newVersion)"
                }
                else {
                    Write-Warning "[skip] $id : newer version $newVersion found but URL does not pin the version — manual update required."
                }
            }
        }
    }

    # ── 2. Checksum stamping ───────────────────────────────────────
    $shouldStamp = $false
    if ($StampChanged -and $updated -like "$id *") { $shouldStamp = $true }
    if ($StampMissing -and [string]::IsNullOrEmpty([string]$tool['sha256'])) { $shouldStamp = $true }

    # GitHub-hosted, version-pinned artifacts: stamp from the published asset
    # digest whenever the checksum is missing — one API call, no download.
    if ([string]::IsNullOrEmpty([string]$tool['sha256'])) {
        $digest = Get-GitHubAssetDigest ([string]$tool['downloadUrl'])
        if ($digest) {
            $tool['sha256'] = $digest
            $stamped += $id
            $shouldStamp = $false
        }
    }

    if ($shouldStamp) {
        $currentUrl = [string]$tool['downloadUrl']
        # Only stamp URLs pinned to a version; always-latest redirects drift.
        if ($currentUrl -match '\d+\.\d+' -and $currentUrl -notmatch 'latest|aka\.ms|/rapid/') {
            Write-Host "[hash] $id : computing SHA-256..."
            $hash = Get-ArtifactSha256 $currentUrl
            if ($hash) {
                $tool['sha256'] = $hash
                $stamped += $id
            }
        } elseif ($StampMissing) {
            Write-Host "[skip] $id : URL is not version-pinned; checksum omitted."
        }
    }
}

Write-Catalog $root

Write-Host ""
if ($updated.Count -gt 0) {
    Write-Host "Updated $($updated.Count) tool(s):"
    $updated | ForEach-Object { Write-Host "  - $_" }
} else {
    Write-Host "Catalog is already up to date."
}
if ($stamped.Count -gt 0) {
    Write-Host "Stamped checksums for $($stamped.Count) tool(s): $($stamped -join ', ')"
}

if (($updated.Count -gt 0 -or $stamped.Count -gt 0) -and $Sign) {
    & (Join-Path $PSScriptRoot "sign-catalog.ps1") -KeyPath $KeyPath
}
