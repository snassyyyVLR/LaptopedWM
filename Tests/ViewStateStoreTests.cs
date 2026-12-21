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
            data.Focus["1"] = "code|Chrome_WidgetWin_1";
            data.FocusExe["1"] = @"C:\Apps\Code.exe";
            data.FocusTitle["1"] = "Project - Code";
            data.FocusDesktop["1"] = "941ef2f2-720c-40fa-951d-e54a13fb69c7";
            data.FocusShelf["1"] = true;
            data.BookmarkOffset["1"] = new Vector2(40f, -25f);

            ViewStateStore.Save(data, file);
            ViewStateData loaded = ViewStateStore.Load(file);

            Assert.Equal(2, loaded.Bookmarks.Count);
            Assert.Equal(new Vector2(123.5f, -45.25f), loaded.Bookmarks["1"]);
            Assert.Equal(new Vector2(-900f, 600f), loaded.Bookmarks["4"]);
            Assert.Equal("code|Chrome_WidgetWin_1", loaded.Focus["1"]);
            Assert.Equal(@"C:\Apps\Code.exe", loaded.FocusExe["1"]);
            Assert.Equal("Project - Code", loaded.FocusTitle["1"]);
            Assert.Equal("941ef2f2-720c-40fa-951d-e54a13fb69c7", loaded.FocusDesktop["1"]);
            Assert.True(loaded.FocusShelf["1"]);
            Assert.Equal(new Vector2(40f, -25f), loaded.BookmarkOffset["1"]);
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
