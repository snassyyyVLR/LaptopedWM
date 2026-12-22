using System.Numerics;

namespace LaptopedWM.Core;

internal static class LayoutOps
{
    public const float SnapGrid = 40f;

    /// <summary>Rounds X/Y to the nearest 40 world units. Non-finite coordinates pass through unchanged.</summary>
    public static Vector2 Snap(Vector2 p)
    {
        if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)) return p;
        return new Vector2(
            MathF.Round(p.X / SnapGrid) * SnapGrid,
            MathF.Round(p.Y / SnapGrid) * SnapGrid);
    }

    /// <summary>Captures the positions of live (current-desktop) windows keyed by HWND.</summary>
    public static Dictionary<IntPtr, Vector2> Snapshot(IEnumerable<WindowItem> items)
    {
        var snapshot = new Dictionary<IntPtr, Vector2>();
        foreach (var item in items)
        {
            if (item.IsOtherDesktop) continue;
            snapshot[item.Hwnd] = item.Sliding ? item.SlideTarget : item.WorldPos;
        }
        return snapshot;
    }
}

internal sealed class LayoutHistory
{
    public const int MaxEntries = 60;

    private sealed record Entry(Dictionary<IntPtr, Vector2> Before, Dictionary<IntPtr, Vector2> After);

    private readonly List<Entry> _undo = new();
    private readonly List<Entry> _redo = new();

    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    public void Push(Dictionary<IntPtr, Vector2> before, Dictionary<IntPtr, Vector2> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        if (AreEqual(before, after)) return;

        _undo.Add(new Entry(Copy(before), Copy(after)));
        if (_undo.Count > MaxEntries) _undo.RemoveAt(0);
        _redo.Clear();
    }

    public bool Undo(out Dictionary<IntPtr, Vector2>? state)
    {
        if (_undo.Count == 0)
        {
            state = null;
            return false;
        }

        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(entry);
        state = Copy(entry.Before);
        return true;
    }

    public bool Redo(out Dictionary<IntPtr, Vector2>? state)
    {
        if (_redo.Count == 0)
        {
            state = null;
            return false;
        }

        var entry = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(entry);
        state = Copy(entry.After);
        return true;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }

    private static Dictionary<IntPtr, Vector2> Copy(Dictionary<IntPtr, Vector2> source) =>
        new(source, source.Comparer);

    private static bool AreEqual(Dictionary<IntPtr, Vector2> a, Dictionary<IntPtr, Vector2> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;

        foreach (var (hwnd, pos) in a)
        {
            if (!b.TryGetValue(hwnd, out var other)) return false;
            if (pos != other) return false;
        }
        return true;
    }
}
