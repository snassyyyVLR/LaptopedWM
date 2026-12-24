using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using LaptopedWM.Native;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.DCommon;
using AlphaMode = Vortice.DCommon.AlphaMode;

namespace LaptopedWM.Capture;

internal sealed class WindowCapture : IDisposable
{
    public IntPtr Hwnd { get; }

    private readonly ID3D11Device _d3d;
    private readonly ID3D11DeviceContext _ctx;
    private readonly ID2D1DeviceContext _d2d;

    private readonly GraphicsCaptureItem _item;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private readonly IDirect3DDevice _rtDevice;
    private SizeInt32 _poolSize;
    private bool _paused;

    internal static bool BorderRemovable = true;

    private ID3D11Texture2D? _pending;
    private ID3D11Texture2D? _good;
    private ID2D1Bitmap1? _goodBitmap;
    private ID2D1Bitmap1? _goodTargetBitmap;
    private ID3D11Texture2D? _probe;
    private bool _goodIsScaled;

    private bool _hasPending, _hasGood, _probePending, _pendingBlack;
    private int _probeBudget;
    private int _targetIntervalMs = 33;
    private ID2D1Bitmap? _pendingBitmap;
    private bool _disposed;
    // Written by the WinRT Closed callback (capture thread) and read on the UI thread.
    private volatile bool _closed;
    private readonly TypedEventHandler<GraphicsCaptureItem, object> _closedHandler;
    private int _closedHandlerAttached;
    private int _emptyUpdates;

    public ID2D1Bitmap? Bitmap => _goodBitmap;

    public float PreviewScale { get; private set; } = 1f;

    internal static float ClampPreviewScale(float scale)
    {
        if (float.IsNaN(scale)) return 1f;
        return Math.Clamp(scale, 0.25f, 1f);
    }

    internal static (int Width, int Height) ScaleSize(int width, int height, float scale)
    {
        if (float.IsNaN(scale) || scale <= 0f) return (1, 1);
        int w = Math.Max(1, (int)Math.Round(width * (double)scale, MidpointRounding.AwayFromZero));
        int h = Math.Max(1, (int)Math.Round(height * (double)scale, MidpointRounding.AwayFromZero));
        return (w, h);
    }

    /// <summary>Changes the preview output resolution factor ([0.25, 1.0]). The frame pool and
    /// scratch textures stay at full content size; only the exposed good texture is resized.
    /// Invalidates the output so the next Update recreates it from the retained pending frame.</summary>
    public void SetPreviewScale(float scale)
    {
        float clamped = ClampPreviewScale(scale);
        if (MathF.Abs(clamped - PreviewScale) < 0.0005f) return;
        PreviewScale = clamped;
        ReleaseGood();
        _hasGood = false;
        _contentStart = 0;
    }

    /// <summary>Asks Windows.Graphics.Capture for at most this many frames per second. The
    /// compositor otherwise produces frames at the window's display rate and we drop most of
    /// them; throttling at the source cuts capture GPU/CPU work for every live window.</summary>
    public void SetTargetFps(int fps)
    {
        int ms = Math.Clamp((int)Math.Round(1000.0 / Math.Max(1, fps)), 16, 1000);
        if (_targetIntervalMs == ms) return;
        _targetIntervalMs = ms;
        try
        {
            if (_session != null)
                _session.MinUpdateInterval = TimeSpan.FromMilliseconds(_targetIntervalMs);
        }
        catch { }
    }

    public bool IsClosed => _closed;

    public bool HasContent => _hasGood;

    private long _contentStart;

    public float ContentFade
    {
        get
        {
            if (!_hasGood) return 0f;
            double sec = (Stopwatch.GetTimestamp() - _contentStart) / (double)Stopwatch.Frequency;
            float u = (float)Math.Clamp(sec / 0.12, 0.0, 1.0);
            return 1f - MathF.Pow(1f - u, 3f);
        }
    }

    public bool LooksDead => _emptyUpdates > 40;

    // Diagnostics (for tracking down blank captures on Windows 10).
    public bool DiagHasPending => _hasPending;
    public bool DiagPendingBlack => _pendingBlack;
    public int DiagEmptyUpdates => _emptyUpdates;
    public int DiagFramesSeen => _framesSeen;
    public string DiagPool => $"{_poolSize.Width}x{_poolSize.Height}";
    private int _framesSeen;

    public WindowCapture(IntPtr hwnd, ID3D11Device d3d, ID3D11DeviceContext ctx,
        ID2D1DeviceContext d2d, IDirect3DDevice rtDevice)
    {
        Hwnd = hwnd;
        _d3d = d3d;
        _ctx = ctx;
        _d2d = d2d;

        _rtDevice = rtDevice;
        _item = CaptureInterop.CreateItemForWindow(hwnd);
        SizeInt32 size = _item.Size;
        if (size.Width <= 0) size.Width = 1;
        if (size.Height <= 0) size.Height = 1;
        _poolSize = size;
        _closedHandler = OnItemClosed;
        AttachClosedHandler();

        StartSession();
    }

    // Runs on a WinRT/capture thread: only publish the flag, never touch D3D/WGC objects that
    // the UI thread may already have disposed.
    private void OnItemClosed(GraphicsCaptureItem sender, object args)
    {
        _closed = true;
    }

    private void AttachClosedHandler()
    {
        if (Interlocked.Exchange(ref _closedHandlerAttached, 1) != 0) return;
        try { _item.Closed += _closedHandler; }
        catch { Interlocked.Exchange(ref _closedHandlerAttached, 0); }
    }

    private void DetachClosedHandler()
    {
        if (Interlocked.Exchange(ref _closedHandlerAttached, 0) == 0) return;
        try { _item.Closed -= _closedHandler; } catch { }
    }

    private void StartSession()
    {
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _rtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _poolSize);
        _session = _pool.CreateCaptureSession(_item);

        try { _session.IsBorderRequired = false; } catch { BorderRemovable = false; }
        try { _session.IsCursorCaptureEnabled = false; } catch { }
        try { _session.MinUpdateInterval = TimeSpan.FromMilliseconds(_targetIntervalMs); } catch { }
        _probeBudget = 3;

        _session.StartCapture();

        // Windows 10 only: sessions are torn down and restarted on every open (to drop the yellow
        // capture border, which Win10 can't disable). A fresh session only delivers a frame when
        // the window repaints, so a static already-open window would stay blank. Nudge it to
        // repaint. Win11 keeps its sessions alive, so this isn't needed there - left untouched.
        if (!NativeMethods.IsWindows11)
        {
            try
            {
                NativeMethods.RedrawWindow(Hwnd, IntPtr.Zero, IntPtr.Zero,
                    NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE | NativeMethods.RDW_ALLCHILDREN);
            }
            catch { }
        }
    }

    public void Pause()
    {
        if (_disposed || _paused) return;
        _paused = true;
        DetachClosedHandler();
        try { _session?.Dispose(); } catch { }
        try { _pool?.Dispose(); } catch { }
        _session = null;
        _pool = null;
        // Closed can fire while we are not listening; remember a dead window so Resume stays a no-op.
        if (!_closed && !NativeMethods.IsWindow(Hwnd)) _closed = true;

        // Keep the last good frame bitmap for an instant reopen, but release the scratch
        // textures/frame pool while hidden so background VRAM/CPU stays low.
        _pending?.Dispose();
        _pending = null;
        _pendingBitmap?.Dispose();
        _pendingBitmap = null;
        _probe?.Dispose();
        _probe = null;
        _hasPending = false;
        _probePending = false;
        _pendingBlack = false;
        _probeBudget = 0;
    }

    public void Resume()
    {
        if (_disposed || !_paused) return;
        _paused = false;
        if (_closed) return;
        if (!NativeMethods.IsWindow(Hwnd)) { _closed = true; return; }
        AttachClosedHandler();
        try { StartSession(); } catch (Exception ex) { Core.Log.Ex("Resume capture", ex); }
    }

    public void Refresh()
    {
        if (_disposed) return;
        _paused = false;
        if (_closed) return;
        if (!NativeMethods.IsWindow(Hwnd)) { _closed = true; return; }
        AttachClosedHandler();
        try { _session?.Dispose(); } catch { }
        try { _pool?.Dispose(); } catch { }
        _session = null;
        _pool = null;
        try { StartSession(); } catch (Exception ex) { Core.Log.Ex("Refresh capture", ex); }
    }

    /// <summary>Polls the capture session. Returns true when the exposed preview texture changed
    /// (so the overlay knows it must redraw); a static window returns false after its first frame.</summary>
    public bool Update()
    {
        if (_disposed || _paused || _pool == null) return false;

        bool changed = false;
        if (_probePending)
        {
            _pendingBlack = ReadProbeBlack();
            _probePending = false;
        }

        if (NativeMethods.IsIconic(Hwnd) || NativeMethods.IsWindowCloaked(Hwnd)) return false;

        if (_hasPending && _pending != null && _good == null)
        {
            // Output was invalidated (e.g. preview scale changed) while the pending frame is
            // still valid, so recreate the output at the new size without waiting for WGC to
            // deliver another frame (static windows may not repaint).
            var pd = _pending.Description;
            EnsureGood((int)pd.Width, (int)pd.Height, pd.Format);
        }

        changed |= ConsumePending();

        Direct3D11CaptureFrame? latest = null;
        while (true)
        {
            Direct3D11CaptureFrame? f = _pool.TryGetNextFrame();
            if (f == null) break;
            latest?.Dispose();
            latest = f;
            _framesSeen++;
        }
        if (latest == null)
        {
            if (!_hasGood) _emptyUpdates++;
            return changed;
        }

        using (latest)
        {
            SizeInt32 content = latest.ContentSize;
            IntPtr texPtr = CaptureInterop.GetTexturePointer(latest.Surface);
            using var src = new ID3D11Texture2D(texPtr);
            Texture2DDescription sd = src.Description;

            int cw = Math.Min(content.Width, (int)sd.Width);
            int ch = Math.Min(content.Height, (int)sd.Height);
            if (cw > 0 && ch > 0)
            {
                EnsureTextures(cw, ch, sd.Format);
                var box = new Vortice.Mathematics.Box(0, 0, 0, cw, ch, 1);
                _ctx.CopySubresourceRegion(_pending!, 0, 0, 0, 0, src, 0, box);
                _hasPending = true;
                // The black-frame probe does a staging Map/Unmap (GPU sync); only probe the
                // first few frames of each capture session, not every delivered frame.
                if (_probeBudget > 0 && _probe != null)
                {
                    _pendingBlack = false;
                    IssueProbe(cw, ch);
                    _probeBudget--;
                }
                else
                {
                    _pendingBlack = false;
                    _probePending = false;
                    changed |= ConsumePending();
                }
            }

            if (content.Width > 0 && content.Height > 0 &&
                (content.Width != _poolSize.Width || content.Height != _poolSize.Height))
            {
                _poolSize = content;
                _pool.Recreate(_rtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, content);
            }
        }
        return changed;
    }

    private bool ConsumePending()
    {
        if (!_hasPending || _pending == null || _good == null) return false;
        if (_pendingBlack)
        {
            _hasPending = false;
            if (!_hasGood) _emptyUpdates++;
            return false;
        }
        if (_goodIsScaled)
            BlitScaled();
        else
            _ctx.CopyResource(_good, _pending);
        if (!_hasGood) _contentStart = Stopwatch.GetTimestamp();
        _hasGood = true;
        _hasPending = false;
        _emptyUpdates = 0;
        return true;
    }

    private void IssueProbe(int cw, int ch)
    {
        if (_probe == null || _pending == null) return;
        int sx = Math.Clamp(cw / 2 - 4, 0, Math.Max(0, cw - 8));
        int sy = Math.Clamp(ch / 2 - 4, 0, Math.Max(0, ch - 8));
        int w = Math.Min(8, cw), h = Math.Min(8, ch);
        var box = new Vortice.Mathematics.Box(sx, sy, 0, sx + w, sy + h, 1);
        _ctx.CopySubresourceRegion(_probe, 0, 0, 0, 0, _pending, 0, box);
        _probePending = true;
    }

    private bool ReadProbeBlack()
    {
        if (_probe == null) return false;
        MappedSubresource map = _ctx.Map(_probe, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            long sum = 0;
            for (int y = 0; y < 8; y++)
            {
                IntPtr row = map.DataPointer + y * (int)map.RowPitch;
                for (int x = 0; x < 8; x++)
                {
                    byte b = Marshal.ReadByte(row, x * 4 + 0);
                    byte g = Marshal.ReadByte(row, x * 4 + 1);
                    byte r = Marshal.ReadByte(row, x * 4 + 2);
                    sum += (int)(0.299f * r + 0.587f * g + 0.114f * b);
                }
            }
            return sum / 64.0 < 6.0;
        }
        finally
        {
            _ctx.Unmap(_probe, 0);
        }
    }

    private void EnsureTextures(int width, int height, Format format)
    {
        var desc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None,
        };

        if (_pending == null ||
            _pending.Description.Width != (uint)width ||
            _pending.Description.Height != (uint)height ||
            _pending.Description.Format != format)
        {
            _pending?.Dispose();
            _pendingBitmap?.Dispose();
            _pendingBitmap = null;
            _pending = _d3d.CreateTexture2D(desc);
            _hasPending = false;
            _probePending = false;
            _pendingBlack = false;
        }

        if (_probe == null ||
            _probe.Description.Width != 8 ||
            _probe.Description.Height != 8 ||
            _probe.Description.Format != format)
        {
            _probe?.Dispose();
            var probeDesc = new Texture2DDescription
            {
                Width = 8,
                Height = 8,
                MipLevels = 1,
                ArraySize = 1,
                Format = format,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
                MiscFlags = ResourceOptionFlags.None,
            };
            _probe = _d3d.CreateTexture2D(probeDesc);
            _probePending = false;
        }

        if (EnsureGood(width, height, format))
        {
            // Output was recreated (source size/format or scale path changed). The pending frame
            // is overwritten right after this call, so drop its stale flags.
            _hasPending = false;
            _probePending = false;
            _pendingBlack = false;
        }
    }

    /// <summary>Ensures the output texture (and its sampling/target bitmaps) exists at the
    /// preview-scaled size for the given source size/format. Returns true when recreated.</summary>
    private bool EnsureGood(int srcWidth, int srcHeight, Format format)
    {
        bool useScale = PreviewScale < 0.999f;
        var (gw, gh) = ScaleSize(srcWidth, srcHeight, PreviewScale);
        bool matches = _good != null &&
                       _good.Description.Width == (uint)gw &&
                       _good.Description.Height == (uint)gh &&
                       _good.Description.Format == format &&
                       _goodIsScaled == useScale;
        if (matches) return false;

        ReleaseGood();
        _hasGood = false;

        var goodDesc = new Texture2DDescription
        {
            Width = (uint)gw,
            Height = (uint)gh,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = useScale
                ? BindFlags.ShaderResource | BindFlags.RenderTarget
                : BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None,
        };

        try
        {
            _good = _d3d.CreateTexture2D(goodDesc);
            using var surface = _good.QueryInterface<IDXGISurface>();
            var sampleProps = new BitmapProperties1(
                new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Ignore), 96f, 96f, BitmapOptions.None);
            _goodBitmap = _d2d.CreateBitmapFromDxgiSurface(surface, sampleProps);
            if (useScale)
            {
                var targetProps = new BitmapProperties1(
                    new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Ignore), 96f, 96f, BitmapOptions.Target);
                _goodTargetBitmap = _d2d.CreateBitmapFromDxgiSurface(surface, targetProps);
            }
            _goodIsScaled = useScale;
        }
        catch
        {
            ReleaseGood();
            _hasGood = false;
            throw;
        }

        return true;
    }

    private void ReleaseGood()
    {
        _goodBitmap?.Dispose(); _goodBitmap = null;
        _goodTargetBitmap?.Dispose(); _goodTargetBitmap = null;
        _good?.Dispose(); _good = null;
        _goodIsScaled = false;
    }

    /// <summary>Draws the full-resolution pending frame into the scaled good texture with
    /// Direct2D. Runs on the UI thread; the shared D2D context's render target is saved and
    /// restored around the offscreen draw.</summary>
    private void BlitScaled()
    {
        if (_pending == null || _good == null || _goodTargetBitmap == null)
            throw new InvalidOperationException("Scaled preview blit requires pending, good and target textures.");

        if (_pendingBitmap == null)
        {
            using var srcSurface = _pending.QueryInterface<IDXGISurface>();
            var srcProps = new BitmapProperties1(
                new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Ignore), 96f, 96f, BitmapOptions.None);
            _pendingBitmap = _d2d.CreateBitmapFromDxgiSurface(srcSurface, srcProps);
        }
        ID2D1Bitmap srcBitmap = _pendingBitmap;

        var gd = _good.Description;
        var pd = _pending.Description;
        var destRect = new Vortice.Mathematics.Rect(0f, 0f, (float)gd.Width, (float)gd.Height);
        var srcRect = new Vortice.Mathematics.Rect(0f, 0f, (float)pd.Width, (float)pd.Height);

        // The Renderer keeps its swap-chain target bound on this shared context across frames,
        // so restore whatever target was bound instead of leaving it null.
        using ID2D1Image? previousTarget = _d2d.Target;
        _d2d.Target = _goodTargetBitmap;
        try
        {
            _d2d.BeginDraw();
            _d2d.Transform = System.Numerics.Matrix3x2.Identity;
            ((ID2D1RenderTarget)_d2d).DrawBitmap(srcBitmap, destRect, 1f,
                BitmapInterpolationMode.Linear, srcRect);
            _d2d.EndDraw();
        }
        finally
        {
            _d2d.Target = previousTarget;
        }
    }

    public System.Drawing.Bitmap? ReadGoodBitmap()
    {
        if (_disposed || !_hasGood || _good == null) return null;
        try
        {
            var desc = _good.Description;
            desc.BindFlags = BindFlags.None;
            desc.CPUAccessFlags = CpuAccessFlags.Read;
            desc.Usage = ResourceUsage.Staging;
            desc.MiscFlags = ResourceOptionFlags.None;
            using var staging = _d3d.CreateTexture2D(desc);
            _ctx.CopyResource(staging, _good);

            var map = _ctx.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                int w = (int)desc.Width, h = (int)desc.Height;
                if (w <= 0 || h <= 0) return null;

                var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                var bd = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h),
                    System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                try
                {
                    var row = new byte[w * 4];
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(map.DataPointer + y * (int)map.RowPitch, row, 0, w * 4);
                        Marshal.Copy(row, 0, bd.Scan0 + y * bd.Stride, w * 4);
                    }
                }
                finally { bmp.UnlockBits(bd); }
                return bmp;
            }
            finally { _ctx.Unmap(staging, 0); }
        }
        catch (Exception ex) { Core.Log.Ex("ReadGoodBitmap", ex); return null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DetachClosedHandler();
        try { _session?.Dispose(); } catch { }
        try { _pool?.Dispose(); } catch { }
        _session = null;
        _pool = null;
        _goodBitmap?.Dispose(); _goodBitmap = null;
        _goodTargetBitmap?.Dispose(); _goodTargetBitmap = null;
        _pending?.Dispose(); _pending = null;
        _pendingBitmap?.Dispose(); _pendingBitmap = null;
        _good?.Dispose(); _good = null;
        _probe?.Dispose(); _probe = null;
        _hasPending = false;
        _probePending = false;
        _hasGood = false;
    }
}
