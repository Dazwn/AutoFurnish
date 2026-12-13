using System.Collections.Generic;
using System.Linq;
using AutoFurnish.Layout;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace AutoFurnish.Services;

public sealed class LayoutPlan
{
    public IndoorFloor Floor { get; init; }
    public bool IsApartment { get; init; }
    public List<PlaceRequest> Requests { get; } = new();
    /// <summary>Layout entries on this floor that aren't placed yet.</summary>
    public int MissingOnFloor { get; set; }
    /// <summary>...of which the item isn't in your bags (storeroom or not owned).</summary>
    public int NotInBags { get; set; }
    /// <summary>Unplaced layout entries on other floors.</summary>
    public int OnOtherFloors { get; set; }
}

/// <summary>Works out which layout entries on the current floor still need placing and can come from your bags.</summary>
public sealed unsafe class LayoutPlanner
{
    private readonly FurnitureCatalog catalog;
    private readonly LayoutService layouts;

    public LayoutPlanner(FurnitureCatalog catalog, LayoutService layouts)
    {
        this.catalog = catalog;
        this.layouts = layouts;
    }

    private LayoutPlan? cached;
    private System.DateTime cachedAt;

    /// <summary>Null when not inside a house. Recomputed at most once a second. Must run on the game thread.</summary>
    public LayoutPlan? Plan()
    {
        if (System.DateTime.UtcNow - cachedAt < System.TimeSpan.FromSeconds(1)) return cached;
        cachedAt = System.DateTime.UtcNow;
        cached = Compute();
        return cached;
    }

    private LayoutPlan? Compute()
    {
        var hm = HousingManager.Instance();
        if (hm == null || hm->IndoorTerritory == null || !layouts.HasLayout) return null;
        var it = hm->IndoorTerritory;

        var size = HouseSizeCode();
        var isApartment = size == "1i4";
        var hasUpper = size is "1i2" or "1i3";
        var floor = it->CurrentFloor switch { 1 => IndoorFloor.Upstairs, 10 => IndoorFloor.Basement, _ => IndoorFloor.Ground };

        // What's already in the house.
        var placed = new List<PlacedObject>();
        foreach (var p in it->FurnitureManager.ObjectManager.ObjectArray.Objects)
        {
            var obj = p.Value;
            if (obj == null) continue;
            var itemId = catalog.ItemForFurnitureRow(obj->BaseId);
            if (itemId != 0) placed.Add(new PlacedObject(itemId, obj->Position));
        }

        var wanted = layouts.ItemsFor(LayoutScope.Interior).Where(i => i.Resolved).ToList();
        var unmatched = LayoutMatcher.Unmatched(wanted.Select(w => (w.ItemId, w.Entry.Position)).ToList(), placed);

        var plan = new LayoutPlan { Floor = floor, IsApartment = isApartment };
        var bagCounts = BagCounts();

        // Floor items first, tabletop/wall-mounted items afterwards so their surface exists.
        foreach (var item in unmatched.Select(i => wanted[i]).OrderBy(w => w.PlaceLast))
        {
            if (!isApartment && LayoutMatcher.FloorOf(item.Entry.Position.Y, hasUpper) != floor)
            {
                plan.OnOtherFloors++;
                continue;
            }

            plan.MissingOnFloor++;
            if (bagCounts.GetValueOrDefault(item.ItemId) <= 0)
            {
                plan.NotInBags++;
                continue;
            }

            bagCounts[item.ItemId]--;
            plan.Requests.Add(new PlaceRequest(item.ItemId, item.DisplayName, item.Entry.Position, item.Entry.Yaw));
        }

        return plan;
    }

    private static Dictionary<uint, int> BagCounts()
    {
        var counts = new Dictionary<uint, int>();
        var im = InventoryManager.Instance();
        if (im == null) return counts;
        foreach (var t in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 })
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var id = c->GetInventorySlot(i)->ItemId;
                if (id != 0) counts[id] = counts.GetValueOrDefault(id) + 1;
            }
        }
        return counts;
    }

    /// <summary>"1i1" small, "1i2" medium, "1i3" large, "1i4" apartment (same trick as MakePlace).</summary>
    private static string HouseSizeCode()
    {
        if (!Plugin.DataManager.GetExcelSheet<TerritoryType>().TryGetRow(Plugin.ClientState.TerritoryType, out var row)) return "";
        var name = row.Name.ExtractText();
        return name.Length >= 4 ? name.Substring(1, 3) : "";
    }
}
