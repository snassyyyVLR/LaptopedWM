using System.Security.Cryptography;
using System.Text;

namespace LaptopedWM.Core;

internal static class SnapStore
{
    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM", "snaps");

    /// <summary>
    /// Snapshot cache key. Legacy names sanitized every non-alphanumeric character to '_', so two
    /// distinct desktop/app keys could collide on one file; the hash suffix keeps every key unique.
    /// </summary>
    private static string FileNameFor(string appKey)
    {
        var sb = new StringBuilder(appKey.Length);
        foreach (char c in appKey) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        string name = sb.ToString();
        const int maxStem = 80;
        if (name.Length > maxStem) name = name[..maxStem];
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(appKey)))
            .ToLowerInvariant()[..12];
        return $"{name}_{hash}.jpg";
    }

    private static string LegacyNameFor(string appKey)
    {
        var sb = new StringBuilder(appKey.Length);
        foreach (char c in appKey) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        string name = sb.ToString();
        if (name.Length > 96) name = name[..96];
        return name + ".jpg";
    }

    private static string FileFor(string appKey) => Path.Combine(Dir, FileNameFor(appKey));

    public static string? PathIfExists(string appKey)
    {
        string p = FileFor(appKey);
        if (File.Exists(p)) return p;
        if (File.Exists(p + ".bak")) return p + ".bak";
        // Keep using the pre-hash snapshot cache entry when one exists; the next capture
        // replaces it under the collision-free name.
        string legacy = Path.Combine(Dir, LegacyNameFor(appKey));
        if (File.Exists(legacy)) return legacy;
        return File.Exists(legacy + ".bak") ? legacy + ".bak" : null;
    }

    public static void Save(string appKey, System.Drawing.Bitmap bmp)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            AtomicFile.Write(FileFor(appKey), stream => bmp.Save(stream, System.Drawing.Imaging.ImageFormat.Jpeg));
        }
        catch (Exception ex) { Log.Ex("SnapStore.Save", ex); }
    }
}
