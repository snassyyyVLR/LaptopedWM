using System.Numerics;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class SpatialNavTests
{
    private static readonly Vector2[] Row =
    {
        new(0f, 0f), new(200f, 0f), new(400f, 0f),
    };

    [Fact]
    public void PickInDirection_FindsNearestOnAxis()
    {
        Assert.Equal(1, SpatialNav.PickInDirection(Row, 0, new Vector2(1f, 0f)));
        Assert.Equal(2, SpatialNav.PickInDirection(Row, 1, new Vector2(1f, 0f)));
        Assert.Equal(-1, SpatialNav.PickInDirection(Row, 2, new Vector2(1f, 0f)));
        Assert.Equal(-1, SpatialNav.PickInDirection(Row, 0, new Vector2(-1f, 0f)));
        Assert.Equal(1, SpatialNav.PickInDirection(Row, 2, new Vector2(-1f, 0f)));
        Assert.Equal(-1, SpatialNav.PickInDirection(Row, 1, new Vector2(0f, 1f)));
        Assert.Equal(-1, SpatialNav.PickInDirection(Row, 99, new Vector2(1f, 0f)));
        Assert.Equal(-1, SpatialNav.PickInDirection(Row, 0, Vector2.Zero));
    }

    [Fact]
    public void PickInDirection_PrefersTileNearTheDirectionOverACloserOffAxisOne()
    {
        var centers = new[]
        {
            new Vector2(0f, 0f),
            new Vector2(100f, 0f),   // directly right, further away
            new Vector2(10f, 50f),   // closer, but far off the right axis (10 + 2*50 = 110)
        };
        Assert.Equal(1, SpatialNav.PickInDirection(centers, 0, new Vector2(1f, 0f)));
    }

    [Fact]
    public void PickInDirection_UsesArbitraryPanVector()
    {
        var centers = new[]
        {
            new Vector2(0f, 0f),
            new Vector2(0f, 200f),   // straight down
            new Vector2(200f, 200f), // diagonally down-right
            new Vector2(200f, 0f),   // straight right
        };
        // Pan direction is down-right: the diagonal tile is on the direction line.
        Assert.Equal(2, SpatialNav.PickInDirection(centers, 0, new Vector2(1f, 1f)));
        // Straight down picks the down tile.
        Assert.Equal(1, SpatialNav.PickInDirection(centers, 0, new Vector2(0f, 1f)));
    }

    [Fact]
    public void PickWrapAround_ReturnsFurthestBehind()
    {
        // Alt+Tab (Right) past the rightmost tile wraps to the leftmost one.
        Assert.Equal(0, SpatialNav.PickWrapAround(Row, 2, new Vector2(1f, 0f)));
        // Alt+Shift+Tab (Left) past the leftmost tile wraps to the rightmost one.
        Assert.Equal(2, SpatialNav.PickWrapAround(Row, 0, new Vector2(-1f, 0f)));
        Assert.Equal(-1, SpatialNav.PickWrapAround(new[] { new Vector2(0f, 0f) }, 0, new Vector2(1f, 0f)));
    }
}
