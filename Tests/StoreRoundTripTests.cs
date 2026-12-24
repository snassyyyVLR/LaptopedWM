using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class StoreRoundTripTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "LaptopedWM-storetests-" + Guid.NewGuid().ToString("N"));

    public StoreRoundTripTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string PathOf(string name) => Path.Combine(_dir, name);

    // ---------- ViewStateStore (path-injectable) ----------

    [Fact]
    public void ViewStateStore_LoadMissingFile_HasAllOptionalDictionariesNonNull()
    {
        ViewStateData loaded = ViewStateStore.Load(PathOf("missing.json"));

        AssertAllDictionariesPresent(loaded);
    }

    [Fact]
    public void ViewStateStore_LoadEmptyJsonObject_HasAllOptionalDictionariesNonNull()
    {
        string file = PathOf("empty.json");
        File.WriteAllText(file, "{}");

        ViewStateData loaded = ViewStateStore.Load(file);

        AssertAllDictionariesPresent(loaded);
    }

    [Fact]
    public void ViewStateStore_LoadExplicitNullDictionaries_CoercesThemToEmptyNonNull()
    {
        string file = PathOf("nulls.json");
        File.WriteAllText(file, """
            {
              "Bookmarks": null,
              "Focus": null,
              "FocusExe": null,
              "FocusTitle": null,
              "FocusDesktop": null,
              "FocusShelf": null,
              "BookmarkOffset": null
            }
            """);

        ViewStateData loaded = ViewStateStore.Load(file);

        AssertAllDictionariesPresent(loaded);
    }

    [Fact]
    public void ViewStateStore_SaveCreatesMissingNestedDirectoryAndEmptyDataRoundTrips()
    {
        string file = Path.Combine(_dir, "nested", "deeper", "viewstate.json");

        ViewStateStore.Save(new ViewStateData(), file);
        Assert.True(File.Exists(file));

        ViewStateData loaded = ViewStateStore.Load(file);
        AssertAllDictionariesPresent(loaded);
    }

    [Fact]
    public void ViewStateStore_SaveAndLoad_PreservesValuesAcrossAllDictionaries()
    {
        string file = Path.Combine(_dir, "roundtrip.json");
        var data = new ViewStateData();
        data.Bookmarks["2"] = new Vector2(-0f, 1e-6f);
        data.Focus["2"] = "app|Class";
        data.FocusExe["2"] = @"C:\Program Files\App\app.exe";
        data.FocusTitle["2"] = "Title — ünïcode";
        data.FocusDesktop["2"] = "941ef2f2-720c-40fa-951d-e54a13fb69c7";
        data.FocusShelf["2"] = false;
        data.BookmarkOffset["2"] = new Vector2(-12.75f, 33.5f);

        ViewStateStore.Save(data, file);
        ViewStateData loaded = ViewStateStore.Load(file);

        Assert.Equal(new Vector2(-0f, 1e-6f), loaded.Bookmarks["2"]);
        Assert.Equal("app|Class", loaded.Focus["2"]);
        Assert.Equal(@"C:\Program Files\App\app.exe", loaded.FocusExe["2"]);
        Assert.Equal("Title — ünïcode", loaded.FocusTitle["2"]);
        Assert.Equal("941ef2f2-720c-40fa-951d-e54a13fb69c7", loaded.FocusDesktop["2"]);
        Assert.False(loaded.FocusShelf["2"]);
        Assert.Equal(new Vector2(-12.75f, 33.5f), loaded.BookmarkOffset["2"]);
    }

    [Fact]
    public void ViewStateStore_LoadFallsBackToBackupWhenLiveFileIsMissing()
    {
        string file = PathOf("recover.json");
        var first = new ViewStateData();
        first.Focus["1"] = "first";
        var second = new ViewStateData();
        second.Focus["1"] = "second";

        ViewStateStore.Save(first, file);
        ViewStateStore.Save(second, file);
        File.Delete(file);

        ViewStateData loaded = ViewStateStore.Load(file);

        Assert.Equal("first", loaded.Focus["1"]);
    }

    private static void AssertAllDictionariesPresent(ViewStateData data)
    {
        Assert.NotNull(data.Bookmarks);
        Assert.NotNull(data.Focus);
        Assert.NotNull(data.FocusExe);
        Assert.NotNull(data.FocusTitle);
        Assert.NotNull(data.FocusDesktop);
        Assert.NotNull(data.FocusShelf);
        Assert.NotNull(data.BookmarkOffset);
        Assert.Empty(data.Bookmarks);
        Assert.Empty(data.Focus);
        Assert.Empty(data.FocusExe);
        Assert.Empty(data.FocusTitle);
        Assert.Empty(data.FocusDesktop);
        Assert.Empty(data.FocusShelf);
        Assert.Empty(data.BookmarkOffset);
    }

    // ---------- AtomicFile (temp paths) ----------

    [Fact]
    public void AtomicFile_WriteAllTextCreatesMissingNestedDirectories()
    {
        string path = Path.Combine(_dir, "a", "b", "c", "state.json");

        AtomicFile.WriteAllText(path, "content");

        Assert.Equal("content", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    [Fact]
    public void AtomicFile_WriteAllTextUsesSuppliedEncodingBytes()
    {
        string path = PathOf("utf16.txt");
        const string text = "héllo wörld";

        AtomicFile.WriteAllText(path, text, Encoding.Unicode);

        Assert.Equal(Encoding.Unicode.GetBytes(text), File.ReadAllBytes(path));
    }

    [Fact]
    public void AtomicFile_ConcurrentWritersLeaveOneCompletePayloadAndNoTempFiles()
    {
        string path = PathOf("concurrent.bin");
        byte[][] payloads = Enumerable.Range(0, 6)
            .Select(i => Enumerable.Repeat((byte)(i + 1), 4096).ToArray())
            .ToArray();

        Parallel.For(0, 48, i =>
        {
            byte[] payload = payloads[i % payloads.Length];
            AtomicFile.WriteAllBytes(path, payload);
        });

        byte[] final = File.ReadAllBytes(path);
        Assert.Contains(payloads, p => p.SequenceEqual(final));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));

        string bak = path + ".bak";
        if (File.Exists(bak))
        {
            byte[] backup = File.ReadAllBytes(bak);
            Assert.Contains(payloads, p => p.SequenceEqual(backup));
        }
    }

    // ---------- SnapStore pure file-name helpers (private static) ----------

    private static readonly MethodInfo FileNameForMethod =
        typeof(SnapStore).GetMethod("FileNameFor", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("SnapStore.FileNameFor not found");

    private static readonly MethodInfo LegacyNameForMethod =
        typeof(SnapStore).GetMethod("LegacyNameFor", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("SnapStore.LegacyNameFor not found");

    private static string FileNameFor(string appKey) => (string)FileNameForMethod.Invoke(null, new object[] { appKey })!;

    private static string LegacyNameFor(string appKey) => (string)LegacyNameForMethod.Invoke(null, new object[] { appKey })!;

    [Fact]
    public void SnapStore_FileNameFor_IsDeterministicSanitizedAndHashed()
    {
        string a = FileNameFor("brave|Chrome_WidgetWin_1");
        string b = FileNameFor("brave|Chrome_WidgetWin_1");

        Assert.Equal(a, b);
        Assert.StartsWith("brave_Chrome_WidgetWin_1_", a);
        Assert.EndsWith(".jpg", a);
        Assert.Matches(new Regex("^[A-Za-z0-9_]+_[0-9a-f]{12}\\.jpg$"), a);
    }

    [Fact]
    public void SnapStore_FileNameFor_KeysThatSanitizeIdenticallyGetDistinctFiles()
    {
        string[] keys = { "a|b", "a_b", "a/b", "a b", "a:b" };
        string[] names = keys.Select(FileNameFor).ToArray();

        Assert.Equal(keys.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (string name in names)
        {
            Assert.StartsWith("a_b_", name);
            Assert.EndsWith(".jpg", name);
        }
    }

    [Fact]
    public void SnapStore_FileNameFor_TruncatesLongStemButHashKeepsLongKeysDistinct()
    {
        string prefix = new string('a', 100);
        string name1 = FileNameFor(prefix + "1");
        string name2 = FileNameFor(prefix + "2");

        Assert.NotEqual(name1, name2);
        // 80-char stem + '_' + 12-char hash + ".jpg"
        Assert.Equal(80 + 1 + 12 + 4, name1.Length);
        Assert.StartsWith(new string('a', 80) + "_", name1);
        Assert.Matches("^[0-9a-f]{12}\\.jpg$", name1[81..]);
    }

    [Fact]
    public void SnapStore_FileNameFor_EmptyKeyStillProducesValidFileName()
    {
        string name = FileNameFor("");

        Assert.Matches(new Regex("^_[0-9a-f]{12}\\.jpg$"), name);
    }

    [Fact]
    public void SnapStore_LegacyNameFor_CollidesOnSanitizationAndTruncatesAt96()
    {
        Assert.Equal("a_b.jpg", LegacyNameFor("a|b"));
        Assert.Equal("a_b.jpg", LegacyNameFor("a_b"));
        // The collision the hashed name fixes.
        Assert.NotEqual(FileNameFor("a|b"), FileNameFor("a_b"));

        string longKey = new string('x', 120);
        Assert.Equal(96 + 4, LegacyNameFor(longKey).Length);
        Assert.Equal(new string('x', 96) + ".jpg", LegacyNameFor(longKey));
    }
}
