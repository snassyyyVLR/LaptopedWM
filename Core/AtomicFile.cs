using System.Text;

namespace LaptopedWM.Core;

/// <summary>
/// Crash-safe replacement for File.WriteAllText: writes a sibling temp file, flushes it to disk,
/// then atomically swaps it over the live file and keeps the previous version as "&lt;file&gt;.bak".
/// A power loss or crash mid-write can no longer truncate the user's live state file.
/// </summary>
internal static class AtomicFile
{
    // All stores run on the UI thread today, but WorkspaceStore and snapshot/image stores can be
    // reached from background paths; serializing the swap keeps temp/backup names unique per file
    // and avoids two writers racing over the same .bak.
    private static readonly object Gate = new();

    public static void WriteAllText(string path, string contents, Encoding? encoding = null)
    {
        byte[] bytes = (encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)).GetBytes(contents);
        WriteAllBytes(path, bytes);
    }

    /// <summary>Reads the live file, falling back to the sibling ".bak" left by <see cref="Write"/>
    /// when the live file is missing. Returns null when neither exists.</summary>
    public static string? ReadAllTextOrBackup(string path)
    {
        try
        {
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }

        string bak = path + ".bak";
        if (File.Exists(bak))
        {
            Log.Write($"Recovered missing {Path.GetFileName(path)} from .bak");
            return File.ReadAllText(bak);
        }
        return null;
    }

    public static void WriteAllBytes(string path, byte[] bytes) =>
        Write(path, stream => stream.Write(bytes, 0, bytes.Length));

    public static void Write(string path, Action<Stream> write)
    {
        string full = Path.GetFullPath(path);
        lock (Gate)
        {
            string dir = Path.GetDirectoryName(full) ?? ".";
            Directory.CreateDirectory(dir);
            string tmp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    write(fs);
                    fs.Flush(flushToDisk: true);
                }

                if (File.Exists(full))
                {
                    string bak = full + ".bak";
                    try
                    {
                        if (File.Exists(bak)) File.Delete(bak);
                        File.Replace(tmp, full, bak, ignoreMetadataErrors: true);
                    }
                    catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or UnauthorizedAccessException)
                    {
                        // File.Replace needs a filesystem that supports ReplaceFile; fall back to
                        // copy-then-move so removable/network volumes still keep a backup.
                        Log.Ex("AtomicFile.ReplaceFallback", ex);
                        try { File.Copy(full, bak, overwrite: true); } catch { }
                        File.Move(tmp, full, overwrite: true);
                    }
                }
                else
                {
                    File.Move(tmp, full);
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }
}
