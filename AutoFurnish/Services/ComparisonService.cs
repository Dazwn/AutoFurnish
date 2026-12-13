using System;
using System.Collections.Generic;
using System.Linq;
using AutoFurnish.Layout;

namespace AutoFurnish.Services;

public enum ScopeMode { Auto, Interior, Exterior }

/// <summary>Keeps the latest inventory snapshot and comparison rows for the loaded layout.</summary>
public sealed class ComparisonService : IDisposable
{
    private readonly LayoutService layouts;
    private readonly InventoryService inventory;
    private DateTime nextAutoRefresh = DateTime.MinValue;

    public ComparisonService(LayoutService layouts, InventoryService inventory)
    {
        this.layouts = layouts;
        this.inventory = inventory;
        Plugin.Framework.Update += OnUpdate;
    }

    public ScopeMode ScopeMode { get; set; } = ScopeMode.Auto;
    public bool AutoRefresh { get; set; } = true;
    public InventorySnapshot? Snapshot { get; private set; }
    public IReadOnlyList<ComparisonRow> Rows { get; private set; } = Array.Empty<ComparisonRow>();

    /// <summary>Set by the main window so we only scan while someone is looking.</summary>
    public bool WindowOpen { get; set; }

    public void Dispose() => Plugin.Framework.Update -= OnUpdate;

    /// <summary>Requests a rescan on the next framework tick.</summary>
    public void RequestRefresh() => nextAutoRefresh = DateTime.MinValue;

    private void OnUpdate(Dalamud.Plugin.Services.IFramework _)
    {
        if (!WindowOpen || !layouts.HasLayout) return;
        if (DateTime.UtcNow < nextAutoRefresh) return;
        nextAutoRefresh = AutoRefresh ? DateTime.UtcNow.AddSeconds(2) : DateTime.MaxValue;
        Refresh();
    }

    private void Refresh()
    {
        var location = InventoryService.GetLocation(out _);
        var scope = ScopeMode switch
        {
            ScopeMode.Interior => LayoutScope.Interior,
            ScopeMode.Exterior => LayoutScope.Exterior,
            _ => location == HouseLocation.Outdoors ? LayoutScope.Exterior : LayoutScope.Interior,
        };

        var snap = inventory.Scan(scope);
        var required = layouts.ItemsFor(scope).Where(i => i.Resolved).Select(i => (i.ItemId, i.DisplayName));
        Rows = Comparison.Compare(required, snap.Get);
        Snapshot = snap;
    }
}
