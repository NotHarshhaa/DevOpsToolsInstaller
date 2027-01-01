using System.Collections.Concurrent;
using System.Security.Cryptography;
using DevOpsToolsInstaller.Models;

namespace DevOpsToolsInstaller.Services;

public sealed class DownloadService
{
    private static readonly HttpClient Http;
    private static readonly ConcurrentDictionary<string, Lazy<Task>> ActiveDownloads = new();

    // Destination file path per tool id for every transfer that is currently
    // executing (including hash re-checks of already-downloaded files). The
    // storage manager consults this set so a cleanup never deletes a file
    // that is mid-download or mid-verification.
    private static readonly ConcurrentDictionary<string, string> ActiveDestinationFiles = new();

    /// <summary>
    /// Checks whether any transfer is currently writing to (or verifying) the
    /// file at <paramref name="filePath"/>. Cleanup features must skip such files.
    /// </summary>
    public static bool IsFileTransferActive(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        foreach (var active in ActiveDestinationFiles.Values)
        {
            if (string.Equals(active, filePath, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static DownloadService()
    {
        Http = new HttpClient(HttpConfigService.CreateHandler())
        {
            Timeout = TimeSpan.FromMinutes(30)
        };
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"DevOpsToolsInstaller/{AppUpdaterService.CurrentVersion} (Windows NT 10.0; Win64; x64)");
    }

    /// <summary>
    /// Current download folder configured by the user, defaulting to %LOCALAPPDATA%\DevOpsToolsInstaller\Downloads.
    /// </summary>
    public static string DefaultDownloadsFolder => SettingsService.DownloadsFolder;

    /// <summary>
    /// Downloads a single tool's installer with progress reporting.
    /// Skips if the file already exists, has non-zero size, and SHA256 matches.
    /// Deduplicates concurrent download requests for the same tool.
    /// </summary>
    public async Task DownloadAsync(
        ToolDefinition tool,
        string destinationFolder,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        // Lazy<Task> guarantees exactly one download starts per tool even when
        // concurrent callers race GetOrAdd (a plain factory can run twice).
        // The key includes the destination folder so concurrent callers targeting
        // different folders (e.g. a --downloads-folder override) each get their
        // own transfer instead of silently awaiting the first caller's.
        var key = DedupKey(tool, destinationFolder);
        var downloadTask = ActiveDownloads.GetOrAdd(
            key,
            _ => new Lazy<Task>(() => ExecuteDownloadAsync(tool, destinationFolder, progress, ct),
                LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            await downloadTask.Value;
        }
        finally
        {
            ActiveDownloads.TryRemove(key, out _);
        }
    }

    private static string DedupKey(ToolDefinition tool, string destinationFolder) =>
        $"{tool.Id}|{destinationFolder}";

    private static async Task ExecuteDownloadAsync(
        ToolDefinition tool,
        string destinationFolder,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        // Register the destination file as in-flight for the whole transfer
        // (download, verification, and the skip-path hash check) so cache
        // cleanup can never race a running transfer.
        var destPath = Path.Combine(destinationFolder, tool.FileName);
        ActiveDestinationFiles[destPath] = destPath;
        try
        {
            await ExecuteDownloadCoreAsync(tool, destinationFolder, progress, ct);
        }
        finally
        {
            ActiveDestinationFiles.TryRemove(destPath, out _);
        }
    }

    private const int MaxDownloadAttempts = 3;

    /// <summary>How long an open transfer may go without a single byte before it is retried.</summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

    private static async Task ExecuteDownloadCoreAsync(
        ToolDefinition tool,
        string destinationFolder,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        // Security: refuse to fetch executables over plain-text HTTP — an
        // attacker on the network could otherwise swap the binary mid-flight
        // even when the catalog itself is fetched over HTTPS.
        // Exception: Corporate-approved internal feed tools or local loopback sources.
        if (!Uri.TryCreate(tool.DownloadUrl, UriKind.Absolute, out var downloadUri) ||
            (downloadUri.Scheme != Uri.UriSchemeHttps &&
             downloadUri.Scheme != Uri.UriSchemeFile &&
             !(downloadUri.Scheme == Uri.UriSchemeHttp && (downloadUri.IsLoopback || tool.IsCorporateApproved))))
        {
            var msg = $"Blocked download: '{tool.DownloadUrl}' is not HTTPS.";
            ActivityLogService.Error(tool.Name, msg);
            throw new InvalidOperationException(msg);
        }

        // Enterprise Policy: Check allowed catalog and download sources
        if (!EnterprisePolicyService.IsUrlAllowed(tool.DownloadUrl))
        {
            var msg = $"Blocked by corporate IT policy: download URL '{tool.DownloadUrl}' is not in the allowed sources list.";
            ActivityLogService.Error(tool.Name, msg);
            throw new InvalidOperationException(msg);
        }

        // Enterprise Policy: Enforce SHA-256 verification
        if (EnterprisePolicyService.IsShaVerificationEnforced && string.IsNullOrEmpty(tool.Sha256))
        {
            var msg = $"Blocked by corporate IT policy: '{tool.Name}' does not declare a vendor SHA-256 digest.";
            ActivityLogService.Error(tool.Name, msg);
            throw new InvalidOperationException(msg);
        }

        // Callers may pass a folder that does not exist yet (a --downloads-folder
        // override, an offline-bundle target on a fresh USB drive, …).
        Directory.CreateDirectory(destinationFolder);

        var destPath = Path.Combine(destinationFolder, tool.FileName);
        var partialPath = destPath + ".partial";
        var metaPath = partialPath + ".meta";

        // Skip if already downloaded, non-empty, and hash matches
        if (File.Exists(destPath))
        {
            var fileInfo = new FileInfo(destPath);
            if (fileInfo.Length > 0)
            {
                if (string.IsNullOrEmpty(tool.Sha256) || await VerifyHashAsync(destPath, tool.Sha256, ct))
                {
                    tool.Progress = 100;
                    tool.Status = ToolStatus.Downloaded;
                    progress?.Report(100);
                    // The transfer is complete — stale resume state is no longer needed.
                    CleanupPartial(partialPath);
                    CleanupPartial(metaPath);
                    return;
                }
            }

            // 0-byte file or hash mismatch — discard it and re-download.
            CleanupPartial(destPath);
            if (File.Exists(destPath))
            {
                // The file could not be deleted (locked by another process).
                // Fail fast now rather than paying for a full transfer that can
                // only fail again at promotion time.
                throw new IOException(
                    $"'{destPath}' is locked by another process and could not be replaced. " +
                    "Close the file and try again.");
            }
        }

        tool.Status = ToolStatus.Downloading;
        ActivityLogService.Info(tool.Name, "Download started");

        try
        {
            // Transient network failures (dropped Wi-Fi, DNS blips, reset
            // connections) are retried with exponential backoff — each retry
            // resumes from the .partial file instead of starting over.
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (downloadUri.IsFile)
                    {
                        await CopyLocalSourceAsync(tool, downloadUri.LocalPath, destPath, partialPath, progress, ct);
                    }
                    else
                    {
                        await DownloadCoreAsync(tool, destPath, partialPath, metaPath, progress, ct);
                    }
                    break;
                }
                catch (Exception ex) when (attempt < MaxDownloadAttempts && IsTransient(ex))
                {
                    var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));
                    ActivityLogService.Warn(tool.Name,
                        $"Transient failure ({ex.Message}) — retrying in {delay.TotalSeconds:F0}s " +
                        $"(attempt {attempt + 1} of {MaxDownloadAttempts})");
                    await Task.Delay(delay, ct);
                }
            }

            tool.DownloadSpeed = string.Empty;
            tool.Progress = 100;
            tool.Status = ToolStatus.Downloaded;
            DownloadSchedulerService.Instance.ClearFailure(tool.Id);
            ActivityLogService.Success(tool.Name, "Download completed successfully");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Keep the .partial file so the next attempt resumes from here.
            tool.DownloadSpeed = string.Empty;
            tool.Status = ToolStatus.NotDownloaded;
            tool.Progress = 0;
            ActivityLogService.Warn(tool.Name, "Download cancelled — progress saved for resume");
            throw;
        }
        catch (Exception ex)
        {
            // Keep the .partial file so the next attempt resumes from here,
            // unless the failure means the partial is unusable.
            if (ex is CryptographicException)
            {
                CleanupPartial(partialPath);
                CleanupPartial(metaPath);
            }
            tool.DownloadSpeed = string.Empty;
            tool.Status = ToolStatus.Failed;
            tool.StatusText = $"Failed: {ex.Message}";
            tool.Progress = 0;
            DownloadSchedulerService.Instance.RecordFailure(tool.Id);
            ActivityLogService.Error(tool.Name, $"Download failed: {ex.Message}");
            throw;
        }
    }

    private static async Task DownloadCoreAsync(
        ToolDefinition tool,
        string destPath,
        string partialPath,
        string metaPath,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        // Resume support: a leftover .partial from an interrupted attempt
        // is continued via an HTTP Range request when the server allows it.
        long resumeOffset = 0;
        string? storedEtag = null;
        if (File.Exists(partialPath))
        {
            resumeOffset = new FileInfo(partialPath).Length;
            if (File.Exists(metaPath))
            {
                storedEtag = (await File.ReadAllTextAsync(metaPath, ct)).Trim();
            }
        }

        bool resumed = false;
        HttpResponseMessage? response = null;
        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, tool.DownloadUrl);
            if (resumeOffset > 0)
            {
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(resumeOffset, null);
            }

            var candidate = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

            // 416 Range Not Satisfiable: the .partial already holds every byte
            // (e.g. the app closed between the last write and verification) or
            // is larger than the remote file. Without this the partial would be
            // stuck forever — 416 is a definitive status that is never retried.
            if (resumeOffset > 0 && candidate.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                candidate.Dispose();
                ActivityLogService.Info(tool.Name,
                    "Partial file cannot be resumed (range not satisfiable) — restarting download");
                CleanupPartial(partialPath);
                CleanupPartial(metaPath);
                resumeOffset = 0;
                storedEtag = null;
                continue;
            }

            candidate.EnsureSuccessStatusCode();

            if (resumeOffset > 0 && candidate.StatusCode == System.Net.HttpStatusCode.PartialContent &&
                CanResumeSafely(candidate.Headers.ETag?.Tag, storedEtag))
            {
                resumed = true;
                response = candidate;
                ActivityLogService.Info(tool.Name,
                    $"Resuming download from {resumeOffset / (1024.0 * 1024.0):F1} MB");
                break;
            }

            if (resumeOffset == 0)
            {
                response = candidate;
                break;
            }

            // The server ignored the Range request, or the remote artifact has
            // changed since the .partial was written (e.g. a version-pinned URL
            // now serves a newer build). Resuming would splice bytes from two
            // different artifacts — discard the partial and restart.
            ActivityLogService.Info(tool.Name,
                "Partial file no longer matches the remote artifact — restarting download");
            candidate.Dispose();
            CleanupPartial(partialPath);
            CleanupPartial(metaPath);
            resumeOffset = 0;
            storedEtag = null;
        }

        using (response)
        {
            // Persist the artifact's identity (ETag) so a future resume can
            // verify the .partial still belongs to the same file.
            if (!resumed)
            {
                var freshEtag = response!.Headers.ETag?.Tag;
                if (freshEtag is not null)
                {
                    await File.WriteAllTextAsync(metaPath, freshEtag, ct);
                }
                else
                {
                    CleanupPartial(metaPath);
                }
            }

            var totalBytes = response.Content.Headers.ContentLength is { } len
                ? len + resumeOffset
                : -1L;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long lastSpeedBytes = 0;
            long lastSpeedTimeMs = 0;

            await using (var stream = await response.Content.ReadAsStreamAsync(ct))
            await using (var fileStream = new FileStream(
                partialPath,
                resumed ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                81920,
                true))
            {
                var buffer = new byte[81920]; // 80 KB chunks
                long totalRead = resumed ? resumeOffset : 0;
                int bytesRead;
                int lastReportedPct = -1;

                long throttleWindowBytes = 0;
                long throttleWindowStartMs = sw.ElapsedMilliseconds;

                while ((bytesRead = await ReadWithStallTimeoutAsync(stream, buffer, ct)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                    totalRead += bytesRead;

                    // Bandwidth throttling / speed limit (Settings -> Network)
                    var limitMBps = SettingsService.BandwidthLimitMBps;
                    if (limitMBps > 0)
                    {
                        long limitBytesPerSec = (long)limitMBps * 1024 * 1024;
                        throttleWindowBytes += bytesRead;
                        var windowElapsedMs = sw.ElapsedMilliseconds - throttleWindowStartMs;
                        var targetTimeMs = (double)throttleWindowBytes / limitBytesPerSec * 1000.0;
                        if (targetTimeMs > windowElapsedMs)
                        {
                            var delayMs = (int)(targetTimeMs - windowElapsedMs);
                            if (delayMs > 2)
                            {
                                await Task.Delay(Math.Min(delayMs, 1000), ct);
                            }
                        }
                        if (sw.ElapsedMilliseconds - throttleWindowStartMs >= 1000)
                        {
                            throttleWindowStartMs = sw.ElapsedMilliseconds;
                            throttleWindowBytes = 0;
                        }
                    }

                    var elapsedMs = sw.ElapsedMilliseconds;
                    if (elapsedMs - lastSpeedTimeMs >= 400)
                    {
                        var deltaBytes = totalRead - lastSpeedBytes;
                        var deltaTimeSec = (elapsedMs - lastSpeedTimeMs) / 1000.0;
                        var speedMBps = deltaTimeSec > 0 ? (deltaBytes / (1024.0 * 1024.0)) / deltaTimeSec : 0;
                        tool.DownloadSpeedMBps = speedMBps;
                        tool.DownloadSpeed = $"{speedMBps:F1} MB/s";
                        lastSpeedBytes = totalRead;
                        lastSpeedTimeMs = elapsedMs;

                        // Per-transfer ETA, derived from the instantaneous speed
                        // and the remaining byte count. Only meaningful once the
                        // server has advertised a total length and the transfer
                        // has settled into a measurable rate.
                        tool.DownloadEta = FormatEta(totalBytes - totalRead, speedMBps);
                    }

                    if (totalBytes > 0)
                    {
                        var pct = (double)totalRead / totalBytes * 100;

                        // Throttle UI notification to whole-number changes
                        var wholePct = (int)pct;
                        if (wholePct != lastReportedPct)
                        {
                            lastReportedPct = wholePct;
                            tool.Progress = pct;
                            progress?.Report(pct);
                        }
                    }
                }

                // Verify download was not cut short
                if (totalBytes > 0 && totalRead < totalBytes)
                {
                    throw new IOException(
                        $"Download ended prematurely ({totalRead} of {totalBytes} bytes received).");
                }
            }

            // Verify hash if specified
            if (!string.IsNullOrEmpty(tool.Sha256))
            {
                ActivityLogService.Info(tool.Name, "Verifying SHA-256 integrity checksum...");
                if (!await VerifyHashAsync(partialPath, tool.Sha256, ct))
                {
                    ActivityLogService.Error(tool.Name, $"SHA-256 checksum verification failed (expected: {tool.Sha256})");
                    // A corrupt partial cannot be resumed — discard it entirely.
                    CleanupPartial(partialPath);
                    throw new CryptographicException("SHA256 checksum verification failed.");
                }
                var shortHash = tool.Sha256.Length > 12 ? tool.Sha256[..12] + "…" : tool.Sha256;
                ActivityLogService.Success(tool.Name, $"SHA-256 checksum verified ({shortHash})");
            }

            // Promote the verified partial file to its final name.
            if (File.Exists(destPath))
            {
                File.Delete(destPath);
            }
            File.Move(partialPath, destPath);
            CleanupPartial(metaPath);

            // Security: tag the file with Mark-of-the-Web (Zone.Identifier) so
            // Windows SmartScreen / Microsoft Defender evaluate it the same way
            // as a browser download.
            ApplyMarkOfTheWeb(destPath);
        }
    }

    /// <summary>
    /// Reads the next chunk, failing when the server goes silent. HttpClient's own
    /// timeout stops applying once the headers arrive, so without this a dropped
    /// connection could leave a download "running" forever.
    /// </summary>
    private static async Task<int> ReadWithStallTimeoutAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(StallTimeout);
        try
        {
            return await stream.ReadAsync(buffer, stall.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException($"No data received for {StallTimeout.TotalSeconds:F0} seconds.");
        }
    }

    /// <summary>
    /// "Downloads" a tool whose source is a local or UNC path (file:// URL —
    /// offline bundles, internal file shares). HttpClient cannot fetch file://
    /// URIs, so the artifact is copied with progress instead, then put through
    /// the same SHA-256 verification and promotion as a network download.
    /// </summary>
    private static async Task CopyLocalSourceAsync(
        ToolDefinition tool,
        string sourcePath,
        string destPath,
        string partialPath,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException($"Local source '{sourcePath}' was not found.", sourcePath);
        }

        var totalBytes = new FileInfo(sourcePath).Length;
        await using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
        await using (var target = new FileStream(partialPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
        {
            var buffer = new byte[81920];
            long copied = 0;
            int read;
            int lastPct = -1;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
                copied += read;
                if (totalBytes > 0)
                {
                    var pct = (double)copied / totalBytes * 100;
                    if ((int)pct != lastPct)
                    {
                        lastPct = (int)pct;
                        tool.Progress = pct;
                        progress?.Report(pct);
                    }
                }
            }
        }

        if (!string.IsNullOrEmpty(tool.Sha256) && !await VerifyHashAsync(partialPath, tool.Sha256, ct))
        {
            ActivityLogService.Error(tool.Name, $"SHA-256 checksum verification failed (expected: {tool.Sha256})");
            CleanupPartial(partialPath);
            throw new CryptographicException("SHA256 checksum verification failed.");
        }

        if (File.Exists(destPath))
        {
            File.Delete(destPath);
        }
        File.Move(partialPath, destPath);
    }

    /// <summary>
    /// Decides whether an interrupted .partial may safely be resumed against
    /// the current response. When the server publishes an ETag, it must match
    /// the one recorded alongside the partial; when the server publishes none,
    /// there is nothing to compare and the resume proceeds as before.
    /// </summary>
    private static bool CanResumeSafely(string? currentEtag, string? storedEtag)
    {
        if (currentEtag is null) return true;
        if (storedEtag is null) return false;
        return string.Equals(storedEtag, currentEtag, StringComparison.Ordinal);
    }

    /// <summary>
    /// Network-level faults worth retrying with backoff. User cancellation
    /// and verification failures are excluded. A definitive HTTP status from the
    /// server (404, 403, 410, …) is never retried — only server-side errors (5xx),
    /// timeouts (408), rate limiting (429) and transport-level failures are.
    /// </summary>
    private static bool IsTransient(Exception ex)
    {
        if (ex is HttpRequestException hre && hre.StatusCode is { } status)
        {
            return (int)status >= 500 || (int)status is 408 or 429;
        }
        // TaskCanceledException wrapping a TimeoutException is HttpClient's own
        // timeout, not the user pressing Cancel.
        return ex is HttpRequestException or IOException ||
               ex is OperationCanceledException { InnerException: TimeoutException };
    }

    /// <summary>
    /// Formats a remaining-bytes / speed pair into a compact human-readable ETA.
    /// Returns an empty string when the total length is unknown or the transfer
    /// has not yet reached a measurable rate, so the UI can hide the label.
    /// </summary>
    private static string FormatEta(long remainingBytes, double speedMBps)
    {
        if (remainingBytes <= 0 || speedMBps <= 0.01)
            return string.Empty;

        var seconds = remainingBytes / (speedMBps * 1024.0 * 1024.0);
        if (seconds >= 3600)
            return $"~{seconds / 3600:F1} h";
        if (seconds >= 60)
            return $"~{seconds / 60:F0} min";
        return $"~{(int)Math.Max(1, seconds)} s";
    }

    /// <summary>
    /// Downloads multiple tools concurrently with a semaphore throttle.
    /// </summary>
    public async Task DownloadBatchAsync(
        IEnumerable<ToolDefinition> tools,
        string destinationFolder,
        int maxConcurrency = 3,
        CancellationToken ct = default)
    {
        using var semaphore = new SemaphoreSlim(maxConcurrency);

        var tasks = tools.Select(async tool =>
        {
            try
            {
                await semaphore.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                tool.Status = ToolStatus.NotDownloaded;
                tool.Progress = 0;
                return;
            }

            try
            {
                await DownloadAsync(tool, destinationFolder, progress: null, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                tool.Status = ToolStatus.NotDownloaded;
                tool.Progress = 0;
            }
            catch (Exception ex)
            {
                tool.Status = ToolStatus.Failed;
                tool.StatusText = $"Failed: {ex.Message}";
                DownloadSchedulerService.Instance.RecordFailure(tool.Id);
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);
    }

    /// <summary>
    /// Verifies a file's SHA256 against the expected hash.
    /// Returns false only for an actual hash mismatch — an I/O error while
    /// reading the file (locked, unreadable) propagates to the caller so a
    /// healthy artifact is never mistaken for a corrupt one and deleted.
    /// </summary>
    private static async Task<bool> VerifyHashAsync(
        string filePath, string expectedHash, CancellationToken ct)
    {
        await using var fs = File.OpenRead(filePath);
        var hashBytes = await SHA256.HashDataAsync(fs, ct);
        var actualHash = Convert.ToHexString(hashBytes);
        return string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Removes a partially-downloaded file safely.
    /// </summary>
    private static void CleanupPartial(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            /* best effort */
        }
    }

    /// <summary>
    /// Writes the Windows Mark-of-the-Web (Zone.Identifier alternate data
    /// stream, ZoneId=3 = Internet) onto a downloaded file so that
    /// SmartScreen and Microsoft Defender treat it as an internet download.
    /// Best-effort: a FAT/odd filesystem without ADS support is ignored.
    /// </summary>
    private static void ApplyMarkOfTheWeb(string filePath)
    {
        try
        {
            File.WriteAllText(
                filePath + ":Zone.Identifier",
                "[ZoneTransfer]\r\nZoneId=3\r\n");
        }
        catch
        {
            // Volume may not support alternate data streams.
        }
    }

    /// <summary>
    /// Checks whether a tool's installer has already been downloaded and is non-empty.
    /// </summary>
    public static bool IsAlreadyDownloaded(ToolDefinition tool, string destinationFolder)
    {
        var path = Path.Combine(destinationFolder, tool.FileName);
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    /// <summary>
    /// Makes sure an update does not reuse the previous release's file. With a
    /// known SHA-256 the download itself detects a stale artifact, so a file that
    /// already matches is kept; without one it has to be fetched again.
    /// </summary>
    public static void DiscardStaleArtifact(ToolDefinition tool, string destinationFolder)
    {
        if (string.IsNullOrEmpty(tool.Sha256))
        {
            DiscardDownloadedArtifact(tool, destinationFolder);
        }
    }

    /// <summary>
    /// Deletes a tool's downloaded artifact (and any resume state) so the next
    /// download fetches it afresh — used when updating to a newer version whose
    /// artifact file name matches the old one.
    /// </summary>
    public static void DiscardDownloadedArtifact(ToolDefinition tool, string destinationFolder)
    {
        var destPath = Path.Combine(destinationFolder, tool.FileName);
        CleanupPartial(destPath);
        CleanupPartial(destPath + ".partial");
        CleanupPartial(destPath + ".partial.meta");
    }
}
