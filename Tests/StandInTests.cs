using System.Numerics;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class StandInTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "LaptopedWM-standintests-" + Guid.NewGuid().ToString("N"));

    public StandInTests()
    {
        Directory.CreateDirectory(_dir);
        // Corrupt-file tests exercise Log.Ex; redirect it so real AppData is never touched.
        Log.ConfigureForTests(Path.Combine(_dir, "test.log"));
    }

    public void Dispose()
    {
        Log.ResetForTests();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string PathOf(string name) => Path.Combine(_dir, name);

    [Fact]
    public void StandIn_DefaultsAndHelpers()
    {
        var s = new StandIn { X = 10f, Y = 20f, W = 300f, H = 200f };

        Assert.False(string.IsNullOrEmpty(s.Id));
        Assert.Equal(32, s.Id.Length);
        Assert.Equal("", s.AppKey);
        Assert.Equal("", s.Title);
        Assert.Equal("", s.ExePath);
        Assert.Equal("", s.DesktopId);
        Assert.Equal(new Vector2(10f, 20f), s.Pos);
        Assert.Equal(new Vector2(300f, 200f), s.SizeV);
        Assert.False(s.Launching);
        Assert.True(s.CreatedUnix > 0);
    }

    [Fact]
    public void StandIn_Contains_MatchesInclusiveBounds()
    {
        var s = new StandIn { X = 100f, Y = 50f, W = 200f, H = 150f };

        Assert.True(s.Contains(new Vector2(100f, 50f)));
        Assert.True(s.Contains(new Vector2(300f, 200f)));
        Assert.True(s.Contains(new Vector2(200f, 120f)));
        Assert.False(s.Contains(new Vector2(99.9f, 100f)));
        Assert.False(s.Contains(new Vector2(200f, 200.1f)));
    }

    [Fact]
    public void Store_SaveThenLoad_PreservesAllPersistedFields()
    {
        string file = PathOf("standins.json");
        var a = new StandIn
        {
            Id = "abc123",
            AppKey = "brave|Chrome_WidgetWin_1",
            Title = "Some app — ünïcode",
            ExePath = @"C:\Program Files\App\app.exe",
            DesktopId = "941ef2f2-720c-40fa-951d-e54a13fb69c7",
            X = -12.5f,
            Y = 33.25f,
            W = 420.5f,
            H = 260.75f,
            CreatedUnix = 1_700_000_000,
        };
        var b = new StandIn { Id = "def456", AppKey = "other", Title = "Second", ExePath = @"C:\x.exe", W = 200f, H = 150f };

        StandInStore.Save(new List<StandIn> { a, b }, file);
        List<StandIn> loaded = StandInStore.Load(file);

        Assert.True(File.Exists(file));
        Assert.Equal(2, loaded.Count);
        StandIn la = loaded[0];
        Assert.Equal("abc123", la.Id);
        Assert.Equal("brave|Chrome_WidgetWin_1", la.AppKey);
        Assert.Equal("Some app — ünïcode", la.Title);
        Assert.Equal(@"C:\Program Files\App\app.exe", la.ExePath);
        Assert.Equal("941ef2f2-720c-40fa-951d-e54a13fb69c7", la.DesktopId);
        Assert.Equal(-12.5f, la.X);
        Assert.Equal(33.25f, la.Y);
        Assert.Equal(420.5f, la.W);
        Assert.Equal(260.75f, la.H);
        Assert.Equal(1_700_000_000, la.CreatedUnix);
        Assert.Equal(new Vector2(-12.5f, 33.25f), la.Pos);
        Assert.Equal(new Vector2(420.5f, 260.75f), la.SizeV);
        Assert.Equal("def456", loaded[1].Id);
        Assert.Equal("Second", loaded[1].Title);
    }

    [Fact]
    public void Store_LaunchingIsJsonIgnoredAndLoadsFalse()
    {
        string file = PathOf("launching.json");
        var s = new StandIn { Id = "x", W = 300f, H = 200f, Launching = true };

        StandInStore.Save(new List<StandIn> { s }, file);
        string json = File.ReadAllText(file);
        List<StandIn> loaded = StandInStore.Load(file);

        Assert.DoesNotContain("Launching", json);
        Assert.False(loaded.Single().Launching);
    }

    [Fact]
    public void Store_LoadClampsSmallSizesToMinimum()
    {
        string file = PathOf("small.json");
        StandInStore.Save(new List<StandIn>
        {
            new StandIn { Id = "tiny", W = 10f, H = 5f },
            new StandIn { Id = "zero", W = 0f, H = 0f },
            new StandIn { Id = "big", W = 999f, H = 888f },
        }, file);

        List<StandIn> loaded = StandInStore.Load(file);

        Assert.Equal(StandIn.MinWidth, loaded[0].W);
        Assert.Equal(StandIn.MinHeight, loaded[0].H);
        Assert.Equal(StandIn.MinWidth, loaded[1].W);
        Assert.Equal(StandIn.MinHeight, loaded[1].H);
        Assert.Equal(999f, loaded[2].W);
        Assert.Equal(888f, loaded[2].H);
        Assert.Equal(120f, StandIn.MinWidth);
        Assert.Equal(100f, StandIn.MinHeight);
    }

    [Fact]
    public void Store_LoadMissingFile_ReturnsEmpty()
    {
        List<StandIn> loaded = StandInStore.Load(PathOf("missing.json"));

        Assert.NotNull(loaded);
        Assert.Empty(loaded);
    }

    [Fact]
    public void Store_LoadFallsBackToBackupWhenLiveFileIsMissing()
    {
        string file = PathOf("recover.json");
        StandInStore.Save(new List<StandIn> { new() { Id = "old", Title = "Old" } }, file);
        StandInStore.Save(new List<StandIn> { new() { Id = "new", Title = "New" } }, file);
        File.Delete(file);

        List<StandIn> loaded = StandInStore.Load(file);

        StandIn s = Assert.Single(loaded);
        Assert.Equal("old", s.Id);
        Assert.Equal("Old", s.Title);
    }

    [Fact]
    public void Store_LoadCorruptOrNonListJson_ReturnsEmpty()
    {
        string corrupt = PathOf("corrupt.json");
        File.WriteAllText(corrupt, "{ not valid json");
        string nullJson = PathOf("null.json");
        File.WriteAllText(nullJson, "null");
        string objectJson = PathOf("object.json");
        File.WriteAllText(objectJson, "{\"Id\":\"x\"}");

        Assert.Empty(StandInStore.Load(corrupt));
        Assert.Empty(StandInStore.Load(nullJson));
        Assert.Empty(StandInStore.Load(objectJson));
    }

    [Fact]
    public void Store_LoadDropsNullEntriesRepairsMissingFields()
    {
        string file = PathOf("partial.json");
        File.WriteAllText(file, """
            [
              null,
              { "Title": null, "AppKey": null, "ExePath": null, "DesktopId": null, "Id": "", "W": 50, "H": 40 }
            ]
            """);

        List<StandIn> loaded = StandInStore.Load(file);

        StandIn s = Assert.Single(loaded);
        Assert.Equal("", s.AppKey);
        Assert.Equal("", s.Title);
        Assert.Equal("", s.ExePath);
        Assert.Equal("", s.DesktopId);
        Assert.False(string.IsNullOrEmpty(s.Id));
        Assert.Equal(StandIn.MinWidth, s.W);
        Assert.Equal(StandIn.MinHeight, s.H);
    }

    [Fact]
    public void Store_SaveCreatesMissingNestedDirectory()
    {
        string file = Path.Combine(_dir, "nested", "deeper", "standins.json");

        StandInStore.Save(new List<StandIn>(), file);

        Assert.True(File.Exists(file));
        Assert.Empty(StandInStore.Load(file));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp"));
    }

    [Fact]
    public void Store_DefaultPaths_StayUnderAppData()
    {
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        string? dir = typeof(StandInStore).GetField("Dir", flags)?.GetValue(null) as string;
        string? file = typeof(StandInStore).GetField("FilePath", flags)?.GetValue(null) as string;
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        Assert.Equal(Path.Combine(appData, "LaptopedWM"), dir);
        Assert.Equal(Path.Combine(appData, "LaptopedWM", "standins.json"), file);
    }
}
