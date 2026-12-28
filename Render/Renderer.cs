using System.Numerics;
using System.Runtime.InteropServices;
using LaptopedWM.Core;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.DCommon;
using AlphaMode = Vortice.DXGI.AlphaMode;
using DcAlphaMode = Vortice.DCommon.AlphaMode;
using FontStyle = Vortice.DirectWrite.FontStyle;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;

namespace LaptopedWM.Render;

internal sealed class Renderer : IDisposable
{
    private readonly IntPtr _hwnd;

    private ID3D11Device _d3dDevice = null!;
    private ID3D11DeviceContext _d3dContext = null!;
    private IDXGISwapChain1 _swapChain = null!;
    private ID2D1Factory1 _d2dFactory = null!;
    private ID2D1Device _d2dDevice = null!;
    private ID2D1DeviceContext _d2d = null!;
    private ID2D1Bitmap1? _target;

    private IDWriteFactory _dwrite = null!;
    private IDWriteTextFormat _captionFormat = null!;
    private IDWriteTextFormat _hintFormat = null!;
    private IDWriteTextFormat _badgeFormat = null!;
    private IDWriteTextFormat _titleFormat = null!;

    private ID2D1SolidColorBrush _bg = null!;
    private ID2D1SolidColorBrush _dot = null!;
    private ID2D1SolidColorBrush _shadow = null!;
    private ID2D1SolidColorBrush _placeholder = null!;
    private ID2D1SolidColorBrush _border = null!;
    private ID2D1SolidColorBrush _borderSel = null!;
    private ID2D1SolidColorBrush _glow = null!;
    private ID2D1SolidColorBrush _text = null!;
    private ID2D1SolidColorBrush _textDim = null!;
    private ID2D1SolidColorBrush _red = null!;
    private ID2D1SolidColorBrush _badgeBg = null!;
    private ID2D1SolidColorBrush _tint = null!;
    private ID2D1SolidColorBrush _noteBg = null!;
    private ID2D1SolidColorBrush _noteEdge = null!;
    private ID2D1SolidColorBrush _dyn = null!;
    private IDWriteTextFormat _noteFormat = null!;

    private readonly Dictionary<string, ID2D1Bitmap> _pinImages = new();
    private readonly Dictionary<string, ID2D1Bitmap?> _pathIcons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IDWriteTextFormat> _widgetFormats = new();
    // Tile previews are sampled directly through a rounded rect + bitmap brush instead of a
    // D2D layer (no offscreen allocation per tile per frame); brushes are reused per bitmap.
    private readonly Dictionary<ID2D1Bitmap, ID2D1BitmapBrush> _bitmapBrushes =
        new(ReferenceEqualityComparer.Instance);

    // Cached label layouts (workspace/desktop/battery) and rounded-rect clip geometries.
    // Both are bounded: overflowing clears the cache instead of growing without limit.
    private const int MaxLabelLayouts = 64;
    private const int MaxRoundGeos = 64;
    private readonly Dictionary<string, (IDWriteTextLayout layout, float width, float height)> _labelLayouts =
        new(StringComparer.Ordinal);
    private readonly Dictionary<(float w, float h, float rx, float ry), ID2D1RoundedRectangleGeometry> _roundGeos = new();

    // Dot-grid tile geometry cache: one path holds up to DotTileDots x DotTileDots dots.
    private const int DotTileDots = 16;
    private const float CircleBezierKappa = 0.55228475f;
    private readonly Dictionary<(int cols, int rows), ID2D1PathGeometry> _dotTileGeos = new();
    private float _dotTileSpacing = -1f, _dotTileRadius = -1f;

    public const int ToolButtonCount = 8;
    private const float BtnSize = 46f, BtnGap = 9f;
    private readonly Vector2[] _btnSpring = new Vector2[ToolButtonCount + 1];
    private ID2D1Bitmap1? _toolGrab;
    private int _toolGrabW, _toolGrabH;
    private bool _blurBroken;
    private Vortice.Direct2D1.Effects.GaussianBlur? _blur;
    private ID2D1StrokeStyle? _roundStroke;

    private int _width, _height;
    private Theme _theme;

    private float _safeTop, _safeBottom;

    private readonly Dictionary<string, Vector2> _hoverSprings = new();
    private float[] _lifts = Array.Empty<float>();
    // Reused every frame by StepHoverSprings so the hot path allocates no set/list.
    private readonly HashSet<string> _liveSpringKeys = new(StringComparer.Ordinal);
    private readonly List<string> _deadSpringKeys = new();

    // Device-removal state: Render defers frames while lost, TryRecoverDevice rebuilds once
    // per throttle window and both transitions are logged once (no per-frame spam).
    private const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
    private const int DxgiErrorDeviceHung = unchecked((int)0x887A0006);
    private const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);
    private const int DxgiErrorDriverInternalError = unchecked((int)0x887A0020);
    private const int D2DErrRecreateTarget = unchecked((int)0x8899000C);
    private const long RecoverThrottleMs = 1500;
    private bool _deviceLost;
    private long _nextRecoverTick;
    private bool _recoverFailureLogged;

    public bool DeviceLost => _deviceLost;
    public event Action? OnDeviceLost;
    public event Action? OnDeviceRecovered;

    public ID3D11Device D3DDevice => _d3dDevice;
    public ID3D11DeviceContext D3DContext => _d3dContext;
    public ID2D1DeviceContext D2D => _d2d;

    public void SetSafeArea(float top, float bottom)
    {
        _safeTop = MathF.Max(0f, top);
        _safeBottom = MathF.Max(0f, bottom);
    }

    public System.Drawing.RectangleF ArrowRect =>
    new(_width - 52f, (_safeTop + (_height - _safeBottom)) * 0.5f - 32f, 34f, 64f);

    /// <summary>Arrow tab plus its on-canvas "Settings" label.</summary>
    public System.Drawing.RectangleF SettingsHitRect
    {
        get
        {
            var a = ArrowRect;
            return new System.Drawing.RectangleF(a.X - 88f, a.Y, a.Width + 88f, a.Height);
        }
    }

    // Set by OverlayForm; keeps the Render parameter list from growing again.
    public bool ShowCheatsheet { get; set; }
    public bool ShowTutorial { get; set; }
    public int TutorialStep { get; set; }
    public bool TutorialSkipHover { get; set; }

    // Set by OverlayForm before Render: suspended-app placeholders drawn in world space.
    // HoverStandIn is the index into StandIns under the pointer, or -1 for none.
    public IReadOnlyList<StandIn>? StandIns { get; set; }
    public int HoverStandIn { get; set; } = -1;

    private static readonly string[] CheatsheetLines =
    {
        "3-finger swipe left / right — switch windows",
        "3-finger swipe up — overview · down — home / Show Desktop",
        "3-finger tap — center window · 3-finger pinch — zoom",
        "4-finger swipe left / right — focus nearest window",
        "4-finger swipe up / down — open overview when closed",
        "4-finger pinch in / out — overview / home · tap — overview",
        "Click or Enter — switch · Esc — close overlay",
        "Drag tiles to arrange · Ctrl+drag snaps · Ctrl+Z undo",
    };

    public Renderer(IntPtr hwnd, int width, int height, Theme theme)
    {
        _hwnd = hwnd;
        _theme = theme;
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        CreateDeviceResources();
    }

    private void CreateDeviceResources()
    {
        FeatureLevel[] levels = { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };

        D3D11.D3D11CreateDevice(
            (IDXGIAdapter?)null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            levels,
            out _d3dDevice!).CheckError();
        _d3dContext = _d3dDevice.ImmediateContext;

        using var dxgiDevice = _d3dDevice.QueryInterface<IDXGIDevice>();

        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.SingleThreaded);
        _d2dDevice = _d2dFactory.CreateDevice(dxgiDevice);
        _d2d = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);

        _d2d.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;

        using var adapter = dxgiDevice.GetAdapter();
        using var factory = adapter.GetParent<IDXGIFactory2>();

        var desc = new SwapChainDescription1
        {
            Width = (uint)_width,
            Height = (uint)_height,
            Format = Format.B8G8R8A8_UNorm,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.Stretch,

            SwapEffect = SwapEffect.Discard,
            AlphaMode = AlphaMode.Ignore,
            Flags = SwapChainFlags.None,
        };
        _swapChain = factory.CreateSwapChainForHwnd(_d3dDevice, _hwnd, desc);

        CreateSizeResources();
        CreateBrushesAndText();
    }

    private void CreateSizeResources()
    {
        _d2d.Target = null;
        _target?.Dispose();
        _target = null;

        using var backBuffer = _swapChain.GetBuffer<IDXGISurface>(0);
        var props = new BitmapProperties1(
            new PixelFormat(Format.B8G8R8A8_UNorm, DcAlphaMode.Ignore),
            96f, 96f,
            BitmapOptions.Target | BitmapOptions.CannotDraw);
        _target = _d2d.CreateBitmapFromDxgiSurface(backBuffer, props);
        _d2d.Target = _target;
    }

    private void CreateBrushesAndText()
    {
        _dwrite = DWrite.DWriteCreateFactory<IDWriteFactory>();
        _captionFormat = _dwrite.CreateTextFormat("Segoe UI", null, FontWeight.SemiBold, FontStyle.Normal,
            FontStretch.Normal, 18f, "en-us");
        _captionFormat.TextAlignment = TextAlignment.Center;
        _hintFormat = _dwrite.CreateTextFormat("Segoe UI", null, FontWeight.Normal, FontStyle.Normal,
            FontStretch.Normal, 13f, "en-us");
        _hintFormat.TextAlignment = TextAlignment.Center;
        _badgeFormat = _dwrite.CreateTextFormat("Segoe UI", null, FontWeight.Bold, FontStyle.Normal,
            FontStretch.Normal, 12f, "en-us");
        _badgeFormat.TextAlignment = TextAlignment.Center;
        _badgeFormat.ParagraphAlignment = ParagraphAlignment.Center;
        _titleFormat = _dwrite.CreateTextFormat("Segoe UI", null, FontWeight.SemiBold, FontStyle.Normal,
            FontStretch.Normal, 12.5f, "en-us");
        _titleFormat.TextAlignment = TextAlignment.Center;
        _titleFormat.ParagraphAlignment = ParagraphAlignment.Center;
        _titleFormat.WordWrapping = WordWrapping.NoWrap;

        _shadow = _d2d.CreateSolidColorBrush(new Color4(0f, 0f, 0f, 0.45f));
        _placeholder = _d2d.CreateSolidColorBrush(new Color4(0.14f, 0.15f, 0.18f, 1f));
        _text = _d2d.CreateSolidColorBrush(new Color4(0.93f, 0.95f, 0.98f, 1f));
        _textDim = _d2d.CreateSolidColorBrush(new Color4(0.62f, 0.66f, 0.74f, 1f));
        _red = _d2d.CreateSolidColorBrush(new Color4(0.92f, 0.28f, 0.30f, 1f));
        _badgeBg = _d2d.CreateSolidColorBrush(new Color4(0.10f, 0.11f, 0.14f, 0.92f));
        _noteBg = _d2d.CreateSolidColorBrush(new Color4(0.05f, 0.06f, 0.08f, 0.74f));
        _noteEdge = _d2d.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.13f));
        _dyn = _d2d.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 1f));
        _noteFormat = _dwrite.CreateTextFormat("Segoe UI", null, FontWeight.Normal, FontStyle.Normal,
            FontStretch.Normal, 15f, "en-us");
        _noteFormat.TextAlignment = TextAlignment.Leading;
        _noteFormat.ParagraphAlignment = ParagraphAlignment.Near;
        _noteFormat.WordWrapping = WordWrapping.Wrap;

        BuildThemeBrushes();

        _roundStroke = _d2dFactory.CreateStrokeStyle(new StrokeStyleProperties
        {
            StartCap = CapStyle.Round,
            EndCap = CapStyle.Round,
            DashCap = CapStyle.Round,
            LineJoin = Vortice.Direct2D1.LineJoin.Round,
            DashStyle = Vortice.Direct2D1.DashStyle.Solid,
            MiterLimit = 10f,
            DashOffset = 0f,
        });
    }

    private void BuildThemeBrushes()
    {
        _bg?.Dispose();
        _dot?.Dispose();
        _border?.Dispose();
        _borderSel?.Dispose();
        _glow?.Dispose();
        _tint?.Dispose();

        _bg = _d2d.CreateSolidColorBrush(Theme.ToColor4(_theme.Background));
        _dot = _d2d.CreateSolidColorBrush(Theme.ToColor4(_theme.Dot, 0.55f));
        _border = _d2d.CreateSolidColorBrush(Theme.ToColor4(_theme.Border));
        _borderSel = _d2d.CreateSolidColorBrush(Theme.ToColor4(_theme.Accent));
        _glow = _d2d.CreateSolidColorBrush(Theme.ToColor4(_theme.Accent, 0.18f));
        _tint = _d2d.CreateSolidColorBrush(Theme.ToColor4(_theme.TintColor));
    }

    public void ApplyTheme(Theme theme)
    {
        _theme = theme;
        // While lost, brushes are rebuilt with the current theme inside TryRecoverDevice.
        if (_deviceLost) return;
        BuildThemeBrushes();
    }

    public void Resize(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width == _width && height == _height) return;
        _width = width;
        _height = height;
        // The swap chain is recreated at the current size when the device recovers.
        if (_deviceLost) return;

        _d2d.Target = null;
        _target?.Dispose();
        _target = null;
        _swapChain.ResizeBuffers(2, (uint)_width, (uint)_height, Format.B8G8R8A8_UNorm, SwapChainFlags.None);
        CreateSizeResources();
    }

    public Func<IntPtr, float>? ContentFadeProvider;

    public static System.Drawing.RectangleF CloseButtonRect(float sx, float sy, float sw, float sh)
    {
        const float sz = 22f;
        return new System.Drawing.RectangleF(sx + sw - sz, sy, sz, sz);
    }

    public System.Drawing.RectangleF LiftedTileScreenRect(Camera cam, IReadOnlyList<WindowItem> items, int i)
    {
        WindowItem it = items[i];
        float lift = i < _lifts.Length ? _lifts[i] : 1f;
        float gx = it.WorldSize.X * (lift - 1f) * 0.5f;
        float gy = it.WorldSize.Y * (lift - 1f) * 0.5f;
        Vector2 tl = cam.WorldToScreen(it.WorldPos - new Vector2(gx, gy));
        Vector2 br = cam.WorldToScreen(it.WorldPos + it.WorldSize + new Vector2(gx, gy));
        return new System.Drawing.RectangleF(tl.X, tl.Y, br.X - tl.X, br.Y - tl.Y);
    }

    public Func<WindowItem, ID2D1Bitmap?>? IconProvider;
    public bool BatterySaverActive { get; set; }
    public float? AlignmentGuideX { get; set; }
    public float? AlignmentGuideY { get; set; }

    /// <summary>When true (default), overview tiles are rendered by DWM live thumbnails on top of
    /// the renderer's card; the renderer draws the frame/placeholder/chrome and reports each
    /// tile's inset preview rectangle through <see cref="ThumbnailTargets"/>.</summary>
    public bool UseDwmThumbnails { get; set; } = true;

    /// <summary>True when this frame draws the window's tile preview via a DWM thumbnail (the
    /// renderer then skips snapshot/live bitmap draws and tile chrome — the thumbnail covers it).</summary>
    public bool IsThumbnailed(IntPtr hwnd) => UseDwmThumbnails && _thumbnailed.Contains(hwnd);

    /// <summary>Window currently promoted to its real HWND at 1:1: no DWM thumbnail is registered
    /// for it (the real window sits on top of the tile and must not be overdrawn).</summary>
    public IntPtr PromotedHwnd { get; set; }

    /// <summary>Tile preview rectangles for the DWM thumbnail host, recomputed on every Render()
    /// from the final camera/lift/opacity state (client pixels of the overlay window).</summary>
    public IReadOnlyList<DwmThumbnailHost.Target> ThumbnailTargets { get; private set; } =
        Array.Empty<DwmThumbnailHost.Target>();

    private void ComputeThumbnailTargets(Camera camera, IReadOnlyList<WindowItem> items, int selectedIndex,
        float globalOpacity, float otherOpacity, float commitFade,
        IReadOnlyList<BookmarkCard>? bookmarkCards)
    {
        if (!UseDwmThumbnails)
        {
            ThumbnailTargets = Array.Empty<DwmThumbnailHost.Target>();
            _thumbnailed.Clear();
            return;
        }
        // DWM thumbnails are composited above the overlay's own D2D content, so a tile whose
        // preview intersects the bookmark bar would cover it. Those tiles fall back to the
        // regular in-surface preview path, which draws under the bar.
        System.Drawing.RectangleF bookmarkBar = System.Drawing.RectangleF.Empty;
        if (bookmarkCards != null)
        {
            const float cardW = 156f, cardH = 96f, gap = 12f;
            int n = bookmarkCards.Count + 1; // plus the add-bookmark card
            bookmarkBar = new System.Drawing.RectangleF(22f, _safeTop + 54f,
                n * cardW + (n - 1) * gap, cardH);
        }
        var list = new List<DwmThumbnailHost.Target>(items.Count);
        _thumbnailed.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            WindowItem it = items[i];
            // Cloaked/other-desktop and minimized windows have no usable live DWM thumbnail; the
            // renderer's snapshot/icon fallback stays visible for them.
            if (it.IsOtherDesktop || it.IsMinimized || it.Hwnd == IntPtr.Zero) continue;
            if (it.Hwnd == PromotedHwnd) continue; // real window is promoted over this tile

            float fade = Fade(it.Hwnd);
            float opacity = (i == selectedIndex ? globalOpacity : otherOpacity) * fade * (1f - commitFade * 0.85f);
            if (opacity <= 0.04f) continue;

            float lift = i < _lifts.Length ? _lifts[i] : 1f;
            float gx = it.WorldSize.X * (lift - 1f) * 0.5f;
            float gy = it.WorldSize.Y * (lift - 1f) * 0.5f;
            Vector2 tl = camera.WorldToScreen(it.WorldPos - new Vector2(gx, gy));
            Vector2 br = camera.WorldToScreen(it.WorldPos + it.WorldSize + new Vector2(gx, gy));
            float sw = br.X - tl.X, sh = br.Y - tl.Y;
            if (sw < 60f || sh < 40f) continue;

            // DWM thumbnails draw above the destination's own content: fill the card interior just
            // inside the rounded frame/border (a few px), with no header band. Tile chrome (app
            // icon, stack badge, hover close) is omitted for thumbnailed tiles; the selected
            // window title caption carries the stack count and right-click still offers Close.
            // Inset >= ~0.3 * corner radius keeps the rectangle inside the rounded-rect arc.
            float radiusPx = _theme.CornerRadius * camera.Zoom;
            float side = MathF.Max(4f, radiusPx * 0.31f);
            var dest = System.Drawing.Rectangle.FromLTRB(
                (int)MathF.Ceiling(tl.X + side), (int)MathF.Ceiling(tl.Y + side),
                (int)MathF.Floor(br.X - side), (int)MathF.Floor(br.Y - side));
            if (dest.Width < 8 || dest.Height < 8) continue;
            if (bookmarkBar.Width > 0 &&
                new System.Drawing.RectangleF(dest.X, dest.Y, dest.Width, dest.Height).IntersectsWith(bookmarkBar))
                continue;
            // DWM thumbnails are composited above our surface and can ignore the window region,
            // so a preview overlapping the shell's top bar / dock safe strips used to paint over
            // the toolbar. Those tiles fall back to the in-surface preview path instead.
            if ((_safeTop > 0.5f && dest.Top < _safeTop) ||
                (_safeBottom > 0.5f && dest.Bottom > _height - _safeBottom))
                continue;
            // Do NOT clip the destination rect to the screen: DWM scales the whole source window
            // into whatever rect it is given, so shrinking it to the visible part squeezed a tile
            // that sat past the screen edge instead of letting it run off cleanly. The full rect is
            // passed (negative/overflow coordinates included) and DWM clips it against the window
            // surface; we only skip tiles that are entirely off-screen.
            var visible = System.Drawing.Rectangle.Intersect(dest,
                new System.Drawing.Rectangle(0, 0, _width, _height));
            if (visible.Width <= 0 || visible.Height <= 0) continue;

            byte alpha = (byte)Math.Clamp((int)MathF.Round(opacity * 255f), 0, 255);
            // Client-area-only: the window's own title bar/frame is omitted so the tile does not
            // show two top bars (our header band already carries the icon and close button).
            list.Add(new DwmThumbnailHost.Target(it.Hwnd, dest, alpha, true, true));
            _thumbnailed.Add(it.Hwnd);
        }
        ThumbnailTargets = list;
    }

    public Func<WindowItem, ID2D1Bitmap?>? SnapshotProvider;

    private readonly List<(int slot, System.Drawing.RectangleF rect)> _bookmarkRects = new();
    public IReadOnlyList<(int slot, System.Drawing.RectangleF rect)> BookmarkRects => _bookmarkRects;
    public System.Drawing.RectangleF BookmarkAddRect { get; private set; }

    private void DrawBookmarkBar(IReadOnlyList<BookmarkCard>? cards, IReadOnlyList<WindowItem> items,
        Func<IntPtr, ID2D1Bitmap?> bitmapProvider, int hoverSlot, float opacity)
    {
        _bookmarkRects.Clear();
        BookmarkAddRect = default;
        if (cards == null || opacity <= 0.01f) return;

        const float cardW = 156f, cardH = 96f, gap = 12f;
        float x = 22f;
        float y = _safeTop + 54f;

        foreach (BookmarkCard card in cards)
        {
            var rect = new Rect(x, y, cardW, cardH);
            var rectF = new System.Drawing.RectangleF(x, y, cardW, cardH);
            _bookmarkRects.Add((card.Slot, rectF));
            var rr = new RoundedRectangle { Rect = rect, RadiusX = 10f, RadiusY = 10f };
            bool hovered = card.Slot == hoverSlot;

            SetDyn(Theme.Rgb(20, 22, 27), 0.94f * opacity);
            _d2d.FillRoundedRectangle(rr, _dyn);

            WindowItem? item = items.FirstOrDefault(it => it.Hwnd == card.Hwnd);
            if (item == null && !string.IsNullOrEmpty(card.AppKey))
                item = items.FirstOrDefault(it => it.AppKey == card.AppKey);
            WindowItem previewItem = item ?? new WindowItem
            {
                Hwnd = card.Hwnd,
                Title = card.Title,
                AppKey = string.IsNullOrEmpty(card.AppKey) ? $"bookmark:{card.Slot}" : card.AppKey,
                DesktopId = card.DesktopId,
                IsOtherDesktop = card.IsOtherDesktop,
            };

            ID2D1Bitmap? live = card.Hwnd != IntPtr.Zero ? bitmapProvider(card.Hwnd) : null;
            float liveFade = card.Hwnd != IntPtr.Zero ? (ContentFadeProvider?.Invoke(card.Hwnd) ?? 1f) : 0f;
            // Only show a fully-ready live frame in bookmark cards. While a capture is warming
            // up, rebuilding, or belongs to another desktop, use the stable snapshot instead
            // of flashing a black/partial texture.
            ID2D1Bitmap? bmp = live != null && liveFade >= 0.999f ? live : null;
            if (bmp == null) bmp = SnapshotProvider?.Invoke(previewItem);
            if (bmp != null)
            {
                DrawTileBitmap(bmp, rect, rr, 0.96f * opacity);
            }
            else
            {
                ID2D1Bitmap? icon = IconProvider?.Invoke(item ?? previewItem);
                if (icon != null)
                {
                    const float iconSize = 34f;
                    var dest = new Rect(x + (cardW - iconSize) * 0.5f, y + (cardH - iconSize) * 0.5f - 8f, iconSize, iconSize);
                    var iconSize2 = icon.Size;
                    ((ID2D1RenderTarget)_d2d).DrawBitmap(icon, dest, opacity, BitmapInterpolationMode.Linear,
                        new Rect(0f, 0f, iconSize2.Width, iconSize2.Height));
                }
                else
                {
                    SetDyn(Theme.Rgb(44, 48, 58), 0.95f * opacity);
                    _d2d.FillRoundedRectangle(rr, _dyn);
                }
            }

            // Caption strip with the window title.
            var cap = new Rect(x, y + cardH - 25f, cardW, 25f);
            SetDyn(Theme.Rgb(8, 10, 14), 0.84f * opacity);
            _d2d.FillRectangle(cap, _dyn);
            _text.Opacity = opacity;
            _d2d.DrawText(card.Title, _hintFormat, new Rect(x + 8f, y + cardH - 23f, cardW - 16f, 22f),
                _text, DrawTextOptions.Clip);
            _text.Opacity = 1f;

            // Border + hover accent.
            if (hovered)
            {
                _borderSel.Opacity = opacity;
                _d2d.DrawRoundedRectangle(rr, _borderSel, 2.2f);
                _borderSel.Opacity = 1f;
            }
            else
            {
                _noteEdge.Opacity = opacity;
                _d2d.DrawRoundedRectangle(rr, _noteEdge, 1.1f);
                _noteEdge.Opacity = 1f;
            }

            // Slot badge.
            var badge = new Rect(x + 7f, y + 7f, 22f, 22f);
            var badgeRr = new RoundedRectangle { Rect = badge, RadiusX = 6f, RadiusY = 6f };
            SetDyn(_theme.Accent, 0.96f * opacity);
            _d2d.FillRoundedRectangle(badgeRr, _dyn);
            SetDyn(Theme.Rgb(18, 20, 26), opacity);
            _d2d.DrawText(card.Slot.ToString(), _badgeFormat, badge, _dyn, DrawTextOptions.None);

            x += cardW + gap;
        }

        // Add-bookmark card.
        {
            var rect = new Rect(x, y, cardW, cardH);
            BookmarkAddRect = new System.Drawing.RectangleF(x, y, cardW, cardH);
            bool hovered = hoverSlot == 0;
            var rr = new RoundedRectangle { Rect = rect, RadiusX = 10f, RadiusY = 10f };
            SetDyn(Theme.Rgb(18, 20, 25), hovered ? 0.86f * opacity : 0.66f * opacity);
            _d2d.FillRoundedRectangle(rr, _dyn);
            _borderSel.Opacity = hovered ? opacity : 0.30f * opacity;
            _d2d.DrawRoundedRectangle(rr, _borderSel, hovered ? 2f : 1.1f);
            _borderSel.Opacity = 1f;

            float midY = y + cardH * 0.5f;
            _text.Opacity = hovered ? opacity : 0.82f * opacity;
            _d2d.DrawText("+", _captionFormat, new Rect(x, midY - 24f, cardW, 26f), _text, DrawTextOptions.None);
            _d2d.DrawText("Bookmark view", _hintFormat, new Rect(x, midY + 2f, cardW, 20f), _text, DrawTextOptions.None);
            _text.Opacity = 1f;
        }
    }

    public void Render(Camera camera, IReadOnlyList<WindowItem> items, int selectedIndex,
        Func<IntPtr, ID2D1Bitmap?> bitmapProvider, float commitFade = 0f, float globalOpacity = 1f,
        ID2D1Bitmap? wallpaper = null, int hoverIndex = -1, bool hoverClose = false, float dt = 0f,
        IReadOnlyList<Pin>? pins = null, int hoverPinIndex = -1, bool hoverPinClose = false,
        string? editingPinId = null, string? resizePinId = null, DrawState? draw = null,
        int snapTargetIndex = -1,
        IReadOnlyList<Workspace>? workspaces = null,
        Vector2? connectFrom = null, Vector2? connectTo = null, float tintFade = 1f,
        IReadOnlyList<GhostTile>? ghosts = null, IReadOnlyList<BookmarkCard>? bookmarkCards = null,
        int hoverBookmarkSlot = -1, IReadOnlyList<Widget>? widgets = null, int hoverWidgetIndex = -1,
        MediaWidgetService? media = null)
    {
        if (_deviceLost)
        {
            TryRecoverDevice();
            if (_deviceLost) return;
        }

        StepHoverSprings(items, hoverIndex, commitFade, dt);
        if (draw != null) StepButtonSprings(draw, dt);

        // Infinite-canvas shader background (LaptopedUI's ink-marble wallpapers): baked chunk
        // textures move with the camera instead of sitting fixed to the screen. Any failure falls
        // back to the regular solid/desktop wallpaper background.
        string shaderPalette = _shaderBgBroken ? "" : CanvasShaders.Resolve(_theme);
        bool shaderBg = shaderPalette.Length > 0;
        // Animation clock: advances only while the background is live (canvas focused). While a
        // real window is focused the animation is frozen and a static snapshot of the frozen
        // frame is drawn instead; resuming continues from the frozen phase, so no chunk has to
        // be re-baked at focus-in and nothing shader-related runs while another app has focus.
        double wallNow = CanvasPhases.NowSeconds;
        bool shaderPaused = PauseShaderAnimation;
        if (!shaderPaused)
        {
            if (!_shaderClockStarted) { _shaderClockStarted = true; _shaderLastTick = wallNow; }
            else if (!_shaderWasPaused) _shaderAnimSeconds += Math.Max(0.0, wallNow - _shaderLastTick);
            _shaderLastTick = wallNow;
        }
        _shaderWasPaused = shaderPaused;
        double shaderNow = _shaderAnimSeconds;
        if (shaderBg)
        {
            try
            {
                _shaderBg ??= new CanvasShaderBackground(_d3dDevice, _d3dContext, _d2d);
                shaderBg = shaderPaused
                    ? EnsureShaderSnapshot(shaderPalette, camera, shaderNow)
                    : _shaderBg.EnsureVisible(shaderPalette, camera, shaderNow);
            }
            catch (Exception ex)
            {
                Core.Log.Ex("CanvasShaderBackground", ex);
                shaderBg = false;
            }
            if (!shaderBg)
            {
                _shaderBgBroken = true;
                Core.Log.Write("CanvasShaderBackground: disabled; using the regular background");
            }
        }
        _shaderBgActive = shaderBg;
        if (!shaderBg && _theme.UseWallpaper && wallpaper != null) EnsureWallpaperCache(wallpaper);
        bool bgCached = !shaderBg && EnsureBackgroundCache(camera, wallpaper, commitFade, globalOpacity);

        try
        {
            _d2d.BeginDraw();
            _d2d.Transform = Matrix3x2.Identity;
            if (bgCached)
            {
                // Static backdrop (wallpaper + tint + dot grid) is cached for the current camera
                // and theme, so idle frames do one opaque blit instead of clear + wallpaper +
                // tint + dot geometry passes.
                ((ID2D1RenderTarget)_d2d).DrawBitmap(_bgCache!,
                    new Rect(0, 0, _width, _height), 1f, BitmapInterpolationMode.Linear,
                    new Rect(0, 0, _width, _height));
            }
            else
            {
                _d2d.Clear(Theme.ToColor4(_theme.Background));

                if (shaderBg)
                {
                    if (shaderPaused && _shaderSnapshot != null)
                    {
                        ((ID2D1RenderTarget)_d2d).DrawBitmap(_shaderSnapshot,
                            new Rect(0, 0, _width, _height), 1f, BitmapInterpolationMode.Linear,
                            new Rect(0, 0, _width, _height));
                    }
                    else
                    {
                        _shaderBg!.Draw(camera, 1f, shaderNow);
                    }
                    _d2d.Transform = Matrix3x2.Identity;
                }
                else if (_theme.UseWallpaper && wallpaper != null)
                {
                    DrawWallpaper(wallpaper);
                }

                if (_theme.ShowDots)
                    DrawDotGrid(camera, (1f - commitFade * 0.9f) * globalOpacity);
            }

            _d2d.Transform = camera.WorldMatrix;
            float otherOpacity = (1f - commitFade) * globalOpacity;
            ComputeThumbnailTargets(camera, items, selectedIndex, globalOpacity, otherOpacity, commitFade, bookmarkCards);

            if (draw?.Strokes != null && (draw.Strokes.Count > 0 || draw.InProgress != null))
                DrawStrokesWorld(draw.Strokes, draw.InProgress, camera.Zoom, otherOpacity);

            Dictionary<string, int>? wsTint = null;
            if (workspaces != null && workspaces.Count > 0)
            {
                wsTint = new(StringComparer.Ordinal);
                foreach (var ws in workspaces)
                    foreach (var m in ws.Members) wsTint[m] = ws.Tint;
                DrawWorkspaceLinks(workspaces, items, ghosts, otherOpacity, camera.Zoom);
            }
            if (ghosts != null && ghosts.Count > 0)
                DrawGhosts(ghosts, camera.Zoom, otherOpacity);

            int highlightIndex = hoverIndex >= 0 ? hoverIndex : selectedIndex;
            for (int i = 0; i < items.Count; i++)
                if (i != selectedIndex)
                {
                    int tintRgb = -1; float tintA = 0f;
                    if (wsTint != null && wsTint.TryGetValue(items[i].AppKey, out var tc)) { tintRgb = tc; tintA = 0.16f * tintFade; }
                    DrawTile(items[i], i == highlightIndex, camera.Zoom, bitmapProvider(items[i].Hwnd), otherOpacity, Fade(items[i].Hwnd), _lifts[i], 1f, 1f, tintRgb, tintA);
                }
            if (selectedIndex >= 0 && selectedIndex < items.Count)
            {

                float ct = Math.Clamp(commitFade / 0.55f, 0f, 1f);
                float highlightFade = 1f - (ct * ct * (3f - 2f * ct));
                float cc = Math.Clamp(commitFade / 0.9f, 0f, 1f);
                float cornerScale = 1f - (cc * cc * (3f - 2f * cc));
                float selLift = _lifts[selectedIndex] + (1f - _lifts[selectedIndex]) * commitFade;
                int stint = -1; float stintA = 0f;
                if (wsTint != null && wsTint.TryGetValue(items[selectedIndex].AppKey, out var sc)) { stint = sc; stintA = 0.16f * tintFade * (1f - commitFade); }
                DrawTile(items[selectedIndex], selectedIndex == highlightIndex, camera.Zoom, bitmapProvider(items[selectedIndex].Hwnd), globalOpacity, Fade(items[selectedIndex].Hwnd), selLift, highlightFade, cornerScale, stint, stintA);
            }

            if (snapTargetIndex >= 0 && snapTargetIndex < items.Count)
                DrawSnapTarget(items[snapTargetIndex], camera.Zoom, otherOpacity);

            if (connectFrom.HasValue && connectTo.HasValue)
            {
                SetDyn(Theme.Rgb(150, 160, 178), 0.85f * globalOpacity);
                _d2d.DrawLine(connectFrom.Value, connectTo.Value, _dyn, 3f / MathF.Max(camera.Zoom, 0.01f), _roundStroke);
            }

            if (StandIns != null && StandIns.Count > 0)
                DrawStandInsWorld(StandIns, HoverStandIn, otherOpacity);

            if (widgets != null && widgets.Count > 0)
                DrawWidgetsWorld(camera, widgets, hoverWidgetIndex, otherOpacity, media);

            if (pins != null && pins.Count > 0)
                DrawPinsWorld(camera, pins, editingPinId, resizePinId, CaretOn(), otherOpacity);

            _d2d.Transform = Matrix3x2.Identity;
            DrawAlignmentGuides(camera, (1f - commitFade) * globalOpacity);
            if (workspaces != null && workspaces.Count > 0)
                DrawWorkspaceLabels(camera, workspaces, items, ghosts, (1f - commitFade) * globalOpacity);
            DrawDesktopLabels(camera, items, (1f - commitFade) * globalOpacity);
            DrawTileChrome(camera, items, hoverIndex, hoverClose, (1f - commitFade) * globalOpacity);
            if (pins != null && pins.Count > 0)
                DrawPinChrome(camera, pins, hoverPinIndex, hoverPinClose, (1f - commitFade) * globalOpacity);
            DrawOverlayText(items, selectedIndex, (1f - commitFade) * globalOpacity);
            DrawBatterySaverIndicator((1f - commitFade) * globalOpacity);
            DrawBookmarkBar(bookmarkCards, items, bitmapProvider, hoverBookmarkSlot, (1f - commitFade) * globalOpacity);
            float hudOpacity = (1f - commitFade) * globalOpacity;
            DrawArrow(hudOpacity);
            if (ShowCheatsheet)
                DrawHelpCard("Gestures", CheatsheetLines, "? or Esc to close", hudOpacity);
            else if (ShowTutorial)
                DrawTutorialCard(TutorialStep, TutorialSkipHover, hudOpacity);
            if (draw != null) DrawToolbar(draw, (1f - commitFade) * globalOpacity);

            var endResult = _d2d.EndDraw();
            if (IsDeviceLostCode(endResult.Code))
            {
                HandleDeviceLost(endResult.Code, "EndDraw");
                return;
            }
            if (_pendingShot != null) { TrySaveScreenshot(_pendingShot); _pendingShot = null; }
            var presentResult = _swapChain.Present(1, PresentFlags.None);
            if (IsDeviceLostCode(presentResult.Code))
                HandleDeviceLost(presentResult.Code, "Present");
        }
        catch (Exception ex) when (IsDeviceLostException(ex))
        {
            HandleDeviceLost(ex.HResult, "Render");
        }
    }

    private static bool IsDeviceLostCode(int hr) =>
        hr == DxgiErrorDeviceRemoved || hr == DxgiErrorDeviceHung || hr == DxgiErrorDeviceReset ||
        hr == DxgiErrorDriverInternalError || hr == D2DErrRecreateTarget;

    private static bool IsDeviceLostException(Exception ex) =>
        IsDeviceLostCode(ex is SharpGen.Runtime.SharpGenException sge ? sge.ResultCode.Code : ex.HResult);

    private void HandleDeviceLost(int hr, string stage)
    {
        if (_deviceLost) return;
        _deviceLost = true;
        _nextRecoverTick = 0; // first recovery attempt runs on the next frame
        Core.Log.Write($"Renderer device lost ({stage}, 0x{hr:X8}); deferring frames until recovery");
        try { OnDeviceLost?.Invoke(); }
        catch (Exception ex) { Core.Log.Ex("Renderer.OnDeviceLost", ex); }
    }

    /// <summary>
    /// Rebuilds the D3D device, swap chain and device-dependent D2D resources after
    /// DXGI_ERROR_DEVICE_REMOVED/HUNG. Throttled and safe to call every frame; returns true
    /// once the renderer has a live device again (also true if it never lost one). The host
    /// must rebuild anything bound to the old device (CaptureManager) when OnDeviceRecovered fires.
    /// </summary>
    public bool TryRecoverDevice()
    {
        if (!_deviceLost) return true;
        long now = Environment.TickCount64;
        if (now < _nextRecoverTick) return false;
        _nextRecoverTick = now + RecoverThrottleMs;

        ReleaseDeviceResources();
        try
        {
            CreateDeviceResources();
        }
        catch (Exception ex)
        {
            ReleaseDeviceResources();
            if (!_recoverFailureLogged)
            {
                _recoverFailureLogged = true;
                Core.Log.Ex("Renderer.RecoverDevice", ex);
            }
            return false;
        }

        _deviceLost = false;
        _recoverFailureLogged = false;
        Core.Log.Write("Renderer device recovered");
        try { OnDeviceRecovered?.Invoke(); }
        catch (Exception ex) { Core.Log.Ex("Renderer.OnDeviceRecovered", ex); }
        return true;
    }

    private static void SafeDispose(IDisposable? d)
    {
        try { d?.Dispose(); } catch { }
    }

    private void ReleaseDeviceResources()
    {
        // Cached bitmaps/geometries/formats belong to the old device/factory; drop them so they
        // reload against the new one. Fields are nulled so a failed rebuild or later Dispose
        // never double-releases.
        if (_d2d != null) { try { _d2d.Target = null; } catch { } }
        SafeDispose(_target);
        _target = null;

        try { _shaderBg?.Dispose(); } catch { }
        _shaderBg = null;
        _shaderBgBroken = false;
        _shaderBgActive = false;
        ReleaseShaderSnapshot();

        foreach (var g in _dotTileGeos.Values) SafeDispose(g);
        _dotTileGeos.Clear();
        _dotTileSpacing = -1f; _dotTileRadius = -1f;

        foreach (var g in _roundGeos.Values) SafeDispose(g);
        _roundGeos.Clear();

        foreach (var e in _labelLayouts.Values) SafeDispose(e.layout);
        _labelLayouts.Clear();

        foreach (var f in _widgetFormats.Values) SafeDispose(f);
        _widgetFormats.Clear();

        foreach (var b in _pinImages.Values) SafeDispose(b);
        _pinImages.Clear();
        foreach (var b in _pathIcons.Values) SafeDispose(b);
        _pathIcons.Clear();
        foreach (var b in _bitmapBrushes.Values) SafeDispose(b);
        _bitmapBrushes.Clear();

        SafeDispose(_blur); _blur = null;
        SafeDispose(_wallpaperCache); _wallpaperCache = null;
        _wallpaperCacheSource = null;
        _wallpaperCacheBlur = -1f;
        _wallpaperCacheW = _wallpaperCacheH = 0;
        SafeDispose(_bgCache); _bgCache = null;
        _bgCacheW = _bgCacheH = 0;
        _bgHasState = false;
        _bgWallpaperSource = null;
        SafeDispose(_toolGrab); _toolGrab = null;
        _toolGrabW = _toolGrabH = 0;
        SafeDispose(_roundStroke); _roundStroke = null;

        SafeDispose(_captionFormat); _captionFormat = null!;
        SafeDispose(_hintFormat); _hintFormat = null!;
        SafeDispose(_badgeFormat); _badgeFormat = null!;
        SafeDispose(_titleFormat); _titleFormat = null!;
        SafeDispose(_noteFormat); _noteFormat = null!;
        SafeDispose(_dwrite); _dwrite = null!;

        SafeDispose(_bg); _bg = null!;
        SafeDispose(_dot); _dot = null!;
        SafeDispose(_shadow); _shadow = null!;
        SafeDispose(_placeholder); _placeholder = null!;
        SafeDispose(_border); _border = null!;
        SafeDispose(_borderSel); _borderSel = null!;
        SafeDispose(_glow); _glow = null!;
        SafeDispose(_text); _text = null!;
        SafeDispose(_textDim); _textDim = null!;
        SafeDispose(_red); _red = null!;
        SafeDispose(_badgeBg); _badgeBg = null!;
        SafeDispose(_tint); _tint = null!;
        SafeDispose(_noteBg); _noteBg = null!;
        SafeDispose(_noteEdge); _noteEdge = null!;
        SafeDispose(_dyn); _dyn = null!;

        SafeDispose(_d2d); _d2d = null!;
        SafeDispose(_d2dDevice); _d2dDevice = null!;
        SafeDispose(_d2dFactory); _d2dFactory = null!;
        SafeDispose(_swapChain); _swapChain = null!;
        SafeDispose(_d3dContext); _d3dContext = null!;
        SafeDispose(_d3dDevice); _d3dDevice = null!;

        // Blur caches failures per device; a fresh device gets a fresh chance.
        _blurBroken = false;
        _wpBlurBroken = false;
    }

    private string? _pendingShot;

    public void RequestScreenshot(string path) => _pendingShot = path;

    private void TrySaveScreenshot(string path)
    {
        try
        {
            using var backbuf = _swapChain.GetBuffer<ID3D11Texture2D>(0);
            var d = backbuf.Description;
            d.BindFlags = BindFlags.None;
            d.CPUAccessFlags = CpuAccessFlags.Read;
            d.Usage = ResourceUsage.Staging;
            d.MiscFlags = ResourceOptionFlags.None;
            using var staging = _d3dDevice.CreateTexture2D(d);
            _d3dContext.CopyResource(staging, backbuf);

            var map = _d3dContext.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                int w = (int)d.Width, h = (int)d.Height;

                using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                var rect = new System.Drawing.Rectangle(0, 0, w, h);
                var bd = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.WriteOnly,
                    System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                try
                {
                    var row = new byte[w * 4];
                    for (int y = 0; y < h; y++)
                    {
                        IntPtr src = map.DataPointer + y * (int)map.RowPitch;
                        System.Runtime.InteropServices.Marshal.Copy(src, row, 0, w * 4);
                        System.Runtime.InteropServices.Marshal.Copy(row, 0, bd.Scan0 + y * bd.Stride, w * 4);
                    }
                }
                finally { bmp.UnlockBits(bd); }

                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                try { System.Windows.Forms.Clipboard.SetImage(bmp); } catch { }
            }
            finally { _d3dContext.Unmap(staging, 0); }
        }
        catch (Exception ex) { Core.Log.Ex("Screenshot", ex); }
    }

    private bool _wpBlurBroken;
    private CanvasShaderBackground? _shaderBg;
    private bool _shaderBgBroken;
    private bool _shaderBgActive;

    /// <summary>True when the last rendered frame used the baked canvas-shader background (whose
    /// animated phase crossfade needs periodic frames even while nothing else changes).</summary>
    public bool ShaderBackgroundActive => _shaderBgActive;
    public int ShaderChunks => _shaderBg?.ChunkCount ?? 0;
    public long ShaderBakes => _shaderBg?.BakeCount ?? 0;

    /// <summary>True while a real app window is focused (or a fullscreen game is in front): the
    /// shader animation is frozen and a static snapshot of its last frame is drawn instead.</summary>
    public bool PauseShaderAnimation { get; set; }

    private ID2D1Bitmap? _shaderSnapshot;
    private int _shaderSnapshotW, _shaderSnapshotH;
    private string _shaderSnapshotPalette = "";
    private Vector2 _shaderSnapshotCenter;
    private float _shaderSnapshotZoom;
    private Vector2 _shaderSnapshotOffset;
    private double _shaderAnimSeconds;
    private double _shaderLastTick;
    private bool _shaderClockStarted;
    private bool _shaderWasPaused;

    /// <summary>Renders the frozen shader frame once into a full-screen bitmap; while paused every
    /// frame then just blits that bitmap (no chunk draws, no bakes, no phase advance).</summary>
    private bool EnsureShaderSnapshot(string palette, Camera camera, double animSeconds)
    {
        if (_shaderBg == null) return false;
        if (_shaderSnapshot != null && _shaderSnapshotW == _width && _shaderSnapshotH == _height &&
            string.Equals(_shaderSnapshotPalette, palette, StringComparison.OrdinalIgnoreCase) &&
            _shaderSnapshotCenter == camera.Center && _shaderSnapshotZoom == camera.Zoom &&
            _shaderSnapshotOffset == camera.ViewCenterOffset)
            return true;
        try
        {
            if (!_shaderBg.EnsureVisible(palette, camera, animSeconds)) return false;
            if (_shaderSnapshot == null || _shaderSnapshotW != _width || _shaderSnapshotH != _height)
            {
                SafeDispose(_shaderSnapshot);
                var props = new BitmapProperties1(
                    new PixelFormat(Format.B8G8R8A8_UNorm, DcAlphaMode.Premultiplied), 96f, 96f, BitmapOptions.Target);
                _shaderSnapshot = _d2d.CreateBitmap(new SizeI(_width, _height), IntPtr.Zero, 0, props);
                _shaderSnapshotW = _width;
                _shaderSnapshotH = _height;
            }
            _d2d.Target = _shaderSnapshot;
            _d2d.BeginDraw();
            _d2d.Clear(Theme.ToColor4(_theme.Background));
            _d2d.Transform = Matrix3x2.Identity;
            _shaderBg.Draw(camera, 1f, animSeconds);
            _d2d.Transform = Matrix3x2.Identity;
            _d2d.EndDraw();
            _d2d.Target = _target;
            _shaderSnapshotPalette = palette;
            _shaderSnapshotCenter = camera.Center;
            _shaderSnapshotZoom = camera.Zoom;
            _shaderSnapshotOffset = camera.ViewCenterOffset;
            return true;
        }
        catch (Exception ex)
        {
            try { _d2d.Target = _target; } catch { }
            Core.Log.Ex("ShaderSnapshot", ex);
            SafeDispose(_shaderSnapshot);
            _shaderSnapshot = null;
            _shaderSnapshotW = _shaderSnapshotH = 0;
            return false;
        }
    }

    private void ReleaseShaderSnapshot()
    {
        SafeDispose(_shaderSnapshot);
        _shaderSnapshot = null;
        _shaderSnapshotW = _shaderSnapshotH = 0;
        _shaderSnapshotPalette = "";
    }
    private ID2D1Bitmap1? _wallpaperCache;
    private ID2D1Bitmap? _wallpaperCacheSource;
    private float _wallpaperCacheBlur = -1f;
    private int _wallpaperCacheW, _wallpaperCacheH;
    private bool _hoverAnimating;

    private ID2D1Bitmap1? _bgCache;
    private int _bgCacheW, _bgCacheH;
    private bool _bgHasState;
    private ID2D1Bitmap? _bgWallpaperSource;
    private float _bgCamX, _bgCamY, _bgCamZoom;
    private int _bgBackground, _bgBlur, _bgTintColor, _bgTintStrength;
    private int _bgDot, _bgDotSize, _bgDotSpacing;
    private bool _bgUseWallpaper, _bgShowDots;
    // Camera of the previous Render() call: lets the backdrop cache stay frozen while the canvas
    // is moving instead of rebaking a full-screen background on every pan/zoom frame.
    private bool _bgLastFrameValid;
    private float _bgLastCamX, _bgLastCamY, _bgLastCamZoom;

    // Windows whose tile preview is drawn by a DWM thumbnail this frame: the renderer skips drawing
    // snapshot/live bitmaps underneath (they would be overdrawn anyway).
    private readonly HashSet<IntPtr> _thumbnailed = new();

    /// <summary>Builds or reuses a single opaque bitmap containing the background color, wallpaper,
    /// tint and dot grid for the current camera/theme. Skipped during fades or live wallpapers.</summary>
    private bool EnsureBackgroundCache(Camera camera, ID2D1Bitmap? wallpaper, float commitFade, float globalOpacity)
    {
        if (_width < 1 || _height < 1) return false;
        if (commitFade > 0.0001f || globalOpacity < 0.999f) return false;
        if (WallpaperIsLive && _theme.UseWallpaper) return false;
        ID2D1Bitmap? wp = _theme.UseWallpaper ? wallpaper : null;

        bool cameraMoving = _bgLastFrameValid &&
            (MathF.Abs(_bgLastCamX - camera.Center.X) > 0.01f ||
             MathF.Abs(_bgLastCamY - camera.Center.Y) > 0.01f ||
             MathF.Abs(_bgLastCamZoom - camera.Zoom) > 0.0001f);
        _bgLastCamX = camera.Center.X; _bgLastCamY = camera.Center.Y; _bgLastCamZoom = camera.Zoom;
        _bgLastFrameValid = true;

        bool themeSame = _bgHasState && _bgCache != null &&
            _bgCacheW == _width && _bgCacheH == _height &&
            ReferenceEquals(_bgWallpaperSource, wp) &&
            _bgBackground == _theme.Background && _bgUseWallpaper == _theme.UseWallpaper &&
            _bgShowDots == _theme.ShowDots && _bgBlur == _theme.BlurAmount &&
            _bgTintColor == _theme.TintColor && _bgTintStrength == _theme.TintStrength &&
            _bgDot == _theme.Dot && _bgDotSize == _theme.DotSize &&
            _bgDotSpacing == _theme.DotSpacing;
        bool same = themeSame &&
            _bgCamX == camera.Center.X && _bgCamY == camera.Center.Y && _bgCamZoom == camera.Zoom;
        if (same) return true;
        // While the canvas is moving, keep the last baked backdrop frozen (a full-screen rebake per
        // frame is a second render pass + wallpaper blit + dot geometry); rebake once it settles.
        if (cameraMoving && themeSame) return true;

        try
        {
            if (_bgCache == null || _bgCacheW != _width || _bgCacheH != _height)
            {
                SafeDispose(_bgCache);
                var props = new BitmapProperties1(
                    new PixelFormat(Format.B8G8R8A8_UNorm, DcAlphaMode.Premultiplied),
                    96f, 96f, BitmapOptions.Target);
                _bgCache = _d2d.CreateBitmap(new SizeI(_width, _height), IntPtr.Zero, 0, props);
                _bgCacheW = _width;
                _bgCacheH = _height;
            }

            _d2d.Target = _bgCache;
            _d2d.BeginDraw();
            _d2d.Transform = Matrix3x2.Identity;
            _d2d.Clear(Theme.ToColor4(_theme.Background));
            if (_theme.UseWallpaper && wallpaper != null) DrawWallpaper(wallpaper);
            if (_theme.ShowDots) DrawDotGrid(camera, 1f);
            _d2d.Transform = Matrix3x2.Identity;
            _d2d.EndDraw();
            _d2d.Target = _target;

            _bgHasState = true;
            _bgWallpaperSource = wp;
            _bgCamX = camera.Center.X; _bgCamY = camera.Center.Y; _bgCamZoom = camera.Zoom;
            _bgBackground = _theme.Background; _bgUseWallpaper = _theme.UseWallpaper;
            _bgShowDots = _theme.ShowDots; _bgBlur = _theme.BlurAmount;
            _bgTintColor = _theme.TintColor; _bgTintStrength = _theme.TintStrength;
            _bgDot = _theme.Dot; _bgDotSize = _theme.DotSize; _bgDotSpacing = _theme.DotSpacing;
            return true;
        }
        catch (Exception ex)
        {
            SafeDispose(_bgCache);
            _bgCache = null;
            _bgHasState = false;
            _bgCacheW = _bgCacheH = 0;
            try { _d2d.Target = _target; } catch { }
            Core.Log.Ex("BackgroundCache", ex);
            return false;
        }
    }

    /// <summary>True for animated/live wallpaper captures; those are not cached as a still.</summary>
    public bool WallpaperIsLive { get; set; }

    /// <summary>Frees transient full-screen caches while the overlay is hidden; they are rebuilt
    /// lazily on the next open instead of staying resident in a tray-only app.</summary>
    public void OnOverlayHidden()
    {
        _shaderBg?.ReleaseChunks();
        _shaderBgActive = false;
        ReleaseShaderSnapshot();
        SafeDispose(_wallpaperCache);
        _wallpaperCache = null;
        _wallpaperCacheSource = null;
        _wallpaperCacheBlur = -1f;
        _wallpaperCacheW = _wallpaperCacheH = 0;
        SafeDispose(_bgCache);
        _bgCache = null;
        _bgCacheW = _bgCacheH = 0;
        _bgHasState = false;
        _bgWallpaperSource = null;
        foreach (var b in _bitmapBrushes.Values) SafeDispose(b);
        _bitmapBrushes.Clear();
        SafeDispose(_toolGrab);
        _toolGrab = null;
        _toolGrabW = _toolGrabH = 0;
        _hoverAnimating = false;
    }

    /// <summary>True while hover-spring animations still need smooth frames.</summary>
    public bool HasActiveAnimations => _hoverAnimating;

    private void EnsureWallpaperCache(ID2D1Bitmap? wallpaper)
    {
        if (wallpaper == null || _theme.BlurAmount <= 0 || WallpaperIsLive || _wpBlurBroken) return;
        if (_wallpaperCache != null && ReferenceEquals(_wallpaperCacheSource, wallpaper) &&
            MathF.Abs(_wallpaperCacheBlur - _theme.BlurAmount) < 0.01f &&
            _wallpaperCacheW == _width && _wallpaperCacheH == _height)
            return;
        try
        {
            var size = wallpaper.Size;
            if (size.Width < 1 || size.Height < 1) return;
            if (_wallpaperCache == null || _wallpaperCacheW != _width || _wallpaperCacheH != _height)
            {
                SafeDispose(_wallpaperCache);
                var props = new BitmapProperties1(
                    new PixelFormat(Format.B8G8R8A8_UNorm, DcAlphaMode.Premultiplied), 96f, 96f, BitmapOptions.Target);
                _wallpaperCache = _d2d.CreateBitmap(new SizeI(_width, _height), IntPtr.Zero, 0, props);
                _wallpaperCacheW = _width;
                _wallpaperCacheH = _height;
            }
            _blur ??= new Vortice.Direct2D1.Effects.GaussianBlur(_d2d);
            _blur.SetInput(0, wallpaper, true);
            _blur.StandardDeviation = _theme.BlurAmount;

            float scale = MathF.Max(_width / size.Width, _height / size.Height);
            float ox = (_width - size.Width * scale) * 0.5f;
            float oy = (_height - size.Height * scale) * 0.5f;

            _d2d.Target = _wallpaperCache;
            _d2d.BeginDraw();
            _d2d.Clear(new Color4(0f, 0f, 0f, 1f));
            _d2d.Transform = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(ox, oy);
            _d2d.DrawImage(_blur);
            _d2d.Transform = Matrix3x2.Identity;
            _d2d.EndDraw();
            _d2d.Target = _target;
            _wallpaperCacheSource = wallpaper;
            _wallpaperCacheBlur = _theme.BlurAmount;
        }
        catch (Exception ex)
        {
            _wpBlurBroken = true;
            SafeDispose(_wallpaperCache);
            _wallpaperCache = null;
            _wallpaperCacheSource = null;
            _wallpaperCacheW = _wallpaperCacheH = 0;
            try { _d2d.Target = _target; } catch { }
            Core.Log.Ex("WallpaperBlurCache", ex);
        }
    }

    private void DrawWallpaper(ID2D1Bitmap wallpaper)
    {
        var size = wallpaper.Size;
        if (size.Width < 1 || size.Height < 1) return;

        float scale = MathF.Max(_width / size.Width, _height / size.Height);
        float ox = (_width - size.Width * scale) * 0.5f;
        float oy = (_height - size.Height * scale) * 0.5f;
        var dest = new Rect(ox, oy, size.Width * scale, size.Height * scale);

        bool useCache = _wallpaperCache != null && !WallpaperIsLive && _theme.BlurAmount > 0 &&
            !_wpBlurBroken && ReferenceEquals(_wallpaperCacheSource, wallpaper);
        if (useCache)
        {
            // The blurred still was rendered once (EnsureWallpaperCache); draw it 1:1 so a static
            // backdrop costs one bitmap blit instead of a full-screen Gaussian blur every frame.
            _d2d.Transform = Matrix3x2.Identity;
            ((ID2D1RenderTarget)_d2d).DrawBitmap(_wallpaperCache!,
                new Rect(0, 0, _width, _height), 1f, BitmapInterpolationMode.Linear,
                new Rect(0, 0, _width, _height));
        }
        else
        {
            // Sharp base so the wallpaper always shows, then the blurred version on top when enabled
            // and the effect works (falls back to the sharp image if the blur ever throws).
            ((ID2D1RenderTarget)_d2d).DrawBitmap(wallpaper, dest, 1f, BitmapInterpolationMode.Linear,
                new Rect(0, 0, size.Width, size.Height));

            if (_theme.BlurAmount > 0 && !_wpBlurBroken)
            {
                try
                {
                    _blur ??= new Vortice.Direct2D1.Effects.GaussianBlur(_d2d);
                    _blur.SetInput(0, wallpaper, true);
                    _blur.StandardDeviation = _theme.BlurAmount;
                    _d2d.Transform = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(ox, oy);
                    _d2d.DrawImage(_blur);
                    _d2d.Transform = Matrix3x2.Identity;
                }
                catch (Exception ex) { _wpBlurBroken = true; Core.Log.Ex("WallpaperBlur", ex); }
            }
        }

        if (_theme.TintStrength > 0)
        {
            _tint.Opacity = _theme.TintStrength / 100f;
            _d2d.FillRectangle(new Rect(0, 0, _width, _height), _tint);
            _tint.Opacity = 1f;
        }
    }

    private void DrawTileChrome(Camera cam, IReadOnlyList<WindowItem> items, int hoverIndex, bool hoverClose, float opacity)
    {
        if (opacity <= 0.01f) return;

        for (int i = 0; i < items.Count; i++)
        {
            WindowItem it = items[i];
            // DWM thumbnails draw above our content, so icon/badge/close would be hidden under the
            // thumbnail; thumbnailed tiles stay clean (Close is in the right-click menu).
            if (IsThumbnailed(it.Hwnd)) continue;
            float lift = i < _lifts.Length ? _lifts[i] : 1f;
            float gx = it.WorldSize.X * (lift - 1f) * 0.5f;
            float gy = it.WorldSize.Y * (lift - 1f) * 0.5f;
            Vector2 tl = cam.WorldToScreen(it.WorldPos - new Vector2(gx, gy));
            Vector2 br = cam.WorldToScreen(it.WorldPos + it.WorldSize + new Vector2(gx, gy));
            float sw = br.X - tl.X, sh = br.Y - tl.Y;

            if (sw < 110f || sh < 72f) continue;

            ID2D1Bitmap? icon = IconProvider?.Invoke(it);
            if (icon != null)
            {
                float isz = 24f;
                var irect = new Rect(tl.X + 9f, tl.Y + 9f, isz, isz);
                var isize = icon.Size;
                ((ID2D1RenderTarget)_d2d).DrawBitmap(icon, irect, opacity,
                    BitmapInterpolationMode.Linear, new Rect(0f, 0f, isize.Width, isize.Height));

                if (it.StackCount > 1)
                {
                    string n = it.StackCount.ToString();
                    float bsz = 17f;
                    var bc = new Vector2(irect.X + isz - 3f, irect.Y + isz - 3f);
                    var brect = new Rect(bc.X - bsz * 0.5f, bc.Y - bsz * 0.5f, bsz, bsz);
                    _borderSel.Opacity = opacity;
                    _d2d.FillEllipse(new Ellipse(bc, bsz * 0.5f + 1f, bsz * 0.5f + 1f), _badgeBg);
                    _d2d.FillEllipse(new Ellipse(bc, bsz * 0.5f, bsz * 0.5f), _borderSel);
                    _text.Opacity = opacity;
                    _d2d.DrawText(n, _badgeFormat, brect, _text, DrawTextOptions.None);
                    _borderSel.Opacity = 1f; _text.Opacity = 1f;
                }
            }
            else if (it.StackCount > 1)
            {
                string n = it.StackCount.ToString();
                float bw = MathF.Max(24f, 14f + n.Length * 9f), bh = 24f;
                var brect = new Rect(tl.X + 8f, tl.Y + 8f, bw, bh);
                var rr = new RoundedRectangle { Rect = brect, RadiusX = bh * 0.5f, RadiusY = bh * 0.5f };
                _badgeBg.Opacity = opacity; _d2d.FillRoundedRectangle(rr, _badgeBg);
                _borderSel.Opacity = opacity; _d2d.DrawRoundedRectangle(rr, _borderSel, 1.4f);
                _text.Opacity = opacity; _d2d.DrawText(n, _badgeFormat, brect, _text, DrawTextOptions.None);
                _badgeBg.Opacity = 1f; _borderSel.Opacity = 1f; _text.Opacity = 1f;
            }

            if (i == hoverIndex)
            {
                var cr = CloseButtonRect(tl.X, tl.Y, sw, sh);
                var box = new RoundedRectangle { Rect = new Rect(cr.X, cr.Y, cr.Width, cr.Height), RadiusX = 4f, RadiusY = 4f };
                if (hoverClose) { _red.Opacity = opacity; _d2d.FillRoundedRectangle(box, _red); _red.Opacity = 1f; }
                else { _badgeBg.Opacity = opacity * 0.6f; _d2d.FillRoundedRectangle(box, _badgeBg); _badgeBg.Opacity = 1f; }
                float cx = cr.X + cr.Width * 0.5f, cy = cr.Y + cr.Height * 0.5f, d = 4f;
                _text.Opacity = opacity;
                _d2d.DrawLine(new Vector2(cx - d, cy - d), new Vector2(cx + d, cy + d), _text, 1.7f, _roundStroke);
                _d2d.DrawLine(new Vector2(cx - d, cy + d), new Vector2(cx + d, cy - d), _text, 1.7f, _roundStroke);
                _text.Opacity = 1f;
            }
        }
    }

    private void DrawArrow(float opacity)
    {
        if (opacity <= 0.01f) return;
        var r = ArrowRect;
        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;

        var p1 = new System.Numerics.Vector2(cx + 3f, cy - 6f);
        var p2 = new System.Numerics.Vector2(cx - 3f, cy);
        var p3 = new System.Numerics.Vector2(cx + 3f, cy + 6f);

        _text.Opacity = opacity * 0.10f;
        _d2d.DrawLine(p1, p2, _text, 8f, _roundStroke);
        _d2d.DrawLine(p2, p3, _text, 8f, _roundStroke);
        _text.Opacity = opacity * 0.18f;
        _d2d.DrawLine(p1, p2, _text, 4.5f, _roundStroke);
        _d2d.DrawLine(p2, p3, _text, 4.5f, _roundStroke);

        _text.Opacity = opacity * 0.92f;
        _d2d.DrawLine(p1, p2, _text, 2f, _roundStroke);
        _d2d.DrawLine(p2, p3, _text, 2f, _roundStroke);

        // The edge tab is a real control, not just decoration; label it so it is discoverable.
        _textDim.Opacity = opacity * 0.78f;
        _d2d.DrawText("Settings", _hintFormat, new Rect(r.X - 88f, cy - 11f, 78f, 22f), _textDim, DrawTextOptions.Clip);
        _text.Opacity = 1f;
        _textDim.Opacity = 1f;
    }

    private static readonly string[] TutorialTitles =
    {
        "Drag a window",
        "Move the canvas",
        "Switch windows",
        "Close the canvas",
    };

    private static readonly string[] TutorialBodies =
    {
        "Drag any window tile to a new spot.",
        "Drag an empty area to pan around.",
        "Click a window or press Enter to open it.",
        "Press Esc to return to your desktop.",
    };

    private System.Drawing.RectangleF TutorialPanelBox()
    {
        float w = MathF.Min(_width - 64f, 640f);
        const float h = 168f;
        float x = (_width - w) * 0.5f;
        float y = MathF.Max(_safeTop + 12f, _height - _safeBottom - 46f - h);
        return new System.Drawing.RectangleF(x, y, w, h);
    }

    public System.Drawing.RectangleF TutorialPanelRect => TutorialPanelBox();

    public System.Drawing.RectangleF TutorialSkipRect
    {
        get
        {
            var p = TutorialPanelBox();
            return new System.Drawing.RectangleF(p.Right - 20f - 116f, p.Bottom - 20f - 32f, 116f, 32f);
        }
    }

    private void DrawTutorialCard(int step, bool skipHover, float opacity)
    {
        if (opacity <= 0.01f) return;
        step = Math.Clamp(step, 0, TutorialTitles.Length - 1);
        var p = TutorialPanelBox();
        float x = p.X, y = p.Y, w = p.Width, h = p.Height;

        // Soft elevation under the card.
        var shadow = new RoundedRectangle { Rect = new Rect(x - 6f, y - 6f, w + 12f, h + 14f), RadiusX = 24f, RadiusY = 24f };
        SetDyn(0, 0.28f * opacity);
        _d2d.FillRoundedRectangle(shadow, _dyn);

        var card = new RoundedRectangle { Rect = new Rect(x, y, w, h), RadiusX = 20f, RadiusY = 20f };
        SetDyn(Theme.Rgb(19, 21, 28), 0.97f * opacity);
        _d2d.FillRoundedRectangle(card, _dyn);
        SetDyn(_theme.Accent, 0.42f * opacity);
        _d2d.DrawRoundedRectangle(card, _dyn, 1.2f);

        // Accent bar on the left edge.
        var bar = new RoundedRectangle { Rect = new Rect(x + 1.2f, y + 20f, 4f, h - 40f), RadiusX = 2f, RadiusY = 2f };
        SetDyn(_theme.Accent, 0.9f * opacity);
        _d2d.FillRoundedRectangle(bar, _dyn);

        // Step illustration tile.
        var iconBox = new RoundedRectangle { Rect = new Rect(x + 22f, y + 36f, 96f, 96f), RadiusX = 18f, RadiusY = 18f };
        SetDyn(Theme.Rgb(28, 32, 44), 0.95f * opacity);
        _d2d.FillRoundedRectangle(iconBox, _dyn);
        SetDyn(_theme.Accent, 0.32f * opacity);
        _d2d.DrawRoundedRectangle(iconBox, _dyn, 1f);
        DrawTutorialIcon(step, x + 70f, y + 84f, opacity);

        // Eyebrow, title, body.
        var eyebrowFmt = WidgetFormat("title", 10.5f);
        SetDyn(_theme.Accent, 0.92f * opacity);
        _d2d.DrawText($"TUTORIAL · {step + 1} / {TutorialTitles.Length}", eyebrowFmt,
            new Rect(x + 138f, y + 20f, 320f, 16f), _dyn, DrawTextOptions.Clip);
        _text.Opacity = opacity;
        _d2d.DrawText(TutorialTitles[step], WidgetFormat("title", 19f),
            new Rect(x + 138f, y + 38f, w - 160f, 30f), _text, DrawTextOptions.Clip);
        _textDim.Opacity = opacity;
        _d2d.DrawText(TutorialBodies[step], WidgetFormat("text", 13f),
            new Rect(x + 138f, y + 74f, w - 160f, 22f), _textDim, DrawTextOptions.Clip);

        // Progress pills.
        float px = x + 138f;
        for (int i = 0; i < TutorialTitles.Length; i++)
        {
            bool active = i == step;
            bool done = i < step;
            float pw = active ? 26f : 8f;
            var pill = new RoundedRectangle { Rect = new Rect(px, y + 121f, pw, 6f), RadiusX = 3f, RadiusY = 3f };
            if (active) SetDyn(_theme.Accent, 0.95f * opacity);
            else if (done) SetDyn(_theme.Accent, 0.45f * opacity);
            else SetDyn(Theme.Rgb(72, 78, 94), 0.8f * opacity);
            _d2d.FillRoundedRectangle(pill, _dyn);
            px += pw + 7f;
        }

        // Skip button.
        var sr = TutorialSkipRect;
        var skip = new RoundedRectangle
        {
            Rect = new Rect(sr.X, sr.Y, sr.Width, sr.Height),
            RadiusX = sr.Height * 0.5f,
            RadiusY = sr.Height * 0.5f,
        };
        SetDyn(_theme.Accent, (skipHover ? 0.26f : 0.10f) * opacity);
        _d2d.FillRoundedRectangle(skip, _dyn);
        SetDyn(_theme.Accent, (skipHover ? 0.95f : 0.45f) * opacity);
        _d2d.DrawRoundedRectangle(skip, _dyn, 1f);
        _text.Opacity = opacity;
        _d2d.DrawText("Skip tutorial", WidgetFormat("button", 12f),
            new Rect(sr.X, sr.Y, sr.Width, sr.Height), _text, DrawTextOptions.Clip);

        _text.Opacity = 1f;
        _textDim.Opacity = 1f;
    }

    private void DrawTutorialIcon(int step, float cx, float cy, float opacity)
    {
        float a = 0.92f * opacity;
        switch (step)
        {
            case 0: // Drag a tile: a small tile plus a diagonal arrow.
            {
                var tile = new RoundedRectangle { Rect = new Rect(cx - 32f, cy - 22f, 38f, 28f), RadiusX = 6f, RadiusY = 6f };
                SetDyn(_theme.Accent, 0.18f * opacity);
                _d2d.FillRoundedRectangle(tile, _dyn);
                SetDyn(_theme.Accent, a);
                _d2d.DrawRoundedRectangle(tile, _dyn, 1.6f);
                var from = new Vector2(cx - 6f, cy + 16f);
                var to = new Vector2(cx + 24f, cy - 10f);
                _d2d.DrawLine(from, to, _dyn, 2f, _roundStroke);
                _d2d.DrawLine(to, to + new Vector2(-9f, 1f), _dyn, 2f, _roundStroke);
                _d2d.DrawLine(to, to + new Vector2(-1f, 9f), _dyn, 2f, _roundStroke);
                break;
            }
            case 1: // Pan: four-way arrows.
            {
                SetDyn(_theme.Accent, a);
                _d2d.DrawLine(new Vector2(cx - 26f, cy), new Vector2(cx + 26f, cy), _dyn, 2f, _roundStroke);
                _d2d.DrawLine(new Vector2(cx, cy - 26f), new Vector2(cx, cy + 26f), _dyn, 2f, _roundStroke);
                _d2d.DrawLine(new Vector2(cx - 26f, cy), new Vector2(cx - 18f, cy - 5f), _dyn, 2f, _roundStroke);
                _d2d.DrawLine(new Vector2(cx - 26f, cy), new Vector2(cx - 18f, cy + 5f), _dyn, 2f, _roundStroke);
                _d2d.DrawLine(new Vector2(cx + 26f, cy), new Vector2(cx + 18f, cy - 5f), _dyn, 2f, _roundStroke);
                _d2d.DrawLine(new Vector2(cx + 26f, cy), new Vector2(cx + 18f, cy + 5f), _dyn, 2f, _roundStroke);
                _d2d.DrawLine(new Vector2(cx, cy - 26f), new Vector2(cx - 5f, cy - 18f), _dyn, 2f, _roundStroke);
                _d2d.DrawLine(new Vector2(cx, cy - 26f), new Vector2(cx + 5f, cy - 18f), _dyn, 2f, _roundStroke);
                _d2d.DrawLine(new Vector2(cx, cy + 26f), new Vector2(cx - 5f, cy + 18f), _dyn, 2f, _roundStroke);
                _d2d.DrawLine(new Vector2(cx, cy + 26f), new Vector2(cx + 5f, cy + 18f), _dyn, 2f, _roundStroke);
                break;
            }
            case 2: // Switch: two overlapping windows.
            {
                var a1 = new RoundedRectangle { Rect = new Rect(cx - 30f, cy - 24f, 34f, 26f), RadiusX = 5f, RadiusY = 5f };
                var a2 = new RoundedRectangle { Rect = new Rect(cx - 4f, cy - 4f, 34f, 26f), RadiusX = 5f, RadiusY = 5f };
                SetDyn(_theme.Accent, 0.16f * opacity);
                _d2d.FillRoundedRectangle(a1, _dyn);
                _d2d.FillRoundedRectangle(a2, _dyn);
                SetDyn(_theme.Accent, a);
                _d2d.DrawRoundedRectangle(a1, _dyn, 1.6f);
                _d2d.DrawRoundedRectangle(a2, _dyn, 1.6f);
                _d2d.DrawLine(new Vector2(cx + 2f, cy - 18f), new Vector2(cx + 16f, cy - 18f), _dyn, 2f, _roundStroke);
                _d2d.DrawLine(new Vector2(cx + 16f, cy - 18f), new Vector2(cx + 11f, cy - 22f), _dyn, 2f, _roundStroke);
                _d2d.DrawLine(new Vector2(cx + 16f, cy - 18f), new Vector2(cx + 11f, cy - 14f), _dyn, 2f, _roundStroke);
                break;
            }
            default: // Close: Esc keycap.
            {
                var key = new RoundedRectangle { Rect = new Rect(cx - 32f, cy - 18f, 64f, 34f), RadiusX = 8f, RadiusY = 8f };
                SetDyn(_theme.Accent, 0.16f * opacity);
                _d2d.FillRoundedRectangle(key, _dyn);
                SetDyn(_theme.Accent, a);
                _d2d.DrawRoundedRectangle(key, _dyn, 1.6f);
                _text.Opacity = opacity;
                _d2d.DrawText("Esc", WidgetFormat("badge", 14f), new Rect(cx - 32f, cy - 18f, 64f, 34f), _text, DrawTextOptions.Clip);
                _text.Opacity = 1f;
                break;
            }
        }
    }

    private void DrawHelpCard(string title, string[] lines, string footer, float opacity)
    {
        if (opacity <= 0.01f) return;
        float w = MathF.Min(_width - 64f, 760f);
        const float lineH = 26f;
        float h = 54f + lines.Length * lineH + 44f;
        float x = (_width - w) * 0.5f;
        float y = _safeTop + MathF.Max(12f, (_height - _safeTop - _safeBottom - h) * 0.5f);

        var rr = new RoundedRectangle { Rect = new Rect(x, y, w, h), RadiusX = 18f, RadiusY = 18f };
        SetDyn(Theme.Rgb(18, 20, 26), 0.96f * opacity);
        _d2d.FillRoundedRectangle(rr, _dyn);
        SetDyn(Theme.Rgb(95, 105, 128), 0.85f * opacity);
        _d2d.DrawRoundedRectangle(rr, _dyn, 1.2f);

        _text.Opacity = opacity;
        _d2d.DrawText(title, _captionFormat, new Rect(x, y + 14f, w, 30f), _text, DrawTextOptions.Clip);
        _textDim.Opacity = opacity;
        for (int i = 0; i < lines.Length; i++)
            _d2d.DrawText(lines[i], _hintFormat,
                new Rect(x + 22f, y + 50f + i * lineH, w - 44f, lineH), _textDim, DrawTextOptions.Clip);
        _text.Opacity = opacity * 0.72f;
        _d2d.DrawText(footer, _hintFormat, new Rect(x, y + h - 34f, w, 22f), _text, DrawTextOptions.Clip);
        _text.Opacity = 1f;
        _textDim.Opacity = 1f;
    }

    private void DrawDotGrid(Camera camera, float opacity)
    {
        if (opacity <= 0.003f) return;
        _dot.Opacity = opacity;

        float baseSpacing = Math.Clamp(_theme.DotSpacing, 40, 200);
        float spacing = baseSpacing;
        while (spacing * camera.Zoom < 26f) spacing *= 2f;
        while (spacing * camera.Zoom > 90f) spacing *= 0.5f;

        Vector2 topLeft = camera.ScreenToWorld(Vector2.Zero);
        Vector2 bottomRight = camera.ScreenToWorld(new Vector2(_width, _height));

        float startX = MathF.Floor(topLeft.X / spacing) * spacing;
        float startY = MathF.Floor(topLeft.Y / spacing) * spacing;
        float radius = Math.Clamp(_theme.DotSize, 6, 50) / 10f;

        int cols = Math.Max(0, (int)MathF.Floor((bottomRight.X - startX) / spacing) + 1);
        int rows = Math.Max(0, (int)MathF.Floor((bottomRight.Y - startY) / spacing) + 1);
        if (cols == 0 || rows == 0) return;

        // Dots are still only generated for the visible world range (no off-screen work), but
        // up to 16x16 of them live in one cached path geometry. Tiles are positioned with the
        // context transform, so panning costs a few FillGeometry calls instead of ~10k FillEllipse.
        EnsureDotTileCache(spacing, radius);
        for (int ty = 0; ty < rows; ty += DotTileDots)
        {
            int tileRows = Math.Min(DotTileDots, rows - ty);
            for (int tx = 0; tx < cols; tx += DotTileDots)
            {
                int tileCols = Math.Min(DotTileDots, cols - tx);
                ID2D1PathGeometry geo = GetDotTile(tileCols, tileRows, spacing, radius);
                Vector2 origin = camera.WorldToScreen(new Vector2(startX + tx * spacing, startY + ty * spacing));
                _d2d.Transform = Matrix3x2.CreateTranslation(origin.X, origin.Y);
                _d2d.FillGeometry(geo, _dot);
            }
        }
        _d2d.Transform = Matrix3x2.Identity;
    }

    private void EnsureDotTileCache(float spacing, float radius)
    {
        if (_dotTileSpacing == spacing && _dotTileRadius == radius) return;
        foreach (var g in _dotTileGeos.Values) g.Dispose();
        _dotTileGeos.Clear();
        _dotTileSpacing = spacing;
        _dotTileRadius = radius;
    }

    private ID2D1PathGeometry GetDotTile(int cols, int rows, float spacing, float radius)
    {
        if (_dotTileGeos.TryGetValue((cols, rows), out var cached)) return cached;

        ID2D1PathGeometry geo = _d2dFactory.CreatePathGeometry();
        using (var sink = geo.Open())
        {
            sink.SetFillMode(Vortice.Direct2D1.FillMode.Winding);
            for (int ix = 0; ix < cols; ix++)
                for (int iy = 0; iy < rows; iy++)
                    AddCircleFigure(sink, new Vector2(ix * spacing, iy * spacing), radius);
            sink.Close();
        }
        _dotTileGeos[(cols, rows)] = geo;
        return geo;
    }

    // Four cubic Beziers per dot (the standard circle approximation D2D itself uses for ellipses).
    private static void AddCircleFigure(ID2D1GeometrySink sink, Vector2 c, float r)
    {
        float o = r * CircleBezierKappa;
        sink.BeginFigure(new Vector2(c.X + r, c.Y), FigureBegin.Filled);
        sink.AddBezier(new BezierSegment(new Vector2(c.X + r, c.Y + o), new Vector2(c.X + o, c.Y + r), new Vector2(c.X, c.Y + r)));
        sink.AddBezier(new BezierSegment(new Vector2(c.X - o, c.Y + r), new Vector2(c.X - r, c.Y + o), new Vector2(c.X - r, c.Y)));
        sink.AddBezier(new BezierSegment(new Vector2(c.X - r, c.Y - o), new Vector2(c.X - o, c.Y - r), new Vector2(c.X, c.Y - r)));
        sink.AddBezier(new BezierSegment(new Vector2(c.X + o, c.Y - r), new Vector2(c.X + r, c.Y - o), new Vector2(c.X + r, c.Y)));
        sink.EndFigure(FigureEnd.Closed);
    }

    private float Fade(IntPtr hwnd) => ContentFadeProvider?.Invoke(hwnd) ?? 1f;

    private void StepHoverSprings(IReadOnlyList<WindowItem> items, int hoverIndex, float commitFade, float dt)
    {
        if (_lifts.Length != items.Count) _lifts = new float[items.Count];
        dt = Math.Clamp(dt, 0f, 0.05f);
        float hoverScale = 1f + _theme.HoverLift / 1000f;
        // Critically damped: an underdamped spring made the hover lift bounce/oscillate visibly.
        const float stiffness = 340f, damping = 37f;
        _hoverAnimating = false;

        _liveSpringKeys.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            string key = items[i].AppKey + "#" + items[i].Hwnd.ToInt64();
            _liveSpringKeys.Add(key);
            float target = (i == hoverIndex && commitFade <= 0f) ? 1f : 0f;
            _hoverSprings.TryGetValue(key, out Vector2 s);
            s.Y += ((target - s.X) * stiffness - s.Y * damping) * dt;
            s.X += s.Y * dt;
            _hoverSprings[key] = s;
            _lifts[i] = 1f + (hoverScale - 1f) * s.X;
            if (MathF.Abs(s.X - target) > 0.0015f || MathF.Abs(s.Y) > 0.01f) _hoverAnimating = true;
        }

        if (_hoverSprings.Count > items.Count + 16)
        {
            _deadSpringKeys.Clear();
            foreach (string k in _hoverSprings.Keys)
                if (!_liveSpringKeys.Contains(k)) _deadSpringKeys.Add(k);
            foreach (string k in _deadSpringKeys) _hoverSprings.Remove(k);
        }
    }

    private readonly System.Diagnostics.Stopwatch _caretClock = System.Diagnostics.Stopwatch.StartNew();
    private bool CaretOn() => (_caretClock.ElapsedMilliseconds / 530) % 2 == 0;

    public float MeasureNoteTextHeight(string text, float contentWidth)
    {
        if (_deviceLost || _dwrite == null) return 0f;
        if (string.IsNullOrEmpty(text)) text = " ";
        using var layout = _dwrite.CreateTextLayout(text, _noteFormat, MathF.Max(10f, contentWidth), 100000f);
        return layout.Metrics.Height;
    }

    private ID2D1Bitmap? GetPinImage(string file)
    {
        if (_pinImages.TryGetValue(file, out var cached)) return cached;
        try
        {
            string path = System.IO.Path.Combine(Core.PinStore.ImagesDir, file);
            if (!System.IO.File.Exists(path)) return null;
            using var bmp = new System.Drawing.Bitmap(path);
            var rect = new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                var props = new BitmapProperties1(
                    new PixelFormat(Format.B8G8R8A8_UNorm, DcAlphaMode.Premultiplied), 96f, 96f, BitmapOptions.None);
                var d2dbmp = _d2d.CreateBitmap(new SizeI(bmp.Width, bmp.Height), data.Scan0, (uint)data.Stride, props);
                _pinImages[file] = d2dbmp;
                return d2dbmp;
            }
            finally { bmp.UnlockBits(data); }
        }
        catch (Exception ex) { Core.Log.Ex("GetPinImage", ex); return null; }
    }

    private IDWriteTextFormat WidgetFormat(string role, float size)
    {
        int key = (int)MathF.Round(MathF.Max(5f, size) * 2f);
        string cacheKey = role + ":" + key;
        if (_widgetFormats.TryGetValue(cacheKey, out var cached)) return cached;
        float pt = key / 2f;
        IDWriteTextFormat fmt = role switch
        {
            "time" => _dwrite.CreateTextFormat("Segoe UI", null, FontWeight.SemiBold, FontStyle.Normal,
                FontStretch.Normal, pt, "en-us"),
            "mediaTitle" => _dwrite.CreateTextFormat("Segoe UI", null, FontWeight.SemiBold, FontStyle.Normal,
                FontStretch.Normal, pt, "en-us"),
            "badge" => _dwrite.CreateTextFormat("Segoe UI", null, FontWeight.Bold, FontStyle.Normal,
                FontStretch.Normal, pt, "en-us"),
            "title" => _dwrite.CreateTextFormat("Segoe UI", null, FontWeight.SemiBold, FontStyle.Normal,
                FontStretch.Normal, pt, "en-us"),
            _ => _dwrite.CreateTextFormat("Segoe UI", null, FontWeight.Normal, FontStyle.Normal,
                FontStretch.Normal, pt, "en-us"),
        };
        switch (role)
        {
            case "title":
            case "text":
                fmt.TextAlignment = TextAlignment.Leading;
                fmt.ParagraphAlignment = ParagraphAlignment.Center;
                fmt.WordWrapping = WordWrapping.NoWrap;
                break;
            case "mediaTitle":
            case "badge":
            case "button":
                fmt.TextAlignment = TextAlignment.Center;
                fmt.ParagraphAlignment = ParagraphAlignment.Center;
                fmt.WordWrapping = WordWrapping.NoWrap;
                break;
            default: // time, hint
                fmt.TextAlignment = TextAlignment.Center;
                fmt.ParagraphAlignment = ParagraphAlignment.Near;
                fmt.WordWrapping = WordWrapping.NoWrap;
                break;
        }
        _widgetFormats[cacheKey] = fmt;
        return fmt;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref ShFileInfo psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private ID2D1Bitmap? GetPathIcon(string path)
    {
        if (_pathIcons.TryGetValue(path, out var cached)) return cached;
        ID2D1Bitmap? result = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                var info = new ShFileInfo();
                IntPtr ok = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), 0x100);
                if (ok != IntPtr.Zero && info.hIcon != IntPtr.Zero)
                {
                    try
                    {
                        using var icon = System.Drawing.Icon.FromHandle(info.hIcon);
                        using var bmp = icon.ToBitmap();
                        var rect = new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height);
                        var data = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly,
                            System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                        try
                        {
                            var props = new BitmapProperties1(
                                new PixelFormat(Format.B8G8R8A8_UNorm, DcAlphaMode.Premultiplied), 96f, 96f, BitmapOptions.None);
                            result = _d2d.CreateBitmap(new SizeI(bmp.Width, bmp.Height), data.Scan0, (uint)data.Stride, props);
                        }
                        finally { bmp.UnlockBits(data); }
                    }
                    finally { DestroyIcon(info.hIcon); }
                }
            }
        }
        catch (Exception ex) { Core.Log.Ex("GetPathIcon", ex); result = null; }
        _pathIcons[path] = result;
        return result;
    }

    private void DrawStandInsWorld(IReadOnlyList<StandIn> standIns, int hoverIndex, float opacity)
    {
        if (opacity <= 0.01f) return;
        for (int i = 0; i < standIns.Count; i++)
        {
            StandIn s = standIns[i];
            if (s == null) continue;
            float w = MathF.Max(1f, s.W), h = MathF.Max(1f, s.H);
            float minSide = MathF.Min(w, h);
            var rect = new Rect(s.X, s.Y, w, h);
            const float radius = 14f;
            var rr = new RoundedRectangle { Rect = rect, RadiusX = radius, RadiusY = radius };
            bool hovered = i == hoverIndex;

            SetDyn(Theme.Rgb(22, 24, 31), 0.94f * opacity);
            _d2d.FillRoundedRectangle(rr, _dyn);
            if (hovered)
            {
                _borderSel.Opacity = opacity;
                _d2d.DrawRoundedRectangle(rr, _borderSel, 2.0f);
                _borderSel.Opacity = 1f;
            }
            else
            {
                SetDyn(Theme.Rgb(120, 130, 152), 0.5f * opacity);
                _d2d.DrawRoundedRectangle(rr, _dyn, 1.1f);
            }

            float titleSize = Math.Clamp(minSide * 0.11f, 14f, 28f);
            float hintSize = Math.Clamp(titleSize * 0.78f, 11f, 20f);
            float pad = MathF.Max(8f, w * 0.08f);
            float textW = MathF.Max(10f, w - 2f * pad);
            float titleH = titleSize * 1.45f;
            float statusH = hintSize * 1.45f;
            float bottom = s.Y + h - MathF.Max(8f, h * 0.06f);
            float statusY = bottom - statusH;
            float titleY = MathF.Max(s.Y + 2f, statusY - titleH);

            // Icon sits centred in the free area above the title, clamped so it cannot spill
            // outside the tile or cover the text on short tiles.
            float iconSize = Math.Clamp(minSide * 0.18f, 28f, 72f);
            float iconTop = s.Y + MathF.Max(6f, h * 0.06f);
            float iconY = iconTop + MathF.Max(0f, (titleY - iconTop - iconSize) * 0.5f);
            float iconX = s.X + (w - iconSize) * 0.5f;

            ID2D1Bitmap? icon = string.IsNullOrWhiteSpace(s.ExePath) ? null : GetPathIcon(s.ExePath);
            if (icon != null)
            {
                var irect = new Rect(iconX, iconY, iconSize, iconSize);
                var isize = icon.Size;
                ((ID2D1RenderTarget)_d2d).DrawBitmap(icon, irect, opacity, BitmapInterpolationMode.Linear,
                    new Rect(0f, 0f, isize.Width, isize.Height));
            }
            else
            {
                var badge = new RoundedRectangle
                {
                    Rect = new Rect(iconX, iconY, iconSize, iconSize),
                    RadiusX = iconSize * 0.24f, RadiusY = iconSize * 0.24f,
                };
                SetDyn(Theme.Rgb(42, 48, 62), 0.95f * opacity);
                _d2d.FillRoundedRectangle(badge, _dyn);
                string initial = StandInInitial(s);
                _text.Opacity = opacity;
                _d2d.DrawText(initial, WidgetFormat("badge", MathF.Max(12f, iconSize * 0.42f)),
                    new Rect(iconX, iconY, iconSize, iconSize), _text, DrawTextOptions.Clip);
            }

            string title = StandInTitle(s);
            _text.Opacity = opacity;
            // "title" is left-aligned; "mediaTitle" is the centred single-line SemiBold variant.
            _d2d.DrawText(title, WidgetFormat("mediaTitle", titleSize),
                new Rect(s.X + pad, titleY, textW, titleH), _text, DrawTextOptions.Clip);
            _textDim.Opacity = opacity;
            _d2d.DrawText(s.Launching ? "Launching…" : "Suspended", WidgetFormat("hint", hintSize),
                new Rect(s.X + pad, statusY, textW, statusH), _textDim, DrawTextOptions.Clip);
            _text.Opacity = 1f;
            _textDim.Opacity = 1f;
        }
    }

    private static string StandInTitle(StandIn s)
    {
        if (!string.IsNullOrWhiteSpace(s.Title)) return s.Title;
        if (!string.IsNullOrWhiteSpace(s.ExePath))
        {
            try
            {
                string name = Path.GetFileNameWithoutExtension(s.ExePath);
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            catch { }
        }
        return string.IsNullOrWhiteSpace(s.AppKey) ? "Suspended app" : s.AppKey;
    }

    private static string StandInInitial(StandIn s)
    {
        string source = StandInTitle(s).Trim();
        return source.Length > 0 ? char.ToUpperInvariant(source[0]).ToString() : "?";
    }

    private void DrawWidgetsWorld(Camera cam, IReadOnlyList<Widget> widgets, int hoverWidgetIndex,
        float opacity, MediaWidgetService? media)
    {
        if (opacity <= 0.01f) return;
        for (int i = 0; i < widgets.Count; i++)
        {
            Widget w = widgets[i];
            float s = WidgetLayout.Scale(w);
            float pad = WidgetLayout.PaddingFor(w);
            float headerH = WidgetLayout.HeaderHeightFor(w);
            var rect = new Rect(w.X, w.Y, w.W, w.H);
            float r = 14f * MathF.Max(0.75f, s);
            var rr = new RoundedRectangle { Rect = rect, RadiusX = r, RadiusY = r };
            bool hovered = i == hoverWidgetIndex;

            SetDyn(Theme.Rgb(23, 25, 32), 0.94f * opacity);
            _d2d.FillRoundedRectangle(rr, _dyn);
            SetDyn(hovered ? Theme.Rgb(180, 192, 215) : Theme.Rgb(120, 130, 152), (hovered ? 0.95f : 0.5f) * opacity);
            _d2d.DrawRoundedRectangle(rr, _dyn, (hovered ? 1.8f : 1.1f) * MathF.Max(0.8f, s));

            string title = string.IsNullOrWhiteSpace(w.Title) ? WidgetLayout.DefaultTitle(w.Kind) : w.Title;
            var (cp, cs) = WidgetLayout.CloseButton(w);
            _text.Opacity = opacity;
            _d2d.DrawText(title, WidgetFormat("title", 13f * s),
                new Rect(w.X + pad, w.Y + 2f * s, MathF.Max(10f, cp.X - 4f * s - (w.X + pad)),
                    MathF.Max(10f, headerH - 4f * s)), _text, DrawTextOptions.Clip);

            // Close X.
            _textDim.Opacity = opacity * 0.9f;
            float xPad = cs.X * 0.24f;
            float stroke = 1.5f * MathF.Max(0.8f, s);
            _d2d.DrawLine(new Vector2(cp.X + xPad, cp.Y + xPad), new Vector2(cp.X + cs.X - xPad, cp.Y + cs.Y - xPad), _textDim, stroke);
            _d2d.DrawLine(new Vector2(cp.X + cs.X - xPad, cp.Y + xPad), new Vector2(cp.X + xPad, cp.Y + cs.Y - xPad), _textDim, stroke);

            // Resize grip in the bottom-right corner (generous hit area, see WidgetLayout.ResizeHandle).
            var (gp, gs) = WidgetLayout.ResizeHandle(w);
            _textDim.Opacity = opacity * (hovered ? 0.85f : 0.55f);
            float margin = 4f * s;
            float gStroke = 1.6f * MathF.Max(0.8f, s);
            for (int k = 0; k < 3; k++)
            {
                float d = (5f + k * 5.5f) * s;
                _d2d.DrawLine(new Vector2(gp.X + gs.X - margin, gp.Y + gs.Y - margin - d),
                    new Vector2(gp.X + gs.X - margin - d, gp.Y + gs.Y - margin), _textDim, gStroke, _roundStroke);
            }

            switch (w.Kind)
            {
                case WidgetKind.ClockBattery: DrawClockBatteryWidget(w, opacity); break;
                case WidgetKind.Media: DrawMediaWidget(w, opacity, media); break;
                case WidgetKind.Checklist: DrawChecklistWidget(w, opacity); break;
                case WidgetKind.QuickLaunch: DrawQuickLaunchWidget(w, opacity); break;
            }
        }
        _text.Opacity = 1f;
        _textDim.Opacity = 1f;
    }

    private void DrawClockBatteryWidget(Widget w, float opacity)
    {
        float s = WidgetLayout.Scale(w);
        float pad = WidgetLayout.PaddingFor(w);
        float headerH = WidgetLayout.HeaderHeightFor(w);
        float bodyTop = w.Y + headerH;
        var timeFmt = WidgetFormat("time", 22f * s);
        var hintFmt = WidgetFormat("hint", 13f * s);

        float barH = MathF.Max(5f * s, 8f * s);
        float barY = w.Y + w.H - 22f * s - barH;
        float statusY = barY - 24f * s;
        float dateY = statusY - 22f * s;
        float timeH = 34f * s;
        float timeY = bodyTop + MathF.Max(0f, (dateY - bodyTop - timeH) * 0.45f);

        _text.Opacity = opacity;
        _d2d.DrawText(DateTime.Now.ToString("HH:mm:ss"), timeFmt,
            new Rect(w.X + pad, timeY, MathF.Max(10f, w.W - 2f * pad), timeH), _text, DrawTextOptions.Clip);
        _textDim.Opacity = opacity;
        _d2d.DrawText(DateTime.Now.ToString("dddd, d MMMM"), hintFmt,
            new Rect(w.X + pad, dateY, MathF.Max(10f, w.W - 2f * pad), 20f * s), _textDim, DrawTextOptions.Clip);

        try
        {
            var ps = System.Windows.Forms.SystemInformation.PowerStatus;
            float frac = ps.BatteryLifePercent;
            string status;
            if (ps.BatteryChargeStatus == System.Windows.Forms.BatteryChargeStatus.NoSystemBattery ||
                float.IsNaN(frac) || frac < 0f || frac > 1f)
            {
                status = "No battery";
            }
            else
            {
                int pct = (int)MathF.Round(frac * 100f);
                string state = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online ? "plugged in" : "on battery";
                status = $"Battery {pct}% · {state}";
                float bx = w.X + pad * 2f;
                float bw = MathF.Max(12f, w.W - pad * 4f);
                float radius = barH * 0.5f;
                var barBg = new RoundedRectangle { Rect = new Rect(bx, barY, bw, barH), RadiusX = radius, RadiusY = radius };
                SetDyn(Theme.Rgb(52, 56, 68), opacity);
                _d2d.FillRoundedRectangle(barBg, _dyn);
                float fillW = MathF.Max(radius * 2f, bw * frac);
                var barFill = new RoundedRectangle { Rect = new Rect(bx, barY, fillW, barH), RadiusX = radius, RadiusY = radius };
                SetDyn(frac <= 0.2f ? Theme.Rgb(235, 95, 95) : Theme.Rgb(255, 196, 84), opacity);
                _d2d.FillRoundedRectangle(barFill, _dyn);
            }
            _textDim.Opacity = opacity;
            _d2d.DrawText(status, hintFmt,
                new Rect(w.X + pad, statusY, MathF.Max(10f, w.W - 2f * pad), 20f * s), _textDim, DrawTextOptions.Clip);
        }
        catch { }
    }

    private void DrawMediaWidget(Widget w, float opacity, MediaWidgetService? media)
    {
        bool has = media?.HasSession == true;
        float s = WidgetLayout.Scale(w);
        float pad = WidgetLayout.PaddingFor(w);
        float headerH = WidgetLayout.HeaderHeightFor(w);
        float bodyTop = w.Y + headerH;
        float btnH = 30f * s;
        float btnTop = w.Y + w.H - btnH - 12f * s;

        if (!has)
        {
            _textDim.Opacity = opacity;
            float hintH = 22f * s;
            float hintY = bodyTop + MathF.Max(0f, (btnTop - bodyTop - hintH) * 0.5f);
            _d2d.DrawText("No media playing", WidgetFormat("hint", 13f * s),
                new Rect(w.X + pad, hintY, MathF.Max(10f, w.W - 2f * pad), hintH), _textDim, DrawTextOptions.Clip);
            return;
        }

        string title = media!.Title;
        string artist = media.Artist;
        string album = media.Album;
        if (string.IsNullOrWhiteSpace(title)) title = "Unknown title";
        float blockH = 44f * s;
        float blockTop = bodyTop + MathF.Max(2f * s, (btnTop - bodyTop - blockH) * 0.35f);
        _text.Opacity = opacity;
        _d2d.DrawText(title, WidgetFormat("mediaTitle", 13f * s),
            new Rect(w.X + pad, blockTop, MathF.Max(10f, w.W - 2f * pad), 24f * s), _text, DrawTextOptions.Clip);
        _textDim.Opacity = opacity;
        _d2d.DrawText(string.IsNullOrWhiteSpace(artist) ? album : artist, WidgetFormat("hint", 13f * s),
            new Rect(w.X + pad, blockTop + 22f * s, MathF.Max(10f, w.W - 2f * pad), 20f * s), _textDim, DrawTextOptions.Clip);

        string[] labels = { "<<", media.IsPlaying ? "Pause" : "Play", ">>" };
        var btnFmt = WidgetFormat("button", 12f * s);
        for (int i = 0; i < 3; i++)
        {
            var (pos, size) = WidgetLayout.MediaButton(w, i);
            var btn = new RoundedRectangle { Rect = new Rect(pos.X, pos.Y, size.X, size.Y), RadiusX = 7f * s, RadiusY = 7f * s };
            SetDyn(Theme.Rgb(42, 46, 58), opacity);
            _d2d.FillRoundedRectangle(btn, _dyn);
            SetDyn(Theme.Rgb(100, 110, 132), 0.8f * opacity);
            _d2d.DrawRoundedRectangle(btn, _dyn, MathF.Max(0.8f, s));
            _text.Opacity = opacity;
            _d2d.DrawText(labels[i], btnFmt, new Rect(pos.X, pos.Y, size.X, size.Y), _text, DrawTextOptions.Clip);
        }
    }

    private void DrawChecklistWidget(Widget w, float opacity)
    {
        float s = WidgetLayout.Scale(w);
        float pad = WidgetLayout.PaddingFor(w);
        float headerH = WidgetLayout.HeaderHeightFor(w);
        int rows = Math.Min(w.Checklist.Count, WidgetLayout.ChecklistVisibleRows(w));
        if (rows == 0)
        {
            _textDim.Opacity = opacity;
            _d2d.DrawText("Right-click to edit checklist", WidgetFormat("hint", 13f * s),
                new Rect(w.X + pad, w.Y + headerH + 10f * s, MathF.Max(10f, w.W - 2f * pad), 22f * s), _textDim, DrawTextOptions.Clip);
            return;
        }

        var textFmt = WidgetFormat("text", 12.5f * s);
        float boxSize = 15f * s;
        for (int i = 0; i < rows; i++)
        {
            ChecklistEntry e = w.Checklist[i];
            var (pos, size) = WidgetLayout.ChecklistRow(w, i);
            float by = pos.Y + (size.Y - boxSize) * 0.5f;
            var box = new RoundedRectangle { Rect = new Rect(pos.X, by, boxSize, boxSize), RadiusX = 3.5f * s, RadiusY = 3.5f * s };
            SetDyn(Theme.Rgb(42, 46, 58), opacity);
            _d2d.FillRoundedRectangle(box, _dyn);
            SetDyn(Theme.Rgb(120, 132, 156), 0.85f * opacity);
            _d2d.DrawRoundedRectangle(box, _dyn, 1.2f * MathF.Max(0.8f, s));
            if (e.Done)
            {
                SetDyn(Theme.Rgb(130, 220, 155), opacity);
                float cStroke = 2f * MathF.Max(0.8f, s);
                _d2d.DrawLine(new Vector2(pos.X + boxSize * 0.22f, by + boxSize * 0.55f),
                    new Vector2(pos.X + boxSize * 0.45f, by + boxSize * 0.80f), _dyn, cStroke);
                _d2d.DrawLine(new Vector2(pos.X + boxSize * 0.45f, by + boxSize * 0.80f),
                    new Vector2(pos.X + boxSize * 0.84f, by + boxSize * 0.20f), _dyn, cStroke);
            }
            _text.Opacity = opacity * (e.Done ? 0.55f : 1f);
            _d2d.DrawText(e.Text, textFmt,
                new Rect(pos.X + 22f * s, pos.Y, MathF.Max(10f, size.X - 24f * s), size.Y), _text, DrawTextOptions.Clip);
        }
        _text.Opacity = 1f;
    }

    private void DrawQuickLaunchWidget(Widget w, float opacity)
    {
        float s = WidgetLayout.Scale(w);
        float pad = WidgetLayout.PaddingFor(w);
        float headerH = WidgetLayout.HeaderHeightFor(w);
        int rows = Math.Min(w.QuickLaunch.Count, WidgetLayout.QuickVisibleRows(w));
        if (rows == 0)
        {
            _textDim.Opacity = opacity;
            _d2d.DrawText("Right-click to add apps", WidgetFormat("hint", 13f * s),
                new Rect(w.X + pad, w.Y + headerH + 10f * s, MathF.Max(10f, w.W - 2f * pad), 22f * s), _textDim, DrawTextOptions.Clip);
            return;
        }

        var textFmt = WidgetFormat("text", 12.5f * s);
        var badgeFmt = WidgetFormat("badge", 12f * s);
        for (int i = 0; i < rows; i++)
        {
            string path = w.QuickLaunch[i];
            string name = "";
            try { name = Path.GetFileNameWithoutExtension(path); } catch { }
            if (string.IsNullOrWhiteSpace(name)) name = path;
            var (pos, size) = WidgetLayout.QuickRow(w, i);
            float iconSize = MathF.Min(20f * s, MathF.Max(10f, size.Y - 4f * s));
            float iy = pos.Y + (size.Y - iconSize) * 0.5f;
            ID2D1Bitmap? icon = GetPathIcon(path);
            if (icon != null)
            {
                var irect = new Rect(pos.X, iy, iconSize, iconSize);
                var isize = icon.Size;
                ((ID2D1RenderTarget)_d2d).DrawBitmap(icon, irect, opacity, BitmapInterpolationMode.Linear,
                    new Rect(0f, 0f, isize.Width, isize.Height));
            }
            else
            {
                var fallback = new RoundedRectangle { Rect = new Rect(pos.X, iy, iconSize, iconSize), RadiusX = 5f * s, RadiusY = 5f * s };
                SetDyn(Theme.Rgb(50, 56, 72), opacity);
                _d2d.FillRoundedRectangle(fallback, _dyn);
                _text.Opacity = opacity;
                string initial = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?";
                _d2d.DrawText(initial, badgeFmt, new Rect(pos.X, iy, iconSize, iconSize), _text, DrawTextOptions.Clip);
            }
            _text.Opacity = opacity;
            _d2d.DrawText(name, textFmt,
                new Rect(pos.X + iconSize + 8f * s, pos.Y, MathF.Max(10f, size.X - iconSize - 10f * s), size.Y), _text, DrawTextOptions.Clip);
        }
    }
    private void DrawPinsWorld(Camera cam, IReadOnlyList<Pin> pins, string? editingId, string? resizeId,
    bool caretOn, float opacity)
    {
        if (opacity <= 0.003f) return;
        float z = MathF.Max(cam.Zoom, 0.001f);

        foreach (var pin in pins)
        {
            var rect = new Rect(pin.X, pin.Y, pin.W, pin.H);
            float rad = pin.Kind == PinKind.Note ? 12f : 8f;

            if (_theme.WindowShadows)
            {
                float sh = 14f;
                var sr = new RoundedRectangle
                {
                    Rect = new Rect(rect.X - sh * 0.3f, rect.Y + sh * 0.4f, rect.Width + sh * 0.6f, rect.Height + sh * 0.6f),
                    RadiusX = rad + 6f,
                    RadiusY = rad + 6f,
                };
                _shadow.Opacity = opacity * 0.8f;
                _d2d.FillRoundedRectangle(sr, _shadow);
                _shadow.Opacity = 1f;
            }

            var rr = new RoundedRectangle { Rect = rect, RadiusX = rad, RadiusY = rad };

            if (pin.Kind == PinKind.Image && pin.ImageFile != null)
            {
                var img = GetPinImage(pin.ImageFile);
                if (img != null)
                {
                    ID2D1RoundedRectangleGeometry geo = GetRoundGeo(rect, rad, rad);
                    _d2d.PushLayer(new LayerParameters1
                    {
                        ContentBounds = rect,
                        GeometricMask = geo,
                        Opacity = 1f,
                        MaskAntialiasMode = AntialiasMode.PerPrimitive,
                        MaskTransform = Matrix3x2.CreateTranslation(rect.X, rect.Y),
                        LayerOptions = LayerOptions1.None,
                    }, null!);
                    var sz = img.Size;
                    ((ID2D1RenderTarget)_d2d).DrawBitmap(img, rect, opacity, BitmapInterpolationMode.Linear,
                        new Rect(0f, 0f, sz.Width, sz.Height));
                    _d2d.PopLayer();
                }
                else { _placeholder.Opacity = opacity; _d2d.FillRoundedRectangle(rr, _placeholder); _placeholder.Opacity = 1f; }
                _noteEdge.Opacity = opacity; _d2d.DrawRoundedRectangle(rr, _noteEdge, 1.2f / z); _noteEdge.Opacity = 1f;
            }
            else
            {
                _noteBg.Opacity = opacity; _d2d.FillRoundedRectangle(rr, _noteBg); _noteBg.Opacity = 1f;
                _noteEdge.Opacity = opacity; _d2d.DrawRoundedRectangle(rr, _noteEdge, 1.2f / z); _noteEdge.Opacity = 1f;

                float pad = 12f;
                var textRect = new Rect(rect.X + pad, rect.Y + pad, rect.Width - 2f * pad, rect.Height - 2f * pad);
                bool editing = pin.Id == editingId;
                if (pin.Text.Length > 0 || editing)
                {
                    string shown = editing && caretOn ? pin.Text + "|" : pin.Text;
                    _text.Opacity = opacity;
                    _d2d.DrawText(shown, _noteFormat, textRect, _text, DrawTextOptions.Clip);
                    _text.Opacity = 1f;
                }
                else
                {
                    _textDim.Opacity = opacity * 0.55f;
                    _d2d.DrawText("Note", _noteFormat, textRect, _textDim, DrawTextOptions.Clip);
                    _textDim.Opacity = 1f;
                }
            }

            if (pin.Locked)
            {
                float dr = 4f / z;
                _borderSel.Opacity = opacity;
                _d2d.FillEllipse(new Ellipse(new Vector2(rect.X + 10f / z, rect.Y + 10f / z), dr, dr), _borderSel);
                _borderSel.Opacity = 1f;
            }

            if (pin.Id == resizeId)
            {
                _borderSel.Opacity = opacity;
                _d2d.DrawRoundedRectangle(rr, _borderSel, 2f / z);
                float hs = 14f / z;
                var handle = new Rect(rect.X + rect.Width - hs, rect.Y + rect.Height - hs, hs, hs);
                _d2d.FillRectangle(handle, _borderSel);
                _borderSel.Opacity = 1f;
            }
        }
    }

    private float ToolbarY => _height - _safeBottom - BtnSize - 50f;

    public System.Drawing.RectangleF DrawToggleRect => new(18f, _height - _safeBottom - BtnSize - 12f, BtnSize, BtnSize);

    public System.Drawing.RectangleF ToolButtonRect(int i)
    {
        float totalW = ToolButtonCount * BtnSize + (ToolButtonCount - 1) * BtnGap;
        float x0 = (_width - totalW) * 0.5f;
        return new System.Drawing.RectangleF(x0 + i * (BtnSize + BtnGap), ToolbarY, BtnSize, BtnSize);
    }

    private static Vector2 SpringTo(Vector2 s, float target, float dt)
    {

        float a = (target - s.X) * 320f - s.Y * 26f;
        s.Y += a * dt;
        s.X += s.Y * dt;
        return s;
    }

    private void StepButtonSprings(DrawState d, float dt)
    {
        dt = MathF.Min(dt, 0.05f);
        for (int i = 0; i < ToolButtonCount; i++)
            _btnSpring[i] = SpringTo(_btnSpring[i], d.Active && d.HoverButton == i ? 1f : 0f, dt);
        _btnSpring[ToolButtonCount] = SpringTo(_btnSpring[ToolButtonCount], d.HoverToggle ? 1f : 0f, dt);
    }

    private void DrawStrokesWorld(IReadOnlyList<Stroke> strokes, Stroke? inProgress, float zoom, float opacity)
    {
        if (opacity <= 0.003f) return;
        float z = MathF.Max(zoom, 0.001f);
        foreach (var s in strokes) DrawOneStroke(s, z, opacity);
        if (inProgress != null) DrawOneStroke(inProgress, z, opacity);
    }

    private void DrawOneStroke(Stroke s, float z, float opacity)
    {
        if (s.Count == 0) return;
        SetDyn(s.Color, opacity);
        float w = MathF.Max(0.5f, s.Thickness);

        switch (s.Kind)
        {
            case StrokeKind.Free:
                for (int i = 1; i < s.Count; i++)
                    _d2d.DrawLine(s.At(i - 1), s.At(i), _dyn, w, _roundStroke);
                if (s.Count == 1) _d2d.FillEllipse(new Ellipse(s.At(0), w * 0.5f, w * 0.5f), _dyn);
                break;
            case StrokeKind.Line:
                _d2d.DrawLine(s.At(0), s.At(s.Count - 1), _dyn, w, _roundStroke);
                break;
            case StrokeKind.Rect:
                {
                    var (x, y, bw, bh) = s.Bounds();
                    var rect = new Rect(x, y, bw, bh);
                    if (s.Fill >= 0) { SetDyn(s.Fill, opacity); _d2d.FillRectangle(rect, _dyn); SetDyn(s.Color, opacity); }
                    _d2d.DrawRectangle(rect, _dyn, w);
                    break;
                }
            case StrokeKind.Ellipse:
                {
                    var (x, y, bw, bh) = s.Bounds();
                    var el = new Ellipse(new Vector2(x + bw * 0.5f, y + bh * 0.5f), bw * 0.5f, bh * 0.5f);
                    if (s.Fill >= 0) { SetDyn(s.Fill, opacity); _d2d.FillEllipse(el, _dyn); SetDyn(s.Color, opacity); }
                    _d2d.DrawEllipse(el, _dyn, w);
                    break;
                }
        }
    }

    private void SetDyn(int rgb, float alpha) => _dyn.Color = Theme.ToColor4(rgb, alpha);

    private void DrawToolbar(DrawState d, float opacity)
    {
        if (opacity <= 0.01f || !_theme.ShowPaintButton) return;

        ID2D1Image? blurred = TryGrabBlur();

        DrawButton(DrawToggleRect, _btnSpring[ToolButtonCount].X, d.Active, opacity, blurred,
            (cx, cy, r) => DrawToolIcon(-1, cx, cy, r, d));

        if (!d.Active) return;

        for (int i = 0; i < ToolButtonCount; i++)
        {
            bool selected = i < 6 && (int)d.Tool == i;
            DrawButton(ToolButtonRect(i), _btnSpring[i].X, selected, opacity, blurred,
                (cx, cy, r) => DrawToolIcon(i, cx, cy, r, d));
        }
    }

    private ID2D1Image? TryGrabBlur()
    {
        if (_blurBroken || _width <= 0 || _height <= 0) return null;
        try
        {
            if (_toolGrab == null || _toolGrabW != _width || _toolGrabH != _height)
            {
                _toolGrab?.Dispose();
                var props = new BitmapProperties1(
                    new PixelFormat(Format.B8G8R8A8_UNorm, DcAlphaMode.Premultiplied), 96f, 96f, BitmapOptions.None);
                _toolGrab = _d2d.CreateBitmap(new SizeI(_width, _height), IntPtr.Zero, 0, props);
                _toolGrabW = _width; _toolGrabH = _height;
            }
            _toolGrab.CopyFromRenderTarget(new System.Drawing.Point(0, 0), _d2d,
                new System.Drawing.Rectangle(0, 0, _width, _height));
            _blur ??= new Vortice.Direct2D1.Effects.GaussianBlur(_d2d);
            _blur.SetInput(0, _toolGrab, true);
            _blur.StandardDeviation = 16f;
            return _blur.Output;
        }
        catch (Exception ex)
        {
            Core.Log.Ex("ToolbarBlur", ex);
            _blurBroken = true;
            return null;
        }
    }

    private void DrawButton(System.Drawing.RectangleF rect, float lift, bool selected, float opacity,
        ID2D1Image? blurred, Action<float, float, float> icon)
    {
        float grow = 4f * lift;
        var r = new Rect(rect.X - grow, rect.Y - grow, rect.Width + 2f * grow, rect.Height + 2f * grow);
        var rr = new RoundedRectangle { Rect = r, RadiusX = 12f, RadiusY = 12f };

        if (blurred != null)
        {
            ID2D1RoundedRectangleGeometry geo = GetRoundGeo(r, 12f, 12f);
            _d2d.PushLayer(new LayerParameters1
            {
                ContentBounds = r,
                GeometricMask = geo,
                Opacity = 1f,
                MaskAntialiasMode = AntialiasMode.PerPrimitive,
                MaskTransform = Matrix3x2.CreateTranslation(r.X, r.Y),
                LayerOptions = LayerOptions1.None,
            }, null!);
            _d2d.DrawImage(blurred);
            _d2d.PopLayer();
        }

        _dyn.Color = new Color4(0.06f, 0.07f, 0.10f, 0.34f * opacity);
        _d2d.FillRoundedRectangle(rr, _dyn);
        _noteEdge.Opacity = opacity; _d2d.DrawRoundedRectangle(rr, _noteEdge, 1.2f); _noteEdge.Opacity = 1f;
        if (selected)
        {
            _borderSel.Opacity = opacity; _d2d.DrawRoundedRectangle(rr, _borderSel, 2.2f); _borderSel.Opacity = 1f;
        }
        icon((float)(r.X + r.Width * 0.5f), (float)(r.Y + r.Height * 0.5f), (float)(r.Width * 0.5f));
    }

    private void DrawToolIcon(int i, float cx, float cy, float r, DrawState d)
    {
        float u = r * 0.54f;
        float lw = MathF.Max(2.3f, r * 0.16f);
        int ink = 0xF2F6FB;
        _dyn.Color = Theme.ToColor4(ink, 1f);

        switch (i)
        {
            case -1:
            case 0:
                {
                    var tip = new Vector2(cx - u, cy + u);
                    var nape = new Vector2(cx + u * 0.45f, cy - u * 0.45f);
                    var cap = new Vector2(cx + u, cy - u);
                    _d2d.DrawLine(new Vector2(tip.X + lw * 0.6f, tip.Y - lw * 0.6f), nape, _dyn, lw * 1.25f, _roundStroke);
                    _dyn.Color = Theme.ToColor4(0xFF6B6B, 1f);
                    _d2d.DrawLine(nape, cap, _dyn, lw * 1.25f, _roundStroke);
                    _dyn.Color = Theme.ToColor4(0xFFC857, 1f);
                    _d2d.FillEllipse(new Ellipse(tip, lw * 1.05f, lw * 1.05f), _dyn);
                    break;
                }
            case 1:
                {
                    var a = new Vector2(cx - u, cy + u);
                    var b = new Vector2(cx + u, cy - u);
                    _d2d.DrawLine(a, b, _dyn, lw, _roundStroke);
                    _d2d.FillEllipse(new Ellipse(a, lw * 0.9f, lw * 0.9f), _dyn);
                    _d2d.FillEllipse(new Ellipse(b, lw * 0.9f, lw * 0.9f), _dyn);
                    break;
                }
            case 2:
                _d2d.DrawRoundedRectangle(new RoundedRectangle { Rect = new Rect(cx - u, cy - u * 0.76f, u * 2f, u * 1.52f), RadiusX = 4f, RadiusY = 4f }, _dyn, lw);
                break;
            case 3:
                _d2d.DrawEllipse(new Ellipse(new Vector2(cx, cy), u, u * 0.82f), _dyn, lw);
                break;
            case 4:
                {
                    var p1 = new Vector2(cx - u * 0.95f, cy - u * 0.35f);
                    var p2 = new Vector2(cx + u * 0.95f, cy - u * 0.6f);
                    var p3 = new Vector2(cx + u * 0.6f, cy + u);
                    var p4 = new Vector2(cx - u * 0.55f, cy + u * 0.85f);
                    _d2d.DrawLine(p1, p2, _dyn, lw, _roundStroke);
                    _d2d.DrawLine(p2, p3, _dyn, lw, _roundStroke);
                    _d2d.DrawLine(p3, p4, _dyn, lw, _roundStroke);
                    _d2d.DrawLine(p4, p1, _dyn, lw, _roundStroke);

                    _d2d.DrawLine(new Vector2(cx - u * 0.3f, cy - u * 0.5f), new Vector2(cx, cy - u * 1.1f), _dyn, lw * 0.8f, _roundStroke);
                    _d2d.DrawLine(new Vector2(cx, cy - u * 1.1f), new Vector2(cx + u * 0.4f, cy - u * 0.55f), _dyn, lw * 0.8f, _roundStroke);

                    SetDyn(d.Color, 1f);
                    _d2d.FillEllipse(new Ellipse(new Vector2(cx + u * 0.95f, cy + u * 0.35f), lw, lw * 1.35f), _dyn);
                    break;
                }
            case 5:
                {
                    var topF = new[]
                    {
                    new Vector2(cx - u * 0.7f, cy - u * 0.1f),
                    new Vector2(cx + u * 0.4f, cy - u * 0.7f),
                    new Vector2(cx + u, cy - u * 0.25f),
                    new Vector2(cx - u * 0.1f, cy + u * 0.35f),
                };
                    FillQuad(topF, Theme.ToColor4(ink, 1f));
                    var body = new[]
                    {
                    new Vector2(cx - u * 0.7f, cy - u * 0.1f),
                    new Vector2(cx - u * 0.1f, cy + u * 0.35f),
                    new Vector2(cx - u * 0.1f, cy + u),
                    new Vector2(cx - u * 0.7f, cy + u * 0.55f),
                };
                    FillQuad(body, Theme.ToColor4(0xFF8FA3, 1f));
                    var body2 = new[]
                    {
                    new Vector2(cx - u * 0.1f, cy + u * 0.35f),
                    new Vector2(cx + u, cy - u * 0.25f),
                    new Vector2(cx + u, cy + u * 0.4f),
                    new Vector2(cx - u * 0.1f, cy + u),
                };
                    FillQuad(body2, Theme.ToColor4(0xE0708A, 1f));
                    break;
                }
            case 6:
                {
                    var sq = new Rect(cx - u, cy - u, u * 2f, u * 2f);
                    SetDyn(d.Color, 1f);
                    _d2d.FillRoundedRectangle(new RoundedRectangle { Rect = sq, RadiusX = 6f, RadiusY = 6f }, _dyn);
                    _dyn.Color = Theme.ToColor4(0xFFFFFF, 0.6f);
                    _d2d.DrawRoundedRectangle(new RoundedRectangle { Rect = sq, RadiusX = 6f, RadiusY = 6f }, _dyn, 1.5f);
                    break;
                }
            case 7:
                {
                    _dyn.Color = Theme.ToColor4(ink, 1f);
                    _d2d.FillEllipse(new Ellipse(new Vector2(cx - u * 0.6f, cy + u * 0.2f), u * 0.18f, u * 0.18f), _dyn);
                    _d2d.FillEllipse(new Ellipse(new Vector2(cx, cy), u * 0.32f, u * 0.32f), _dyn);
                    _d2d.FillEllipse(new Ellipse(new Vector2(cx + u * 0.62f, cy - u * 0.25f), u * 0.5f, u * 0.5f), _dyn);
                    break;
                }
        }
    }

    private void FillQuad(Vector2[] q, Color4 color)
    {
        using var geo = _d2dFactory.CreatePathGeometry();
        using var sink = geo.Open();
        sink.BeginFigure(q[0], FigureBegin.Filled);
        sink.AddLines(new[] { q[1], q[2], q[3] });
        sink.EndFigure(FigureEnd.Closed);
        sink.Close();
        _dyn.Color = color;
        _d2d.FillGeometry(geo, _dyn);
    }

    private void DrawPinChrome(Camera cam, IReadOnlyList<Pin> pins, int hoverIndex, bool hoverClose, float opacity)
    {
        if (opacity <= 0.01f || hoverIndex < 0 || hoverIndex >= pins.Count) return;
        var pin = pins[hoverIndex];
        Vector2 tl = cam.WorldToScreen(pin.Pos);
        Vector2 br = cam.WorldToScreen(pin.Pos + pin.SizeV);
        float sw = br.X - tl.X, sh = br.Y - tl.Y;
        if (sw < 40f || sh < 30f) return;

        var cr = CloseButtonRect(tl.X, tl.Y, sw, sh);
        var box = new RoundedRectangle { Rect = new Rect(cr.X, cr.Y, cr.Width, cr.Height), RadiusX = 4f, RadiusY = 4f };
        if (hoverClose) { _red.Opacity = opacity; _d2d.FillRoundedRectangle(box, _red); _red.Opacity = 1f; }
        else { _badgeBg.Opacity = opacity * 0.6f; _d2d.FillRoundedRectangle(box, _badgeBg); _badgeBg.Opacity = 1f; }
        float cx = cr.X + cr.Width * 0.5f, cy = cr.Y + cr.Height * 0.5f, d = 4f;
        _text.Opacity = opacity;
        _d2d.DrawLine(new Vector2(cx - d, cy - d), new Vector2(cx + d, cy + d), _text, 1.7f, _roundStroke);
        _d2d.DrawLine(new Vector2(cx - d, cy + d), new Vector2(cx + d, cy - d), _text, 1.7f, _roundStroke);
        _text.Opacity = 1f;
    }

    private void DrawSnapTarget(WindowItem it, float zoom, float opacity)
    {
        var rect = new Rect(it.WorldPos.X, it.WorldPos.Y, it.WorldSize.X, it.WorldSize.Y);
        float r = _theme.CornerRadius;
        var rr = new RoundedRectangle { Rect = rect, RadiusX = r, RadiusY = r };

        _glow.Opacity = opacity * 0.6f;
        _d2d.FillRoundedRectangle(rr, _glow);
        _borderSel.Opacity = opacity;
        _d2d.DrawRoundedRectangle(rr, _borderSel, 3.5f / MathF.Max(zoom, 0.001f));

        float midX = it.WorldPos.X + it.WorldSize.X * 0.5f;
        _d2d.DrawLine(new Vector2(midX, it.WorldPos.Y + 4f), new Vector2(midX, it.WorldPos.Y + it.WorldSize.Y - 4f),
            _borderSel, 2f / MathF.Max(zoom, 0.001f));

        _glow.Opacity = 1f;
        _borderSel.Opacity = 1f;
    }

    private void DrawWorkspaceLinks(IReadOnlyList<Workspace> workspaces, IReadOnlyList<WindowItem> items,
        IReadOnlyList<GhostTile>? ghosts, float opacity, float zoom)
    {
        if (opacity <= 0.01f) return;
        var center = new Dictionary<string, Vector2>(StringComparer.Ordinal);
        foreach (var it in items)
            if (!it.IsOtherDesktop) center[it.AppKey] = it.WorldCenter;
        if (ghosts != null) foreach (var g in ghosts) center[g.AppKey] = g.Center;
        float w = 3.5f / MathF.Max(zoom, 0.01f);
        foreach (var ws in workspaces)
        {
            SetDyn(ws.Tint, 0.65f * opacity);
            foreach (var l in ws.Links)
                if (center.TryGetValue(l.A, out var a) && center.TryGetValue(l.B, out var b))
                {
                    _d2d.DrawLine(a, b, _dyn, w, _roundStroke);
                    _d2d.FillEllipse(new Ellipse(a, w * 1.3f, w * 1.3f), _dyn);
                    _d2d.FillEllipse(new Ellipse(b, w * 1.3f, w * 1.3f), _dyn);
                }
        }
    }

    private void DrawGhosts(IReadOnlyList<GhostTile> ghosts, float zoom, float opacity)
    {
        if (opacity <= 0.01f) return;
        float bw = 2.5f / MathF.Max(zoom, 0.01f);
        foreach (var g in ghosts)
        {
            var rect = new Rect(g.Pos.X, g.Pos.Y, g.Size.X, g.Size.Y);
            float r = _theme.CornerRadius;
            var rr = new RoundedRectangle { Rect = rect, RadiusX = r, RadiusY = r };
            SetDyn(Theme.Rgb(16, 18, 23), 0.62f * opacity);
            _d2d.FillRoundedRectangle(rr, _dyn);
            SetDyn(g.Tint, 0.7f * opacity);
            _d2d.DrawRoundedRectangle(rr, _dyn, bw);

            _text.Opacity = 0.85f * opacity;
            var titleRect = new Rect(rect.X + 12f, rect.Y + g.Size.Y * 0.5f - 26f, rect.Right - 12f, rect.Y + g.Size.Y * 0.5f);
            _d2d.DrawText(g.Title, _titleFormat, titleRect, _text, DrawTextOptions.Clip);
            _textDim.Opacity = 0.8f * opacity;
            var hintRect = new Rect(rect.X + 12f, rect.Y + g.Size.Y * 0.5f + 2f, rect.Right - 12f, rect.Y + g.Size.Y * 0.5f + 26f);
            _d2d.DrawText("closed — click to reopen", _hintFormat, hintRect, _textDim, DrawTextOptions.Clip);
        }
    }

    private readonly List<(string id, System.Drawing.RectangleF rect)> _wsLabelRects = new();
    public IReadOnlyList<(string id, System.Drawing.RectangleF rect)> WorkspaceLabelRects => _wsLabelRects;

    // Label layouts are keyed by role (format + fixed 12.5px size) and text; a changed string
    // naturally misses into a fresh layout, and the cache is cleared when it reaches the cap.
    private (IDWriteTextLayout layout, float width, float height) GetLabelLayout(string role, string text)
    {
        string key = role + "\u0001" + text;
        if (_labelLayouts.TryGetValue(key, out var entry)) return entry;
        if (_labelLayouts.Count >= MaxLabelLayouts)
        {
            foreach (var e in _labelLayouts.Values) e.layout.Dispose();
            _labelLayouts.Clear();
        }
        IDWriteTextLayout layout = _dwrite.CreateTextLayout(text, _titleFormat, 4000f, 200f);
        var mt = layout.Metrics;
        entry = (layout, mt.Width, mt.Height);
        _labelLayouts[key] = entry;
        return entry;
    }

    // DrawText(text, _titleFormat, pill) centred the glyphs in the pill; the cached layout is a
    // fixed 4000x200 box, so place its centre on the pill centre for the same result.
    private void DrawLabelLayout(IDWriteTextLayout layout, Rect pill, ID2D1Brush brush)
    {
        _d2d.DrawTextLayout(
            new Vector2(pill.X + pill.Width * 0.5f - 2000f, pill.Y + pill.Height * 0.5f - 100f),
            layout, brush, DrawTextOptions.None);
    }

    private void DrawWorkspaceLabels(Camera cam, IReadOnlyList<Workspace> workspaces,
        IReadOnlyList<WindowItem> items, IReadOnlyList<GhostTile>? ghosts, float opacity)
    {
        _wsLabelRects.Clear();
        if (opacity <= 0.01f) return;
        var map = new Dictionary<string, (float cx, float top)>(StringComparer.Ordinal);
        foreach (var it in items)
            if (!it.IsOtherDesktop) map[it.AppKey] = (it.WorldCenter.X, it.WorldPos.Y);
        if (ghosts != null) foreach (var g in ghosts) map[g.AppKey] = (g.Center.X, g.Pos.Y);

        foreach (var ws in workspaces)
        {
            float sumX = 0f, minTop = float.MaxValue; int n = 0;
            foreach (var m in ws.Members)
                if (map.TryGetValue(m, out var pt))
                {
                    sumX += pt.cx; n++;
                    if (pt.top < minTop) minTop = pt.top;
                }
            if (n == 0) continue;

            Vector2 sp = cam.WorldToScreen(new Vector2(sumX / n, minTop));
            var (layout, tw, th) = GetLabelLayout("ws", ws.Name);
            float padX = 13f, padY = 5f;
            float w = tw + padX * 2f, h = th + padY * 2f;
            var pill = new Rect(sp.X - w * 0.5f, sp.Y - h - 10f, w, h);
            _wsLabelRects.Add((ws.Id, new System.Drawing.RectangleF(pill.X, pill.Y, pill.Width, pill.Height)));

            var rr = new RoundedRectangle { Rect = pill, RadiusX = h * 0.5f, RadiusY = h * 0.5f };
            SetDyn(ws.Tint, 0.96f * opacity);
            _d2d.FillRoundedRectangle(rr, _dyn);

            int rr8 = (ws.Tint >> 16) & 0xFF, gg = (ws.Tint >> 8) & 0xFF, bb = ws.Tint & 0xFF;
            float lum = (0.299f * rr8 + 0.587f * gg + 0.114f * bb) / 255f;
            SetDyn(lum > 0.62f ? Theme.Rgb(18, 20, 24) : Theme.Rgb(240, 243, 248), opacity);
            DrawLabelLayout(layout, pill, _dyn);
        }
    }

    private void DrawDesktopLabels(Camera cam, IReadOnlyList<WindowItem> items, float opacity)
    {
        if (opacity <= 0.01f) return;
        var groups = new Dictionary<string, (string label, float minX, float minY)>(StringComparer.Ordinal);
        foreach (var it in items)
        {
            if (string.IsNullOrEmpty(it.DesktopLabel)) continue;
            string key = it.DesktopId?.ToString("N") ?? it.DesktopLabel!;
            if (groups.TryGetValue(key, out var g))
                groups[key] = (g.label, MathF.Min(g.minX, it.WorldPos.X), MathF.Min(g.minY, it.WorldPos.Y));
            else
                groups[key] = (it.DesktopLabel!, it.WorldPos.X, it.WorldPos.Y);
        }

        foreach (var g in groups.Values)
        {
            Vector2 sp = cam.WorldToScreen(new Vector2(g.minX, g.minY));
            var (layout, tw, th) = GetLabelLayout("desktop", g.label);
            float padX = 12f, padY = 5f;
            float w = tw + padX * 2f, h = th + padY * 2f;
            var pill = new Rect(sp.X, sp.Y - h - 12f, w, h);
            var rr = new RoundedRectangle { Rect = pill, RadiusX = h * 0.5f, RadiusY = h * 0.5f };
            SetDyn(Theme.Rgb(18, 20, 26), 0.92f * opacity);
            _d2d.FillRoundedRectangle(rr, _dyn);
            SetDyn(Theme.Rgb(160, 170, 190), 0.9f * opacity);
            _d2d.DrawRoundedRectangle(rr, _dyn, 1.4f);
            _text.Opacity = opacity;
            DrawLabelLayout(layout, pill, _text);
            _text.Opacity = 1f;
        }
    }

    // Rounded-rect clip geometries are built at the origin and translated with the layer's
    // MaskTransform, so identical tile sizes reuse one COM geometry across frames.
    private ID2D1RoundedRectangleGeometry GetRoundGeo(Rect rect, float rx, float ry)
    {
        var key = (rect.Width, rect.Height, rx, ry);
        if (_roundGeos.TryGetValue(key, out var cached)) return cached;
        if (_roundGeos.Count >= MaxRoundGeos)
        {
            foreach (var g in _roundGeos.Values) g.Dispose();
            _roundGeos.Clear();
        }
        var geo = _d2dFactory.CreateRoundedRectangleGeometry(new RoundedRectangle
        {
            Rect = new Rect(0f, 0f, rect.Width, rect.Height),
            RadiusX = rx,
            RadiusY = ry,
        });
        _roundGeos[key] = geo;
        return geo;
    }

    private static bool AspectClose(ID2D1Bitmap bmp, Rect rect)
    {
        var size = bmp.Size;
        if (size.Width < 1 || size.Height < 1) return false;
        float ta = rect.Width / MathF.Max(1f, rect.Height);
        float ba = size.Width / MathF.Max(1f, size.Height);
        float ratio = ba / MathF.Max(0.001f, ta);
        return ratio > 0.75f && ratio < 1.34f;
    }

    private ID2D1BitmapBrush GetBitmapBrush(ID2D1Bitmap bmp)
    {
        if (_bitmapBrushes.TryGetValue(bmp, out var cached)) return cached;
        if (_bitmapBrushes.Count >= 128)
        {
            foreach (var b in _bitmapBrushes.Values) SafeDispose(b);
            _bitmapBrushes.Clear();
        }
        var props = new BitmapBrushProperties1(ExtendMode.Clamp, ExtendMode.Clamp, Vortice.Direct2D1.InterpolationMode.Linear);
        ID2D1BitmapBrush created = _d2d.CreateBitmapBrush(bmp, props, null);
        _bitmapBrushes[bmp] = created;
        return created;
    }

    private void DrawTileBitmap(ID2D1Bitmap bmp, Rect rect, RoundedRectangle rounded, float alpha)
    {
        var size = bmp.Size;
        float ta = rect.Width / MathF.Max(1f, rect.Height);
        float ba = size.Width / MathF.Max(1f, size.Height);
        Rect src;
        if (ba > ta) { float w = size.Height * ta; src = new Rect((size.Width - w) * 0.5f, 0f, w, size.Height); }
        else { float h = size.Width / ta; src = new Rect(0f, (size.Height - h) * 0.5f, size.Width, h); }

        if (rounded.RadiusX <= 0.5f)
        {
            _d2d.PushAxisAlignedClip(rect, AntialiasMode.PerPrimitive);
            ((ID2D1RenderTarget)_d2d).DrawBitmap(bmp, rect, alpha, BitmapInterpolationMode.Linear, src);
            _d2d.PopAxisAlignedClip();
            return;
        }

        // Fill the rounded-rect geometry with a bitmap brush instead of PushLayer/GeometricMask:
        // a layer allocates a full-size intermediate surface per tile every frame; the brush
        // samples the captured texture directly and keeps the same rounded corners.
        Matrix3x2 oldTransform = _d2d.Transform;
        try
        {
            _d2d.Transform = Matrix3x2.CreateTranslation(rect.X, rect.Y) * oldTransform;
            ID2D1BitmapBrush brush = GetBitmapBrush(bmp);
            float sx = rect.Width / MathF.Max(1f, src.Width);
            float sy = rect.Height / MathF.Max(1f, src.Height);
            brush.Transform = Matrix3x2.CreateTranslation(-src.X, -src.Y) *
                Matrix3x2.CreateScale(sx, sy);
            brush.Opacity = alpha;
            ID2D1RoundedRectangleGeometry geo = GetRoundGeo(rect, rounded.RadiusX, rounded.RadiusY);
            _d2d.FillGeometry(geo, brush);
            brush.Opacity = 1f;
        }
        finally
        {
            _d2d.Transform = oldTransform;
        }
    }

    private void DrawTile(WindowItem it, bool highlight, float zoom, ID2D1Bitmap? content,
        float opacity, float contentFade, float lift = 1f, float highlightFade = 1f, float cornerScale = 1f,
        int tintRgb = -1, float tintAlpha = 0f)
    {
        if (opacity <= 0.003f) return;

        _shadow.Opacity = opacity;
        _placeholder.Opacity = opacity;
        _border.Opacity = opacity;
        _borderSel.Opacity = opacity;
        _glow.Opacity = opacity;

        float gx = it.WorldSize.X * (lift - 1f) * 0.5f;
        float gy = it.WorldSize.Y * (lift - 1f) * 0.5f;
        var rect = new Rect(it.WorldPos.X - gx, it.WorldPos.Y - gy, it.WorldSize.X * lift, it.WorldSize.Y * lift);

        float r = _theme.CornerRadius * cornerScale;

        if (_theme.WindowShadows)
        {
            float sh = 14f;
            var shadowRect = new RoundedRectangle
            {
                Rect = new Rect(rect.X - sh * 0.3f, rect.Y + sh * 0.4f, rect.Width + sh * 0.6f, rect.Height + sh * 0.6f),
                RadiusX = r + 6f,
                RadiusY = r + 6f,
            };
            _d2d.FillRoundedRectangle(shadowRect, _shadow);
        }

        var rounded = new RoundedRectangle { Rect = rect, RadiusX = r, RadiusY = r };

        _d2d.FillRoundedRectangle(rounded, _placeholder);

        // DWM thumbnails draw the live preview on top of our content: skip snapshot/live bitmap
        // draws underneath them (saves a textured rounded-rect fill per tile per frame).
        bool thumbnailed = UseDwmThumbnails && _thumbnailed.Contains(it.Hwnd);
        var snap = thumbnailed ? null : SnapshotProvider?.Invoke(it);
        bool liveReady = !thumbnailed && content != null && AspectClose(content, rect);
        bool useLive = !thumbnailed && content != null && (liveReady || snap == null);

        if (!thumbnailed && snap != null && (!useLive || contentFade < 0.999f))
            DrawTileBitmap(snap, rect, rounded, opacity);

        if (!thumbnailed && useLive && contentFade > 0.003f)
            DrawTileBitmap(content!, rect, rounded, opacity * contentFade);

        // Cloaked windows on other virtual desktops cannot be captured live. When no saved
        // snapshot exists for them, show a large centered app icon instead of an empty tile.
        if (!thumbnailed && snap == null && !useLive && it.IsOtherDesktop)
        {
            ID2D1Bitmap? icon = IconProvider?.Invoke(it);
            if (icon != null)
            {
                float target = MathF.Min(88f, MathF.Min(rect.Width, rect.Height) * 0.34f);
                var irect = new Rect(rect.X + (rect.Width - target) * 0.5f,
                    rect.Y + (rect.Height - target) * 0.5f, target, target);
                var isize = icon.Size;
                ((ID2D1RenderTarget)_d2d).DrawBitmap(icon, irect, opacity * 0.92f,
                    BitmapInterpolationMode.Linear, new Rect(0f, 0f, isize.Width, isize.Height));
            }
        }

        if (tintRgb >= 0 && tintAlpha > 0.001f)
        {
            SetDyn(tintRgb, tintAlpha * opacity);
            _d2d.FillRoundedRectangle(rounded, _dyn);
        }

        if (highlight && _theme.GlowIntensity > 0 && highlightFade > 0.001f)
        {

            float z = MathF.Max(zoom, 0.001f);
            float step = 6f / z;
            float maxA = opacity * (_theme.GlowIntensity / 100f) * 0.6f * highlightFade;
            for (int k = 0; k < 5; k++)
            {
                float c = (k + 0.5f) * step;
                var gr = new RoundedRectangle
                {
                    Rect = new Rect(rect.X - c, rect.Y - c, rect.Width + 2f * c, rect.Height + 2f * c),
                    RadiusX = r + c,
                    RadiusY = r + c,
                };
                _borderSel.Opacity = maxA * (1f - k / 5f);
                _d2d.DrawRoundedRectangle(gr, _borderSel, step);
            }
            _borderSel.Opacity = opacity;
        }

        if ((highlight || _theme.ShowTileOutline) && highlightFade > 0.001f)
        {
            float baseW = Math.Clamp(_theme.BorderThickness, 4, 40) / 10f;
            float bw = (highlight ? baseW * 2f : baseW) / MathF.Max(zoom, 0.001f);
            var brush = highlight ? _borderSel : _border;

            brush.Opacity = opacity * highlightFade;
            _d2d.DrawRoundedRectangle(rounded, brush, bw);
        }

        _shadow.Opacity = 1f;
        _placeholder.Opacity = 1f;
        _border.Opacity = 1f;
        _borderSel.Opacity = 1f;
        _glow.Opacity = 1f;
    }

    private void DrawAlignmentGuides(Camera cam, float opacity)
    {
        if (opacity <= 0.01f || (!AlignmentGuideX.HasValue && !AlignmentGuideY.HasValue)) return;
        SetDyn(Theme.Rgb(255, 196, 84), 0.9f * opacity);
        if (AlignmentGuideX.HasValue)
        {
            float sx = cam.WorldToScreen(new Vector2(AlignmentGuideX.Value, 0f)).X;
            _d2d.DrawLine(new Vector2(sx, 0f), new Vector2(sx, _height), _dyn, 1.2f);
        }
        if (AlignmentGuideY.HasValue)
        {
            float sy = cam.WorldToScreen(new Vector2(0f, AlignmentGuideY.Value)).Y;
            _d2d.DrawLine(new Vector2(0f, sy), new Vector2(_width, sy), _dyn, 1.2f);
        }
    }

    private void DrawBatterySaverIndicator(float opacity)
    {
        if (!BatterySaverActive || opacity <= 0.01f) return;
        const string text = "Battery saver Active";
        var (layout, tw, th) = GetLabelLayout("battery", text);
        float padX = 10f, padY = 4f;
        float w = tw + padX * 2f, h = th + padY * 2f;
        var pill = new Rect(22f, _safeTop + 8f, w, h);
        var rr = new RoundedRectangle { Rect = pill, RadiusX = h * 0.5f, RadiusY = h * 0.5f };
        SetDyn(Theme.Rgb(26, 29, 36), 0.92f * opacity);
        _d2d.FillRoundedRectangle(rr, _dyn);
        SetDyn(Theme.Rgb(255, 196, 84), 0.95f * opacity);
        _d2d.DrawRoundedRectangle(rr, _dyn, 1.2f);
        _text.Opacity = opacity;
        DrawLabelLayout(layout, pill, _text);
        _text.Opacity = 1f;
    }

    private void DrawOverlayText(IReadOnlyList<WindowItem> items, int selectedIndex, float opacity)
    {
        if (opacity <= 0.003f) return;
        _text.Opacity = opacity;
        _textDim.Opacity = opacity;

        if (items.Count == 0)
        {
            float midY = _safeTop + (_height - _safeTop - _safeBottom) * 0.5f - 16f;
            _d2d.DrawText("No windows found", _captionFormat,
                new Rect(0, midY, _width, 32f), _textDim, DrawTextOptions.Clip);
        }
        else
        {
            if (_theme.ShowTitles && selectedIndex >= 0 && selectedIndex < items.Count)
            {
                string caption = items[selectedIndex].Title;
                if (items[selectedIndex].StackCount > 1)
                    caption += $"  ·  {items[selectedIndex].StackCount} windows";
                _d2d.DrawText(caption, _captionFormat,
                    new Rect(0, _safeTop + 22f, _width, 30f), _text, DrawTextOptions.Clip);
            }

            if (_theme.ShowHints)
                _d2d.DrawText("drag tile to arrange · Ctrl+drag snaps · Ctrl+Z undo · drag canvas / 2-finger scroll pan · pinch or Ctrl+wheel zoom · 4-finger swipe focus · click/Enter switch · Esc",
                    _hintFormat, new Rect(0, _height - _safeBottom - 34f, _width, 24f), _textDim, DrawTextOptions.Clip);        }

        _text.Opacity = 1f;
        _textDim.Opacity = 1f;
    }

    public void Dispose()
    {
        _deviceLost = true;
        OnDeviceLost = null;
        OnDeviceRecovered = null;
        ReleaseDeviceResources();
    }
}
