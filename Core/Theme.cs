using Vortice.Mathematics;

namespace LaptopedWM.Core;

internal sealed class KeyChord
{
    public int Mods { get; set; }
    public int Key { get; set; }
}

internal sealed class Theme
{
    public int Background { get; set; } = Rgb(17, 18, 22);
    public int Accent { get; set; } = Rgb(102, 199, 255);
    public int Dot { get; set; } = Rgb(77, 84, 102);
    public int Border { get; set; } = Rgb(72, 77, 92);
    public bool ShowDots { get; set; } = true;
    public bool ShowHints { get; set; } = true;
    public bool ShowTitles { get; set; } = true;
    public bool ShowTileOutline { get; set; } = true;
    public bool WindowShadows { get; set; } = true;
    public bool ShowPaintButton { get; set; } = false;
    public bool RememberZoom { get; set; } = false;
    public bool DragToTile { get; set; } = false;
    public bool WidgetsEnabled { get; set; } = false;
    public int GlowIntensity { get; set; } = 12;

    public int CornerRadius { get; set; } = 8;
    public int TileGap { get; set; } = 56;
    public int HoverLift { get; set; } = 30;
    public int AnimSpeed { get; set; } = 100;
    public int SettleSpeed { get; set; } = 100;
    public int BorderThickness { get; set; } = 12;
    public int DotSize { get; set; } = 15;
    public int DotSpacing { get; set; } = 80;

    public int SummonMods { get; set; } = 1;
    public int SummonKey { get; set; } = 0x09;
    public int CommitKey { get; set; } = 0x0D;
    public int CancelKey { get; set; } = 0x1B;
    public int MoveUpKey { get; set; } = 0x26;
    public int MoveDownKey { get; set; } = 0x28;
    public int MoveLeftKey { get; set; } = 0x25;
    public int MoveRightKey { get; set; } = 0x27;

    // Configurable in-canvas shortcuts (AltTabHook captures the chord). Mods use the same bit
    // layout as AltTabHook.ModAlt/ModCtrl/ModShift/ModWin.
    public Dictionary<string, KeyChord> Shortcuts { get; set; } = DefaultShortcuts();

    // Laptop / precision-touchpad behavior.
    public bool TrackpadEnabled { get; set; } = true;
    public int TrackpadPanSpeed { get; set; } = 100;
    public int TrackpadZoomSpeed { get; set; } = 100;
    public bool TrackpadMomentum { get; set; } = true;
    public bool WheelZooms { get; set; } = false;
    public bool EdgePan { get; set; } = true;
    public bool AdaptivePan { get; set; } = true;
    public int AdaptivePanMs { get; set; } = 260;
    public bool TakeOverSystemTouchpadGestures { get; set; } = true;
    // First-run consent before rewriting Windows' own touchpad gesture settings:
    // 0 = not asked yet, 1 = accepted, 2 = declined.
    public int TouchpadTakeoverConsent { get; set; } = 0;
    public bool GestureThreeFingerSwipes { get; set; } = true;
    public bool GestureFourFingerSwipes { get; set; } = true;
    public bool GestureFourFingerPinch { get; set; } = true;
    public bool GestureFourFingerTap { get; set; } = true;
    public bool GestureThreeFingerTap { get; set; } = true;
    public bool GestureThreeFingerPinch { get; set; } = true;

    // Preview downscaling: when more than PreviewDownscaleThreshold windows are open, captured
    // preview textures are scaled down to save GPU memory and bandwidth.
    public bool DownscalePreviews { get; set; } = true;
    public int PreviewDownscaleThreshold { get; set; } = 8;
    public int PreviewDownscalePercent { get; set; } = 50;
    public bool BatterySaver { get; set; } = false;
    public bool BatterySaverAuto { get; set; } = true;

    // Fullscreen capture pause: when the overlay opens over a monitor-covering app (fullscreen
    // game/video), live captures are paused for that overlay session. These apps keep live
    // previews at 60 fps and full resolution instead, and never trigger the pause themselves.
    public bool PauseFullscreenCaptures { get; set; } = true;
    public List<string> FullRatePreviewApps { get; set; } = new();

    public bool IsFullRateApp(string? processName)
    {
        if (string.IsNullOrEmpty(processName) || FullRatePreviewApps == null) return false;
        foreach (var app in FullRatePreviewApps)
            if (string.Equals(app, processName, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>True when the user accepted the first-run touchpad takeover consent.</summary>
    public bool HasTouchpadTakeoverConsent => TouchpadTakeoverConsent == 1;

    /// <summary>Normalizes process names from theme.json (".exe" suffixes, paths, duplicates).</summary>
    public void NormalizeFullRateApps()
    {
        FullRatePreviewApps ??= new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleaned = new List<string>();
        foreach (var raw in FullRatePreviewApps)
        {
            string name = WindowScanner.NormalizeProcessName(raw).ToLowerInvariant();
            if (name != "?" && seen.Add(name)) cleaned.Add(name);
        }
        FullRatePreviewApps = cleaned;
    }

    public bool UseWallpaper { get; set; } = false;
    // Infinite-canvas shader background: CanvasShaders.FollowShell mirrors LaptopedUI's active
    // shader wallpaper; "rose-quartz"/"midnight-violet" pin one; "" keeps the normal background.
    public string CanvasShader { get; set; } = CanvasShaders.Default;
    public bool ShowDesktopIcons { get; set; } = false;
    public int BlurAmount { get; set; } = 8;
    public int TintColor { get; set; } = 0;
    public int TintStrength { get; set; } = 35;

    public static int Rgb(int r, int g, int b) => (r << 16) | (g << 8) | b;

    public static Dictionary<string, KeyChord> DefaultShortcuts()
    {
        static KeyChord C(int mods, int key) => new() { Mods = mods, Key = key };
        return new Dictionary<string, KeyChord>(StringComparer.Ordinal)
        {
            ["overview"] = C(0, 0x57),            // W
            ["home"] = C(0, 0x48),                // H (Home is a legacy alias while unchanged)
            ["focus_fill"] = C(0, 0x46),          // F (M is a legacy alias while unchanged)
            ["center"] = C(0, 0x43),              // C
            ["zoom_in"] = C(0, 0xBB),             // =
            ["zoom_out"] = C(0, 0xBD),            // -
            ["zoom_reset"] = C(0, 0x30),          // 0
            ["rearrange"] = C(0, 0x52),           // R
            ["screenshot"] = C(0, 0x7B),          // F12
            ["bookmark_jump_1"] = C(0, 0x31),     // 1
            ["bookmark_jump_2"] = C(0, 0x32),     // 2
            ["bookmark_jump_3"] = C(0, 0x33),     // 3
            ["bookmark_jump_4"] = C(0, 0x34),     // 4
            ["bookmark_save_1"] = C(4, 0x31),     // Shift+1
            ["bookmark_save_2"] = C(4, 0x32),     // Shift+2
            ["bookmark_save_3"] = C(4, 0x33),     // Shift+3
            ["bookmark_save_4"] = C(4, 0x34),     // Shift+4
        };
    }

    public KeyChord GetShortcut(string id)
    {
        if (Shortcuts != null && Shortcuts.TryGetValue(id, out var chord) && chord != null && chord.Key != 0)
            return chord;
        return DefaultShortcuts()[id];
    }

    public void SetShortcut(string id, int mods, int key)
    {
        Shortcuts ??= DefaultShortcuts();
        Shortcuts[id] = new KeyChord { Mods = mods, Key = key };
    }

    public void ResetShortcuts() => Shortcuts = DefaultShortcuts();

    /// <summary>Adds defaults for any shortcut missing from older or hand-edited theme.json files.</summary>
    public void EnsureShortcuts()
    {
        var defaults = DefaultShortcuts();
        Shortcuts ??= new Dictionary<string, KeyChord>(StringComparer.Ordinal);
        foreach (var (id, chord) in defaults)
            if (!Shortcuts.TryGetValue(id, out var cur) || cur == null || cur.Key == 0)
                Shortcuts[id] = chord;
    }

    public static Color4 ToColor4(int rgb, float alpha = 1f)
    {
        float r = ((rgb >> 16) & 0xFF) / 255f;
        float g = ((rgb >> 8) & 0xFF) / 255f;
        float b = (rgb & 0xFF) / 255f;
        return new Color4(r, g, b, alpha);
    }

    public Theme Clone() => new()
    {
        Background = Background,
        Accent = Accent,
        Dot = Dot,
        Border = Border,
        ShowDots = ShowDots,
        ShowHints = ShowHints,
        ShowTitles = ShowTitles,
        ShowTileOutline = ShowTileOutline,
        WindowShadows = WindowShadows,
        ShowPaintButton = ShowPaintButton,
        RememberZoom = RememberZoom,
        DragToTile = DragToTile,
        WidgetsEnabled = WidgetsEnabled,
        GlowIntensity = GlowIntensity,
        CornerRadius = CornerRadius,
        TileGap = TileGap,
        HoverLift = HoverLift,
        AnimSpeed = AnimSpeed,
        SettleSpeed = SettleSpeed,
        BorderThickness = BorderThickness,
        DotSize = DotSize,
        DotSpacing = DotSpacing,
        SummonMods = SummonMods,
        SummonKey = SummonKey,
        CommitKey = CommitKey,
        CancelKey = CancelKey,
        MoveUpKey = MoveUpKey,
        MoveDownKey = MoveDownKey,
        MoveLeftKey = MoveLeftKey,
        MoveRightKey = MoveRightKey,
        Shortcuts = Shortcuts.ToDictionary(kv => kv.Key,
            kv => new KeyChord { Mods = kv.Value.Mods, Key = kv.Value.Key }),
        TrackpadEnabled = TrackpadEnabled,
        TrackpadPanSpeed = TrackpadPanSpeed,
        TrackpadZoomSpeed = TrackpadZoomSpeed,
        TrackpadMomentum = TrackpadMomentum,
        WheelZooms = WheelZooms,
        EdgePan = EdgePan,
        AdaptivePan = AdaptivePan,
        AdaptivePanMs = AdaptivePanMs,
        TakeOverSystemTouchpadGestures = TakeOverSystemTouchpadGestures,
        TouchpadTakeoverConsent = TouchpadTakeoverConsent,
        GestureThreeFingerSwipes = GestureThreeFingerSwipes,
        GestureFourFingerSwipes = GestureFourFingerSwipes,
        GestureFourFingerPinch = GestureFourFingerPinch,
        GestureFourFingerTap = GestureFourFingerTap,
        GestureThreeFingerTap = GestureThreeFingerTap,
        GestureThreeFingerPinch = GestureThreeFingerPinch,
        DownscalePreviews = DownscalePreviews,
        PreviewDownscaleThreshold = PreviewDownscaleThreshold,
        PreviewDownscalePercent = PreviewDownscalePercent,
        BatterySaver = BatterySaver,
        BatterySaverAuto = BatterySaverAuto,
        PauseFullscreenCaptures = PauseFullscreenCaptures,
        FullRatePreviewApps = new List<string>(FullRatePreviewApps ?? new List<string>()),
        UseWallpaper = UseWallpaper,
        CanvasShader = CanvasShader,
        ShowDesktopIcons = ShowDesktopIcons,
        BlurAmount = BlurAmount,
        TintColor = TintColor,
        TintStrength = TintStrength,
    };
}
