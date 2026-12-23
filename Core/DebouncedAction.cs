using System.Windows.Forms;

namespace LaptopedWM.Core;

/// <summary>
/// Coalesces rapid UI-driven state changes into one store write shortly after the last change.
/// Must be constructed and used on the UI thread so the WinForms timer ticks with the message loop.
/// </summary>
internal sealed class DebouncedAction : IDisposable
{
    private readonly System.Windows.Forms.Timer _timer;
    private readonly Action _action;
    private bool _pending;
    private bool _disposed;

    public DebouncedAction(int intervalMs, Action action)
    {
        _action = action;
        _timer = new System.Windows.Forms.Timer { Interval = intervalMs };
        _timer.Tick += (_, _) => Flush();
    }

    public void Schedule()
    {
        if (_disposed) return;
        _pending = true;
        _timer.Stop();
        _timer.Start();
    }

    public void Flush()
    {
        _timer.Stop();
        if (!_pending) return;
        _pending = false;
        try { _action(); }
        catch (Exception ex) { Log.Ex("DebouncedAction", ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Flush();
        _disposed = true;
        _timer.Dispose();
    }
}
