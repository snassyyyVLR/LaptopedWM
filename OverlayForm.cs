using System.Diagnostics;
using System.Numerics;
using System.Windows.Forms;
using LaptopedWM.Capture;
using LaptopedWM.Core;
using LaptopedWM.Native;
using LaptopedWM.Render;

namespace LaptopedWM;

internal sealed partial class OverlayForm : Form
{
    private readonly AltTabHook _hook;
    private readonly Camera _camera = new();
    private Renderer? _renderer;
    private CaptureManager? _captures;
    private readonly NotifyIcon _tray;

    private static readonly Theme AppTheme = ThemeStore.Load();
    private static int _exitRequested;
    private SettingsForm? _settings;

    private List<WindowItem> _items = new();
    private int _selected = -1;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _lastTicks;

    private bool _mouseDown;
    private bool _dragged;
    private Point _lastMouse;
    private Point _downMouse;
    private Vector2 _dragVel;
    private long _lastMoveTicks;
    private const int DragThreshold = 6;

    private bool _open;
    private bool _renderDirty = true;
    private long _lastRenderTicks;
    private float _safeTopPx, _safeBottomPx;
    private bool _zoomPreviewFullRes;
    private int _tutorialStep;
    private bool _tutorialSkipHover;
    private bool _tutorialReopenPending;
    private bool _tutorialSuppressCloseOnce;
    private bool _tutorialClickSwallowed;
    private bool _showCheatsheet;

    private bool _committing;
    private float _commitElapsed;
    private const float CommitDuration = 0.2f;
    private IntPtr _commitTargetHwnd;
    // Focus-in-place zoom animation: when it finishes the window is promoted in place and keeps
    // the overview open (instead of hiding the overlay like a desktop commit).
    private bool _commitKeepOpen;

    private bool _opening;
    private float _openElapsed;
    private const float OpenDuration = 0.16f;
    private bool _spawnOpen;
    private float _spawnFade = 1f;

    private int _tileDrag = -1;
    private bool _tileDragMoved;
    private bool _tileDragClickable;
    private int _tileResize = -1;
    private ResizeEdge _tileResizeEdge = ResizeEdge.None;
    private Vector2 _tileResizeStartPos;
    private Vector2 _tileResizeStartSize;
    private Vector2 _tileResizeStartWorld;
    private Vector2 _tileResizeAppliedSize;
    private Point _tileResizeDownMouse;
    private bool _tileResizeMoved;
    private long _dragStartTicks;
    private Dictionary<IntPtr, Vector2>? _dragBefore;
    private readonly LayoutHistory _layoutHistory = new();
    private float? _alignGuideX;
    private float? _alignGuideY;
    private HashSet<WindowItem>? _dragCluster;
    private Point _tileDownMouse;
    private int _drillOnClick = -1;
    private int _snapTarget = -1;

    private int _hoverIndex = -1;
    // "Other desktops" shelf group drag: dragging any tile in a desktop group moves the whole
    // group and remembers its position (DesktopShelfStore).
    private int _shelfDrag = -1;
    private bool _shelfDragMoved;
    private Point _shelfDragDownMouse;
    private string _shelfDragDesktop = "";
    private List<(WindowItem Item, Vector2 Pos)>? _shelfDragItems;

    private void BeginShelfDrag(int hit, Point at)
    {
        WindowItem it = _items[hit];
        _selected = hit;
        _shelfDrag = hit;
        _shelfDragMoved = false;
        _shelfDragDownMouse = at;
        _lastMouse = at;
        _shelfDragDesktop = it.DesktopId?.ToString("N") ?? "";
        _shelfDragItems = new List<(WindowItem, Vector2)>();
        foreach (WindowItem m in _items)
        {
            if (!m.IsOtherDesktop) continue;
            if ((m.DesktopId?.ToString("N") ?? "") != _shelfDragDesktop) continue;
            _shelfDragItems.Add((m, m.WorldPos));
        }
        _renderDirty = true;
    }
    private bool _hoverClose;

    private string? _drillApp;
    private bool Drilled => _drillApp != null;

    private readonly HashSet<IntPtr> _promoted = new();

    private int _quickIndex = -1;

    private float _savedZoom;

    private readonly List<Stroke> _strokes = DrawStore.Load();
    private readonly DrawState _draw = new();
    private Stroke? _drawing;
    private bool _erasing;
    private bool _drawPanning;
    private int _drawSizeIdx = 1;
    private static readonly float[] DrawSizes = { 2f, 4f, 8f, 16f, 28f };

    private readonly List<Pin> _pins = PinStore.Load();
    private readonly List<Pin> _visiblePins = new();
    private int _hoverPin = -1;
    private bool _hoverPinClose;
    private int _pinDrag = -1;
    private bool _pinDragged;
    private Vector2 _pinDragOffset;
    private Point _pinDownMouse;
    private Pin? _editingPin;

    private readonly List<Widget> _widgets = WidgetStore.Load();
    private readonly List<Widget> _visibleWidgets = new();
    private readonly MediaWidgetService _media = new();
    private readonly DebouncedAction _drawSaveDebounce;
    private readonly DebouncedAction _widgetSaveDebounce;
    private int _hoverWidget = -1;
    private int _widgetDrag = -1;
    private bool _widgetDragged;
    private Vector2 _widgetDragOffset;
    private Point _widgetDownMouse;
    private string? _resizingWidgetId;
    private bool _widgetResizeDrag;

    private readonly List<StandIn> _standIns = StandInStore.Load();
    private readonly List<StandIn> _visibleStandIns = new();
    private int _hoverStandIn = -1;
    private int _standInDrag = -1;
    private bool _standInDragged;
    private Vector2 _standInDragOffset;
    private Point _standInDownMouse;
    private readonly List<PendingSuspend> _pendingSuspends = new();
    private readonly List<LaunchingStandIn> _launchingStandIns = new();

    private sealed class PendingSuspend
    {
        public IntPtr Hwnd;
        public StandIn Data = null!;
        public long StartTicks;
    }

    private sealed class LaunchingStandIn
    {
        public StandIn Data = null!;
        public int Pid;
        public long StartTicks;
        public HashSet<IntPtr> Before = new();
    }

    private readonly List<Workspace> _workspaces = WorkspaceStore.Load();
    private bool _connectMode;
    private int _connectFromIdx = -1;
    private float _tintFade = 1f;
    private string? _wsLabelDrag;
    private Vector2 _wsLabelDragLast;
    private bool _wsLabelDragged;
    private readonly List<GhostTile> _ghosts = new();
    private static readonly int[] WsPalette =
    {
        Theme.Rgb(135, 139, 146), Theme.Rgb(120, 170, 225), Theme.Rgb(150, 190, 130),
        Theme.Rgb(210, 160, 120), Theme.Rgb(185, 140, 200), Theme.Rgb(210, 180, 110),
    };

    private static readonly Dictionary<string, Vector2> SavedPositions = LayoutStore.Load();
    private static readonly Dictionary<string, Vector2> SavedSizes = SizeStore.Load();
    private static readonly Dictionary<string, Vector2> SavedShelfPositions = DesktopShelfStore.Load();

    private static readonly List<IntPtr> Mru = new();
    private readonly NativeMethods.WinEventDelegate _foreProc;
    private IntPtr _foreHook;
    // Object-level WinEvent hook (create/destroy/show/hide/name) + minimize events: window
    // tracking must not depend on explorer broadcasting HSHELL messages (explorer-less shell).
    private readonly NativeMethods.WinEventDelegate _windowEventsProc;
    private IntPtr _objHook, _minHook;
    private System.Windows.Forms.Timer? _wmEventTimer;

    private TouchpadRawInput? _touchpadRaw;
    private readonly System.Windows.Forms.Timer _swipeDismissTimer = new() { Interval = 25 };
    private bool _swipeSwitching;
    private long _swipeBeginTicks;

    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;

    private void OnWindowEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild,
        uint thread, uint time)
    {
        if (idObject != NativeMethods.OBJID_WINDOW || hwnd == IntPtr.Zero) return;
        if (ev == NativeMethods.EVENT_OBJECT_CLOAKED || ev == NativeMethods.EVENT_OBJECT_UNCLOAKED) return;
        // Coalesce bursts (opening a window fires several events) into one reconcile/inventory pass.
        try
        {
            if (_wmEventTimer == null) return;
            _wmEventTimer.Stop();
            _wmEventTimer.Start();
        }
        catch { }
    }

    private void OnForegroundChanged(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild,
    uint thread, uint time)
    {
        if (idObject != NativeMethods.OBJID_WINDOW || hwnd == IntPtr.Zero) return;

        // Explorer's own 3-finger Task View / switcher can appear over our overlay after a swipe.
        if (_swipeSwitching && IsShellOverlayWindow(hwnd))
            DismissExplorerSwitcher(hwnd);

        IntPtr root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero) return;
        if (_open)
        {
            // Foreground moving to/from the promoted real window changes whether Esc/Enter/arrows
            // belong to the app or to the overlay.
            UpdatePromotedKeyRouting(root);
            return;
        }
        BumpMru(root);
        OnForegroundChangedForControl(root);

        // The window that just became foreground (including after a virtual-desktop switch) is
        // visible and rendering right now. Captures are paused while hidden, so refresh its
        // per-desktop snapshot while we can; Chromium apps often stop drawing when occluded.
        // Fullscreen games/exclusive apps are skipped so the snapshot helper does not disturb them,
        // unless the app is a full-rate exception or fullscreen pause is disabled.
        bool fullscreenApp = AppTheme.PauseFullscreenCaptures && IsFullscreenAppWindow(root) &&
            !IsFullRateWindow(root);
        if (fullscreenApp)
        {
            _focusTimer.Stop();
            _focusHwnd = IntPtr.Zero;
            _focusSnapshotKey = "";
        }
        else if (_captures != null)
        {
            _focusHwnd = root;
            _focusSnapshotKey = WindowScanner.SnapshotKeyForWindow(root);
            _focusTicks = 0;
            _focusTimer.Start();
        }
    }

    private System.Windows.Forms.Timer _focusTimer = null!;
    private IntPtr _focusHwnd;
    private string _focusSnapshotKey = "";
    private int _focusTicks;

    private void FocusCaptureTick()
    {
        if (_open || _captures == null || _focusHwnd == IntPtr.Zero)
        {
            _focusTimer.Stop();
            return;
        }
        bool done = _captures.FocusSnapshotStep(_focusHwnd, _focusSnapshotKey);
        if (done || ++_focusTicks >= 20) // ~1.6s budget to land a good frame
        {
            _focusTimer.Stop();
            _focusHwnd = IntPtr.Zero;
            _focusSnapshotKey = "";
        }
    }

    private const float NudgeStep = 20f;

    private readonly bool _safeStart;
    // Under LaptopedUI the WM is the desktop canvas: it opens on startup and never hides.
    private readonly bool _alwaysOpen;
    private System.Windows.Forms.Timer? _alwaysOpenTimer;

    public OverlayForm(bool safeStart = false)
    {
        _safeStart = safeStart;
        _alwaysOpen = HostShell.IsLaptopedUiRunning();
        if (_alwaysOpen)
        {
            _alwaysOpenTimer = new System.Windows.Forms.Timer { Interval = 400 };
            _alwaysOpenTimer.Tick += (_, _) => EnsureAlwaysOpenCanvas();
            _alwaysOpenTimer.Start();
        }
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = System.Drawing.Color.Black;
        DoubleBuffered = false;

        TopMost = true;
        Text = "LaptopedWM";
        KeyPreview = true;

        var appIcon = LoadAppIcon();
        if (appIcon != null) Icon = appIcon;

        _draw.Strokes = _strokes;
        _draw.Size = DrawSizes[_drawSizeIdx];
        _tutorialStep = TutorialStore.LoadStep();
        _drawSaveDebounce = new DebouncedAction(350, () => DrawStore.Save(_strokes));
        _widgetSaveDebounce = new DebouncedAction(350, () => WidgetStore.Save(_widgets));

        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque | ControlStyles.UserPaint, true);
        UpdateStyles();

        Application.Idle += OnIdle;
        Application.ApplicationExit += OnApplicationExit;
        // If a previous run was killed/failed to clean up, drop any topmost flags we placed on
        // app windows so they do not stay stacked above the canvas and each other.
        LoadOwnedTopMostAndRecover();

        _hook = new AltTabHook { SummonMods = AppTheme.SummonMods, SummonKey = AppTheme.SummonKey };
        ApplyHotkeys();

        _hook.AltTabPressed += shift => PostToUi(() =>
        {
            // A 3-finger swipe is handled by the raw touchpad tracker; ignore a duplicate
            // injected Alt+Tab from the shell while that swipe is driving the overlay.
            if (_swipeSwitching) return;
            OnAltTab(shift);
        });
        _hook.NavPressed += (key, shift) => PostToUi(() => OnNav(key, shift));
        _hook.ScreenshotKey += () => PostToUi(TakeScreenshot);
        _hook.OverviewPressed += () => PostToUi(OnOverview);
        _hook.HomeTogglePressed += () => PostToUi(OnTouchpadHomeToggle);
        _hook.FocusNearestPressed += dir => PostToUi(() => OnTouchpadFocusNearest(dir));
        InitializeTouchpad();
        InitializeRawTouchpad();
        ApplySystemTouchpadTakeover();

        _foreProc = OnForegroundChanged;
        _foreHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _foreProc, 0, 0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        _windowEventsProc = OnWindowEvent;
        const uint hookFlags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;
        _objHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_CREATE, NativeMethods.EVENT_OBJECT_NAMECHANGE,
            IntPtr.Zero, _windowEventsProc, 0, 0, hookFlags);
        _minHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MINIMIZESTART, NativeMethods.EVENT_SYSTEM_MINIMIZEEND,
            IntPtr.Zero, _windowEventsProc, 0, 0, hookFlags);
        _wmEventTimer = new System.Windows.Forms.Timer { Interval = 200 };
        _wmEventTimer.Tick += (_, _) =>
        {
            _wmEventTimer?.Stop();
            try { _wmCloak?.Reconcile(); } catch (Exception ex) { Core.Log.Ex("WindowEvents.Reconcile", ex); }
            ControlInventoryTick();
        };

        _focusTimer = new System.Windows.Forms.Timer { Interval = 80 };
        _focusTimer.Tick += (_, _) => FocusCaptureTick();

        var menu = new ContextMenuStrip();
        menu.Items.Add("LaptopedWM").Enabled = false;
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Check for updates…", null, (_, _) => _ = CheckForUpdatesAsync(manual: true));
        menu.Items.Add("Settings…", null, (_, _) => PostToUi(() =>
        {
            if (!_open) OnAltTab(false);
            if (_open) ToggleSettings();
        }));
        menu.Items.Add("Exit", null, (_, _) => ExitApplication());
        _tray = new NotifyIcon
        {
            Icon = appIcon ?? System.Drawing.SystemIcons.Application,
            Text = "LaptopedWM - Alt+Tab canvas",
            Visible = true,
            ContextMenuStrip = menu,
        };

        Visible = false;

        var consentTimer = new System.Windows.Forms.Timer { Interval = 700 };
        consentTimer.Tick += (_, _) =>
        {
            consentTimer.Stop();
            consentTimer.Dispose();
            ShowTouchpadTakeoverConsentIfNeeded();
        };
        consentTimer.Start();

        var updateTimer = new System.Windows.Forms.Timer { Interval = 4000 };
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Stop();
            updateTimer.Dispose();
            await CheckForUpdatesAsync();
        };
        updateTimer.Start();

        InitializeControlChannel();
    }

    private async Task CheckForUpdatesAsync(bool manual = false)
    {
        UpdateInfo? info = await UpdateChecker.GetUpdateAsync(ignoreOptOut: manual, ignoreSkipped: manual);
        if (info == null)
        {
            if (!manual) return;
            var none = new TaskDialogPage
            {
                Caption = "LaptopedWM",
                Heading = "No update available",
                Text = $"You are running LaptopedWM {UpdateChecker.Current}.\n\n" +
                       "No newer GitHub release was found, or the update check could not reach GitHub.",
                Icon = TaskDialogIcon.Information,
            };
            none.Buttons.Add(new TaskDialogButton("OK"));
            none.Created += (_, _) => BringTaskDialogToFront(none);
            try { TaskDialog.ShowDialog(none); }
            catch (Exception ex) { Core.Log.Ex("UpdateChecker.ShowUpToDate", ex); }
            return;
        }

        if (!UpdateSecurity.IsSelfUpdateAllowed())
        {
            var portablePage = new TaskDialogPage
            {
                Caption = "LaptopedWM",
                Heading = $"Update available: {info.Tag}",
                Text = "This portable copy of LaptopedWM is outside Program Files, so it will not " +
                       "replace itself. Download the latest release from GitHub instead.",
                Icon = TaskDialogIcon.Information,
            };
            var openPage = new TaskDialogButton("Open release page");
            portablePage.Buttons.Add(openPage);
            portablePage.Buttons.Add(new TaskDialogButton("Later"));
            portablePage.Created += (_, _) => BringTaskDialogToFront(portablePage);
            TaskDialogButton portableResult;
            try { portableResult = TaskDialog.ShowDialog(portablePage); }
            catch (Exception ex) { Core.Log.Ex("UpdateChecker.ShowPortablePrompt", ex); return; }
            if (portableResult == openPage) OpenReleasePage(info.ReleaseUrl);
            return;
        }

        var page = new TaskDialogPage
        {
            Caption = "LaptopedWM",
            Heading = $"Update available: {info.Tag}",
            Text = "A newer version of LaptopedWM is available on GitHub.\n\n" +
                   "Install it now? LaptopedWM will restart automatically after the update is verified and applied.",
            Icon = TaskDialogIcon.Information,
            Verification = new TaskDialogVerificationCheckBox("Don't notify me about updates again"),
        };
        page.Created += (_, _) => BringTaskDialogToFront(page);
        if (!string.IsNullOrWhiteSpace(info.Notes))
        {
            string notes = info.Notes!.Trim();
            if (notes.Length > 4000) notes = notes[..4000] + "\n…";
            page.Expander = new TaskDialogExpander(notes)
            {
                Expanded = false,
                CollapsedButtonText = "Release notes",
                ExpandedButtonText = "Hide release notes",
            };
        }
        var install = new TaskDialogButton("Install update");
        var skip = new TaskDialogButton("Skip this version");
        var later = new TaskDialogButton("Later");
        var downloadPage = new TaskDialogButton("Download page");
        page.Buttons.Add(install);
        page.Buttons.Add(skip);
        page.Buttons.Add(later);
        page.Buttons.Add(downloadPage);

        TaskDialogButton result;
        try { result = TaskDialog.ShowDialog(page); }
        catch (Exception ex) { Core.Log.Ex("UpdateChecker.ShowDialog", ex); return; }

        if (page.Verification.Checked) UpdateChecker.DisableForever();
        if (result == downloadPage)
            OpenReleasePage(info.ReleaseUrl);
        else if (result == skip)
        {
            UpdateChecker.SkipTag(info.Tag);
            Core.Log.Write($"UpdateChecker: skipped version {info.Tag}");
        }
        else if (result == install)
            await InstallUpdateAsync(info);
    }

    private static void OpenReleasePage(string url)
    {
        if (!ShellLauncher.TryLaunch(url))
            ShowLaunchError("Could not open the release page",
                "LaptopedWM could not open the browser through the Windows shell.\n\n" + url);
    }

    private static void ShowLaunchError(string heading, string detail)
    {
        var page = new TaskDialogPage
        {
            Caption = "LaptopedWM",
            Heading = heading,
            Text = detail,
            Icon = TaskDialogIcon.Error,
        };
        page.Buttons.Add(new TaskDialogButton("OK"));
        page.Created += (_, _) => BringTaskDialogToFront(page);
        try { TaskDialog.ShowDialog(page); }
        catch (Exception ex) { Core.Log.Ex("ShowLaunchError", ex); }
    }

    private async Task InstallUpdateAsync(UpdateInfo info)
    {
        string dest = UpdateChecker.NewUpdateDownloadPath();

        using var dlg = new UpdateDownloadDialog(info.Tag);
        using var cts = new System.Threading.CancellationTokenSource();
        dlg.CancelRequested += () => cts.Cancel();
        dlg.Show();

        string expectedSha;
        try
        {
            var progress = new Progress<double>(dlg.SetProgress);
            expectedSha = await UpdateChecker.DownloadUpdateAsync(info, dest, progress, cts.Token);
        }
        catch (OperationCanceledException)
        {
            dlg.Finish();
            return;
        }
        catch (Exception ex)
        {
            dlg.Finish();
            Core.Log.Ex("UpdateChecker.DownloadUpdate", ex);
            ShowUpdateError($"The update could not be downloaded or verified.\n\n{ex.Message}", info.ReleaseUrl);
            return;
        }

        dlg.Finish();

        string? target = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(target) || !File.Exists(target))
        {
            ShowUpdateError("Could not locate the running LaptopedWM.exe, so the update cannot be applied automatically.", info.ReleaseUrl);
            return;
        }

        if (!UpdateInstaller.StartHelper(dest, target, Environment.ProcessId, expectedSha))
        {
            ShowUpdateError("The update was downloaded and verified, but the updater helper could not be started.", info.ReleaseUrl);
            return;
        }

        Core.Log.Write($"UpdateChecker: handed off {info.Tag} to update helper; exiting for restart");
        ExitApplication();
    }

    /// <summary>
    /// Brings a TaskDialog above the currently active window. The update check runs from a tray
    /// app with no visible main window, so without this the prompt can open behind the user's
    /// current app and look like it never appeared.
    /// </summary>
    private static void BringTaskDialogToFront(TaskDialogPage page)
    {
        try
        {
            IntPtr h = page.BoundDialog?.Handle ?? IntPtr.Zero;
            if (h == IntPtr.Zero) return;
            NativeMethods.SetWindowPos(h, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_SHOWWINDOW);
            NativeMethods.ShowWindow(h, NativeMethods.SW_SHOW);
            NativeMethods.BringWindowToTop(h);
            NativeMethods.SetForegroundWindow(h);
        }
        catch (Exception ex) { Core.Log.Ex("UpdateChecker.BringToFront", ex); }
    }

    private void ExitApplication()
    {
        if (Interlocked.Exchange(ref _exitRequested, 1) != 0) return;
        Core.Log.Write("exit: requested");
        try { _promotedKeepOnHide = false; HandlePromotionOnHide(); } catch { }

        // Remove every LaptopedWM window from the screen before any cleanup. If the overlay is
        // open it is full-screen topmost; leaving it alive during shutdown looks like the desktop
        // froze and leaves no tray icon to recover with.
        try
        {
            foreach (Form form in Application.OpenForms.Cast<Form>().ToArray())
            {
                try { form.TopMost = false; form.Hide(); } catch { }
            }
            TopMost = false;
            Hide();
        }
        catch (Exception ex) { Core.Log.Ex("exit: hide windows", ex); }

        try { _tray.Visible = false; } catch { }
        try { SetDesktopIconsHidden(false); } catch { }
        try { SystemTouchpadSettings.Restore(); } catch (Exception ex) { Core.Log.Ex("exit: restore touchpad", ex); }

        // Safety net: if any cleanup below stalls, kill the process anyway. Never rely on a
        // graceful WinForms/D3D/WGC teardown here; it can leave a stray process holding the
        // single-instance mutex and (when the overlay is visible) a stuck topmost window.
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(2000);
            try { SystemTouchpadSettings.Restore(); } catch { }
            try { NativeMethods.TerminateProcess(NativeMethods.GetCurrentProcess(), 0); } catch { }
        })
        {
            IsBackground = true,
            Name = "LaptopedWM exit watchdog",
        };
        watchdog.Start();

        try
        {
            _drawSaveDebounce.Flush();
            _widgetSaveDebounce.Flush();
            LayoutStore.Save(SavedPositions);
            SizeStore.Save(SavedSizes);
            DesktopShelfStore.Save(SavedShelfPositions);
            PinStore.Save(_pins);
            DrawStore.Save(_strokes);
            SaveWorkspaces();
            WidgetStore.Save(_widgets);
            StandInStore.Save(_standIns);
        }
        catch (Exception ex) { Core.Log.Ex("exit: save state", ex); }
        try { _media.Dispose(); } catch { }
        try { DisposeTouchpad(); } catch { }
        try { DisposeRawTouchpad(); } catch { }
        try { _hook.Dispose(); } catch { }
        try { _tray.Dispose(); } catch { }

        Core.Log.Write("exit: terminating process");
        if (!NativeMethods.TerminateProcess(NativeMethods.GetCurrentProcess(), 0))
        {
            Core.Log.Write("exit: TerminateProcess failed; falling back to Environment.Exit");
            Environment.Exit(0);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel) ExitApplication();
    }

    private static void ShowUpdateError(string message, string releaseUrl)
    {
        var page = new TaskDialogPage
        {
            Caption = "LaptopedWM",
            Heading = "Update failed",
            Text = message,
            Icon = TaskDialogIcon.Error,
        };
        var download = new TaskDialogButton("Open download page");
        page.Buttons.Add(download);
        page.Buttons.Add(new TaskDialogButton("Close"));
        page.Created += (_, _) => BringTaskDialogToFront(page);
        TaskDialogButton result;
        try { result = TaskDialog.ShowDialog(page); }
        catch (Exception ex) { Core.Log.Ex("UpdateChecker.ShowErrorDialog", ex); return; }
        if (result == download) OpenReleasePage(releaseUrl);
    }

    private static System.Drawing.Icon? LoadAppIcon()
    {
        try
        {
            string? path = Environment.ProcessPath;
            return path != null ? System.Drawing.Icon.ExtractAssociatedIcon(path) : null;
        }
        catch { return null; }
    }

    protected override CreateParams CreateParams
    {
        get
        {

            const int WS_EX_TOOLWINDOW = 0x00000080;
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {

    }

    private Func<IntPtr, Vortice.Direct2D1.ID2D1Bitmap?>? _bitmapProvider;

    private void EnsureRenderer()
    {
        if (_renderer == null)
        {
            _renderer = new Renderer(Handle, ClientSize.Width, ClientSize.Height, AppTheme);
            _renderer.UseDwmThumbnails = _useDwmThumbnails;
            _renderer.ContentFadeProvider = h => _captures?.GetContentFade(h) ?? 1f;
            _renderer.IconProvider = it => _captures?.GetIcon(it);
            _renderer.SnapshotProvider = it => _captures?.GetSnapshot(it);
            _renderer.OnDeviceLost += () =>
            {
                // CaptureManager holds raw pointers to the lost device/context; drop it so the
                // providers stop handing old-device bitmaps to the rebuilt renderer.
                _captures?.Dispose();
                _captures = null;
            };
            _renderer.OnDeviceRecovered += () => PostToUi(() =>
            {
                if (_renderer == null || !_open || _captures != null || !CaptureManager.IsSupported) return;
                _captures = new CaptureManager(_renderer.D3DDevice, _renderer.D3DContext, _renderer.D2D);
                _captures.SetFullRateWindows(_fullRateHwnds);
                ApplyPreviewScale();
                SyncWallpaper();
                if (_useDwmThumbnails)
                {
                    // Tiles are DWM thumbnails; do not recreate per-window WGC sessions.
                    _captures.PauseAll();
                }
                else if (_pauseCapturesForFullscreen) _captures.PauseAll();
                else
                {
                    _captures.Sync(_allWindows);
                    _captures.RefreshAll();
                    _captures.ResetHeal();
                    _captures.Update();
                    _captures.Update();
                    _captures.ResumeWallpaper();
                }
            });
        }
        _bitmapProvider ??= h => _captures?.GetBitmap(h);
    }

    private readonly HashSet<IntPtr> _closed = new();

    private float _rescanT;
    private float _captureT;
    private float _warmup;
    private HashSet<IntPtr> _lastScanHwnds = new();
    // Every window handle seen in any scan (current desktop and the other-desktop shelf), so a
    // window that merely appears after a desktop switch or unminimize is not mistaken for a
    // freshly opened one by AdoptNewWindows.
    private readonly HashSet<IntPtr> _seenHwnds = new();
    private bool _pauseCapturesForFullscreen;
    private bool _shaderPausedLogged;
    private readonly HashSet<IntPtr> _fullRateHwnds = new();
    private Rectangle _overlayMonitorBounds = Rectangle.Empty;
    private IntPtr _overlayAnchorHwnd;

    /// <summary>True when the window's app is in the full-rate preview exceptions list.</summary>
    private static bool IsFullRateWindow(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && AppTheme.IsFullRateApp(WindowScanner.ProcessNameForWindow(hwnd));

    /// <summary>Recomputes which captured windows belong to full-rate apps and applies the
    /// 60 fps / full-resolution override to the capture manager.</summary>
    private void RefreshFullRateWindows()
    {
        _fullRateHwnds.Clear();
        // DWM thumbnails draw the tiles; the WGC captures only feed fallback previews and
        // snapshots at a low cadence, so no app needs a 60 fps capture there.
        if (!_useDwmThumbnails && AppTheme.FullRatePreviewApps.Count > 0)
            foreach (var it in _allWindows)
            {
                // Minimized windows are not rendered live; skip them so they do not keep the
                // overlay polling at 60 Hz. AppKey already starts with the normalized process name,
                // avoiding an OpenProcess call per window.
                if (it.IsMinimized) continue;
                string appKey = it.AppKey;
                int sep = appKey.IndexOf('|');
                string processName = sep > 0 ? appKey[..sep] : appKey;
                if (AppTheme.IsFullRateApp(processName)) _fullRateHwnds.Add(it.Hwnd);
            }
        _captures?.SetFullRateWindows(_fullRateHwnds);
    }

    private List<WindowItem> _allWindows = new();

    private static int MruRank(IntPtr h)
    {
        int i = Mru.IndexOf(h);
        return i < 0 ? int.MaxValue : i;
    }

    /// <summary>Each window gets its own tile: multi-instance apps are no longer collapsed into one stack.</summary>
    private static List<WindowItem> UngroupWindows(List<WindowItem> items)
    {
        foreach (WindowItem it in items)
        {
            it.StackCount = 1;
            it.StackHwnds = new List<IntPtr> { it.Hwnd };
        }
        return items;
    }

    private void BuildItems()
    {
        var raw = WindowScanner.Scan(Handle, sizeCache: SavedSizes);
        if (_closed.Count > 0) raw.RemoveAll(it => _closed.Contains(it.Hwnd));
        _lastScanHwnds = raw.Select(r => r.Hwnd).ToHashSet();
        _seenHwnds.RemoveWhere(h => !NativeMethods.IsWindow(h));
        foreach (WindowItem r in raw) _seenHwnds.Add(r.Hwnd);
        _allWindows = new List<WindowItem>(raw);

        if (_drillApp != null)
        {
            var sub = raw.FindAll(it => it.AppKey == _drillApp);

            if (sub.Count >= 1)
            {
                sub.Sort((a, b) => MruRank(a.Hwnd).CompareTo(MruRank(b.Hwnd)));
                ArrangeGrid(sub, _drillCenter);
                _items = sub;
                return;
            }
            _drillApp = null;
        }

        _items = UngroupWindows(raw);
        // A window whose HWND is new (app restarted) inherits the position its desktop+app
        // predecessor had; older versions only stored per-HWND or bare AppKey keys.
        foreach (var it in _items)
            if (!SavedPositions.ContainsKey(it.LayoutKey))
            {
                if (SavedPositions.TryGetValue(it.StableKey, out Vector2 stable)) SavedPositions[it.LayoutKey] = stable;
                else if (SavedPositions.TryGetValue(it.AppKey, out Vector2 legacy)) SavedPositions[it.LayoutKey] = legacy;
            }
        LayoutManager.Arrange(_items, SavedPositions, PinBoxes(null));
        foreach (var it in _items)
            if (!it.IsOtherDesktop) SavedPositions[it.StableKey] = it.WorldPos;

        var scanRank = new Dictionary<IntPtr, int>(raw.Count);
        for (int i = 0; i < raw.Count; i++) scanRank[raw[i].Hwnd] = i;
        int Rank(WindowItem it)
        {
            int mru = int.MaxValue, scan = int.MaxValue;
            foreach (var h in it.StackHwnds)
            {
                int m = Mru.IndexOf(h);
                if (m >= 0 && m < mru) mru = m;
                int s = scanRank.GetValueOrDefault(h, int.MaxValue);
                if (s < scan) scan = s;
            }
            return mru != int.MaxValue ? mru : Mru.Count + scan;
        }
        _items = _items.OrderBy(Rank).ToList();

        // Other virtual desktops are shown as a compact shelf of snapshot/icon previews to the
        // right of the current canvas, with one labelled group per desktop. They are selectable
        // like normal tiles, but have no live capture session (WGC cannot capture cloaked windows).
        List<WindowItem> otherItems = BuildOtherDesktopItems(WindowScanner.ScanOtherDesktops(Handle));
        if (otherItems.Count > 0) _items.AddRange(otherItems);

        SyncWorkspaces();
        RefreshFullRateWindows();
    }

    private List<WindowItem> BuildOtherDesktopItems(List<WindowItem> otherRaw)
    {
        var result = new List<WindowItem>();
        if (otherRaw.Count == 0) return result;
        foreach (WindowItem o in otherRaw) _seenHwnds.Add(o.Hwnd);

        var groups = otherRaw
            .GroupBy(it => it.DesktopId ?? Guid.Empty)
            .OrderBy(g => g.Min(it => it.DesktopIndex < 0 ? int.MaxValue : it.DesktopIndex))
            .Select(g =>
            {
                var stacked = UngroupWindows(g.ToList());
                foreach (var it in stacked) DesktopShelf.SizeTile(it);
                return stacked;
            })
            .ToList();

        DesktopShelf.PlaceGroups(groups, _items, SavedShelfPositions);
        foreach (var group in groups) result.AddRange(group);
        return result;
    }

    private List<(Vector2 pos, Vector2 size)> Obstacles(object? exclude)
    {
        var list = new List<(Vector2, Vector2)>();
        foreach (var it in _items) if (!ReferenceEquals(it, exclude)) list.Add((it.WorldPos, it.WorldSize));
        foreach (var p in _visiblePins) if (!ReferenceEquals(p, exclude)) list.Add((p.Pos, p.SizeV));
        foreach (var w in _visibleWidgets) if (!ReferenceEquals(w, exclude)) list.Add((w.Pos, w.SizeV));
        foreach (var s in _visibleStandIns) if (!ReferenceEquals(s, exclude)) list.Add((s.Pos, s.SizeV));
        return list;
    }

    private List<(Vector2 pos, Vector2 size)> PinBoxes(object? exclude)
    {
        var list = new List<(Vector2, Vector2)>();
        foreach (var p in _visiblePins) if (!ReferenceEquals(p, exclude)) list.Add((p.Pos, p.SizeV));
        foreach (var w in _visibleWidgets) if (!ReferenceEquals(w, exclude)) list.Add((w.Pos, w.SizeV));
        foreach (var s in _visibleStandIns) if (!ReferenceEquals(s, exclude)) list.Add((s.Pos, s.SizeV));
        return list;
    }

    private static void ArrangeGrid(List<WindowItem> items, Vector2 center)
    {
        int n = items.Count;
        if (n == 0) return;

        float cw = 0, ch = 0;
        foreach (var it in items) { cw = MathF.Max(cw, it.WorldSize.X); ch = MathF.Max(ch, it.WorldSize.Y); }
        float gap = LayoutManager.Gap;
        int cols = (int)MathF.Ceiling(MathF.Sqrt(n));
        int rows = (int)MathF.Ceiling(n / (float)cols);
        float totalH = rows * ch + (rows - 1) * gap;
        float y0 = center.Y - totalH * 0.5f;

        int idx = 0;
        for (int r = 0; r < rows && idx < n; r++)
        {
            int inRow = Math.Min(cols, n - idx);
            float totalW = inRow * cw + (inRow - 1) * gap;
            float x0 = center.X - totalW * 0.5f;
            float cellTop = y0 + r * (ch + gap);
            for (int c = 0; c < inRow; c++)
            {
                var it = items[idx++];
                float cellCx = x0 + c * (cw + gap) + cw * 0.5f;
                float cellCy = cellTop + ch * 0.5f;
                it.WorldPos = new Vector2(cellCx - it.WorldSize.X * 0.5f, cellCy - it.WorldSize.Y * 0.5f);
            }
        }
    }

    private Vector2 _drillReturnCenter;
    private float _drillReturnZoom;
    private Vector2 _drillCenter;

    private void EnterDrill(string appKey)
    {

        var stack = _items.FirstOrDefault(it => it.AppKey == appKey);
        _drillReturnCenter = _camera.TargetCenter;
        _drillReturnZoom = _camera.TargetZoom;
        _drillCenter = stack?.WorldCenter ?? _camera.TargetCenter;

        _drillApp = appKey;
        _tileDrag = -1;
        _tileDragMoved = false;
        _tileDragClickable = false;
        _dragCluster = null;
        _hoverIndex = -1;
        _hoverClose = false;
        BuildItems();
        _captures?.Sync(_allWindows);
        _selected = _items.Count > 0 ? 0 : -1;
        if (_items.Count > 0)
        {

            _camera.FitAll(_items, animate: false);
            Vector2 fitCenter = _camera.Center;
            float fitZoom = _camera.Zoom;
            _camera.SnapTo(_drillReturnCenter, _drillReturnZoom);
            _camera.TweenTo(fitCenter, fitZoom, 0.44f, easeOut: true);
            _opening = true;
            _openElapsed = 0f;
        }
    }

    private void PromoteToCanvas(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        _promoted.Add(hwnd);
        ExitDrill();
    }

    private void RearrangeAll()
    {
        _drillApp = null;
        var before = LayoutOps.Snapshot(_items);

        foreach (var it in _items)
        {
            if (it.IsOtherDesktop) continue;
            SavedPositions.Remove(it.LayoutKey);
            SavedPositions.Remove(it.StableKey);
            if (it.LayoutKey != it.AppKey) SavedPositions.Remove(it.AppKey);
        }
        BuildItems();
        _captures?.Sync(_allWindows);
        _selected = _items.Count > 0 ? 0 : -1;
        _camera.FitAll(_items, animate: true);
        _layoutHistory.Push(before, LayoutOps.Snapshot(_items));
    }

    private void UndoLayout() => ApplyLayoutHistory(undo: true);
    private void RedoLayout() => ApplyLayoutHistory(undo: false);

    private void ApplyLayoutHistory(bool undo)
    {
        Dictionary<IntPtr, Vector2>? state;
        bool ok = undo ? _layoutHistory.Undo(out state) : _layoutHistory.Redo(out state);
        if (!ok || state == null) return;
        bool changed = false;
        foreach (var it in _items)
        {
            if (it.IsOtherDesktop || !state.TryGetValue(it.Hwnd, out Vector2 pos)) continue;
            it.WorldPos = pos;
            it.Sliding = false;
            Remember(it);
            changed = true;
        }
        if (changed) Invalidate();
    }

    private void SnapTileToGrid(WindowItem it)
    {
        if (it.IsOtherDesktop) return;
        var before = LayoutOps.Snapshot(_items);
        it.Sliding = false;
        it.WorldPos = Collision.Resolve(LayoutOps.Snap(it.WorldPos), it.WorldSize, Obstacles(it), 12f);
        Remember(it);
        _layoutHistory.Push(before, LayoutOps.Snapshot(_items));
    }

    private void SnapAllToGrid()
    {
        var before = LayoutOps.Snapshot(_items);
        var placed = new List<(Vector2 pos, Vector2 size)>();
        var pins = PinBoxes(null);
        foreach (var it in _items)
        {
            if (it.IsOtherDesktop) continue;
            it.Sliding = false;
            var obstacles = new List<(Vector2 pos, Vector2 size)>(placed);
            obstacles.AddRange(pins);
            it.WorldPos = Collision.Resolve(LayoutOps.Snap(it.WorldPos), it.WorldSize, obstacles, 12f);
            placed.Add((it.WorldPos, it.WorldSize));
            Remember(it);
        }
        _layoutHistory.Push(before, LayoutOps.Snapshot(_items));
        Invalidate();
    }

    private Pin? _resizing;
    private bool _pinResizeDrag;

    private void PasteAt(Point screen)
    {
        try
        {
            if (!Clipboard.ContainsImage()) return;
            using var img = Clipboard.GetImage();
            if (img == null) return;
            string? file = PinStore.SaveImage(img);
            if (file == null) return;

            float w = img.Width, h = img.Height;
            float scale = MathF.Min(1f, 520f / MathF.Max(w, h));
            w *= scale; h *= scale;
            Vector2 wp = _camera.ScreenToWorld(new Vector2(screen.X, screen.Y));
            var p0 = Collision.Resolve(new Vector2(wp.X - w * 0.5f, wp.Y - h * 0.5f), new Vector2(w, h), Obstacles(null), 10f);
            _pins.Add(new Pin { Kind = PinKind.Image, ImageFile = file, DesktopId = CurrentDesktopKey(), X = p0.X, Y = p0.Y, W = w, H = h });
            if (!string.IsNullOrEmpty(_pins[^1].DesktopId) && _pins[^1].DesktopId == CurrentDesktopKey())
                _visiblePins.Add(_pins[^1]);
            PinStore.Save(_pins);
        }
        catch (Exception ex) { Core.Log.Ex("PasteAt", ex); }
    }

    private void NewNoteAt(Point screen)
    {
        float w = 240f, h = 180f;
        Vector2 wp = _camera.ScreenToWorld(new Vector2(screen.X, screen.Y));
        var p0 = Collision.Resolve(new Vector2(wp.X - w * 0.5f, wp.Y - h * 0.5f), new Vector2(w, h), Obstacles(null), 10f);
        var note = new Pin { Kind = PinKind.Note, DesktopId = CurrentDesktopKey(), X = p0.X, Y = p0.Y, W = w, H = h };
        _pins.Add(note);
        if (string.IsNullOrEmpty(note.DesktopId) || note.DesktopId == CurrentDesktopKey())
            _visiblePins.Add(note);
        _editingPin = note;
        _resizing = null;
        PinStore.Save(_pins);
    }

    private void ToggleDraw()
    {
        _draw.Active = !_draw.Active;
        if (!_draw.Active) { _drawing = null; _erasing = false; _drawPanning = false; }
        _editingPin = null;
    }

    private void UpdateButtonHover(Point p)
    {
        bool oldToggle = _draw.HoverToggle;
        int oldButton = _draw.HoverButton;
        if (!AppTheme.ShowPaintButton) { _draw.HoverToggle = false; _draw.HoverButton = -1; }
        else
        {
            _draw.HoverToggle = _renderer != null && _renderer.DrawToggleRect.Contains(p);
            _draw.HoverButton = -1;
            if (_draw.Active && _renderer != null)
                for (int i = 0; i < Render.Renderer.ToolButtonCount; i++)
                    if (_renderer.ToolButtonRect(i).Contains(p)) { _draw.HoverButton = i; break; }
        }
        if (oldToggle != _draw.HoverToggle || oldButton != _draw.HoverButton) _renderDirty = true;
    }

    private void ToolbarClick(int i)
    {
        if (i < 6) { _draw.Tool = (DrawTool)i; return; }
        if (i == 6)
        {
            using var dlg = new ColorDialog { Color = FromRgb(_draw.Color), FullOpen = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) _draw.Color = ToRgb(dlg.Color);
            return;
        }

        _drawSizeIdx = (_drawSizeIdx + 1) % DrawSizes.Length;
        _draw.Size = DrawSizes[_drawSizeIdx];
    }

    private Stroke NewStroke()
    {
        var kind = _draw.Tool switch
        {
            DrawTool.Line => StrokeKind.Line,
            DrawTool.Rect => StrokeKind.Rect,
            DrawTool.Ellipse => StrokeKind.Ellipse,
            _ => StrokeKind.Free,
        };
        return new Stroke { Kind = kind, Color = _draw.Color, Thickness = _draw.Size };
    }

    private void HandleDrawDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && _renderer != null)
            for (int i = 0; i < Render.Renderer.ToolButtonCount; i++)
                if (_renderer.ToolButtonRect(i).Contains(e.Location)) { ToolbarClick(i); return; }

        if (e.Button == MouseButtons.Right) { _drawPanning = true; _lastMouse = e.Location; return; }
        if (e.Button != MouseButtons.Left) return;

        Vector2 wp = _camera.ScreenToWorld(new Vector2(e.X, e.Y));
        switch (_draw.Tool)
        {
            case DrawTool.Fill: FillAt(wp); break;
            case DrawTool.Eraser: _erasing = true; EraseAt(wp); break;
            default:
                _drawing = NewStroke();
                _drawing.Add(wp);
                if (_draw.Tool != DrawTool.Pen) _drawing.Add(wp);
                break;
        }
        _lastMouse = e.Location;
    }

    private void HandleDrawMove(MouseEventArgs e)
    {
        if (_drawPanning)
        {
            _camera.PanByScreen(new Vector2(e.X - _lastMouse.X, e.Y - _lastMouse.Y));
            _lastMouse = e.Location;
            return;
        }
        Vector2 wp = _camera.ScreenToWorld(new Vector2(e.X, e.Y));
        if (_drawing != null)
        {
            if (_drawing.Kind == StrokeKind.Free) _drawing.Add(wp);
            else { _drawing.Pts[2] = wp.X; _drawing.Pts[3] = wp.Y; }
        }
        else if (_erasing) EraseAt(wp);
        _lastMouse = e.Location;
    }

    private void HandleDrawUp()
    {
        if (_drawPanning) { _drawPanning = false; return; }
        if (_erasing) { _erasing = false; _drawSaveDebounce.Schedule(); return; }
        if (_drawing == null) return;

        Stroke s = _drawing; _drawing = null;
        var (_, _, w, h) = s.Bounds();
        bool keep = s.Kind == StrokeKind.Free ? s.Count >= 2 : (w > 2f || h > 2f);
        if (keep) { _strokes.Add(s); _drawSaveDebounce.Schedule(); }
    }

    private void FillAt(Vector2 wp)
    {

        for (int i = _strokes.Count - 1; i >= 0; i--)
            if (_strokes[i].EnclosesPoint(wp)) { _strokes[i].Fill = _draw.Color; _drawSaveDebounce.Schedule(); return; }
    }

    private void EraseAt(Vector2 wp)
    {
        float r = MathF.Max(10f, _draw.Size * 2.5f) / MathF.Max(_camera.Zoom, 0.001f);
        _strokes.RemoveAll(s => StrokeNear(s, wp, r));
    }

    private static bool StrokeNear(Stroke s, Vector2 p, float r)
    {
        if (s.Kind is StrokeKind.Free or StrokeKind.Line)
        {
            for (int i = 0; i < s.Count; i++)
                if (Vector2.Distance(s.At(i), p) < r) return true;
            return false;
        }
        var (x, y, w, h) = s.Bounds();
        return p.X >= x - r && p.X <= x + w + r && p.Y >= y - r && p.Y <= y + h + r;
    }

    private static System.Drawing.Color FromRgb(int rgb) =>
        System.Drawing.Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    private static int ToRgb(System.Drawing.Color c) => (c.R << 16) | (c.G << 8) | c.B;

    private void GrowNoteIfNeeded(Pin note)
    {
        if (_renderer == null || note.Kind != PinKind.Note) return;
        const float pad = 12f;
        string measured = note == _editingPin ? note.Text + "|" : note.Text;
        float textH = _renderer.MeasureNoteTextHeight(measured, note.W - 2f * pad);
        float needed = textH + 2f * pad;
        if (needed > note.H) note.H = needed;
    }

    private void ShowPinMenu(Point p, Pin pin)
    {
        var menu = new ContextMenuStrip
        {
            BackColor = System.Drawing.Color.FromArgb(28, 30, 36),
            ForeColor = System.Drawing.Color.White,
            ShowImageMargin = false,
            Font = new System.Drawing.Font("Segoe UI", 9f),
        };
        if (pin.Kind == PinKind.Note)
            menu.Items.Add("Edit note", null, (_, _) => { _editingPin = pin; _resizing = null; });
        menu.Items.Add(pin.Locked ? "Unpin (allow moving)" : "Pin (lock in place)", null,
            (_, _) => { pin.Locked = !pin.Locked; if (pin.Locked) _resizing = null; PinStore.Save(_pins); });
        if (!pin.Locked)
            menu.Items.Add(_resizing == pin ? "Done resizing" : "Resize", null,
                (_, _) => { _resizing = _resizing == pin ? null : pin; _editingPin = null; });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Remove", null, (_, _) => RemovePin(pin));
        menu.Show(this, p);
    }

    private void ShowCanvasMenu(Point p)
    {
        var menu = new ContextMenuStrip
        {
            BackColor = System.Drawing.Color.FromArgb(28, 30, 36),
            ForeColor = System.Drawing.Color.White,
            ShowImageMargin = false,
            Font = new System.Drawing.Font("Segoe UI", 9f),
        };
        menu.Items.Add("Add note here", null, (_, _) => NewNoteAt(p));
        if (AppTheme.WidgetsEnabled)
        {
            var addWidget = new ToolStripMenuItem("Add widget");
            addWidget.DropDownItems.Add("Clock & battery", null, (_, _) => AddWidget(WidgetKind.ClockBattery, p));
            addWidget.DropDownItems.Add("Media", null, (_, _) => AddWidget(WidgetKind.Media, p));
            addWidget.DropDownItems.Add("Checklist", null, (_, _) => AddWidget(WidgetKind.Checklist, p));
            addWidget.DropDownItems.Add("Quick launch", null, (_, _) => AddWidget(WidgetKind.QuickLaunch, p));
            menu.Items.Add(addWidget);
        }
        menu.Items.Add("Snap all tiles to grid", null, (_, _) => SnapAllToGrid());
        var paste = (ToolStripMenuItem)menu.Items.Add("Paste image here", null, (_, _) => PasteAt(p));
        bool hasImg = false;
        try { hasImg = Clipboard.ContainsImage(); } catch { }
        paste.Enabled = hasImg;
        menu.Items.Add(new ToolStripSeparator());
        AddBookmarkSaveItems(menu);
        menu.Show(this, p);
    }

    private void RemovePin(Pin pin)
    {
        if (pin.Kind == PinKind.Image && pin.OlderThan(TimeSpan.FromHours(12)))
        {
            var r = MessageBox.Show(this,
                "This image has been pinned for over 12 hours. Remove it?",
                "Remove pinned image", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return;
        }
        _pins.Remove(pin);
        _visiblePins.Remove(pin);
        if (pin.Kind == PinKind.Image) PinStore.DeleteImage(pin.ImageFile);
        if (_editingPin == pin) _editingPin = null;
        _hoverPin = -1; _hoverPinClose = false;
        PinStore.Save(_pins);
    }

    private string CurrentDesktopKey() =>
        VirtualDesktop.ReadDesktopOrder().current?.ToString("N") ?? "";

    private void RefreshVisibleWidgets()
    {
        _visibleWidgets.Clear();
        _hoverWidget = -1;
        if (!AppTheme.WidgetsEnabled) return;
        string key = CurrentDesktopKey();
        bool changed = false;
        foreach (var w in _widgets)
        {
            // Legacy widgets without a desktop belong to the desktop they are first seen on.
            if (string.IsNullOrEmpty(w.DesktopId)) { w.DesktopId = key; changed = true; }
            if (w.DesktopId == key) _visibleWidgets.Add(w);
        }
        if (changed) WidgetStore.Save(_widgets);
        if (_visibleWidgets.Any(w => w.Kind == WidgetKind.Media))
            _media.Start();
    }

    private void RefreshVisiblePins()
    {
        _visiblePins.Clear();
        _hoverPin = -1;
        _hoverPinClose = false;
        string key = CurrentDesktopKey();
        bool changed = false;
        foreach (var p in _pins)
        {
            // Legacy pins without a desktop are assigned to the desktop they are first seen on.
            if (string.IsNullOrEmpty(p.DesktopId)) { p.DesktopId = key; changed = true; }
            if (p.DesktopId == key) _visiblePins.Add(p);
        }
        if (changed) PinStore.Save(_pins);
        if (_editingPin != null && !_visiblePins.Contains(_editingPin)) _editingPin = null;
        if (_resizing != null && !_visiblePins.Contains(_resizing)) _resizing = null;
    }

    private void RefreshVisibleStandIns()
    {
        _visibleStandIns.Clear();
        _hoverStandIn = -1;
        string key = CurrentDesktopKey();
        bool changed = false;
        foreach (var s in _standIns)
        {
            if (string.IsNullOrEmpty(s.DesktopId)) { s.DesktopId = key; changed = true; }
            if (s.DesktopId == key) _visibleStandIns.Add(s);
        }
        if (changed) StandInStore.Save(_standIns);
    }

    private int StandInHit(Point screen)
    {
        if (Drilled || _visibleStandIns.Count == 0) return -1;
        Vector2 world = _camera.ScreenToWorld(new Vector2(screen.X, screen.Y));
        for (int i = _visibleStandIns.Count - 1; i >= 0; i--)
            if (_visibleStandIns[i].Contains(world)) return i;
        return -1;
    }

    private void UpdateStandInHover(Point p)
    {
        int h = StandInHit(p);
        if (h != _hoverStandIn) { _hoverStandIn = h; _renderDirty = true; }
    }

    private void ShowStandInMenu(Point p, StandIn s)
    {
        var menu = new ContextMenuStrip
        {
            BackColor = Color.FromArgb(28, 30, 36),
            ForeColor = Color.White,
            ShowImageMargin = false,
            Font = new Font("Segoe UI", 9f),
        };
        var reopen = new ToolStripMenuItem(s.Launching ? "Launching…" : "Reopen", null, (_, _) => LaunchStandIn(s));
        reopen.Enabled = !s.Launching && !string.IsNullOrWhiteSpace(s.ExePath);
        menu.Items.Add(reopen);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Remove stand-in", null, (_, _) => RemoveStandIn(s));
        menu.Show(this, p);
    }

    private void RemoveStandIn(StandIn s)
    {
        _standIns.Remove(s);
        _visibleStandIns.Remove(s);
        _launchingStandIns.RemoveAll(l => ReferenceEquals(l.Data, s));
        if (_standInDrag >= 0) _standInDrag = -1;
        StandInStore.Save(_standIns);
        Invalidate();
    }

    private void SuspendTile(WindowItem it)
    {
        if (it.IsOtherDesktop || it.Hwnd == IntPtr.Zero) return;
        string exe = NativeMethods.ProcessPath(it.Hwnd) ?? "";
        if (string.IsNullOrWhiteSpace(exe))
        {
            ShowTutorialBalloon("LaptopedWM", "This window cannot be reopened automatically.");
            return;
        }
        if (_pendingSuspends.Any(p => p.Hwnd == it.Hwnd)) return;

        var data = new StandIn
        {
            AppKey = it.AppKey,
            Title = it.Title,
            ExePath = exe,
            DesktopId = CurrentDesktopKey(),
            X = it.WorldPos.X,
            Y = it.WorldPos.Y,
            W = MathF.Max(StandIn.MinWidth, it.WorldSize.X),
            H = MathF.Max(StandIn.MinHeight, it.WorldSize.Y),
            Elevated = NativeMethods.IsProcessElevated(it.Hwnd),
        };
        _pendingSuspends.Add(new PendingSuspend { Hwnd = it.Hwnd, Data = data, StartTicks = _clock.ElapsedTicks });
        NativeMethods.PostMessage(it.Hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    private void LaunchStandIn(StandIn s)
    {
        if (s.Launching) return;
        if (string.IsNullOrWhiteSpace(s.ExePath) || !File.Exists(s.ExePath))
        {
            ShowTutorialBalloon("LaptopedWM", "Could not find the app to reopen.");
            return;
        }
        if (!ShellLauncher.TryLaunch(s.ExePath, null, Path.GetDirectoryName(s.ExePath),
                s.Elevated ? "runas" : "open"))
        {
            s.Launching = false;
            ShowLaunchError("Could not reopen " + s.Title,
                "LaptopedWM could not launch this app through the Windows shell.\n\n" + s.ExePath);
            Invalidate();
            return;
        }
        s.Launching = true;
        _launchingStandIns.Add(new LaunchingStandIn
        {
            Data = s,
            Pid = -1,
            StartTicks = _clock.ElapsedTicks,
            Before = new HashSet<IntPtr>(_lastScanHwnds),
        });
        Invalidate();
    }

    private void PollStandIns()
    {
        if (_pendingSuspends.Count > 0)
        {
            long now = _clock.ElapsedTicks;
            for (int i = _pendingSuspends.Count - 1; i >= 0; i--)
            {
                PendingSuspend p = _pendingSuspends[i];
                bool gone = !NativeMethods.IsWindow(p.Hwnd) || !NativeMethods.IsWindowVisible(p.Hwnd) ||
                    !_lastScanHwnds.Contains(p.Hwnd);
                double elapsedMs = (now - p.StartTicks) * 1000.0 / Stopwatch.Frequency;
                if (gone)
                {
                    _pendingSuspends.RemoveAt(i);
                    _standIns.Add(p.Data);
                    StandInStore.Save(_standIns);
                    RefreshVisibleStandIns();
                    Invalidate();
                }
                else if (elapsedMs > 12000)
                {
                    _pendingSuspends.RemoveAt(i);
                    ShowTutorialBalloon("LaptopedWM", "The window did not close.");
                }
            }
        }

        if (_launchingStandIns.Count > 0)
        {
            long now = _clock.ElapsedTicks;
            for (int i = _launchingStandIns.Count - 1; i >= 0; i--)
            {
                LaunchingStandIn l = _launchingStandIns[i];
                WindowItem? match = null;
                if (l.Pid > 0)
                    match = _items.FirstOrDefault(it => !it.IsOtherDesktop &&
                        WindowScanner.ProcessIdOf(it.Hwnd) == l.Pid);
                if (match == null)
                    match = _items.FirstOrDefault(it => !it.IsOtherDesktop &&
                        it.AppKey == l.Data.AppKey && !l.Before.Contains(it.Hwnd));
                if (match != null)
                {
                    _launchingStandIns.RemoveAt(i);
                    ApplyStandInToWindow(l.Data, match);
                    continue;
                }
                double elapsedMs = (now - l.StartTicks) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs > 20000)
                {
                    _launchingStandIns.RemoveAt(i);
                    l.Data.Launching = false;
                    ShowTutorialBalloon("LaptopedWM", "The app did not open.");
                    Invalidate();
                }
            }
        }
    }

    private void ApplyStandInToWindow(StandIn s, WindowItem it)
    {
        _standIns.Remove(s);
        _visibleStandIns.Remove(s);
        StandInStore.Save(_standIns);

        Vector2 pos = s.Pos;
        var (aw, ah) = WindowResizer.ResizeWindow(it.Hwnd,
            (int)MathF.Round(s.W), (int)MathF.Round(s.H));
        Vector2 size = aw > 0 && ah > 0 ? new Vector2(aw, ah) : s.SizeV;
        it.WorldPos = pos;
        it.WorldSize = size;
        it.Sliding = false;
        Remember(it);
        _captures?.RefreshWindow(it.Hwnd);
        _captures?.Update();
        RefreshVisibleStandIns();
        Invalidate();
    }

    private void AddWidget(WidgetKind kind, Point screen)
    {
        (float ww, float hh) = WidgetLayout.DefaultSize(kind);
        Vector2 wp = _camera.ScreenToWorld(new Vector2(screen.X, screen.Y));
        Vector2 desired = new(wp.X - ww * 0.5f, wp.Y - hh * 0.5f);
        Vector2 pos = Collision.Resolve(desired, new Vector2(ww, hh), Obstacles(null), 12f);
        var widget = new Widget
        {
            Kind = kind,
            DesktopId = CurrentDesktopKey(),
            Title = WidgetLayout.DefaultTitle(kind),
            X = pos.X,
            Y = pos.Y,
            W = ww,
            H = hh,
        };
        if (kind == WidgetKind.Checklist)
            widget.Checklist.Add(new ChecklistEntry { Text = "New item" });
        _widgets.Add(widget);
        _widgetSaveDebounce.Schedule();
        RefreshVisibleWidgets();
    }

    private void RemoveWidget(Widget w)
    {
        _widgets.Remove(w);
        if (_resizingWidgetId == w.Id) { _resizingWidgetId = null; _widgetResizeDrag = false; }
        _widgetSaveDebounce.Schedule();
        RefreshVisibleWidgets();
    }

    private void EditChecklistWidget(Widget w)
    {
        string initial = string.Join(Environment.NewLine,
            w.Checklist.Select(e => (e.Done ? "[x] " : "[ ] ") + e.Text));
        using var dlg = new TextPromptForm("Edit checklist", initial, multiline: true);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        w.Checklist.Clear();
        foreach (string raw in dlg.Value.Split('\n'))
        {
            string line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0) continue;
            bool done = false;
            if (line.StartsWith("[x]", StringComparison.OrdinalIgnoreCase))
            {
                done = true;
                line = line[3..].TrimStart();
            }
            else if (line.StartsWith("[ ]"))
            {
                line = line[3..].TrimStart();
            }
            if (line.Length > 0) w.Checklist.Add(new ChecklistEntry { Text = line, Done = done });
        }
        _widgetSaveDebounce.Schedule();
        Invalidate();
    }

    private void AddQuickLaunchApp(Widget w, bool useSelected)
    {
        string? path = null;
        if (useSelected && _selected >= 0 && _selected < _items.Count)
            path = NativeMethods.ProcessPath(_items[_selected].Hwnd);
        else
        {
            using var dlg = new OpenFileDialog
            {
                Title = "Add quick launch app",
                Filter = "Apps and shortcuts (*.exe;*.lnk)|*.exe;*.lnk|All files (*.*)|*.*",
            };
            if (dlg.ShowDialog(this) == DialogResult.OK) path = dlg.FileName;
        }
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!w.QuickLaunch.Contains(path, StringComparer.OrdinalIgnoreCase))
            w.QuickLaunch.Add(path);
        _widgetSaveDebounce.Schedule();
        Invalidate();
    }

    private void LaunchQuickLaunchItem(string path)
    {
        if (!ShellLauncher.TryLaunch(path))
        {
            ShowLaunchError("Could not open this item",
                "LaptopedWM could not launch it through the Windows shell.\n\n" + path);
            return;
        }
        // The launched window is adopted into the canvas at its remembered canvas size (see
        // RescanIfChanged/AdoptNewWindows); the WM stays open.
    }

    private void ShowWidgetMenu(Point p, Widget w)
    {
        var menu = new ContextMenuStrip
        {
            BackColor = Color.FromArgb(28, 30, 36),
            ForeColor = Color.White,
            ShowImageMargin = false,
            Font = new Font("Segoe UI", 9f),
        };
        if (w.Kind == WidgetKind.Checklist)
        {
            menu.Items.Add("Edit checklist…", null, (_, _) => EditChecklistWidget(w));
            menu.Items.Add("Clear completed", null, (_, _) =>
            {
                w.Checklist.RemoveAll(e => e.Done);
                _widgetSaveDebounce.Schedule();
                Invalidate();
            });
        }
        else if (w.Kind == WidgetKind.QuickLaunch)
        {
            var addSelected = new ToolStripMenuItem("Add selected app", null, (_, _) => AddQuickLaunchApp(w, true));
            addSelected.Enabled = _selected >= 0 && _selected < _items.Count;
            menu.Items.Add(addSelected);
            menu.Items.Add("Add app…", null, (_, _) => AddQuickLaunchApp(w, false));
            menu.Items.Add("Clear apps", null, (_, _) => { w.QuickLaunch.Clear(); _widgetSaveDebounce.Schedule(); Invalidate(); });
        }
        menu.Items.Add(w.Locked ? "Unlock (allow moving)" : "Lock in place", null, (_, _) =>
        {
            w.Locked = !w.Locked;
            _widgetSaveDebounce.Schedule();
            Invalidate();
        });
        var (dw, dh) = WidgetLayout.DefaultSize(w.Kind);
        menu.Items.Add("Reset size", null, (_, _) =>
        {
            w.W = dw; w.H = dh; _widgetSaveDebounce.Schedule(); Invalidate();
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Remove widget", null, (_, _) => RemoveWidget(w));
        menu.Show(this, p);
    }

    private int WidgetHit(Point screen)
    {
        if (Drilled || _visibleWidgets.Count == 0) return -1;
        Vector2 world = _camera.ScreenToWorld(new Vector2(screen.X, screen.Y));
        for (int i = _visibleWidgets.Count - 1; i >= 0; i--)
            if (_visibleWidgets[i].Contains(world)) return i;
        return -1;
    }

    private void UpdateWidgetHover(Point p)
    {
        int h = WidgetHit(p);
        if (h != _hoverWidget) { _hoverWidget = h; _renderDirty = true; }
    }

    private void CompleteTutorialStep(TutorialStep step)
    {
        if (_tutorialStep != (int)step) return;
        _tutorialStep++;
        TutorialStore.SaveStep(_tutorialStep);
        if (step == TutorialStep.SwitchWindow)
        {
            // The commit that follows hides the overlay; prompt the user to bring it back via
            // a tray balloon and do not let that hide also complete the "close" step.
            _tutorialReopenPending = true;
            _tutorialSuppressCloseOnce = true;
        }
        else if (_tutorialStep >= TutorialStore.Done)
        {
            ShowTutorialBalloon("Tutorial complete", "Press ? in the canvas for gestures.");
        }
    }

    private void SkipTutorial()
    {
        if (_tutorialStep >= TutorialStore.Done) return;
        _tutorialStep = TutorialStore.Done;
        _tutorialSkipHover = false;
        _tutorialReopenPending = false;
        _tutorialSuppressCloseOnce = false;
        TutorialStore.SaveStep(_tutorialStep);
    }

    private void ShowTutorialBalloon(string title, string text)
    {
        try
        {
            _tray.BalloonTipTitle = title;
            _tray.BalloonTipText = text;
            _tray.ShowBalloonTip(4000);
        }
        catch (Exception ex) { Core.Log.Ex("Tutorial.Balloon", ex); }
    }

    private void UpdateTutorialHover(Point p)
    {
        bool active = _tutorialStep < TutorialStore.Done && !_showCheatsheet && !Drilled && _renderer != null;
        bool overSkip = active && _renderer!.TutorialSkipRect.Contains(p);
        bool overPanel = active && _renderer!.TutorialPanelRect.Contains(p);
        if (_tutorialSkipHover != overSkip) _renderDirty = true;
        _tutorialSkipHover = overSkip;
        if (overSkip) Cursor = Cursors.Hand;
        else if (overPanel) Cursor = Cursors.Default;
    }

    private static Cursor CursorForEdge(ResizeEdge edge)
    {
        bool left = edge.HasFlag(ResizeEdge.Left), right = edge.HasFlag(ResizeEdge.Right);
        bool top = edge.HasFlag(ResizeEdge.Top), bottom = edge.HasFlag(ResizeEdge.Bottom);
        if ((left && top) || (right && bottom)) return Cursors.SizeNWSE;
        if ((right && top) || (left && bottom)) return Cursors.SizeNESW;
        if (left || right) return Cursors.SizeWE;
        if (top || bottom) return Cursors.SizeNS;
        return Cursors.Default;
    }

    private ResizeEdge ResizeEdgeAt(WindowItem it, Point p)
    {
        if (Drilled || it.IsOtherDesktop) return ResizeEdge.None;
        var s = TileScreenRect(it);
        if (s.Width < 60f || s.Height < 40f) return ResizeEdge.None;
        var cr = Render.Renderer.CloseButtonRect(s.X, s.Y, s.Width, s.Height);
        return WindowResizer.HitTest(s, p, 9f, cr);
    }

    private void UpdateCanvasCursor(Point p)
    {
        if (_committing || _draw.Active || _connectMode) return;
        if (_tileResize >= 0)
        {
            Cursor = CursorForEdge(_tileResizeEdge);
            return;
        }
        if (_widgetResizeDrag || _widgetDrag >= 0 || _pinDrag >= 0 || _pinResizeDrag ||
            _wsLabelDrag != null || _standInDrag >= 0)
            return;
        if (WidgetHit(p) >= 0) return; // UpdateWidgetCursor already set the widget cursor
        if (_tutorialStep < TutorialStore.Done && !_showCheatsheet && !Drilled && _renderer != null &&
            (_renderer.TutorialPanelRect.Contains(p) || _renderer.TutorialSkipRect.Contains(p)))
            return;

        if (StandInHit(p) >= 0)
        {
            Cursor = Cursors.Hand;
            return;
        }
        if (!Drilled)
        {
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                ResizeEdge edge = ResizeEdgeAt(_items[i], p);
                if (edge == ResizeEdge.None) continue;
                Cursor = CursorForEdge(edge);
                return;
            }
        }
    }

    private void UpdateWidgetCursor(Point p)
    {
        Cursor want = Cursors.Default;
        if (_widgetResizeDrag)
        {
            want = Cursors.SizeNWSE;
        }
        else if (!Drilled)
        {
            int hit = WidgetHit(p);
            if (hit >= 0)
            {
                Widget w = _visibleWidgets[hit];
                Vector2 world = _camera.ScreenToWorld(new Vector2(p.X, p.Y));
                if (WidgetLayout.InRect(WidgetLayout.ResizeHandle(w), world)) want = Cursors.SizeNWSE;
                else if (WidgetLayout.InRect(WidgetLayout.CloseButton(w), world)) want = Cursors.Hand;
            }
        }
        if (Cursor != want) Cursor = want;
    }

    private bool WidgetMouseDown(MouseEventArgs e)
    {
        int hit = WidgetHit(e.Location);
        if (hit < 0) return false;
        Widget w = _visibleWidgets[hit];
        Vector2 world = _camera.ScreenToWorld(new Vector2(e.X, e.Y));

        if (WidgetLayout.InRect(WidgetLayout.CloseButton(w), world))
        {
            RemoveWidget(w);
            return true;
        }

        if (WidgetLayout.InRect(WidgetLayout.ResizeHandle(w), world))
        {
            _resizingWidgetId = w.Id;
            _widgetResizeDrag = true;
            _lastMouse = e.Location;
            return true;
        }

        if (w.Kind == WidgetKind.Media)
        {
            for (int i = 0; i < 3; i++)
            {
                if (!WidgetLayout.InRect(WidgetLayout.MediaButton(w, i), world)) continue;
                if (i == 0) _media.Previous();
                else if (i == 1) _media.TogglePlayPause();
                else _media.Next();
                return true;
            }
        }
        else if (w.Kind == WidgetKind.Checklist)
        {
            int row = WidgetLayout.ChecklistRowAt(w, world);
            if (row >= 0)
            {
                w.Checklist[row].Done = !w.Checklist[row].Done;
                _widgetSaveDebounce.Schedule();
                Invalidate();
                return true;
            }
        }
        else if (w.Kind == WidgetKind.QuickLaunch)
        {
            int row = WidgetLayout.QuickRowAt(w, world);
            if (row >= 0 && row < w.QuickLaunch.Count)
            {
                LaunchQuickLaunchItem(w.QuickLaunch[row]);
                return true;
            }
        }

        if (w.Locked) return true;
        _editingPin = null;
        _resizing = null;
        _widgetDrag = hit;
        _widgetDragged = false;
        _widgetDownMouse = e.Location;
        _widgetDragOffset = world - w.Pos;
        _lastMouse = e.Location;
        return true;
    }

    private void SaveWorkspaces() => WorkspaceStore.SaveAll(_workspaces);

    private void SyncWorkspaces()
    {
        if (_workspaces.Count == 0) { _ghosts.Clear(); return; }

        foreach (var it in _items)
        {
            if (it.IsOtherDesktop) continue; // workspaces describe the current desktop canvas
            var ws = WorkspaceOf(it.AppKey);
            if (ws == null) continue;
            if (!ws.Info.TryGetValue(it.AppKey, out var gi)) { gi = new GhostInfo(); ws.Info[it.AppKey] = gi; }
            gi.Title = it.Title;
            string exe = NativeMethods.ProcessPath(it.Hwnd);
            if (!string.IsNullOrEmpty(exe)) gi.Exe = exe;
            gi.X = it.WorldPos.X; gi.Y = it.WorldPos.Y; gi.W = it.WorldSize.X; gi.H = it.WorldSize.Y;
        }

        _ghosts.Clear();
        var live = new HashSet<string>(_items.Select(i => i.AppKey), StringComparer.Ordinal);
        foreach (var ws in _workspaces)
            foreach (var m in ws.Members)
                if (!live.Contains(m) && ws.Info.TryGetValue(m, out var gi) && gi.W > 1f && gi.H > 1f)
                    _ghosts.Add(new GhostTile
                    {
                        AppKey = m, Title = gi.Title, Exe = gi.Exe, Tint = ws.Tint,
                        Pos = new Vector2(gi.X, gi.Y), Size = new Vector2(gi.W, gi.H),
                    });
    }

    private GhostTile? GhostHit(Point screen)
    {
        Vector2 w = _camera.ScreenToWorld(new Vector2(screen.X, screen.Y));
        for (int i = _ghosts.Count - 1; i >= 0; i--)
            if (_ghosts[i].Contains(w)) return _ghosts[i];
        return null;
    }

    private void CommitGhost(GhostTile g)
    {
        if (!string.IsNullOrEmpty(g.Exe) && File.Exists(g.Exe) &&
            !ShellLauncher.TryLaunch(g.Exe))
        {
            ShowLaunchError("Could not open " + g.Title,
                "LaptopedWM could not launch this app through the Windows shell.\n\n" + g.Exe);
        }
        HideOverlay();
    }

    private Workspace? WorkspaceOf(string appKey) => _workspaces.Find(w => w.Has(appKey));

    private int NextTint() => WsPalette[_workspaces.Count % WsPalette.Length];

    private Workspace NewWorkspaceFrom(string appKey)
    {
        var ws = new Workspace { Name = $"Workspace {_workspaces.Count + 1}", Tint = NextTint() };
        ws.AddMember(appKey);
        _workspaces.Add(ws);
        SaveWorkspaces();
        return ws;
    }

    private void ConnectTiles(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a == b) return;
        var wa = WorkspaceOf(a);
        var wb = WorkspaceOf(b);
        Workspace ws;
        if (wa != null && wb != null && wa != wb) { MergeWorkspaces(wa, wb); ws = wa; }
        else ws = wa ?? wb ?? NewWorkspaceFrom(a);
        ws.Connect(a, b);
        SaveWorkspaces();
    }

    private void MergeWorkspaces(Workspace into, Workspace from)
    {
        foreach (var m in from.Members) into.AddMember(m);
        foreach (var l in from.Links) into.Connect(l.A, l.B);
        _workspaces.Remove(from);
    }

    private void RemoveFromWorkspace(string appKey)
    {
        var ws = WorkspaceOf(appKey);
        if (ws == null) return;
        ws.RemoveMember(appKey);
        if (ws.Members.Count == 0) _workspaces.Remove(ws);
        SaveWorkspaces();
    }

    private void AddWorkspaceMenu(ContextMenuStrip menu, WindowItem it)
    {
        string key = it.AppKey;
        var mine = WorkspaceOf(key);
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add("Connect to another tile", null, (_, _) =>
        {
            _connectMode = true;
            _connectFromIdx = _items.FindIndex(x => x.AppKey == key);
        });

        if (mine == null)
        {
            menu.Items.Add("New workspace from this", null, (_, _) => NewWorkspaceFrom(key));
            var others = _workspaces;
            if (others.Count > 0)
            {
                var add = new ToolStripMenuItem("Add to workspace");
                foreach (var ws in others)
                {
                    var w = ws;
                    add.DropDownItems.Add(w.Name, null, (_, _) => { w.AddMember(key); SaveWorkspaces(); });
                }
                menu.Items.Add(add);
            }
        }
        else
        {
            menu.Items.Add($"Rename \"{mine.Name}\"", null, (_, _) => RenameWorkspace(mine));
            menu.Items.Add("Recolor workspace", null, (_, _) => RecolorWorkspace(mine));
            menu.Items.Add("Remove from workspace", null, (_, _) => RemoveFromWorkspace(key));
            menu.Items.Add("Delete workspace", null, (_, _) => DeleteWorkspace(mine));
        }
    }

    private void RenameWorkspace(Workspace ws)
    {
        string? name = PromptText("Rename workspace", ws.Name);
        if (!string.IsNullOrWhiteSpace(name)) { ws.Name = name.Trim(); SaveWorkspaces(); }
    }

    private void RecolorWorkspace(Workspace ws)
    {
        _hook.OverlayOpen = false;
        try
        {
            using var dlg = new ColorDialog { Color = FromRgb(ws.Tint), FullOpen = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) { ws.Tint = ToRgb(dlg.Color); SaveWorkspaces(); }
        }
        finally { if (_open) _hook.OverlayOpen = true; }
    }

    private void DeleteWorkspace(Workspace ws)
    {
        _workspaces.Remove(ws);
        SaveWorkspaces();
    }

    private Workspace? WorkspaceLabelHit(Point p)
    {
        if (_renderer == null) return null;
        var rects = _renderer.WorkspaceLabelRects;
        for (int i = rects.Count - 1; i >= 0; i--)
            if (rects[i].rect.Contains(p.X, p.Y))
                return _workspaces.Find(w => w.Id == rects[i].id);
        return null;
    }

    private void ShowWorkspaceMenu(Point p, Workspace ws)
    {
        var menu = new ContextMenuStrip
        {
            BackColor = System.Drawing.Color.FromArgb(28, 30, 36),
            ForeColor = System.Drawing.Color.White,
            ShowImageMargin = false,
            Font = new System.Drawing.Font("Segoe UI", 9f),
        };
        menu.Items.Add("Rename", null, (_, _) => RenameWorkspace(ws));
        menu.Items.Add("Recolor", null, (_, _) => RecolorWorkspace(ws));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Delete workspace", null, (_, _) => DeleteWorkspace(ws));
        menu.Show(this, p);
    }

    private string? PromptText(string title, string initial)
    {
        using var form = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new System.Drawing.Size(320, 96),
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = System.Drawing.Color.FromArgb(28, 30, 36),
            ForeColor = System.Drawing.Color.White,
            TopMost = true,
        };
        var box = new TextBox { Left = 14, Top = 18, Width = 292, Text = initial };
        var ok = new Button { Text = "OK", Left = 150, Top = 54, Width = 70, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Left = 232, Top = 54, Width = 74, DialogResult = DialogResult.Cancel };
        form.Controls.Add(box); form.Controls.Add(ok); form.Controls.Add(cancel);
        form.AcceptButton = ok; form.CancelButton = cancel;
        box.SelectAll();
        _hook.OverlayOpen = false;
        try { return form.ShowDialog(this) == DialogResult.OK ? box.Text : null; }
        finally { if (_open) _hook.OverlayOpen = true; }
    }

    private void UpdatePinHover(Point p)
    {
        int oldPin = _hoverPin;
        bool oldClose = _hoverPinClose;
        _hoverPin = -1;
        _hoverPinClose = false;
        for (int i = _visiblePins.Count - 1; i >= 0; i--)
        {
            Vector2 tl = _camera.WorldToScreen(_visiblePins[i].Pos);
            Vector2 br = _camera.WorldToScreen(_visiblePins[i].Pos + _visiblePins[i].SizeV);
            var s = new System.Drawing.RectangleF(tl.X, tl.Y, br.X - tl.X, br.Y - tl.Y);
            if (s.Width < 30f || s.Height < 24f) continue;
            var cr = Render.Renderer.CloseButtonRect(s.X, s.Y, s.Width, s.Height);
            if (cr.Contains(p.X, p.Y)) { _hoverPin = i; _hoverPinClose = true; break; }
            if (s.Contains(p.X, p.Y)) { _hoverPin = i; _hoverPinClose = false; break; }
        }
        if (oldPin != _hoverPin || oldClose != _hoverPinClose) _renderDirty = true;
    }

    private void ExitDrill()
    {
        string? was = _drillApp;
        _drillApp = null;
        _hoverIndex = -1;
        _hoverClose = false;
        BuildItems();
        _captures?.Sync(_allWindows);
        ApplyPreviewScale();
        _selected = was != null ? _items.FindIndex(i => i.AppKey == was) : -1;
        if (_selected < 0) _selected = _items.Count > 0 ? 0 : -1;

        if (_selected >= 0)
            _camera.TweenTo(_items[_selected].WorldCenter, _camera.FocusZoom(_items[_selected]), 0.42f, easeOut: true);
        else
            _camera.FitAll(_items, animate: true);
    }

    private string _lastDesktopKey = "";

    /// <summary>The virtual desktop changed without the WM switching it (LaptopedUI workspace
    /// gesture, Win+Ctrl+arrow, task view): the canvas still showed its old camera position and
    /// only happened to show whichever new-desktop tiles fell inside that view, so the other
    /// windows looked like they had disappeared from the menu. Rebuild the tiles and refit the
    /// camera to show all of them.</summary>
    private void CheckDesktopChange()
    {
        string dk = CurrentDesktopKey();
        if (dk.Length == 0) return;
        if (_lastDesktopKey.Length == 0) { _lastDesktopKey = dk; return; }
        if (dk == _lastDesktopKey) return;
        if (_committing || _mouseDown || _tileDrag >= 0 || _tileResize >= 0) return;
        _lastDesktopKey = dk;
        Log.Write($"desktop-change: external switch to {dk}");
        RefreshVisiblePins();
        RefreshVisibleStandIns();
        RefreshVisibleWidgets();
        RefreshItems();
        if (_items.Count > 0) _camera.FitAll(_items, animate: true);
        _renderDirty = true;
    }

    private bool _inventoryReady;

    private void RescanIfChanged()
    {
        if (_committing || _tileDrag >= 0) return;
        // Snapshot the remembered canvas sizes before Scan() overwrites them with a freshly
        // opened window's default size.
        Dictionary<string, Vector2> prevSizes = new(SavedSizes, StringComparer.Ordinal);
        var raw = WindowScanner.Scan(Handle, sizeCache: SavedSizes);
        if (_closed.Count > 0) raw.RemoveAll(it => _closed.Contains(it.Hwnd));
        SyncTileSizesFromWindows(raw);
        var now = raw.Select(r => r.Hwnd).ToHashSet();
        bool firstInventory = !_inventoryReady;
        _inventoryReady = true;
        if (now.SetEquals(_lastScanHwnds)) return;
        if (!firstInventory) AdoptNewWindows(raw, prevSizes);
        RefreshItems();
    }

    /// <summary>Keeps each canvas tile sized like its real window: when the app window is resized
    /// (dragging its borders, snapping, maximizing/unmaximizing) the tile follows instead of
    /// staying at the size it had when the canvas first saw it.</summary>
    private void SyncTileSizesFromWindows(List<WindowItem> raw)
    {
        if (_tileResize >= 0 || _tileDrag >= 0 || _shelfDrag >= 0 || _committing) return;
        foreach (WindowItem r in raw)
        {
            if (r.IsOtherDesktop || r.IsMinimized || r.Hwnd == IntPtr.Zero) continue;
            int idx = _items.FindIndex(i => !i.IsOtherDesktop && i.Hwnd == r.Hwnd);
            if (idx < 0) continue;
            WindowItem it = _items[idx];
            bool promoted = it.Hwnd == _promotedHwnd;
            if (promoted && NativeMethods.IsZoomed(it.Hwnd)) continue; // keep the tile size while maximized
            if (MathF.Abs(it.WorldSize.X - r.WorldSize.X) < 1.5f &&
                MathF.Abs(it.WorldSize.Y - r.WorldSize.Y) < 1.5f)
                continue;
            Vector2 oldSize = it.WorldSize;
            Vector2 center = it.WorldPos + oldSize * 0.5f;
            it.WorldSize = r.WorldSize;
            it.WorldPos = center - it.WorldSize * 0.5f; // keep the tile centre in place
            SavedSizes[it.AppKey] = r.WorldSize;
            if (promoted) _promotedTileCenter = TileScreenCenter(it);
            _renderDirty = true;
            Log.Write($"resize-follow: hwnd=0x{it.Hwnd:X} {oldSize.X:0}x{oldSize.Y:0} -> {r.WorldSize.X:0}x{r.WorldSize.Y:0}");
        }
    }

    /// <summary>
    /// A newly opened window inherits the size its app has on the canvas (the remembered tile
    /// size) instead of opening at whatever default size the app picks, so it fits its canvas
    /// window seamlessly. Launched stand-ins keep their own size handling.
    /// </summary>
    private void AdoptNewWindows(List<WindowItem> raw, Dictionary<string, Vector2> previousSizes)
    {
        foreach (WindowItem r in raw)
        {
            if (_lastScanHwnds.Contains(r.Hwnd) || _seenHwnds.Contains(r.Hwnd)) continue;
            if (r.Hwnd == IntPtr.Zero || WindowScanner.ProcessIdOf(r.Hwnd) == Environment.ProcessId) continue;
            bool launchStandIn = false;
            foreach (LaunchingStandIn l in _launchingStandIns)
                if (r.AppKey == l.Data.AppKey && !l.Before.Contains(r.Hwnd)) { launchStandIn = true; break; }
            if (launchStandIn) continue;
            if (!previousSizes.TryGetValue(r.AppKey, out Vector2 want)) continue;
            if (want.X < 150f || want.Y < 120f) continue;
            if (MathF.Abs(r.WorldSize.X - want.X) <= 2f && MathF.Abs(r.WorldSize.Y - want.Y) <= 2f) continue;
            var (aw, ah) = WindowResizer.ResizeWindow(r.Hwnd, (int)MathF.Round(want.X), (int)MathF.Round(want.Y));
            if (aw > 0 && ah > 0)
            {
                SavedSizes[r.AppKey] = new Vector2(aw, ah);
                Log.Write($"adopt: hwnd=0x{r.Hwnd:X} app={r.AppKey} was={r.WorldSize.X:0}x{r.WorldSize.Y:0} -> {aw}x{ah}");
            }
        }
    }

    private void RefreshItems()
    {
        IntPtr selH = _selected >= 0 && _selected < _items.Count ? _items[_selected].Hwnd : IntPtr.Zero;
        BuildItems();
        _selected = selH != IntPtr.Zero
            ? _items.FindIndex(i => i.Hwnd == selH || i.StackHwnds.Contains(selH))
            : -1;
        if (_selected < 0) _selected = _items.Count > 0 ? 0 : -1;
        _captures?.Sync(_allWindows);
        RefreshBookmarkCards();
        ApplyPreviewScale();
        _renderDirty = true;
    }

    /// <summary>
    /// Downscale live preview textures once the number of distinct open apps reaches the
    /// configured threshold. Recomputed whenever the window set or settings change.
    /// </summary>
    private static bool IsOnBattery()
    {
        try { return SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline; }
        catch { return false; }
    }

    private void ApplyPreviewScale()
    {
        // Zooming in past 100% switches live captures back to full resolution so the preview
        // stays as sharp as the source window instead of stretching a downscaled texture.
        bool zoomedIn = _camera.TargetZoom > 1.05f;
        _zoomPreviewFullRes = zoomedIn;
        if (_captures == null) return;
        int apps = _allWindows.Select(it => it.AppKey).Distinct(StringComparer.Ordinal).Count();
        int threshold = Math.Clamp(AppTheme.PreviewDownscaleThreshold, 2, 30);
        bool downscale = AppTheme.DownscalePreviews && apps > threshold && !zoomedIn;
        float scale = downscale
            ? Math.Clamp(AppTheme.PreviewDownscalePercent, 25, 100) / 100f
            : 1f;
        _captures.SetPreviewScale(scale);
    }

    private void SyncZoomPreviewScale()
    {
        bool want = _camera.TargetZoom > 1.05f;
        if (want != _zoomPreviewFullRes) ApplyPreviewScale();
    }

    private void StepEdgePan(float dt)
    {
        if (!AppTheme.EdgePan || _tileDrag < 0 || !_tileDragMoved || _tileResize >= 0 ||
            _committing || _draw.Active || _tileDrag >= _items.Count)
            return;
        var viewport = new Vector2(ClientSize.Width, ClientSize.Height);
        Vector2 vel = EdgePanMath.ScreenVelocity(new Vector2(_lastMouse.X, _lastMouse.Y), viewport,
            EdgePanMath.DefaultZone, EdgePanMath.DefaultMaxSpeed, _safeTopPx, _safeBottomPx);
        if (vel.LengthSquared() < 1f || dt <= 0f) return;
        Vector2 screenDelta = vel * dt;
        _camera.PanImmediate(screenDelta);
        // Carry the dragged tile(s) by the same world delta so the tile stays under the pointer
        // while the rest of the canvas scrolls past.
        Vector2 worldDelta = -screenDelta / MathF.Max(_camera.Zoom, 1e-4f);
        if (_dragCluster != null)
            foreach (var m in _dragCluster) { m.WorldPos += worldDelta; Remember(m); }
        else
        {
            _items[_tileDrag].WorldPos += worldDelta;
            Remember(_items[_tileDrag]);
        }
    }

    /// <summary>Monitor bounds for the overlay: the monitor showing the foreground window (or the
    /// cursor when no window rect is available). Keeps a single per-monitor DPI surface instead
    /// of spanning the virtual-screen bounding box.</summary>
    private Rectangle ResolveOverlayMonitorBounds(IntPtr targetWindow)
    {
        var monitors = new List<Rectangle>();
        try { foreach (var s in Screen.AllScreens) monitors.Add(s.Bounds); } catch { }
        Rectangle fallback = Screen.PrimaryScreen?.Bounds ??
            (monitors.Count > 0 ? monitors[0] : SystemInformation.VirtualScreen);

        Rectangle? winRect = null;
        if (targetWindow != IntPtr.Zero && NativeMethods.IsWindow(targetWindow))
        {
            NativeMethods.RECT wr;
            if ((!NativeMethods.GetExtendedFrameBounds(targetWindow, out wr) &&
                 !NativeMethods.GetWindowRect(targetWindow, out wr)) || wr.Width <= 0 || wr.Height <= 0)
            {
                // Fall back to the cursor monitor when the anchor window is gone or minimized.
            }
            else
            {
                winRect = Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom);
            }
        }
        return MonitorGeometry.PickMonitor(monitors, winRect, Cursor.Position, fallback);
    }

    private void ReassertOverlayBounds()
    {
        // Also runs while ShowCanvas is still positioning the form (before _open): WinForms adopts
        // the WM_DPICHANGED suggested rect as soon as the hidden form moves to a monitor with
        // different DPI scaling, which would otherwise put the overlay on the wrong monitor/size.
        Rectangle keep = MonitorGeometry.RetainOverlayMonitorBounds(_overlayMonitorBounds, Bounds);
        if (Bounds != keep) Bounds = keep;
        if (!_open || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        SyncCameraViewportToSafeArea();
        _renderer?.Resize(ClientSize.Width, ClientSize.Height);
        ApplySafeArea();
        _renderDirty = true;
    }

    /// <summary>Display hot-plug / resolution / DPI change while the overlay is open: re-pick the
    /// monitor, keep the overlay covering it, and refit the canvas if the monitor changed.</summary>
    private void HandleDisplayTopologyChange()
    {
        if (!_open) return;
        Rectangle target = ResolveOverlayMonitorBounds(_overlayAnchorHwnd);
        bool changed = target != _overlayMonitorBounds;
        if (target != Rectangle.Empty) _overlayMonitorBounds = target;
        ReassertOverlayBounds();
        if (changed && !_committing && _tileDrag < 0 && _tileResize < 0 && _items.Count > 0)
            _camera.FitAll(_items, animate: false);
    }

    private void ShowCanvas(IntPtr targetWindow = default)
    {
        _overlayAnchorHwnd = targetWindow;
        Rectangle targetBounds = ResolveOverlayMonitorBounds(targetWindow);
        _overlayMonitorBounds = targetBounds;
        if (Bounds != targetBounds) Bounds = targetBounds;
        // Moving the hidden form onto a monitor with different DPI scaling lets WinForms adopt the
        // WM_DPICHANGED suggested rect (the old size scaled for the new DPI, so the overlay ends up
        // smaller/bigger than the monitor). Now that the DPI change is processed, set it again.
        if (Bounds != targetBounds) Bounds = targetBounds;

        _committing = false;
        _commitKeepOpen = false;
        _commitElapsed = 0f;
        _commitTargetHwnd = IntPtr.Zero;
        _promoteArmed = false;
        _bookmarkTargetHwnd = IntPtr.Zero;
        _tileDrag = -1;
        _shelfDrag = -1;
        _shelfDragMoved = false;
        _shelfDragItems = null;
        _tileResize = -1;
        _tileResizeEdge = ResizeEdge.None;
        _tileResizeMoved = false;
        _standInDrag = -1;
        _standInDragged = false;
        _widgetDrag = -1;
        _widgetDragged = false;
        _widgetResizeDrag = false;
        _resizingWidgetId = null;
        _tileDragMoved = false;
        _tileDragClickable = false;
        _dragBefore = null;
        _dragCluster = null;
        _drillOnClick = -1;
        _rescanT = 0f;
        _tintFade = 0f;
        _hoverBookmarkSlot = -1;
        RefreshBookmarkCards();
        RefreshVisiblePins();
        RefreshVisibleStandIns();
        RefreshVisibleWidgets();
        // The always-open desktop opens the canvas before the rescan timer has built the tile
        // list; framing an empty list left the camera at its default (centre 0,0 at zoom 1) and
        // the canvas never zoomed to its tiles afterwards.
        if (_items.Count == 0) BuildItems();
        _renderDirty = true;
        _lastRenderTicks = 0;

        SyncCameraViewportToSafeArea();
        bool zoomedOut = false;
        _spawnFade = 1f;
        if (_spawnOpen && _items.Count > 0)
        {
            _camera.FitAll(_items, animate: false);
            Vector2 fc = _camera.Center;
            float fz = _camera.Zoom;
            _camera.SnapTo(fc, fz * 1.1f);
            _camera.TweenTo(fc, fz, 0.5f, easeOut: true);
            _selected = Math.Clamp(_quickIndex, 0, _items.Count - 1);
            zoomedOut = true;
            _spawnFade = 0f;
        }
        else if (_items.Count > 0)
        {
            WindowItem here = _items[0];

            float targetZoom = AppTheme.RememberZoom && _savedZoom > 0.001f
                ? _savedZoom : _camera.FocusZoom(here);

            if (TryFramePerfect(here, out Vector2 c, out float z))
            {
                _camera.SnapTo(c, z);
                // Tab-out zooms away from a 1:1 view, so a quintic easeOut (5x initial velocity)
                // makes the window lurch the instant motion starts. A gentler cubic easeOut keeps a
                // fast-enough start to not dwell on the handoff frame, but pulls out smoothly.
                _camera.TweenTo(here.WorldCenter, targetZoom, 0.52f, easeOut: true, easeOutPower: 3f);
                zoomedOut = true;
            }
            else
            {
                _camera.SnapTo(here.WorldCenter, targetZoom);
            }
            _selected = Math.Clamp(_quickIndex, 0, _items.Count - 1);
        }
        else
        {
            _camera.FitAll(_items, animate: false);
            _selected = -1;
        }

        _opening = !zoomedOut;
        _openElapsed = 0f;

        EnsureRenderer();
        _renderer!.Resize(ClientSize.Width, ClientSize.Height);
        ApplySafeArea();

        if (CaptureManager.IsSupported)
        {
            _captures ??= new CaptureManager(_renderer.D3DDevice, _renderer.D3DContext, _renderer.D2D);
            _captures.SetFullRateWindows(_fullRateHwnds);
            ApplyPreviewScale();
            SyncWallpaper();
            if (_useDwmThumbnails)
            {
                // Overview tiles use DWM live thumbnails: no per-window WGC sessions, frame pools
                // or texture copies at all. Wallpaper capture + icon/snapshot helpers stay.
                _captures.PauseAll();
            }
            else if (_pauseCapturesForFullscreen)
            {
                // A fullscreen game/exclusive app was foreground when the overlay opened; show
                // snapshot/icon previews instead of streaming all windows live.
                _captures.Sync(_allWindows);
                _captures.PauseAll();
            }
            else
            {
                _captures.Sync(_allWindows);
                _captures.RefreshAll();
                _captures.ResetHeal();
                _captures.Update();
                _captures.Update();
            }
        }

        Show();
        WindowState = FormWindowState.Normal;

        StealForeground();

        Activate();
        BringToFront();

        // The live Wallpaper Engine capture session is full-screen and costs ~50-110ms to restart.
        // The static backdrop is already up from SyncWallpaper, so restart the live one after the
        // canvas is visible and the previous app has yielded the GPU instead of blocking the open.
        if (!_pauseCapturesForFullscreen) _captures?.ResumeWallpaper();

        NativeMethods.ClipCursor(IntPtr.Zero);

        _lastTicks = _clock.ElapsedTicks;
        _open = true;
        // WinForms may have adopted a WM_DPICHANGED suggested rect while Show() moved the form onto
        // the target monitor; sync bounds, viewport, renderer and safe area with the final size.
        ReassertOverlayBounds();
        Log.Write($"overlay-monitor: fg=0x{targetWindow:X} target={targetBounds} actual={Bounds}");
        _warmup = 0.7f;
        _hook.OverlayOpen = true;
        SetTouchpadActive(true);
        BroadcastOverviewOpened();
        _promoteZoomBaseline = _camera.TargetZoom;
    }

    private void StealForeground()
    {
        IntPtr prevFg = NativeMethods.GetForegroundWindow();
        uint prevThread = NativeMethods.GetWindowThreadProcessId(prevFg, out _);
        uint myThread = NativeMethods.GetCurrentThreadId();
        uint prevTimeout = 0;
        bool gotTimeout = NativeMethods.SystemParametersInfoGet(NativeMethods.SPI_GETFOREGROUNDLOCKTIMEOUT, 0, ref prevTimeout, 0);
        NativeMethods.SystemParametersInfoSet(NativeMethods.SPI_SETFOREGROUNDLOCKTIMEOUT, 0, IntPtr.Zero, 0);

        bool attached = prevThread != myThread && prevFg != IntPtr.Zero &&
                        NativeMethods.AttachThreadInput(myThread, prevThread, true);
        NativeMethods.BringWindowToTop(Handle);
        NativeMethods.SetForegroundWindow(Handle);
        if (attached) NativeMethods.AttachThreadInput(myThread, prevThread, false);

        if (gotTimeout)
            NativeMethods.SystemParametersInfoSet(NativeMethods.SPI_SETFOREGROUNDLOCKTIMEOUT, 0, (IntPtr)prevTimeout, 0);
    }

    /// <summary>True when the window is a monitor-covering non-shell app (fullscreen game,
    /// exclusive fullscreen or borderless fullscreen video/app).</summary>
    private static bool IsFullscreenAppWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == Environment.ProcessId) return false;
            string cls = NativeMethods.WindowClass(hwnd);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "MultitaskingViewFrame")
                return false;
            return IsFullscreenWindow(hwnd);
        }
        catch { return false; }
    }

    private static bool IsFullscreenWindow(IntPtr hwnd)
    {
        if (!NativeMethods.GetWindowRect(hwnd, out NativeMethods.RECT r)) return false;
        IntPtr mon = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (mon == IntPtr.Zero) return false;
        var mi = new NativeMethods.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(mon, ref mi)) return false;
        NativeMethods.RECT m = mi.rcMonitor;
        return r.Left <= m.Left + 2 && r.Top <= m.Top + 2 &&
               r.Right >= m.Right - 2 && r.Bottom >= m.Bottom - 2;
    }

    // The clean-escape dance is only needed for stubborn fullscreen UWP video hosts (Windows Media
    // Player runs as ApplicationFrameWindow and will not yield foreground until it gets an Escape).
    // Normal windows and games drop fullscreen the moment we steal foreground, so sending them an
    // Escape just pops their pause menu and the wait loop burns ~190ms for nothing. Gate on class.
    private static bool NeedsEscape(IntPtr hwnd)
    {
        string cls = NativeMethods.WindowClass(hwnd);
        return cls == "ApplicationFrameWindow" || cls == "Windows.UI.Core.CoreWindow";
    }

    private static void SendCleanEscape()
    {
        var tag = (UIntPtr)NativeMethods.OwnInjectedTag;
        NativeMethods.keybd_event((byte)NativeMethods.VK_MENU, 0, NativeMethods.KEYEVENTF_KEYUP, tag);
        NativeMethods.keybd_event((byte)NativeMethods.VK_ESCAPE, 0, 0, tag);
        NativeMethods.keybd_event((byte)NativeMethods.VK_ESCAPE, 0, NativeMethods.KEYEVENTF_KEYUP, tag);
        NativeMethods.keybd_event((byte)NativeMethods.VK_MENU, 0, 0, tag);
    }

    private static void BumpMru(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        Mru.Remove(hwnd);
        Mru.Insert(0, hwnd);
        if (Mru.Count > 64) Mru.RemoveRange(64, Mru.Count - 64);
    }

    private void CloseOverlay(bool activateSelection)
    {
        if (_alwaysOpen && _exitRequested == 0)
        {
            if (activateSelection && _selected >= 0 && _selected < _items.Count) FocusTileInPlace(_selected);
            _renderDirty = true;
            return;
        }
        _savedZoom = _camera.Zoom;
        int idx = activateSelection ? _selected : -1;
        IntPtr hwnd = idx >= 0 && idx < _items.Count ? _items[idx].Hwnd : IntPtr.Zero;

        if (hwnd != IntPtr.Zero) { BumpMru(hwnd); WindowScanner.Activate(hwnd); }
        _controlActivatedHwnd = hwnd;
        _promotedKeepOnHide = activateSelection;
        HideOverlay();
    }

    private void BeginCommit(int index)
    {
        // Under LaptopedUI the canvas stays open: "switch to" focuses the window in place.
        if (_alwaysOpen && _exitRequested == 0)
        {
            FocusTileInPlace(index);
            return;
        }
        BeginCommitCore(index);
    }

    private void BeginCommitCore(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        CompleteTutorialStep(TutorialStep.SwitchWindow);
        _commitKeepOpen = false;
        _selected = index;
        _savedZoom = _camera.Zoom;
        _committing = true;
        _commitElapsed = 0f;

        WindowItem it = _items[index];
        _commitTargetHwnd = it.Hwnd;
        if (it.IsOtherDesktop)
            _commitElapsed = CommitDuration; // switch immediately; there is no on-screen frame to zoom into
        else if (TryFramePerfect(it, out Vector2 center, out float zoom))
            _camera.TweenTo(center, zoom, CommitDuration, easeOut: true);
        else
            _camera.FocusFill(it, CommitDuration);
    }

    /// <summary>Commits a bookmark target that is not a visible tile (e.g. on another virtual desktop).</summary>
    private void BeginCommitHwnd(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        if (_alwaysOpen && _exitRequested == 0)
        {
            int idx = _items.FindIndex(i => i.Hwnd == hwnd || i.StackHwnds.Contains(hwnd));
            if (idx >= 0) { FocusTileInPlace(idx); return; }
        }
        CompleteTutorialStep(TutorialStep.SwitchWindow);
        _savedZoom = _camera.Zoom;
        _commitTargetHwnd = hwnd;
        _committing = true;
        _commitElapsed = CommitDuration; // finalize on the next frame, no animation
    }

    private bool TryFramePerfect(WindowItem it, out Vector2 center, out float zoom)
    {
        center = default;
        zoom = 1f;

        NativeMethods.RECT wr;
        if (NativeMethods.IsIconic(it.Hwnd))
        {

            var wp = new NativeMethods.WINDOWPLACEMENT
            { length = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>() };
            if (!NativeMethods.GetWindowPlacement(it.Hwnd, ref wp)) return false;
            wr = wp.rcNormalPosition;
        }

        else if (!NativeMethods.GetExtendedFrameBounds(it.Hwnd, out wr) &&
                 !NativeMethods.GetWindowRect(it.Hwnd, out wr)) return false;

        if (wr.Width <= 0 || wr.Height <= 0 || wr.Left <= -30000 || wr.Top <= -30000) return false;

        float winW = wr.Width, winH = wr.Height;
        Point origin = PointToScreen(Point.Empty);
        var (winCx, winCy) = MonitorGeometry.WindowCenterInClient(
            Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom), origin);
        var winCenterClient = new Vector2(winCx, winCy);
        zoom = winW / Math.Max(1f, it.WorldSize.X);
        center = it.WorldCenter - (winCenterClient - _camera.Viewport * 0.5f) / zoom;
        return true;
    }

    private void FinalizeCommit()
    {
        IntPtr hwnd = _commitTargetHwnd;
        if (hwnd == IntPtr.Zero && _selected >= 0 && _selected < _items.Count)
            hwnd = _items[_selected].Hwnd;
        _commitTargetHwnd = IntPtr.Zero;
        bool keepOpen = _commitKeepOpen;
        _commitKeepOpen = false;
        _committing = false;
        _commitElapsed = 0f;

        if (keepOpen)
        {
            // Focus in place: the camera tween framed the tile at the window's native size, so the
            // real window can replace it exactly in place and take keyboard focus while the
            // canvas stays open behind it.
            if (hwnd != IntPtr.Zero)
            {
                BumpMru(hwnd);
                int idx = _items.FindIndex(i => i.Hwnd == hwnd);
                if (idx >= 0)
                {
                    WindowItem it = _items[idx];
                    _selected = idx;
                    if (_promotedHwnd != hwnd)
                    {
                        if (_promotedHwnd != IntPtr.Zero) DemotePromotedWindow(restore: true);
                        if (IsPromotable(it, allowMaximized: true))
                        {
                            _promoteZoomBaseline = _camera.Zoom;
                            PromoteWindow(it, TileScreenCenter(it));
                        }
                        else Log.Write($"focus-no-promote: hwnd=0x{hwnd:X}");
                    }
                }
                ActivateVerified(hwnd);
                _lastDesktopKey = CurrentDesktopKey();
                ClearHoverState();
                UpdatePromotedKeyRouting();
                Log.Write($"focus-in-place: hwnd=0x{hwnd:X}");
            }
            _renderDirty = true;
            return;
        }

        if (hwnd != IntPtr.Zero) { BumpMru(hwnd); ActivateVerified(hwnd); _lastDesktopKey = CurrentDesktopKey(); }
        _controlActivatedHwnd = hwnd;
        // Switching desktop re-inventories the new desktop's windows and re-zooms the canvas to
        // fit them instead of keeping the previous desktop's camera position/zoom.
        try
        {
            RefreshItems();
            Log.Write($"commit-refit: hwnd=0x{hwnd:X} items={_items.Count}");
            if (_items.Count > 0) _camera.FitAll(_items, animate: true);
            _promoteArmed = false;
        }
        catch (Exception ex) { Log.Ex("FinalizeCommit.Refit", ex); }
        _promotedKeepOnHide = true;
        HideOverlay();
    }

    private static void ActivateVerified(IntPtr hwnd)
    {
        // The target may live on another virtual desktop (a bookmark or a cross-desktop window).
        // Switch there first; Win+Ctrl+Right is stable across Windows versions, unlike the
        // undocumented desktop-switch COM interfaces.
        try
        {
            if (VirtualDesktop.IsWindowOnCurrentDesktop(hwnd) == false)
            {
                bool switched = VirtualDesktop.EnsureOnCurrentDesktop(hwnd);
                Log.Write($"commit desktop-switch target=0x{hwnd:X} switched={switched}");
                Thread.Sleep(90);
            }
        }
        catch (Exception ex) { Core.Log.Ex("ActivateVerified.DesktopSwitch", ex); }

        bool ok = WindowScanner.Activate(hwnd);
        int tries = 0;
        while (NativeMethods.GetForegroundWindow() != hwnd && tries < 4)
        {
            Thread.Sleep(8);
            ok = WindowScanner.Activate(hwnd);
            tries++;
        }
        if (NativeMethods.GetForegroundWindow() != hwnd)
        {
            // LaptopedWM itself is not the foreground process (e.g. switching while an app window
            // is focused in the always-open desktop): Windows' foreground lock refuses
            // SetForegroundWindow even with the lock timeout zeroed. Attach our input queue to
            // the foreground thread for this one call, the same way StealForeground does.
            ok = AttachForegroundActivate(hwnd);
            if (NativeMethods.GetForegroundWindow() != hwnd) Thread.Sleep(12);
        }
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg != hwnd)
            Core.Log.Write($"commit MISS target=0x{hwnd:X} sfw={ok} fg=0x{fg:X} tries={tries}");
    }

    /// <summary>Foreground activation fallback for a background process: temporarily attach to
    /// the current foreground thread and the target's thread, zero the lock timeout, and give the
    /// target the foreground.</summary>
    private static bool AttachForegroundActivate(IntPtr hwnd)
    {
        uint my = NativeMethods.GetCurrentThreadId();
        IntPtr fg = NativeMethods.GetForegroundWindow();
        uint fgThread = fg != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fg, out _) : 0;
        uint targetThread = NativeMethods.GetWindowThreadProcessId(hwnd, out _);
        bool a1 = false, a2 = false, a3 = false;
        uint prevTimeout = 0;
        bool gotTimeout = NativeMethods.SystemParametersInfoGet(NativeMethods.SPI_GETFOREGROUNDLOCKTIMEOUT, 0, ref prevTimeout, 0);
        try
        {
            if (fgThread != 0 && fgThread != my) a1 = NativeMethods.AttachThreadInput(my, fgThread, true);
            if (targetThread != 0 && targetThread != my && targetThread != fgThread)
                a2 = NativeMethods.AttachThreadInput(my, targetThread, true);
            if (fgThread != 0 && targetThread != 0 && fgThread != targetThread)
                a3 = NativeMethods.AttachThreadInput(fgThread, targetThread, true);
            NativeMethods.SystemParametersInfoSet(NativeMethods.SPI_SETFOREGROUNDLOCKTIMEOUT, 0, IntPtr.Zero, 0);
            NativeMethods.BringWindowToTop(hwnd);
            bool ok = NativeMethods.SetForegroundWindow(hwnd);
            if (!ok)
            {
                NativeMethods.keybd_event((byte)NativeMethods.VK_MENU, 0, 0, UIntPtr.Zero);
                NativeMethods.keybd_event((byte)NativeMethods.VK_MENU, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
                ok = NativeMethods.SetForegroundWindow(hwnd);
            }
            return ok;
        }
        catch { return false; }
        finally
        {
            if (gotTimeout)
                NativeMethods.SystemParametersInfoSet(NativeMethods.SPI_SETFOREGROUNDLOCKTIMEOUT, 0, (IntPtr)prevTimeout, 0);
            if (a3) NativeMethods.AttachThreadInput(fgThread, targetThread, false);
            if (a2) NativeMethods.AttachThreadInput(my, targetThread, false);
            if (a1) NativeMethods.AttachThreadInput(my, fgThread, false);
        }
    }

    private static void ApplyTunables()
    {
        LayoutManager.Gap = Math.Clamp(AppTheme.TileGap, 8, 240);
        Camera.DurationScale = 100f / Math.Clamp(AppTheme.AnimSpeed, 30, 300);
    }

    private void ApplyHotkeys()
    {
        _hook.SummonMods = AppTheme.SummonMods;
        _hook.SummonKey = AppTheme.SummonKey;
        _hook.CommitKey = AppTheme.CommitKey;
        _hook.CancelKey = AppTheme.CancelKey;
        _hook.MoveUpKey = AppTheme.MoveUpKey;
        _hook.MoveDownKey = AppTheme.MoveDownKey;
        _hook.MoveLeftKey = AppTheme.MoveLeftKey;
        _hook.MoveRightKey = AppTheme.MoveRightKey;
    }

    private float _lastSafeTop = -1f, _lastSafeBottom = -1f;

    /// <summary>Height of the LaptopedUI top bar (seelen-ui "Fancy Toolbar" window) on this
    /// monitor, or 0 when there is none. Read from the window rect rather than the system work
    /// area because the bar's AppBar reservation is not always reflected there.</summary>
    private static float ShellTopBarInset(Rectangle monitor)
    {
        float inset = 0f;
        try
        {
            NativeMethods.EnumWindows((h, _) =>
            {
                if (!NativeMethods.IsWindowVisible(h)) return true;
                if (NativeMethods.WindowClass(h) != "Tauri Window") return true;
                if (WindowScanner.ProcessNameForWindow(h) != "seelen-ui") return true;
                var sb = new System.Text.StringBuilder(64);
                NativeMethods.GetWindowText(h, sb, sb.Capacity);
                if (sb.ToString() != "Fancy Toolbar") return true;
                if (NativeMethods.IsIconic(h)) return true;
                if (!NativeMethods.GetWindowRect(h, out NativeMethods.RECT r)) return true;
                var bar = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                // Only a wide strip docked to the top edge of this monitor.
                if (bar.Width < monitor.Width / 2 || bar.Height <= 0 || bar.Height > monitor.Height / 4) return true;
                if (bar.Top > monitor.Top + 12 || bar.Bottom <= monitor.Top + 4) return true;
                if (bar.Right <= monitor.Left || bar.Left >= monitor.Right) return true;
                inset = MathF.Max(inset, bar.Bottom - monitor.Top);
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return inset;
    }

    private void ApplySafeArea()
    {
        if (_renderer == null) return;
        Rectangle monitor = _overlayMonitorBounds != Rectangle.Empty
            ? _overlayMonitorBounds
            : ResolveOverlayMonitorBounds(_overlayAnchorHwnd);
        Rectangle workArea = monitor;
        string deviceName = "";
        try
        {
            var scr = Screen.FromRectangle(monitor);
            if (scr != null) { workArea = scr.WorkingArea; deviceName = ControlPipe.NormalizeMonitorName(scr.DeviceName); }
        }
        catch { }
        var (top, bottom) = MonitorGeometry.SafeAreaInsets(monitor, workArea);
        float workTop = top, workBottom = bottom;
        // A shell that does not register an AppBar (e.g. LaptopedUI) reports its dock rect over the
        // control pipe; fold bottom/top docks into the safe area for this monitor.
        if (deviceName.Length > 0 && _dockRects.TryGetValue(deviceName, out Rectangle dock) &&
            dock.Width > 0 && dock.Height > 0 && dock.Left < monitor.Right && dock.Right > monitor.Left &&
            dock.Top >= monitor.Top && dock.Bottom <= monitor.Bottom)
        {
            top = MathF.Max(top, MathF.Max(0, dock.Top - monitor.Top));
            bottom = MathF.Max(bottom, MathF.Max(0, monitor.Bottom - dock.Bottom));
        }
        // LaptopedUI's top bar is registered as an AppBar, but Explorer does not reliably keep
        // its work-area reservation (the reservation drops out after the bar hides for a
        // fullscreen app), so derive the strip from the toolbar window itself too.
        float barTop = HostShell.IsLaptopedUiRunning() ? ShellTopBarInset(monitor) : 0f;
        if (barTop > top) top = barTop;
        if (top != _lastSafeTop || bottom != _lastSafeBottom)
        {
            _lastSafeTop = top;
            _lastSafeBottom = bottom;
            Core.Log.Write($"safe-area: top={top:0} bottom={bottom:0} (work={workTop:0}/{workBottom:0} bar={barTop:0})");
        }
        _safeTopPx = top;
        _safeBottomPx = bottom;
        SyncCameraViewportToSafeArea();
        _renderer.SetSafeArea(top, bottom);
        ApplyCanvasRegion(top, bottom);
    }

    /// <summary>Camera maps world coordinates into the visible canvas area (between the shell top/bottom safe areas), so centred tiles/windows sit in the middle of what is actually visible.</summary>
    private void SyncCameraViewportToSafeArea()
    {
        float w = Math.Max(1, ClientSize.Width), h = Math.Max(1, ClientSize.Height);
        float top = Math.Max(0f, _safeTopPx), bottom = Math.Max(0f, _safeBottomPx);
        float visH = Math.Max(1f, h - top - bottom);
        _camera.ViewCenterOffset = new Vector2(0f, top);
        _camera.Viewport = new Vector2(w, visH);
    }

    private int _regionTop = -1, _regionBottom = -1;

    /// <summary>Carves the shell's reserved strips out of the always-open desktop canvas: the top
    /// bar (WorkArea top inset) and any dock strip reported via set-dock-rect / the bottom WorkArea
    /// inset stay visible and clickable instead of being covered by the overlay window.</summary>
    private void ApplyCanvasRegion(float topInset, float bottomInset)
    {
        if (!IsHandleCreated) return;
        int w = Math.Max(1, ClientSize.Width), h = Math.Max(1, ClientSize.Height);
        int top = (int)MathF.Round(MathF.Max(0f, topInset));
        int bottom = (int)MathF.Round(MathF.Max(0f, bottomInset));
        if (top + bottom >= h) { top = 0; bottom = 0; }
        if (top == _regionTop && bottom == _regionBottom) return;
        _regionTop = top;
        _regionBottom = bottom;
        if (top <= 0 && bottom <= 0)
        {
            NativeMethods.SetWindowRgn(Handle, IntPtr.Zero, true);
            try { _dwmThumbs?.InvalidateProperties(); } catch { }
            return;
        }
        IntPtr rgn = NativeMethods.CreateRectRgn(0, top, w, h - bottom);
        if (rgn == IntPtr.Zero) return;
        if (NativeMethods.SetWindowRgn(Handle, rgn, true) == 0) NativeMethods.DeleteObject(rgn);
        try { _dwmThumbs?.InvalidateProperties(); } catch { }
    }

    private static void ResumeWallpaperEngine(IntPtr weWindow)
    {
        try
        {
            NativeMethods.GetWindowThreadProcessId(weWindow, out uint pid);
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            string? exe = p.MainModule?.FileName;
            if (string.IsNullOrEmpty(exe)) return;
            string? dir = Path.GetDirectoryName(exe);
            if (!ShellLauncher.TryLaunch(exe, "-control play", dir))
                Core.Log.Write("Wallpaper Engine could not be resumed through the shell");
        }
        catch (Exception ex) { Core.Log.Ex("ResumeWallpaperEngine", ex); }
    }

    private bool _iconsHidden;

    private void SetDesktopIconsHidden(bool hide)
    {
        if (hide == _iconsHidden) return;
        IntPtr host = NativeMethods.GetDesktopIconHost();
        if (host == IntPtr.Zero) return;
        NativeMethods.ShowWindow(host, hide ? NativeMethods.SW_HIDE : NativeMethods.SW_SHOW);
        _iconsHidden = hide;
    }

    private IntPtr _wpAnimated;
    private bool _wpInit;

    private void SyncWallpaper(bool force = false)
    {
        if (_captures == null) return;
        if (!AppTheme.UseWallpaper || CanvasShaders.IsActive(AppTheme))
        {
            // The infinite-canvas shader background replaces the captured desktop wallpaper, so
            // there is no live wallpaper session to keep running.
            _captures.ClearWallpaper();
            _captures.ClearStaticWallpaper();
            _wpInit = false;
            return;
        }

        bool win11 = NativeMethods.IsWindows11;

        // Fast path: the wallpaper setup almost never changes between opens, but the full sync reads
        // the registry, enumerates every top-level window, and spawns a wallpaper.exe control
        // process - ~15-30ms of UI-thread work for nothing. If the cached animated window is still
        // valid, just re-assert the (cheap, early-returning) bitmap targets and skip all of that.
        if (!force && _wpInit && win11 && _wpAnimated != IntPtr.Zero && NativeMethods.IsWindow(_wpAnimated))
        {
            IntPtr t = NativeMethods.GetAncestor(_wpAnimated, NativeMethods.GA_ROOT);
            SetDesktopIconsHidden(!AppTheme.ShowDesktopIcons);
            if (t != IntPtr.Zero) _captures.SetWallpaper(t);
            return;
        }

        string wp = NativeMethods.GetWallpaperPath();
        _captures.SetStaticWallpaper(wp);

        // Windows 10: live-capturing the animated/desktop wallpaper window via WGC is unreliable,
        // so just use the static desktop image as the backdrop (covers both static and animated
        // wallpapers - the static frame shows either way). The Win11 path below is unchanged.
        if (!win11)
        {
            _captures.ClearWallpaper();
            return;
        }

        IntPtr animated = NativeMethods.FindAnimatedWallpaperWindow();
        _wpAnimated = animated;
        _wpInit = true;

        if (animated != IntPtr.Zero)
        {

            IntPtr target = win11 ? NativeMethods.GetAncestor(animated, NativeMethods.GA_ROOT) : animated;
            SetDesktopIconsHidden(win11 && !AppTheme.ShowDesktopIcons);
            ResumeWallpaperEngine(animated);
            if (target != IntPtr.Zero) _captures.SetWallpaper(target);
            else _captures.ClearWallpaper();
            return;
        }

        if (AppTheme.ShowDesktopIcons)
        {

            SetDesktopIconsHidden(false);
            IntPtr target = win11 ? NativeMethods.FindWindow("Progman", null) : IntPtr.Zero;
            if (target != IntPtr.Zero) _captures.SetWallpaper(target);
            else _captures.ClearWallpaper();
        }
        else
        {

            _captures.ClearWallpaper();
        }
    }

    private void ToggleSettings()
    {
        if (_settings != null && !_settings.IsDisposed)
        {
            _settings.Close();
            _settings = null;
            return;
        }

        _settings = new SettingsForm(AppTheme, _hook);
        _settings.Changed += () =>
        {
            _renderer?.ApplyTheme(AppTheme); ApplyTunables(); SyncWallpaper(true);
            ApplyHotkeys();
            // Explicitly turning takeover back on in Settings is consent.
            if (AppTheme.TrackpadEnabled && AppTheme.TakeOverSystemTouchpadGestures &&
                AppTheme.TouchpadTakeoverConsent != 1)
                AppTheme.TouchpadTakeoverConsent = 1;
            RefreshFullRateWindows();
            ApplyPreviewScale();
            RefreshVisibleWidgets();
            ApplySystemTouchpadTakeover();
            if (!AppTheme.ShowPaintButton) { _draw.Active = false; _drawing = null; }
            _renderDirty = true;
        };
        _settings.RearrangeRequested += RearrangeAll;
        _settings.FormClosed += (_, _) => _settings = null;
        _settings.Show(this);
    }

    private void EnsureAlwaysOpenCanvas()
    {
        if (!_alwaysOpen || _exitRequested != 0 || _open || _committing) return;
        if (_settings != null && !_settings.IsDisposed) return;
        ShowCanvas(NativeMethods.GetForegroundWindow());
    }

    private void HideOverlay()
    {
        if (_alwaysOpen && _exitRequested == 0)
        {
            // LaptopedWM is the desktop under LaptopedUI: requests to close (Esc, commit,
            // quick-launch, shell close-overview) return to the canvas instead of hiding it.
            _committing = false;
            _commitKeepOpen = false;
            _commitElapsed = 0f;
            _promotedKeepOnHide = false;
            _editingPin = null;
            _connectMode = false;
            _connectFromIdx = -1;
            _showCheatsheet = false;
            _draw.Active = false;
            _drawing = null;
            _renderDirty = true;
            return;
        }
        bool wasOpenForControl = _open;
        StopSwipeSwitching();
        CancelPanMomentum();
        SetTouchpadActive(false);
        if (_settings != null && !_settings.IsDisposed) { _settings.Close(); _settings = null; }
        _open = false;
        _committing = false;
        HandlePromotionOnHide();
        bool completingTutorialClose = _tutorialStep == (int)TutorialStep.CloseOverlay &&
            !_tutorialSuppressCloseOnce && _exitRequested == 0;
        _tutorialSuppressCloseOnce = false;
        _hook.OverlayOpen = false;
        _closed.Clear();
        _drillApp = null;
        _hoverIndex = -1;
        _hoverClose = false;
        _snapTarget = -1;
        _editingPin = null;
        _pinDrag = -1;
        _hoverPin = -1;
        _resizing = null;
        _pinResizeDrag = false;
        _commitTargetHwnd = IntPtr.Zero;
        _bookmarkTargetHwnd = IntPtr.Zero;
        _hoverBookmarkSlot = -1;
        _pauseCapturesForFullscreen = false;
        _draw.Active = false;
        _drawing = null;
        _erasing = false;
        _drawPanning = false;
        _connectMode = false;
        _connectFromIdx = -1;
        _tileResize = -1;
        _tileResizeEdge = ResizeEdge.None;
        _tileResizeMoved = false;
        _shelfDrag = -1;
        _shelfDragMoved = false;
        _shelfDragItems = null;
        _standInDrag = -1;
        _standInDragged = false;
        _hoverStandIn = -1;
        _visibleStandIns.Clear();
        _pendingSuspends.Clear();
        _widgetDrag = -1;
        _widgetDragged = false;
        _widgetResizeDrag = false;
        _resizingWidgetId = null;
        _hoverWidget = -1;
        _visiblePins.Clear();
        _hoverPin = -1;
        _hoverPinClose = false;
        _showCheatsheet = false;
        Cursor = Cursors.Default;
        _wsLabelDrag = null;
        SetDesktopIconsHidden(false);

        if (_captures != null)
        {
            _captures.SaveSnapshots();
            _captures.ClearStaticWallpaper();
            _captures.PauseAll();
            _captures.PauseWallpaper();
            _captures.TrimCaches();
        }
        _renderer?.OnOverlayHidden();
        ClearDwmThumbnails();
        Hide();
        if (completingTutorialClose) CompleteTutorialStep(TutorialStep.CloseOverlay);
        if (_tutorialReopenPending)
        {
            _tutorialReopenPending = false;
            ShowTutorialBalloon("LaptopedWM", "Reopen the canvas with Alt+Tab or a 3-finger swipe up.");
        }
        _tutorialClickSwallowed = false;
        _drawSaveDebounce.Flush();
        _widgetSaveDebounce.Flush();
        LayoutStore.Save(SavedPositions);
        SizeStore.Save(SavedSizes);
        DesktopShelfStore.Save(SavedShelfPositions);
        PinStore.Save(_pins);
        DrawStore.Save(_strokes);
        SaveWorkspaces();
        StandInStore.Save(_standIns);
        if (wasOpenForControl) BroadcastOverviewClosed();
    }

    private void PostToUi(Action action)
    {
        if (!IsHandleCreated) return;
        try { BeginInvoke(action); } catch { }
    }

    private void OnAltTab(bool shift)
    {
        if (_open)
        {
            if (NativeMethods.GetForegroundWindow() != Handle && _promotedHwnd != IntPtr.Zero)
            {
                // Overview key while an app is focused: come back to the canvas and re-zoom to
                // fit all windows (the focused app reverts to its preview).
                ReturnFocusToOverlayForCanvasInput();
                ClearHoverState();
                _promoteArmed = false;
                if (_items.Count > 0) _camera.FitAll(_items, animate: true);
                _renderDirty = true;
                return;
            }
            CycleSelection(shift);
            return;
        }

        try
        {
            ApplyTunables();

            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != Handle && IsFullscreenWindow(fg) && NeedsEscape(fg))
            {
                SendCleanEscape();
                for (int i = 0; i < 12 && IsFullscreenWindow(fg); i++)
                    System.Threading.Thread.Sleep(8);
            }

            BumpMru(NativeMethods.GetForegroundWindow());
            _drillApp = null;
            BuildItems();

            IntPtr fgRoot = fg != IntPtr.Zero ? NativeMethods.GetAncestor(fg, NativeMethods.GA_ROOT) : IntPtr.Zero;
            _spawnOpen = fgRoot == IntPtr.Zero ||
                !_items.Any(it => it.Hwnd == fgRoot || it.StackHwnds.Contains(fgRoot));
            IntPtr fgWin = fgRoot != IntPtr.Zero ? fgRoot : fg;
            _pauseCapturesForFullscreen = AppTheme.PauseFullscreenCaptures &&
                IsFullscreenAppWindow(fgWin) && !IsFullRateWindow(fgWin);

            _quickIndex = (shift && _items.Count > 1) ? _items.Count - 1 : 0;
            ShowCanvas(fgWin);
        }
        catch (Exception ex)
        {

            Core.Log.Write($"EX OpenCanvas: {ex}");
            CloseOverlay(false);
            _tray.BalloonTipTitle = "LaptopedWM error";
            _tray.BalloonTipText = ex.Message;
            _tray.ShowBalloonTip(4000);
        }
    }

    private void InitializeRawTouchpad()
    {
        try
        {
            var raw = new TouchpadRawInput();
            _touchpadRaw = raw;
            TouchpadDebug.Write($"InitializeRawTouchpad: available={raw.IsAvailable}");

            raw.FourSwipe += dir => PostToUi(() => OnRawFourSwipe(dir));
            raw.FourTap += () => PostToUi(OnRawFourTap);
            raw.TwoFingerPan += (dx, dy) => PostToUi(() => OnRawTwoFingerPan(dx, dy));
            raw.ThreeFingerPan += (dx, dy) => PostToUi(() => OnRawThreeFingerPan(dx, dy));
            // Two-finger pan belongs to the canvas only: over a focused app window the app
            // keeps its own two-finger scroll.
            raw.TwoFingerPanAllowed = () => _open && !_committing && PointerOverCanvas();

            _swipeDismissTimer.Tick += SwipeDismissTick;
        }
        catch (Exception ex)
        {
            Core.Log.Ex("InitializeRawTouchpad", ex);
            _touchpadRaw = null;
        }
    }

    /// <summary>True when the pointer is over this overlay's own surface (the canvas), not over
    /// a real app window or shell surface on top of it.</summary>
    private bool PointerOverCanvas()
    {
        if (!_open) return false;
        Point screen = Cursor.Position;
        IntPtr hit = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = screen.X, Y = screen.Y });
        if (hit == IntPtr.Zero) return false;
        IntPtr root = NativeMethods.GetAncestor(hit, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero) root = hit;
        return root == Handle;
    }

    /// <summary>Two-finger scroll from the precision touchpad on the canvas: pans the canvas
    /// (and hands focus back to the canvas so a focused window reverts to its preview). Over a
    /// real app window the raw listener stays out of the way and the app scrolls itself.</summary>
    private void OnRawTwoFingerPan(float dx, float dy)
    {
        if (!_open || _committing || _touchpadRaw == null) return;
        if (!PointerOverCanvas()) return;
        ApplyRawPanDelta(dx, dy);
    }

    /// <summary>Three-finger drag: free canvas pan in any direction, anywhere (also while a
    /// focused app window sits over the canvas).</summary>
    private void OnRawThreeFingerPan(float dx, float dy)
    {
        if (!_open || _committing) return;
        if (!AppTheme.TrackpadEnabled || !AppTheme.GestureThreeFingerSwipes) return;
        ApplyRawPanDelta(dx, dy);
    }

    private void ApplyRawPanDelta(float dx, float dy)
    {
        Vector2 delta = new Vector2(dx * Math.Max(1, ClientSize.Width) * 0.9f,
                                    dy * Math.Max(1, ClientSize.Height) * 1.5f);
        if (delta.LengthSquared() < 0.04f) return;
        ReturnFocusToOverlayForCanvasInput();
        ApplyPan(delta);
        _renderDirty = true;
    }

    private void OnApplicationExit(object? sender, EventArgs e)
    {
        try { SystemTouchpadSettings.Restore(); }
        catch (Exception ex) { Core.Log.Ex("OnApplicationExit", ex); }
    }

    /// <summary>One-time consent before taking over Windows' native touchpad gestures. Any result
    /// other than explicit acceptance leaves the system settings untouched and is remembered as
    /// declined, so the prompt never repeats.</summary>
    private void ShowTouchpadTakeoverConsentIfNeeded()
    {
        if (_exitRequested != 0) return;
        if (!AppTheme.TrackpadEnabled || !AppTheme.TakeOverSystemTouchpadGestures) return;
        if (AppTheme.TouchpadTakeoverConsent != 0) return;

        var page = new TaskDialogPage
        {
            Caption = "LaptopedWM",
            Heading = "Use LaptopedWM trackpad gestures?",
            Text = "While LaptopedWM is running it turns off Windows' three-finger slide and " +
                   "four-finger tap gestures so three-finger swipes open the canvas instead.\n\n" +
                   "Your original Windows settings are saved first and restored when LaptopedWM exits. " +
                   "You can change this later in Settings → Trackpad.",
            Icon = TaskDialogIcon.Information,
        };
        var accept = new TaskDialogButton("Use LaptopedWM gestures");
        var decline = new TaskDialogButton("Keep Windows gestures");
        page.Buttons.Add(accept);
        page.Buttons.Add(decline);
        page.Created += (_, _) => BringTaskDialogToFront(page);

        TaskDialogButton? result;
        try { result = TaskDialog.ShowDialog(page); }
        catch (Exception ex)
        {
            Core.Log.Ex("TouchpadConsent.ShowDialog", ex);
            result = null;
        }

        if (result == accept)
        {
            AppTheme.TouchpadTakeoverConsent = 1;
            Core.Log.Write("Touchpad: takeover consent accepted");
        }
        else
        {
            AppTheme.TouchpadTakeoverConsent = 2;
            AppTheme.TakeOverSystemTouchpadGestures = false;
            Core.Log.Write("Touchpad: takeover consent declined");
        }
        ThemeStore.Save(AppTheme);
        ApplySystemTouchpadTakeover();
    }

    private void ApplySystemTouchpadTakeover()
    {
        bool takeover = AppTheme.TrackpadEnabled && AppTheme.TakeOverSystemTouchpadGestures &&
            AppTheme.HasTouchpadTakeoverConsent;
        if (_touchpadRaw != null) _touchpadRaw.TakeOverSystemGestures = takeover;
        SystemTouchpadSettings.ApplyTakeover(takeover);
    }

    private void DisposeRawTouchpad()
    {
        StopSwipeSwitching();
        _swipeDismissTimer.Tick -= SwipeDismissTick;
        _swipeDismissTimer.Dispose();
        var raw = _touchpadRaw;
        _touchpadRaw = null;
        try { raw?.Dispose(); }
        catch (Exception ex) { Core.Log.Ex("DisposeRawTouchpad", ex); }
    }

    private void StartSwipeSwitching()
    {
        _swipeSwitching = true;
        _swipeBeginTicks = Environment.TickCount64;
        if (!_swipeDismissTimer.Enabled) _swipeDismissTimer.Start();
    }

    private void StopSwipeSwitching()
    {
        _swipeSwitching = false;
        if (_swipeDismissTimer.Enabled) _swipeDismissTimer.Stop();
    }

    /// <summary>
    /// Shell surfaces that a touchpad gesture can open beside our overlay: Explorer's task
    /// switcher (MultitaskingViewFrame) and the CoreWindow-hosted Task View / notification
    /// surface. While our swipe owns the gesture, these are closed again with direct Escape
    /// messages (not a global key injection, so the hook and other apps never see it).
    /// </summary>
    private static bool IsShellOverlayWindow(IntPtr hwnd) =>
        NativeMethods.WindowClass(hwnd) is "MultitaskingViewFrame" or "Windows.UI.Core.CoreWindow";

    private static void DismissExplorerSwitcher(IntPtr? only = null)
    {
        try
        {
            IntPtr target = only ?? NativeMethods.GetForegroundWindow();
            if (target == IntPtr.Zero) return;
            if (!IsShellOverlayWindow(target)) return;
            NativeMethods.PostMessage(target, WM_KEYDOWN, (IntPtr)NativeMethods.VK_ESCAPE, IntPtr.Zero);
            NativeMethods.PostMessage(target, WM_KEYUP, (IntPtr)NativeMethods.VK_ESCAPE, IntPtr.Zero);
        }
        catch (Exception ex) { Core.Log.Ex("DismissExplorerSwitcher", ex); }
    }

    private void SwipeDismissTick(object? sender, EventArgs e)
    {
        if (!_swipeSwitching) { _swipeDismissTimer.Stop(); return; }
        try
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg != IntPtr.Zero && IsShellOverlayWindow(fg))
            {
                DismissExplorerSwitcher(fg);
                return;
            }

            if (_open && !_committing && fg != Handle)
            {
                StealForeground();
                Activate();
                BringToFront();
            }

            if (Environment.TickCount64 - _swipeBeginTicks > 2000)
                StopSwipeSwitching();
        }
        catch (Exception ex)
        {
            Core.Log.Ex("SwipeDismissTick", ex);
            StopSwipeSwitching();
        }
    }

    private void OnRawFourSwipe(NavKey dir)
    {
        // 4-finger swipe: snap to the nearest window in the direction of the pan and focus it.
        // Fingers moving left pan the canvas left (content follows the fingers), which brings
        // the windows to the RIGHT into view, so the switch direction is opposite the finger
        // direction. The raw tracker is the authoritative four-finger source (the OS gesture
        // controller misses staggered finger placement); it fires once per gesture.
        if (_committing) return;
        if (!AppTheme.TrackpadEnabled || !AppTheme.GestureFourFingerSwipes) return;
        if (_open)
        {
            if (dir is NavKey.Left or NavKey.Right or NavKey.Up or NavKey.Down)
                SwitchWindowInDirection(-DirectionVector(dir));
            return;
        }
        if (dir is NavKey.Left or NavKey.Right) return;
        StartSwipeSwitching();
        OnAltTab(false);
        if (_open) ToggleOverview();
    }

    private void OnRawFourTap()
    {
        // Four-finger tap while closed: open LaptopedWM in overview instead of leaving it to the
        // shell's notification surface. While open, the controller handles the four-finger tap.
        if (_open || _committing) return;
        if (!AppTheme.TrackpadEnabled || !AppTheme.GestureFourFingerTap) return;
        StartSwipeSwitching();
        OnAltTab(false);
        if (_open) ToggleOverview();
    }

    private void OnOverview()
    {
        if (_committing) return;
        if (_open)
        {
            ToggleOverview();
            return;
        }
        OnAltTab(false);
        if (_open) ToggleOverview();
    }

    private void OnTouchpadHomeToggle()
    {
        if (!_open || _committing || _editingPin != null) return;
        if (!AppTheme.TrackpadEnabled || !AppTheme.GestureThreeFingerSwipes) return;
        ToggleHome();
    }

    private void OnTouchpadFocusNearest(NavKey dir)
    {
        if (!_open || _committing || _editingPin != null || _settings != null) return;
        SwitchWindowInDirection(DirectionVector(dir));
    }

    /// <summary>Alt+Tab / Alt+Shift+Tab: move to the nearest window to the right / left of the
    /// current selection (spatial, not Windows' MRU order), wrapping at the ends so repeated
    /// presses visit every window.</summary>
    private void CycleSelection(bool shift)
    {
        if (_items.Count == 0 || _committing || _items.Count == 1) return;
        Vector2 dir = DirectionVector(shift ? NavKey.Left : NavKey.Right);
        int best = PickFromSelection(dir, currentDesktopOnly: true);
        if (best < 0) best = SpatialNav.PickWrapAround(ItemCenters(), _selected, dir, IsCurrentDesktopItem);
        if (best < 0 || best == _selected) return;
        _selected = best;
        _camera.PanTargetTo(_items[_selected].WorldCenter);
    }

    private void OnNav(NavKey key, bool shift)
    {
        if (!_open) return;

        if (_showCheatsheet)
        {
            _showCheatsheet = false;
            if (key == NavKey.Escape) return;
        }

        if (_editingPin != null)
        {
            if (key == NavKey.Enter && shift) { _editingPin.Text += "\n"; GrowNoteIfNeeded(_editingPin); }
            else if (key == NavKey.Enter || key == NavKey.Escape) { _editingPin = null; PinStore.Save(_pins); }
            return;
        }

        if (_resizing != null && key == NavKey.Escape) { _resizing = null; return; }

        if (key == NavKey.Escape)
        {
            if (_connectMode) { _connectMode = false; _connectFromIdx = -1; return; }
            if (Drilled) ExitDrill();
            else CloseOverlay(false);
            return;
        }
        if (_committing) return;
        switch (key)
        {
            case NavKey.Enter:
                if (_selected >= 0) BeginCommit(_selected);
                else if (_bookmarkTargetHwnd != IntPtr.Zero) BeginCommitHwnd(_bookmarkTargetHwnd);
                break;
            case NavKey.Left:
            case NavKey.Up:
            case NavKey.Right:
            case NavKey.Down:
                if (shift) NudgeWindow(key);
                else MoveSelection(key);
                break;
        }
    }

    private bool TryAdaptivePan(Vector2 contentDelta, double durationMs)
    {
        if (!AppTheme.AdaptivePan) return false;
        NavKey? dir = AdaptivePanMath.Classify(contentDelta, durationMs, AppTheme.AdaptivePanMs);
        if (dir == null) return false;
        return TryMoveSelection(dir.Value);
    }

    private bool TryMoveSelection(NavKey dir)
    {
        int before = _selected;
        MoveSelection(dir);
        return _selected != before;
    }

    private void NudgeWindow(NavKey dir)
    {
        if (Drilled) return;
        if (_selected < 0 || _selected >= _items.Count) return;
        Vector2 d = dir switch
        {
            NavKey.Left => new Vector2(-NudgeStep, 0),
            NavKey.Right => new Vector2(NudgeStep, 0),
            NavKey.Up => new Vector2(0, -NudgeStep),
            NavKey.Down => new Vector2(0, NudgeStep),
            _ => Vector2.Zero,
        };
        _items[_selected].WorldPos += d;
        Remember(_items[_selected]);
    }

    private static void Remember(WindowItem it)
    {
        if (it.IsOtherDesktop) return; // shelf positions are derived, never persisted
        SavedPositions[it.LayoutKey] = it.Sliding ? it.SlideTarget : it.WorldPos;
        SavedPositions[it.StableKey] = SavedPositions[it.LayoutKey];
    }

    private void UpdateSnapTarget()
    {
        _snapTarget = -1;
        if (!AppTheme.DragToTile) return;
        if (_tileDrag < 0 || _tileDrag >= _items.Count) return;
        var a = _items[_tileDrag];
        float aArea = MathF.Max(1f, a.WorldSize.X * a.WorldSize.Y);
        float best = 0f;
        for (int i = 0; i < _items.Count; i++)
        {
            if (i == _tileDrag) continue;
            var b = _items[i];
            if (b.IsOtherDesktop) continue; // window snapping only applies to the current desktop
            float ox = MathF.Max(0f, MathF.Min(a.WorldPos.X + a.WorldSize.X, b.WorldPos.X + b.WorldSize.X) - MathF.Max(a.WorldPos.X, b.WorldPos.X));
            float oy = MathF.Max(0f, MathF.Min(a.WorldPos.Y + a.WorldSize.Y, b.WorldPos.Y + b.WorldSize.Y) - MathF.Max(a.WorldPos.Y, b.WorldPos.Y));
            float overlap = ox * oy;
            float frac = overlap / MathF.Min(aArea, MathF.Max(1f, b.WorldSize.X * b.WorldSize.Y));
            if (frac > 0.4f && overlap > best) { best = overlap; _snapTarget = i; }
        }
    }

    private void StepTileSlides(float dt)
    {
        float rate = 13f * (Math.Clamp(AppTheme.SettleSpeed, 40, 200) / 100f);
        float k = 1f - MathF.Exp(-dt * rate);
        foreach (var it in _items)
        {
            if (!it.Sliding) continue;
            it.WorldPos = Vector2.Lerp(it.WorldPos, it.SlideTarget, k);
            if ((it.SlideTarget - it.WorldPos).LengthSquared() < 0.25f)
            {
                it.WorldPos = it.SlideTarget;
                it.Sliding = false;
            }
        }
    }

    private void TakeScreenshot()
    {
        if (_renderer == null) return;
        string dir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "LaptopedWM");
        string path = System.IO.Path.Combine(dir, $"LaptopedWM_{DateTime.Now:yyyyMMdd_HHmmss}.png");
        _renderer.RequestScreenshot(path);
        _renderDirty = true;
        _tray.BalloonTipTitle = "Screenshot copied";
        _tray.BalloonTipText = "On the clipboard, and saved to " + path;
        _tray.ShowBalloonTip(2500);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!_open || _committing) { base.OnKeyDown(e); return; }

        if (_editingPin != null) { base.OnKeyDown(e); return; }

        int mods = CurrentModifiers();
        if (ShortcutResolver.TryMatch(AppTheme, mods, e.KeyCode, out string action))
        {
            ExecuteShortcut(action);
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        if ((mods & AltTabHook.ModCtrl) != 0 &&
            (mods & (AltTabHook.ModAlt | AltTabHook.ModWin)) == 0)
        {
            if (e.KeyCode == Keys.Z)
            {
                if ((mods & AltTabHook.ModShift) != 0) RedoLayout(); else UndoLayout();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.Y)
            {
                RedoLayout();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
        }
        base.OnKeyDown(e);
    }

    private static int CurrentModifiers()
    {
        var m = ModifierKeys;
        int mods = 0;
        if ((m & Keys.Alt) != 0) mods |= AltTabHook.ModAlt;
        if ((m & Keys.Control) != 0) mods |= AltTabHook.ModCtrl;
        if ((m & Keys.Shift) != 0) mods |= AltTabHook.ModShift;
        if ((NativeMethods.GetAsyncKeyState((int)NativeMethods.VK_LWIN) & 0x8000) != 0 ||
            (NativeMethods.GetAsyncKeyState((int)NativeMethods.VK_RWIN) & 0x8000) != 0)
            mods |= AltTabHook.ModWin;
        return mods;
    }

    private void ExecuteShortcut(string action)
    {
        switch (action)
        {
            case "overview": ToggleOverview(); break;
            case "home": ToggleHome(); break;
            case "focus_fill":
                if (_selected >= 0) { _camera.FocusFill(_items[_selected], 0.28f); ArmPromotion(); }
                break;
            case "center":
                if (_selected >= 0) _camera.CenterOn(_items[_selected].WorldCenter);
                break;
            case "zoom_in": _camera.ZoomStep(1.18f); ArmPromotion(); break;
            case "zoom_out": _camera.ZoomStep(1f / 1.18f); break;
            case "zoom_reset": _camera.ResetZoom(); break;
            case "rearrange": RearrangeAll(); break;
            case "screenshot": TakeScreenshot(); break;
            case "bookmark_jump_1": JumpBookmark(1); break;
            case "bookmark_jump_2": JumpBookmark(2); break;
            case "bookmark_jump_3": JumpBookmark(3); break;
            case "bookmark_jump_4": JumpBookmark(4); break;
            case "bookmark_save_1": SaveBookmark(1); break;
            case "bookmark_save_2": SaveBookmark(2); break;
            case "bookmark_save_3": SaveBookmark(3); break;
            case "bookmark_save_4": SaveBookmark(4); break;
        }
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (_open && _editingPin != null)
        {
            char c = e.KeyChar;
            if (c == '\b') { if (_editingPin.Text.Length > 0) _editingPin.Text = _editingPin.Text[..^1]; }
            else if (!char.IsControl(c)) _editingPin.Text += c;
            GrowNoteIfNeeded(_editingPin);
            e.Handled = true;
            return;
        }
        if (_open && e.KeyChar == '?')
        {
            _showCheatsheet = !_showCheatsheet;
            e.Handled = true;
            return;
        }
        base.OnKeyPress(e);
    }

    private void MoveSelection(NavKey dir)
    {
        if (_items.Count == 0) return;
        if (_selected < 0) { _selected = 0; _camera.CenterOn(_items[0].WorldCenter); return; }

        int best = PickFromSelection(DirectionVector(dir));
        if (best >= 0)
        {
            _selected = best;
            _camera.PanTargetTo(_items[_selected].WorldCenter);
        }
    }

    private static Vector2 DirectionVector(NavKey dir) => dir switch
    {
        NavKey.Left => new Vector2(-1f, 0f),
        NavKey.Right => new Vector2(1f, 0f),
        NavKey.Up => new Vector2(0f, -1f),
        NavKey.Down => new Vector2(0f, 1f),
        _ => Vector2.Zero,
    };

    private List<Vector2> ItemCenters()
    {
        var centers = new List<Vector2>(_items.Count);
        foreach (WindowItem it in _items) centers.Add(it.WorldCenter);
        return centers;
    }

    private int PickFromSelection(Vector2 direction, bool currentDesktopOnly = false) =>
        currentDesktopOnly
            ? SpatialNav.PickInDirection(ItemCenters(), _selected, direction, IsCurrentDesktopItem)
            : SpatialNav.PickInDirection(ItemCenters(), _selected, direction);

    private bool IsCurrentDesktopItem(int i) => i >= 0 && i < _items.Count && !_items[i].IsOtherDesktop;

    /// <summary>
    /// Directional window switch (4-finger swipe, Win+Arrow, Ctrl+Win+Arrow): operates in the
    /// CANVAS, not on desktop window focus — the nearest window tile in the pan direction is
    /// selected (current virtual desktop only, wrapping at the ends) and the camera pans to it
    /// at the current zoom, so the WM canvas UI stays visible. Any promoted real window returns
    /// to its tile and keyboard focus goes back to the canvas.
    /// </summary>
    private bool SwitchWindowInDirection(Vector2 direction)
    {
        if (_committing || _items.Count == 0) return false;
        if (_selected < 0)
        {
            int first = FirstCurrentDesktopItem();
            if (first < 0) return false;
            _selected = first;
        }
        else
        {
            int from = _selected;
            int idx = PickFromSelection(direction, currentDesktopOnly: true);
            // Nothing further that way: wrap to the opposite end so repeated presses/swipes visit
            // every window on the current desktop (leftmost/rightmost/topmost/bottom-most).
            if (idx < 0)
                idx = SpatialNav.PickWrapAround(ItemCenters(), from, direction, IsCurrentDesktopItem);
            if (idx >= 0 && idx != from) _selected = idx;
        }
        if (_promotedHwnd != IntPtr.Zero) DemotePromotedWindow(restore: true);
        ReturnFocusToOverlayForCanvasInput();
        if (_selected >= 0 && _selected < _items.Count)
            _camera.PanTargetTo(_items[_selected].WorldCenter);
        _renderDirty = true;
        return true;
    }

    private int FirstCurrentDesktopItem()
    {
        for (int i = 0; i < _items.Count; i++)
            if (!_items[i].IsOtherDesktop) return i;
        return -1;
    }

    private long _lastFrameTicks;
    private const double TargetFrameMs = 15.5; // cap redraw at ~60 fps even on 120/144 Hz panels
    private bool _onBatteryCached;
    private long _onBatteryTicks;

    private bool IsBatterySaverActive()
    {
        if (AppTheme.BatterySaver) return true;
        if (!AppTheme.BatterySaverAuto) return false;
        long now = _clock.ElapsedTicks;
        if (_onBatteryTicks == 0 ||
            (now - _onBatteryTicks) * 1000.0 / Stopwatch.Frequency >= 1000.0)
        {
            _onBatteryTicks = now;
            _onBatteryCached = IsOnBattery();
        }
        return _onBatteryCached;
    }

    /// <summary>Render decision kept pure so tests can assert that a static overlay (including a
    /// configured full-rate app with no new frame) does not redraw.</summary>
    internal static bool ShouldRenderFrame(bool captureChanged, bool renderDirty, bool animating,
        double sinceRenderMs, double idleIntervalMs = 250.0) =>
        captureChanged || renderDirty || animating || sinceRenderMs >= idleIntervalMs;

    internal static double IdleFrameIntervalMs(bool batterySaver) => batterySaver ? 100.0 : 33.0;

    /// <summary>Idle redraw cadence: 250 ms normally, but ~10 fps while the animated shader
    /// background is on screen (its phase crossfade advances with the absolute clock). Battery
    /// saver and fullscreen games drop back to the 250 ms fallback (the phase resumes in step).</summary>
    internal static double IdleRenderIntervalMs(bool shaderDriftActive, bool batterySaverOrFullscreen) =>
        shaderDriftActive && !batterySaverOrFullscreen ? 100.0 : 250.0;

    private void OnIdle(object? sender, EventArgs e)
    {
        while (_open && !MessagePending())
        {
            double frameMs = CurrentFrameIntervalMs(IsBatterySaverActive());
            if (_lastFrameTicks != 0)
            {
                double sinceMs = (_clock.ElapsedTicks - _lastFrameTicks) * 1000.0 / Stopwatch.Frequency;
                if (sinceMs < frameMs)
                {
                    // Sleep in short slices so input wakes the loop quickly, but do not run Frame
                    // until the full frame interval has elapsed (battery saver idles at 10 fps).
                    int wait = (int)Math.Ceiling(Math.Min(frameMs - sinceMs, 16.0));
                    if (wait > 0) System.Threading.Thread.Sleep(wait);
                    if (!_open || MessagePending()) break;
                    continue;
                }
            }
            _lastFrameTicks = _clock.ElapsedTicks;
            Frame();
        }
        _lastFrameTicks = 0;
    }

    /// <summary>
    /// 60 fps while the canvas is interacting/animating, 60 Hz polling while a full-rate app can
    /// produce frames, 30 fps idle normally and 10 Hz idle in battery saver (matching the live
    /// capture cadence). A static full-rate app does not force continuous renders.
    /// </summary>
    private double CurrentFrameIntervalMs(bool batterySaver)
    {
        // A fullscreen game/exclusive app has the foreground: back off to a 10 Hz loop so the
        // frame loop itself costs nothing while gaming.
        if (_pauseCapturesForFullscreen && !IsAnimatingOrInteracting()) return 100.0;
        if (IsAnimatingOrInteracting() || (_fullRateHwnds.Count > 0 && !_pauseCapturesForFullscreen))
            return TargetFrameMs;
        return IdleFrameIntervalMs(batterySaver);
    }

    /// <summary>True when a foreign app window (or a fullscreen game) has the foreground, i.e.
    /// the user is working in an app rather than on the canvas: the shader animation is frozen
    /// to a static snapshot so nothing shader-related runs while the app is focused.</summary>
    private bool ShaderBackgroundShouldPause()
    {
        if (_promotedHwnd != IntPtr.Zero) return true;
        if (_pauseCapturesForFullscreen) return true;
        // Battery saver (or the laptop on battery with auto saver): keep the shader frozen on
        // its snapshot too — no phase bakes while saving power.
        if (IsBatterySaverActive()) return true;
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        IntPtr root = NativeMethods.GetAncestor(fg, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero) root = fg;
        if (root == Handle) return false;
        try
        {
            if (WindowScanner.ProcessIdOf(root) == Environment.ProcessId) return false;
            string proc = WindowScanner.ProcessNameForWindow(root);
            if (proc is "seelen-ui" or "LaptopedUI" or "slu-service") return false;
            string cls = NativeMethods.WindowClass(root);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
                "Windows.UI.Core.CoreWindow" or "MultitaskingViewFrame" or "Tauri Window")
                return false;
            return true;
        }
        catch { return false; }
    }

    /// <summary>Detects a fullscreen app/game in the foreground (also while the always-open canvas
    /// stays behind it) and pauses ALL window captures for its duration, resuming when it leaves.
    /// Keeps LaptopedWM from costing GPU/CPU during gaming.</summary>
    private void UpdateFullscreenCapturePause()
    {
        IntPtr fg = NativeMethods.GetForegroundWindow();
        IntPtr root = fg != IntPtr.Zero ? NativeMethods.GetAncestor(fg, NativeMethods.GA_ROOT) : IntPtr.Zero;
        if (root == IntPtr.Zero) root = fg;
        bool fullscreenOrCovers = root != IntPtr.Zero && root != Handle &&
            (IsFullscreenAppWindow(root) || (!NativeMethods.IsZoomed(root) && CoversMostOfMonitor(root)));
        bool pause = AppTheme.PauseFullscreenCaptures && fullscreenOrCovers && !IsFullRateWindow(root);
        if (pause == _pauseCapturesForFullscreen) return;
        _pauseCapturesForFullscreen = pause;
        try
        {
            if (pause)
            {
                _captures?.PauseAll();
                Log.Write("fullscreen app foreground: captures paused");
            }
            else
            {
                _captures?.ResumeAll();
                _renderDirty = true;
                Log.Write("fullscreen app left: captures resumed");
            }
        }
        catch (Exception ex) { Log.Ex("FullscreenCapturePause", ex); }
        try { _dwmThumbs?.InvalidateProperties(); } catch { }
    }

    private bool IsAnimatingOrInteracting() =>
        _committing || _opening || _spawnFade < 1f || _tintFade < 1f || _camera.IsSettling ||
        _draw.Active || _connectMode ||
        _mouseDown || _dragged || _tileDrag >= 0 || _tileResize >= 0 || _pinDrag >= 0 ||
        _pinResizeDrag || _widgetDrag >= 0 || _widgetResizeDrag || _standInDrag >= 0 ||
        _wsLabelDrag != null || (_renderer?.HasActiveAnimations ?? false);

    private static bool MessagePending() =>
        NativeMethods.PeekMessage(out _, IntPtr.Zero, 0, 0, NativeMethods.PM_NOREMOVE);

    private System.Drawing.RectangleF TileScreenRect(WindowItem it)
    {
        Vector2 tl = _camera.WorldToScreen(it.WorldPos);
        Vector2 br = _camera.WorldToScreen(it.WorldPos + it.WorldSize);
        return new System.Drawing.RectangleF(tl.X, tl.Y, br.X - tl.X, br.Y - tl.Y);
    }

    private void UpdateHover(Point p)
    {
        int oldIndex = _hoverIndex;
        bool oldClose = _hoverClose;
        _hoverIndex = -1;
        _hoverClose = false;
        if (_renderer != null)
        {
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                var s = _renderer.LiftedTileScreenRect(_camera, _items, i);
                if (s.Width < 60f || s.Height < 40f) continue;
                // Thumbnailed tiles have no hover close button (the DWM thumbnail covers the
                // chrome); Close stays available in the right-click menu.
                if (!_renderer.IsThumbnailed(_items[i].Hwnd))
                {
                    var cr = Render.Renderer.CloseButtonRect(s.X, s.Y, s.Width, s.Height);
                    if (cr.Contains(p.X, p.Y)) { _hoverIndex = i; _hoverClose = true; break; }
                }
                if (s.Contains(p.X, p.Y)) { _hoverIndex = i; _hoverClose = false; break; }
            }
        }
        if (oldIndex != _hoverIndex || oldClose != _hoverClose) _renderDirty = true;
    }

    private void CloseTile(WindowItem it)
    {
        string appKey = it.AppKey;
        IntPtr h = it.Hwnd;
        _closed.Add(h);
        NativeMethods.PostMessage(h, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        _hoverIndex = -1;
        _hoverClose = false;
        RefreshItems();
        if (!_items.Any(i => i.AppKey == appKey)) RemoveFromWorkspace(appKey);
    }

    private void CloseStack(WindowItem it)
    {
        string appKey = it.AppKey;
        foreach (IntPtr h in it.StackHwnds)
        {
            _closed.Add(h);
            NativeMethods.PostMessage(h, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
        _hoverIndex = -1;
        _hoverClose = false;
        RefreshItems();
        if (!_items.Any(i => i.AppKey == appKey)) RemoveFromWorkspace(appKey);
    }

    private void ShowTileMenu(Point p)
    {
        if (_committing) return;
        int hit = HitTest(p);
        if (hit < 0) return;
        WindowItem it = _items[hit];

        var menu = new ContextMenuStrip
        {
            BackColor = System.Drawing.Color.FromArgb(28, 30, 36),
            ForeColor = System.Drawing.Color.White,
            ShowImageMargin = false,
            Font = new System.Drawing.Font("Segoe UI", 9f),
        };
        menu.Items.Add("Switch to", null, (_, _) => BeginCommit(hit));
        menu.Items.Add("Minimize", null, (_, _) => NativeMethods.ShowWindow(it.Hwnd, NativeMethods.SW_MINIMIZE));
        if (!it.IsOtherDesktop)
        {
            var suspend = new ToolStripMenuItem("Suspend", null, (_, _) => SuspendTile(it));
            suspend.Enabled = !string.IsNullOrWhiteSpace(NativeMethods.ProcessPath(it.Hwnd));
            menu.Items.Add(suspend);
        }
        if (!it.IsOtherDesktop)
            menu.Items.Add("Snap to grid", null, (_, _) => SnapTileToGrid(it));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(it.StackCount > 1 ? "Close newest" : "Close", null, (_, _) => CloseTile(it));
        if (it.StackCount > 1)
            menu.Items.Add($"Close all ({it.StackCount})", null, (_, _) => CloseStack(it));
        AddWorkspaceMenu(menu, it);
        menu.Items.Add(new ToolStripSeparator());
        AddBookmarkSaveItems(menu);
        menu.Show(this, p);
    }

    private static readonly bool DebugFrameDiag =
        Environment.GetEnvironmentVariable("LMW_FRAME_DEBUG") == "1";
    private long _diagFrames;
    private long _diagRenders;
    private long _diagBakes;
    private long _diagLastMs;

    private void Frame()
    {
        if (!_open || _renderer == null) return;

        long now = _clock.ElapsedTicks;
        float dt = (float)((now - _lastTicks) / (double)Stopwatch.Frequency);
        _lastTicks = now;
        dt = Math.Clamp(dt, 0f, 0.05f);

        bool finalizeCommit = false;
        if (_committing)
        {
            _commitElapsed += dt;
            if (_commitElapsed >= CommitDuration) finalizeCommit = true;
        }

        if (_opening)
        {
            _openElapsed += dt;
            if (_openElapsed >= OpenDuration) _opening = false;
        }

        _rescanT += dt;
        if (_rescanT >= (_pauseCapturesForFullscreen ? 2f : 0.35f))
        {
            _rescanT = 0f;
            // Shell bars/docks and work-area insets can change while the canvas stays open (a
            // fullscreen app hides the top bar and its reservation, then it returns).
            if (_open)
            {
                try { ApplySafeArea(); } catch (Exception ex) { Core.Log.Ex("SafeArea", ex); }
                try { CheckDesktopChange(); } catch (Exception ex) { Core.Log.Ex("DesktopChange", ex); }
            }
            try { RescanIfChanged(); } catch (Exception ex) { Core.Log.Ex("Rescan", ex); }
        }
        try { PollStandIns(); } catch (Exception ex) { Core.Log.Ex("StandIns", ex); }

        try
        {
            UpdateFullscreenCapturePause();
            if (_warmup > 0f) _warmup -= dt;
            _captureT += dt;
            bool batterySaver = IsBatterySaverActive();
            if (_renderer != null)
            {
                _renderer.BatterySaverActive = batterySaver;
                _renderer.AlignmentGuideX = _alignGuideX;
                _renderer.AlignmentGuideY = _alignGuideY;
                _renderer.WallpaperIsLive = _captures?.WallpaperIsLive == true;
                bool shaderPausedNow = ShaderBackgroundShouldPause();
                if (shaderPausedNow != _shaderPausedLogged)
                {
                    _shaderPausedLogged = shaderPausedNow;
                    Log.Write(shaderPausedNow
                        ? "shader: paused -> static snapshot"
                        : "shader: resumed (canvas focused)");
                }
                _renderer.PauseShaderAnimation = shaderPausedNow;
            }
            // Fullscreen games/exclusives pause captures completely; battery saver only lowers
            // the live preview rate to 10 fps (it must not freeze previews on the last frame).
            // With DWM thumbnails the captures only feed fallback previews/snapshots, so 5 fps
            // is plenty — and they never force a redraw (see captureChanged below).
            bool capturesPaused = _pauseCapturesForFullscreen;
            float captureFps = batterySaver ? 10f : (_useDwmThumbnails ? 5f : 30f);
            _captures?.SetCaptureFps(batterySaver ? 10 : (_useDwmThumbnails ? 5 : 30));
            bool captureChanged = false;
            if (_committing)
            {

            }
            else if (_camera.IsAnimating)
            {
                // Full-rate apps keep streaming at 60 fps even while the camera moves.
                if (!capturesPaused && _fullRateHwnds.Count > 0)
                    captureChanged |= _captures?.UpdateFullRate() == true;
                if (_warmup > 0f && !capturesPaused)
                    captureChanged |= _captures?.UpdateStaggered(2) == true;
            }
            else if (!capturesPaused)
            {
                // The loop runs at 60 fps while a full-rate app is on the canvas, so sample those
                // captures every frame; everything else stays at 30 fps (10 in battery saver) at
                // the capture source and is sampled on the slower cadence below.
                if (_fullRateHwnds.Count > 0)
                    captureChanged |= _captures?.UpdateFullRate() == true;
                if (_captureT >= 1f / captureFps)
                {
                    // Live previews at 30 fps while the camera is idle: halves capture texture
                    // copies and GPU readback with no visible loss for static windows. Battery
                    // saver cuts this to 10 fps. Fullscreen games pause live captures.
                    _captureT = 0f;
                    captureChanged |= _captures?.Update() == true;
                }
            }
            // DWM thumbnails render the tile previews: new WGC frames only refresh the fallback
            // bitmaps under skipped tiles/snapshots and must not drive continuous redraws (that
            // kept the overlay presenting at 30-60 fps -> ~19% GPU at idle).
            if (_useDwmThumbnails) captureChanged = false;
            _camera.Step(dt);
            StepTouchpad(dt);
            StepEdgePan(dt);
            try { SyncPromotedWindowGeometry(); } catch (Exception ex) { Core.Log.Ex("SyncPromotedWindowGeometry", ex); }
            SyncZoomPreviewScale();
            StepTileSlides(dt);
            float commitFade = _committing ? Math.Clamp(_commitElapsed / CommitDuration, 0f, 1f) : 0f;
            float openFade = 1f;
            if (_opening)
            {
                float u = Math.Clamp(_openElapsed / OpenDuration, 0f, 1f);
                openFade = 1f - MathF.Pow(1f - u, 3f);
            }
            if (_spawnFade < 1f)
            {
                _spawnFade = MathF.Min(1f, _spawnFade + dt / 0.5f);
                openFade *= _spawnFade * _spawnFade * (3f - 2f * _spawnFade);
            }

            bool drilled = Drilled;
            _draw.InProgress = _drawing;
            _draw.Strokes = drilled ? null : _strokes;
            _tintFade = MathF.Min(1f, _tintFade + dt / 0.28f);
            Vector2? connFrom = null, connTo = null;
            if (_connectMode && _connectFromIdx >= 0 && _connectFromIdx < _items.Count)
            {
                connFrom = _items[_connectFromIdx].WorldCenter;
                connTo = _camera.ScreenToWorld(new Vector2(_lastMouse.X, _lastMouse.Y));
            }

            // Render on demand: live preview changes and input/animations request frames, with
            // a 250 ms fallback so clocks/media/minor state still refresh. A static overlay
            // otherwise stops presenting entirely instead of redrawing 30 times a second.
            // The animated shader background's phase crossfade keeps presenting at its own
            // idle cadence.
            double sinceRenderMs = _lastRenderTicks == 0 ? double.MaxValue :
                (_clock.ElapsedTicks - _lastRenderTicks) * 1000.0 / Stopwatch.Frequency;
            double idleRenderMs = capturesPaused
                ? 1000.0
                : IdleRenderIntervalMs(_renderer!.ShaderBackgroundActive && !_renderer.PauseShaderAnimation, batterySaver);
            bool animatingNow = IsAnimatingOrInteracting();
            bool renderNow = ShouldRenderFrame(captureChanged, _renderDirty,
                animatingNow, sinceRenderMs, idleRenderMs);
            if (DebugFrameDiag)
            {
                _diagFrames++;
                long dms = Environment.TickCount64;
                if (_diagLastMs != 0 && dms - _diagLastMs >= 2000)
                {
                    Core.Log.Write($"framedbg n={_diagFrames} ms={dms - _diagLastMs} capChg={captureChanged} dirty={_renderDirty} anim={animatingNow} comm={_committing} open={_opening} spawn={_spawnFade:0.##} tint={_tintFade:0.##} settle={_camera.IsSettling} tween={_camera.IsAnimating} hover={_renderer?.HasActiveAnimations} fullRate={_fullRateHwnds.Count} capPaused={capturesPaused} mouse={_mouseDown} draw={_draw.Active} idleMs={idleRenderMs} render={renderNow} rends={_diagRenders} bakes={_renderer.ShaderBakes - _diagBakes} chunks={_renderer.ShaderChunks} dwm={_dwmThumbs?.ActiveCount}/{_dwmThumbs?.RegisteredCount} tgt={_renderer.ThumbnailTargets.Count}");
                    _diagFrames = 0;
                    _diagRenders = 0;
                    _diagBakes = _renderer.ShaderBakes;
                    _diagLastMs = dms;
                }
                else if (_diagLastMs == 0) { _diagLastMs = dms; _diagBakes = _renderer.ShaderBakes; }
                if (renderNow) _diagRenders++;
            }
            if (!renderNow)
            {
                if (finalizeCommit) FinalizeCommit();
                return;
            }

            _renderer!.ShowCheatsheet = _showCheatsheet && !drilled;
            _renderer.ShowTutorial = _tutorialStep < TutorialStore.Done && !_showCheatsheet && !drilled;
            _renderer.TutorialStep = _tutorialStep;
            _renderer.TutorialSkipHover = _tutorialSkipHover;
            _renderer.StandIns = drilled ? null : _visibleStandIns;
            _renderer.HoverStandIn = drilled ? -1 : _hoverStandIn;
            UpdatePromotedWindow();
            _renderer.PromotedHwnd = _promotedHwnd;
            _renderer.Render(_camera, _items, _selected, _bitmapProvider!, commitFade, openFade,
                _captures?.WallpaperBitmap, _hoverIndex, _hoverClose, dt,
                drilled ? null : _visiblePins, _hoverPin, _hoverPinClose, _editingPin?.Id, _resizing?.Id, _draw,
                drilled ? -1 : _snapTarget,
                drilled ? null : _workspaces, connFrom, connTo, _tintFade,
                drilled ? null : _ghosts, drilled ? null : GetBookmarkCards(), _hoverBookmarkSlot,
                drilled ? null : _visibleWidgets, drilled ? -1 : _hoverWidget, _media);
            SyncDwmThumbnails();
            _lastRenderTicks = _clock.ElapsedTicks;
            _renderDirty = false;
        }
        catch (Exception ex)
        {

            Core.Log.Ex("Frame", ex);
        }

        if (finalizeCommit) FinalizeCommit();
    }

    /// <summary>The pointer left the overlay (moved onto a real window above it or off-screen):
    /// drop the hover state so tiles under the pointer position do not keep lifting/pulsating.</summary>
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        ClearHoverState();
    }

    private void ClearHoverState()
    {
        if (_hoverIndex != -1 || _hoverClose)
        {
            _hoverIndex = -1;
            _hoverClose = false;
            _renderDirty = true;
        }
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        // Foreground events skip our own process, so picking the overlay (clicking the canvas)
        // re-enables overlay shortcuts here.
        if (_open) UpdatePromotedKeyRouting();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (_committing) return;

        if (_tutorialClickSwallowed) { _tutorialClickSwallowed = false; return; }

        if (_showCheatsheet) { _showCheatsheet = false; return; }
        if (_tutorialStep < TutorialStore.Done && !Drilled && _renderer != null)
        {
            var panel = _renderer.TutorialPanelRect;
            if (panel.Contains(e.Location))
            {
                if (e.Button == MouseButtons.Left && _renderer.TutorialSkipRect.Contains(e.Location))
                    SkipTutorial();
                _tutorialClickSwallowed = true;
                return;
            }
        }

        if (AppTheme.ShowPaintButton && e.Button == MouseButtons.Left &&
            _renderer != null && _renderer.DrawToggleRect.Contains(e.Location))
        {
            ToggleDraw();
            return;
        }

        if (_renderer != null && _renderer.SettingsHitRect.Contains(e.Location))
        {
            ToggleSettings();
            return;
        }

        if (!_draw.Active && _renderer != null)
        {
            if (_renderer.BookmarkAddRect.Width > 0f && _renderer.BookmarkAddRect.Contains(e.Location))
            {
                ShowBookmarkSaveMenu(e.Location);
                return;
            }
            if (BookmarkHitTest(e.Location, out int bookmarkSlot))
            {
                if (e.Button == MouseButtons.Right) ShowBookmarkChipMenu(e.Location, bookmarkSlot);
                else if (e.Button == MouseButtons.Left) JumpBookmark(bookmarkSlot);
                return;
            }
        }

        if (_draw.Active) { HandleDrawDown(e); return; }

        if (_connectMode)
        {
            if (e.Button != MouseButtons.Left) { _connectMode = false; _connectFromIdx = -1; return; }
            int hit = HitTest(e.Location);
            if (hit < 0) { _connectMode = false; _connectFromIdx = -1; return; }
            if (_connectFromIdx < 0 || _connectFromIdx >= _items.Count) { _connectFromIdx = hit; _lastMouse = e.Location; return; }
            if (hit != _connectFromIdx) ConnectTiles(_items[_connectFromIdx].AppKey, _items[hit].AppKey);
            _connectMode = false; _connectFromIdx = -1;
            return;
        }

        if (e.Button == MouseButtons.Right)
        {
            UpdatePinHover(e.Location);
            if (_hoverPin >= 0) { ShowPinMenu(e.Location, _visiblePins[_hoverPin]); return; }
            int widgetHit = WidgetHit(e.Location);
            if (widgetHit >= 0) { ShowWidgetMenu(e.Location, _visibleWidgets[widgetHit]); return; }
            var wsl = WorkspaceLabelHit(e.Location);
            if (wsl != null) { ShowWorkspaceMenu(e.Location, wsl); return; }
            int standHit = StandInHit(e.Location);
            if (standHit >= 0) { ShowStandInMenu(e.Location, _visibleStandIns[standHit]); return; }
            if (HitTest(e.Location) >= 0) { ShowTileMenu(e.Location); return; }
            ShowCanvasMenu(e.Location);
            return;
        }

        if (e.Button == MouseButtons.Left)
        {
            UpdatePinHover(e.Location);
            if (_hoverPin >= 0)
            {
                Pin pin = _visiblePins[_hoverPin];
                if (_hoverPinClose) { RemovePin(pin); return; }
                if (_resizing == pin) { _pinResizeDrag = true; _lastMouse = e.Location; return; }
                _resizing = null;
                if (pin.Locked) return;
                _pinDrag = _hoverPin;
                _pinDragged = false;
                _pinDownMouse = e.Location;
                _lastMouse = e.Location;
                _pinDragOffset = _camera.ScreenToWorld(new Vector2(e.X, e.Y)) - pin.Pos;
                return;
            }

            if (WidgetMouseDown(e)) return;

            var wsl = WorkspaceLabelHit(e.Location);
            if (wsl != null)
            {
                _wsLabelDrag = wsl.Id;
                _wsLabelDragged = false;
                _wsLabelDragLast = _camera.ScreenToWorld(new Vector2(e.X, e.Y));
                _downMouse = e.Location;
                _lastMouse = e.Location;
                return;
            }

            if (_editingPin != null) { _editingPin = null; PinStore.Save(_pins); }
            _resizing = null;

            int shHit = StandInHit(e.Location);
            if (shHit >= 0 && !Drilled)
            {
                StandIn stand = _visibleStandIns[shHit];
                _standInDrag = shHit;
                _standInDragged = false;
                _standInDownMouse = e.Location;
                _lastMouse = e.Location;
                _standInDragOffset = _camera.ScreenToWorld(new Vector2(e.X, e.Y)) - stand.Pos;
                return;
            }
        }

        bool alt = (ModifierKeys & Keys.Alt) != 0;
        bool shift = (ModifierKeys & Keys.Shift) != 0;

        // Plain left-drag on a tile edge resizes the real window; dragging the body moves the tile.
        // Empty-canvas left-drag continues to pan the camera below.
        if (e.Button == MouseButtons.Left && !alt)
        {
            if (TryBeginTileResize(e.Location)) return;
            int hit = HitTest(e.Location);
            if (hit >= 0 && !Drilled && _items[hit].IsOtherDesktop)
            {
                BeginShelfDrag(hit, e.Location);
                return;
            }
            if (hit >= 0 && !Drilled)
            {
                BeginTileDrag(hit, shift, clickable: true, middle: false, at: e.Location);
                return;
            }
        }

        if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && alt))
        {
            int hit = HitTest(e.Location);
            if (hit >= 0)
            {

                if (e.Button == MouseButtons.Middle && Drilled)
                {
                    PromoteToCanvas(_items[hit].Hwnd);
                    return;
                }
                if (!Drilled && !_items[hit].IsOtherDesktop)
                    BeginTileDrag(hit, shift, clickable: false,
                        middle: e.Button == MouseButtons.Middle, at: e.Location);
            }
            return;
        }

        if (e.Button != MouseButtons.Left) return;
        _mouseDown = true;
        _dragged = false;
        _downMouse = e.Location;
        _lastMouse = e.Location;
        _dragVel = Vector2.Zero;
        _lastMoveTicks = _clock.ElapsedTicks;
        _dragStartTicks = _lastMoveTicks;
    }

    private Vector2 SnapWithAlignmentGuides(WindowItem moved, Vector2 desired)
    {
        Vector2 snapped = LayoutOps.Snap(desired);
        _alignGuideX = null;
        _alignGuideY = null;
        float threshold = 10f / MathF.Max(_camera.Zoom, 0.1f);
        float w = moved.WorldSize.X, h = moved.WorldSize.Y;
        float[] movedXs = { desired.X, desired.X + w * 0.5f, desired.X + w };
        float[] movedYs = { desired.Y, desired.Y + h * 0.5f, desired.Y + h };
        float bestDx = float.MaxValue, bestDy = float.MaxValue;
        float bestX = 0f, bestY = 0f;
        bool foundX = false, foundY = false;

        foreach (var other in _items)
        {
            if (other.IsOtherDesktop || ReferenceEquals(other, moved)) continue;
            float ow = other.WorldSize.X, oh = other.WorldSize.Y;
            float[] otherXs = { other.WorldPos.X, other.WorldPos.X + ow * 0.5f, other.WorldPos.X + ow };
            float[] otherYs = { other.WorldPos.Y, other.WorldPos.Y + oh * 0.5f, other.WorldPos.Y + oh };
            foreach (float mx in movedXs)
                foreach (float ox in otherXs)
                {
                    float d = ox - mx;
                    if (MathF.Abs(d) < MathF.Abs(bestDx)) { bestDx = d; bestX = ox; foundX = true; }
                }
            foreach (float my in movedYs)
                foreach (float oy in otherYs)
                {
                    float d = oy - my;
                    if (MathF.Abs(d) < MathF.Abs(bestDy)) { bestDy = d; bestY = oy; foundY = true; }
                }
        }

        if (foundX && MathF.Abs(bestDx) <= threshold)
        {
            snapped.X = desired.X + bestDx;
            _alignGuideX = bestX;
        }
        if (foundY && MathF.Abs(bestDy) <= threshold)
        {
            snapped.Y = desired.Y + bestDy;
            _alignGuideY = bestY;
        }
        return snapped;
    }

    private int FindSwapTarget(WindowItem moved)
    {
        int best = -1;
        float bestScore = 0f;
        float movedArea = MathF.Max(1f, moved.WorldSize.X * moved.WorldSize.Y);
        Vector2 center = moved.WorldCenter;
        for (int i = 0; i < _items.Count; i++)
        {
            WindowItem other = _items[i];
            if (other.IsOtherDesktop || ReferenceEquals(other, moved)) continue;
            float ox = MathF.Max(0f, MathF.Min(moved.WorldPos.X + moved.WorldSize.X, other.WorldPos.X + other.WorldSize.X) -
                                      MathF.Max(moved.WorldPos.X, other.WorldPos.X));
            float oy = MathF.Max(0f, MathF.Min(moved.WorldPos.Y + moved.WorldSize.Y, other.WorldPos.Y + other.WorldSize.Y) -
                                      MathF.Max(moved.WorldPos.Y, other.WorldPos.Y));
            float overlap = ox * oy;
            float otherArea = MathF.Max(1f, other.WorldSize.X * other.WorldSize.Y);
            float frac = overlap / MathF.Min(movedArea, otherArea);
            bool centerInside = other.ContainsWorldPoint(center);
            if (!centerInside && frac < 0.45f) continue;
            float score = frac + (centerInside ? 1f : 0f);
            if (score > bestScore) { bestScore = score; best = i; }
        }
        return best;
    }

    private void BeginTileDrag(int hit, bool shift, bool clickable, bool middle, Point at)
    {
        _tileDrag = hit;
        _tileDragMoved = false;
        _tileDragClickable = clickable;
        _dragBefore = LayoutOps.Snapshot(_items);
        _items[hit].Sliding = false;
        _selected = hit;
        _lastMouse = _tileDownMouse = at;
        _snapTarget = -1;
        _drillOnClick = (middle && _items[hit].StackCount > 1) ? hit : -1;
        _dragCluster = shift ? Snapping.GetCluster(_items[hit], _items) : null;
        if (_dragCluster != null)
            foreach (var m in _dragCluster) m.Sliding = false;
    }

    private bool TryBeginTileResize(Point at)
    {
        if (Drilled) return false;
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            WindowItem it = _items[i];
            ResizeEdge edge = ResizeEdgeAt(it, at);
            if (edge == ResizeEdge.None) continue;
            BeginTileResize(i, edge, at);
            return true;
        }
        return false;
    }

    private void BeginTileResize(int hit, ResizeEdge edge, Point at)
    {
        _tileResize = hit;
        _tileResizeEdge = edge;
        _tileResizeMoved = false;
        _tileResizeDownMouse = at;
        _lastMouse = at;
        _tileResizeStartPos = _items[hit].WorldPos;
        _tileResizeStartSize = _items[hit].WorldSize;
        _tileResizeStartWorld = _camera.ScreenToWorld(new Vector2(at.X, at.Y));
        _tileResizeAppliedSize = _tileResizeStartSize;
        _items[hit].Sliding = false;
        _selected = hit;
    }

    private void FinishTileResize()
    {
        int idx = _tileResize;
        bool moved = _tileResizeMoved;
        _tileResize = -1;
        _tileResizeEdge = ResizeEdge.None;
        _tileResizeMoved = false;
        if (idx < 0 || idx >= _items.Count || !moved) return;
        WindowItem it = _items[idx];
        var (aw, ah) = WindowResizer.ResizeWindow(it.Hwnd,
            (int)MathF.Round(it.WorldSize.X), (int)MathF.Round(it.WorldSize.Y));
        if (aw > 0 && ah > 0) it.WorldSize = new Vector2(aw, ah);
        Remember(it);
        _captures?.RefreshWindow(it.Hwnd);
        _captures?.Update();
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_committing) return;

        UpdateButtonHover(e.Location);
        UpdateBookmarkHover(e.Location);
        UpdateWidgetHover(e.Location);
        UpdateStandInHover(e.Location);
        UpdateWidgetCursor(e.Location);
        UpdateTutorialHover(e.Location);
        UpdateCanvasCursor(e.Location);
        if (_draw.Active) { HandleDrawMove(e); return; }

        if (_connectMode) { _lastMouse = e.Location; Invalidate(); return; }

        if (_shelfDrag >= 0)
        {
            int dx = e.X - _shelfDragDownMouse.X, dy = e.Y - _shelfDragDownMouse.Y;
            if (!_shelfDragMoved && Math.Abs(dx) + Math.Abs(dy) > DragThreshold) _shelfDragMoved = true;
            if (_shelfDragMoved && _shelfDragItems != null)
            {
                Vector2 delta = _camera.ScreenToWorld(new Vector2(e.X, e.Y)) -
                                _camera.ScreenToWorld(new Vector2(_shelfDragDownMouse.X, _shelfDragDownMouse.Y));
                foreach (var (item, startPos) in _shelfDragItems) item.WorldPos = startPos + delta;
                _renderDirty = true;
            }
            _lastMouse = e.Location;
            return;
        }

        if (_widgetResizeDrag && _resizingWidgetId != null)
        {
            Widget? rw = _widgets.Find(x => x.Id == _resizingWidgetId);
            if (rw != null)
            {
                Vector2 wld = _camera.ScreenToWorld(new Vector2(e.X, e.Y));
                rw.W = MathF.Max(WidgetLayout.MinWidth, wld.X - rw.X);
                rw.H = MathF.Max(WidgetLayout.MinHeight, wld.Y - rw.Y);
            }
            _lastMouse = e.Location;
            return;
        }

        if (_widgetDrag >= 0)
        {
            if (Math.Abs(e.X - _widgetDownMouse.X) + Math.Abs(e.Y - _widgetDownMouse.Y) > DragThreshold)
                _widgetDragged = true;
            if (_widgetDragged && _widgetDrag < _visibleWidgets.Count)
            {
                Vector2 wld = _camera.ScreenToWorld(new Vector2(e.X, e.Y)) - _widgetDragOffset;
                Widget w = _visibleWidgets[_widgetDrag];
                w.X = wld.X;
                w.Y = wld.Y;
            }
            _lastMouse = e.Location;
            return;
        }

        if (_wsLabelDrag != null)
        {
            var ws = _workspaces.Find(w => w.Id == _wsLabelDrag);
            if (ws != null)
            {
                Vector2 w = _camera.ScreenToWorld(new Vector2(e.X, e.Y));
                if (Math.Abs(e.X - _downMouse.X) + Math.Abs(e.Y - _downMouse.Y) > DragThreshold) _wsLabelDragged = true;
                if (_wsLabelDragged)
                {
                    Vector2 d = w - _wsLabelDragLast;
                    foreach (var it in _items) if (ws.Has(it.AppKey)) { it.WorldPos += d; Remember(it); }
                    _wsLabelDragLast = w;
                }
            }
            _lastMouse = e.Location;
            return;
        }

        if (_pinResizeDrag && _resizing != null)
        {
            Vector2 w = _camera.ScreenToWorld(new Vector2(e.X, e.Y));
            _resizing.W = MathF.Max(60f, w.X - _resizing.X);
            _resizing.H = MathF.Max(40f, w.Y - _resizing.Y);
            _lastMouse = e.Location;
            return;
        }

        if (_pinDrag >= 0)
        {
            if (Math.Abs(e.X - _pinDownMouse.X) + Math.Abs(e.Y - _pinDownMouse.Y) > DragThreshold)
                _pinDragged = true;
            if (_pinDragged && _pinDrag < _visiblePins.Count)
            {
                Vector2 w = _camera.ScreenToWorld(new Vector2(e.X, e.Y)) - _pinDragOffset;
                _visiblePins[_pinDrag].X = w.X;
                _visiblePins[_pinDrag].Y = w.Y;
            }
            _lastMouse = e.Location;
            return;
        }

        if (_standInDrag >= 0)
        {
            if (Math.Abs(e.X - _standInDownMouse.X) + Math.Abs(e.Y - _standInDownMouse.Y) > DragThreshold)
                _standInDragged = true;
            if (_standInDragged && _standInDrag < _visibleStandIns.Count)
            {
                Vector2 w = _camera.ScreenToWorld(new Vector2(e.X, e.Y)) - _standInDragOffset;
                StandIn s = _visibleStandIns[_standInDrag];
                s.X = w.X;
                s.Y = w.Y;
            }
            _lastMouse = e.Location;
            return;
        }

        if (_tileResize >= 0 && _tileResize < _items.Count)
        {
            if (Math.Abs(e.X - _tileResizeDownMouse.X) + Math.Abs(e.Y - _tileResizeDownMouse.Y) > 2)
                _tileResizeMoved = true;
            if (_tileResizeMoved)
            {
                Vector2 world = _camera.ScreenToWorld(new Vector2(e.X, e.Y));
                var (pos, size) = WindowResizer.ApplyResize(_tileResizeStartPos, _tileResizeStartSize,
                    _tileResizeEdge, world - _tileResizeStartWorld);
                WindowItem it = _items[_tileResize];
                it.WorldPos = pos;
                it.WorldSize = size;
                int tw = (int)MathF.Round(size.X), th = (int)MathF.Round(size.Y);
                if (Math.Abs(tw - (int)MathF.Round(_tileResizeAppliedSize.X)) >= 1 ||
                    Math.Abs(th - (int)MathF.Round(_tileResizeAppliedSize.Y)) >= 1)
                {
                    var (aw, ah) = WindowResizer.ResizeWindow(it.Hwnd, tw, th);
                    if (aw > 0 && ah > 0) size = new Vector2(aw, ah);
                    it.WorldSize = size;
                    _tileResizeAppliedSize = size;
                    if (_tileResizeEdge.HasFlag(ResizeEdge.Left))
                        it.WorldPos = new Vector2(_tileResizeStartPos.X + (_tileResizeStartSize.X - size.X), it.WorldPos.Y);
                    if (_tileResizeEdge.HasFlag(ResizeEdge.Top))
                        it.WorldPos = new Vector2(it.WorldPos.X, _tileResizeStartPos.Y + (_tileResizeStartSize.Y - size.Y));
                }
                Invalidate();
            }
            _lastMouse = e.Location;
            return;
        }

        if (_tileDrag >= 0)
        {

            if (Math.Abs(e.X - _tileDownMouse.X) + Math.Abs(e.Y - _tileDownMouse.Y) <= DragThreshold)
            {
                _lastMouse = e.Location;
                return;
            }
            Point dragFrom = _tileDragMoved ? _lastMouse : _tileDownMouse;
            _tileDragMoved = true;
            _drillOnClick = -1;
            var worldDelta = new Vector2(e.X - dragFrom.X, e.Y - dragFrom.Y) / _camera.Zoom;
            bool gridSnap = (ModifierKeys & Keys.Control) != 0;
            if (_dragCluster != null)
            {
                _alignGuideX = null;
                _alignGuideY = null;
                if (gridSnap)
                {
                    WindowItem anchor = _dragCluster.First();
                    Vector2 snapped = LayoutOps.Snap(anchor.WorldPos + worldDelta);
                    worldDelta = snapped - anchor.WorldPos;
                }
                foreach (var m in _dragCluster) { m.WorldPos += worldDelta; Remember(m); }
            }
            else
            {
                WindowItem moved = _items[_tileDrag];
                Vector2 desired = moved.WorldPos + worldDelta;
                if (gridSnap)
                    moved.WorldPos = SnapWithAlignmentGuides(moved, desired);
                else
                {
                    moved.WorldPos = desired;
                    _alignGuideX = null;
                    _alignGuideY = null;
                }
                Remember(moved);
                UpdateSnapTarget();
            }
            _lastMouse = e.Location;
            return;
        }

        if (!_mouseDown) { UpdateHover(e.Location); UpdatePinHover(e.Location); return; }

        if (Math.Abs(e.X - _downMouse.X) + Math.Abs(e.Y - _downMouse.Y) > DragThreshold)
            _dragged = true;

        if (_dragged)
        {
            var delta = new Vector2(e.X - _lastMouse.X, e.Y - _lastMouse.Y);
            _camera.PanByScreen(delta);

            long now = _clock.ElapsedTicks;
            float dt = (float)((now - _lastMoveTicks) / (double)System.Diagnostics.Stopwatch.Frequency);
            _lastMoveTicks = now;
            if (dt > 0.0001f)
            {
                Vector2 inst = delta / dt;
                _dragVel = Vector2.Lerp(_dragVel, inst, 0.4f);
            }
        }
        _lastMouse = e.Location;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_tutorialClickSwallowed) { _tutorialClickSwallowed = false; return; }
        if (_draw.Active) { HandleDrawUp(); return; }

        if (_connectMode)
        {
            if (_connectFromIdx >= 0 && _connectFromIdx < _items.Count)
            {
                int tgt = HitTest(e.Location);
                if (tgt >= 0 && tgt != _connectFromIdx)
                {
                    ConnectTiles(_items[_connectFromIdx].AppKey, _items[tgt].AppKey);
                    _connectMode = false; _connectFromIdx = -1;
                }
            }
            return;
        }

        if (_shelfDrag >= 0)
        {
            int idx = _shelfDrag;
            bool moved = _shelfDragMoved;
            _shelfDrag = -1;
            _shelfDragMoved = false;
            if (moved)
            {
                if (_shelfDragItems != null && _shelfDragItems.Count > 0)
                {
                    float minX = float.MaxValue, minY = float.MaxValue;
                    foreach (var (item, _) in _shelfDragItems)
                    {
                        minX = MathF.Min(minX, item.WorldPos.X);
                        minY = MathF.Min(minY, item.WorldPos.Y);
                    }
                    if (_shelfDragDesktop.Length > 0 && float.IsFinite(minX) && float.IsFinite(minY))
                    {
                        SavedShelfPositions[_shelfDragDesktop] = new Vector2(minX, minY);
                        DesktopShelfStore.Save(SavedShelfPositions);
                    }
                }
                _renderDirty = true;
            }
            else if (idx >= 0 && idx < _items.Count)
            {
                FocusTileInPlace(idx);
            }
            _shelfDragItems = null;
            return;
        }

        if (_widgetResizeDrag)
        {
            _widgetResizeDrag = false;
            _resizingWidgetId = null;
            _widgetSaveDebounce.Schedule();
            return;
        }

        if (_widgetDrag >= 0)
        {
            if (_widgetDragged && _widgetDrag < _visibleWidgets.Count)
            {
                Widget w = _visibleWidgets[_widgetDrag];
                Vector2 np = Collision.Resolve(w.Pos, w.SizeV, Obstacles(w), 12f);
                w.X = np.X;
                w.Y = np.Y;
            }
            _widgetDrag = -1;
            _widgetDragged = false;
            _widgetSaveDebounce.Schedule();
            return;
        }

        if (_wsLabelDrag != null)
        {
            _wsLabelDrag = null;
            _wsLabelDragged = false;
            return;
        }

        if (_pinResizeDrag)
        {
            _pinResizeDrag = false;
            PinStore.Save(_pins);
            return;
        }

        if (_pinDrag >= 0)
        {
            if (_pinDragged && _pinDrag < _visiblePins.Count)
            {
                var pin = _visiblePins[_pinDrag];
                var np = Collision.Resolve(pin.Pos, pin.SizeV, Obstacles(pin), 10f);
                pin.X = np.X; pin.Y = np.Y;
            }
            _pinDrag = -1;
            _pinDragged = false;
            PinStore.Save(_pins);
            return;
        }

        if (_standInDrag >= 0)
        {
            int idx = _standInDrag;
            bool dragged = _standInDragged;
            _standInDrag = -1;
            _standInDragged = false;
            if (idx >= 0 && idx < _visibleStandIns.Count)
            {
                StandIn s = _visibleStandIns[idx];
                if (dragged)
                {
                    Vector2 np = Collision.Resolve(s.Pos, s.SizeV, Obstacles(s), 12f);
                    s.X = np.X;
                    s.Y = np.Y;
                    StandInStore.Save(_standIns);
                    Invalidate();
                }
                else LaunchStandIn(s);
            }
            return;
        }

        if (_tileResize >= 0)
        {
            FinishTileResize();
            return;
        }

        if (_renderer != null && _renderer.SettingsHitRect.Contains(e.Location) && _tileDrag < 0 && !_dragged)
            return;

        if (_tileDrag >= 0)
        {
            _alignGuideX = null;
            _alignGuideY = null;
            // A plain left click starts a tile drag immediately so moving the mouse can arrange
            // tiles. If the mouse never crossed the drag threshold, treat it as a normal click.
            if (_tileDragClickable && !_tileDragMoved)
            {
                int clickHit = _tileDrag;
                _tileDrag = -1;
                _tileDragClickable = false;
                _tileDragMoved = false;
                _dragCluster = null;
                _drillOnClick = -1;
                _snapTarget = -1;
                _dragBefore = null;
                UpdateHover(e.Location);
                if (_hoverClose && _hoverIndex >= 0 && _hoverIndex < _items.Count)
                {
                    CloseTile(_items[_hoverIndex]);
                    return;
                }
                if (clickHit >= 0 && clickHit < _items.Count) FocusTileInPlace(clickHit);
                return;
            }

            if (_drillOnClick >= 0 && _drillOnClick < _items.Count && _items[_drillOnClick].StackCount > 1)
            {
                string appKey = _items[_drillOnClick].AppKey;
                _tileDrag = -1; _dragCluster = null; _drillOnClick = -1;
                _tileDragClickable = false; _tileDragMoved = false;
                _dragBefore = null;
                EnterDrill(appKey);
                return;
            }

            if (_dragCluster == null && _snapTarget >= 0 && _snapTarget < _items.Count &&
                _tileDrag < _items.Count && _snapTarget != _tileDrag)
            {
                WindowItem a = _items[_tileDrag];
                WindowItem b = _items[_snapTarget];
                bool dragLeft = a.WorldCenter.X <= b.WorldCenter.X;
                IntPtr left = (dragLeft ? a : b).Hwnd;
                IntPtr right = (dragLeft ? b : a).Hwnd;
                BumpMru(a.Hwnd); BumpMru(b.Hwnd);
                _snapTarget = -1; _tileDrag = -1; _dragCluster = null; _drillOnClick = -1;
                _tileDragClickable = false; _tileDragMoved = false;
                _dragBefore = null;
                _savedZoom = _camera.Zoom;
                IntPtr anchor = (_tileDrag >= 0 && _tileDrag < _items.Count && _items[_tileDrag].Hwnd != IntPtr.Zero)
                    ? _items[_tileDrag].Hwnd
                    : left;
                WindowTiling.SnapSideBySide(left, right, anchor);
                HideOverlay();
                return;
            }

            bool swapped = false;
            if (_dragCluster == null && _tileDrag < _items.Count)
            {
                int swapIdx = FindSwapTarget(_items[_tileDrag]);
                if (swapIdx >= 0)
                {
                    WindowItem moved = _items[_tileDrag];
                    WindowItem other = _items[swapIdx];
                    Vector2 movedFrom = moved.WorldPos, otherFrom = other.WorldPos;
                    // Tentatively swap positions and resolve against everything else so different
                    // tile sizes cannot introduce an overlap with a neighbor.
                    moved.WorldPos = otherFrom;
                    other.WorldPos = movedFrom;
                    moved.WorldPos = Collision.Resolve(moved.WorldPos, moved.WorldSize, Obstacles(moved), 12f);
                    other.WorldPos = Collision.Resolve(other.WorldPos, other.WorldSize, Obstacles(other), 12f);
                    Vector2 movedTo = moved.WorldPos, otherTo = other.WorldPos;
                    moved.WorldPos = movedFrom;
                    other.WorldPos = otherFrom;
                    moved.SlideTarget = movedTo;
                    moved.Sliding = (movedTo - movedFrom).LengthSquared() > 0.5f;
                    other.SlideTarget = otherTo;
                    other.Sliding = (otherTo - otherFrom).LengthSquared() > 0.5f;
                    swapped = true;
                    Log.Write($"tile-swap: '{moved.Title}' <-> '{other.Title}'");
                }
            }

            if (!swapped && _dragCluster != null)
            {
                // Resolve the whole cluster as one rigid body so a Shift-dragged group cannot be
                // left overlapping non-cluster tiles or pins on release.
                var cluster = _dragCluster.ToList();
                var group = cluster.Select(m => (m.WorldPos, m.WorldSize)).ToList();
                var obstacles = new List<(Vector2 pos, Vector2 size)>();
                foreach (var it in _items)
                    if (!_dragCluster.Contains(it)) obstacles.Add((it.WorldPos, it.WorldSize));
                foreach (var pin in _visiblePins) obstacles.Add((pin.Pos, pin.SizeV));
                Vector2 delta = Collision.ResolveGroup(group, obstacles, 12f);
                if (delta.LengthSquared() > 0.5f)
                    foreach (var m in cluster)
                    {
                        m.SlideTarget = m.WorldPos + delta;
                        m.Sliding = true;
                    }
            }
            else if (!swapped && _tileDrag < _items.Count)
            {
                var moved = _items[_tileDrag];
                Vector2 resolved = Collision.Resolve(moved.WorldPos, moved.WorldSize, Obstacles(moved), 12f);
                if ((resolved - moved.WorldPos).LengthSquared() > 0.5f)
                {
                    moved.SlideTarget = resolved;
                    moved.Sliding = true;
                }
            }
            foreach (var it in _items) Remember(it);
            if (_dragBefore != null)
                _layoutHistory.Push(_dragBefore, LayoutOps.Snapshot(_items));
            if (_tileDragMoved) CompleteTutorialStep(TutorialStep.DragTile);
            _dragBefore = null;
            _tileDrag = -1;
            _tileDragClickable = false;
            _tileDragMoved = false;
            _dragCluster = null;
            _snapTarget = -1;
            _drillOnClick = -1;
            return;
        }
        if (e.Button == MouseButtons.Middle) return;
        if (_committing) return;

        bool wasDrag = _dragged;
        _mouseDown = false;
        _dragged = false;
        if (wasDrag)
        {
            CompleteTutorialStep(TutorialStep.PanCanvas);
            Vector2 contentDelta = new Vector2(e.X - _downMouse.X, e.Y - _downMouse.Y);
            double durationMs = (_clock.ElapsedTicks - _dragStartTicks) * 1000.0 / Stopwatch.Frequency;
            if (TryAdaptivePan(contentDelta, durationMs))
            {
                _dragVel = Vector2.Zero;
                return;
            }
            if (_dragVel.LengthSquared() > 400f) _camera.Flick(_dragVel);
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        UpdateHover(e.Location);
        if (_hoverClose && _hoverIndex >= 0 && _hoverIndex < _items.Count)
        {
            CloseTile(_items[_hoverIndex]);
            return;
        }

        int hit = HitTest(e.Location);
        if (hit >= 0) { BeginCommit(hit); return; }

        var ghost = GhostHit(e.Location);
        if (ghost != null) CommitGhost(ghost);
    }

    private int HitTest(Point screen)
    {
        Vector2 world = _camera.ScreenToWorld(new Vector2(screen.X, screen.Y));

        for (int i = _items.Count - 1; i >= 0; i--)
            if (_items[i].ContainsWorldPoint(world)) return i;
        return -1;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_open && _renderer != null && ClientSize.Width > 0 && ClientSize.Height > 0)
        {
            SyncCameraViewportToSafeArea();
            _renderer.Resize(ClientSize.Width, ClientSize.Height);
            ApplySafeArea();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeControlChannel();
            SetDesktopIconsHidden(false);
            _drawSaveDebounce.Dispose();
            _widgetSaveDebounce.Dispose();
            LayoutStore.Save(SavedPositions);
            SizeStore.Save(SavedSizes);
            DesktopShelfStore.Save(SavedShelfPositions);
            PinStore.Save(_pins);
            DrawStore.Save(_strokes);
            WidgetStore.Save(_widgets);
            StandInStore.Save(_standIns);
            Application.Idle -= OnIdle;
            Application.ApplicationExit -= OnApplicationExit;
            DisposeTouchpad();
            DisposeRawTouchpad();
            _media.Dispose();
            SystemTouchpadSettings.Restore();
            if (_foreHook != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_foreHook); _foreHook = IntPtr.Zero; }
            if (_objHook != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_objHook); _objHook = IntPtr.Zero; }
            if (_minHook != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_minHook); _minHook = IntPtr.Zero; }
            try { _wmEventTimer?.Stop(); _wmEventTimer?.Dispose(); } catch { }
            _hook?.Dispose();
            try { _dwmThumbs?.Dispose(); } catch { }
            _dwmThumbs = null;
            _captures?.Dispose();
            _renderer?.Dispose();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        }
        base.Dispose(disposing);
    }
}
