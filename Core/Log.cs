namespace LaptopedWM.Core;

internal static class Log
{
    internal const long DefaultMaxBytes = 2 * 1024 * 1024;
    internal const int DefaultMaxBackups = 2;
    internal const int MaxExceptionChars = 8000;

    private static readonly string DefaultPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopedWM", "LaptopedWM.log");
    private static readonly object Gate = new();

    // Path/limits are only overridable through ConfigureForTests so tests never touch the real
    // AppData log.
    private static string _path = DefaultPath;
    private static long _maxBytes = DefaultMaxBytes;
    private static int _maxBackups = DefaultMaxBackups;

    internal static string DefaultLogPath => DefaultPath;

    internal static void ConfigureForTests(string path, long maxBytes = DefaultMaxBytes,
        int maxBackups = DefaultMaxBackups)
    {
        lock (Gate)
        {
            _path = path;
            _maxBytes = maxBytes;
            _maxBackups = maxBackups;
        }
    }

    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _path = DefaultPath;
            _maxBytes = DefaultMaxBytes;
            _maxBackups = DefaultMaxBackups;
        }
    }

    internal static string FormatLine(string msg, DateTime timestamp) =>
        $"{timestamp:HH:mm:ss.fff}  {msg}{Environment.NewLine}";

    /// <summary>Formats an exception with type, message and stack trace, capped to a sane size.</summary>
    internal static string FormatException(string where, Exception ex, int maxChars = MaxExceptionChars)
    {
        string text = $"EX {where}: {ex}";
        if (maxChars > 0 && text.Length > maxChars)
            text = text[..maxChars] + Environment.NewLine + "… (truncated)";
        return text;
    }

    public static void Write(string msg)
    {
        try
        {
            string entry = FormatLine(msg, DateTime.Now);
            lock (Gate)
            {
                WriteEntryLocked(_path, entry, _maxBytes, _maxBackups);
            }
        }
        catch { }
    }

    public static void Ex(string where, Exception ex)
    {
        try
        {
            string entry = FormatLine(FormatException(where, ex), DateTime.Now);
            lock (Gate)
            {
                WriteEntryLocked(_path, entry, _maxBytes, _maxBackups);
            }
        }
        catch { }
    }

    /// <summary>Appends one already-formatted entry, rotating first when the file is at the cap.
    /// Caller must hold <see cref="Gate"/>.</summary>
    internal static void WriteEntryLocked(string path, string entry, long maxBytes, int maxBackups)
    {
        string? dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
        try
        {
            RotateIfNeeded(path, maxBytes, maxBackups);
        }
        catch
        {
            // A failed rotation must not stop logging; fall through and append.
        }
        System.IO.File.AppendAllText(path, entry);
    }

    /// <summary>
    /// When <paramref name="path"/> is at or over <paramref name="maxBytes"/>, shifts
    /// path -> path.1 -> ... -> path.<paramref name="maxBackups"/>, dropping the oldest backup.
    /// Caller must hold <see cref="Gate"/>.
    /// </summary>
    internal static void RotateIfNeeded(string path, long maxBytes, int maxBackups)
    {
        if (maxBytes <= 0) return;
        var info = new System.IO.FileInfo(path);
        if (!info.Exists || info.Length < maxBytes) return;

        if (maxBackups <= 0)
        {
            info.Delete();
            return;
        }

        string oldest = $"{path}.{maxBackups}";
        if (System.IO.File.Exists(oldest)) System.IO.File.Delete(oldest);
        for (int i = maxBackups - 1; i >= 1; i--)
        {
            string src = $"{path}.{i}";
            if (System.IO.File.Exists(src))
                System.IO.File.Move(src, $"{path}.{i + 1}", overwrite: true);
        }
        System.IO.File.Move(path, $"{path}.1", overwrite: true);
    }
}
