using System.Diagnostics;

namespace LaptopedWM.Core;

/// <summary>
/// Background reader/controller for the Windows Global System Media Transport Controls session
/// (the system "now playing" source). All failures are swallowed so the media widget simply
/// shows "No media playing" when nothing is available.
/// </summary>
internal sealed class MediaWidgetService : IDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private bool _disposed;
    private bool _loggedError;
    private Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager? _manager;
    private Windows.Media.Control.GlobalSystemMediaTransportControlsSession? _session;

    private string _title = "";
    private string _artist = "";
    private string _album = "";
    private bool _playing;
    private bool _hasSession;

    public string Title { get { lock (_gate) return _title; } }
    public string Artist { get { lock (_gate) return _artist; } }
    public string Album { get { lock (_gate) return _album; } }
    public bool IsPlaying { get { lock (_gate) return _playing; } }
    public bool HasSession { get { lock (_gate) return _hasSession; } }
    public bool IsRunning { get { lock (_gate) return _loop is { IsCompleted: false }; } }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _loop != null) return;
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            _loop = Task.Run(() => LoopAsync(token));
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager? manager;
                lock (_gate)
                {
                    if (_disposed) break;
                    manager = _manager;
                }

                if (manager == null)
                {
                    manager = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager
                        .RequestAsync().AsTask().ConfigureAwait(false);
                    if (ct.IsCancellationRequested) break;
                    lock (_gate)
                    {
                        if (_disposed) break;
                        _manager = manager;
                    }
                }

                if (ct.IsCancellationRequested) break;
                var session = manager.GetCurrentSession();
                if (ct.IsCancellationRequested) break;
                lock (_gate)
                {
                    if (_disposed) break;
                    _session = session;
                }

                if (session != null)
                {
                    var props = await session.TryGetMediaPropertiesAsync().AsTask().ConfigureAwait(false);
                    if (ct.IsCancellationRequested) break;
                    var info = session.GetPlaybackInfo();
                    lock (_gate)
                    {
                        if (_disposed) break;
                        _hasSession = true;
                        _title = props?.Title ?? "";
                        _artist = props?.Artist ?? "";
                        _album = props?.AlbumTitle ?? "";
                        _playing = info?.PlaybackStatus ==
                            Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    }
                }
                else
                {
                    lock (_gate)
                    {
                        if (_disposed) break;
                        _hasSession = false;
                        _title = _artist = _album = "";
                        _playing = false;
                    }
                }
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) break;
                lock (_gate)
                {
                    if (_disposed) break;
                    _hasSession = false;
                    _title = _artist = _album = "";
                    _playing = false;
                    if (!_loggedError) { _loggedError = true; Log.Ex("MediaWidgetService", ex); }
                }
            }

            try { await Task.Delay(1200, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void RunSessionAction(
        string name,
        Func<Windows.Media.Control.GlobalSystemMediaTransportControlsSession, Task> action)
    {
        Windows.Media.Control.GlobalSystemMediaTransportControlsSession? session;
        lock (_gate)
        {
            if (_disposed) return;
            session = _session;
        }
        if (session != null) _ = RunAsync(name, () => action(session));
    }

    public void TogglePlayPause() =>
        RunSessionAction("TogglePlayPause", async session => { await session.TryTogglePlayPauseAsync(); });

    public void Next() =>
        RunSessionAction("Next", async session => { await session.TrySkipNextAsync(); });

    public void Previous() =>
        RunSessionAction("Previous", async session => { await session.TrySkipPreviousAsync(); });

    private async Task RunAsync(string name, Func<Task> action)
    {
        try { await action().ConfigureAwait(false); }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (_disposed) return;
            }
            Log.Ex("MediaWidgetService." + name, ex);
        }
    }

    public void Dispose()
    {
        Task? loop;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            loop = _loop;
            cts = _cts;
            try { cts?.Cancel(); } catch { }
        }

        // LoopAsync runs on the thread pool and only uses ConfigureAwait(false), so waiting here
        // (even on the UI thread) cannot deadlock. Bound the wait in case a WinRT call hangs.
        bool loopCompleted = true;
        if (loop != null)
        {
            try { loopCompleted = loop.Wait(TimeSpan.FromSeconds(2)); }
            catch { loopCompleted = true; } // faulted/cancelled task: nothing left to join
        }

        lock (_gate)
        {
            _session = null;
            _manager = null;
            _loop = null;
            _cts = null;
        }

        // Only dispose the CTS once the loop has stopped using its token.
        if (loopCompleted)
        {
            try { cts?.Dispose(); } catch { }
        }
    }
}
