using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LaptopedWM.Core;

/// <summary>Newline-delimited JSON control server on a named pipe. The pipe ACL grants the
/// current user (any integrity level, so an unelevated shell can talk to our elevated instance),
/// SYSTEM and Administrators. Commands are handed to the dispatcher, which returns the fields to
/// merge into {"ok":true,...}; exceptions become {"ok":false,"error":...}. A connection that sends
/// {"cmd":"subscribe"} additionally receives broadcast event lines on the same stream.</summary>
internal sealed class ControlServer : IDisposable
{
    private readonly string _pipeName;
    private readonly PipeSecurity _security;
    private readonly Func<JsonObject, JsonNode?> _dispatch;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private readonly List<Subscriber> _subscribers = new();
    private int _disposed;

    private sealed class Subscriber
    {
        public required NamedPipeServerStream Pipe;
        public required StreamWriter Writer;
    }

    public ControlServer(string pipeName, Func<JsonObject, JsonNode?> dispatch)
    {
        _pipeName = pipeName;
        _dispatch = dispatch;
        _security = new PipeSecurity();
        try
        {
            using var me = WindowsIdentity.GetCurrent();
            if (me.User != null)
                _security.AddAccessRule(new PipeAccessRule(me.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        }
        catch { }
        _security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        _security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
    }

    public bool HasSubscribers
    {
        get { lock (_gate) return _subscribers.Count > 0; }
    }

    public void Start() => _ = Task.Run(AcceptLoopAsync);

    public void Broadcast(JsonObject evt)
    {
        string line = evt.ToJsonString();
        var dead = new List<Subscriber>();
        lock (_gate)
        {
            foreach (var s in _subscribers)
            {
                try { WriteRaw(s.Writer, line); }
                catch { dead.Add(s); }
            }
            foreach (var d in dead) _subscribers.Remove(d);
        }
        foreach (var d in dead) { try { d.Pipe.Dispose(); } catch { } }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                // Explicit 64 KB buffers: with 0-byte out buffers a write blocks until the client
                // has a read pending, which deadlocks broadcast events (client reads between events).
                pipe = NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 65536, 65536, _security);
                await pipe.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { pipe?.Dispose(); return; }
            catch (ObjectDisposedException) { pipe?.Dispose(); return; }
            catch (Exception ex)
            {
                pipe?.Dispose();
                Log.Ex("ControlPipe.Accept", ex);
                try { await Task.Delay(250, _cts.Token).ConfigureAwait(false); } catch { return; }
                continue;
            }
            _ = Task.Run(() => HandleConnectionAsync(pipe));
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe)
    {
        bool subscribed = false;
        try
        {
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 8192, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 8192, leaveOpen: true)
            { AutoFlush = true, NewLine = "\n" };

            while (!_cts.IsCancellationRequested && pipe.IsConnected)
            {
                string? line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                JsonObject? req = null;
                try { req = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { }
                if (req == null)
                {
                    Write(writer, new JsonObject { ["ok"] = false, ["error"] = "invalid JSON" });
                    continue;
                }

                JsonNode? id = null;
                if (req.TryGetPropertyValue("id", out var idNode)) id = idNode?.DeepClone();
                string cmd = "";
                try { cmd = req["cmd"]?.GetValue<string>() ?? ""; } catch { }

                if (cmd == "subscribe")
                {
                    var ok = new JsonObject { ["ok"] = true };
                    if (id != null) ok["id"] = id;
                    Write(writer, ok);
                    lock (_gate) _subscribers.Add(new Subscriber { Pipe = pipe, Writer = writer });
                    subscribed = true;
                    continue;
                }

                JsonObject reply;
                try
                {
                    JsonNode? result = _dispatch(req);
                    reply = new JsonObject { ["ok"] = true };
                    if (id != null) reply["id"] = id;
                    if (result is JsonObject ro)
                    {
                        // Move fields (detach first: a JsonNode cannot have two parents).
                        foreach (var kv in ro.ToList())
                        {
                            ro.Remove(kv.Key);
                            reply[kv.Key] = kv.Value;
                        }
                    }
                    else if (result != null)
                    {
                        reply["result"] = result;
                    }
                }
                catch (Exception ex)
                {
                    reply = new JsonObject { ["ok"] = false, ["error"] = ex.Message };
                    if (id != null) reply["id"] = id;
                }
                Write(writer, reply);
            }
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { Log.Ex("ControlPipe.Connection", ex); }
        finally
        {
            if (subscribed)
                lock (_gate) _subscribers.RemoveAll(s => ReferenceEquals(s.Pipe, pipe));
            try { pipe.Dispose(); } catch { }
        }
    }

    private static void Write(StreamWriter writer, JsonObject obj)
    {
        string line = obj.ToJsonString();
        lock (writer)
        {
            writer.WriteLine(line);
            writer.Flush();
        }
    }

    private static void WriteRaw(StreamWriter writer, string line)
    {
        lock (writer)
        {
            writer.WriteLine(line);
            writer.Flush();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _cts.Cancel(); } catch { }
        lock (_gate)
        {
            foreach (var s in _subscribers) { try { s.Pipe.Dispose(); } catch { } }
            _subscribers.Clear();
        }
        try { _cts.Dispose(); } catch { }
    }
}
