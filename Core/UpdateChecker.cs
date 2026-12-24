using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace LaptopedWM.Core;

internal sealed record UpdateAssetInfo(string Name, string DownloadUrl);

internal sealed class UpdateInfo
{
    public required string Tag { get; init; }
    public required Version Version { get; init; }
    public required string ExeUrl { get; init; }
    public string? Sha256Url { get; init; }
    public required string ReleaseUrl { get; init; }
    public string? Notes { get; init; }
}

internal static class UpdateChecker
{
    private const string Repo = "snassyyyVLR/LaptopedWM";
    private const string ExeAssetName = "LaptopedWM.exe";
    private const string ChecksumsAssetName = "SHA256SUMS.txt";
    private const string UserAgent = "LaptopedWM";
    internal const string UpdateTempPrefix = "LaptopedWM-update-";

    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM");
    private static readonly string OptOutPath = Path.Combine(Dir, "updates-disabled");
    private static readonly string SkippedPath = Path.Combine(Dir, "skipped-update.txt");

    public static string ReleasesUrl => $"https://github.com/{Repo}/releases/latest";

    public static bool OptedOut => File.Exists(OptOutPath);

    /// <summary>The release tag the user chose to skip, or null when none is stored.</summary>
    public static string? SkippedTag => ReadSkippedTag(SkippedPath);

    /// <summary>Remembers <paramref name="tag"/> so automatic checks stop offering it. Empty clears it.</summary>
    public static void SkipTag(string? tag) => WriteSkippedTag(SkippedPath, tag);

    public static bool IsSkipped(string? tag) => IsSkippedTag(ReadSkippedTag(SkippedPath), tag);

    internal static string? ReadSkippedTag(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string tag = File.ReadAllText(path).Trim().TrimStart('\uFEFF').Trim();
            return tag.Length == 0 ? null : tag;
        }
        catch (Exception ex)
        {
            Log.Ex("UpdateChecker.ReadSkippedTag", ex);
            return null;
        }
    }

    internal static void WriteSkippedTag(string path, string? tag)
    {
        try
        {
            string trimmed = tag?.Trim() ?? "";
            if (trimmed.Length == 0)
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, trimmed);
        }
        catch (Exception ex) { Log.Ex("UpdateChecker.WriteSkippedTag", ex); }
    }

    internal static bool IsSkippedTag(string? skippedTag, string? tag)
    {
        if (string.IsNullOrWhiteSpace(skippedTag) || string.IsNullOrWhiteSpace(tag)) return false;
        return string.Equals(skippedTag.Trim(), tag.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static void DisableForever()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(OptOutPath, "1");
        }
        catch (Exception ex) { Log.Ex("UpdateChecker.DisableForever", ex); }
    }

    public static Version Current
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v ?? new Version(0, 0, 0, 0);
        }
    }

    /// <summary>
    /// Fetches the latest GitHub release and returns it if it is newer and ships an exe asset.
    /// Automatic checks (both flags false) return null when the user opted out or skipped this tag;
    /// manual checks pass both true.
    /// </summary>
    public static async Task<UpdateInfo?> GetUpdateAsync(bool ignoreOptOut = false, bool ignoreSkipped = false)
    {
        if (OptedOut && !ignoreOptOut)
        {
            Log.Write("UpdateChecker: automatic update check skipped (updates-disabled opt-out)");
            return null;
        }
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            string json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest");
            UpdateInfo? info = ParseLatestRelease(json, Current);
            if (info != null && !ignoreSkipped && IsSkipped(info.Tag))
            {
                Log.Write($"UpdateChecker: automatic update check skipped (version {info.Tag} skipped by user)");
                return null;
            }
            return info;
        }
        catch (Exception ex)
        {
            Log.Ex("UpdateChecker.GetUpdateAsync", ex);
            return null;
        }
    }

    /// <summary>Kept for existing callers: returns the newer release tag, or null.</summary>
    public static async Task<string?> GetNewerTagAsync()
    {
        UpdateInfo? info = await GetUpdateAsync();
        return info?.Tag;
    }

    /// <summary>
    /// Parses a GitHub "releases/latest" JSON payload. Returns null when the tag is not a valid
    /// version, is not newer than <paramref name="current"/>, or the release has no exe asset.
    /// </summary>
    internal static UpdateInfo? ParseLatestRelease(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        if (!root.TryGetProperty("tag_name", out var tagEl) || tagEl.ValueKind != JsonValueKind.String)
            return null;
        string? tag = tagEl.GetString();
        if (string.IsNullOrWhiteSpace(tag)) return null;
        tag = tag.Trim();

        if (!TryParseTagVersion(tag, out var latest)) return null;
        if (!IsNewer(latest, current)) return null;

        if (!root.TryGetProperty("assets", out var assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
            return null;

        UpdateAssetInfo? exeAsset = null;
        UpdateAssetInfo? sumsAsset = null;
        foreach (var asset in assetsEl.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            if (!asset.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String) continue;
            if (!asset.TryGetProperty("browser_download_url", out var urlEl) || urlEl.ValueKind != JsonValueKind.String) continue;
            string? name = nameEl.GetString();
            string? url = urlEl.GetString();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;

            if (string.Equals(name, ExeAssetName, StringComparison.OrdinalIgnoreCase) && exeAsset == null)
                exeAsset = new UpdateAssetInfo(name, url);
            else if (string.Equals(name, ChecksumsAssetName, StringComparison.OrdinalIgnoreCase) && sumsAsset == null)
                sumsAsset = new UpdateAssetInfo(name, url);
        }
        if (exeAsset == null) return null;

        string releaseUrl = "";
        if (root.TryGetProperty("html_url", out var htmlEl) && htmlEl.ValueKind == JsonValueKind.String)
            releaseUrl = htmlEl.GetString() ?? "";
        if (string.IsNullOrWhiteSpace(releaseUrl))
            releaseUrl = $"https://github.com/{Repo}/releases/tag/{tag}";

        string? notes = null;
        if (root.TryGetProperty("body", out var bodyEl) && bodyEl.ValueKind == JsonValueKind.String)
            notes = bodyEl.GetString();

        return new UpdateInfo
        {
            Tag = tag,
            Version = new Version(latest.Major, Math.Max(0, latest.Minor), Math.Max(0, latest.Build)),
            ExeUrl = exeAsset.DownloadUrl,
            Sha256Url = sumsAsset?.DownloadUrl,
            ReleaseUrl = releaseUrl,
            Notes = notes,
        };
    }

    internal static bool TryParseTagVersion(string tag, out Version version)
    {
        string num = tag.Trim().TrimStart('v', 'V');
        // Only keep the numeric prefix before any suffix such as "-beta.1".
        int cut = num.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0) num = num[..cut];
        if (Version.TryParse(num, out var parsed) && parsed.Major >= 0 && parsed.Minor >= 0)
        {
            version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
            return true;
        }
        version = new Version(0, 0, 0);
        return false;
    }

    internal static bool IsNewer(Version latest, Version current)
    {
        var curNorm = new Version(current.Major, Math.Max(0, current.Minor), Math.Max(0, current.Build));
        var latNorm = new Version(latest.Major, Math.Max(0, latest.Minor), Math.Max(0, latest.Build));
        return latNorm > curNorm;
    }

    internal static string ChecksumsUrlFor(UpdateInfo info) =>
        string.IsNullOrWhiteSpace(info.Sha256Url)
            ? $"https://github.com/{Repo}/releases/download/{info.Tag}/{ChecksumsAssetName}"
            : info.Sha256Url!;

    /// <summary>Parses a SHA256SUMS.txt body and returns the hash listed for <paramref name="fileName"/>.</summary>
    internal static string? ParseChecksumForFile(string sumsText, string fileName)
    {
        if (string.IsNullOrEmpty(sumsText) || string.IsNullOrWhiteSpace(fileName)) return null;
        string wanted = Path.GetFileName(fileName.Trim());
        foreach (string rawLine in sumsText.Split('\n'))
        {
            string line = rawLine.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int split = line.IndexOfAny(new[] { ' ', '\t' });
            if (split <= 0) continue;
            string hash = line[..split].Trim();
            string rest = line[(split + 1)..].Trim();
            if (rest.StartsWith('*')) rest = rest[1..];
            // Some manifests prefix the path with a directory; match the file name portion.
            int slash = rest.LastIndexOfAny(new[] { '/', '\\' });
            if (slash >= 0) rest = rest[(slash + 1)..];
            rest = rest.Trim();
            if (!string.Equals(rest, wanted, StringComparison.OrdinalIgnoreCase)) continue;
            if (hash.Length != 64 || !IsHex(hash)) continue;
            return hash.ToLowerInvariant();
        }
        return null;
    }

    private static bool IsHex(string s)
    {
        foreach (char c in s)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    /// <summary>True when <paramref name="value"/> is a 64-character hex SHA-256 digest.</summary>
    internal static bool IsSha256Hex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        string trimmed = value.Trim();
        return trimmed.Length == 64 && IsHex(trimmed);
    }

    internal static string ComputeSha256(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Throws <see cref="InvalidDataException"/> when the file's SHA-256 differs from the expected hash.</summary>
    internal static void VerifyChecksum(string filePath, string expectedSha256Hex)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256Hex))
            throw new InvalidOperationException("No checksum was provided for the update file.");
        string actual = ComputeSha256(filePath);
        if (!string.Equals(actual, expectedSha256Hex.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                $"Update file checksum mismatch for {Path.GetFileName(filePath)}: expected {expectedSha256Hex.Trim().ToLowerInvariant()}, got {actual}.");
    }

    /// <summary>
    /// Unique destination in the admin-only update directory for a downloaded update. A fresh
    /// random name per download keeps a same-user process from pre-creating or swapping the file
    /// at a predictable path, and the protected directory prevents standard users from writing.
    /// </summary>
    public static string NewUpdateDownloadPath() =>
        UpdateSecurity.NewPayloadPath(UpdateTempPrefix);

    /// <summary>
    /// True for update payload artifacts (<c>LaptopedWM-update-&lt;x&gt;.exe</c>), false for
    /// markers (<c>.txt</c>) and in-place replacement temp files (<c>.tmp</c>).
    /// </summary>
    internal static bool IsUpdateDownloadFileName(string? fileName)
    {
        string name = Path.GetFileName(fileName ?? "");
        return name.StartsWith(UpdateTempPrefix, StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && name.Length > UpdateTempPrefix.Length + ".exe".Length;
    }

    /// <summary>
    /// Downloads the release exe to <paramref name="destinationPath"/> and verifies its SHA-256
    /// against the release SHA256SUMS.txt. SHA256SUMS is mandatory. Returns the verified expected
    /// hash; pass it to the update helper so it can re-verify itself before applying.
    /// </summary>
    public static async Task<string> DownloadUpdateAsync(
        UpdateInfo info, string destinationPath, IProgress<double>? progress, CancellationToken ct)
    {
        if (info == null) throw new ArgumentNullException(nameof(info));
        if (string.IsNullOrWhiteSpace(destinationPath)) throw new ArgumentException("Destination path is required.", nameof(destinationPath));
        string fullDest = Path.GetFullPath(destinationPath);
        if (!UpdateSecurity.IsPathInUpdateRoot(fullDest))
            throw new InvalidOperationException(
                "Refusing to download an update outside the admin-only update directory.");
        string? destDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);

        // Checksum manifest first: without it we must not install anything.
        string expectedHash;
        try
        {
            string sumsText = await http.GetStringAsync(ChecksumsUrlFor(info), ct).ConfigureAwait(false);
            string? parsed = ParseChecksumForFile(sumsText, ExeAssetName);
            if (parsed == null)
            {
                TryDeleteFile(fullDest);
                throw new InvalidOperationException(
                    $"The update checksum file ({ChecksumsAssetName}) has no entry for {ExeAssetName}; update aborted.");
            }
            expectedHash = parsed;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TryDeleteFile(fullDest);
            Log.Ex("UpdateChecker.DownloadUpdateAsync.Checksums", ex);
            throw new InvalidOperationException(
                $"Could not download the update checksum file ({ChecksumsAssetName}); update aborted. {ex.Message}", ex);
        }

        // Stream the exe, hashing as we go.
        try
        {
            using var response = await http.GetAsync(info.ExeUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;

            await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dest = new FileStream(fullDest, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[81920];
            long readTotal = 0;
            double lastReported = -1;
            int n;
            while ((n = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            {
                await dest.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                hasher.AppendData(buffer, 0, n);
                readTotal += n;
                if (total is > 0)
                {
                    double fraction = Math.Clamp((double)readTotal / total.Value, 0, 1);
                    if (fraction - lastReported >= 0.005 || fraction >= 1)
                    {
                        lastReported = fraction;
                        progress?.Report(fraction);
                    }
                }
            }
            await dest.FlushAsync(ct).ConfigureAwait(false);
            dest.Close();

            string actual = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            if (!string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(fullDest);
                throw new InvalidDataException(
                    $"Update file checksum mismatch: expected {expectedHash}, got {actual}. The download was discarded.");
            }
            if (total is null or <= 0) progress?.Report(1.0);
            return expectedHash;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(fullDest);
            if (ex is OperationCanceledException) throw;
            Log.Ex("UpdateChecker.DownloadUpdateAsync", ex);
            throw;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Ex("UpdateChecker.TryDeleteFile", ex); }
    }

    /// <summary>
    /// Best-effort removal of old update payloads/markers from the admin-only update directory and
    /// legacy helper copies in %TEMP% (from versions before v1.9.4). The currently running helper
    /// exe is locked by Windows, so deletion of it simply fails and is ignored.
    /// </summary>
    internal static void CleanupStaleUpdateFiles(TimeSpan? minAge = null)
    {
        TimeSpan age = minAge ?? TimeSpan.FromHours(1);
        DateTime cutoff = DateTime.UtcNow - age;
        try
        {
            string root = UpdateSecurity.UpdateRoot;
            if (Directory.Exists(root))
            {
                foreach (string file in Directory.EnumerateFiles(root, UpdateTempPrefix + "*"))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) > cutoff) continue;
                        File.Delete(file);
                    }
                    catch (Exception ex) { Log.Ex("UpdateChecker.CleanupStaleUpdateFiles", ex); }
                }
            }
        }
        catch (Exception ex) { Log.Ex("UpdateChecker.CleanupStaleUpdateFiles", ex); }

        try
        {
            string temp = Path.GetTempPath();
            foreach (string file in Directory.EnumerateFiles(temp, UpdateTempPrefix + "*"))
            {
                if (!IsUpdateDownloadFileName(file)) continue;
                try
                {
                    if (File.GetLastWriteTimeUtc(file) > cutoff) continue;
                    File.Delete(file);
                }
                catch (Exception ex) { Log.Ex("UpdateChecker.CleanupStaleUpdateFiles", ex); }
            }
        }
        catch (Exception ex) { Log.Ex("UpdateChecker.CleanupStaleUpdateFiles", ex); }
    }
}
