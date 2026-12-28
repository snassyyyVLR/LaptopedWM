using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using LaptopedWM.Core;
using LaptopedWM.Native;
using LaptopedWM.UI;

namespace LaptopedWM;

internal sealed class SettingsForm : Form, IMessageFilter
{
    private readonly Theme _theme;
    private readonly AltTabHook _hook;
    private int _tab;
    private Action<int, int>? _capApply;
    private Func<int, int, string?>? _capValidate;
    private bool _capRequireMod;
    private Label? _capBox;
    private string? _shortcutNote;
    public event Action? Changed;
    public event Action? RearrangeRequested;

    private const int PanelW = 348;
    private int Cw => PanelW - 40;
    private Panel _content = null!;

    private readonly System.Windows.Forms.Timer _slide = new() { Interval = 15 };
    private readonly Stopwatch _slideClock = new();
    private readonly DebouncedAction _themeSave;
    private int _targetLeft, _startLeft;

    public SettingsForm(Theme theme, AltTabHook hook)
    {
        _theme = theme;
        _hook = hook;
        _hook.HotkeyCaptured += OnHotkeyCaptured;
        _themeSave = new DebouncedAction(350, () => ThemeStore.Save(_theme));

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(22, 22, 25);
        ForeColor = ModernUI.Text;
        Font = new Font("Segoe UI", 9f);

        Screen? scr = null;
        try { scr = Screen.FromPoint(Cursor.Position) ?? Screen.PrimaryScreen; } catch { }
        Rectangle wa = scr?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        var slide = MonitorGeometry.PanelSlide(wa, PanelW);
        Size = new Size(PanelW, wa.Height);
        _targetLeft = slide.TargetLeft;
        Location = new Point(slide.StartLeft, wa.Top);

        _slide.Tick += (_, _) => SlideStep();
        Build();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ModernUI.Acrylic(Handle, 0xC0121620);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _startLeft = Left;
        _slideClock.Restart();
        _slide.Start();
        Application.AddMessageFilter(this);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Application.RemoveMessageFilter(this);
        _hook.HotkeyCaptured -= OnHotkeyCaptured;
        _hook.Capturing = false;
        _themeSave.Dispose();
        base.OnFormClosed(e);
    }

    private void OnHotkeyCaptured(int mods, int key)
    {
        if (IsDisposed) return;
        try
        {
            BeginInvoke(() =>
            {
                var apply = _capApply;
                var validate = _capValidate;
                _capApply = null;
                _capValidate = null;
                if (apply == null) return;
                if (_capRequireMod && mods == 0)
                {
                    if (_capBox != null) _capBox.Text = "Use a modifier";
                    return;
                }
                if (validate != null)
                {
                    string? error = validate(mods, key);
                    if (error != null)
                    {
                        if (_capBox != null) _capBox.Text = error;
                        return;
                    }
                }
                apply(mods, key);
                Emit();
                Build();
            });
        }
        catch { }
    }

    public bool PreFilterMessage(ref Message m)
    {
        const int WM_MOUSEWHEEL = 0x020A;
        if (m.Msg != WM_MOUSEWHEEL || !Visible || _content == null) return false;
        if (!ClientRectangle.Contains(PointToClient(Cursor.Position))) return false;
        int delta = (short)((long)m.WParam >> 16);
        int cur = -_content.AutoScrollPosition.Y;
        int max = Math.Max(0, _content.AutoScrollMinSize.Height - _content.ClientSize.Height);
        _content.AutoScrollPosition = new Point(0, Math.Clamp(cur - delta, 0, max));
        return true;
    }

    private void SlideStep()
    {
        const float dur = 0.24f;
        float t = (float)Math.Clamp(_slideClock.Elapsed.TotalSeconds / dur, 0, 1);
        float e = 1f - MathF.Pow(1f - t, 3f);
        Left = (int)(_startLeft + (_targetLeft - _startLeft) * e);
        if (t >= 1f) _slide.Stop();
    }

    private void Build()
    {
        _hook.Capturing = false;
        _capApply = null;
        _capValidate = null;
        Controls.Clear();

        Controls.Add(new Panel { Left = 0, Top = 0, Width = 3, Height = ClientSize.Height, BackColor = ModernUI.Accent });

        var header = new Panel { Left = 0, Top = 0, Width = ClientSize.Width, Height = 54, BackColor = Color.Transparent };
        int tx = 22;
        tx += AddTab(header, "Customize", 0, tx) + 18;
        AddTab(header, "Hotkeys", 1, tx);
        var close = new Label { Text = "✕", Left = ClientSize.Width - 42, Top = 16, Width = 24, Height = 24, ForeColor = ModernUI.SubText, Font = new Font("Segoe UI", 11f), TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand };
        close.MouseEnter += (_, _) => close.ForeColor = ModernUI.Text;
        close.MouseLeave += (_, _) => close.ForeColor = ModernUI.SubText;
        close.Click += (_, _) => Close();
        header.Controls.Add(close);
        Controls.Add(header);

        _content = new Panel
        {
            Left = 0,
            Top = 54,
            Width = ClientSize.Width,
            Height = ClientSize.Height - 54,
            AutoScroll = true,
            BackColor = Color.Transparent,
        };
        Controls.Add(_content);

        int y = 10;
        if (_tab == 0) BuildCustomize(ref y);
        else BuildHotkeys(ref y);

        int maxBottom = y;
        foreach (Control c in _content.Controls) maxBottom = Math.Max(maxBottom, c.Bottom);
        _content.AutoScrollMinSize = new Size(0, maxBottom + 18);
    }

    private int AddTab(Panel header, string text, int index, int left)
    {
        bool active = _tab == index;
        var lbl = new Label
        {
            Text = text,
            Left = left,
            Top = 17,
            AutoSize = true,
            ForeColor = active ? ModernUI.Text : ModernUI.SubText,
            Font = new Font("Segoe UI Semibold", 12f),
            Cursor = Cursors.Hand,
        };
        lbl.Click += (_, _) => { if (_tab != index) { _tab = index; Build(); } };
        header.Controls.Add(lbl);
        int w = TextRenderer.MeasureText(text, lbl.Font).Width;
        if (active)
            header.Controls.Add(new Panel { Left = left, Top = 44, Width = w, Height = 2, BackColor = ModernUI.Accent });
        return w;
    }

    private void BuildCustomize(ref int y)
    {
        Section("Colors", ref y);
        Swatch("Background", () => _theme.Background, v => _theme.Background = v, ref y);
        Swatch("Accent / selection", () => _theme.Accent, v => _theme.Accent = v, ref y);
        Swatch("Dot grid", () => _theme.Dot, v => _theme.Dot = v, ref y);
        Swatch("Tile border", () => _theme.Border, v => _theme.Border = v, ref y);

        Section("Canvas", ref y);
        Toggle("Show dot grid", () => _theme.ShowDots, v => _theme.ShowDots = v, ref y);
        Slider("Dot size", 6, 50, () => _theme.DotSize, v => _theme.DotSize = v, ref y);
        Slider("Dot spacing", 40, 200, () => _theme.DotSpacing, v => _theme.DotSpacing = v, ref y);
        Toggle("Show app name on top", () => _theme.ShowTitles, v => _theme.ShowTitles = v, ref y);
        Toggle("Show hint bar", () => _theme.ShowHints, v => _theme.ShowHints = v, ref y);
        Toggle("Window shadows", () => _theme.WindowShadows, v => _theme.WindowShadows = v, ref y);
        Toggle("Show paint tools", () => _theme.ShowPaintButton, v => _theme.ShowPaintButton = v, ref y);

        Section("Wallpaper", ref y);
        Choice("Canvas shader", Core.CanvasShaders.Options, () => _theme.CanvasShader,
            v => _theme.CanvasShader = v, ref y);
        Toggle("Use desktop wallpaper", () => _theme.UseWallpaper, v => _theme.UseWallpaper = v, ref y);
        Toggle("Show desktop icons", () => _theme.ShowDesktopIcons, v => _theme.ShowDesktopIcons = v, ref y);
        Slider("Blur", 0, 40, () => _theme.BlurAmount, v => _theme.BlurAmount = v, ref y);
        Swatch("Tint color", () => _theme.TintColor, v => _theme.TintColor = v, ref y);
        Slider("Tint strength", 0, 100, () => _theme.TintStrength, v => _theme.TintStrength = v, ref y);

        Section("Tiles", ref y);
        Toggle("Tile outlines", () => _theme.ShowTileOutline, v => _theme.ShowTileOutline = v, ref y);
        Slider("Outline thickness", 4, 40, () => _theme.BorderThickness, v => _theme.BorderThickness = v, ref y);
        Slider("Highlight glow", 0, 100, () => _theme.GlowIntensity, v => _theme.GlowIntensity = v, ref y);
        Slider("Corner radius", 0, 24, () => _theme.CornerRadius, v => _theme.CornerRadius = v, ref y);
        Slider("Tile spacing", 16, 160, () => _theme.TileGap, v => _theme.TileGap = v, ref y);

        Section("Animation", ref y);
        Slider("Animation speed", 50, 160, () => _theme.AnimSpeed, v => _theme.AnimSpeed = v, ref y);
        Slider("Collision settle", 40, 200, () => _theme.SettleSpeed, v => _theme.SettleSpeed = v, ref y);
        Slider("Hover lift", 0, 80, () => _theme.HoverLift, v => _theme.HoverLift = v, ref y);
        Toggle("Remember zoom level", () => _theme.RememberZoom, v => _theme.RememberZoom = v, ref y);

        Section("Trackpad", ref y);
        Toggle("Enable precision touchpad gestures", () => _theme.TrackpadEnabled, v => _theme.TrackpadEnabled = v, ref y);
        Toggle("Take over Windows 3-finger swipes", () => _theme.TakeOverSystemTouchpadGestures, v => _theme.TakeOverSystemTouchpadGestures = v, ref y);
        Toggle("Momentum after swipe / scroll", () => _theme.TrackpadMomentum, v => _theme.TrackpadMomentum = v, ref y);
        Toggle("Wheel zooms (not pan)", () => _theme.WheelZooms, v => _theme.WheelZooms = v, ref y);
        Toggle("Edge panning while dragging", () => _theme.EdgePan, v => _theme.EdgePan = v, ref y);
        Toggle("Adaptive pan", () => _theme.AdaptivePan, v => _theme.AdaptivePan = v, ref y);
        Slider("Adaptive pan threshold (ms)", 100, 600, () => _theme.AdaptivePanMs, v => _theme.AdaptivePanMs = v, ref y);
        Slider("Trackpad pan speed", 50, 200, () => _theme.TrackpadPanSpeed, v => _theme.TrackpadPanSpeed = v, ref y);
        Slider("Trackpad zoom speed", 50, 200, () => _theme.TrackpadZoomSpeed, v => _theme.TrackpadZoomSpeed = v, ref y);
        Toggle("3-finger drag: pan canvas", () => _theme.GestureThreeFingerSwipes, v => _theme.GestureThreeFingerSwipes = v, ref y);
        Toggle("4-finger swipe: switch window", () => _theme.GestureFourFingerSwipes, v => _theme.GestureFourFingerSwipes = v, ref y);
        Toggle("4-finger pinch: overview/home", () => _theme.GestureFourFingerPinch, v => _theme.GestureFourFingerPinch = v, ref y);
        Toggle("4-finger tap: overview", () => _theme.GestureFourFingerTap, v => _theme.GestureFourFingerTap = v, ref y);
        Toggle("3-finger tap: center window", () => _theme.GestureThreeFingerTap, v => _theme.GestureThreeFingerTap = v, ref y);
        Toggle("3-finger pinch: zoom", () => _theme.GestureThreeFingerPinch, v => _theme.GestureThreeFingerPinch = v, ref y);

        Section("Performance", ref y);
        Toggle("Downscale previews (many apps)", () => _theme.DownscalePreviews, v => _theme.DownscalePreviews = v, ref y);
        Slider("Downscale above N apps", 2, 30, () => _theme.PreviewDownscaleThreshold, v => _theme.PreviewDownscaleThreshold = v, ref y);
        Slider("Preview scale (%)", 25, 100, () => _theme.PreviewDownscalePercent, v => _theme.PreviewDownscalePercent = v, ref y);
        Toggle("Battery saver (10 fps previews)", () => _theme.BatterySaver, v => _theme.BatterySaver = v, ref y);
        Toggle("Auto-enable battery saver on battery", () => _theme.BatterySaverAuto, v => _theme.BatterySaverAuto = v, ref y);
        var perfNote = new Label
        {
            Text = "Previews are captured at a lower resolution above N apps. Battery saver cuts live capture to 10 fps; the auto toggle enables it whenever the laptop runs on battery.",
            Left = 22,
            Top = y - 6,
            AutoSize = true,
            MaximumSize = new Size(Cw, 0),
            ForeColor = ModernUI.SubText,
            Font = new Font("Segoe UI", 8f),
        };
        _content.Controls.Add(perfNote);
        y = perfNote.Bottom + 8;

        Toggle("Pause captures for fullscreen apps", () => _theme.PauseFullscreenCaptures,
            v => _theme.PauseFullscreenCaptures = v, ref y);
        FullRateApps(ref y);

        Section("Layout", ref y);
        Toggle("Enable canvas widgets (opt-in)", () => _theme.WidgetsEnabled, v => _theme.WidgetsEnabled = v, ref y);
        Toggle("Drag-to-tile windows", () => _theme.DragToTile, v => _theme.DragToTile = v, ref y, beta: true);
        Button("Rearrange all tiles", ModernUI.Accent, () => { RearrangeRequested?.Invoke(); Close(); }, ref y);

        Section("System", ref y);
        Toggle("Start with Windows", AutoStart.IsEnabled, AutoStart.SetEnabled, ref y);

        Label? shortcutNote = null;
        Button("Create desktop shortcut", ModernUI.Accent, () =>
        {
            _shortcutNote = ShortcutHelper.CreateDesktopShortcut();
            if (shortcutNote != null) shortcutNote.Text = _shortcutNote;
        }, ref y);
        shortcutNote = new Label
        {
            Text = _shortcutNote ?? "",
            Left = 22,
            Top = y - 4,
            Width = Cw,
            Height = 30,
            ForeColor = ModernUI.SubText,
            Font = new Font("Segoe UI", 8f),
        };
        _content.Controls.Add(shortcutNote);
        y += 28;

        y += 6;
        Button("Reset to defaults", ModernUI.SubText, ResetDefaults, ref y);
        y += 16;
    }

    private void BuildHotkeys(ref int y)
    {
        var d = new Theme();

        _content.Controls.Add(new Label
        {
            Text = "Click a bind, press the keys.  ⟲ resets it.",
            Left = 22, Top = y, AutoSize = true, ForeColor = ModernUI.SubText,
            Font = new Font("Segoe UI", 8f),
        });
        y += 24;

        Section("Activation", ref y);
        KeybindRow("Open canvas",
            () => (_theme.SummonMods, _theme.SummonKey),
            (m, k) => { _theme.SummonMods = m; _theme.SummonKey = k; },
            () => { _theme.SummonMods = d.SummonMods; _theme.SummonKey = d.SummonKey; },
            true, ref y);

        Section("In-canvas", ref y);
        KeybindRow("Confirm / switch", () => (0, _theme.CommitKey), (_, k) => _theme.CommitKey = k, () => _theme.CommitKey = d.CommitKey, false, ref y);
        KeybindRow("Cancel / close", () => (0, _theme.CancelKey), (_, k) => _theme.CancelKey = k, () => _theme.CancelKey = d.CancelKey, false, ref y);
        KeybindRow("Move up", () => (0, _theme.MoveUpKey), (_, k) => _theme.MoveUpKey = k, () => _theme.MoveUpKey = d.MoveUpKey, false, ref y);
        KeybindRow("Move down", () => (0, _theme.MoveDownKey), (_, k) => _theme.MoveDownKey = k, () => _theme.MoveDownKey = d.MoveDownKey, false, ref y);
        KeybindRow("Move left", () => (0, _theme.MoveLeftKey), (_, k) => _theme.MoveLeftKey = k, () => _theme.MoveLeftKey = d.MoveLeftKey, false, ref y);
        KeybindRow("Move right", () => (0, _theme.MoveRightKey), (_, k) => _theme.MoveRightKey = k, () => _theme.MoveRightKey = d.MoveRightKey, false, ref y);

        Section("Canvas actions", ref y);
        ShortcutRow("Toggle overview", "overview", ref y);
        ShortcutRow("Toggle home", "home", ref y);
        ShortcutRow("Focus-fill window", "focus_fill", ref y);
        ShortcutRow("Center window", "center", ref y);
        ShortcutRow("Zoom in", "zoom_in", ref y);
        ShortcutRow("Zoom out", "zoom_out", ref y);
        ShortcutRow("Reset zoom", "zoom_reset", ref y);
        ShortcutRow("Rearrange tiles", "rearrange", ref y);
        ShortcutRow("Save screenshot", "screenshot", ref y);

        Section("Bookmarks", ref y);
        for (int i = 1; i <= 4; i++) ShortcutRow($"Jump to bookmark {i}", $"bookmark_jump_{i}", ref y);
        for (int i = 1; i <= 4; i++) ShortcutRow($"Save bookmark {i}", $"bookmark_save_{i}", ref y);

        y += 8;
        Button("Reset all keybinds", ModernUI.SubText, ResetKeybinds, ref y);
        y += 16;
    }

    private void ResetKeybinds()
    {
        var d = new Theme();
        _theme.SummonMods = d.SummonMods; _theme.SummonKey = d.SummonKey;
        _theme.CommitKey = d.CommitKey; _theme.CancelKey = d.CancelKey;
        _theme.MoveUpKey = d.MoveUpKey; _theme.MoveDownKey = d.MoveDownKey;
        _theme.MoveLeftKey = d.MoveLeftKey; _theme.MoveRightKey = d.MoveRightKey;
        _theme.ResetShortcuts();
        Emit();
        Build();
    }

    private void ShortcutRow(string label, string id, ref int y)
    {
        var defaults = Theme.DefaultShortcuts();
        KeybindRow(label,
            () => { var c = _theme.GetShortcut(id); return (c.Mods, c.Key); },
            (m, k) => _theme.SetShortcut(id, m, k),
            () => { var def = defaults[id]; _theme.SetShortcut(id, def.Mods, def.Key); },
            false, ref y, ValidateShortcut);
    }

    private string? ValidateShortcut(int mods, int key)
    {
        if ((mods & AltTabHook.ModWin) != 0) return "Win is reserved";

        if (mods == 0)
        {
            if (key == _theme.CommitKey || key == _theme.CancelKey ||
                key == _theme.MoveUpKey || key == _theme.MoveDownKey ||
                key == _theme.MoveLeftKey || key == _theme.MoveRightKey ||
                key == (int)Keys.Enter || key == (int)Keys.Escape ||
                key == (int)Keys.Up || key == (int)Keys.Down ||
                key == (int)Keys.Left || key == (int)Keys.Right ||
                key == (int)Keys.Tab)
                return "Reserved key";
        }

        if (key == _theme.SummonKey && (mods & _theme.SummonMods) == _theme.SummonMods)
            return "Used by Open canvas";

        return null;
    }

    private void KeybindRow(string label, Func<(int mods, int key)> get, Action<int, int> apply,
        Action reset, bool requireMod, ref int y, Func<int, int, string?>? validate = null)
    {
        var cur = get();
        _content.Controls.Add(new Label { Text = label, Left = 22, Top = y + 7, AutoSize = true, ForeColor = ModernUI.Text });

        var box = new Label
        {
            Left = Cw - 26 - 8 - 120,
            Top = y,
            Width = 120,
            Height = 30,
            Text = DescribeHotkey(cur.mods, cur.key),
            ForeColor = ModernUI.Text,
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Color.FromArgb(36, 255, 255, 255),
            Cursor = Cursors.Hand,
            Font = new Font("Segoe UI", 8.5f),
        };
        box.Click += (_, _) =>
        {
            box.Text = "Press keys…";
            _capApply = apply;
            _capValidate = validate;
            _capRequireMod = requireMod;
            _capBox = box;
            _hook.Capturing = true;
        };
        _content.Controls.Add(box);

        var rst = new Label
        {
            Text = "⟲",
            Left = Cw - 26,
            Top = y + 3,
            Width = 24,
            Height = 24,
            ForeColor = ModernUI.SubText,
            Font = new Font("Segoe UI", 13f),
            TextAlign = ContentAlignment.MiddleCenter,
            Cursor = Cursors.Hand,
        };
        rst.MouseEnter += (_, _) => rst.ForeColor = ModernUI.Text;
        rst.MouseLeave += (_, _) => rst.ForeColor = ModernUI.SubText;
        rst.Click += (_, _) => { reset(); Emit(); Build(); };
        _content.Controls.Add(rst);

        y += 40;
    }

    private void ResetDefaults()
    {
        var d = new Theme();
        _theme.Background = d.Background; _theme.Accent = d.Accent; _theme.Dot = d.Dot; _theme.Border = d.Border;
        _theme.ShowDots = d.ShowDots; _theme.ShowHints = d.ShowHints; _theme.ShowTitles = d.ShowTitles;
        _theme.ShowTileOutline = d.ShowTileOutline; _theme.WindowShadows = d.WindowShadows;
        _theme.ShowPaintButton = d.ShowPaintButton; _theme.RememberZoom = d.RememberZoom;
        _theme.DragToTile = d.DragToTile;
        _theme.WidgetsEnabled = d.WidgetsEnabled;
        _theme.GlowIntensity = d.GlowIntensity;
        _theme.CornerRadius = d.CornerRadius; _theme.TileGap = d.TileGap;
        _theme.HoverLift = d.HoverLift; _theme.AnimSpeed = d.AnimSpeed;
        _theme.SettleSpeed = d.SettleSpeed; _theme.BorderThickness = d.BorderThickness;
        _theme.DotSize = d.DotSize; _theme.DotSpacing = d.DotSpacing;
        _theme.UseWallpaper = d.UseWallpaper; _theme.CanvasShader = d.CanvasShader; _theme.BlurAmount = d.BlurAmount;
        _theme.TintColor = d.TintColor; _theme.TintStrength = d.TintStrength;
        _theme.SummonMods = d.SummonMods; _theme.SummonKey = d.SummonKey;
        _theme.TrackpadEnabled = d.TrackpadEnabled;
        _theme.TrackpadPanSpeed = d.TrackpadPanSpeed;
        _theme.TrackpadZoomSpeed = d.TrackpadZoomSpeed;
        _theme.TrackpadMomentum = d.TrackpadMomentum;
        _theme.WheelZooms = d.WheelZooms;
        _theme.EdgePan = d.EdgePan;
        _theme.AdaptivePan = d.AdaptivePan;
        _theme.AdaptivePanMs = d.AdaptivePanMs;
        _theme.TakeOverSystemTouchpadGestures = d.TakeOverSystemTouchpadGestures &&
            _theme.HasTouchpadTakeoverConsent;
        _theme.GestureThreeFingerSwipes = d.GestureThreeFingerSwipes;
        _theme.GestureFourFingerSwipes = d.GestureFourFingerSwipes;
        _theme.GestureFourFingerPinch = d.GestureFourFingerPinch;
        _theme.GestureFourFingerTap = d.GestureFourFingerTap;
        _theme.GestureThreeFingerTap = d.GestureThreeFingerTap;
        _theme.GestureThreeFingerPinch = d.GestureThreeFingerPinch;
        _theme.DownscalePreviews = d.DownscalePreviews;
        _theme.PreviewDownscaleThreshold = d.PreviewDownscaleThreshold;
        _theme.PreviewDownscalePercent = d.PreviewDownscalePercent;
        _theme.BatterySaver = d.BatterySaver;
        _theme.BatterySaverAuto = d.BatterySaverAuto;
        _theme.PauseFullscreenCaptures = d.PauseFullscreenCaptures;
        _theme.FullRatePreviewApps = new List<string>();
        _theme.ResetShortcuts();
        Emit();
        Build();
    }

    private static string DescribeHotkey(int mods, int key)
    {
        var parts = new List<string>();
        if ((mods & AltTabHook.ModCtrl) != 0) parts.Add("Ctrl");
        if ((mods & AltTabHook.ModAlt) != 0) parts.Add("Alt");
        if ((mods & AltTabHook.ModShift) != 0) parts.Add("Shift");
        if ((mods & AltTabHook.ModWin) != 0) parts.Add("Win");
        parts.Add(KeyName(key));
        return string.Join(" + ", parts);
    }

    private static string KeyName(int vk) => (Keys)vk switch
    {
        Keys.Tab => "Tab",
        Keys.Space => "Space",
        Keys.Return => "Enter",
        Keys.Escape => "Esc",
        Keys.Up => "Up",
        Keys.Down => "Down",
        Keys.Left => "Left",
        Keys.Right => "Right",
        Keys.Oemtilde => "`",
        Keys.OemMinus => "-",
        Keys.Oemplus => "=",
        >= Keys.D0 and <= Keys.D9 => ((char)('0' + (vk - (int)Keys.D0))).ToString(),
        var k => k.ToString(),
    };

    private void Section(string text, ref int y)
    {
        y += 12;

        if (y > 24)
            _content.Controls.Add(new Panel { Left = 20, Top = y - 8, Width = Cw, Height = 1, BackColor = Color.FromArgb(48, 255, 255, 255) });
        _content.Controls.Add(new Label
        {
            Text = text.ToUpperInvariant(),
            Left = 22,
            Top = y,
            AutoSize = true,
            ForeColor = ModernUI.Accent,
            Font = new Font("Segoe UI Semibold", 8.5f),
        });
        y += 28;
    }

    private void Choice(string label, (string Value, string Label)[] options, Func<string> get,
        Action<string> set, ref int y)
    {
        _content.Controls.Add(new Label { Text = label, Left = 22, Top = y + 4, AutoSize = true, ForeColor = ModernUI.Text });
        string cur = get() ?? "";
        int idx = Array.FindIndex(options, o => string.Equals(o.Value, cur, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) idx = 0;
        var val = new Label
        {
            Text = options[idx].Label,
            Left = Cw - 214,
            Top = y - 1,
            Width = 204,
            Height = 28,
            ForeColor = ModernUI.Text,
            TextAlign = ContentAlignment.MiddleRight,
            Cursor = Cursors.Hand,
        };
        val.MouseEnter += (_, _) => val.ForeColor = ModernUI.Accent;
        val.MouseLeave += (_, _) => val.ForeColor = ModernUI.Text;
        val.Click += (_, _) =>
        {
            int curIdx = Array.FindIndex(options, o => string.Equals(o.Value, get() ?? "", StringComparison.OrdinalIgnoreCase));
            int next = (curIdx + 1) % options.Length;
            set(options[next].Value);
            val.Text = options[next].Label;
            Emit();
        };
        _content.Controls.Add(val);
        y += 34;
    }

    private void Swatch(string label, Func<int> get, Action<int> set, ref int y)
    {
        _content.Controls.Add(new Label { Text = label, Left = 22, Top = y + 4, AutoSize = true, ForeColor = ModernUI.Text });
        var sw = new SwatchButton { Left = Cw - 64, Top = y, Color = FromRgb(get()) };
        sw.Click += (_, _) =>
        {
            using var dlg = new ColorDialog { Color = FromRgb(get()), FullOpen = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) { set(ToRgb(dlg.Color)); sw.Color = dlg.Color; Emit(); }
        };
        _content.Controls.Add(sw);
        y += 38;
    }

    private void FullRateApps(ref int y)
    {
        _content.Controls.Add(new Label
        {
            Text = "Full-frame-rate apps",
            Left = 22,
            Top = y,
            AutoSize = true,
            ForeColor = ModernUI.Text,
        });
        y += 22;
        var sub = new Label
        {
            Text = "60 fps, full resolution, never paused by a fullscreen app.",
            Left = 22,
            Top = y,
            AutoSize = true,
            MaximumSize = new Size(Cw, 0),
            ForeColor = ModernUI.SubText,
            Font = new Font("Segoe UI", 8f),
        };
        _content.Controls.Add(sub);
        y = sub.Bottom + 6;

        _theme.NormalizeFullRateApps();
        foreach (string app in _theme.FullRatePreviewApps.ToList())
        {
            string name = app;
            _content.Controls.Add(new Label
            {
                Text = name,
                Left = 22,
                Top = y + 2,
                AutoSize = true,
                ForeColor = ModernUI.Text,
            });
            var rm = new Label
            {
                Text = "✕",
                Left = Cw - 40,
                Top = y,
                Width = 24,
                Height = 24,
                ForeColor = ModernUI.SubText,
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand,
            };
            rm.MouseEnter += (_, _) => rm.ForeColor = ModernUI.Text;
            rm.MouseLeave += (_, _) => rm.ForeColor = ModernUI.SubText;
            rm.Click += (_, _) =>
            {
                _theme.FullRatePreviewApps.Remove(name);
                Emit();
                RebuildPreservingScroll();
            };
            _content.Controls.Add(rm);
            y += 28;
        }

        Button("Add app…", ModernUI.Accent, () =>
        {
            using var dlg = new OpenFileDialog
            {
                Title = "Add full-frame-rate app",
                Filter = "Applications (*.exe)|*.exe",
                CheckFileExists = true,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            string name = WindowScanner.NormalizeProcessName(dlg.FileName).ToLowerInvariant();
            if (name == "?" || _theme.IsFullRateApp(name)) return;
            _theme.FullRatePreviewApps.Add(name);
            _theme.NormalizeFullRateApps();
            Emit();
            RebuildPreservingScroll();
        }, ref y);
    }

    /// <summary>Rebuilds the panel while keeping the current vertical scroll offset.</summary>
    private void RebuildPreservingScroll()
    {
        int scroll = -_content.AutoScrollPosition.Y;
        Build();
        _content.AutoScrollPosition = new Point(0, scroll);
    }

    private void Toggle(string label, Func<bool> get, Action<bool> set, ref int y, bool beta = false)
    {
        var lbl = new Label { Text = label, Left = 22, Top = y + 2, AutoSize = true, ForeColor = ModernUI.Text };
        _content.Controls.Add(lbl);
        if (beta)
        {
            var sz = TextRenderer.MeasureText(label, lbl.Font);
            _content.Controls.Add(new Label
            {
                Text = "BETA",
                Left = 22 + sz.Width + 6,
                Top = y + 3,
                AutoSize = true,
                ForeColor = Color.FromArgb(18, 20, 26),
                BackColor = ModernUI.Accent,
                Font = new Font("Segoe UI Semibold", 7f),
                Padding = new Padding(4, 1, 4, 1),
            });
        }
        var t = new FlatToggle { Left = Cw - 46, Top = y, Checked = get() };
        t.CheckedChanged += (_, _) => { set(t.Checked); Emit(); };
        _content.Controls.Add(t);
        y += 34;
    }

    private void Slider(string label, int min, int max, Func<int> get, Action<int> set, ref int y)
    {
        _content.Controls.Add(new Label { Text = label, Left = 22, Top = y, AutoSize = true, ForeColor = ModernUI.Text });
        var val = new Label { Text = get().ToString(), Left = Cw - 44, Top = y, Width = 40, ForeColor = ModernUI.SubText, TextAlign = ContentAlignment.MiddleRight };
        _content.Controls.Add(val);
        y += 22;
        var s = new FlatSlider { Left = 20, Top = y, Width = Cw - 24, Minimum = min, Maximum = max, Value = Math.Clamp(get(), min, max) };
        s.ValueChanged += (_, _) => { set(s.Value); val.Text = s.Value.ToString(); Emit(); };
        _content.Controls.Add(s);
        y += 34;
    }

    private void Button(string text, Color color, Action onClick, ref int y)
    {
        var b = new Label
        {
            Text = text,
            Left = 20,
            Top = y,
            Width = Cw - 24,
            Height = 34,
            ForeColor = color,
            TextAlign = ContentAlignment.MiddleCenter,
            Cursor = Cursors.Hand,
            BackColor = Color.FromArgb(36, 255, 255, 255),
        };
        b.MouseEnter += (_, _) => b.BackColor = Color.FromArgb(64, 255, 255, 255);
        b.MouseLeave += (_, _) => b.BackColor = Color.FromArgb(36, 255, 255, 255);
        b.Click += (_, _) => onClick();
        _content.Controls.Add(b);
        y += 42;
    }

    private void Emit() { Changed?.Invoke(); _themeSave.Schedule(); }

    private static Color FromRgb(int rgb) => Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    private static int ToRgb(Color c) => (c.R << 16) | (c.G << 8) | c.B;
}
