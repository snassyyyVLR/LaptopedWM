using System.Numerics;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class ViewStateStoreTests
{
    [Fact]
    public void BookmarksRoundTripWithVectorFields()
    {
        string file = Path.Combine(Path.GetTempPath(), $"LaptopedWM-viewstate-{Guid.NewGuid():N}.json");
        try
        {
            var data = new ViewStateData();
            data.Bookmarks["1"] = new Vector2(123.5f, -45.25f);
            data.Bookmarks["4"] = new Vector2(-900f, 600f);

            ViewStateStore.Save(data, file);
            ViewStateData loaded = ViewStateStore.Load(file);

            Assert.Equal(2, loaded.Bookmarks.Count);
            Assert.Equal(new Vector2(123.5f, -45.25f), loaded.Bookmarks["1"]);
            Assert.Equal(new Vector2(-900f, 600f), loaded.Bookmarks["4"]);
            Assert.Contains("\"X\"", File.ReadAllText(file));
        }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
        }
    }

    [Fact]
    public void MissingOrCorruptFileFallsBackToEmpty()
    {
        string file = Path.Combine(Path.GetTempPath(), $"LaptopedWM-viewstate-{Guid.NewGuid():N}.json");
        Assert.Empty(ViewStateStore.Load(file).Bookmarks);

        File.WriteAllText(file, "{not json");
        try
        {
            ViewStateData loaded = ViewStateStore.Load(file);
            Assert.NotNull(loaded.Bookmarks);
            Assert.Empty(loaded.Bookmarks);
        }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
        }
    }
}
