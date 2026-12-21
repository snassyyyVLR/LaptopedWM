using System.Numerics;

namespace LaptopedWM.Core;

/// <summary>Resolves a saved bookmark focus against the current canvas items, including the
/// cross-desktop shelf previews, so same-app windows on different desktops do not collide.</summary>
internal static class BookmarkResolver
{
    public static Guid? ParseDesktop(string? value) =>
        !string.IsNullOrWhiteSpace(value) && Guid.TryParse(value, out Guid id) ? id : null;

    /// <summary>
    /// Computes the camera destination for a bookmark focused on a tile. Same-desktop bookmarks
    /// keep their saved offset from the tile, so moving the tile also moves the bookmark target
    /// instead of pointing at stale world coordinates. Shelf previews ignore the offset because
    /// their layout is derived.
    /// </summary>
    public static Vector2 ResolveDestination(WindowItem target, bool focusWasShelf,
        bool hasOffset, Vector2 offset)
    {
        if (target.IsOtherDesktop || focusWasShelf) return target.WorldCenter;
        if (hasOffset &&
            float.IsFinite(offset.X) && float.IsFinite(offset.Y) &&
            MathF.Abs(offset.X) < 1_000_000f && MathF.Abs(offset.Y) < 1_000_000f)
            return target.WorldCenter + offset;
        return target.WorldCenter;
    }

    public static int FindItem(IReadOnlyList<WindowItem> items, Guid? desktopId, string? appKey, string? title)
    {
        if (desktopId.HasValue)
        {
            if (!string.IsNullOrEmpty(appKey))
            {
                int byApp = FindIndex(items, it => it.DesktopId == desktopId && it.AppKey == appKey);
                if (byApp >= 0) return byApp;
            }
            if (!string.IsNullOrEmpty(title))
            {
                int byTitle = FindIndex(items, it => it.DesktopId == desktopId && it.Title == title);
                if (byTitle >= 0) return byTitle;
            }
            return -1;
        }

        if (!string.IsNullOrEmpty(appKey))
        {
            int byApp = FindIndex(items, it => it.AppKey == appKey);
            if (byApp >= 0) return byApp;
        }
        if (!string.IsNullOrEmpty(title))
            return FindIndex(items, it => it.Title == title);
        return -1;
    }

    private static int FindIndex(IReadOnlyList<WindowItem> items, Func<WindowItem, bool> match)
    {
        for (int i = 0; i < items.Count; i++)
            if (match(items[i])) return i;
        return -1;
    }
}
