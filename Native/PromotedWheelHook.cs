using System.Drawing;
using System.Runtime.InteropServices;

namespace LaptopedWM.Native;

/// <summary>Low-level mouse hook installed ONLY while a real window is promoted over its tile:
/// Ctrl+wheel is routed to the canvas (zoom) even when the pointer is over the promoted window, so
/// the canvas can always be zoomed away from it; plain wheel over the window still goes to the
/// app. Uninstalled when nothing is promoted, so there is zero global hook overhead otherwise.</summary>
internal sealed class PromotedWheelHook : IDisposable
{
    private readonly NativeMethods.LowLevelMouseProc _proc;
    private IntPtr _hook;

    /// <summary>Ctrl+wheel: (wheel delta, screen point).</summary>
    public event Action<int, Point>? Wheel;

    public PromotedWheelHook() { _proc = Callback; }

    public bool Active => _hook != IntPtr.Zero;

    public void SetActive(bool active)
    {
        if (active == Active) return;
        if (active)
        {
            try
            {
                _hook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _proc,
                    NativeMethods.GetModuleHandle(null), 0);
                if (_hook == IntPtr.Zero)
                    Core.Log.Write($"PromotedWheelHook: SetWindowsHookEx failed (win32 {Marshal.GetLastWin32Error()})");
            }
            catch (Exception ex)
            {
                Core.Log.Ex("PromotedWheelHook.Install", ex);
                _hook = IntPtr.Zero;
            }
        }
        else
        {
            try { if (_hook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_hook); } catch { }
            _hook = IntPtr.Zero;
        }
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && _hook != IntPtr.Zero && (int)wParam == NativeMethods.WM_MOUSEWHEEL &&
                (NativeMethods.GetAsyncKeyState((int)NativeMethods.VK_CONTROL) & 0x8000) != 0)
            {
                var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                int delta = unchecked((short)((info.mouseData >> 16) & 0xFFFF));
                if (delta != 0)
                {
                    Wheel?.Invoke(delta, new Point(info.pt.X, info.pt.Y));
                    return (IntPtr)1; // handled: zoom the canvas instead of the promoted app
                }
            }
        }
        catch { }
        return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose() => SetActive(false);
}
