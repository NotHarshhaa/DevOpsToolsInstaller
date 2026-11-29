using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DevOpsToolsInstaller.Models;

namespace DevOpsToolsInstaller.Services;

public sealed record RepoDetectedSignal(
    string Evidence,
    string Ecosystem);

public sealed class RepoToolRecommendation
{
    public required ToolDefinition Tool { get; init; }
    public required string Ecosystem { get; init; }
    public required string Reason { get; init; }
    public bool IsInstalled { get; init; }
    public bool IsSelected { get; set; }
}

public sealed record RepoScanResult(
    string FolderPath,
    string ProjectName,
    IReadOnlyList<RepoDetectedSignal> Signals,
    IReadOnlyList<RepoToolRecommendation> Recommendations)
{
    public int MissingCount => Recommendations.Count(r => !r.IsInstalled);
    public int InstalledCount => Recommendations.Count(r => r.IsInstalled);
}

/// <summary>
/// Scans a local repository or workspace folder for build files, manifests,
/// IaC definitions, and workflow files, then recommends the matching catalog tools.
/// </summary>
public static class RepoScannerService
{
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", "node_modules", "target", "bin", "obj",
        ".terraform", ".venv", "venv", "__pycache__", "dist", "build", ".vs", ".idea"
    };

    private sealed record DetectionRule(
        string Ecosystem,
        string EvidenceLabel,
        Func<string, HashSet<string>, bool> Matches,
        string[] ToolIds);

    private static readonly DetectionRule[] Rules =
    {
        new("Rust", "Cargo.toml / rust-toolchain",
            (filesKey, dirs) => HasFile(filesKey, "cargo.toml", "rust-toolchain", "rust-toolchain.toml"),
            new[] { "rust" }),

        new("Task Runner", "justfile",
            (filesKey, dirs) => HasFile(filesKey, "justfile", ".justfile"),
            new[] { "just" }),

        new("Task Runner", "Taskfile.yml",
            (filesKey, dirs) => HasFile(filesKey, "taskfile.yml", "taskfile.yaml"),
            new[] { "task" }),

        new("Containers", "Dockerfile / Compose",
            (filesKey, dirs) => HasFile(filesKey, "dockerfile", "docker-compose.yml", "docker-compose.yaml", "compose.yml", "compose.yaml"),
            new[] { "docker-desktop", "lazydocker", "dive", "trivy" }),

        new("Kubernetes", "Helm Chart.yaml",
            (filesKey, dirs) => HasFile(filesKey, "chart.yaml"),
            new[] { "helm", "kubectl", "k9s", "trivy" }),

        new("Kubernetes", "helmfile.yaml",
            (filesKey, dirs) => HasFile(filesKey, "helmfile.yaml", "helmfile.yml"),
            new[] { "helmfile", "helm", "kubectl" }),

        new("Kubernetes", "kustomization.yaml",
            (filesKey, dirs) => HasFile(filesKey, "kustomization.yaml", "kustomization.yml"),
            new[] { "kustomize", "kubectl" }),

        new("Kubernetes", "skaffold.yaml / kind config",
            (filesKey, dirs) => HasFile(filesKey, "skaffold.yaml", "kind-config.yaml", "kind.yaml"),
            new[] { "skaffold", "kind", "kubectl" }),

        new("Terraform / IaC", "*.tf / .terraform.lock.hcl",
            (filesKey, dirs) => filesKey.Contains(".tf|", StringComparison.OrdinalIgnoreCase) || HasFile(filesKey, ".terraform.lock.hcl"),
            new[] { "terraform", "tflint", "infracost" }),

        new("Terraform / IaC", "terragrunt.hcl",
            (filesKey, dirs) => HasFile(filesKey, "terragrunt.hcl"),
            new[] { "terragrunt", "terraform" }),

        new("IaC", "Pulumi.yaml",
            (filesKey, dirs) => HasFile(filesKey, "pulumi.yaml", "pulumi.yml"),
            new[] { "pulumi" }),

        new("IaC", "Packer (*.pkr.hcl)",
            (filesKey, dirs) => filesKey.Contains(".pkr.hcl|", StringComparison.OrdinalIgnoreCase),
            new[] { "packer" }),

        new("Configuration", "Ansible playbook / ansible.cfg",
            (filesKey, dirs) => HasFile(filesKey, "ansible.cfg", "playbook.yml", "site.yml"),
            new[] { "ansible" }),

        new("CI/CD & Git", ".github/workflows",
            (filesKey, dirs) => dirs.Contains("workflows"),
            new[] { "github-cli", "act", "gitleaks" }),

        new("CI/CD & Git", ".gitlab-ci.yml",
            (filesKey, dirs) => HasFile(filesKey, ".gitlab-ci.yml"),
            new[] { "gitlab-cli", "gitleaks" }),

        new("Cloud", "SAM template / serverless",
            (filesKey, dirs) => HasFile(filesKey, "samconfig.toml", "serverless.yml"),
            new[] { "awscli", "aws-sam-cli" }),

        new("Cloud", "Azure pipelines / Bicep",
            (filesKey, dirs) => HasFile(filesKey, "azure-pipelines.yml") || filesKey.Contains(".bicep|", StringComparison.OrdinalIgnoreCase),
            new[] { "azure-cli" }),

        new("Cloud", "cloudbuild.yaml / app.yaml",
            (filesKey, dirs) => HasFile(filesKey, "cloudbuild.yaml"),
            new[] { "gcloud-cli" }),

        new("Security", ".sops.yaml",
            (filesKey, dirs) => HasFile(filesKey, ".sops.yaml"),
            new[] { "sops" }),

        new("Go", "go.mod",
            (filesKey, dirs) => HasFile(filesKey, "go.mod"),
            new[] { "golang" }),

        new("Node.js", "package.json",
            (filesKey, dirs) => HasFile(filesKey, "package.json"),
            new[] { "nodejs" }),

        new("Python", "pyproject.toml / requirements.txt",
            (filesKey, dirs) => HasFile(filesKey, "pyproject.toml", "requirements.txt"),
            new[] { "python" }),

        new("Source Control", ".git repository",
            (filesKey, dirs) => dirs.Contains(".git"),
            new[] { "git", "lazygit" }),

        new("Data & YAML", "YAML / JSON configs",
            (filesKey, dirs) => filesKey.Contains(".yaml|", StringComparison.OrdinalIgnoreCase) || filesKey.Contains(".yml|", StringComparison.OrdinalIgnoreCase),
            new[] { "yq", "jq" })
    };

    public static Task<RepoScanResult> ScanAsync(
        string folderPath,
        IReadOnlyList<ToolDefinition> catalog,
        CancellationToken ct = default)
    {
        return Task.Run(() => ScanCore(folderPath, catalog, ct), ct);
    }

    private static RepoScanResult ScanCore(
        string folderPath,
        IReadOnlyList<ToolDefinition> catalog,
        CancellationToken ct)
    {
        var fullPath = Path.GetFullPath(folderPath);
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"Directory not found: {fullPath}");
        }

        var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dirNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        CollectEntries(fullPath, 0, maxDepth: 3, fileNames, dirNames, ct);

        var filesKey = "|" + string.Join("|", fileNames) + "|";
        var catalogById = catalog.ToDictionary(t => t.Id, t => t, StringComparer.OrdinalIgnoreCase);
        var dlFolder = DownloadService.DefaultDownloadsFolder;

        var signals = new List<RepoDetectedSignal>();
        var reasonsByTool = new Dictionary<string, (string Ecosystem, List<string> Reasons)>(StringComparer.OrdinalIgnoreCase);

        // Include explicit devtools.json manifest tools if present
        var manifestPath = Path.Combine(fullPath, ProjectManifestService.ManifestFileName);
        if (File.Exists(manifestPath))
        {
            var (manifest, _) = ProjectManifestService.Load(manifestPath);
            if (manifest is not null)
            {
                signals.Add(new RepoDetectedSignal(ProjectManifestService.ManifestFileName, "Project Manifest"));
                foreach (var entry in manifest.Tools)
                {
                    AddReason(reasonsByTool, entry.Id, "Project Manifest", ProjectManifestService.ManifestFileName);
                }
            }
        }

        foreach (var rule in Rules)
        {
            ct.ThrowIfCancellationRequested();
            if (!rule.Matches(filesKey, dirNames)) continue;

            signals.Add(new RepoDetectedSignal(rule.EvidenceLabel, rule.Ecosystem));
            foreach (var toolId in rule.ToolIds)
            {
                AddReason(reasonsByTool, toolId, rule.Ecosystem, rule.EvidenceLabel);
            }
        }

        var recommendations = new List<RepoToolRecommendation>();
        foreach (var (toolId, info) in reasonsByTool)
        {
            if (!catalogById.TryGetValue(toolId, out var tool)) continue;

            var isInstalled = UninstallService.IsInstalled(tool, dlFolder);
            recommendations.Add(new RepoToolRecommendation
            {
                Tool = tool,
                Ecosystem = info.Ecosystem,
                Reason = $"Detected {string.Join(", ", info.Reasons.Distinct(StringComparer.OrdinalIgnoreCase))}",
                IsInstalled = isInstalled,
                IsSelected = !isInstalled
            });
        }

        recommendations = recommendations
            .OrderBy(r => r.IsInstalled)
            .ThenBy(r => r.Ecosystem, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Tool.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var projectName = new DirectoryInfo(fullPath).Name;
        return new RepoScanResult(fullPath, projectName, signals, recommendations);
    }

    private static void AddReason(
        Dictionary<string, (string Ecosystem, List<string> Reasons)> map,
        string toolId,
        string ecosystem,
        string reason)
    {
        if (!map.TryGetValue(toolId, out var entry))
        {
            entry = (ecosystem, new List<string>());
            map[toolId] = entry;
        }
        entry.Reasons.Add(reason);
    }

    private static bool HasFile(string filesKey, params string[] names)
    {
        foreach (var name in names)
        {
            if (filesKey.Contains($"|{name}|", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static void CollectEntries(
        string dir,
        int depth,
        int maxDepth,
        HashSet<string> fileNames,
        HashSet<string> dirNames,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                fileNames.Add(Path.GetFileName(file));
            }
        }
        catch { /* ignore restricted subdirs */ }

        if (depth >= maxDepth) return;

        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                dirNames.Add(name);

                // Special case: traverse .github to inspect workflows, skip heavy VCS dirs
                if (SkippedDirectories.Contains(name)) continue;

                CollectEntries(sub, depth + 1, maxDepth, fileNames, dirNames, ct);
            }
        }
        catch { /* ignore restricted subdirs */ }
    }
}
