using System.Text;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class AtomicFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "LaptopedWM-atomic-tests-" + Guid.NewGuid().ToString("N"));

    public AtomicFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string PathOf(string name) => Path.Combine(_dir, name);

    [Fact]
    public void WriteAllTextCreatesTheFileWithoutTempLeftovers()
    {
        string path = PathOf("store.json");
        AtomicFile.WriteAllText(path, "{\"a\":1}");

        Assert.Equal("{\"a\":1}", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        Assert.False(File.Exists(path + ".bak"));
    }

    [Fact]
    public void OverwriteKeepsThePreviousContentsInTheBackupFile()
    {
        string path = PathOf("store.json");
        AtomicFile.WriteAllText(path, "first");
        AtomicFile.WriteAllText(path, "second");
        AtomicFile.WriteAllText(path, "third");

        Assert.Equal("third", File.ReadAllText(path));
        Assert.Equal("second", File.ReadAllText(path + ".bak"));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void FailedWriteLeavesTheLiveFileUntouchedAndRemovesTheTempFile()
    {
        string path = PathOf("store.json");
        AtomicFile.WriteAllText(path, "original");

        Assert.Throws<InvalidOperationException>(() =>
            AtomicFile.Write(path, stream =>
            {
                stream.WriteByte(1);
                throw new InvalidOperationException("boom");
            }));

        Assert.Equal("original", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void WriteAllBytesWritesExactlyTheGivenPayload()
    {
        string path = PathOf("snap.jpg");
        byte[] payload = { 0, 1, 2, 127, 128, 255 };
        AtomicFile.WriteAllBytes(path, payload);

        Assert.Equal(payload, File.ReadAllBytes(path));
    }

    [Fact]
    public void WriteAllTextUsesUtf8WithoutBomByDefault()
    {
        string path = PathOf("text.txt");
        AtomicFile.WriteAllText(path, "héllo");
        byte[] bytes = File.ReadAllBytes(path);

        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal("héllo", new UTF8Encoding(false).GetString(bytes));
    }

    [Fact]
    public void ReadAllTextOrBackup_PrefersTheLiveFileWhenPresent()
    {
        string path = PathOf("store.json");
        AtomicFile.WriteAllText(path, "first");
        AtomicFile.WriteAllText(path, "second");

        Assert.Equal("second", AtomicFile.ReadAllTextOrBackup(path));
    }

    [Fact]
    public void ReadAllTextOrBackup_FallsBackToTheBackupWhenTheLiveFileIsMissing()
    {
        string path = PathOf("store.json");
        AtomicFile.WriteAllText(path, "first");
        AtomicFile.WriteAllText(path, "second");
        File.Delete(path);

        Assert.False(File.Exists(path));
        Assert.Equal("first", AtomicFile.ReadAllTextOrBackup(path));
    }

    [Fact]
    public void ReadAllTextOrBackup_ReturnsNullWhenNeitherFileExists()
    {
        string path = PathOf("nothing.json");

        Assert.Null(AtomicFile.ReadAllTextOrBackup(path));
    }
}
