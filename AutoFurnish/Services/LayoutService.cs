using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AutoFurnish.Layout;

namespace AutoFurnish.Services;

/// <summary>A layout entry matched to a game item.</summary>
public sealed record LayoutItem(LayoutEntry Entry, uint ItemId, string DisplayName, byte StainId, bool PlaceLast)
{
    public bool Resolved => ItemId != 0;
}

public sealed class LayoutService
{
    private readonly FurnitureCatalog catalog;
    private readonly ActionLog log;

    public LayoutService(FurnitureCatalog catalog, ActionLog log)
    {
        this.catalog = catalog;
        this.log = log;
    }

    public string? LoadedPath { get; private set; }
    public string HouseSize { get; private set; } = "";
    public IReadOnlyList<LayoutItem> Items { get; private set; } = Array.Empty<LayoutItem>();
    public IReadOnlyList<string> Warnings { get; private set; } = Array.Empty<string>();

    public bool HasLayout => LoadedPath != null;

    public IEnumerable<LayoutItem> ItemsFor(LayoutScope scope) => Items.Where(i => i.Entry.Scope == scope);

    public bool Load(string path)
    {
        try
        {
            var parsed = MakePlaceLayout.Parse(File.ReadAllText(path));
            var warnings = new List<string>(parsed.Warnings);
            var items = new List<LayoutItem>(parsed.Entries.Count);

            foreach (var e in parsed.Entries)
            {
                var id = catalog.Resolve(e);
                if (id == 0)
                {
                    warnings.Add($"Unknown {e.Scope.ToString().ToLowerInvariant()} item '{e.Name}' (id {e.ItemId}), ignored.");
                    items.Add(new LayoutItem(e, 0, e.Name, 0, false));
                    continue;
                }

                items.Add(new LayoutItem(e, id, catalog.GetName(id), catalog.ClosestStain(e.Color),
                    e.ParentIndex >= 0 || catalog.IsTabletopOrWallMounted(id)));
            }

            LoadedPath = path;
            HouseSize = parsed.HouseSize;
            Items = items;
            Warnings = warnings;

            log.Info($"Loaded layout '{Path.GetFileName(path)}': {items.Count(i => i.Resolved)} items " +
                     $"({items.Count(i => i.Resolved && i.Entry.Scope == LayoutScope.Interior)} interior, " +
                     $"{items.Count(i => i.Resolved && i.Entry.Scope == LayoutScope.Exterior)} exterior), {warnings.Count} warnings.");
            foreach (var w in warnings) log.Warning(w);
            return true;
        }
        catch (Exception ex)
        {
            log.Error($"Could not load layout '{path}'", ex);
            return false;
        }
    }
}
