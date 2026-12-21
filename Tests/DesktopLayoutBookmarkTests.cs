using System.Numerics;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class DesktopLayoutBookmarkTests
{
    private static readonly Guid DesktopA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid DesktopB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static WindowItem Item(string appKey, Guid? desktop, string title, IntPtr hwnd)
    {
        return new WindowItem
        {
            Hwnd = hwnd,
            Title = title,
            AppKey = appKey,
            WorldPos = Vector2.Zero,
            WorldSize = new Vector2(800, 600),
            DesktopId = desktop,
            IsOtherDesktop = desktop.HasValue && desktop != DesktopA,
        };
    }

    [Fact]
    public void SameAppOnDifferentDesktopsHasIndependentLayoutKeysAndPositions()
    {
        var a = Item("brave|Chrome_WidgetWin_1", DesktopA, "Brave A", new IntPtr(1));
        var b = Item("brave|Chrome_WidgetWin_1", DesktopB, "Brave B", new IntPtr(2));
        Assert.NotEqual(a.LayoutKey, b.LayoutKey);

        var saved = new Dictionary<string, Vector2>
        {
            [a.LayoutKey] = new Vector2(10, 20),
            [b.LayoutKey] = new Vector2(1500, 900),
        };
        var items = new List<WindowItem> { a, b };

        LayoutManager.Arrange(items, saved);

        Assert.Equal(new Vector2(10, 20), a.WorldPos);
        Assert.Equal(new Vector2(1500, 900), b.WorldPos);
        Assert.Equal(new Vector2(10, 20), saved[a.LayoutKey]);
        Assert.Equal(new Vector2(1500, 900), saved[b.LayoutKey]);
    }

    [Fact]
    public void BookmarkResolverSelectsTheMatchingDesktopPreview()
    {
        var current = Item("brave|Chrome_WidgetWin_1", DesktopA, "Brave A", new IntPtr(1));
        var shelf = Item("brave|Chrome_WidgetWin_1", DesktopB, "Brave B", new IntPtr(2));
        shelf.IsOtherDesktop = true;
        var items = new List<WindowItem> { current, shelf };

        Assert.Equal(1, BookmarkResolver.FindItem(items, DesktopB, "brave|Chrome_WidgetWin_1", "Brave B"));
        Assert.Equal(0, BookmarkResolver.FindItem(items, DesktopA, "brave|Chrome_WidgetWin_1", "Brave A"));
        Assert.Equal(1, BookmarkResolver.FindItem(items, DesktopB, "changed-app-key", "Brave B"));
        // A known desktop must not silently fall back to the same app on another desktop.
        Assert.Equal(-1, BookmarkResolver.FindItem(items, Guid.Parse("33333333-3333-3333-3333-333333333333"),
            "brave|Chrome_WidgetWin_1", "Brave B"));
    }

    [Fact]
    public void BookmarkDestinationFollowsMovedTileViaRelativeOffset()
    {
        var target = Item("brave|Chrome_WidgetWin_1", DesktopA, "Brave A", new IntPtr(1));
        target.WorldPos = new Vector2(100, 200); // center (500, 500)
        var offset = new Vector2(50, -30);
        Vector2 first = BookmarkResolver.ResolveDestination(target, false, true, offset);
        Assert.Equal(new Vector2(550, 470), first);

        target.WorldPos = new Vector2(1000, 800); // center (1400, 1100)
        Vector2 afterMove = BookmarkResolver.ResolveDestination(target, false, true, offset);
        Assert.Equal(new Vector2(1450, 1070), afterMove);
    }

    [Fact]
    public void BookmarkDestinationUsesTileCenterWithoutOffsetOrForShelfPreview()
    {
        var target = Item("brave|Chrome_WidgetWin_1", DesktopA, "Brave A", new IntPtr(1));
        target.WorldPos = new Vector2(1000, 800);
        Assert.Equal(new Vector2(1400, 1100),
            BookmarkResolver.ResolveDestination(target, false, false, new Vector2(50, -30)));

        var shelf = Item("brave|Chrome_WidgetWin_1", DesktopB, "Brave B", new IntPtr(2));
        shelf.IsOtherDesktop = true;
        Assert.Equal(shelf.WorldCenter,
            BookmarkResolver.ResolveDestination(shelf, false, true, new Vector2(50, -30)));
        Assert.Equal(target.WorldCenter,
            BookmarkResolver.ResolveDestination(target, true, true, new Vector2(50, -30)));
    }

    [Fact]
    public void BookmarkResolverFallsBackToAppKeyWhenDesktopIsUnknown()
    {
        var current = Item("brave|Chrome_WidgetWin_1", DesktopA, "Brave A", new IntPtr(1));
        var shelf = Item("brave|Chrome_WidgetWin_1", DesktopB, "Brave B", new IntPtr(2));
        shelf.IsOtherDesktop = true;
        var items = new List<WindowItem> { current, shelf };

        Assert.Equal(0, BookmarkResolver.FindItem(items, null, "brave|Chrome_WidgetWin_1", "Brave B"));
        Assert.Equal("22222222-2222-2222-2222-222222222222",
            BookmarkResolver.ParseDesktop("22222222-2222-2222-2222-222222222222")?.ToString());
        Assert.Null(BookmarkResolver.ParseDesktop(""));
    }
}
