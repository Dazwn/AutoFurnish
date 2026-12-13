using System;
using System.Linq;
using AutoFurnish.Layout;
using Xunit;

namespace AutoFurnish.Tests;

public class MakePlaceLayoutTests
{
    private const string Sample = """
    {
      "houseSize": "Small",
      "interiorScale": 100,
      "exteriorScale": 100,
      "interiorFixture": [ { "type": "Wall", "name": "Some Wall", "itemId": 1 } ],
      "interiorFurniture": [
        {
          "name": "Glade Table", "itemId": 6542,
          "transform": { "location": [150, -250, 0], "rotation": [0, 0, 0.7071068, 0.7071068], "scale": [1, 1, 1] },
          "properties": { "color": "a1b2c3ff" },
          "attachments": [
            { "name": "Potted Spider Plant", "itemId": 6680,
              "transform": { "location": [150, -250, 80], "rotation": [0, 0, 0, 1], "scale": [1, 1, 1] },
              "properties": { "material": { "name": "Oak Lumber", "itemId": 5361 } } }
          ]
        }
      ],
      "exteriorFurniture": [
        { "name": "Riviera Bench", "itemId": 6400,
          "transform": { "location": [0, 0, 0], "rotation": [0, 0, 0, 1], "scale": [1, 1, 1] } }
      ],
      "properties": {}
    }
    """;

    [Fact]
    public void ParsesEntriesAndFlattensAttachments()
    {
        var layout = MakePlaceLayout.Parse(Sample);

        Assert.Equal("Small", layout.HouseSize);
        Assert.Equal(3, layout.Entries.Count);
        Assert.Equal(2, layout.Entries.Count(e => e.Scope == LayoutScope.Interior));
        Assert.Single(layout.Entries, e => e.Scope == LayoutScope.Exterior);

        var plant = layout.Entries[1];
        Assert.Equal(6680u, plant.ItemId);
        Assert.Equal(0, plant.ParentIndex);
        Assert.Equal(5361u, plant.MaterialItemId);
        Assert.Empty(layout.Warnings);
    }

    [Fact]
    public void ConvertsZUpCentimetresToGameCoordinates()
    {
        var table = MakePlaceLayout.Parse(Sample).Entries[0];
        Assert.Equal(1.5f, table.Position.X, 4);
        Assert.Equal(0f, table.Position.Y, 4);   // game Y (up) = layout Z
        Assert.Equal(-2.5f, table.Position.Z, 4); // game Z = layout Y

        var plant = MakePlaceLayout.Parse(Sample).Entries[1];
        Assert.Equal(0.8f, plant.Position.Y, 4);
    }

    [Fact]
    public void YawIsNegatedZAngle()
    {
        var table = MakePlaceLayout.Parse(Sample).Entries[0];
        Assert.Equal(-MathF.PI / 2, table.Yaw, 4);
        Assert.Equal(0f, MakePlaceLayout.Parse(Sample).Entries[1].Yaw, 4);
    }

    [Fact]
    public void ReadsColourAsRgb()
    {
        var layout = MakePlaceLayout.Parse(Sample);
        Assert.Equal("A1B2C3", layout.Entries[0].Color);
        Assert.Null(layout.Entries[1].Color);
    }

    [Fact]
    public void SkipsEntriesWithoutLocationWithWarning()
    {
        var layout = MakePlaceLayout.Parse("""{ "interiorScale": 1, "interiorFurniture": [ { "name": "Broken", "itemId": 1 } ] }""");
        Assert.Empty(layout.Entries);
        Assert.Single(layout.Warnings);
    }

    [Fact]
    public void InvalidScaleFallsBackToOne()
    {
        var layout = MakePlaceLayout.Parse("""{ "interiorScale": 0, "interiorFurniture": [ { "name": "A", "itemId": 1, "transform": { "location": [1, 2, 3] } } ] }""");
        Assert.Equal(new System.Numerics.Vector3(1, 3, 2), layout.Entries[0].Position);
        Assert.Single(layout.Warnings);
    }
}
