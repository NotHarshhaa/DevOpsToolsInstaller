using System;
using System.Collections.Generic;
using System.Linq;
using DevOpsToolsInstaller.Models;

namespace DevOpsToolsInstaller.Services;

public sealed record ToolPrerequisite(
    ToolDefinition Tool,
    string Reason);

/// <summary>
/// Resolves tool-to-tool runtime and CLI prerequisites across the catalog so users
/// are warned before installing wrapper CLIs without their core binaries.
/// </summary>
public static class ToolDependencyService
{
    private static readonly Dictionary<string, (string DepId, string Reason)[]> Dependencies =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["helmfile"] = new[]
            {
                ("helm", "Helmfile orchestrates Helm chart releases."),
                ("kubectl", "Required for Kubernetes cluster state diff/apply.")
            },
            ["k9s"] = new[] { ("kubectl", "K9s connects to clusters configured for kubectl.") },
            ["kubectx"] = new[] { ("kubectl", "Used alongside kubectl to switch contexts and namespaces.") },
            ["stern"] = new[] { ("kubectl", "Streams logs from Kubernetes pods via kubeconfig.") },
            ["kubeseal"] = new[] { ("kubectl", "Fetches the Sealed Secrets controller certificate via kubeconfig.") },
            ["kubelogin"] = new[]
            {
                ("kubectl", "kubelogin is a kubectl credential plugin."),
                ("azure-cli", "Used for Azure CLI token login mode against AKS.")
            },
            ["kubescape"] = new[] { ("kubectl", "Scans the cluster configured in your kubeconfig.") },
            ["tilt"] = new[] { ("kubectl", "Deploys and live-updates workloads on Kubernetes.") },
            ["headlamp"] = new[] { ("kubectl", "Connects to clusters configured in your kubeconfig.") },
            ["docker-compose"] = new[] { ("docker-desktop", "Compose needs a running Docker Engine.") },
            ["kustomize"] = new[] { ("kubectl", "Generates and applies Kubernetes manifests via kubectl.") },
            ["skaffold"] = new[] { ("kubectl", "Deploys built container workloads to Kubernetes.") },
            ["flux"] = new[] { ("kubectl", "Bootstraps and reconciles GitOps controllers on Kubernetes.") },
            ["istioctl"] = new[] { ("kubectl", "Manages Istio service mesh workloads on Kubernetes.") },
            ["velero"] = new[] { ("kubectl", "Interacts with Kubernetes backup CRDs and namespaces.") },
            ["cilium-cli"] = new[] { ("kubectl", "Installs and inspects Cilium CNI inside Kubernetes clusters.") },
            ["linkerd"] = new[] { ("kubectl", "Installs and checks Linkerd control plane on Kubernetes.") },
            ["tkn"] = new[] { ("kubectl", "Executes Tekton pipelines in Kubernetes clusters.") },
            ["argocd"] = new[] { ("kubectl", "Connects to Argo CD API servers in Kubernetes.") },
            ["eksctl"] = new[]
            {
                ("awscli", "Uses AWS IAM credentials and profiles from AWS CLI."),
                ("kubectl", "Updates kubeconfig and manages EKS cluster nodes.")
            },
            ["terragrunt"] = new[] { ("terraform", "Terragrunt is a thin wrapper executing Terraform/OpenTofu.") },
            ["tflint"] = new[] { ("terraform", "Lints Terraform HCL configurations alongside your Terraform workflow.") },
            ["infracost"] = new[] { ("terraform", "Parses Terraform modules and plans to estimate cloud cost.") },
            ["dive"] = new[] { ("docker-desktop", "Requires a Docker daemon/socket to inspect image layers.") },
            ["lazydocker"] = new[] { ("docker-desktop", "Manages local Docker containers, images, and Compose stacks.") },
            ["aws-sam-cli"] = new[]
            {
                ("awscli", "Shares AWS credentials and deployment configuration."),
                ("docker-desktop", "Needed for local Lambda container builds and invocations.")
            }
        };

    /// <summary>
    /// Returns transitive missing prerequisites in dependency-first order.
    /// Excludes tools already installed or downloaded/queued.
    /// </summary>
    public static IReadOnlyList<ToolPrerequisite> GetMissingPrerequisites(
        ToolDefinition target,
        IReadOnlyList<ToolDefinition> catalog)
    {
        var result = new List<ToolPrerequisite>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { target.Id };
        var catalogById = catalog.ToDictionary(t => t.Id, t => t, StringComparer.OrdinalIgnoreCase);
        var dlFolder = DownloadService.DefaultDownloadsFolder;

        Collect(target.Id, catalogById, dlFolder, visited, result);
        return result;
    }

    public static IReadOnlyList<ToolDefinition> GetDependents(
        ToolDefinition target,
        IReadOnlyList<ToolDefinition> catalog)
    {
        var catalogById = catalog.ToDictionary(t => t.Id, t => t, StringComparer.OrdinalIgnoreCase);
        var dependents = new List<ToolDefinition>();

        foreach (var (toolId, deps) in Dependencies)
        {
            if (deps.Any(d => string.Equals(d.DepId, target.Id, StringComparison.OrdinalIgnoreCase)) &&
                catalogById.TryGetValue(toolId, out var depTool))
            {
                dependents.Add(depTool);
            }
        }

        return dependents.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void Collect(
        string toolId,
        Dictionary<string, ToolDefinition> catalogById,
        string dlFolder,
        HashSet<string> visited,
        List<ToolPrerequisite> output)
    {
        if (!Dependencies.TryGetValue(toolId, out var directDeps)) return;

        foreach (var (depId, reason) in directDeps)
        {
            if (!visited.Add(depId)) continue;

            // Recurse first so deeper dependencies come before higher-level ones
            Collect(depId, catalogById, dlFolder, visited, output);

            if (!catalogById.TryGetValue(depId, out var depTool)) continue;
            if (depTool.IsInstalled ||
                depTool.Status == ToolStatus.Downloaded ||
                depTool.Status == ToolStatus.Downloading ||
                UninstallService.IsInstalled(depTool, dlFolder))
            {
                continue;
            }

            output.Add(new ToolPrerequisite(depTool, reason));
        }
    }
}
