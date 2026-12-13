using System.Collections.Generic;
using AutoFurnish.Layout;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AutoFurnish.Services;

public enum HouseLocation { NotInHousing, Indoors, Outdoors }

public sealed class InventorySnapshot
{
    public HouseLocation Location { get; init; }
    public bool HasPermissions { get; init; }
    public LayoutScope Scope { get; init; }
    public bool PlacedLoaded { get; init; }
    public bool StoreroomLoaded { get; init; }
    public Dictionary<uint, int> Placed { get; } = new();
    public Dictionary<uint, int> Storeroom { get; } = new();
    public Dictionary<uint, int> Inventory { get; } = new();

    public OwnedCounts Get(uint itemId) => new(
        Placed.GetValueOrDefault(itemId),
        Storeroom.GetValueOrDefault(itemId),
        Inventory.GetValueOrDefault(itemId));
}

/// <summary>Read-only scan of the player's bags, the housing storeroom and placed furniture.</summary>
public sealed unsafe class InventoryService
{
    private static readonly InventoryType[] Bags =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    private static readonly InventoryType[] InteriorPlaced =
    [
        InventoryType.HousingInteriorPlacedItems1, InventoryType.HousingInteriorPlacedItems2,
        InventoryType.HousingInteriorPlacedItems3, InventoryType.HousingInteriorPlacedItems4,
        InventoryType.HousingInteriorPlacedItems5, InventoryType.HousingInteriorPlacedItems6,
        InventoryType.HousingInteriorPlacedItems7, InventoryType.HousingInteriorPlacedItems8,
        InventoryType.HousingInteriorPlacedItems9, InventoryType.HousingInteriorPlacedItems10,
        InventoryType.HousingInteriorPlacedItems11, InventoryType.HousingInteriorPlacedItems12,
    ];

    private static readonly InventoryType[] InteriorStoreroom =
    [
        InventoryType.HousingInteriorStoreroom1, InventoryType.HousingInteriorStoreroom2,
        InventoryType.HousingInteriorStoreroom3, InventoryType.HousingInteriorStoreroom4,
        InventoryType.HousingInteriorStoreroom5, InventoryType.HousingInteriorStoreroom6,
        InventoryType.HousingInteriorStoreroom7, InventoryType.HousingInteriorStoreroom8,
        InventoryType.HousingInteriorStoreroom9, InventoryType.HousingInteriorStoreroom10,
        InventoryType.HousingInteriorStoreroom11,
    ];

    private static readonly InventoryType[] ExteriorPlaced =
        [InventoryType.HousingExteriorPlacedItems, InventoryType.HousingExteriorPlacedItems2];

    private static readonly InventoryType[] ExteriorStoreroom =
        [InventoryType.HousingExteriorStoreroom, InventoryType.HousingExteriorStoreroom2];

    public static HouseLocation GetLocation(out bool hasPermissions)
    {
        hasPermissions = false;
        var hm = HousingManager.Instance();
        if (hm == null || hm->CurrentTerritory == null) return HouseLocation.NotInHousing;
        hasPermissions = hm->HasHousePermissions();
        if (hm->IsInside()) return HouseLocation.Indoors;
        if (hm->IsOutside()) return HouseLocation.Outdoors;
        return HouseLocation.NotInHousing;
    }

    /// <summary>Must be called on the framework thread.</summary>
    public InventorySnapshot Scan(LayoutScope scope)
    {
        var location = GetLocation(out var perms);
        var placedTypes = scope == LayoutScope.Interior ? InteriorPlaced : ExteriorPlaced;
        var storeTypes = scope == LayoutScope.Interior ? InteriorStoreroom : ExteriorStoreroom;

        // Housing containers can keep data from an earlier visit, so only trust them while we are
        // actually in the matching part of a house.
        var housingValid = scope == LayoutScope.Interior
            ? location == HouseLocation.Indoors
            : location == HouseLocation.Outdoors;

        var snap = new InventorySnapshot
        {
            Location = location,
            HasPermissions = perms,
            Scope = scope,
            PlacedLoaded = housingValid && AnyLoaded(placedTypes),
            StoreroomLoaded = housingValid && AnyLoaded(storeTypes),
        };

        Count(Bags, snap.Inventory);
        if (housingValid)
        {
            Count(placedTypes, snap.Placed);
            Count(storeTypes, snap.Storeroom);
        }
        return snap;
    }

    private static bool AnyLoaded(InventoryType[] types)
    {
        var im = InventoryManager.Instance();
        if (im == null) return false;
        foreach (var t in types)
        {
            var c = im->GetInventoryContainer(t);
            if (c != null && c->IsLoaded) return true;
        }
        return false;
    }

    private static void Count(InventoryType[] types, Dictionary<uint, int> into)
    {
        var im = InventoryManager.Instance();
        if (im == null) return;
        foreach (var t in types)
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var slot = c->GetInventorySlot(i);
                if (slot == null || slot->ItemId == 0) continue;
                var qty = slot->Quantity > 0 ? slot->Quantity : 1;
                into[slot->ItemId] = into.GetValueOrDefault(slot->ItemId) + qty;
            }
        }
    }
}
