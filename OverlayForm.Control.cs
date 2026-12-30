using System.Drawing;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using LaptopedWM.Core;
using LaptopedWM.Native;

namespace LaptopedWM;

// Named-pipe control channel (newline-delimited JSON): optional integration surface for
// LaptopedUI / external shells and the `LaptopedWM.exe --toggle-overview` style CLI switches.
// The app works fully standalone without any client connected. See Core/ControlPipe.cs.
internal sealed partial class OverlayForm
{
    private ControlServer? _control;
    private System.Windows.Forms.Timer? _controlTimer;
    private string _controlWindowsDigest = "";

    // Dock rects reported by the shell via set-dock-rect, keyed by normalized monitor name
    // ("DISPLAY1"), in physical pixels. Folded into the overlay's top/bottom safe area.
    private readonly Dictionary<string, Rectangle> _dockRects = new(StringComparer.OrdinalIgnoreCase);

    // WM workspace layer: workspace registry + active id + real-window cloaking (DWMWA_CLOAK).
    private WorkspaceCloakManager? _wmCloak;

    // Set by CloseOverlay/FinalizeCommit right before HideOverlay so overview.closed can report
    // which window received focus.
    private IntPtr _controlActivatedHwnd;

    private void InitializeControlChannel()
    {
        try
        {
            _wmCloak = new WorkspaceCloakManager();
            int recovered = _wmCloak.RecoverAtStartup();
            if (recovered > 0) Log.Write($"workspace-cloak: recovered {recovered} leftover cloaked window(s)");
            if (_safeStart)
            {
                _wmCloak.DisableCloaking();
                Log.Write("workspace-cloak: --safe-start, workspace cloaking disabled");
            }

            _control = new ControlServer(ControlPipe.PipeName, DispatchControlCommand);
            _control.Start();
            _controlTimer = new System.Windows.Forms.Timer { Interval = 1200 };
            _controlTimer.Tick += (_, _) => ControlTick();
            _controlTimer.Start();
        }
        catch (Exception ex) { Log.Ex("ControlServer.Start", ex); }
    }

    private void DisposeControlChannel()
    {
        try
        {
            if (_control != null && _control.HasSubscribers && _reportedBackgroundId != null)
                BroadcastControl(new JsonObject { ["event"] = "desktop.background", ["id"] = null });
        }
        catch { }
        try { _controlTimer?.Stop(); _controlTimer?.Dispose(); } catch { }
        try
        {
            int restored = _wmCloak?.UncloakAll() ?? 0;
            if (restored > 0) Log.Write($"workspace-cloak: restored {restored} window(s) on exit");
        }
        catch (Exception ex) { Log.Ex("WorkspaceCloak.Dispose", ex); }
        try { _control?.Dispose(); } catch { }
        _control = null;
        _controlTimer = null;
        _wmCloak = null;
    }

    /// <summary>Timer tick on the UI thread: reconcile workspace cloaking and, when a subscriber is
    /// connected, emit windows.changed if the window inventory changed.</summary>
    private void ControlTick()
    {
        try { _wmCloak?.Reconcile(); } catch (Exception ex) { Log.Ex("Control.Tick.Reconcile", ex); }
        ReportBackgroundChangeIfNeeded();
        ControlInventoryTick();
    }

    private string? _reportedBackgroundId;
    private bool _backgroundReportInitialized;

    private static string? CurrentBackgroundId()
    {
        string palette = CanvasShaders.Resolve(AppTheme);
        if (palette.Length == 0) return null;
        return palette == CanvasShaders.MidnightViolet
            ? "@default/wallpaper-midnight-violet"
            : "@default/wallpaper-rose-quartz";
    }

    private JsonObject? BackgroundPayload()
    {
        string? id = CurrentBackgroundId();
        return id == null ? null : new JsonObject { ["id"] = id };
    }

    private void ReportBackgroundChangeIfNeeded()
    {
        string? id = CurrentBackgroundId();
        if (_backgroundReportInitialized && id == _reportedBackgroundId) return;
        _backgroundReportInitialized = true;
        _reportedBackgroundId = id;
        if (_control == null || !_control.HasSubscribers) return;
        BroadcastControl(new JsonObject
        {
            ["event"] = "desktop.background",
            ["id"] = id == null ? null : JsonValue.Create(id),
        });
    }

    /// <summary>Called on a pipe thread: ping is answered inline; everything else runs on the UI
    /// thread through Invoke.</summary>
    private JsonNode? DispatchControlCommand(JsonObject req)
    {
        string cmd = JsonString(req["cmd"]);
        if (cmd.Length == 0) throw new InvalidOperationException("missing 'cmd'");

        if (cmd == "ping") return PingPayload();

        JsonNode? result = null;
        Exception? error = null;
        void Run()
        {
            try { result = ExecuteControlCommand(cmd, req); }
            catch (Exception ex) { error = ex; }
        }

        if (!IsHandleCreated || IsDisposed) throw new InvalidOperationException("overlay not ready");
        try
        {
            if (InvokeRequired) Invoke((Action)Run);
            else Run();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("overlay unavailable: " + ex.Message);
        }
        if (error != null) throw error;
        return result;
    }

    private static JsonObject PingPayload() => new()
    {
        ["pong"] = true,
        ["protocol"] = ControlPipe.ProtocolVersion,
        ["version"] = typeof(OverlayForm).Assembly.GetName().Version?.ToString() ?? "",
    };

    private JsonNode? ExecuteControlCommand(string cmd, JsonObject req)
    {
        switch (cmd)
        {
            case "ping":
                return PingPayload();
            case "status":
                return BuildControlStatus();
            case "toggle-overview":
                if (_open) CloseOverlay(false);
                else OnAltTab(false);
                return null;
            case "open-overview":
                if (!_open && !_committing) OnAltTab(false);
                return null;
            case "close-overview":
                if (_open) CloseOverlay(false);
                return null;
            case "confirm-overview":
                if (_open && !_committing)
                {
                    if (_selected >= 0 && _selected < _items.Count) BeginCommit(_selected);
                    else CloseOverlay(false);
                }
                return null;
            case "cycle-overview":
                {
                    bool prev = DirectionIsPrevious(JsonString(req["direction"]));
                    if (!_open && !_committing) OnAltTab(false);
                    if (_open && !_committing) CycleSelection(prev);
                    var r = new JsonObject { ["open"] = _open, ["selected"] = _selected };
                    if (_open && _selected >= 0 && _selected < _items.Count)
                        r["selectedHwnd"] = (long)_items[_selected].Hwnd;
                    return r;
                }
            case "list-windows":
                return new JsonObject { ["windows"] = BuildWindowsJson(WindowScanner.Scan(Handle)) };
            case "focus-tile":
                {
                    int idx = (int)JsonLong(req["index"]);
                    if (idx < 0 || idx >= _items.Count) throw new InvalidOperationException("index out of range");
                    FocusTileInPlace(idx);
                    return new JsonObject { ["index"] = idx, ["hwnd"] = (long)_items[idx].Hwnd };
                }
            case "dump-state":
                return BuildStateDump();
            case "set-dock-rect":
                ApplyDockRectReport(req);
                return null;
            case "set-workspaces":
                ApplyWorkspacesReport(req);
                return null;
            case "switch-workspace":
                {
                    string id = JsonString(req["id"]).Trim();
                    if (id.Length == 0) throw new InvalidOperationException("switch-workspace requires 'id'");
                    if (_wmCloak != null) _wmCloak.SwitchWorkspace(id);
                    BroadcastWorkspaceChanged();
                    return null;
                }
            case "assign-window":
                {
                    long rawHwnd = JsonLong(req["hwnd"]);
                    string ws = JsonString(req["workspace"]).Trim();
                    if (rawHwnd == 0 || ws.Length == 0)
                        throw new InvalidOperationException("assign-window requires 'hwnd' and 'workspace'");
                    _wmCloak?.AssignWindow((IntPtr)rawHwnd, ws);
                    BroadcastWorkspaceChanged();
                    return null;
                }
            case "uncloak-all":
                {
                    int restored = _wmCloak?.UncloakAll() ?? 0;
                    _wmCloak?.DisableCloaking();
                    return new JsonObject { ["uncloaked"] = restored };
                }
            default:
                throw new InvalidOperationException($"unknown command '{cmd}'");
        }
    }

    /// <summary>Diagnostic snapshot of the canvas: tile list with world rects/flags, camera,
    /// safe area and DWM thumbnail counts. Used by scripts/tests to inspect the live state.</summary>
    private JsonObject BuildStateDump()
    {
        var items = new JsonArray();
        foreach (WindowItem it in _items)
        {
            var o = new JsonObject
            {
                ["hwnd"] = (long)it.Hwnd,
                ["title"] = it.Title,
                ["app"] = it.AppKey,
                ["x"] = it.WorldPos.X,
                ["y"] = it.WorldPos.Y,
                ["w"] = it.WorldSize.X,
                ["h"] = it.WorldSize.Y,
                ["minimized"] = it.IsMinimized,
                ["other"] = it.IsOtherDesktop,
            };
            if (it.DesktopId.HasValue) o["desktop"] = it.DesktopId.Value.ToString("N");
            if (!string.IsNullOrEmpty(it.DesktopLabel)) o["label"] = it.DesktopLabel;
            items.Add(o);
        }
        var cam = new JsonObject
        {
            ["x"] = _camera.Center.X, ["y"] = _camera.Center.Y, ["zoom"] = _camera.Zoom,
            ["tx"] = _camera.TargetCenter.X, ["ty"] = _camera.TargetCenter.Y, ["tz"] = _camera.TargetZoom,
            ["settling"] = _camera.IsSettling,
        };
        return new JsonObject
        {
            ["camera"] = cam,
            ["selected"] = _selected,
            ["promoted"] = _promotedHwnd == IntPtr.Zero ? "" : "0x" + _promotedHwnd.ToInt64().ToString("X"),
            ["dwmActive"] = _dwmThumbs?.ActiveCount ?? -1,
            ["dwmRegistered"] = _dwmThumbs?.RegisteredCount ?? -1,
            ["targets"] = _renderer?.ThumbnailTargets.Count ?? -1,
            ["safeTop"] = _safeTopPx,
            ["safeBottom"] = _safeBottomPx,
            ["items"] = items,
        };
    }

    private JsonObject BuildControlStatus()
    {
        var o = new JsonObject
        {
            ["open"] = _open,
            ["selected"] = _selected,
            ["workspace"] = _wmCloak?.ActiveWorkspace ?? "default",
            ["cloaked"] = _wmCloak?.CloakedCount ?? 0,
            ["cloaking"] = _wmCloak?.CloakingEnabled ?? true,
            ["protocol"] = ControlPipe.ProtocolVersion,
            ["version"] = typeof(OverlayForm).Assembly.GetName().Version?.ToString() ?? "",
            ["persistent"] = _alwaysOpen,
            ["background"] = BackgroundPayload(),
        };
        if (_wmCloak != null)
        {
            var ws = new JsonArray();
            foreach (var w in _wmCloak.Workspaces)
                ws.Add(new JsonObject { ["id"] = w.Id, ["monitor"] = w.Monitor, ["name"] = w.Name });
            o["workspaces"] = ws;
        }
        if (_overlayMonitorBounds != Rectangle.Empty)
        {
            o["monitor"] = MonitorDeviceNameFor(_overlayMonitorBounds);
            o["bounds"] = RectJson(_overlayMonitorBounds);
        }
        if (_open && _selected >= 0 && _selected < _items.Count)
        {
            var it = _items[_selected];
            o["selectedWindow"] = new JsonObject
            {
                ["hwnd"] = (long)it.Hwnd,
                ["title"] = it.Title,
                ["app"] = AppName(it.AppKey),
            };
        }
        return o;
    }

    private JsonArray BuildWindowsJson(List<WindowItem> list)
    {
        var arr = new JsonArray();
        foreach (var it in list)
        {
            var entry = new JsonObject
            {
                ["hwnd"] = (long)it.Hwnd,
                ["title"] = it.Title,
                ["app"] = AppName(it.AppKey),
                ["pid"] = WindowScanner.ProcessIdOf(it.Hwnd),
                ["minimized"] = it.IsMinimized,
                ["workspace"] = _wmCloak?.WorkspaceOf(it.Hwnd) ?? "",
            };
            if (NativeMethods.GetWindowRect(it.Hwnd, out NativeMethods.RECT wr))
                entry["bounds"] = new JsonObject
                {
                    ["left"] = wr.Left, ["top"] = wr.Top, ["right"] = wr.Right, ["bottom"] = wr.Bottom,
                };
            arr.Add(entry);
        }
        return arr;
    }

    /// <summary>Periodic window-inventory digest: only scans when a subscriber is connected and
    /// only emits windows.changed when the list actually changed.</summary>
    private void ControlInventoryTick()
    {
        try
        {
            if (_control == null || !_control.HasSubscribers) return;
            var list = WindowScanner.Scan(Handle);
            var sb = new StringBuilder();
            foreach (var it in list)
                sb.Append((long)it.Hwnd).Append(':').Append(it.IsMinimized ? '1' : '0').Append(':').Append(it.Title).Append('\n');
            string digest = sb.ToString();
            if (digest == _controlWindowsDigest) return;
            _controlWindowsDigest = digest;
            BroadcastControl(new JsonObject { ["event"] = "windows.changed", ["windows"] = BuildWindowsJson(list) });
        }
        catch (Exception ex) { Log.Ex("Control.InventoryTick", ex); }
    }

    private void ApplyDockRectReport(JsonObject req)
    {
        string monitorKey = ControlPipe.NormalizeMonitorName(JsonString(req["monitor"]));
        if (monitorKey.Length == 0) throw new InvalidOperationException("set-dock-rect requires 'monitor'");
        if (req["rect"] is JsonObject r)
        {
            int l = JsonInt(r["left"]), t = JsonInt(r["top"]), rt = JsonInt(r["right"]), b = JsonInt(r["bottom"]);
            if (rt <= l || b <= t) _dockRects.Remove(monitorKey);
            else _dockRects[monitorKey] = Rectangle.FromLTRB(l, t, rt, b);
        }
        else
        {
            _dockRects.Remove(monitorKey);
        }
        if (_open)
        {
            ApplySafeArea();
            _renderDirty = true;
        }
    }

    private void ApplyWorkspacesReport(JsonObject req)
    {
        var list = new List<WorkspaceCloakManager.WorkspaceInfo>();
        if (req["workspaces"] is JsonArray arr)
        {
            foreach (var n in arr)
            {
                if (n is not JsonObject w) continue;
                string id = JsonString(w["id"]);
                if (id.Length == 0) continue;
                string name = JsonString(w["name"]);
                list.Add(new WorkspaceCloakManager.WorkspaceInfo(id, JsonString(w["monitor"]), name.Length > 0 ? name : id));
            }
        }
        string active = JsonString(req["active"]);
        _wmCloak?.SetWorkspaces(list, active.Length > 0 ? active : null);
        BroadcastWorkspaceChanged();
    }

    private void BroadcastWorkspaceChanged()
    {
        var arr = new JsonArray();
        if (_wmCloak != null)
        {
            foreach (var w in _wmCloak.Workspaces)
                arr.Add(new JsonObject { ["id"] = w.Id, ["monitor"] = w.Monitor, ["name"] = w.Name });
        }
        BroadcastControl(new JsonObject
        {
            ["event"] = "workspace.changed",
            ["active"] = _wmCloak?.ActiveWorkspace ?? "default",
            ["workspaces"] = arr,
        });
    }

    private void BroadcastControl(JsonObject evt)
    {
        try { _control?.Broadcast(evt); } catch (Exception ex) { Log.Ex("Control.Broadcast", ex); }
    }

    private void BroadcastOverviewOpened()
    {
        if (_control == null || !_control.HasSubscribers) return;
        BroadcastControl(new JsonObject
        {
            ["event"] = "overview.opened",
            ["monitor"] = MonitorDeviceNameFor(_overlayMonitorBounds),
            ["bounds"] = RectJson(_overlayMonitorBounds),
            ["persistent"] = _alwaysOpen,
            ["background"] = BackgroundPayload(),
        });
    }

    private void BroadcastOverviewClosed()
    {
        long activated = (long)_controlActivatedHwnd;
        _controlActivatedHwnd = IntPtr.Zero;
        BroadcastControl(new JsonObject
        {
            ["event"] = "overview.closed",
            ["activatedHwnd"] = activated,
        });
    }

    /// <summary>Foreground changed while the overlay is hidden: tell subscribers which real window
    /// now has focus (skip our own windows).</summary>
    private void OnForegroundChangedForControl(IntPtr root)
    {
        try
        {
            if (_control == null || !_control.HasSubscribers) return;
            if (root == IntPtr.Zero || root == Handle) return;
            if (WindowScanner.ProcessIdOf(root) == Environment.ProcessId) return;
            BroadcastControl(new JsonObject
            {
                ["event"] = "window.focused",
                ["hwnd"] = (long)root,
                ["title"] = WindowScanner.TitleForWindow(root),
                ["app"] = WindowScanner.ProcessNameForWindow(root),
            });
        }
        catch (Exception ex) { Log.Ex("Control.window.focused", ex); }
    }

    private static string AppName(string appKey)
    {
        int sep = appKey.IndexOf('|');
        return sep > 0 ? appKey[..sep] : appKey;
    }

    private static JsonObject RectJson(Rectangle r) => new()
    {
        ["left"] = r.Left, ["top"] = r.Top, ["right"] = r.Right, ["bottom"] = r.Bottom,
    };

    private static string MonitorDeviceNameFor(Rectangle monitor)
    {
        try { return Screen.FromRectangle(monitor)?.DeviceName ?? ""; }
        catch { return ""; }
    }

    private static string JsonString(JsonNode? node)
    {
        try { return node?.GetValue<string>() ?? ""; }
        catch { return ""; }
    }

    private static int JsonInt(JsonNode? node)
    {
        try { return node == null ? 0 : (int)Math.Round(node.GetValue<double>()); }
        catch { return 0; }
    }

    private static long JsonLong(JsonNode? node)
    {
        try { return node == null ? 0 : (long)Math.Round(node.GetValue<double>()); }
        catch { return 0; }
    }

    private static bool DirectionIsPrevious(string direction) =>
        direction.Equals("previous", StringComparison.OrdinalIgnoreCase) ||
        direction.Equals("prev", StringComparison.OrdinalIgnoreCase) ||
        direction.Equals("back", StringComparison.OrdinalIgnoreCase);
}
