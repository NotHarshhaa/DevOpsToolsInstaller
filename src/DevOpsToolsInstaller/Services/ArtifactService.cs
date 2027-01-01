using System.IO.Compression;
using DevOpsToolsInstaller.Models;

using DevOpsToolsInstaller.Helpers;

namespace DevOpsToolsInstaller.Services;

/// <summary>
/// Outcome of a post-download artifact action, surfaced to the UI.
/// </summary>
public sealed record ArtifactActionResult(bool Success, string Message);

/// <summary>
/// Performs the appropriate post-download action for a tool based on its
/// <see cref="ArtifactKind"/>:
///   • Installer → launch it (vendor handles its own UAC)
///   • Archive   → extract into Tools\&lt;id&gt; and open the folder
///   • Binary    → copy into Tools\bin (a single PATH-able folder) and open it
///   • Script    → open the containing folder for the user to review
///
/// The app never installs anything silently and never auto-runs a script.
/// </summary>
public static class ArtifactService
{
    /// <summary>
    /// Root folder where extracted archives and standalone binaries live:
    /// %LOCALAPPDATA%\DevOpsToolsInstaller\Tools
    /// </summary>
    public static string ToolsRoot
    {
        get
        {
            var folder = DevOpsToolsInstaller.Helpers.AppPaths.ToolsFolder;
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    /// <summary>
    /// Single folder for standalone CLI binaries. Users add this to PATH once
    /// and every "Binary" tool becomes available on the command line.
    /// </summary>
    public static string BinFolder
    {
        get
        {
            var folder = Path.Combine(ToolsRoot, "bin");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    /// <summary>
    /// Executes the correct action for the tool's artifact kind.
    /// </summary>
    public static ArtifactActionResult Perform(ToolDefinition tool, string downloadsFolder)
    {
        var sourcePath = Path.Combine(downloadsFolder, tool.FileName);
        if (!File.Exists(sourcePath))
        {
            return new ArtifactActionResult(
                false, $"{tool.FileName} not found — download it first.");
        }

        // Opt-in, user-authored pre-install hook. Only runs when hooks are
        // explicitly enabled in Settings; every command is written to the
        // audit log before it executes.
        if (SettingsService.HooksEnabled && HookService.HasHooks(tool.Id))
        {
            HookService.RunPreInstall(tool);
        }

        try
        {
            var result = tool.Kind switch
            {
                ArtifactKind.Installer => RunInstaller(tool, downloadsFolder),
                ArtifactKind.Archive   => ExtractArchive(tool, sourcePath),
                ArtifactKind.Binary    => InstallBinary(tool, sourcePath),
                ArtifactKind.Script    => RevealScript(sourcePath),
                _                      => RunInstaller(tool, downloadsFolder)
            };

            if (result.Success)
            {
                InstallHistoryService.RecordInstall(
                    tool.Id, tool.Name, tool.SelectedVersion, result.Message);

                // Archives and portable binaries are deployed once this returns.
                // Installers only had their wizard launched, so their state is
                // left to the installed-program scan.
                if (tool.Kind is ArtifactKind.Archive or ArtifactKind.Binary)
                {
                    tool.IsInstalled = true;
                    if (!string.IsNullOrWhiteSpace(tool.SelectedVersion))
                    {
                        tool.DetectedVersion = tool.SelectedVersion;
                    }
                }

                if (SettingsService.HooksEnabled && HookService.HasHooks(tool.Id))
                {
                    HookService.RunPostInstall(tool);
                }
            }

            return result;
        }
        catch (Exception ex)
        {
            return new ArtifactActionResult(false, $"{tool.Name}: {ex.Message}");
        }
    }

    private static ArtifactActionResult RunInstaller(ToolDefinition tool, string downloadsFolder)
    {
        var filePath = Path.Combine(downloadsFolder, tool.FileName);

        // Security policy: verify the vendor installer's Authenticode signature
        // before launching it, per the user's chosen strictness level.
        // Fail-closed: only a positively verified signature counts as trustworthy —
        // a failed/undetermined check (Unknown) is treated like an unsigned file.
        var signature = AuthenticodeService.VerifyFile(filePath);
        var isTrustworthy = signature.IsValid;

        if (!isTrustworthy && (SettingsService.SignaturePolicy == SignaturePolicy.BlockUnsigned || EnterprisePolicyService.IsUnsignedBlocked))
        {
            var reason = EnterprisePolicyService.IsUnsignedBlocked
                ? "corporate IT policy enforces blocking all unsigned installers."
                : "signature policy is set to block installers without a verified trusted signature. You can change this in Settings > Security.";

            ActivityLogService.Error(tool.Name, $"Blocked by signature policy: {signature.StatusBadge}");
            return new ArtifactActionResult(
                false,
                $"{tool.Name} was NOT launched: {reason} ({signature.StatusBadge})");
        }

        if (!isTrustworthy)
        {
            ActivityLogService.Warn(tool.Name, $"Launching installer with {signature.StatusBadge}");
        }
        else
        {
            ActivityLogService.Info(tool.Name, $"Signature check passed: {signature.StatusBadge}");
        }

        ActivityLogService.Info(tool.Name, $"Launching installer process: {tool.FileName}");
        LauncherService.Launch(tool, downloadsFolder);
        return new ArtifactActionResult(true, $"Launched {tool.Name} installer.");
    }

    private static ArtifactActionResult ExtractArchive(ToolDefinition tool, string sourcePath)
    {
        var fileName = Path.GetFileName(sourcePath);
        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();

        ActivityLogService.Info(tool.Name, $"Extracting {fileName} archive...");

        string target;
        if (ext == ".zip")
        {
            target = Path.Combine(ToolsRoot, tool.Id);
            Directory.CreateDirectory(target);
            ZipFile.ExtractToDirectory(sourcePath, target, overwriteFiles: true);
        }
        else if (fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
                 fileName.EndsWith(".tar.bz2", StringComparison.OrdinalIgnoreCase) ||
                 fileName.EndsWith(".tar.xz", StringComparison.OrdinalIgnoreCase) ||
                 fileName.EndsWith(".tar.zst", StringComparison.OrdinalIgnoreCase) ||
                 ext is ".tgz" or ".tbz2" or ".txz" or ".tar")
        {
            // Tar-based archives are extracted with the bsdtar.exe shipped with
            // Windows 10 1803+ (handles gzip/bzip2/x/zstd compression natively).
            target = ExtractTarArchive(tool, sourcePath);
        }
        else
        {
            // Only .zip and tar-based archives can be extracted in-process;
            // open the file's folder so the user can handle other formats
            // (.7z, standalone .exe archives) with their own tools.
            LauncherService.OpenDownloadsFolder(Path.GetDirectoryName(sourcePath)!);
            return new ArtifactActionResult(
                true, $"{tool.Name}: opened folder ({ext} archives need manual extraction).");
        }

        // Copy any contained executables to Tools\bin so users only need Tools\bin on PATH
        var bin = BinFolder;
        var exes = Directory.GetFiles(target, "*.exe", SearchOption.AllDirectories);
        var copiedNames = new System.Collections.Generic.List<string>();

        foreach (var exePath in exes)
        {
            var fileName2 = Path.GetFileName(exePath);
            try
            {
                var dest = Path.Combine(bin, fileName2);
                File.Copy(exePath, dest, overwrite: true);
                copiedNames.Add(fileName2);
            }
            catch
            {
                // Best effort copying to bin
            }
        }

        LauncherService.OpenDownloadsFolder(target);

        var onPath = IsOnUserPath(bin);
        var pathHint = onPath
            ? "Executable(s) ready in Tools\\bin on your PATH."
            : "Executable(s) copied to Tools\\bin (add it to your PATH to use anywhere).";

        var extraInfo = copiedNames.Count > 0 ? $" {pathHint}" : "";
        ActivityLogService.Success(tool.Name, $"Installation complete: {tool.Name} deployed to Tools\\{tool.Id}.{extraInfo}");
        return new ArtifactActionResult(true, $"{tool.Name} extracted to Tools\\{tool.Id}.{extraInfo}");
    }

    /// <summary>
    /// Extracts a tar archive (optionally compressed) using the tar.exe bundled
    /// with Windows, into Tools\&lt;id&gt;. Throws on a non-zero tar exit code.
    /// </summary>
    private static string ExtractTarArchive(ToolDefinition tool, string sourcePath)
    {
        var target = Path.Combine(ToolsRoot, tool.Id);
        Directory.CreateDirectory(target);

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            // Absolute System32 path: a bare "tar.exe" is resolved through the
            // current directory and PATH — and Tools\bin (which this app fills
            // with downloaded executables) is typically on PATH, so a planted
            // or third-party tar.exe there could hijack archive extraction.
            FileName = SystemTarPath(),
            Arguments = $"-xf \"{sourcePath}\" -C \"{target}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };

        using var proc = System.Diagnostics.Process.Start(psi)
            ?? throw new IOException("Failed to start tar.exe for archive extraction.");

        // Drain stderr on a worker so a chatty tar.exe cannot deadlock the pipe,
        // and enforce a real timeout — a blocking ReadToEnd before WaitForExit
        // would hang forever if tar.exe never exits.
        var stderrTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(120_000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw new IOException("tar.exe timed out after 120 seconds while extracting the archive.");
        }
        var stderr = stderrTask.GetAwaiter().GetResult();

        if (proc.ExitCode != 0)
        {
            throw new IOException(
                $"tar.exe exited with code {proc.ExitCode}: {stderr.Trim()}");
        }

        return target;
    }

    private static string SystemTarPath()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
        if (!File.Exists(path))
        {
            throw new IOException(
                "tar.exe was not found in System32. Tar archives need Windows 10 1803 or later.");
        }
        return path;
    }

    /// <summary>
    /// Removes executables associated with an extracted archive from Tools\bin.
    /// </summary>
    public static void RemoveArchiveBinaries(ToolDefinition tool)
    {
        try
        {
            var target = Path.Combine(ToolsRoot, tool.Id);
            if (Directory.Exists(target))
            {
                foreach (var exePath in Directory.GetFiles(target, "*.exe", SearchOption.AllDirectories))
                {
                    var binPath = Path.Combine(BinFolder, Path.GetFileName(exePath));
                    if (File.Exists(binPath))
                    {
                        try { File.Delete(binPath); } catch { }
                    }
                }
            }
        }
        catch
        {
            // Best effort
        }
    }

    private static ArtifactActionResult InstallBinary(ToolDefinition tool, string sourcePath)
    {
        if (EnterprisePolicyService.IsUnsignedBlocked || SettingsService.SignaturePolicy == SignaturePolicy.BlockUnsigned)
        {
            var signature = AuthenticodeService.VerifyFile(sourcePath);
            if (!signature.IsValid)
            {
                var reason = EnterprisePolicyService.IsUnsignedBlocked
                    ? "corporate IT policy enforces blocking all unsigned binaries."
                    : "signature policy is set to block binaries without a verified trusted signature.";
                ActivityLogService.Error(tool.Name, $"Blocked by signature policy: {signature.StatusBadge}");
                return new ArtifactActionResult(
                    false,
                    $"{tool.Name} cannot be installed because {reason} Status: {signature.StatusBadge}.");
            }
        }

        var bin = BinFolder;
        var destPath = Path.Combine(bin, tool.FileName);
        File.Copy(sourcePath, destPath, overwrite: true);

        LauncherService.OpenDownloadsFolder(bin);

        var onPath = IsOnUserPath(bin);
        var hint = onPath
            ? "It's on your PATH and ready to use."
            : "Add this folder to your PATH to use it from any terminal.";
        return new ArtifactActionResult(true, $"{tool.Name} copied to Tools\\bin. {hint}");
    }

    private static ArtifactActionResult RevealScript(string sourcePath)
    {
        // Never auto-run remote scripts. Open the folder so the user can review.
        LauncherService.OpenDownloadsFolder(Path.GetDirectoryName(sourcePath)!);
        return new ArtifactActionResult(
            true, "Script downloaded — review it, then run it yourself.");
    }

    /// <summary>
    /// Checks whether <paramref name="folder"/> is present in the current
    /// user's PATH environment variable.
    /// </summary>
    private static bool IsOnUserPath(string folder)
    {
        var userPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "";
        var processPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        var combined = userPath + Path.PathSeparator + processPath;

        return combined
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(p => string.Equals(
                p.Trim().TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
    }
}
