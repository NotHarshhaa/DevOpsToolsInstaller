param(
    [string]$Tag = "v3.1.5",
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
$x64File = Get-ChildItem -Path "$AssetsDir" -Filter "*x64*.exe" -Exclude "*Setup*" -ErrorAction SilentlyContinue | Select-Object -First 1
if ($x64File) {
    $x64Hash = (Get-FileHash -Path $x64File.FullName -Algorithm SHA256).Hash.ToLower()
}
$arm64File = Get-ChildItem -Path "$AssetsDir" -Filter "*arm64*.exe" -Exclude "*Setup*" -ErrorAction SilentlyContinue | Select-Object -First 1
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
This release brings a sweeping **Rust/Zed/Cargo Developer Cockpit UI overhaul** (Windows App SDK 2.5.1 + Mica Alt), a **Project & Repository Auto-Detector** (`--detect-project`), a built-in **CLI Cheat-Sheet & Quick Runner**, an intelligent **Dependency & Prerequisite Guard**, **Pre-Update Auto-Snapshots**, **Single-Instance Window Activation**, and a fully upgraded **interactive web portal** with Workstation Bundle Dock, Quick-Inspect modals, Repo Stack Advisor, and a global `Ctrl+K` command palette.

---

### ✨ What's New & Highlights in __TAG__

#### 🎨 Rust/Zed/Cargo Developer Cockpit UI Overhaul
- **Warm Obsidian Dark Theme**: Complete redesign using the Rust/Zed/Cargo design system — architectural corner ticks, fluid `clamp()`-based type scale, semantic surface tokens (`--rust`, `--rust-fill`, `--rust-border`, `--line`), and WCAG-compliant button fills (`#c2410c` / `#c4491a`) ensuring ≥4.5:1 contrast in both light and dark modes.
- **Windows App SDK 2.5.1 + Mica Alt**: Upgraded backdrop to Mica Alt material with live luminosity response; full WinUI 3 control refresh with animated state transitions on all interactive surfaces.
- **Responsive & Accessible**: Preserved `skip-link`, `aria-label`, `aria-current`, keyboard navigation, `prefers-reduced-motion` support, and 44 px minimum touch targets throughout.

#### 🔍 Project & Repository Auto-Detector
- **`--detect-project` CLI flag**: Scan any local folder for infrastructure markers — `Dockerfile`, `Chart.yaml`, `*.tf`, `Pulumi.yaml`, `.github/workflows` — and automatically queue the missing DevOps tools for install.
- **`RepoScannerService` + `RepoScannerDialog`**: In-app UI surfaces detected project types with one-click batch install; supports mixed monorepos with multiple stack layers.

#### 📋 CLI Cheat-Sheet & Quick Runner
- **`CliCheatSheetService` + `CliCheatSheetDialog`**: Built-in recipe browser with 40+ pre-built command patterns, 1-click copy-to-clipboard, and inline command execution directly inside the app — no terminal context-switch needed.

#### 🛡️ Dependency & Prerequisite Guard
- **`ToolDependencyService` + `PrerequisiteGuardDialog`**: Before installing any tool, the guard detects missing companion binaries (e.g. `kubectl` required before `helm`/`k9s`) and surfaces a one-click batch-add prompt, preventing broken tool chains.

#### 💾 Pre-Update Auto-Snapshot & Single-Instance Activation
- **`SnapshotService.CapturePreUpdateSnapshot`**: Automatically captures a rollback checkpoint of tool versions and config before any bulk update operation, enabling instant recovery if an update breaks a workflow.
- **`SingleInstanceService`**: IPC-activates the already-running window when the user attempts a duplicate launch — no duplicate windows, no data-loss race conditions.

#### 🌐 Interactive Web Portal Upgrade
- **Global `Ctrl+K` Command Palette**: 90-tool catalog search + page navigation + utility actions (switch theme, run health checks, fix PATH) from anywhere on the site.
- **Workstation Bundle Dock**: Select tools across the catalog, copy `--install` CLI commands as a bundle, or export a `devtools.json` manifest for reproducible workstation setups.
- **Quick-Inspect Modals**: Click any tool card to get an instant detail overlay with version, prerequisites, CLI flags, and a 1-click stage action — no page navigation required.
- **Repo Stack Advisor**: Interactive wizard that recommends curated tool stacks based on detected project type (Kubernetes, Terraform, CI/CD, Security, etc.).
- **Interactive CLI Command Composer**: 13-action dropdown with CI wrap mode, generating exact CLI invocations for any workflow.
- **20+ New CLI Flags Documented**: Including `--detect-project`, `--install-manifest`, `--check-manifest`, `--export-manifest`, `--lock-manifest`, `--versions`, `--switch`, `--sbom`, `--export-migration`, `--cloud-status`, `--kube-context`, `--wsl`, `--env`, `--setup-git`, `--storage`, `--clean-downloads`, `--export-settings`, and more.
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
