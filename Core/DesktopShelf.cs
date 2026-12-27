using System.Numerics;

namespace LaptopedWM.Core;

/// <summary>
/// Positions the "other virtual desktops" shelf to the right of the current canvas. Each
/// desktop gets its own labelled grid so the groups stay visually separated.
/// </summary>
internal static class DesktopShelf
{
    public const float TileWidth = 420f;
    public const float Gap = 44f;
    public const float GroupGap = 120f;

    public static void SizeTile(WindowItem it)
    {
        float aspect = it.WorldSize.Y / MathF.Max(1f, it.WorldSize.X);
        float h = Math.Clamp(TileWidth * aspect, 170f, 340f);
        it.WorldSize = new Vector2(TileWidth, h);
    }

    public static void PlaceGroups(IReadOnlyList<IReadOnlyList<WindowItem>> groups,
        IReadOnlyList<WindowItem> current, IReadOnlyDictionary<string, Vector2>? savedPositions = null)
    {
        float baseX = 0f, baseY = 0f;
        if (current.Count > 0)
        {
            float maxX = float.MinValue, minY = float.MaxValue;
            foreach (var it in current)
            {
                maxX = MathF.Max(maxX, it.WorldPos.X + it.WorldSize.X);
                minY = MathF.Min(minY, it.WorldPos.Y);
            }
            baseX = maxX + GroupGap;
            baseY = minY;
        }

        float cursorX = baseX;
        foreach (var group in groups)
        {
            int n = group.Count;
            if (n == 0) continue;
            string desktopKey = group[0].DesktopId?.ToString("N") ?? "";
            float groupX = cursorX, groupY = baseY;
            if (desktopKey.Length > 0 && savedPositions != null && savedPositions.TryGetValue(desktopKey, out Vector2 saved))
            {
                groupX = saved.X;
                groupY = saved.Y;
            }
            int cols = n <= 1 ? 1 : n <= 4 ? 2 : 3;
            int rows = (n + cols - 1) / cols;
            float[] rowHeights = new float[rows];
            for (int i = 0; i < n; i++)
                rowHeights[i / cols] = MathF.Max(rowHeights[i / cols], group[i].WorldSize.Y);

            float rowY = groupY;
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    int i = r * cols + c;
                    if (i >= n) break;
                    group[i].WorldPos = new Vector2(groupX + c * (TileWidth + Gap), rowY);
                }
                rowY += rowHeights[r] + Gap;
            }

            float groupW = cols * TileWidth + (cols - 1) * Gap;
            cursorX += groupW + GroupGap;
        }
    }
}
