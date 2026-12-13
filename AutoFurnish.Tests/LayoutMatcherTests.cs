using System.Collections.Generic;
using System.Numerics;
using AutoFurnish.Layout;
using Xunit;

namespace AutoFurnish.Tests;

public class LayoutMatcherTests
{
    [Fact]
    public void PlacedCopiesCoverTheNearestEntries()
    {
        var wanted = new List<(uint, Vector3)> { (1, new Vector3(0, 0, 0)), (1, new Vector3(10, 0, 0)), (2, new Vector3(5, 0, 0)) };
        var placed = new List<PlacedObject> { new(1, new Vector3(9, 0, 0)) };

        Assert.Equal(new[] { 0, 2 }, LayoutMatcher.Unmatched(wanted, placed));
    }

    [Fact]
    public void EachPlacedObjectIsUsedOnce()
    {
        var wanted = new List<(uint, Vector3)> { (1, Vector3.Zero), (1, Vector3.Zero) };
        var placed = new List<PlacedObject> { new(1, Vector3.Zero) };
        Assert.Single(LayoutMatcher.Unmatched(wanted, placed));
    }

    [Fact]
    public void ExtraPlacedObjectsAreIgnored()
    {
        var wanted = new List<(uint, Vector3)> { (1, Vector3.Zero) };
        var placed = new List<PlacedObject> { new(1, Vector3.One), new(1, Vector3.Zero), new(3, Vector3.Zero) };
        Assert.Empty(LayoutMatcher.Unmatched(wanted, placed));
    }

    [Theory]
    [InlineData(-3f, true, IndoorFloor.Basement)]
    [InlineData(0f, true, IndoorFloor.Ground)]
    [InlineData(6.5f, true, IndoorFloor.Ground)]
    [InlineData(8f, true, IndoorFloor.Upstairs)]
    [InlineData(8f, false, IndoorFloor.Ground)]
    public void FloorByHeight(float y, bool upper, IndoorFloor expected)
        => Assert.Equal(expected, LayoutMatcher.FloorOf(y, upper));
}
