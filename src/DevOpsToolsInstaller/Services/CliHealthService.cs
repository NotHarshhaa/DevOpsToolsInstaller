using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DevOpsToolsInstaller.Models;

namespace DevOpsToolsInstaller.Services;

public sealed record CliProbeResult(
    bool Success,
    string? DetectedVersion,
    string RawOutput,
    string CommandRun,
    long ElapsedMilliseconds,
    string Message)
{
    public string StatusBadge => Success ? "Healthy" : "Failed / Not Found";
}

/// <summary>
/// Probes DevOps command-line tools to verify execution health, measure latency,
/// and detect active versions on the workstation.
/// </summary>
public static class CliHealthService
{
    private static readonly Dictionary<string, (string ExeName, string VersionArgs)> ToolCliMap =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // Kubernetes
            { "kubectl", ("kubectl.exe", "version --client") },
            { "helm", ("helm.exe", "version --short") },
            { "k9s", ("k9s.exe", "version --short") },
            { "kind", ("kind.exe", "version") },
            { "minikube", ("minikube.exe", "version") },
            { "k3d", ("k3d.exe", "version") },
            { "kustomize", ("kustomize.exe", "version") },
            { "kubectx", ("kubectx.exe", "--help") },
            { "stern", ("stern.exe", "version") },
            { "cilium-cli", ("cilium.exe", "version") },
            { "linkerd", ("linkerd.exe", "version") },
            { "tkn", ("tkn.exe", "version") },
            { "velero", ("velero.exe", "version") },
            { "eksctl", ("eksctl.exe", "version") },
            { "skaffold", ("skaffold.exe", "version") },
            { "flux", ("flux.exe", "version") },
            { "istioctl", ("istioctl.exe", "version") },
            { "kubeseal", ("kubeseal.exe", "--version") },
            { "kubeconform", ("kubeconform.exe", "-v") },
            { "kubelogin", ("kubelogin.exe", "--version") },
            { "tilt", ("tilt.exe", "version") },
            { "kompose", ("kompose.exe", "version") },

            // New security, supply-chain and release tooling
            { "kubescape", ("kubescape.exe", "version") },
            { "hadolint", ("hadolint.exe", "--version") },
            { "trufflehog", ("trufflehog.exe", "--version") },
            { "mkcert", ("mkcert.exe", "-version") },
            { "age", ("age.exe", "--version") },
            { "step-cli", ("step.exe", "version") },
            { "terraform-docs", ("terraform-docs.exe", "--version") },
            { "goreleaser", ("goreleaser.exe", "--version") },
            { "docker-compose", ("docker-compose.exe", "version") },
            { "oras", ("oras.exe", "version") },
            { "shellcheck", ("shellcheck.exe", "--version") },

            // IaC
            { "terraform", ("terraform.exe", "version") },
            { "opentofu", ("tofu.exe", "version") },
            { "pulumi", ("pulumi.exe", "version") },
            { "terragrunt", ("terragrunt.exe", "version") },
            { "tflint", ("tflint.exe", "--version") },
            { "packer", ("packer.exe", "version") },
            { "infracost", ("infracost.exe", "version") },

            // Cloud CLIs
            { "awscli", ("aws.exe", "--version") },
            { "azure-cli", ("az.cmd", "version") },
            { "gcloud-cli", ("gcloud.cmd", "version") },
            { "oci-cli", ("oci.exe", "--version") },
            { "doctl", ("doctl.exe", "version") },
            { "aws-sam-cli", ("sam.exe", "--version") },
            { "ngrok", ("ngrok.exe", "version") },
            { "cloudflared", ("cloudflared.exe", "--version") },

            // Containers
            { "docker-desktop", ("docker.exe", "--version") },
            { "podman-desktop", ("podman.exe", "--version") },
            { "nerdctl", ("nerdctl.exe", "version") },
            { "rancher-desktop", ("rdctl.exe", "version") },
            { "dive", ("dive.exe", "--version") },
            { "dagger", ("dagger.exe", "version") },

            // HashiCorp platform
            { "vault", ("vault.exe", "version") },
            { "consul", ("consul.exe", "version") },
            { "nomad", ("nomad.exe", "version") },
            { "vagrant", ("vagrant.exe", "version") },

            // CI/CD & Git
            { "git", ("git.exe", "--version") },
            { "github-cli", ("gh.exe", "--version") },
            { "gitlab-cli", ("glab.exe", "--version") },
            { "argocd", ("argocd.exe", "version --client") },
            { "argocd-cli", ("argocd.exe", "version --client") },
            { "act", ("act.exe", "--version") },
            { "task", ("task.exe", "--version") },
            { "just", ("just.exe", "--version") },
            { "helmfile", ("helmfile.exe", "--version") },

            // Observability
            { "prometheus", ("prometheus.exe", "--version") },
            { "grafana", ("grafana.exe", "-v") },
            { "k6", ("k6.exe", "version") },
            { "vector", ("vector.exe", "--version") },
            { "logcli", ("logcli.exe", "--version") },

            // Security
            { "trivy", ("trivy.exe", "--version") },
            { "grype", ("grype.exe", "version") },
            { "syft", ("syft.exe", "version") },
            { "cosign", ("cosign.exe", "version") },
            { "snyk", ("snyk.exe", "--version") },
            { "snyk-cli", ("snyk.exe", "--version") },
            { "sops", ("sops.exe", "--version") },
            { "gitleaks", ("gitleaks.exe", "version") },
            { "opa", ("opa.exe", "version") },
            { "kyverno-cli", ("kyverno.exe", "version") },

            // Terminal & utilities
            { "jq", ("jq.exe", "--version") },
            { "yq", ("yq.exe", "--version") },
            { "curl", ("curl.exe", "--version") },
            { "fzf", ("fzf.exe", "--version") },
            { "ripgrep", ("rg.exe", "--version") },
            { "bat", ("bat.exe", "--version") },
            { "fd", ("fd.exe", "--version") },
            { "delta", ("delta.exe", "--version") },
            { "eza", ("eza.exe", "--version") },
            { "zoxide", ("zoxide.exe", "--version") },
            { "lazygit", ("lazygit.exe", "--version") },
            { "lazydocker", ("lazydocker.exe", "--version") },
            { "starship", ("starship.exe", "--version") },
            { "alacritty", ("alacritty.exe", "--version") },
            { "wezterm", ("wezterm.exe", "--version") },
            { "windows-terminal", ("wt.exe", "--version") },
            { "neovim", ("nvim.exe", "--version") },
            { "vscode", ("code.cmd", "--version") },

            // Languages & Runtimes
            { "powershell", ("pwsh.exe", "-v") },
            { "golang", ("go.exe", "version") },
            { "nodejs", ("node.exe", "--version") },
            { "python", ("python.exe", "--version") },
            { "rust", ("rustc.exe", "--version") },
            { "ansible", ("ansible.exe", "--version") },

            // GUI Tools, IDEs & Utilities
            { "dbeaver", ("dbeaver.exe", "--version") },
            { "postman", ("postman.exe", "--version") },
            { "insomnia", ("Insomnia.exe", "--version") },
            { "bruno", ("Bruno.exe", "--version") },
            { "headlamp", ("Headlamp.exe", "--version") },
            { "notepad-plus-plus", ("notepad++.exe", "-v") },
            { "sublime-text", ("subl.exe", "--version") },
            { "intellij-idea-community", ("idea64.exe", "--version") },
            { "pycharm-community", ("pycharm64.exe", "--version") },
            { "visual-studio-community", ("vs_community.exe", "--version") },
            { "putty", ("putty.exe", "--version") }
        };

    /// <summary>
    /// Gets the primary executable name and version argument for a catalog tool.
    /// </summary>
    public static (string ExeName, string VersionArgs) GetProbeCommand(ToolDefinition tool)
    {
        if (ToolCliMap.TryGetValue(tool.Id, out var mapped))
        {
            return mapped;
        }

        // Default inference
        var ext = Path.GetExtension(tool.FileName).ToLowerInvariant();
        if (ext == ".exe")
        {
            return (tool.FileName, "--version");
        }

        return ($"{tool.Id}.exe", "--version");
    }

    /// <summary>
    /// True when this tool's executable lives in a directory that is on the
    /// effective PATH (User PATH + Machine PATH), so the command can be typed
    /// into a terminal the user opens themselves. A tool extracted into the app's
    /// Tools folder whose folder is <i>not</i> on PATH is installed but not
    /// reachable from a shell — the Installed page flags that with a chip.
    /// </summary>
    public static bool IsToolOnPath(ToolDefinition tool)
    {
        var (exeName, _) = GetProbeCommand(tool);
        if (string.IsNullOrWhiteSpace(exeName)) return true;

        var exePath = ResolveExecutablePath(exeName, tool.Id);
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        var directory = Path.GetDirectoryName(exePath);
        return !string.IsNullOrWhiteSpace(directory) && IsDirectoryOnPath(directory);
    }

    /// <summary>
    /// True when <paramref name="directory"/> appears in the User or Machine PATH.
    /// Entries are compared as literal, expanded directory paths (trailing
    /// separators and surrounding quotes are insignificant).
    /// </summary>
    public static bool IsDirectoryOnPath(string directory)
    {
        var target = directory.TrimEnd('\\', '/');
        if (string.IsNullOrEmpty(target)) return false;

        var userPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? string.Empty;
        var machinePath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? string.Empty;

        foreach (var raw in (userPath + Path.PathSeparator + machinePath)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string entry;
            try
            {
                entry = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"')).TrimEnd('\\', '/');
            }
            catch
            {
                continue;
            }

            if (entry.Length > 0 && string.Equals(entry, target, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Attempts to locate the executable on the filesystem (Tools\bin, Tools\<id>, or system PATH).
    /// </summary>
    public static string? ResolveExecutablePath(string exeName, string? toolId = null)
    {
        // 1. Check Tools\bin
        var inBin = Path.Combine(ArtifactService.BinFolder, exeName);
        if (File.Exists(inBin)) return inBin;

        // 2. Check Tools\<toolId> if provided
        if (!string.IsNullOrEmpty(toolId))
        {
            var inToolFolder = Path.Combine(ArtifactService.ToolsRoot, toolId);
            if (Directory.Exists(inToolFolder))
            {
                var match = Directory.GetFiles(inToolFolder, exeName, SearchOption.AllDirectories).FirstOrDefault();
                if (match != null) return match;
            }
        }

        // 3. Check system PATH
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        var userPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "";
        var combined = $"{ArtifactService.BinFolder};{userPath};{pathVar}";

        var dirs = combined.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var dir in dirs)
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('\"'), exeName);
                if (File.Exists(candidate)) return candidate;

                if (!exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    !exeName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) &&
                    !exeName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(candidate + ".exe")) return candidate + ".exe";
                    if (File.Exists(candidate + ".cmd")) return candidate + ".cmd";
                }
            }
            catch
            {
                // Invalid path format
            }
        }

        return null;
    }

    /// <summary>
    /// Executes a tool's version command asynchronously with a strict timeout.
    /// </summary>
    public static async Task<CliProbeResult> ProbeToolAsync(
        ToolDefinition tool,
        int timeoutSeconds = 3,
        CancellationToken ct = default)
    {
        var (exeName, args) = GetProbeCommand(tool);
        var resolvedPath = ResolveExecutablePath(exeName, tool.Id);

        var targetCommand = resolvedPath ?? exeName;
        var sw = Stopwatch.StartNew();

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = targetCommand,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            // Set environment PATH to include Tools\bin
            var currentPath = psi.EnvironmentVariables["PATH"] ?? "";
            psi.EnvironmentVariables["PATH"] = $"{ArtifactService.BinFolder};{currentPath}";

            using var proc = new Process { StartInfo = psi };
            proc.Start();

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);

            var exited = await Task.Run(() => proc.WaitForExit(timeoutSeconds * 1000), cts.Token);
            sw.Stop();

            if (!exited)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return new CliProbeResult(
                    false,
                    null,
                    "Process timed out.",
                    $"{exeName} {args}",
                    sw.ElapsedMilliseconds,
                    $"Health check timed out after {timeoutSeconds} seconds.");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            var combinedOutput = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;

            var version = ExtractVersion(combinedOutput);
            bool isHealthy = proc.ExitCode == 0 || !string.IsNullOrEmpty(version);

            return new CliProbeResult(
                isHealthy,
                version,
                combinedOutput.Trim(),
                $"{exeName} {args}",
                sw.ElapsedMilliseconds,
                isHealthy ? $"CLI responded in {sw.ElapsedMilliseconds}ms." : $"Exited with code {proc.ExitCode}.");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new CliProbeResult(
                false,
                null,
                ex.Message,
                $"{exeName} {args}",
                sw.ElapsedMilliseconds,
                $"Could not execute {exeName}: {ex.Message}");
        }
    }

    /// <summary>
    /// Parses a semantic version string from CLI version output.
    /// Handles Go ("go1.22.5"), Python ("Python 3.14.2"), Git ("2.56.0.3.windows.1"),
    /// PowerShell, and multi-line banners.
    /// </summary>
    public static string? ExtractVersion(string rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput)) return null;

        var lines = rawOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines.Take(5))
        {
            // Look for semver pattern with optional 'v' or 'go' prefix
            var match = Regex.Match(line, @"\b(?:v|go)?(\d+\.\d+(?:\.\d+)*(?:-[a-zA-Z0-9\.\-_]+)?)\b", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                return match.Groups[1].Value.TrimStart('v', 'V');
            }
        }

        var firstLine = lines.FirstOrDefault() ?? string.Empty;
        return firstLine.Length > 30 ? firstLine[..30] + "…" : firstLine;
    }
}
