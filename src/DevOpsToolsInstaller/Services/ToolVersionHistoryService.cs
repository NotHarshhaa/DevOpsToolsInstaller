using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DevOpsToolsInstaller.Models;

namespace DevOpsToolsInstaller.Services;

/// <summary>
/// One published release offered as an installable version of a tool.
/// </summary>
/// <param name="Version">Version as the vendor names it ("1.9.5", "2.56.1.windows.2").</param>
/// <param name="TagName">The raw release tag / identifier, e.g. "v1.9.5".</param>
/// <param name="PublishedAt">When the vendor published the release (null when unknown).</param>
/// <param name="IsPrerelease">True for betas, release candidates, EAPs and other previews.</param>
/// <param name="WindowsAssetUrl">Direct download URL for this machine's Windows build, when
/// the source could identify one (null falls back to the catalog's URL-templating rules).</param>
/// <param name="WindowsAssetName">File name of that download.</param>
/// <param name="Sha256">Vendor-published SHA-256 of the download, when known up front.</param>
/// <param name="ChecksumUrl">Where the vendor publishes the checksum, resolved lazily by
/// <see cref="ToolVersionHistoryService.ResolveChecksumAsync"/> (a single-hash file, or a
/// SHA256SUMS-style list when <paramref name="ChecksumFileName"/> is set).</param>
/// <param name="ChecksumFileName">File name to look up inside a SHA256SUMS-style list.</param>
public sealed record ToolReleaseVersion(
    string Version,
    string TagName,
    DateTimeOffset? PublishedAt,
    bool IsPrerelease,
    string? WindowsAssetUrl,
    string? WindowsAssetName,
    string? Sha256 = null,
    string? ChecksumUrl = null,
    string? ChecksumFileName = null)
{
    /// <summary>True when the download can be hash-verified against a vendor checksum.</summary>
    public bool HasChecksum => !string.IsNullOrWhiteSpace(Sha256) || !string.IsNullOrWhiteSpace(ChecksumUrl);
}

/// <summary>Full release history for a tool plus where it came from.</summary>
/// <param name="Releases">Newest first.</param>
/// <param name="SourceName">Human-readable source, e.g. "GitHub releases · helm/helm".</param>
/// <param name="SourceUrl">Page the user can open to browse the vendor's archive.</param>
public sealed record ToolVersionHistory(
    IReadOnlyList<ToolReleaseVersion> Releases,
    string SourceName,
    string? SourceUrl);

/// <summary>Result of probing whether a specific download URL exists.</summary>
public sealed record DownloadAvailability(bool? IsAvailable, long? SizeBytes, string Message);

/// <summary>
/// A vendor that serves its catalog download from its own CDN but publishes
/// the same Windows binaries as GitHub Release assets. <see cref="AssetHint"/>
/// biases asset selection toward the vendor's file naming (e.g. the
/// installer/setup variant among several Windows binaries); null means the
/// best-scoring Windows asset is used as-is.
/// </summary>
internal sealed record FallbackRepo(string Owner, string Repo, string? AssetHint);

/// <summary>
/// Live version history for catalog tools, so users can install any older
/// release that still meets their requirements. The catalog's curated
/// <c>previousVersions</c> list goes stale; this reflects what the vendor
/// actually published. Supported sources:
/// <list type="bullet">
///   <item>GitHub Releases (full paged history, asset SHA-256 digests)</item>
///   <item>HashiCorp releases API (terraform, vault, packer, …) + SHA256SUMS</item>
///   <item>Kubernetes kubectl (dl.k8s.io) and Helm (get.helm.sh) + .sha256 files</item>
///   <item>Go (go.dev), Node.js (nodejs.org), Python (python.org), JetBrains IDEs</item>
/// </list>
/// Results are cached per source for <see cref="CacheLifetime"/>; failures
/// are never cached so network hiccups retry on the next open.
/// </summary>
public static class ToolVersionHistoryService
{
    /// <summary>How many recent releases the compact timelines show.</summary>
    public const int MaxVersions = 5;

    /// <summary>Upper bound on versions offered by the version browser.</summary>
    public const int MaxHistory = 250;

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Verified vendor-CDN → GitHub-releases mirrors: these tools' downloadable
    /// Windows artifacts ship as release assets even though their catalog URL
    /// points at a vendor CDN. Extend this table (with verification) only for
    /// repos that genuinely attach the binaries — a wrong entry would offer
    /// versions the vendor has never shipped for Windows.
    /// </summary>
    private static readonly Dictionary<string, FallbackRepo> FallbackRepos =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["kind"] = new FallbackRepo("kubernetes-sigs", "kind", null),
            ["minikube"] = new FallbackRepo("kubernetes", "minikube", "installer"),
            ["dbeaver"] = new FallbackRepo("dbeaver", "dbeaver", "setup"),
        };

    /// <summary>JetBrains product codes for the release-history API.</summary>
    private static readonly Dictionary<string, string> JetBrainsCodes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["intellij-idea-community"] = "IIU",
            ["pycharm-community"] = "PCP",
        };

    private static readonly HttpClient Http;

    static ToolVersionHistoryService()
    {
        Http = new HttpClient(HttpConfigService.CreateHandler())
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"DevOpsToolsInstaller/{AppUpdaterService.CurrentVersion} (Windows NT 10.0; Win64; x64)");
    }

    private static readonly ConcurrentDictionary<string, (DateTimeOffset FetchedAt, ToolVersionHistory History)> Cache = new();

    private static bool IsArm => RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    // ── Public API ──────────────────────────────────────────────────────

    /// <summary>True when a live release history can be fetched for the tool.</summary>
    public static bool CanFetchVersionHistory(ToolDefinition tool) => ResolveSourceKey(tool) is not null;

    /// <summary>
    /// Fetches the newest <see cref="MaxVersions"/> releases (compact timelines).
    /// Returns null when the tool has no known live source or the request failed.
    /// </summary>
    public static async Task<IReadOnlyList<ToolReleaseVersion>?> GetRecentReleasesAsync(
        ToolDefinition tool, CancellationToken ct = default)
    {
        var history = await GetVersionHistoryAsync(tool, ct);
        return history?.Releases.Take(MaxVersions).ToList();
    }

    /// <summary>
    /// Fetches the tool's full release history (up to <see cref="MaxHistory"/>
    /// entries, newest first) from the best source for its vendor. Returns null
    /// when no live source is known or every request failed — callers then fall
    /// back to the catalog's curated version list.
    /// </summary>
    public static async Task<ToolVersionHistory?> GetVersionHistoryAsync(
        ToolDefinition tool, CancellationToken ct = default)
    {
        var key = ResolveSourceKey(tool);
        if (key is null) return null;

        if (Cache.TryGetValue(key, out var cached) &&
            DateTimeOffset.UtcNow - cached.FetchedAt < CacheLifetime)
        {
            return cached.History;
        }

        try
        {
            ToolVersionHistory? history = key switch
            {
                "kubectl" => await FetchKubectlAsync(ct),
                "helm" => await FetchHelmAsync(ct),
                "go" => await FetchGoAsync(ct),
                "node" => await FetchNodeAsync(ct),
                "python" => await FetchPythonAsync(ct),
                _ when key.StartsWith("jetbrains:", StringComparison.Ordinal) =>
                    await FetchJetBrainsAsync(key["jetbrains:".Length..], ct),
                _ when key.StartsWith("hashicorp:", StringComparison.Ordinal) =>
                    await FetchHashiCorpAsync(key["hashicorp:".Length..], tool, ct),
                _ when key.StartsWith("github:", StringComparison.Ordinal) =>
                    await FetchGitHubAsync(key["github:".Length..], tool, ct),
                _ => null,
            };

            if (history is null || history.Releases.Count == 0) return null;
            Cache[key] = (DateTimeOffset.UtcNow, history);
            return history;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Never cache failures — a transient network error must retry.
            return null;
        }
    }

    /// <summary>
    /// Resolves the vendor-published SHA-256 for a release, downloading the
    /// checksum file when only its location is known. Returns null when the
    /// vendor publishes none or it could not be fetched.
    /// </summary>
    public static async Task<string?> ResolveChecksumAsync(ToolReleaseVersion release, CancellationToken ct = default)
    {
        if (IsSha256(release.Sha256)) return release.Sha256!.ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(release.ChecksumUrl)) return null;

        try
        {
            var text = await Http.GetStringAsync(release.ChecksumUrl, ct);
            foreach (var rawLine in text.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0) continue;
                var parts = line.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (!IsSha256(parts[0])) continue;

                if (string.IsNullOrEmpty(release.ChecksumFileName))
                    return parts[0].ToLowerInvariant();
                if (parts.Length > 1 &&
                    string.Equals(parts[^1].TrimStart('*'), release.ChecksumFileName, StringComparison.OrdinalIgnoreCase))
                    return parts[0].ToLowerInvariant();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Missing checksum is reported to the user; never fatal.
        }
        return null;
    }

    /// <summary>
    /// Probes a download URL without downloading it: HEAD first, then a
    /// one-byte ranged GET for CDNs that reject HEAD.
    /// </summary>
    public static async Task<DownloadAvailability> CheckAvailabilityAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return new DownloadAvailability(false, null, "Not a valid download URL.");

        try
        {
            using (var head = new HttpRequestMessage(HttpMethod.Head, uri))
            using (var resp = await Http.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (resp.IsSuccessStatusCode)
                {
                    var len = resp.Content.Headers.ContentLength;
                    return new DownloadAvailability(true, len, "Available");
                }
                if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    return new DownloadAvailability(false, null,
                        $"Not found ({(int)resp.StatusCode}) — the vendor doesn't publish this build for Windows.");
                }
            }

            using var get = new HttpRequestMessage(HttpMethod.Get, uri);
            get.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
            using var getResp = await Http.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, ct);
            if (getResp.IsSuccessStatusCode)
            {
                var len = getResp.Content.Headers.ContentRange?.Length ?? getResp.Content.Headers.ContentLength;
                if (len is 1) len = null; // server ignored the size; don't claim 1 byte
                return new DownloadAvailability(true, len, "Available");
            }
            return getResp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone
                ? new DownloadAvailability(false, null,
                    $"Not found ({(int)getResp.StatusCode}) — the vendor doesn't publish this build for Windows.")
                : new DownloadAvailability(null, null, $"Vendor answered {(int)getResp.StatusCode}; availability unknown.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DownloadAvailability(null, null, $"Couldn't reach the vendor ({ex.GetType().Name}); availability unknown.");
        }
    }

    // ── Source resolution ───────────────────────────────────────────────

    private static string? ResolveSourceKey(ToolDefinition tool)
    {
        var id = tool.Id ?? "";
        var url = tool.OriginalDownloadUrl;

        if (id.Equals("kubectl", StringComparison.OrdinalIgnoreCase)) return "kubectl";
        if (id.Equals("helm", StringComparison.OrdinalIgnoreCase)) return "helm";
        if (id.Equals("golang", StringComparison.OrdinalIgnoreCase)) return "go";
        if (id.Equals("nodejs", StringComparison.OrdinalIgnoreCase)) return "node";
        if (url.Contains("python.org/ftp/python/", StringComparison.OrdinalIgnoreCase)) return "python";
        if (JetBrainsCodes.TryGetValue(id, out var code)) return $"jetbrains:{code}";

        var hc = Regex.Match(url, @"releases\.hashicorp\.com/([^/]+)/", RegexOptions.IgnoreCase);
        if (hc.Success) return $"hashicorp:{hc.Groups[1].Value.ToLowerInvariant()}";

        var repo = ToolReleaseNotesService.GetGitHubRepo(url);
        if (repo is not null) return $"github:{repo.Value.Owner}/{repo.Value.Repo}";

        if (FallbackRepos.TryGetValue(id, out var fallback))
            return $"github:{fallback.Owner}/{fallback.Repo}";

        return null;
    }

    // ── GitHub ──────────────────────────────────────────────────────────

    private static async Task<ToolVersionHistory?> FetchGitHubAsync(string repoKey, ToolDefinition tool, CancellationToken ct)
    {
        FallbackRepos.TryGetValue(tool.Id, out var fallback);
        var assetHint = fallback?.AssetHint;
        var tagPrefix = GetTagPrefix(tool);

        var releases = new List<ToolReleaseVersion>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var page = 1; page <= 3 && releases.Count < MaxHistory; page++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{repoKey}/releases?per_page=100&page={page}");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Http.SendAsync(req, ct);
            if (!response.IsSuccessStatusCode)
            {
                if (page == 1) return null;
                break;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var count = 0;

            foreach (var rel in doc.RootElement.EnumerateArray())
            {
                count++;
                var tagName = GetString(rel, "tag_name");
                if (string.IsNullOrWhiteSpace(tagName)) continue;
                if (GetBool(rel, "draft")) continue;

                // Monorepos tag several products (kustomize/v5, api/v0, …):
                // keep only tags shaped like the catalog's own tag.
                if (!MatchesTagPrefix(tagName, tagPrefix)) continue;

                var version = VersionFromTag(tagName, tagPrefix);
                if (!seen.Add(version)) continue;

                var (assetUrl, assetName, digest) = PickWindowsAsset(rel, assetHint, tool, version);

                releases.Add(new ToolReleaseVersion(
                    Version: version,
                    TagName: tagName,
                    PublishedAt: GetDate(rel, "published_at"),
                    IsPrerelease: GetBool(rel, "prerelease"),
                    WindowsAssetUrl: assetUrl,
                    WindowsAssetName: assetName,
                    Sha256: digest));

                if (releases.Count >= MaxHistory) break;
            }

            if (count < 100) break;
        }

        return new ToolVersionHistory(releases, $"GitHub releases · {repoKey}", $"https://github.com/{repoKey}/releases");
    }

    /// <summary>
    /// The part of the catalog's release tag before the version, e.g. "v",
    /// "kustomize/v", "jq-", "core@", "edge-" — or "" for bare versions.
    /// </summary>
    private static string GetTagPrefix(ToolDefinition tool)
    {
        var m = Regex.Match(tool.OriginalDownloadUrl, @"/releases/(?:download|tag)/([^/]+)/", RegexOptions.IgnoreCase);
        if (!m.Success) return "v";
        var tag = Uri.UnescapeDataString(m.Groups[1].Value);
        var digit = tag.IndexOfAny("0123456789".ToCharArray());
        return digit <= 0 ? "" : tag[..digit];
    }

    private static bool MatchesTagPrefix(string tag, string prefix)
    {
        // Treat "v" and "" as interchangeable: projects switch styles over time.
        var core = prefix.TrimEnd('v', 'V');
        if (!tag.StartsWith(core, StringComparison.OrdinalIgnoreCase)) return false;
        var rest = tag[core.Length..];
        if (rest.Length > 0 && (rest[0] == 'v' || rest[0] == 'V')) rest = rest[1..];
        return rest.Length > 0 && char.IsDigit(rest[0]);
    }

    private static string VersionFromTag(string tag, string prefix)
    {
        var core = prefix.TrimEnd('v', 'V');
        var rest = tag.StartsWith(core, StringComparison.OrdinalIgnoreCase) ? tag[core.Length..] : tag;
        return rest.TrimStart('v', 'V').Trim();
    }

    /// <summary>
    /// Picks the release asset that matches this machine and the catalog's
    /// artifact: an exact match on the catalog file name (with the version
    /// substituted) wins, then Windows + running architecture, then the
    /// catalog's file type.
    /// </summary>
    private static (string? Url, string? Name, string? Digest) PickWindowsAsset(
        JsonElement release, string? assetHint, ToolDefinition tool, string version)
    {
        if (!release.TryGetProperty("assets", out var assets) ||
            assets.ValueKind != JsonValueKind.Array)
        {
            return (null, null, null);
        }

        var expectedName = tool.PreviewFileNameForVersion(version);
        var expectedUrlName = Path.GetFileName(new Uri(tool.PreviewDownloadUrlForVersion(version)).LocalPath);
        var catalogExt = GetExtension(tool.OriginalFileName);

        (string Name, string Url, string? Digest, int Score)? best = null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = GetString(asset, "name");
            var url = GetString(asset, "browser_download_url");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;

            int score;
            if (string.Equals(name, expectedUrlName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase))
            {
                score = 100;
            }
            else
            {
                score = ScoreAsset(name, IsArm, assetHint);
                if (score < 0) continue;
                if (catalogExt.Length > 0 && name.EndsWith(catalogExt, StringComparison.OrdinalIgnoreCase)) score += 3;
            }

            var digestRaw = GetString(asset, "digest");
            var digest = digestRaw.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && IsSha256(digestRaw[7..])
                ? digestRaw[7..].ToLowerInvariant()
                : null;

            if (best is null || score > best.Value.Score)
                best = (name, url, digest, score);
        }

        return best is null ? (null, null, null) : (best.Value.Url, best.Value.Name, best.Value.Digest);
    }

    private static string GetExtension(string fileName)
    {
        if (fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)) return ".tar.gz";
        return Path.GetExtension(fileName);
    }

    /// <summary>Negative score excludes the asset; higher is a better match.</summary>
    private static int ScoreAsset(string name, bool isArm, string? assetHint)
    {
        var n = name.ToLowerInvariant();

        if (n.EndsWith(".sha256") || n.EndsWith(".sig") || n.EndsWith(".pem") || n.EndsWith(".asc") ||
            n.EndsWith(".sbom") || n.EndsWith(".json") || n.EndsWith(".txt") || n.EndsWith(".blockmap") ||
            n.EndsWith(".proof"))
        {
            return -1;
        }

        var isNativeWinInstaller = n.EndsWith(".exe") || n.EndsWith(".msi");
        if (!n.Contains("win") && !isNativeWinInstaller) return -1;

        // Guard against cross-platform archives ("darwin" contains "win").
        if (n.Contains("darwin") || n.Contains("macos") || n.Contains("apple") ||
            n.Contains("linux") || n.Contains("android") || n.Contains("solaris"))
        {
            return -1;
        }

        bool archOk = isArm
            ? n.Contains("arm64") || n.Contains("aarch64")
            : n.Contains("amd64") || n.Contains("x64") ||
              n.Contains("x86_64") || n.Contains("x86-64") || n.Contains("86_64") || n.Contains("win64");
        bool archExplicitlyOther = isArm
            ? !n.Contains("arm64") && !n.Contains("aarch64")
            : n.Contains("arm64") || n.Contains("aarch64") || n.Contains("386") || n.Contains("ia32");

        var score = 0;
        if (archOk) score += 4;
        else if (archExplicitlyOther) score -= 4;
        else score += 2;

        if (isNativeWinInstaller && !n.Contains("win")) score += 3;
        else if (isNativeWinInstaller) score += 5;
        else if (n.EndsWith(".zip")) score += 4;
        else if (n.EndsWith(".tar.gz") || n.EndsWith(".tgz")) score += 2;

        if (!string.IsNullOrEmpty(assetHint) && n.Contains(assetHint)) score += 6;

        return score;
    }

    // ── Kubernetes kubectl ──────────────────────────────────────────────

    private static async Task<ToolVersionHistory?> FetchKubectlAsync(CancellationToken ct)
    {
        var arch = IsArm ? "arm64" : "amd64";
        var tags = await FetchGitHubTagsAsync("kubernetes/kubernetes", 2, ct);
        if (tags is null) return null;

        var releases = tags
            .Where(t => Regex.IsMatch(t.Tag, @"^v\d+\.\d+\.\d+"))
            .Select(t =>
            {
                var url = $"https://dl.k8s.io/release/{t.Tag}/bin/windows/{arch}/kubectl.exe";
                return new ToolReleaseVersion(t.Tag[1..], t.Tag, t.PublishedAt, t.IsPrerelease,
                    url, "kubectl.exe", ChecksumUrl: url + ".sha256");
            })
            .ToList();

        return new ToolVersionHistory(releases, "Kubernetes releases · dl.k8s.io", "https://kubernetes.io/releases/");
    }

    // ── Helm ────────────────────────────────────────────────────────────

    private static async Task<ToolVersionHistory?> FetchHelmAsync(CancellationToken ct)
    {
        var arch = IsArm ? "arm64" : "amd64";
        var tags = await FetchGitHubTagsAsync("helm/helm", 2, ct);
        if (tags is null) return null;

        var releases = tags
            .Where(t => Regex.IsMatch(t.Tag, @"^v\d+\.\d+\.\d+"))
            .Select(t =>
            {
                var name = $"helm-{t.Tag}-windows-{arch}.zip";
                var url = $"https://get.helm.sh/{name}";
                return new ToolReleaseVersion(t.Tag[1..], t.Tag, t.PublishedAt, t.IsPrerelease,
                    url, name, ChecksumUrl: url + ".sha256");
            })
            .ToList();

        return new ToolVersionHistory(releases, "Helm releases · get.helm.sh", "https://github.com/helm/helm/releases");
    }

    private sealed record GitHubTag(string Tag, DateTimeOffset? PublishedAt, bool IsPrerelease);

    private static async Task<List<GitHubTag>?> FetchGitHubTagsAsync(string repoKey, int pages, CancellationToken ct)
    {
        var list = new List<GitHubTag>();
        for (var page = 1; page <= pages; page++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{repoKey}/releases?per_page=100&page={page}");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Http.SendAsync(req, ct);
            if (!response.IsSuccessStatusCode) return page == 1 ? null : list;

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var count = 0;
            foreach (var rel in doc.RootElement.EnumerateArray())
            {
                count++;
                if (GetBool(rel, "draft")) continue;
                var tag = GetString(rel, "tag_name");
                if (string.IsNullOrWhiteSpace(tag)) continue;
                list.Add(new GitHubTag(tag, GetDate(rel, "published_at"), GetBool(rel, "prerelease")));
            }
            if (count < 100) break;
        }
        return list;
    }

    // ── HashiCorp ───────────────────────────────────────────────────────

    private static async Task<ToolVersionHistory?> FetchHashiCorpAsync(string product, ToolDefinition tool, CancellationToken ct)
    {
        var arch = IsArm ? "arm64" : "amd64";
        var ext = GetExtension(tool.OriginalFileName);
        var releases = new List<ToolReleaseVersion>();
        string? after = null;

        for (var page = 0; page < 6 && releases.Count < MaxHistory; page++)
        {
            var url = $"https://api.releases.hashicorp.com/v1/releases/{product}?limit=20" +
                      (after is null ? "" : $"&after={Uri.EscapeDataString(after)}");
            using var response = await Http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode) break;

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var count = 0;

            foreach (var rel in doc.RootElement.EnumerateArray())
            {
                count++;
                after = GetString(rel, "timestamp_created");
                var version = GetString(rel, "version");
                if (string.IsNullOrWhiteSpace(version)) continue;
                // Enterprise / HSM builds are separate products for licensed users.
                if (version.Contains("+ent", StringComparison.OrdinalIgnoreCase)) continue;

                string? buildUrl = null;
                if (rel.TryGetProperty("builds", out var builds) && builds.ValueKind == JsonValueKind.Array)
                {
                    foreach (var b in builds.EnumerateArray())
                    {
                        if (GetString(b, "os") != "windows" || GetString(b, "arch") != arch) continue;
                        var u = GetString(b, "url");
                        if (buildUrl is null || u.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) buildUrl = u;
                    }
                }
                if (buildUrl is null) continue; // no Windows build for this release

                var fileName = Path.GetFileName(new Uri(buildUrl).LocalPath);
                releases.Add(new ToolReleaseVersion(
                    version, $"v{version}", GetDate(rel, "timestamp_created"), GetBool(rel, "is_prerelease"),
                    buildUrl, fileName,
                    ChecksumUrl: GetString(rel, "url_shasums"), ChecksumFileName: fileName));
            }

            if (count < 20 || after is null) break;
        }

        if (releases.Count == 0) return null;
        return new ToolVersionHistory(releases, $"HashiCorp releases · {product}", $"https://releases.hashicorp.com/{product}/");
    }

    // ── Go ──────────────────────────────────────────────────────────────

    private static async Task<ToolVersionHistory?> FetchGoAsync(CancellationToken ct)
    {
        var arch = IsArm ? "arm64" : "amd64";
        using var response = await Http.GetAsync("https://go.dev/dl/?mode=json&include=all", ct);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var releases = new List<ToolReleaseVersion>();

        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (!rel.TryGetProperty("files", out var files)) continue;
            foreach (var f in files.EnumerateArray())
            {
                if (GetString(f, "os") != "windows" || GetString(f, "arch") != arch || GetString(f, "kind") != "installer")
                    continue;
                var fileName = GetString(f, "filename");
                var version = GetString(rel, "version").Replace("go", "");
                releases.Add(new ToolReleaseVersion(
                    version, GetString(rel, "version"), null, !GetBool(rel, "stable"),
                    $"https://go.dev/dl/{fileName}", fileName, Sha256: GetString(f, "sha256")));
                break;
            }
            if (releases.Count >= MaxHistory) break;
        }

        return new ToolVersionHistory(releases, "Go downloads · go.dev", "https://go.dev/dl/");
    }

    // ── Node.js ─────────────────────────────────────────────────────────

    private static async Task<ToolVersionHistory?> FetchNodeAsync(CancellationToken ct)
    {
        var arch = IsArm ? "arm64" : "x64";
        using var response = await Http.GetAsync("https://nodejs.org/dist/index.json", ct);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var releases = new List<ToolReleaseVersion>();

        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            var tag = GetString(rel, "version");
            if (!rel.TryGetProperty("files", out var files) ||
                !files.EnumerateArray().Any(f => f.GetString() == $"win-{arch}-msi"))
            {
                continue;
            }

            var version = tag.TrimStart('v');
            var fileName = $"node-{tag}-{arch}.msi";
            var isLts = rel.TryGetProperty("lts", out var lts) && lts.ValueKind == JsonValueKind.String;
            DateTimeOffset? date = DateTimeOffset.TryParse(GetString(rel, "date"), out var d) ? d : null;

            releases.Add(new ToolReleaseVersion(
                version, isLts ? $"{tag} · LTS {lts.GetString()}" : tag, date, version.Contains('-'),
                $"https://nodejs.org/dist/{tag}/{fileName}", fileName,
                ChecksumUrl: $"https://nodejs.org/dist/{tag}/SHASUMS256.txt", ChecksumFileName: fileName));

            if (releases.Count >= MaxHistory) break;
        }

        return new ToolVersionHistory(releases, "Node.js releases · nodejs.org", "https://nodejs.org/dist/");
    }

    // ── Python ──────────────────────────────────────────────────────────

    private static async Task<ToolVersionHistory?> FetchPythonAsync(CancellationToken ct)
    {
        var suffix = IsArm ? "arm64" : "amd64";
        using var response = await Http.GetAsync("https://www.python.org/api/v2/downloads/release/?is_published=true", ct);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var all = new List<ToolReleaseVersion>();

        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            var m = Regex.Match(GetString(rel, "name"), @"^Python (3\.(\d+)\.\d+)([a-z]+\d+)?$");
            if (!m.Success || int.Parse(m.Groups[2].Value) < 9) continue;

            var folder = m.Groups[1].Value;
            var version = folder + m.Groups[3].Value;
            var fileName = $"python-{version}-{suffix}.exe";
            DateTimeOffset? date = DateTimeOffset.TryParse(GetString(rel, "release_date"), out var d) ? d : null;

            all.Add(new ToolReleaseVersion(
                version, $"v{version}", date, GetBool(rel, "pre_release"),
                $"https://www.python.org/ftp/python/{folder}/{fileName}", fileName));
        }

        var releases = all
            .OrderByDescending(r => r.PublishedAt ?? DateTimeOffset.MinValue)
            .Take(MaxHistory)
            .ToList();
        return new ToolVersionHistory(releases, "Python releases · python.org", "https://www.python.org/downloads/windows/");
    }

    // ── JetBrains ───────────────────────────────────────────────────────

    private static async Task<ToolVersionHistory?> FetchJetBrainsAsync(string code, CancellationToken ct)
    {
        using var response = await Http.GetAsync(
            $"https://data.services.jetbrains.com/products/releases?code={code}&type=release&type=eap", ct);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (!doc.RootElement.TryGetProperty(code, out var list)) return null;

        var platform = IsArm ? "windowsARM64" : "windows";
        var releases = new List<ToolReleaseVersion>();
        foreach (var rel in list.EnumerateArray())
        {
            if (!rel.TryGetProperty("downloads", out var dl) || !dl.TryGetProperty(platform, out var win)) continue;
            var link = GetString(win, "link");
            if (string.IsNullOrWhiteSpace(link)) continue;

            DateTimeOffset? date = DateTimeOffset.TryParse(GetString(rel, "date"), out var d) ? d : null;
            releases.Add(new ToolReleaseVersion(
                GetString(rel, "version"), GetString(rel, "build"), date, GetString(rel, "type") != "release",
                link, Path.GetFileName(new Uri(link).LocalPath),
                ChecksumUrl: NullIfEmpty(GetString(win, "checksumLink"))));
            if (releases.Count >= MaxHistory) break;
        }

        return new ToolVersionHistory(releases, "JetBrains releases", "https://www.jetbrains.com/");
    }

    // ── JSON helpers ────────────────────────────────────────────────────

    private static string GetString(JsonElement e, string name)
        => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    private static bool GetBool(JsonElement e, string name)
        => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;

    private static DateTimeOffset? GetDate(JsonElement e, string name)
        => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && p.TryGetDateTimeOffset(out var d)
            ? d
            : null;

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static bool IsSha256(string? s)
        => !string.IsNullOrEmpty(s) && s.Length == 64 && s.All(Uri.IsHexDigit);
}
