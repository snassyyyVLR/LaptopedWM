using System.Numerics;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class LayoutHistoryTests
{
    private static WindowItem Item(int i, Vector2? pos = null, bool otherDesktop = false) => new()
    {
        Hwnd = new IntPtr(i),
        Title = $"Window {i}",
        AppKey = $"app{i}",
        WorldPos = pos ?? Vector2.Zero,
        WorldSize = new Vector2(800, 600),
        IsOtherDesktop = otherDesktop,
    };

    private static Dictionary<IntPtr, Vector2> State(params (int Hwnd, float X, float Y)[] entries)
    {
        var state = new Dictionary<IntPtr, Vector2>();
        foreach (var (hwnd, x, y) in entries) state[new IntPtr(hwnd)] = new Vector2(x, y);
        return state;
    }

    private static void AssertStateEqual(Dictionary<IntPtr, Vector2> expected,
        Dictionary<IntPtr, Vector2>? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Count, actual!.Count);
        foreach (var (hwnd, pos) in expected)
        {
            Assert.True(actual.TryGetValue(hwnd, out var got), $"Missing hwnd {hwnd}");
            Assert.Equal(pos, got);
        }
    }

    // --- LayoutOps.Snap ---

    [Fact]
    public void SnapRoundsToNearestGridCell()
    {
        Assert.Equal(new Vector2(40, 80), LayoutOps.Snap(new Vector2(41, 79)));
        Assert.Equal(new Vector2(0, 40), LayoutOps.Snap(new Vector2(19, 21)));
        Assert.Equal(new Vector2(120, 0), LayoutOps.Snap(new Vector2(121, -19)));
    }

    [Fact]
    public void SnapHandlesNegativeCoordinates()
    {
        Assert.Equal(new Vector2(-40, -80), LayoutOps.Snap(new Vector2(-41, -79)));
        Assert.Equal(new Vector2(-120, 40), LayoutOps.Snap(new Vector2(-121, 21)));
    }

    [Fact]
    public void SnapLeavesGridAlignedPointsUnchanged()
    {
        var p = new Vector2(160, -240);
        Assert.Equal(p, LayoutOps.Snap(p));
    }

    [Theory]
    [InlineData(float.NaN, 10f)]
    [InlineData(10f, float.NaN)]
    [InlineData(float.PositiveInfinity, 10f)]
    [InlineData(10f, float.NegativeInfinity)]
    [InlineData(float.NaN, float.PositiveInfinity)]
    public void SnapReturnsNonFiniteInputUnchanged(float x, float y)
    {
        var p = new Vector2(x, y);
        var snapped = LayoutOps.Snap(p);
        Assert.Equal(p.X, snapped.X);
        Assert.Equal(p.Y, snapped.Y);
    }

    // --- LayoutOps.Snapshot ---

    [Fact]
    public void SnapshotCapturesCurrentDesktopPositionsByHwnd()
    {
        var items = new[]
        {
            Item(1, new Vector2(10, 20)),
            Item(2, new Vector2(-30, 40)),
        };

        var snapshot = LayoutOps.Snapshot(items);

        Assert.Equal(2, snapshot.Count);
        Assert.Equal(new Vector2(10, 20), snapshot[new IntPtr(1)]);
        Assert.Equal(new Vector2(-30, 40), snapshot[new IntPtr(2)]);

        // Snapshot stores copies; later movement must not change it.
        items[0].WorldPos = new Vector2(999, 999);
        Assert.Equal(new Vector2(10, 20), snapshot[new IntPtr(1)]);
    }

    [Fact]
    public void SnapshotExcludesOtherDesktopItems()
    {
        var items = new[]
        {
            Item(1, new Vector2(10, 20)),
            Item(2, new Vector2(50, 60), otherDesktop: true),
            Item(3, new Vector2(70, 80)),
        };

        var snapshot = LayoutOps.Snapshot(items);

        Assert.Equal(2, snapshot.Count);
        Assert.True(snapshot.ContainsKey(new IntPtr(1)));
        Assert.True(snapshot.ContainsKey(new IntPtr(3)));
        Assert.False(snapshot.ContainsKey(new IntPtr(2)));
    }

    // --- LayoutHistory ---

    [Fact]
    public void PushUndoRedoFollowsStateSequence()
    {
        var history = new LayoutHistory();
        var s0 = State((1, 0, 0));
        var s1 = State((1, 40, 0));
        var s2 = State((1, 80, 0), (2, 0, 40));

        history.Push(s0, s1);
        history.Push(s1, s2);

        Assert.True(history.Undo(out var back));
        AssertStateEqual(s1, back);
        Assert.True(history.Undo(out back));
        AssertStateEqual(s0, back);
        Assert.False(history.Undo(out back));
        Assert.Null(back);

        Assert.True(history.Redo(out var forward));
        AssertStateEqual(s1, forward);
        Assert.True(history.Redo(out forward));
        AssertStateEqual(s2, forward);
        Assert.False(history.Redo(out forward));
        Assert.Null(forward);
    }

    [Fact]
    public void ReturnedStatesAreIndependentCopies()
    {
        var history = new LayoutHistory();
        var s0 = State((1, 0, 0));
        var s1 = State((1, 40, 0));

        history.Push(s0, s1);
        s0[new IntPtr(1)] = new Vector2(123, 456);
        s1[new IntPtr(1)] = new Vector2(789, 456);

        Assert.True(history.Undo(out var back));
        Assert.Equal(new Vector2(0, 0), back![new IntPtr(1)]);

        back[new IntPtr(1)] = new Vector2(999, 999);
        Assert.True(history.Redo(out var forward));
        Assert.Equal(new Vector2(40, 0), forward![new IntPtr(1)]);

        forward[new IntPtr(1)] = new Vector2(999, 999);
        Assert.True(history.Undo(out back));
        Assert.Equal(new Vector2(0, 0), back![new IntPtr(1)]);
    }

    [Fact]
    public void NewPushClearsRedo()
    {
        var history = new LayoutHistory();
        var s0 = State((1, 0, 0));
        var s1 = State((1, 40, 0));
        var s2 = State((1, 80, 0));

        history.Push(s0, s1);
        history.Push(s1, s2);
        Assert.True(history.Undo(out _));
        Assert.Equal(1, history.RedoCount);

        history.Push(State((1, 40, 0)), State((1, 120, 0)));

        Assert.Equal(0, history.RedoCount);
        Assert.False(history.Redo(out var state));
        Assert.Null(state);
        Assert.Equal(2, history.UndoCount);
    }

    [Fact]
    public void EqualStatesAreIgnored()
    {
        var history = new LayoutHistory();
        var a = State((1, 10, 20), (2, 30, 40));
        var b = State((1, 10, 20), (2, 30, 40));

        history.Push(a, b);

        Assert.Equal(0, history.UndoCount);
        Assert.Equal(0, history.RedoCount);
        Assert.False(history.Undo(out _));
    }

    [Fact]
    public void ComparisonDetectsCountKeyAndValueDifferences()
    {
        var history = new LayoutHistory();

        // Count differs.
        history.Push(State((1, 0, 0)), State((1, 0, 0), (2, 0, 0)));
        // Key differs.
        history.Push(State((1, 0, 0)), State((2, 0, 0)));
        // Value differs.
        history.Push(State((1, 0, 0)), State((1, 40, 0)));

        Assert.Equal(3, history.UndoCount);
    }

    [Fact]
    public void ClearEmptiesBothStacks()
    {
        var history = new LayoutHistory();
        history.Push(State((1, 0, 0)), State((1, 40, 0)));
        history.Push(State((1, 40, 0)), State((1, 80, 0)));
        Assert.True(history.Undo(out _));

        history.Clear();

        Assert.Equal(0, history.UndoCount);
        Assert.Equal(0, history.RedoCount);
        Assert.False(history.Undo(out _));
        Assert.False(history.Redo(out _));
    }

    [Fact]
    public void HistoryTrimsOldestEntriesBeyondMax()
    {
        var history = new LayoutHistory();
        int total = LayoutHistory.MaxEntries + 25;

        for (int i = 0; i < total; i++)
        {
            var before = State((1, i * 40, 0));
            var after = State((1, (i + 1) * 40, 0));
            history.Push(before, after);
        }

        Assert.Equal(LayoutHistory.MaxEntries, history.UndoCount);

        // The oldest surviving entry is transition total - MaxEntries (from that state to the next).
        for (int i = 0; i < LayoutHistory.MaxEntries; i++)
        {
            Assert.True(history.Undo(out var state));
            int expectedIndex = total - 1 - i;
            Assert.Equal(new Vector2(expectedIndex * 40, 0), state![new IntPtr(1)]);
        }

        Assert.False(history.Undo(out _));
        Assert.Equal(LayoutHistory.MaxEntries, history.RedoCount);
    }
}
