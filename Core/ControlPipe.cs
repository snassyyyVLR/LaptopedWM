using System.Text.Json.Nodes;

namespace LaptopedWM.Core;

/// <summary>Wire contract for the LaptopedWM control channel: a named pipe carrying newline-delimited
/// JSON. Shared by the running instance's server, the CLI (`LaptopedWM.exe --toggle-overview`) and
/// external shells such as LaptopedUI. Command/event names are part of the public contract; the
/// channel is optional — the app works fully standalone without any client.
/// Replies echo the request's optional "id": {"ok":true|false,"id":...,...}.</summary>
internal static class ControlPipe
{
    public const string PipeName = "LaptopedWM.control";
    public const string ProtocolVersion = "1";

    /// <summary>Canonical monitor key: accepts "\\.\DISPLAY1" or "DISPLAY1" (any case).</summary>
    public static string NormalizeMonitorName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        string s = name.Trim();
        if (s.StartsWith(@"\\.\", StringComparison.Ordinal)) s = s[4..];
        return s.ToUpperInvariant();
    }

    /// <summary>Builds an event object: {"event": name, ...fields}.</summary>
    public static JsonObject Event(string name, params (string Key, JsonNode? Value)[] fields)
    {
        var o = new JsonObject { ["event"] = name };
        foreach (var (k, v) in fields) o[k] = v;
        return o;
    }
}
