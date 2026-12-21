namespace LaptopedWM.Core;

/// <summary>Resolves a saved bookmark focus against the current canvas items, including the
/// cross-desktop shelf previews, so same-app windows on different desktops do not collide.</summary>
internal static class BookmarkResolver
{
    public static Guid? ParseDesktop(string? value) =>
        !string.IsNullOrWhiteSpace(value) && Guid.TryParse(value, out Guid id) ? id : null;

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
