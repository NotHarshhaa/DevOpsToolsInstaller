param(
    [string]$Tag = "v3.2.0",
    [string]$AssetsDir = "release_assets",
    [string]$OutputFile = "release_notes.md"
)

$setupHash = "N/A"
$msiHash = "N/A"
$x64Hash = "N/A"
$arm64Hash = "N/A"

$setupFile = Get-ChildItem -Path "$AssetsDir" -Filter "*Setup*.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
if ($setupFile) {
    $setupHash = (Get-FileHash -Path $setupFile.FullName -Algorithm SHA256).Hash.ToLower()
}
$msiFile = Get-ChildItem -Path "$AssetsDir" -Filter "*x64*.msi" -ErrorAction SilentlyContinue | Select-Object -First 1
if ($msiFile) {
    $msiHash = (Get-FileHash -Path $msiFile.FullName -Algorithm SHA256).Hash.ToLower()
}
# Filter with Where-Object: -Exclude returns nothing when -Path is a plain folder.
$x64File = Get-ChildItem -Path "$AssetsDir" -Filter "*x64*.exe" -ErrorAction SilentlyContinue | Where-Object Name -NotLike "*Setup*" | Select-Object -First 1
if ($x64File) {
    $x64Hash = (Get-FileHash -Path $x64File.FullName -Algorithm SHA256).Hash.ToLower()
}
$arm64File = Get-ChildItem -Path "$AssetsDir" -Filter "*arm64*.exe" -ErrorAction SilentlyContinue | Where-Object Name -NotLike "*Setup*" | Select-Object -First 1
if ($arm64File) {
    $arm64Hash = (Get-FileHash -Path $arm64File.FullName -Algorithm SHA256).Hash.ToLower()
}

if (Test-Path $AssetsDir) {
    # Generate SHA256SUMS.txt
    Get-ChildItem -Path "$AssetsDir\*.exe", "$AssetsDir\*.msi" -ErrorAction SilentlyContinue | ForEach-Object {
        $h = (Get-FileHash -Path $_.FullName -Algorithm SHA256).Hash.ToLower()
        "$h  $($_.Name)"
    } | Out-File -FilePath "$AssetsDir\SHA256SUMS.txt" -Encoding utf8
}

$template = @'
# 🚀 DevOps Tools Installer __TAG__ Release

Welcome to the **__TAG__** release of **DevOps Tools Installer**!
This release brings a **Windows 11 look** to every page, **18 new tools** (113 in total) and **2 new stacks**, a **version browser** for installing any published release, a **guided tour** for new users, and a long list of fixes to downloads, updates, PATH editing and the tray icon.

---

### ✨ What's New & Highlights in __TAG__

#### 🎨 Windows 11 Look
- **Native Fluent surfaces**: neutral Windows greys replace the warm beige and brown in both light and dark themes, with the rust brand accent applied to every control.
- **Windows shapes and text**: 4px and 8px corners, borderless status tags in the system status colours, and small text of at least 12px in most places.
- **Clearer navigation**: the sidebar is grouped into *Tools* and *Workstation*, Downloads shows a live badge, and `Ctrl+1` to `Ctrl+9` follow the sidebar order.
- **Readable logos**: dark vendor logos such as GitHub, AWS and Helm are visible in the dark theme.

#### 🕑 Version Browser
- **Every published release**: "Choose version…" opens a searchable list instead of only the last 5, with filters for pre-releases and newest patch per minor.
- **Beyond GitHub**: release history for HashiCorp tools, kubectl, Helm, Go, Node.js, Python and JetBrains IDEs.
- **Checked before download**: shows the exact file, URL and size, and whether the download will be SHA-256 verified.

#### 📦 18 New Tools and 2 New Stacks
- **New tools**: Headlamp, kubeseal, kubeconform, kubelogin, Tilt, Kompose, Kubescape, Hadolint, TruffleHog, mkcert, age, step CLI, terraform-docs, GoReleaser, Docker Compose, ORAS, Bruno and ShellCheck.
- **New stacks**: *Kubernetes Inner Loop* and *PKI & Secrets*.
- **Fresh versions**: 80 tools updated to their latest releases.

#### 🧭 Guided Tour
- A step-by-step walkthrough for new users. Replay it any time from Settings or the command palette.

#### 🛠️ Fixes
- **Older versions** no longer fail checksum verification, and installed tools can be updated directly from the catalog.
- **Downloads** time out after 60 seconds without progress, retry when rate limited, and no longer get stuck on a finished `.partial` file.
- **PATH edits** keep `%VARIABLE%` entries intact and back up the current value first.
- **Tray icon** now appears, so close-to-tray works. Closing the app no longer ends in an error.
- **Windows and layouts**: pages adapt to narrow windows, and the window reopens where you left it across monitors.
- **Setup wizard** now registers the correct app version in Windows.

#### 🔒 Security
- **Tool launching is hardened**: AWS SSO profile names are validated, and tool names and paths are escaped before they reach a shell.
- **Safer extraction and updates**: archives always use the Windows copy of `tar.exe`, and incomplete app updates are rejected.
- **Stricter catalog check**: the signature is verified against the exact bytes received.

#### 🌐 Website
- Restyled to match the app in light and dark, with new screenshots.

---

### 📋 Full Commit Changelog

__CHANGELOG__

---

### 📦 Verification & Checksums

| Asset | Type | SHA256 Hash |
| :--- | :--- | :--- |
| **`DevOpsToolsInstaller_x64_Setup.exe`** | Windows Setup Wizard | `__SETUP_HASH__` |
| **`DevOpsToolsInstaller_x64.msi`** | Windows Installer (.msi) | `__MSI_HASH__` |
| **`DevOpsToolsInstaller_x64.exe`** | Portable Single Binary | `__X64_HASH__` |
| **`DevOpsToolsInstaller_arm64.exe`** | Portable Single Binary | `__ARM64_HASH__` |

*(All asset checksums are also downloadable in `SHA256SUMS.txt`)*

---

### 🚀 Quick Start
- **Option A (Microsoft Store)**: Install directly from the Microsoft Store with automated background updates:
  ```powershell
  winget install 9PJL0VR3H7VG
  ```
- **Option B (WinGet Community)**:
  ```powershell
  winget install NotHarshhaa.DevOpsToolsInstaller
  ```
- **Option C (Setup Wizard)**: Download and run `DevOpsToolsInstaller_x64_Setup.exe` to install with automated desktop shortcuts and PATH integration.
- **Option D (Windows Installer MSI)**: Download and run `DevOpsToolsInstaller_x64.msi` for enterprise GPO, Intune, or silent rollouts (`msiexec /i DevOpsToolsInstaller_x64.msi /qn`).
- **Option E (Portable)**: Download `DevOpsToolsInstaller_x64.exe` (or `_arm64.exe`) and run directly — zero installation required.

---

### 🖥️ Provision a Workstation from the Terminal
```powershell
# Provision a curated Kubernetes stack in one command
DevOpsToolsInstaller.exe --install-bundle k8s-starter

# Run the 5-point workstation doctor health check
DevOpsToolsInstaller.exe --path-doctor

# Discover and import existing tools from winget or chocolatey
DevOpsToolsInstaller.exe --import-winget

# Generate an instant Markdown workstation health & audit report
DevOpsToolsInstaller.exe --report workstation-audit.md

# Generate a VS Code DevContainer & Dockerfile bundle
DevOpsToolsInstaller.exe --generate-devcontainer ./my-devcontainer.zip

# Clean up or uninstall tools
DevOpsToolsInstaller.exe --uninstall kubectl,terraform
```
'@

# Resolve repository base URL for clickable markdown links
$repoUrl = "https://github.com/NotHarshhaa/DevOpsToolsInstaller"
if ($env:GITHUB_REPOSITORY) {
    $server = if ($env:GITHUB_SERVER_URL) { $env:GITHUB_SERVER_URL.TrimEnd('/') } else { "https://github.com" }
    $repoUrl = "$server/$($env:GITHUB_REPOSITORY)"
} else {
    $origin = (git config --get remote.origin.url 2>$null)
    if ($origin) {
        $origin = $origin.Trim() -replace '\.git$', ''
        $origin = $origin -replace '^git@github\.com:', 'https://github.com/'
        if ($origin -match '^https?://') {
            $repoUrl = $origin
        }
    }
}

# Build the commit changelog dynamically from git history (previous tag -> current tag)
# Automatically unshallow if running in shallow CI checkouts so all commit objects are reachable.
$changelog = ""
try {
    git fetch --tags --quiet 2>$null
    if ((git rev-parse --is-shallow-repository 2>$null) -eq "true") {
        git fetch --unshallow --quiet 2>$null
    }

    # Determine target reference (the release tag or HEAD)
    $targetRef = if (git rev-parse --verify --quiet "$Tag" 2>$null) { $Tag } else { "HEAD" }

    # Find the immediate previous tag leading up to targetRef
    $prevTag = (git describe --tags --abbrev=0 "$targetRef^" 2>$null)
    if (-not $prevTag) {
        $prevTag = (git tag --sort=-creatordate 2>$null | Where-Object { $_ -ne $Tag -and $_ -ne "v$Tag" } | Select-Object -First 1)
    }

    $revRange = if ($prevTag) { "$prevTag..$targetRef" } else { $targetRef }

    # Query git log with tab delimiter for robust parsing: shortHash, fullHash, subject, author
    $rawLog = (git log --pretty=format:"%h%x09%H%x09%s%x09%an" $revRange 2>$null | Out-String).Trim()
    if (-not [string]::IsNullOrWhiteSpace($rawLog)) {
        $lines = @()
        foreach ($line in ($rawLog -split "`r?`n")) {
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            $parts = $line -split "`t"
            if ($parts.Length -ge 4) {
                $shortHash = $parts[0]
                $fullHash  = $parts[1]
                $subject   = $parts[2]
                $author    = $parts[3]

                # Link PR numbers like #123 if present
                $linkedSubject = $subject -replace '#(\d+)', "[$&]($repoUrl/pull/`$1)"
                $lines += "- [``$shortHash``]($repoUrl/commit/$fullHash) - **$linkedSubject** ($author)"
            } elseif ($parts.Length -ge 1) {
                $lines += "- $line"
            }
        }

        if ($lines.Count -gt 0) {
            $header = if ($prevTag) { "Changes since ``$prevTag`` ($($lines.Count) commits):" } else { "Commits in this release ($($lines.Count) commits):" }
            $changelog = "$header`n`n" + ($lines -join "`n")
            if ($prevTag) {
                $changelog += "`n`n**Full Diff**: [$prevTag...$Tag]($repoUrl/compare/$prevTag...$Tag)"
            }
        }
    }
} catch {
    Write-Warning "Could not dynamically query git log: $_"
}

$content = $template.Replace("__TAG__", $Tag).Replace("__CHANGELOG__", $changelog).Replace("__SETUP_HASH__", $setupHash).Replace("__MSI_HASH__", $msiHash).Replace("__X64_HASH__", $x64Hash).Replace("__ARM64_HASH__", $arm64Hash)
$resolvedPath = $null
try {
    $resolvedPath = (Resolve-Path -Path $OutputFile -ErrorAction SilentlyContinue).Path
} catch { }
if ([string]::IsNullOrWhiteSpace($resolvedPath)) {
    $resolvedPath = Join-Path (Get-Location).Path $OutputFile
}
$outputDir = [System.IO.Path]::GetDirectoryName($resolvedPath)
if (-not [string]::IsNullOrWhiteSpace($outputDir) -and -not (Test-Path $outputDir)) {
    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
}
[System.IO.File]::WriteAllText($OutputFile, $content, [System.Text.UTF8Encoding]::new($false))
Write-Host "Generated release notes at $OutputFile"
