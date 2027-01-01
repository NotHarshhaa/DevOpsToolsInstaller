using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DevOpsToolsInstaller.Models;

namespace DevOpsToolsInstaller.Services;

public sealed record CliRecipe(
    string Title,
    string Command,
    string Description,
    bool CanRunPreview = false);

public sealed record CliCommandRunResult(
    bool Success,
    int ExitCode,
    string Output,
    long ElapsedMs);

/// <summary>
/// Built-in cheat sheet and safe command preview runner for DevOps catalog CLIs.
/// Provides curated everyday commands plus safe inspection previews and terminal launch.
/// </summary>
public static class CliCheatSheetService
{
    private static readonly Dictionary<string, CliRecipe[]> RecipesByToolId =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["kubectl"] = new[]
            {
                new CliRecipe("Check client version", "kubectl version --client", "Verify kubectl binary version and build metadata.", CanRunPreview: true),
                new CliRecipe("List configured contexts", "kubectl config get-contexts", "Display all kubeconfig clusters and current active context.", CanRunPreview: true),
                new CliRecipe("Watch pods in all namespaces", "kubectl get pods -A -o wide", "Inspect running pods, nodes, and IPs across the cluster."),
                new CliRecipe("Check cluster events", "kubectl get events --sort-by=.lastTimestamp", "Inspect recent cluster scheduling or container errors.")
            },
            ["helm"] = new[]
            {
                new CliRecipe("Check Helm version", "helm version --short", "Verify the installed Helm v3 binary.", CanRunPreview: true),
                new CliRecipe("List configured chart repos", "helm repo list", "Show locally registered Helm chart repositories.", CanRunPreview: true),
                new CliRecipe("List deployed releases", "helm list -A", "Inspect releases across all Kubernetes namespaces."),
                new CliRecipe("Lint local chart", "helm lint .", "Validate Chart.yaml and template syntax in current folder.")
            },
            ["terraform"] = new[]
            {
                new CliRecipe("Check Terraform version", "terraform version", "Show active Terraform and provider binary versions.", CanRunPreview: true),
                new CliRecipe("Format HCL recursively", "terraform fmt -recursive", "Canonicalize .tf formatting across subdirectories."),
                new CliRecipe("Validate configuration", "terraform validate", "Check module syntax and attribute consistency without state."),
                new CliRecipe("Preview infrastructure changes", "terraform plan", "Compute and display planned resource changes.")
            },
            ["opentofu"] = new[]
            {
                new CliRecipe("Check OpenTofu version", "tofu version", "Inspect active OpenTofu CLI version.", CanRunPreview: true),
                new CliRecipe("Format configurations", "tofu fmt -check -recursive", "Check formatting without rewriting files."),
                new CliRecipe("Create execution plan", "tofu plan", "Inspect pending infrastructure changes.")
            },
            ["docker-desktop"] = new[]
            {
                new CliRecipe("Check Docker version", "docker --version", "Verify Docker CLI client presence.", CanRunPreview: true),
                new CliRecipe("Inspect disk usage", "docker system df", "Summarize images, containers, volumes, and build cache.", CanRunPreview: true),
                new CliRecipe("List running containers", "docker ps --format \"table {{.Names}}\\t{{.Status}}\\t{{.Ports}}\"", "Compact table of live containers."),
                new CliRecipe("Prune unused build cache", "docker builder prune", "Reclaim disk space used by old layer caches.")
            },
            ["rust"] = new[]
            {
                new CliRecipe("Check rustc & cargo versions", "rustc --version && cargo --version", "Verify active Rust compiler and Cargo package manager.", CanRunPreview: true),
                new CliRecipe("Show installed toolchains", "rustup toolchain list", "List installed Rust toolchains and active default.", CanRunPreview: true),
                new CliRecipe("Fast compile & check", "cargo check --all-targets", "Type-check workspace without full codegen."),
                new CliRecipe("Run Clippy lints", "cargo clippy --all-targets -- -D warnings", "Run strict idiomatic Rust lints.")
            },
            ["trivy"] = new[]
            {
                new CliRecipe("Check Trivy version", "trivy --version", "Show Trivy scanner and vulnerability DB version.", CanRunPreview: true),
                new CliRecipe("Scan local filesystem", "trivy fs . --severity HIGH,CRITICAL", "Audit dependencies and IaC files in current folder."),
                new CliRecipe("Scan container image", "trivy image <image:tag>", "Scan a container image for OS/library CVEs.")
            },
            ["gitleaks"] = new[]
            {
                new CliRecipe("Check Gitleaks version", "gitleaks version", "Verify installed Gitleaks binary.", CanRunPreview: true),
                new CliRecipe("Scan repo without git history", "gitleaks detect --no-git -v", "Check working directory files for leaked tokens or keys.")
            },
            ["awscli"] = new[]
            {
                new CliRecipe("Check AWS CLI version", "aws --version", "Show AWS CLI v2, Python runtime, and OS metadata.", CanRunPreview: true),
                new CliRecipe("Check caller identity", "aws sts get-caller-identity", "Verify active IAM user, role, and AWS account ID.", CanRunPreview: true),
                new CliRecipe("Configure SSO login", "aws sso login", "Refresh AWS IAM Identity Center session credentials.")
            },
            ["azure-cli"] = new[]
            {
                new CliRecipe("Check Azure CLI version", "az version", "Inspect installed az modules and core CLI version.", CanRunPreview: true),
                new CliRecipe("Show active subscription", "az account show --output table", "Verify active Azure tenant and subscription.", CanRunPreview: true),
                new CliRecipe("Sign in interactively", "az login", "Authenticate with Microsoft Entra ID.")
            },
            ["gcloud-cli"] = new[]
            {
                new CliRecipe("Check gcloud SDK version", "gcloud version", "Inspect Google Cloud SDK component versions.", CanRunPreview: true),
                new CliRecipe("List configurations", "gcloud config list", "Show active GCP account, project, and zone.", CanRunPreview: true),
                new CliRecipe("Sign in with ADC", "gcloud auth application-default login", "Refresh Application Default Credentials.")
            },
            ["github-cli"] = new[]
            {
                new CliRecipe("Check GitHub CLI version", "gh --version", "Verify gh binary version.", CanRunPreview: true),
                new CliRecipe("Check auth status", "gh auth status", "Verify signed-in GitHub accounts and token scopes.", CanRunPreview: true),
                new CliRecipe("Watch workflow runs", "gh run watch", "Follow an active GitHub Actions run live.")
            },
            ["git"] = new[]
            {
                new CliRecipe("Check Git version", "git --version", "Show installed Git version.", CanRunPreview: true),
                new CliRecipe("Show compact commit graph", "git log --oneline --graph -n 15", "Compact 15-commit branch topology."),
                new CliRecipe("Short working-tree status", "git status -sb", "Branch name and concise modified-file status.")
            },
            ["just"] = new[]
            {
                new CliRecipe("Check just version", "just --version", "Verify just command runner version.", CanRunPreview: true),
                new CliRecipe("List workspace recipes", "just --list", "Show all targets defined in the project's justfile.")
            },
            ["ripgrep"] = new[]
            {
                new CliRecipe("Check ripgrep version", "rg --version", "Inspect ripgrep version and SIMD features.", CanRunPreview: true),
                new CliRecipe("Search TODO/FIXME across repo", "rg -n \"TODO|FIXME\"", "Fast parallel search respecting .gitignore.")
            },
            ["jq"] = new[]
            {
                new CliRecipe("Check jq version", "jq --version", "Verify installed jq JSON processor.", CanRunPreview: true),
                new CliRecipe("Pretty-print & inspect keys", "jq \"keys\" package.json", "Extract top-level JSON keys cleanly.")
            },
            ["yq"] = new[]
            {
                new CliRecipe("Check yq version", "yq --version", "Verify installed yq YAML/JSON/TOML processor.", CanRunPreview: true),
                new CliRecipe("Convert YAML to JSON", "yq -o=json . file.yaml", "Transpile structured YAML into clean JSON.")
            }
        };

    public static IReadOnlyList<CliRecipe> GetRecipes(ToolDefinition tool)
    {
        if (RecipesByToolId.TryGetValue(tool.Id, out var curated))
        {
            return curated;
        }

        var (exe, verArgs) = CliHealthService.GetProbeCommand(tool);
        var cmdName = Path.GetFileNameWithoutExtension(exe);
        return new[]
        {
            new CliRecipe("Check installed version", $"{cmdName} {verArgs}".Trim(), $"Verify {tool.Name} responds cleanly on PATH.", CanRunPreview: true),
            new CliRecipe("Locate executable on PATH", $"where.exe {exe}", $"Show every matching {exe} location resolved by Windows.", CanRunPreview: true),
            new CliRecipe("View CLI help", $"{cmdName} --help", $"Inspect subcommands and flags supported by {tool.Name}.")
        };
    }

    public static async Task<CliCommandRunResult> RunPreviewAsync(string command, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "pwsh.exe",
                Arguments = $"-NoProfile -NonInteractive -Command \"{command.Replace("\"", "\\\"")}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            // Fallback to Windows PowerShell if pwsh isn't available on PATH
            if (!IsOnPath("pwsh.exe"))
            {
                psi.FileName = "powershell.exe";
            }

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return new CliCommandRunResult(false, -1, "Failed to start PowerShell process.", sw.ElapsedMilliseconds);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

            await proc.WaitForExitAsync(timeoutCts.Token);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            sw.Stop();

            var combined = string.IsNullOrWhiteSpace(stderr)
                ? stdout.Trim()
                : string.IsNullOrWhiteSpace(stdout)
                    ? stderr.Trim()
                    : $"{stdout.Trim()}\n{stderr.Trim()}";

            if (string.IsNullOrWhiteSpace(combined))
            {
                combined = "(Command completed with no output.)";
            }

            return new CliCommandRunResult(proc.ExitCode == 0, proc.ExitCode, combined, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            return new CliCommandRunResult(false, -1, "Command timed out after 8 seconds.", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            return new CliCommandRunResult(false, -1, ex.Message, sw.ElapsedMilliseconds);
        }
    }

    public static bool LaunchInTerminal(string command)
    {
        try
        {
            var shell = IsOnPath("pwsh.exe") ? "pwsh.exe" : "powershell.exe";
            var encodedArgs = $"-NoLogo -NoExit -Command \"{command.Replace("\"", "\\\"")}\"";

            if (IsOnPath("wt.exe"))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "wt.exe",
                    // A bare ";" makes Windows Terminal open a second tab.
                    Arguments = $"{shell} {encodedArgs.Replace(";", "\\;")}",
                    UseShellExecute = true
                });
                return true;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = shell,
                Arguments = encodedArgs,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsOnPath(string exeName)
    {
        if (File.Exists(Path.Combine(ArtifactService.BinFolder, exeName))) return true;
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                if (File.Exists(Path.Combine(dir.Trim('"'), exeName))) return true;
            }
            catch { }
        }
        return false;
    }
}
