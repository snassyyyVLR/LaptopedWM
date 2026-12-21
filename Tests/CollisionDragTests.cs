using System.Numerics;
using LaptopedWM.Core;
using Xunit;

namespace LaptopedWM.Tests;

public class CollisionDragTests
{
    private static (Vector2 pos, Vector2 size) Box(float x, float y, float w = 420, float h = 300) =>
        (new Vector2(x, y), new Vector2(w, h));

    [Fact]
    public void Resolve_MovesOverlappingTileClearOfAllObstacles()
    {
        var size = new Vector2(420, 300);
        var obstacles = new List<(Vector2 pos, Vector2 size)>
        {
            Box(0, 0),
            Box(500, 0),
        };

        Vector2 resolved = Collision.Resolve(new Vector2(100, 50), size, obstacles, 12f);

        foreach (var (op, os) in obstacles)
            Assert.False(Collision.Overlaps(resolved, size, op, os, 12f));
    }

    [Fact]
    public void Resolve_LeavesAlreadyClearTileInPlace()
    {
        var size = new Vector2(420, 300);
        var pos = new Vector2(2000, 1000);
        var obstacles = new List<(Vector2 pos, Vector2 size)> { Box(0, 0) };

        Assert.Equal(pos, Collision.Resolve(pos, size, obstacles, 12f));
    }

    [Fact]
    public void ResolveGroup_MovesEveryClusterMemberClearOfObstacles()
    {
        var obstacle = new List<(Vector2 pos, Vector2 size)> { Box(0, 0) };
        var group = new List<(Vector2 pos, Vector2 size)>
        {
            Box(100, 50),
            Box(100, 420),
        };

        Vector2 delta = Collision.ResolveGroup(group, obstacle, 12f);

        Assert.NotEqual(Vector2.Zero, delta);
        foreach (var (gp, gs) in group)
            Assert.False(Collision.Overlaps(gp + delta, gs, obstacle[0].pos, obstacle[0].size, 12f));
    }

    [Fact]
    public void ResolveGroup_ReturnsZeroWhenAlreadyClear()
    {
        var obstacle = new List<(Vector2 pos, Vector2 size)> { Box(0, 0) };
        var group = new List<(Vector2 pos, Vector2 size)>
        {
            Box(2000, 1000),
            Box(2500, 1000),
        };

        Assert.Equal(Vector2.Zero, Collision.ResolveGroup(group, obstacle, 12f));
        Assert.Equal(Vector2.Zero, Collision.ResolveGroup(Array.Empty<(Vector2, Vector2)>(), obstacle, 12f));
    }
}
