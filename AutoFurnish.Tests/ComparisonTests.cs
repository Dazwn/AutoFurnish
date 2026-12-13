using System.Collections.Generic;
using AutoFurnish.Layout;
using Xunit;

namespace AutoFurnish.Tests;

public class ComparisonTests
{
    private static List<ComparisonRow> Run(int needed, OwnedCounts owned)
    {
        var req = new List<(uint, string)>();
        for (var i = 0; i < needed; i++) req.Add((1u, "Chair"));
        return Comparison.Compare(req, _ => owned);
    }

    [Fact]
    public void AllPlaced()
    {
        var row = Assert.Single(Run(2, new OwnedCounts(3, 5, 5)));
        Assert.Equal(ItemStatus.Placed, row.Status);
        Assert.Equal(0, row.FromStoreroom);
        Assert.Equal(1, row.ExtraPlaced);
    }

    [Fact]
    public void TakesStoreroomBeforeInventory()
    {
        var row = Assert.Single(Run(5, new OwnedCounts(1, 2, 4)));
        Assert.Equal(ItemStatus.Ready, row.Status);
        Assert.Equal(2, row.FromStoreroom);
        Assert.Equal(2, row.FromInventory);
        Assert.Equal(0, row.Missing);
    }

    [Fact]
    public void Partial()
    {
        var row = Assert.Single(Run(4, new OwnedCounts(0, 1, 1)));
        Assert.Equal(ItemStatus.Partial, row.Status);
        Assert.Equal(2, row.Missing);
    }

    [Fact]
    public void Missing()
    {
        var row = Assert.Single(Run(2, new OwnedCounts(0, 0, 0)));
        Assert.Equal(ItemStatus.Missing, row.Status);
        Assert.Equal(2, row.Missing);
    }

    [Fact]
    public void GroupsByItemId()
    {
        var rows = Comparison.Compare(new[] { (1u, "A"), (2u, "B"), (1u, "A") }, _ => new OwnedCounts(0, 0, 0));
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.ItemId == 1 && r.Needed == 2);
    }
}
