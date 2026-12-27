using System.IO.Pipes;
using System.Text;

namespace LaptopedWM.Core;

/// <summary>One-shot client for the control pipe: used by the CLI switches
/// (`LaptopedWM.exe --toggle-overview`, `--status`, ...) and tests.</summary>
internal static class ControlClient
{
    /// <summary>Sends one NDJSON command to the running instance and returns its first reply
    /// line, or null when the pipe cannot be reached / no reply arrives in time.</summary>
    public static string? Send(string commandJson, string pipeName = ControlPipe.PipeName, int timeoutMs = 3000)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(timeoutMs);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true)
            { AutoFlush = true, NewLine = "\n" };
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            writer.WriteLine(commandJson);
            Task<string?> read = reader.ReadLineAsync();
            return read.Wait(timeoutMs) ? read.Result : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
