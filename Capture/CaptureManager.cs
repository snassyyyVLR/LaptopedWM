using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using LaptopedWM.Core;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LaptopedWM.Capture;

internal sealed class CaptureManager : IDisposable
{
    private readonly ID3D11Device _d3d;
    private readonly ID3D11DeviceContext _ctx;
    private readonly ID2D1DeviceContext _d2d;
    private readonly IDirect3DDevice _rtDevice;

    private readonly Dictionary<IntPtr, WindowCapture> _caps = new();
    private readonly IconCache _iconCache;

    public ID2D1Bitmap? GetIcon(WindowItem it) => _iconCache.Get(it);
    public float PreviewScale { get; private set; } = 1f;
    private WindowCapture? _wallpaper;
    private IntPtr _wallpaperHwnd;
    private ID2D1Bitmap? _staticWallpaper;
    private string? _staticPath;
    private int _targetFps = 30;
    // Windows belonging to full-rate apps: 60 fps at full resolution and exempt from the
    // fullscreen capture pause. Empty by default, so the normal perf path is unchanged.
    private readonly HashSet<IntPtr> _fullRate = new();

    private float ScaleFor(IntPtr hwnd) =>
        _fullRate.Contains(hwnd) ? 1f : PreviewScale;

    private int FpsFor(IntPtr hwnd) =>
        _fullRate.Contains(hwnd) ? 60 : _targetFps;

    public ID2D1Bitmap? WallpaperBitmap => _wallpaper?.Bitmap ?? _staticWallpaper;

    /// <summary>True when the backdrop is a live window capture (animated wallpaper) rather
    /// than the static desktop image; the renderer only caches the blurred static backdrop.</summary>
    public bool WallpaperIsLive => _wallpaper?.Bitmap != null;

    public static bool IsSupported
    {
        get { try { return GraphicsCaptureSession.IsSupported(); } catch { return false; } }
    }

    /// <summary>Sets the preview downscale factor ([0.25, 1.0]) for all window captures.
    /// Full-rate app windows and wallpaper captures always stay at full resolution.</summary>
    public void SetPreviewScale(float scale)
    {
        PreviewScale = WindowCapture.ClampPreviewScale(scale);
        foreach (var (hwnd, cap) in _caps)
            cap.SetPreviewScale(ScaleFor(hwnd));
    }

    /// <summary>Marks windows whose app is a full-rate exception: captured at 60 fps and full
    /// resolution instead of the throttled preview path.</summary>
    public void SetFullRateWindows(IEnumerable<IntPtr>? hwnds)
    {
        _fullRate.Clear();
        if (hwnds != null)
            foreach (IntPtr h in hwnds) _fullRate.Add(h);
        foreach (var (hwnd, cap) in _caps)
        {
            cap.SetTargetFps(FpsFor(hwnd));
            cap.SetPreviewScale(ScaleFor(hwnd));
        }
    }

    private WindowCapture CreateCapture(IntPtr hwnd)
    {
        var cap = new WindowCapture(hwnd, _d3d, _ctx, _d2d, _rtDevice);
        cap.SetPreviewScale(ScaleFor(hwnd));
        cap.SetTargetFps(FpsFor(hwnd));
        return cap;
    }

    /// <summary>Throttles Windows.Graphics.Capture at the source to the rate the overlay actually
    /// samples (30 fps normally, 10 fps in battery saver). Full-rate apps stay at 60 fps.</summary>
    public void SetCaptureFps(int fps)
    {
        fps = Math.Clamp(fps, 5, 60);
        if (_targetFps == fps) return;
        _targetFps = fps;
        foreach (var (hwnd, cap) in _caps) cap.SetTargetFps(FpsFor(hwnd));
        _wallpaper?.SetTargetFps(fps);
    }

    /// <summary>Pumps only the full-rate captures (called at 60 Hz from the overlay loop).</summary>
    public bool UpdateFullRate()
    {
        if (_fullRate.Count == 0) return false;
        bool changed = false;
        List<IntPtr>? heal = null, drop = null;
        foreach (IntPtr hwnd in _fullRate)
        {
            if (_caps.TryGetValue(hwnd, out var cap))
                changed |= PumpOne(hwnd, cap, ref heal, ref drop);
        }
        if ((drop?.Count ?? 0) > 0 || (heal?.Count ?? 0) > 0) changed = true;
        ApplyDropHeal(drop, heal);
        return changed;
    }

    public CaptureManager(ID3D11Device d3d, ID3D11DeviceContext ctx, ID2D1DeviceContext d2d)
    {
        _d3d = d3d;
        _ctx = ctx;
        _d2d = d2d;

        using var dxgiDevice = d3d.QueryInterface<IDXGIDevice>();
        _rtDevice = CaptureInterop.CreateDirect3DDevice(dxgiDevice.NativePointer);
        _iconCache = new IconCache(d2d);
    }

    public void Sync(IReadOnlyList<WindowItem> items)
    {
        var wanted = new HashSet<IntPtr>();
        foreach (var it in items)
        {
            wanted.Add(it.Hwnd);
            _appKeys[it.Hwnd] = SnapshotKey(it);
            if (_caps.TryGetValue(it.Hwnd, out var existing))
            {
                if (!existing.IsClosed) continue;

                existing.Dispose();
                _caps.Remove(it.Hwnd);
            }
            try
            {
                _caps[it.Hwnd] = CreateCapture(it.Hwnd);
            }
            catch (Exception ex)
            {

                Core.Log.Ex($"WindowCapture ctor '{it.Title}'", ex);
            }
        }

        var stale = _caps.Keys.Where(h => !wanted.Contains(h)).ToList();
        foreach (var h in stale)
        {
            _caps[h].Dispose();
            _caps.Remove(h);
            _healAttempts.Remove(h);
        }
    }

    private readonly Dictionary<IntPtr, int> _healAttempts = new();
    private readonly Dictionary<IntPtr, int> _failCounts = new();

    public bool Update()
    {
        bool changed = false;
        List<IntPtr>? heal = null;
        List<IntPtr>? drop = null;
        foreach (var (hwnd, cap) in _caps)
        {
            if (_fullRate.Contains(hwnd)) continue; // pumped by UpdateFullRate at 60 Hz
            changed |= PumpOne(hwnd, cap, ref heal, ref drop);
        }
        if ((drop?.Count ?? 0) > 0 || (heal?.Count ?? 0) > 0) changed = true;
        ApplyDropHeal(drop, heal);
        try { changed |= _wallpaper?.Update() == true; } catch { }
        return changed;
    }

    private readonly List<IntPtr> _keyBuf = new();
    private int _rrCursor;

    public bool UpdateStaggered(int budget)
    {
        bool changed = false;
        if (_caps.Count > 0)
        {
            _keyBuf.Clear();
            _keyBuf.AddRange(_caps.Keys);
            int n = _keyBuf.Count;
            budget = Math.Min(budget, n);
            List<IntPtr>? heal = null, drop = null;
            for (int k = 0; k < budget; k++)
            {
                if (_rrCursor >= n) _rrCursor = 0;
                IntPtr hwnd = _keyBuf[_rrCursor++];
                if (_caps.TryGetValue(hwnd, out var cap))
                    changed |= PumpOne(hwnd, cap, ref heal, ref drop);
            }
            if ((drop?.Count ?? 0) > 0 || (heal?.Count ?? 0) > 0) changed = true;
            ApplyDropHeal(drop, heal);
        }
        try { changed |= _wallpaper?.Update() == true; } catch { }
        return changed;
    }

    private bool PumpOne(IntPtr hwnd, WindowCapture cap, ref List<IntPtr>? heal, ref List<IntPtr>? drop)
    {
        bool changed;
        try
        {
            changed = cap.Update();
            _failCounts.Remove(hwnd);
        }
        catch (Exception ex)
        {

            int f = _failCounts.GetValueOrDefault(hwnd) + 1;
            _failCounts[hwnd] = f;
            if (f >= 3) { Core.Log.Ex("Capture dropped (repeated failure)", ex); (drop ??= new()).Add(hwnd); }
            return false;
        }

        if (cap.HasContent && !cap.IsClosed) { _healAttempts.Remove(hwnd); return changed; }

        bool dead = cap.IsClosed || (!cap.HasContent && cap.LooksDead);
        if (dead && Native.NativeMethods.IsWindow(hwnd) &&
            _healAttempts.GetValueOrDefault(hwnd) < 5)
            (heal ??= new()).Add(hwnd);
        return changed;
    }

    private void ApplyDropHeal(List<IntPtr>? drop, List<IntPtr>? heal)
    {
        if (drop != null)
            foreach (var hwnd in drop)
            {
                try { _caps[hwnd].Dispose(); } catch { }
                _caps.Remove(hwnd);
                _healAttempts.Remove(hwnd);
                _failCounts.Remove(hwnd);
            }

        if (heal != null)
            foreach (var hwnd in heal)
                Rebuild(hwnd);
    }

    private void Rebuild(IntPtr hwnd)
    {
        _caps[hwnd].Dispose();
        _caps.Remove(hwnd);
        _healAttempts[hwnd] = _healAttempts.GetValueOrDefault(hwnd) + 1;
        try
        {
            _caps[hwnd] = CreateCapture(hwnd);
        }
        catch (Exception ex) { Core.Log.Ex("Rebuild capture", ex); }
    }

    /// <summary>Recreates a single capture after the real window changed size (frame pool matches
    /// the old window size, so a live resize needs a fresh session).</summary>
    public void RefreshWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !_caps.ContainsKey(hwnd)) return;
        _healAttempts[hwnd] = 0;
        Rebuild(hwnd);
    }

    public void SetWallpaper(IntPtr hwnd)
    {
        if (hwnd == _wallpaperHwnd && _wallpaper != null) return;
        _wallpaper?.Dispose();
        _wallpaper = null;
        _wallpaperHwnd = hwnd;
        if (hwnd == IntPtr.Zero) return;
        try
        {
            _wallpaper = new WindowCapture(hwnd, _d3d, _ctx, _d2d, _rtDevice);
            _wallpaper.SetTargetFps(_targetFps);
        }
        catch (Exception ex) { Core.Log.Ex("Wallpaper capture", ex); }
    }

    public void ClearWallpaper()
    {
        _wallpaper?.Dispose();
        _wallpaper = null;
        _wallpaperHwnd = IntPtr.Zero;
    }

    public void SetStaticWallpaper(string? path)
    {
        if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) { ClearStaticWallpaper(); return; }
        if (path == _staticPath && _staticWallpaper != null) return;
        ClearStaticWallpaper();
        _staticPath = path;
        try
        {
            // Composite the wallpaper onto an OPAQUE bitmap first. GDI+ loads some JPEGs with
            // alpha=0, and with premultiplied alpha that makes every pixel transparent (and the
            // blur effect then renders black) - which is why the wallpaper was invisible. Drawing
            // onto an opaque surface forces alpha=255, so premultiplied is correct and the blur
            // works.
            using var src = new System.Drawing.Bitmap(path);
            using var opaque = new System.Drawing.Bitmap(src.Width, src.Height,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(opaque))
            {
                g.Clear(System.Drawing.Color.Black);
                g.DrawImage(src, 0, 0, src.Width, src.Height);
            }

            var rect = new System.Drawing.Rectangle(0, 0, opaque.Width, opaque.Height);
            var data = opaque.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                var props = new BitmapProperties1(new Vortice.DCommon.PixelFormat(
                    Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
                    96f, 96f, BitmapOptions.None);
                _staticWallpaper = _d2d.CreateBitmap(
                    new Vortice.Mathematics.SizeI(opaque.Width, opaque.Height), data.Scan0, (uint)data.Stride, props);
            }
            finally { opaque.UnlockBits(data); }
        }
        catch (Exception ex) { Core.Log.Ex("Static wallpaper load", ex); }
    }

    public void ClearStaticWallpaper()
    {
        _staticWallpaper?.Dispose();
        _staticWallpaper = null;
        _staticPath = null;
    }

    public ID2D1Bitmap? GetBitmap(IntPtr hwnd) =>
        _caps.TryGetValue(hwnd, out var cap) && !cap.IsClosed && cap.HasContent ? cap.Bitmap : null;

    private readonly Dictionary<IntPtr, string> _appKeys = new();
    private readonly Dictionary<string, ID2D1Bitmap?> _snapCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _snapSaved = new(StringComparer.Ordinal);
    private readonly HashSet<string> _printTried = new(StringComparer.Ordinal);

    /// <summary>Stable per-desktop+app snapshot key (no hwnd): survives closing/reopening a window
    /// and matches WindowScanner.SnapshotKeyForWindow, so other-desktop tiles and bookmark cards
    /// find the snapshot of the window they refer to.</summary>
    private static string SnapshotKey(WindowItem item) =>
        item.DesktopId.HasValue ? $"{item.DesktopId.Value:N}|{item.AppKey}" : item.AppKey;

    public ID2D1Bitmap? GetSnapshot(WindowItem item)
    {
        string stableKey = SnapshotKey(item);
        if (_snapCache.TryGetValue(stableKey, out var cached)) return cached;

        ID2D1Bitmap? bmp = null;
        foreach (string key in SnapshotKeys(item))
        {
            string? path = SnapStore.PathIfExists(key);
            if (path == null) continue;
            bmp = LoadD2D(path);
            if (bmp != null) break;
        }
        // Cloaked (other desktop), minimized or no-longer-captured windows can't be read from a
        // live capture: ask the window itself to paint once (PrintWindow) so its tile/bookmark
        // shows a real frozen preview instead of a grey placeholder.
        if (bmp == null && item.Hwnd != IntPtr.Zero &&
            (item.IsOtherDesktop || item.IsMinimized || !_caps.ContainsKey(item.Hwnd)))
            bmp = TryPrintWindowSnapshot(item, stableKey);
        _snapCache[stableKey] = bmp;
        return bmp;
    }

    private IEnumerable<string> SnapshotKeys(WindowItem item)
    {
        yield return SnapshotKey(item);
        if (item.Hwnd != IntPtr.Zero) yield return WindowScanner.SnapshotKeyForWindow(item.Hwnd);
        yield return item.LayoutKey;
    }

    private ID2D1Bitmap? TryPrintWindowSnapshot(WindowItem item, string snapshotKey)
    {
        if (_printTried.Contains(snapshotKey)) return null;
        _printTried.Add(snapshotKey);
        IntPtr hwnd = item.Hwnd;
        try
        {
            if (hwnd == IntPtr.Zero || !Native.NativeMethods.IsWindow(hwnd)) return null;
            Native.NativeMethods.RECT r;
            if (!Native.NativeMethods.GetExtendedFrameBounds(hwnd, out r) || r.Width <= 0 || r.Height <= 0)
                if (!Native.NativeMethods.GetWindowRect(hwnd, out r)) return null;
            int w = r.Width, h = r.Height;
            if (w < 16 || h < 16 || w > 4096 || h > 4096) return null;
            using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            bool ok;
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                try { ok = Native.NativeMethods.PrintWindow(hwnd, hdc, 2 /* PW_RENDERFULLCONTENT */); }
                finally { g.ReleaseHdc(hdc); }
            }
            if (!ok || IsNearlyBlack(bmp)) return null;
            SnapStore.Save(snapshotKey, bmp);
            _snapSaved[snapshotKey] = DateTime.UtcNow;
            string? path = SnapStore.PathIfExists(snapshotKey);
            return path != null ? LoadD2D(path) : null;
        }
        catch (Exception ex) { Core.Log.Ex("PrintWindowSnapshot", ex); return null; }
    }

    private static unsafe bool IsNearlyBlack(System.Drawing.Bitmap bmp)
    {
        var rect = new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            byte* p0 = (byte*)data.Scan0;
            int stepX = Math.Max(1, bmp.Width / 16), stepY = Math.Max(1, bmp.Height / 16);
            for (int y = 0; y < bmp.Height; y += stepY)
                for (int x = 0; x < bmp.Width; x += stepX)
                {
                    byte* px = p0 + (long)y * data.Stride + x * 4;
                    if (px[0] > 8 || px[1] > 8 || px[2] > 8) return false;
                }
        }
        finally { bmp.UnlockBits(data); }
        return true;
    }

    /// <summary>Win10 snapshot-on-focus: briefly capture the just-focused window (it's visible, so
    /// it renders) to grab one good frame and persist its snapshot, then pause it again so the
    /// capture border goes away. Returns true when finished (got a frame, or the window is gone).
    /// Called repeatedly by a timer while the overlay is hidden.</summary>
    public bool FocusSnapshotStep(IntPtr hwnd, string? snapshotKey = null)
    {
        bool created = false;
        if (!_caps.TryGetValue(hwnd, out var cap) || cap.IsClosed)
        {
            if (!Native.NativeMethods.IsWindow(hwnd)) return true;
            try
            {
                cap = new WindowCapture(hwnd, _d3d, _ctx, _d2d, _rtDevice);
                cap.SetPreviewScale(ScaleFor(hwnd));
                cap.SetTargetFps(FpsFor(hwnd));
                _caps[hwnd] = cap;
                if (!string.IsNullOrEmpty(snapshotKey)) _appKeys[hwnd] = snapshotKey;
                created = true;
            }
            catch (Exception ex)
            {
                Core.Log.Ex("FocusSnapshotStep.Create", ex);
                return true;
            }
        }
        try
        {
            cap.Resume();   // starts a session if it was paused (no-op if already running)
            cap.Update();   // pull whatever frame is ready
        }
        catch
        {
            if (created)
            {
                try { cap.Dispose(); } catch { }
                _caps.Remove(hwnd);
                _appKeys.Remove(hwnd);
            }
            return true;
        }

        if (cap.HasContent)
        {
            SaveSnapshotOne(hwnd, cap, DateTime.UtcNow, 0.0);
            if (created)
            {
                try { cap.Dispose(); } catch { }
                _caps.Remove(hwnd);
                _appKeys.Remove(hwnd);
                _healAttempts.Remove(hwnd);
                _failCounts.Remove(hwnd);
            }
            else
            {
                cap.Pause();    // drop the capture border again
            }
            var sb = new System.Text.StringBuilder(80);
            Native.NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
            Core.Log.Write($"focus-snapshot saved: '{sb}'");
            return true;
        }
        return false;
    }

    public void SaveSnapshots(double minAgeSeconds = 1.5)
    {
        var now = DateTime.UtcNow;
        foreach (var (hwnd, cap) in _caps)
            SaveSnapshotOne(hwnd, cap, now, minAgeSeconds);
    }

    /// <summary>Saves one window's snapshot right now (e.g. just before it is minimized).</summary>
    public void SaveSnapshotFor(IntPtr hwnd)
    {
        if (_caps.TryGetValue(hwnd, out var cap))
            SaveSnapshotOne(hwnd, cap, DateTime.UtcNow, 0.0);
    }

    private bool SaveSnapshotOne(IntPtr hwnd, WindowCapture cap, DateTime now, double minAgeSeconds)
    {
        if (!cap.HasContent || cap.IsClosed) return false;
        if (!_appKeys.TryGetValue(hwnd, out var snapshotKey)) return false;
        if (minAgeSeconds > 0 && _snapSaved.TryGetValue(snapshotKey, out var when) &&
            (now - when).TotalSeconds < minAgeSeconds)
            return false;

        using var bmp = cap.ReadGoodBitmap();
        if (bmp == null) return false;
        SnapStore.Save(snapshotKey, bmp);
        _snapSaved[snapshotKey] = now;
        if (_snapCache.Remove(snapshotKey, out var old)) old?.Dispose();
        return true;
    }

    private ID2D1Bitmap? LoadD2D(string path)
    {
        try
        {
            using var bmp = new System.Drawing.Bitmap(path);
            var rect = new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                var props = new BitmapProperties1(new Vortice.DCommon.PixelFormat(
                    Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
                    96f, 96f, BitmapOptions.None);
                return _d2d.CreateBitmap(new Vortice.Mathematics.SizeI(bmp.Width, bmp.Height),
                    data.Scan0, (uint)data.Stride, props);
            }
            finally { bmp.UnlockBits(data); }
        }
        catch (Exception ex) { Core.Log.Ex("LoadD2D snapshot", ex); return null; }
    }

    public float GetContentFade(IntPtr hwnd) =>
    _caps.TryGetValue(hwnd, out var cap) ? cap.ContentFade : 1f;

    public void PauseAll()
    {
        // Tear down every capture session/frame pool while hidden, including on Windows 11.
        // Keeping sessions warm cost background GPU/CPU and pool VRAM for every open window;
        // reopening resumes them through RefreshAll/Resume.
        foreach (var cap in _caps.Values) cap.Pause();
        _wallpaper?.Pause();
    }

    public void ResumeAll()
    {
        foreach (var cap in _caps.Values) cap.Resume();
        _wallpaper?.Resume();
    }

    /// <summary>Releases cached snapshot bitmaps (they reload from disk on demand).</summary>
    public void TrimCaches()
    {
        foreach (var bmp in _snapCache.Values) bmp?.Dispose();
        _snapCache.Clear();
        _printTried.Clear();
    }

    // The wallpaper capture runs a free-threaded frame pool on the Wallpaper Engine window. On
    // Win11 the tile captures stay warm (PauseAll early-returns), but a live capture of the
    // animated wallpaper is only needed while the canvas is visible. Leaving it running in the
    // background makes WE a second frame consumer and that causes choppiness on the desktop, so
    // pause it on hide and resume on open regardless of BorderRemovable.
    public void PauseWallpaper() => _wallpaper?.Pause();

    public void ResumeWallpaper() => _wallpaper?.Resume();

    public void RefreshAll()
    {
        // Win11 keeps capture sessions alive across opens, so a tile that lacks content is either
        // minimized or just hasn't rendered a frame yet. Tearing those down and rebuilding the
        // frame pool every open is ~40-60ms each of pure GPU work that can never succeed (WGC can't
        // capture a minimized window), and it is what blocks the UI thread long enough to show the
        // busy cursor. The per-frame Update heal loop already rebuilds genuinely dead captures, so
        // here only the truly closed ones need a synchronous refresh. Win10 path is unchanged.
        bool win11 = Native.NativeMethods.IsWindows11;
        foreach (var cap in _caps.Values)
        {
            if (cap.IsClosed || (!win11 && !cap.HasContent)) cap.Refresh();
            else cap.Resume();
        }
    }

    public void ResetHeal() => _healAttempts.Clear();

    /// <summary>Diagnostic dump of every capture's state - for tracking down blank tiles.</summary>
    public void LogState(string when)
    {
        Core.Log.Write($"--- captures @ {when} (border-removable={WindowCapture.BorderRemovable}, win11={Native.NativeMethods.IsWindows11}) ---");
        foreach (var (h, cap) in _caps)
        {
            var sb = new System.Text.StringBuilder(80);
            Native.NativeMethods.GetWindowText(h, sb, sb.Capacity);
            Core.Log.Write(
                $"  '{sb}' content={cap.HasContent} frames={cap.DiagFramesSeen} pending={cap.DiagHasPending} " +
                $"black={cap.DiagPendingBlack} empty={cap.DiagEmptyUpdates} pool={cap.DiagPool} closed={cap.IsClosed} " +
                $"iconic={Native.NativeMethods.IsIconic(h)} cloaked={Native.NativeMethods.IsWindowCloaked(h)}");
        }
    }

    public void Clear()
    {
        foreach (var cap in _caps.Values) cap.Dispose();
        _caps.Clear();
    }

    public void Dispose()
    {
        Clear();
        ClearWallpaper();
        ClearStaticWallpaper();
        foreach (var b in _snapCache.Values) b?.Dispose();
        _snapCache.Clear();
        _iconCache.Dispose();
        try { _rtDevice?.Dispose(); } catch { }
    }
}
