using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoFurnish.Layout;

public enum ItemStatus
{
    /// <summary>Enough copies already placed.</summary>
    Placed,
    /// <summary>Missing copies are all available in storeroom/inventory.</summary>
    Ready,
    /// <summary>Some copies available, some not owned.</summary>
    Partial,
    /// <summary>Nothing available to place.</summary>
    Missing,
}

/// <summary>How many copies of an item exist in each location.</summary>
public sealed record OwnedCounts(int Placed, int Storeroom, int Inventory);

public sealed record ComparisonRow(
    uint ItemId,
    string Name,
    int Needed,
    int Placed,
    int Storeroom,
    int Inventory,
    int FromStoreroom,
    int FromInventory,
    int Missing,
    int ExtraPlaced,
    ItemStatus Status);

public static class Comparison
{
    /// <summary>
    /// Compares required item counts against what is owned. Missing copies are taken from the
    /// storeroom first (that is what the storeroom is for), then from the inventory.
    /// </summary>
    public static List<ComparisonRow> Compare(
        IEnumerable<(uint ItemId, string Name)> required,
        Func<uint, OwnedCounts> owned)
    {
        var rows = new List<ComparisonRow>();
        foreach (var group in required.GroupBy(r => r.ItemId))
        {
            var needed = group.Count();
            var have = owned(group.Key);

            var stillNeeded = Math.Max(0, needed - have.Placed);
            var fromStore = Math.Min(stillNeeded, have.Storeroom);
            stillNeeded -= fromStore;
            var fromInv = Math.Min(stillNeeded, have.Inventory);
            stillNeeded -= fromInv;

            var status = needed <= have.Placed ? ItemStatus.Placed
                : stillNeeded == 0 ? ItemStatus.Ready
                : fromStore + fromInv > 0 ? ItemStatus.Partial
                : ItemStatus.Missing;

            rows.Add(new ComparisonRow(
                group.Key, group.First().Name, needed,
                have.Placed, have.Storeroom, have.Inventory,
                fromStore, fromInv, stillNeeded,
                Math.Max(0, have.Placed - needed), status));
        }

        return rows.OrderBy(r => r.Status).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
