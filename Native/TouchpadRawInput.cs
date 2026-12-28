using System.Runtime.InteropServices;
using Microsoft.Win32;
using LaptopedWM.Core;

namespace LaptopedWM.Native;

/// <summary>
/// Listen-only Raw Input listener for Windows Precision Touchpads (HID usage page Digitizer 0x0D,
/// usage Touch Pad 0x05). Ported from WinRust's <c>touchpad.rs</c>.
///
/// Why: a three-finger horizontal swipe opens Explorer's own task switcher without any keyboard
/// event, so a low-level keyboard hook never sees it. Windows still delivers the touchpad's raw HID
/// reports to a window registered with <c>RIDEV_INPUTSINK</c>, so this class reassembles contact
/// frames, feeds <see cref="TouchpadSwipeTracker"/>, and raises events for the host app to drive
/// LaptopedWM's overlay (and dismiss Explorer's switcher itself). It never blocks or consumes input:
/// Windows runs its own gesture as before. Contact centroids are also streamed as pan deltas:
/// two fingers while the host allows it (pointer on the canvas), three fingers always (free pan).
///
/// Threading: the hidden window is created and raw input registered on the thread that constructs
/// this object (the UI thread, which runs the message loop). <c>WM_INPUT</c> is delivered to the
/// hidden window's WndProc on that same thread, and events are raised synchronously there. Handlers
/// must not pump messages; a re-entrancy guard drops nested <c>WM_INPUT</c> while a handler runs.
/// Call <see cref="Dispose"/> on the same thread.
///
/// Failures never throw: registration or parsing failures leave <see cref="IsAvailable"/> false
/// and are logged only when <c>LaptopedWM_TRACKPAD_DEBUG=1</c>.
/// </summary>
internal sealed unsafe class TouchpadRawInput : IDisposable
{
    // HID usages / usage pages (see WinRust touchpad.rs).
    private const ushort UsagePageGenericDesktop = 0x01;
    private const ushort UsagePageDigitizer = 0x0D;
    private const ushort UsageTouchPad = 0x05;
    private const ushort UsageX = 0x30;
    private const ushort UsageY = 0x31;
    private const ushort UsageTipSwitch = 0x42;
    private const ushort UsageContactCount = 0x54;

    // Window messages.
    private const uint WmDestroy = 0x0002;
    private const uint WmClose = 0x0010;
    private const uint WmInput = 0x00FF;

    // Raw Input constants.
    private const uint RiDevRemove = 0x00000001;
    private const uint RiDevInputSink = 0x00000100;
    private const uint RiInput = 0x10000003;
    private const uint RiTypeHid = 2;
    private const uint RiDiPreparsedData = 0x20000005;

    // HID parser constants.
    private const uint HidpInput = 0;
    private const uint HidpStatusSuccess = 0x00110000;
    private const uint HidpStatusBufferTooSmall = 0xC0110007;

    // Hidden top-level window (never shown, never activated, no taskbar button).
    private const uint WsPopup = 0x80000000;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExNoActivate = 0x08000000;

    private const int RawHidHeaderSize = 8; // RAWHID: dwSizeHid + dwCount (x64; fixed on all archs)

    private readonly bool _debug = Environment.GetEnvironmentVariable("LaptopedWM_TRACKPAD_DEBUG") == "1";
    private readonly TouchpadSwipeTracker _tracker = new();
    private readonly Dictionary<IntPtr, Pad> _pads = new();
    private readonly HashSet<IntPtr> _badDevices = new();

    // Frame assembly shared across pads (mirrors WinRust's thread-local FRAME).
    private uint _expected;
    private uint _seen;
    private readonly List<(float X, float Y)> _points = new();
    private readonly List<List<(float X, float Y)>> _frames = new();
    private readonly ushort[] _usageBuffer = new ushort[8];

    // Registry cache for ThreeFingerSlideEnabled.
    private long _slideSettingTicks = long.MinValue;
    private int? _slideSetting;

    // Window / registration state.
    private bool _disposed;
    private bool _registered;
    private bool _inInput;
    private bool _deviceSeen;
    private bool _classRegistered;
    private IntPtr _hwnd;
    private IntPtr _hInstance;
    private string? _className;
    private uint _threadId;
    private Native.WndProcDelegate? _wndProc;

    /// <summary>
    /// True when LaptopedWM disables Windows' own 3-finger slides and owns the 3-finger gestures.
    /// When false, the Windows "Three-finger gestures / Swipes" setting decides what we handle.
    /// </summary>
    public bool TakeOverSystemGestures { get; set; } = true;

    /// <summary>True once <c>RegisterRawInputDevices</c> succeeded (registration succeeded / device seen).</summary>
    public bool IsAvailable => _registered;

    /// <summary>True once at least one touchpad device's HID capabilities were read.</summary>
    public bool DeviceSeen => _deviceSeen;

    /// <summary>Two-finger pan (centroid delta in normalized touchpad units) while the host
    /// allows it (<see cref="TwoFingerPanAllowed"/>): only when the pointer is over the canvas;
    /// over a real app window the app keeps the two-finger scroll.</summary>
    public event Action<float, float>? TwoFingerPan;
    /// <summary>Host gate for two-finger panning (called on the UI thread per frame).</summary>
    public Func<bool>? TwoFingerPanAllowed { get; set; }
    private bool _panPrevValid;
    private float _panPrevCx, _panPrevCy;

    /// <summary>Three-finger free pan (centroid delta in normalized touchpad units): pans the
    /// canvas in any direction, anywhere, including over a focused app window.</summary>
    public event Action<float, float>? ThreeFingerPan;
    private bool _threePrevValid;
    private float _threePrevCx, _threePrevCy;
    // A gesture that ever had 4+ fingers is a four-finger gesture: its lift (3/2/1 contacts on
    // the way to 0) must not be mistaken for a three-finger pan.
    private bool _threePanBlocked;

    /// <summary>Four-finger swipe completed while the overlay is closed (direction in physical finger direction).</summary>
    public event Action<NavKey>? FourSwipe;

    /// <summary>Four fingers tapped the pad while the overlay is closed.</summary>
    public event Action? FourTap;

    public TouchpadRawInput()
    {
        Start();
    }

    /// <summary>
    /// Creates the hidden window (if needed) and registers for touchpad raw input. Idempotent;
    /// safe to call from the constructor / UI thread. Never throws.
    /// </summary>
    public void Start()
    {
        if (_disposed || _registered) return;
        try
        {
            if (_hwnd == IntPtr.Zero) CreateHiddenWindow();
            if (_hwnd == IntPtr.Zero) return;

            var devices = new Native.RAWINPUTDEVICE[]
            {
                new()
                {
                    usUsagePage = UsagePageDigitizer,
                    usUsage = UsageTouchPad,
                    dwFlags = RiDevInputSink,
                    hwndTarget = _hwnd,
                },
            };
            if (!Native.RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<Native.RAWINPUTDEVICE>()))
            {
                int err = Marshal.GetLastWin32Error();
                if (_debug) Log.Write($"TouchpadRawInput: RegisterRawInputDevices failed err={err}");
                return;
            }
            _registered = true;
            if (_debug) Log.Write($"TouchpadRawInput: registered touchpad raw input (RIDEV_INPUTSINK) hwnd=0x{_hwnd.ToInt64():X}");
        }
        catch (Exception ex)
        {
            if (_debug) Log.Ex("TouchpadRawInput.Start", ex);
        }
    }

    /// <summary>
    /// Unregisters raw input (<c>RIDEV_REMOVE</c>) and destroys the hidden window. Intended for the
    /// thread that created the object; from another thread it unregisters and posts WM_CLOSE so the
    /// owning thread destroys the window and frees the preparsed-data buffers.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_registered)
            {
                var remove = new Native.RAWINPUTDEVICE[]
                {
                    new()
                    {
                        usUsagePage = UsagePageDigitizer,
                        usUsage = UsageTouchPad,
                        dwFlags = RiDevRemove,
                        hwndTarget = IntPtr.Zero,
                    },
                };
                Native.RegisterRawInputDevices(remove, 1, (uint)Marshal.SizeOf<Native.RAWINPUTDEVICE>());
                _registered = false;
            }
        }
        catch (Exception ex)
        {
            if (_debug) Log.Ex("TouchpadRawInput.Dispose(unregister)", ex);
        }

        try
        {
            if (_hwnd != IntPtr.Zero)
            {
                bool sameThread = _threadId == 0 || _threadId == Native.GetCurrentThreadId();
                if (sameThread)
                {
                    // DestroyWindow sends WM_DESTROY synchronously; WindowProc frees the pads.
                    Native.DestroyWindow(_hwnd);
                    _hwnd = IntPtr.Zero;
                    if (_classRegistered && _className != null)
                    {
                        Native.UnregisterClassW(_className, _hInstance);
                        _classRegistered = false;
                    }
                }
                else
                {
                    // Window belongs to another thread: let that thread destroy it (and free pads).
                    Native.PostMessageW(_hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
                }
            }
            else if (_classRegistered && _className != null)
            {
                Native.UnregisterClassW(_className, _hInstance);
                _classRegistered = false;
            }
        }
        catch (Exception ex)
        {
            if (_debug) Log.Ex("TouchpadRawInput.Dispose(window)", ex);
        }
    }

    private void CreateHiddenWindow()
    {
        _hInstance = Native.GetModuleHandleW(null);
        _className = "LaptopedWM.TouchpadRawInput." + Guid.NewGuid().ToString("N");
        _wndProc = WindowProc; // keep the delegate alive for the lifetime of the class/window

        IntPtr namePtr = Marshal.StringToHGlobalUni(_className);
        ushort atom;
        try
        {
            var wc = new Native.WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEXW>(),
                style = 0,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                cbClsExtra = 0,
                cbWndExtra = 0,
                hInstance = _hInstance,
                hIcon = IntPtr.Zero,
                hCursor = IntPtr.Zero,
                hbrBackground = IntPtr.Zero,
                lpszMenuName = IntPtr.Zero,
                lpszClassName = namePtr,
                hIconSm = IntPtr.Zero,
            };
            atom = Native.RegisterClassExW(ref wc);
        }
        finally
        {
            Marshal.FreeHGlobal(namePtr);
        }

        if (atom == 0)
        {
            int err = Marshal.GetLastWin32Error();
            if (_debug) Log.Write($"TouchpadRawInput: RegisterClassExW failed err={err}");
            _className = null;
            return;
        }
        _classRegistered = true;

        _hwnd = Native.CreateWindowExW(
            WsExToolWindow | WsExNoActivate,
            _className,
            "LaptopedWM Touchpad Raw Input",
            WsPopup,
            0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, _hInstance, IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            if (_debug) Log.Write($"TouchpadRawInput: CreateWindowExW failed err={err}");
            Native.UnregisterClassW(_className, _hInstance);
            _classRegistered = false;
            _className = null;
            return;
        }

        _threadId = Native.GetCurrentThreadId();
        if (_debug) Log.Write($"TouchpadRawInput: hidden window created hwnd=0x{_hwnd.ToInt64():X}");
    }

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == WmInput)
            {
                if (!_disposed && !_inInput)
                {
                    _inInput = true;
                    try { HandleRawInput(lParam); }
                    finally { _inInput = false; }
                }
                return IntPtr.Zero;
            }

            if (msg == WmDestroy)
            {
                if (hWnd == _hwnd) _hwnd = IntPtr.Zero;
                CleanupPads();
                return IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            // The UI thread must never see an exception from raw input parsing.
            if (_debug) Log.Ex($"TouchpadRawInput.WndProc(0x{msg:X})", ex);
        }
        return Native.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void CleanupPads()
    {
        foreach (Pad pad in _pads.Values)
        {
            if (pad.Prepared != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(pad.Prepared);
                pad.Prepared = IntPtr.Zero;
            }
        }
        _pads.Clear();
        _badDevices.Clear();
        _points.Clear();
        _frames.Clear();
        _expected = 0;
        _seen = 0;
    }

    private void HandleRawInput(IntPtr lParam)
    {
        uint headerSize = (uint)Marshal.SizeOf<Native.RAWINPUTHEADER>();
        uint size = 0;
        Native.GetRawInputData(lParam, RiInput, IntPtr.Zero, ref size, headerSize);
        if (size < headerSize + RawHidHeaderSize || size > int.MaxValue - 16) return;

        IntPtr buffer = Marshal.AllocHGlobal((int)size + 8);
        try
        {
            uint got = Native.GetRawInputData(lParam, RiInput, buffer, ref size, headerSize);
            if (got == uint.MaxValue || got < headerSize + RawHidHeaderSize) return;

            Native.RAWINPUTHEADER header = Marshal.PtrToStructure<Native.RAWINPUTHEADER>(buffer);
            if (header.dwType != RiTypeHid) return;

            Pad? pad = GetOrAddPad(header.hDevice);
            if (pad == null) return;

            Native.RAWHID hid = Marshal.PtrToStructure<Native.RAWHID>(buffer + (int)headerSize);
            long reportSize = hid.dwSizeHid;
            long reportCount = hid.dwCount;
            long needed = (long)headerSize + RawHidHeaderSize + reportSize * reportCount;
            if (reportSize == 0 || needed > got) return;

            IntPtr data = buffer + (int)headerSize + RawHidHeaderSize;
            _frames.Clear();
            for (long r = 0; r < reportCount; r++)
            {
                IntPtr report = data + (int)(r * reportSize);
                ReportContacts(pad, report, hid.dwSizeHid, _frames);
            }

            if (_frames.Count == 0) return;

            TouchpadAllow allow = CurrentAllow();
            for (int f = 0; f < _frames.Count; f++)
            {
                List<(float X, float Y)> frame = _frames[f];
                UpdatePanDeltas(frame);
                TouchpadAction? action = _tracker.Frame(frame, allow);
                if (action.HasValue) Dispatch(action.Value);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Continuous pan deltas from touching contacts: two fingers only when the host
    /// allows them (pointer on the canvas), three fingers always (free canvas pan).</summary>
    private void UpdatePanDeltas(List<(float X, float Y)> frame)
    {
        int n = frame.Count;

        if (n == 2 && TwoFingerPanAllowed?.Invoke() == true)
        {
            float cx = (frame[0].X + frame[1].X) * 0.5f;
            float cy = (frame[0].Y + frame[1].Y) * 0.5f;
            if (_panPrevValid)
            {
                float pdx = cx - _panPrevCx, pdy = cy - _panPrevCy;
                if (pdx != 0f || pdy != 0f) TwoFingerPan?.Invoke(pdx, pdy);
            }
            _panPrevCx = cx; _panPrevCy = cy; _panPrevValid = true;
        }
        else _panPrevValid = false;

        if (n == 0)
        {
            _threePanBlocked = false;
            _threePrevValid = false;
        }
        else if (n > 3)
        {
            _threePanBlocked = true;
            _threePrevValid = false;
        }
        else if (n == 3 && !_threePanBlocked)
        {
            float cx = (frame[0].X + frame[1].X + frame[2].X) / 3f;
            float cy = (frame[0].Y + frame[1].Y + frame[2].Y) / 3f;
            if (_threePrevValid)
            {
                float pdx = cx - _threePrevCx, pdy = cy - _threePrevCy;
                if (pdx != 0f || pdy != 0f) ThreeFingerPan?.Invoke(pdx, pdy);
            }
            _threePrevCx = cx; _threePrevCy = cy; _threePrevValid = true;
        }
        else _threePrevValid = false;
    }

    private Pad? GetOrAddPad(IntPtr device)
    {
        if (_pads.TryGetValue(device, out Pad? known)) return known;
        if (_badDevices.Contains(device)) return null;

        Pad? pad = CreatePad(device);
        if (pad == null)
        {
            _badDevices.Add(device);
            if (_debug) Log.Write($"TouchpadRawInput: could not read HID caps for device 0x{device.ToInt64():X}");
            return null;
        }

        _pads[device] = pad;
        _deviceSeen = true;
        if (_debug) Log.Write($"TouchpadRawInput: touchpad device 0x{device.ToInt64():X} finger collections={pad.Fingers.Count}");
        return pad;
    }

    /// <summary>
    /// Reads one device's preparsed data and finger collections (X/Y logical maxima per link
    /// collection), mirroring WinRust's <c>pad()</c>.
    /// </summary>
    private Pad? CreatePad(IntPtr device)
    {
        uint size = 0;
        Native.GetRawInputDeviceInfoW(device, RiDiPreparsedData, IntPtr.Zero, ref size);
        if (size == 0 || size > 16u * 1024 * 1024) return null;

        // Keep the preparsed data 8-byte aligned (WinRust stores it in a Vec<u64>).
        int alloc = (int)((size + 7u) & ~7u);
        IntPtr pp = Marshal.AllocHGlobal(alloc);
        bool ok = false;
        try
        {
            uint copied = Native.GetRawInputDeviceInfoW(device, RiDiPreparsedData, pp, ref size);
            if (copied == uint.MaxValue) return null;

            int capsSize = Marshal.SizeOf<Native.HidpValueCaps>();
            if (capsSize != 72)
            {
                if (_debug) Log.Write($"TouchpadRawInput: unexpected HIDP_VALUE_CAPS size {capsSize}");
                return null;
            }

            const int maxCaps = 1024;
            int capacity = 64;
            IntPtr capsBuf = Marshal.AllocHGlobal(capacity * capsSize);
            try
            {
                var caps = new List<Native.HidpValueCaps>();
                while (true)
                {
                    ushort capLen = (ushort)capacity;
                    uint status = Native.HidP_GetValueCaps(HidpInput, capsBuf, ref capLen, pp);
                    if (status == HidpStatusBufferTooSmall && capLen > capacity && capLen <= maxCaps)
                    {
                        capacity = capLen;
                        capsBuf = Marshal.ReAllocHGlobal(capsBuf, (IntPtr)(capacity * capsSize));
                        continue;
                    }
                    if (status != HidpStatusSuccess) return null;

                    int count = Math.Min((int)capLen, capacity);
                    for (int i = 0; i < count; i++)
                        caps.Add(Marshal.PtrToStructure<Native.HidpValueCaps>(capsBuf + i * capsSize));
                    break;
                }

                var fingers = new List<PadFinger>();
                foreach (Native.HidpValueCaps c in caps)
                {
                    if (c.UsagePage != UsagePageGenericDesktop || UsageOf(c) != UsageX) continue;
                    int? xmax = FindLogicalMax(caps, c.LinkCollection, UsageX);
                    int? ymax = FindLogicalMax(caps, c.LinkCollection, UsageY);
                    if (xmax is > 0 && ymax is > 0)
                        fingers.Add(new PadFinger(c.LinkCollection, xmax.Value, ymax.Value));
                }

                ok = true;
                return new Pad(pp, fingers);
            }
            finally
            {
                Marshal.FreeHGlobal(capsBuf);
            }
        }
        finally
        {
            if (!ok) Marshal.FreeHGlobal(pp);
        }
    }

    private static ushort UsageOf(in Native.HidpValueCaps c) =>
        c.IsRange != 0 ? c.Anonymous.Range.UsageMin : c.Anonymous.NotRange.Usage;

    private static int? FindLogicalMax(List<Native.HidpValueCaps> caps, ushort link, ushort usage)
    {
        for (int i = 0; i < caps.Count; i++)
        {
            Native.HidpValueCaps c = caps[i];
            if (c.UsagePage == UsagePageGenericDesktop && c.LinkCollection == link && UsageOf(c) == usage)
                return c.LogicalMax;
        }
        return null;
    }

    /// <summary>
    /// Reads one HID report into the shared frame buffer; completed frames are appended to
    /// <paramref name="output"/>. Mirrors WinRust's <c>report_contacts()</c> exactly, including the
    /// hybrid-mode behavior where the first report carries Contact Count and each report may carry
    /// only one finger collection.
    /// </summary>
    private void ReportContacts(Pad pad, IntPtr report, uint len, List<List<(float X, float Y)>> output)
    {
        bool hasCount = Native.HidP_GetUsageValue(
            HidpInput, UsagePageDigitizer, 0, UsageContactCount, out uint cc,
            pad.Prepared, report, len) == HidpStatusSuccess;

        if (hasCount && cc > 0)
        {
            // A new frame starts; one still unfinished is given as it is.
            if (_seen > 0)
            {
                output.Add(new List<(float X, float Y)>(_points));
                _points.Clear();
            }
            _expected = cc;
            _seen = 0;
            _points.Clear();
        }

        for (int i = 0; i < pad.Fingers.Count; i++)
        {
            if (_seen >= _expected) break;
            PadFinger f = pad.Fingers[i];

            if (Native.HidP_GetUsageValue(HidpInput, UsagePageGenericDesktop, f.LinkCollection, UsageX, out uint x,
                    pad.Prepared, report, len) != HidpStatusSuccess ||
                Native.HidP_GetUsageValue(HidpInput, UsagePageGenericDesktop, f.LinkCollection, UsageY, out uint y,
                    pad.Prepared, report, len) != HidpStatusSuccess)
            {
                continue;
            }

            uint ul = (uint)_usageBuffer.Length;
            bool tip = false;
            fixed (ushort* usages = _usageBuffer)
            {
                uint st = Native.HidP_GetUsages(HidpInput, UsagePageDigitizer, f.LinkCollection, usages, ref ul,
                    pad.Prepared, report, len);
                if (st == HidpStatusSuccess)
                {
                    int n = (int)Math.Min(ul, (uint)_usageBuffer.Length);
                    for (int k = 0; k < n; k++)
                    {
                        if (usages[k] == UsageTipSwitch)
                        {
                            tip = true;
                            break;
                        }
                    }
                }
            }

            _seen++;
            if (tip)
                _points.Add(((float)x / f.XMax, (float)y / f.YMax));
        }

        if (_expected > 0 && _seen >= _expected)
        {
            output.Add(new List<(float X, float Y)>(_points));
            _points.Clear();
            _seen = 0;
            _expected = 0;
        }
    }

    private TouchpadAllow CurrentAllow()
    {
        // Takeover mode: our own tracker always handles the three-finger swipes, while Windows'
        // native slides are disabled via SystemTouchpadSettings so the two never overlap.
        if (TakeOverSystemGestures) return TouchpadAllow.All;

        long now = Environment.TickCount64;
        if (_slideSettingTicks == long.MinValue || now - _slideSettingTicks >= 1000)
        {
            _slideSetting = ReadThreeFingerSlideEnabled();
            _slideSettingTicks = now;
        }
        return TouchpadSwipeTracker.FromSlideSetting(_slideSetting);
    }

    /// <summary>
    /// Reads HKCU\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\ThreeFingerSlideEnabled.
    /// Missing (null) means the Windows default: 1 ("Switch apps and show desktop"). A present value
    /// that is not a DWORD is mapped to -1 (custom/off) rather than the default.
    /// </summary>
    private static int? ReadThreeFingerSlideEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad");
            object? value = key?.GetValue("ThreeFingerSlideEnabled");
            return value switch
            {
                null => null,
                int i => i,
                long l when l >= int.MinValue && l <= int.MaxValue => (int)l,
                _ => -1,
            };
        }
        catch
        {
            return null;
        }
    }

    private void Dispatch(TouchpadAction action)
    {
        if (_debug)
        {
            string what = action.Kind switch
            {
                TouchpadActionKind.SwitchApps => $"SwitchApps back={action.Back}",
                TouchpadActionKind.Step => $"Step back={action.Back}",
                TouchpadActionKind.Commit => "Commit",
                TouchpadActionKind.Cancel => "Cancel",
                TouchpadActionKind.SwipeUp => "SwipeUp",
                TouchpadActionKind.SwipeDown => "SwipeDown",
                TouchpadActionKind.FourSwipeUp => "FourSwipeUp",
                TouchpadActionKind.FourSwipeDown => "FourSwipeDown",
                TouchpadActionKind.FourSwipeLeft => "FourSwipeLeft",
                TouchpadActionKind.FourSwipeRight => "FourSwipeRight",
                TouchpadActionKind.FourTap => "FourTap",
                _ => action.Kind.ToString(),
            };
            Log.Write($"TouchpadRawInput: {what}");
        }

        switch (action.Kind)
        {
            // Three-finger gestures are free canvas panning now (UpdatePanDeltas); the old
            // three-finger swipe actions (switch apps / overview / show desktop) are not raised.
            case TouchpadActionKind.SwitchApps:
            case TouchpadActionKind.Step:
            case TouchpadActionKind.Commit:
            case TouchpadActionKind.Cancel:
            case TouchpadActionKind.SwipeUp:
            case TouchpadActionKind.SwipeDown:
                break;
            case TouchpadActionKind.FourSwipeUp: FourSwipe?.Invoke(NavKey.Up); break;
            case TouchpadActionKind.FourSwipeDown: FourSwipe?.Invoke(NavKey.Down); break;
            case TouchpadActionKind.FourSwipeLeft: FourSwipe?.Invoke(NavKey.Left); break;
            case TouchpadActionKind.FourSwipeRight: FourSwipe?.Invoke(NavKey.Right); break;
            case TouchpadActionKind.FourTap: FourTap?.Invoke(); break;
        }
    }

    private sealed class Pad
    {
        public IntPtr Prepared;
        public readonly List<PadFinger> Fingers;

        public Pad(IntPtr prepared, List<PadFinger> fingers)
        {
            Prepared = prepared;
            Fingers = fingers;
        }
    }

    private readonly struct PadFinger
    {
        public readonly ushort LinkCollection;
        public readonly int XMax;
        public readonly int YMax;

        public PadFinger(ushort linkCollection, int xMax, int yMax)
        {
            LinkCollection = linkCollection;
            XMax = xMax;
            YMax = yMax;
        }
    }

    /// <summary>Win32 / HID interop used only by this file (kept separate from NativeMethods).</summary>
    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWHID
        {
            public uint dwSizeHid;
            public uint dwCount;
        }

        // HIDP_VALUE_CAPS (hidpi.h), packed(4), x64 layout verified against Microsoft's
        // recompiled hidpi.h / windows-rs metadata:
        //   UsagePage 0, ReportID 2, IsAlias 3, BitField 4, LinkCollection 6, LinkUsage 8,
        //   LinkUsagePage 10, IsRange 12, IsStringRange 13, IsDesignatorRange 14, IsAbsolute 15,
        //   HasNull 16, Reserved 17, BitSize 18, ReportCount 20, Reserved2[5] 22..32,
        //   UnitsExp 32, Units 36, LogicalMin 40, LogicalMax 44, PhysicalMin 48, PhysicalMax 52,
        //   union Range/NotRange 56..72. Total size: 72 bytes.
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct HidpValueCaps
        {
            public ushort UsagePage;
            public byte ReportId;
            public byte IsAlias;
            public ushort BitField;
            public ushort LinkCollection;
            public ushort LinkUsage;
            public ushort LinkUsagePage;
            public byte IsRange;
            public byte IsStringRange;
            public byte IsDesignatorRange;
            public byte IsAbsolute;
            public byte HasNull;
            public byte Reserved;
            public ushort BitSize;
            public ushort ReportCount;
            public ushort Reserved2_0;
            public ushort Reserved2_1;
            public ushort Reserved2_2;
            public ushort Reserved2_3;
            public ushort Reserved2_4;
            public uint UnitsExp;
            public uint Units;
            public int LogicalMin;
            public int LogicalMax;
            public int PhysicalMin;
            public int PhysicalMax;
            public HidpValueCapsUnion Anonymous;
        }

        [StructLayout(LayoutKind.Explicit, Size = 16)]
        public struct HidpValueCapsUnion
        {
            [FieldOffset(0)] public HidpRange Range;
            [FieldOffset(0)] public HidpNotRange NotRange;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct HidpRange
        {
            public ushort UsageMin;
            public ushort UsageMax;
            public ushort StringMin;
            public ushort StringMax;
            public ushort DesignatorMin;
            public ushort DesignatorMax;
            public ushort DataIndexMin;
            public ushort DataIndexMax;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct HidpNotRange
        {
            public ushort Usage;
            public ushort Reserved1;
            public ushort StringIndex;
            public ushort Reserved2;
            public ushort DesignatorIndex;
            public ushort Reserved3;
            public ushort DataIndex;
            public ushort Reserved4;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public IntPtr lpszMenuName;
            public IntPtr lpszClassName;
            public IntPtr hIconSm;
        }

        public delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool RegisterRawInputDevices(
            [In] RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetRawInputData(
            IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetRawInputDeviceInfoW(
            IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

        [DllImport("hid.dll")]
        public static extern uint HidP_GetValueCaps(
            uint ReportType, IntPtr ValueCaps, ref ushort ValueCapsLength, IntPtr PreparsedData);

        [DllImport("hid.dll")]
        public static extern uint HidP_GetUsageValue(
            uint ReportType, ushort UsagePage, ushort LinkCollection, ushort Usage,
            out uint UsageValue, IntPtr PreparsedData, IntPtr Report, uint ReportLength);

        [DllImport("hid.dll")]
        public static extern uint HidP_GetUsages(
            uint ReportType, ushort UsagePage, ushort LinkCollection, ushort* UsageList,
            ref uint UsageLength, IntPtr PreparsedData, IntPtr Report, uint ReportLength);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr GetModuleHandleW(string? lpModuleName);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateWindowExW(
            uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
            int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu,
            IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr DefWindowProcW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    }
}
