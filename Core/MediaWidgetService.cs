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
    public bool IsRunning => _loop is { IsCompleted: false };

    public void Start()
    {
        if (_disposed || _loop != null) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                _manager ??= await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                var session = _manager.GetCurrentSession();
                _session = session;
                if (session != null)
                {
                    var props = await session.TryGetMediaPropertiesAsync();
                    var info = session.GetPlaybackInfo();
                    lock (_gate)
                    {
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
                        _hasSession = false;
                        _title = _artist = _album = "";
                        _playing = false;
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_gate) { _hasSession = false; _title = _artist = _album = ""; _playing = false; }
                if (!_loggedError) { _loggedError = true; Log.Ex("MediaWidgetService", ex); }
            }

            try { await Task.Delay(1200, ct); }
            catch { break; }
        }
    }

    public void TogglePlayPause()
    {
        var session = _session;
        if (session != null) _ = RunAsync("TogglePlayPause", async () => { await session.TryTogglePlayPauseAsync(); });
    }

    public void Next()
    {
        var session = _session;
        if (session != null) _ = RunAsync("Next", async () => { await session.TrySkipNextAsync(); });
    }

    public void Previous()
    {
        var session = _session;
        if (session != null) _ = RunAsync("Previous", async () => { await session.TrySkipPreviousAsync(); });
    }

    private static async Task RunAsync(string name, Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { Log.Ex("MediaWidgetService." + name, ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        _session = null;
        _manager = null;
    }
}
