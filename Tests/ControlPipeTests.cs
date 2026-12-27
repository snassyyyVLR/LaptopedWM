using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class ControlPipeTests
{
    private static string UniquePipe() => "LaptopedWM.test-" + Guid.NewGuid().ToString("N");

    [Fact]
    public void RoundTrip_EchoesIdAndMergesDispatcherFields()
    {
        string name = UniquePipe();
        using var server = new ControlServer(name, req =>
        {
            string cmd = req["cmd"]?.GetValue<string>() ?? "";
            if (cmd == "ping") return new JsonObject { ["pong"] = true };
            throw new InvalidOperationException("boom");
        });
        server.Start();

        string? reply = ControlClient.Send("{\"cmd\":\"ping\",\"id\":7}", name, 3000);
        Assert.NotNull(reply);
        using (var doc = JsonDocument.Parse(reply!))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(7, doc.RootElement.GetProperty("id").GetInt32());
            Assert.True(doc.RootElement.GetProperty("pong").GetBoolean());
        }

        string? err = ControlClient.Send("{\"cmd\":\"nope\",\"id\":\"x\"}", name, 3000);
        Assert.NotNull(err);
        using (var doc2 = JsonDocument.Parse(err!))
        {
            Assert.False(doc2.RootElement.GetProperty("ok").GetBoolean());
            Assert.Contains("boom", doc2.RootElement.GetProperty("error").GetString());
            Assert.Equal("x", doc2.RootElement.GetProperty("id").GetString());
        }
    }

    [Fact]
    public void InvalidJson_GetsErrorReply()
    {
        string name = UniquePipe();
        using var server = new ControlServer(name, _ => null);
        server.Start();
        string? reply = ControlClient.Send("not json", name, 3000);
        Assert.NotNull(reply);
        Assert.Contains("\"ok\":false", reply!);
    }

    [Fact]
    public async Task Subscribe_ReceivesBroadcastEvents()
    {
        string name = UniquePipe();
        using var server = new ControlServer(name, _ => null);
        server.Start();

        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.Connect(3000);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true)
        { AutoFlush = true, NewLine = "\n" };
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);

        writer.WriteLine("{\"cmd\":\"subscribe\",\"id\":1}");
        string? ok = await Wait(reader.ReadLineAsync());
        Assert.NotNull(ok);
        using (var okDoc = JsonDocument.Parse(ok!))
        {
            Assert.True(okDoc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(1, okDoc.RootElement.GetProperty("id").GetInt32());
        }

        for (int i = 0; i < 100 && !server.HasSubscribers; i++) await Task.Delay(20);
        Assert.True(server.HasSubscribers);

        server.Broadcast(new JsonObject { ["event"] = "overview.opened", ["monitor"] = "\\\\.\\DISPLAY1" });
        string? evt = await Wait(reader.ReadLineAsync());
        Assert.NotNull(evt);
        using var doc = JsonDocument.Parse(evt!);
        Assert.Equal("overview.opened", doc.RootElement.GetProperty("event").GetString());
    }

    private static async Task<T?> Wait<T>(Task<T?> task)
    {
        var done = await Task.WhenAny(task, Task.Delay(5000));
        if (done != task) throw new TimeoutException("pipe read timed out");
        return await task;
    }

    [Theory]
    [InlineData("\\\\.\\DISPLAY1", "DISPLAY1")]
    [InlineData("display2", "DISPLAY2")]
    [InlineData("  \\\\.\\DISPLAY3 ", "DISPLAY3")]
    [InlineData("", "")]
    public void NormalizeMonitorName_CanonicalizesDeviceNames(string input, string expected)
    {
        Assert.Equal(expected, ControlPipe.NormalizeMonitorName(input));
    }
}
