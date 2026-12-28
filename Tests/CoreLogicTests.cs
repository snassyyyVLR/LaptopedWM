using System.Numerics;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class CoreLogicTests
{
    private static WindowItem Item(int hwnd, string appKey, float x, float y, float w = 100f, float h = 100f,
        string? title = null)
    {
        return new WindowItem
        {
            Hwnd = new IntPtr(hwnd),
            Title = title ?? $"Window {hwnd}",
            AppKey = appKey,
            WorldPos = new Vector2(x, y),
            WorldSize = new Vector2(w, h),
        };
    }

    // ---------- Snapping.GetCluster ----------

    [Fact]
    public void GetCluster_EmptyAll_ContainsOnlyStart()
    {
        var start = Item(1, "app", 0, 0);
        HashSet<WindowItem> cluster = Snapping.GetCluster(start, Array.Empty<WindowItem>());

        Assert.Single(cluster);
        Assert.Contains(start, cluster);
    }

    [Fact]
    public void GetCluster_IsolatedItem_DoesNotPullInDistantWindows()
    {
        var start = Item(1, "app", 0, 0);
        var far = Item(2, "app", 1000, 1000);
        var all = new[] { start, far };

        HashSet<WindowItem> cluster = Snapping.GetCluster(start, all);

        Assert.Single(cluster);
        Assert.Contains(start, cluster);
        Assert.DoesNotContain(far, cluster);
    }

    [Fact]
    public void GetCluster_TransitiveChain_IncludesIndirectNeighboursOnly()
    {
        // A--B--C are each within 26, A and C are 152 apart.
        var a = Item(1, "app", 0, 0);
        var b = Item(2, "app", 126, 0);
        var c = Item(3, "app", 252, 0);
        var d = Item(4, "app", 1000, 0);
        var all = new[] { a, b, c, d };

        HashSet<WindowItem> cluster = Snapping.GetCluster(a, all);

        Assert.Equal(3, cluster.Count);
        Assert.Contains(a, cluster);
        Assert.Contains(b, cluster);
        Assert.Contains(c, cluster);
        Assert.DoesNotContain(d, cluster);
    }

    [Fact]
    public void GetCluster_EpsilonBoundary_IsInclusiveAndExcludesJustBeyond()
    {
        var start = Item(1, "app", 0, 0);
        var atLimit = Item(2, "app", 126, 0);   // gap exactly 26
        var beyond = Item(3, "app", 126.1f, 0); // gap 26.1 (does not touch start, is 0.1 from atLimit)

        HashSet<WindowItem> within = Snapping.GetCluster(start, new[] { start, atLimit });
        Assert.Contains(atLimit, within);

        HashSet<WindowItem> outside = Snapping.GetCluster(start, new[] { start, beyond });
        Assert.DoesNotContain(beyond, outside);
        Assert.Single(outside);
    }

    [Fact]
    public void GetCluster_DiagonalGap_IsNotAdjacentWithoutOverlap()
    {
        var start = Item(1, "app", 0, 0);
        var diagonal = Item(2, "app", 126, 126);

        HashSet<WindowItem> cluster = Snapping.GetCluster(start, new[] { start, diagonal });

        Assert.Single(cluster);
        Assert.DoesNotContain(diagonal, cluster);
    }

    [Fact]
    public void GetCluster_OverlappingBoxes_AreNotClusteredUnlessEdgesAreWithinEpsilon()
    {
        // Adjacency requires edges within epsilon of each other; a fully overlapping box has
        // edge distance equal to the box size, so it is not treated as a neighbour.
        var start = Item(1, "app", 0, 0);
        var overlapping = Item(2, "app", 10, 0);

        HashSet<WindowItem> cluster = Snapping.GetCluster(start, new[] { start, overlapping });

        Assert.Single(cluster);
        Assert.DoesNotContain(overlapping, cluster);
    }

    [Fact]
    public void GetCluster_LargerEpsilon_ClustersLargerGaps()
    {
        var start = Item(1, "app", 0, 0);
        var other = Item(2, "app", 180, 0); // gap 80

        Assert.Single(Snapping.GetCluster(start, new[] { start, other }, epsilon: 26f));
        Assert.Equal(2, Snapping.GetCluster(start, new[] { start, other }, epsilon: 80f).Count);
    }

    [Fact]
    public void GetCluster_NonFiniteCoordinates_DoNotThrowAndAreNotAdjacent()
    {
        var start = Item(1, "app", float.NaN, 0);
        var other = Item(2, "app", 0, 0);

        HashSet<WindowItem> cluster = Snapping.GetCluster(start, new[] { start, other });

        Assert.Single(cluster);
        Assert.Contains(start, cluster);
        Assert.DoesNotContain(other, cluster);
    }

    // ---------- Grouper.Stack ----------

    [Fact]
    public void Stack_EmptyInput_ReturnsEmptyList()
    {
        Assert.Empty(Grouper.Stack(new List<WindowItem>(), new List<IntPtr>()));
    }

    [Fact]
    public void Stack_GroupsByAppKeyInFirstSeenOrderAndSetsRepresentativeMetadata()
    {
        var code3 = Item(3, "code", 0, 0, title: "Code 3");
        var code1 = Item(1, "code", 0, 0, title: "Code 1");
        var term2 = Item(2, "term", 0, 0, title: "Term");
        var code2 = Item(4, "code", 0, 0, title: "Code 2");
        var items = new List<WindowItem> { code3, code1, term2, code2 };
        var mru = new List<IntPtr> { new IntPtr(1), new IntPtr(4), new IntPtr(3), new IntPtr(2) };

        List<WindowItem> result = Grouper.Stack(items, mru);

        // Group order follows first appearance: "code" then "term".
        Assert.Equal(2, result.Count);
        Assert.Same(code1, result[0]);
        Assert.Equal("code", result[0].AppKey);
        Assert.Equal(3, result[0].StackCount);
        Assert.Equal(new[] { new IntPtr(1), new IntPtr(4), new IntPtr(3) }, result[0].StackHwnds);
        Assert.Equal("Code 1", result[0].Title);

        Assert.Same(term2, result[1]);
        Assert.Equal("term", result[1].AppKey);
        Assert.Equal(1, result[1].StackCount);
        Assert.Equal(new[] { new IntPtr(2) }, result[1].StackHwnds);

        // Non-representative items keep their StackCount; the input list order is not reordered.
        Assert.Equal(1, code3.StackCount);
        Assert.Equal(new WindowItem[] { code3, code1, term2, code2 }, items);
    }

    [Fact]
    public void Stack_HwndsMissingFromMru_SortLast()
    {
        var unknown = Item(10, "app", 0, 0);
        var known = Item(11, "app", 0, 0);
        var items = new List<WindowItem> { unknown, known };
        var mru = new List<IntPtr> { new IntPtr(11) };

        List<WindowItem> result = Grouper.Stack(items, mru);

        Assert.Single(result);
        Assert.Same(known, result[0]);
        Assert.Equal(2, result[0].StackCount);
        Assert.Equal(new[] { new IntPtr(11), new IntPtr(10) }, result[0].StackHwnds);
    }

    [Fact]
    public void Stack_PromotedWindowGetsItsOwnGroupAndUniqueAppKey()
    {
        var a1 = Item(1, "code", 0, 0);
        var a2 = Item(2, "code", 0, 0);
        var a3 = Item(3, "code", 0, 0);
        var items = new List<WindowItem> { a1, a2, a3 };
        var mru = new List<IntPtr> { new IntPtr(3), new IntPtr(2), new IntPtr(1) };

        List<WindowItem> result = Grouper.Stack(items, mru, new HashSet<IntPtr> { new IntPtr(2) });

        Assert.Equal(2, result.Count);

        WindowItem regular = Assert.Single(result, r => r.AppKey == "code");
        Assert.Same(a3, regular);
        Assert.Equal(2, regular.StackCount);
        Assert.Equal(new[] { new IntPtr(3), new IntPtr(1) }, regular.StackHwnds);

        WindowItem promoted = Assert.Single(result, r => r.AppKey == "code#2");
        Assert.Same(a2, promoted);
        Assert.Equal(1, promoted.StackCount);
        Assert.Equal(new[] { new IntPtr(2) }, promoted.StackHwnds);
    }

    [Fact]
    public void Stack_NullPromotedSetBehavesLikeEmptySet()
    {
        var a1 = Item(1, "code", 0, 0);
        var a2 = Item(2, "code", 0, 0);
        var items = new List<WindowItem> { a1, a2 };
        var mru = new List<IntPtr> { new IntPtr(1), new IntPtr(2) };

        List<WindowItem> result = Grouper.Stack(items, mru, promoted: null);

        Assert.Single(result);
        Assert.Equal(2, result[0].StackCount);
        Assert.Same(a1, result[0]);
    }

    // ---------- BookmarkResolver ----------

    [Fact]
    public void ResolveDestination_NonFiniteOrHugeOffsetFallsBackToTileCenter()
    {
        var target = Item(1, "app", 100, 200); // center (150, 250)
        var center = target.WorldCenter;

        Assert.Equal(center, BookmarkResolver.ResolveDestination(target, false, true, new Vector2(float.NaN, 0)));
        Assert.Equal(center, BookmarkResolver.ResolveDestination(target, false, true, new Vector2(0, float.PositiveInfinity)));
        Assert.Equal(center, BookmarkResolver.ResolveDestination(target, false, true, new Vector2(float.NegativeInfinity, 0)));
        Assert.Equal(center, BookmarkResolver.ResolveDestination(target, false, true, new Vector2(1_000_000f, 0)));
        Assert.Equal(center, BookmarkResolver.ResolveDestination(target, false, true, new Vector2(0, -1_000_001f)));

        Assert.Equal(center + new Vector2(999_999f, -999_999f),
            BookmarkResolver.ResolveDestination(target, false, true, new Vector2(999_999f, -999_999f)));
    }

    [Fact]
    public void ResolveDestination_NoOffsetFlagIgnoresProvidedOffset()
    {
        var target = Item(1, "app", 0, 0, 200, 100); // center (100, 50)

        Assert.Equal(new Vector2(100, 50),
            BookmarkResolver.ResolveDestination(target, false, hasOffset: false, new Vector2(40, 40)));
        // An offset of zero is valid and identical to the center.
        Assert.Equal(new Vector2(100, 50),
            BookmarkResolver.ResolveDestination(target, false, hasOffset: true, Vector2.Zero));
    }

    [Fact]
    public void FindItem_EmptyList_ReturnsMinusOne()
    {
        Assert.Equal(-1, BookmarkResolver.FindItem(Array.Empty<WindowItem>(), null, "app", "title"));
        Assert.Equal(-1, BookmarkResolver.FindItem(Array.Empty<WindowItem>(), Guid.NewGuid(), "app", "title"));
    }

    [Fact]
    public void FindItem_SameDesktopPrefersAppKeyMatchOverEarlierTitleMatch()
    {
        Guid desktop = Guid.NewGuid();
        var titleMatch = Item(1, "other", 0, 0, title: "Target");
        var appMatch = Item(2, "app", 0, 0, title: "Different");
        var items = new[] { titleMatch, appMatch };
        foreach (var it in items) it.DesktopId = desktop;

        Assert.Equal(1, BookmarkResolver.FindItem(items, desktop, "app", "Target"));
    }

    [Fact]
    public void FindItem_SameDesktopFallsBackToTitleWhenAppKeyDoesNotMatch()
    {
        Guid desktop = Guid.NewGuid();
        var otherDesktop = Item(1, "app", 0, 0, title: "Target");
        otherDesktop.DesktopId = Guid.NewGuid();
        var titleMatch = Item(2, "app-renamed", 0, 0, title: "Target");
        titleMatch.DesktopId = desktop;
        var items = new[] { otherDesktop, titleMatch };

        Assert.Equal(1, BookmarkResolver.FindItem(items, desktop, "app", "Target"));
        Assert.Equal(1, BookmarkResolver.FindItem(items, desktop, null, "Target"));
    }

    [Fact]
    public void FindItem_SameDesktopWithNoAppOrTitleMatch_DoesNotFallBackAcrossDesktops()
    {
        Guid desktop = Guid.NewGuid();
        var otherDesktop = Item(1, "app", 0, 0, title: "Target");
        otherDesktop.DesktopId = Guid.NewGuid();
        var items = new[] { otherDesktop };

        Assert.Equal(-1, BookmarkResolver.FindItem(items, desktop, "app", null));
        Assert.Equal(-1, BookmarkResolver.FindItem(items, desktop, null, "Target"));
        Assert.Equal(-1, BookmarkResolver.FindItem(items, desktop, null, null));
        Assert.Equal(-1, BookmarkResolver.FindItem(items, desktop, "", ""));
    }

    [Fact]
    public void FindItem_UnknownDesktopUsesAppKeyThenTitleWithoutDesktopFilter()
    {
        var first = Item(1, "other", 0, 0, title: "Target");
        var second = Item(2, "app", 0, 0, title: "Other");
        var third = Item(3, "third", 0, 0, title: "Target");
        first.DesktopId = Guid.NewGuid();
        second.DesktopId = Guid.NewGuid();
        third.DesktopId = Guid.NewGuid();
        var items = new[] { first, second, third };

        Assert.Equal(1, BookmarkResolver.FindItem(items, null, "app", "Target"));
        Assert.Equal(0, BookmarkResolver.FindItem(items, null, "missing", "Target"));
        Assert.Equal(-1, BookmarkResolver.FindItem(items, null, null, null));
        Assert.Equal(-1, BookmarkResolver.FindItem(items, null, "missing", "Missing"));
    }

    [Fact]
    public void ParseDesktop_AcceptsNOrBraceFormatAndRejectsInvalidInput()
    {
        Guid id = Guid.Parse("941ef2f2-720c-40fa-951d-e54a13fb69c7");

        Assert.Equal(id, BookmarkResolver.ParseDesktop(id.ToString("N")));
        Assert.Equal(id, BookmarkResolver.ParseDesktop(id.ToString("B")));
        Assert.Equal(id, BookmarkResolver.ParseDesktop("  " + id.ToString().ToUpperInvariant() + "  "));
        Assert.Null(BookmarkResolver.ParseDesktop(null));
        Assert.Null(BookmarkResolver.ParseDesktop("   "));
        Assert.Null(BookmarkResolver.ParseDesktop("not-a-guid"));
    }

    // ---------- LayoutManager / NativeLayout ----------

    [Fact]
    public void NativeLayout_EmptyList_DoesNothing()
    {
        NativeLayout.Apply(Array.Empty<WindowItem>());
    }

    [Fact]
    public void NativeLayout_WrapsToNewRowWhenRowWouldExceedTargetWidth()
    {
        var a = Item(1, "a", -1, -1, 400, 300);
        var b = Item(2, "b", -1, -1, 400, 300);

        NativeLayout.Apply(new[] { a, b });

        Assert.Equal(new Vector2(0, 0), a.WorldPos);
        Assert.Equal(new Vector2(0, 356), b.WorldPos);
    }

    [Fact]
    public void Arrange_EmptyItems_DoesNotThrowOrModifySaved()
    {
        var saved = new Dictionary<string, Vector2>();

        LayoutManager.Arrange(Array.Empty<WindowItem>(), saved);

        Assert.Empty(saved);
    }

    [Fact]
    public void Arrange_KeepsNonOverlappingSavedPositionsExactly()
    {
        var a = Item(1, "app-a", 0, 0, 400, 300);
        var b = Item(2, "app-b", 0, 0, 400, 300);
        var saved = new Dictionary<string, Vector2>
        {
            [a.LayoutKey] = new Vector2(10, 20),
            [b.LayoutKey] = new Vector2(900, 500),
        };

        LayoutManager.Arrange(new[] { a, b }, saved);

        Assert.Equal(new Vector2(10, 20), a.WorldPos);
        Assert.Equal(new Vector2(900, 500), b.WorldPos);
        Assert.Equal(new Vector2(10, 20), saved[a.LayoutKey]);
        Assert.Equal(new Vector2(900, 500), saved[b.LayoutKey]);
    }

    [Fact]
    public void Arrange_RelocatesSecondItemWhenSavedPositionsOverlap()
    {
        var a = Item(1, "app-a", 0, 0, 400, 300);
        var b = Item(2, "app-b", 0, 0, 400, 300);
        var saved = new Dictionary<string, Vector2>
        {
            [a.LayoutKey] = new Vector2(0, 0),
            [b.LayoutKey] = new Vector2(0, 0),
        };

        LayoutManager.Arrange(new[] { a, b }, saved);

        Assert.Equal(new Vector2(0, 0), a.WorldPos);
        Assert.False(Collision.Overlaps(b.WorldPos, b.WorldSize, a.WorldPos, a.WorldSize, 4f));
        Assert.Equal(b.WorldPos, saved[b.LayoutKey]);
        Assert.Equal(a.WorldPos, saved[a.LayoutKey]);
    }

    [Fact]
    public void Arrange_WithoutSavedPositions_UsesNativeLayoutAndWritesBackPositions()
    {
        var a = Item(1, "app-a", 0, 0, 400, 300);
        var b = Item(2, "app-b", 0, 0, 400, 300);
        var saved = new Dictionary<string, Vector2>();

        LayoutManager.Arrange(new[] { a, b }, saved);

        Assert.Equal(new Vector2(0, 0), a.WorldPos);
        Assert.Equal(new Vector2(0, 356), b.WorldPos);
        Assert.Equal(a.WorldPos, saved[a.LayoutKey]);
        Assert.Equal(b.WorldPos, saved[b.LayoutKey]);
    }

    [Fact]
    public void Arrange_NewItemAvoidsObstaclesAndPlacedTilesWithGap()
    {
        var a = Item(1, "app-a", 0, 0, 400, 300);
        var b = Item(2, "app-b", 0, 0, 400, 300);
        var saved = new Dictionary<string, Vector2> { [a.LayoutKey] = new Vector2(0, 0) };
        var obstacle = (pos: new Vector2(456, 0), size: new Vector2(500, 500));
        var obstacles = new List<(Vector2 pos, Vector2 size)> { obstacle };

        LayoutManager.Arrange(new[] { a, b }, saved, obstacles);

        Assert.Equal(new Vector2(0, 0), a.WorldPos);
        Assert.False(Collision.Overlaps(b.WorldPos, b.WorldSize, a.WorldPos, a.WorldSize, LayoutManager.Gap));
        Assert.False(Collision.Overlaps(b.WorldPos, b.WorldSize, obstacle.pos, obstacle.size, LayoutManager.Gap));
        Assert.Equal(b.WorldPos, saved[b.LayoutKey]);
    }

    // ---------- Models / helpers ----------

    [Fact]
    public void WindowItem_LayoutKeyIncludesDesktopOnlyWhenPresent()
    {
        Guid desktop = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var legacy = Item(1, "brave|Chrome_WidgetWin_1", 0, 0);
        var scoped = Item(2, "brave|Chrome_WidgetWin_1", 0, 0);
        scoped.DesktopId = desktop;

        Assert.Equal("brave|Chrome_WidgetWin_1|1", legacy.LayoutKey);
        Assert.Equal($"{desktop:N}|brave|Chrome_WidgetWin_1|2", scoped.LayoutKey);
        var other = Item(3, "brave|Chrome_WidgetWin_1", 0, 0);
        other.DesktopId = desktop;
        Assert.NotEqual(scoped.LayoutKey, other.LayoutKey);
    }

    [Fact]
    public void WindowItem_WorldCenterAndContainsWorldPointIncludeEdges()
    {
        var it = Item(1, "app", 10, 20, 100, 50);

        Assert.Equal(new Vector2(60, 45), it.WorldCenter);
        Assert.True(it.ContainsWorldPoint(new Vector2(10, 20)));
        Assert.True(it.ContainsWorldPoint(new Vector2(110, 70)));
        Assert.True(it.ContainsWorldPoint(new Vector2(60, 45)));
        Assert.False(it.ContainsWorldPoint(new Vector2(9.99f, 20)));
        Assert.False(it.ContainsWorldPoint(new Vector2(110.01f, 70)));
    }

    [Fact]
    public void GhostTile_CenterAndContainsIncludeEdges()
    {
        var g = new GhostTile { Pos = new Vector2(10, 20), Size = new Vector2(100, 50) };

        Assert.Equal(new Vector2(60, 45), g.Center);
        Assert.True(g.Contains(new Vector2(10, 20)));
        Assert.True(g.Contains(new Vector2(110, 70)));
        Assert.False(g.Contains(new Vector2(9.9f, 20)));
        Assert.False(g.Contains(new Vector2(60, 70.1f)));
    }

    [Fact]
    public void Workspace_AddMemberIgnoresEmptyAndDuplicates()
    {
        var ws = new Workspace();

        ws.AddMember("");
        ws.AddMember(null!);
        ws.AddMember("a");
        ws.AddMember("a");
        ws.AddMember("b");

        Assert.Equal(new[] { "a", "b" }, ws.Members);
        Assert.True(ws.Has("a"));
        Assert.False(ws.Has("c"));
    }

    [Fact]
    public void Workspace_ConnectAddsMembersDeduplicatesReverseLinksAndIgnoresSelf()
    {
        var ws = new Workspace();

        ws.Connect("a", "b");
        ws.Connect("b", "a");
        ws.Connect("c", "c");

        Assert.Equal(new[] { "a", "b", "c" }, ws.Members);
        WsLink link = Assert.Single(ws.Links);
        Assert.Equal("a", link.A);
        Assert.Equal("b", link.B);
    }

    [Fact]
    public void Workspace_RemoveMemberDropsLinksAndSavedInfo()
    {
        var ws = new Workspace();
        ws.Connect("a", "b");
        ws.Connect("c", "b");
        ws.Info["b"] = new GhostInfo { Title = "B" };
        ws.Info["a"] = new GhostInfo { Title = "A" };

        ws.RemoveMember("b");

        Assert.Equal(new[] { "a", "c" }, ws.Members);
        Assert.Empty(ws.Links);
        Assert.False(ws.Info.ContainsKey("b"));
        Assert.True(ws.Info.ContainsKey("a"));
    }

    [Fact]
    public void Stroke_AddAtCountAndEmptyBounds()
    {
        var s = new Stroke();
        Assert.Equal(0, s.Count);
        Assert.Equal((0f, 0f, 0f, 0f), s.Bounds());

        s.Add(new Vector2(5, 7));
        s.Add(new Vector2(15, 3));

        Assert.Equal(2, s.Count);
        Assert.Equal(new Vector2(5, 7), s.At(0));
        Assert.Equal(new Vector2(15, 3), s.At(1));
        Assert.Equal((5f, 3f, 10f, 4f), s.Bounds());
    }

    [Fact]
    public void Stroke_EnclosesPointForRectAndEllipseOnly()
    {
        var rect = new Stroke { Kind = StrokeKind.Rect, Pts = { 10, 20, 50, 80 } };
        Assert.True(rect.EnclosesPoint(new Vector2(10, 20)));
        Assert.True(rect.EnclosesPoint(new Vector2(30, 50)));
        Assert.True(rect.EnclosesPoint(new Vector2(50, 80)));
        Assert.False(rect.EnclosesPoint(new Vector2(9, 50)));

        var ellipse = new Stroke { Kind = StrokeKind.Ellipse, Pts = { 10, 20, 50, 80 } };
        // Center and axis endpoints are inside; the bounding-box corner is outside the ellipse.
        Assert.True(ellipse.EnclosesPoint(new Vector2(30, 50)));
        Assert.True(ellipse.EnclosesPoint(new Vector2(50, 50)));
        Assert.True(ellipse.EnclosesPoint(new Vector2(30, 80)));
        Assert.False(ellipse.EnclosesPoint(new Vector2(10, 20)));
        Assert.False(ellipse.EnclosesPoint(new Vector2(51, 50)));

        var free = new Stroke { Kind = StrokeKind.Free, Pts = { 10, 20, 50, 80 } };
        Assert.False(free.EnclosesPoint(new Vector2(30, 50)));

        // Degenerate shapes never enclose a point.
        var line = new Stroke { Kind = StrokeKind.Rect, Pts = { 10, 20, 50, 20 } };
        Assert.False(line.EnclosesPoint(new Vector2(30, 20)));
        var noPoints = new Stroke { Kind = StrokeKind.Rect };
        Assert.False(noPoints.EnclosesPoint(new Vector2(0, 0)));
    }

    [Fact]
    public void Pin_CenterContainsAndOlderThan()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var pin = new Pin { X = 10, Y = 20, W = 100, H = 50, CreatedUnix = now - 500 };

        Assert.Equal(new Vector2(60, 45), pin.Center);
        Assert.True(pin.Contains(new Vector2(10, 20)));
        Assert.True(pin.Contains(new Vector2(110, 70)));
        Assert.False(pin.Contains(new Vector2(110.1f, 70)));
        Assert.True(pin.OlderThan(TimeSpan.FromSeconds(100)));
        Assert.False(pin.OlderThan(TimeSpan.FromSeconds(10_000)));

        var fresh = new Pin { CreatedUnix = now };
        Assert.False(fresh.OlderThan(TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public void Theme_RgbAndToColor4MapChannels()
    {
        Assert.Equal(0x123456, Theme.Rgb(0x12, 0x34, 0x56));
        Assert.Equal(0x000000, Theme.Rgb(0, 0, 0));
        Assert.Equal(0xFFFFFF, Theme.Rgb(255, 255, 255));

        var c = Theme.ToColor4(0x336699, 0.5f);
        Assert.Equal(0x33 / 255f, c.R, 5);
        Assert.Equal(0x66 / 255f, c.G, 5);
        Assert.Equal(0x99 / 255f, c.B, 5);
        Assert.Equal(0.5f, c.A, 5);

        var opaque = Theme.ToColor4(0xFFFFFF);
        Assert.Equal(1f, opaque.A, 5);
    }

    [Fact]
    public void Theme_CloneDeepCopiesShortcutsAndIndependentFields()
    {
        var original = new Theme { Accent = 0x112233, ShowDots = false, EdgePan = false, AdaptivePan = false, AdaptivePanMs = 420 };
        original.SetShortcut("overview", 8, 0x41);

        Theme clone = original.Clone();

        Assert.NotSame(original.Shortcuts, clone.Shortcuts);
        Assert.NotSame(original.Shortcuts["overview"], clone.Shortcuts["overview"]);
        Assert.Equal(0x112233, clone.Accent);
        Assert.False(clone.ShowDots);
        Assert.False(clone.EdgePan);
        Assert.False(clone.AdaptivePan);
        Assert.Equal(420, clone.AdaptivePanMs);
        Assert.Equal(0x41, clone.GetShortcut("overview").Key);
        Assert.Equal(8, clone.GetShortcut("overview").Mods);

        clone.Shortcuts["overview"].Key = 0x42;
        clone.Shortcuts["custom"] = new KeyChord { Mods = 1, Key = 0x43 };
        Assert.Equal(0x41, original.GetShortcut("overview").Key);
        Assert.False(original.Shortcuts.ContainsKey("custom"));
    }

    [Fact]
    public void Theme_FullRateAppsMatchCaseInsensitivelyAndCloneCopiesList()
    {
        var t = new Theme { FullRatePreviewApps = new List<string> { "vlc", "mpv" } };

        Assert.True(t.IsFullRateApp("VLC"));
        Assert.True(t.IsFullRateApp("Mpv"));
        Assert.False(t.IsFullRateApp("explorer"));
        Assert.False(t.IsFullRateApp(null));

        Theme clone = t.Clone();
        Assert.NotSame(t.FullRatePreviewApps, clone.FullRatePreviewApps);
        clone.FullRatePreviewApps.Add("chrome");
        Assert.DoesNotContain("chrome", t.FullRatePreviewApps);
    }

    [Fact]
    public void Theme_NormalizeFullRateAppsStripsPathsExeAndDuplicates()
    {
        var t = new Theme
        {
            FullRatePreviewApps = new List<string>
            {
                @"C:\Program Files\VideoLAN\VLC\vlc.exe", "VLC", " mpv.EXE ", "", "  ", "?", "chrome",
            },
        };

        t.NormalizeFullRateApps();

        Assert.Equal(new[] { "vlc", "mpv", "chrome" }, t.FullRatePreviewApps);
        Assert.False(t.PauseFullscreenCaptures == false);
        Assert.True(t.IsFullRateApp("vlc"));
    }

    [Fact]
    public void Theme_FullRatePauseDefaultsToEnabledAndClonesValue()
    {
        var t = new Theme();
        Assert.True(t.PauseFullscreenCaptures);
        Assert.Empty(t.FullRatePreviewApps);

        t.PauseFullscreenCaptures = false;
        Assert.False(t.Clone().PauseFullscreenCaptures);
    }
}
