using System;
using System.Collections.Generic;
using System.Globalization;
using AutoFurnish.Layout;
using Dalamud.Game;
using Lumina.Excel.Sheets;

namespace AutoFurnish.Services;

/// <summary>Lookup tables built once from the game's Excel sheets.</summary>
public sealed class FurnitureCatalog
{
    private readonly HashSet<uint> interiorItems = new();
    private readonly Dictionary<uint, uint> itemByFurnitureRow = new();
    private readonly HashSet<uint> exteriorItems = new();
    private readonly Dictionary<string, uint> interiorByEnglishName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, uint> exteriorByEnglishName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, uint> interiorByClientName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, uint> exteriorByClientName = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(uint Rgb, uint StainId)> housingStains = new();

    /// <summary>Client-language texts of the inventory context-menu entry "Place".</summary>
    public HashSet<string> PlaceMenuLabels { get; } = new(StringComparer.OrdinalIgnoreCase);

    public FurnitureCatalog()
    {
        var english = Plugin.DataManager.GetExcelSheet<Item>(ClientLanguage.English);
        var client = Plugin.DataManager.GetExcelSheet<Item>();

        foreach (var row in Plugin.DataManager.GetExcelSheet<HousingFurniture>())
        {
            if (row.Item.RowId != 0) itemByFurnitureRow[row.RowId] = row.Item.RowId;
            Register(row.Item.RowId, interiorItems, interiorByEnglishName, interiorByClientName);
        }
        foreach (var row in Plugin.DataManager.GetExcelSheet<HousingYardObject>())
            Register(row.Item.RowId, exteriorItems, exteriorByEnglishName, exteriorByClientName);

        foreach (var stain in Plugin.DataManager.GetExcelSheet<Stain>())
            if (stain.IsHousingApplicable)
                housingStains.Add((stain.Color & 0xFFFFFF, stain.RowId));

        // The "Place" context-menu label comes from the Addon sheet; find it by its English text so
        // the same rows give the label in the client's language.
        var addonEn = Plugin.DataManager.GetExcelSheet<Addon>(ClientLanguage.English);
        var addonLocal = Plugin.DataManager.GetExcelSheet<Addon>();
        foreach (var row in addonEn)
            if (row.Text.ExtractText() == "Place" && addonLocal.TryGetRow(row.RowId, out var local))
                PlaceMenuLabels.Add(local.Text.ExtractText());
        if (PlaceMenuLabels.Count == 0) PlaceMenuLabels.Add("Place");

        void Register(uint itemId, HashSet<uint> ids, Dictionary<string, uint> en, Dictionary<string, uint> local)
        {
            if (itemId == 0 || !ids.Add(itemId)) return;
            if (english.TryGetRow(itemId, out var e)) en.TryAdd(e.Name.ExtractText(), itemId);
            if (client.TryGetRow(itemId, out var c)) local.TryAdd(c.Name.ExtractText(), itemId);
        }
    }

    /// <summary>Item id for a placed indoor object's HousingFurniture row (GameObject.BaseId), 0 if unknown.</summary>
    public uint ItemForFurnitureRow(uint row) => itemByFurnitureRow.GetValueOrDefault(row);

    public bool IsFurniture(uint itemId, LayoutScope scope)
        => (scope == LayoutScope.Interior ? interiorItems : exteriorItems).Contains(itemId);

    /// <summary>
    /// Finds the item for a layout entry. Prefers the item id (language independent); falls back to the
    /// name, first English (Re:MakePlace writes English names) then the client language.
    /// </summary>
    public uint Resolve(LayoutEntry entry)
    {
        if (IsFurniture(entry.ItemId, entry.Scope)) return entry.ItemId;
        var (en, local) = entry.Scope == LayoutScope.Interior
            ? (interiorByEnglishName, interiorByClientName)
            : (exteriorByEnglishName, exteriorByClientName);
        if (en.TryGetValue(entry.Name, out var id)) return id;
        if (local.TryGetValue(entry.Name, out id)) return id;
        return 0;
    }

    public string GetName(uint itemId)
        => Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var row) ? row.Name.ExtractText() : $"#{itemId}";

    public uint ItemUICategory(uint itemId)
        => Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var row) ? row.ItemUICategory.RowId : 0;

    /// <summary>Tabletop (ItemUICategory 78) and wall-mounted (79) items are placed after the rest.</summary>
    public bool IsTabletopOrWallMounted(uint itemId)
        => Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var row)
           && row.ItemUICategory.RowId is 78 or 79;

    /// <summary>Closest housing dye to an "RRGGBB" colour (same approach as MakePlace), 0 = undyed.</summary>
    public byte ClosestStain(string? hex)
    {
        if (hex == null || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return 0;

        var best = 0u;
        var bestDist = int.MaxValue;
        foreach (var (stainRgb, id) in housingStains)
        {
            var dr = (int)((rgb >> 16) & 0xFF) - (int)((stainRgb >> 16) & 0xFF);
            var dg = (int)((rgb >> 8) & 0xFF) - (int)((stainRgb >> 8) & 0xFF);
            var db = (int)(rgb & 0xFF) - (int)(stainRgb & 0xFF);
            var dist = dr * dr + dg * dg + db * db;
            if (dist < bestDist) { bestDist = dist; best = id; }
        }
        return (byte)best;
    }
}
