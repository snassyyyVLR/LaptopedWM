using System.Drawing;
using System.Runtime.InteropServices;

namespace LaptopedWM.Core;

/// <summary>DWM live-thumbnail interop (dwmapi). A destination window (top-level, non-layered,
/// owned by the calling process, e.g. the overlay) receives a DWM-composited live copy of each
/// source window inside a client-area rectangle — no capture session, frame pool or texture copy.
/// Rect-only, uniform 2-D scale, drawn above the destination's own content; protected/DRM windows
/// appear black and minimized/cloaked sources freeze (the renderer keeps its snapshot/icon
/// fallback for those).</summary>
internal static class DwmThumbnails
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct DWM_THUMBNAIL_PROPERTIES
    {
        public uint dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        public int fVisible;
        public int fSourceClientAreaOnly;
    }

    public const uint DWM_TNP_RECTDESTINATION = 0x00000001;
    public const uint DWM_TNP_RECTSOURCE = 0x00000002;
    public const uint DWM_TNP_OPACITY = 0x00000004;
    public const uint DWM_TNP_VISIBLE = 0x00000008;
    public const uint DWM_TNP_SOURCECLIENTAREAONLY = 0x00000010;

    [DllImport("dwmapi.dll")]
    public static extern int DwmRegisterThumbnail(IntPtr hwndDestination, IntPtr hwndSource, out IntPtr phThumbnailId);

    [DllImport("dwmapi.dll")]
    public static extern int DwmUnregisterThumbnail(IntPtr hThumbnailId);

    [DllImport("dwmapi.dll")]
    public static extern int DwmUpdateThumbnailProperties(IntPtr hThumbnailId, ref DWM_THUMBNAIL_PROPERTIES ptnProperties);
}

/// <summary>Owns the DWM thumbnails for the overlay's overview tiles: registers a thumbnail per
/// visible tile window on the overlay HWND, updates destination rect/opacity only when they change
/// and unregisters thumbnails as tiles scroll away or the canvas hides.</summary>
internal sealed class DwmThumbnailHost : IDisposable
{
    public readonly record struct Target(IntPtr SourceHwnd, Rectangle Dest, byte Opacity, bool Visible, bool ClientAreaOnly);

    private sealed class Entry
    {
        public IntPtr Thumb;
        public Rectangle Dest;
        public byte Opacity = 255;
        public bool Visible = true;
        public bool ClientAreaOnly;
        public bool Failed;
        public long FailedAt;
    }

    private readonly IntPtr _destHwnd;
    private readonly Dictionary<IntPtr, Entry> _entries = new();

    public DwmThumbnailHost(IntPtr destHwnd) { _destHwnd = destHwnd; }

    /// <summary>Number of thumbnails currently registered and visible.</summary>
    public int ActiveCount { get; private set; }

    public int RegisteredCount => _entries.Count;

    /// <summary>Registers/updates thumbnails for the given targets and removes entries that are
    /// no longer present. Safe to call every render frame; unchanged tiles are not re-sent to DWM.</summary>
    public void Sync(IReadOnlyList<Target> targets)
    {
        var wanted = new HashSet<IntPtr>(targets.Count);
        foreach (var t in targets)
        {
            if (t.SourceHwnd == IntPtr.Zero || t.Dest.Width <= 0 || t.Dest.Height <= 0) continue;
            wanted.Add(t.SourceHwnd);

            if (!_entries.TryGetValue(t.SourceHwnd, out Entry? e))
            {
                int hr = DwmThumbnails.DwmRegisterThumbnail(_destHwnd, t.SourceHwnd, out IntPtr thumb);
                if (hr != 0)
                {
                    // Source cannot be thumbnailed right now (e.g. transiently cloaked); remember
                    // the failure but retry after a short delay so a tile never stays blank for
                    // the rest of the session (e.g. a the canvas is never hidden in desktop mode).
                    Log.Write($"dwm-thumb: register failed src=0x{t.SourceHwnd.ToInt64():X} hr=0x{hr:X8}");
                    _entries[t.SourceHwnd] = new Entry { Failed = true, FailedAt = Environment.TickCount64 };
                    continue;
                }
                e = new Entry { Thumb = thumb };
                _entries[t.SourceHwnd] = e;
            }
            if (e.Failed)
            {
                if (Environment.TickCount64 - e.FailedAt < 2000) continue;
                int hr = DwmThumbnails.DwmRegisterThumbnail(_destHwnd, t.SourceHwnd, out IntPtr thumb);
                if (hr != 0) { e.FailedAt = Environment.TickCount64; continue; }
                e.Failed = false;
                e.Thumb = thumb;
                e.Dest = Rectangle.Empty; // force the property update below
                Log.Write($"dwm-thumb: register recovered src=0x{t.SourceHwnd.ToInt64():X}");
            }

            if (e.Dest == t.Dest && e.Opacity == t.Opacity && e.Visible == t.Visible && e.ClientAreaOnly == t.ClientAreaOnly)
                continue;

            var props = new DwmThumbnails.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DwmThumbnails.DWM_TNP_RECTDESTINATION | DwmThumbnails.DWM_TNP_OPACITY |
                          DwmThumbnails.DWM_TNP_VISIBLE | DwmThumbnails.DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = new DwmThumbnails.RECT
                {
                    Left = t.Dest.Left, Top = t.Dest.Top, Right = t.Dest.Right, Bottom = t.Dest.Bottom,
                },
                opacity = t.Opacity,
                fVisible = t.Visible ? 1 : 0,
                fSourceClientAreaOnly = t.ClientAreaOnly ? 1 : 0,
            };
            if (DwmThumbnails.DwmUpdateThumbnailProperties(e.Thumb, ref props) != 0) continue;
            e.Dest = t.Dest;
            e.Opacity = t.Opacity;
            e.Visible = t.Visible;
            e.ClientAreaOnly = t.ClientAreaOnly;
        }

        foreach (var kv in _entries.ToList())
            if (!wanted.Contains(kv.Key)) RemoveEntry(kv.Key, kv.Value);

        ActiveCount = _entries.Values.Count(e => !e.Failed && e.Visible);
    }

    /// <summary>Unregisters every thumbnail (canvas hidden or closing).</summary>
    public void Clear()
    {
        foreach (var kv in _entries.ToList()) RemoveEntry(kv.Key, kv.Value);
        ActiveCount = 0;
    }

    /// <summary>Forces every registered thumbnail to re-send its properties on the next Sync.
    /// DWM can drop the composited copies (e.g. while a fullscreen app covered the screen or the
    /// destination window's region changed), and the cached properties would otherwise look
    /// unchanged and never be re-applied, leaving blank tiles.</summary>
    public void InvalidateProperties()
    {
        foreach (Entry e in _entries.Values)
            if (!e.Failed) e.Dest = Rectangle.Empty;
    }

    private void RemoveEntry(IntPtr source, Entry e)
    {
        if (!e.Failed && e.Thumb != IntPtr.Zero)
        {
            try { DwmThumbnails.DwmUnregisterThumbnail(e.Thumb); } catch { }
        }
        _entries.Remove(source);
    }

    public void Dispose() => Clear();
}
