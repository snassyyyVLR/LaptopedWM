using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class LogTests : IDisposable
{
    private readonly string _dir;

    public LogTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "LaptopedWM-logtests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        Log.ResetForTests();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static Exception CaptureException(Action action)
    {
        try { action(); }
        catch (Exception ex) { return ex; }
        throw new InvalidOperationException("Expected action to throw.");
    }

    private static void ThrowFromHelper() => throw new InvalidOperationException("boom");

    [Fact]
    public void FormatLine_IncludesTimestampAndMessage()
    {
        string line = Log.FormatLine("hello world", new DateTime(2026, 12, 23, 12, 34, 56, 789));
        Assert.Equal($"12:34:56.789  hello world{Environment.NewLine}", line);
    }

    [Fact]
    public void FormatException_IncludesTypeMessageAndStack()
    {
        Exception ex = CaptureException(ThrowFromHelper);
        string text = Log.FormatException("UnitTest.Where", ex);

        Assert.StartsWith("EX UnitTest.Where: System.InvalidOperationException: boom", text);
        Assert.Contains("ThrowFromHelper", text);
        Assert.Contains("   at ", text);
    }

    [Fact]
    public void FormatException_TrimsExtremelyLongTextToCap()
    {
        var ex = new Exception(new string('x', 100_000));

        string text = Log.FormatException("Long", ex, maxChars: 200);
        Assert.StartsWith("EX Long: System.Exception:", text);
        Assert.Contains("truncated", text);
        Assert.True(text.Length <= 200 + Environment.NewLine.Length + 20, $"length {text.Length}");

        string defaultText = Log.FormatException("LongDefault", ex);
        Assert.True(defaultText.Length <= Log.MaxExceptionChars + Environment.NewLine.Length + 20,
            $"length {defaultText.Length}");
    }

    [Fact]
    public void Write_RotatesAtSizeCap_AndKeepsBackups()
    {
        string logPath = Path.Combine(_dir, "nested", "LaptopedWM.log");
        Log.ConfigureForTests(logPath, maxBytes: 200, maxBackups: 2);

        for (int i = 0; i < 40; i++)
            Log.Write($"entry-{i:D3}-" + new string('x', 30));

        Assert.True(File.Exists(logPath));
        Assert.True(new FileInfo(logPath).Length < 200 + 128, $"length {new FileInfo(logPath).Length}");
        Assert.True(File.Exists(logPath + ".1"));
        Assert.True(File.Exists(logPath + ".2"));
        Assert.False(File.Exists(logPath + ".3"));

        string latest = File.ReadAllText(logPath);
        Assert.Contains("entry-039", latest);
        Assert.DoesNotContain("entry-000", latest);
        Assert.NotEmpty(File.ReadAllText(logPath + ".2"));
    }

    [Fact]
    public void Write_RotationShiftsBackupsInOrder_DroppingOldest()
    {
        string logPath = Path.Combine(_dir, "order.log");
        // maxBytes: 1 rotates on every write once the file exists.
        Log.ConfigureForTests(logPath, maxBytes: 1, maxBackups: 2);

        Log.Write("alpha");
        Log.Write("beta");
        Log.Write("gamma");
        Log.Write("delta");

        Assert.Contains("delta", File.ReadAllText(logPath));
        Assert.Contains("gamma", File.ReadAllText(logPath + ".1"));
        Assert.Contains("beta", File.ReadAllText(logPath + ".2"));
        Assert.False(File.Exists(logPath + ".3"));
        Assert.DoesNotContain("alpha", File.ReadAllText(logPath + ".2"));
    }

    [Fact]
    public void Ex_WritesTypeMessageAndStackToInjectedPath()
    {
        string logPath = Path.Combine(_dir, "ex.log");
        Log.ConfigureForTests(logPath);

        Exception ex = CaptureException(ThrowFromHelper);
        Log.Ex("LogTests.Ex", ex);

        string text = File.ReadAllText(logPath);
        Assert.Contains("EX LogTests.Ex: System.InvalidOperationException: boom", text);
        Assert.Contains("ThrowFromHelper", text);
        Assert.Contains("   at ", text);
    }

    [Fact]
    public void ConfigureForTests_DoesNotTouchDefaultAppDataPath()
    {
        string logPath = Path.Combine(_dir, "injected.log");
        Log.ConfigureForTests(logPath);
        Log.Write("only-in-temp");

        Assert.True(File.Exists(logPath));
        Assert.Contains("only-in-temp", File.ReadAllText(logPath));
        Assert.NotEqual(Log.DefaultLogPath, logPath);
    }
}

public class ProcessNameNormalizationTests
{
    [Theory]
    [InlineData(@"C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe", "brave")]
    [InlineData(@"C:\\Windows\\System32\\notepad.EXE", "notepad")]
    [InlineData("C:/Apps/Code/Code.exe", "Code")]
    [InlineData("brave.exe", "brave")]
    [InlineData("brave", "brave")]
    [InlineData("  brave.exe  ", "brave")]
    [InlineData(@"C:\Apps\my.app.exe", "my.app")]
    public void NormalizeProcessName_StripsDirectoryAndExe(string input, string expected)
    {
        Assert.Equal(expected, WindowScanner.NormalizeProcessName(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"C:\Apps\")]
    [InlineData(".exe")]
    public void NormalizeProcessName_EmptyOrInvalid_ReturnsQuestionMark(string? input)
    {
        Assert.Equal("?", WindowScanner.NormalizeProcessName(input));
    }
}
