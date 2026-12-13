using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AutoFurnish.Layout;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Plugin.Services;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AutoFurnish.Services;

public enum PlacePhase { Idle, Running, Paused }

/// <summary>One item to place. Position null = random spot around the player (retried on rejection).</summary>
public sealed record PlaceRequest(uint ItemId, string Name, Vector3? Position, float? Yaw);

/// <summary>
/// Places items from your bags, one at a time, using the same steps the Recorder captured for a manual placement:
/// inventory context menu "Place" → optional "can no longer be sold" Yes/No → game enters Place mode with the
/// item on the cursor → we set position/rotation on it and call the game's PlaceItem (= your click).
/// Used both for "random spots around you" and for "exact positions from a layout".
/// </summary>
public sealed unsafe class PlacementService : IDisposable
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PlaceTimeout = TimeSpan.FromSeconds(4);
    private const int PositionAttempts = 5;
    private const int MaxConsecutiveFailures = 3;
    private const uint WallMountedCategory = 79;

    private static readonly InventoryType[] Bags =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    private readonly Configuration config;
    private readonly ActionLog log;
    private readonly FurnitureCatalog catalog;
    private readonly Random rng = new();

    private uint territory;
    private DateTime nextActionAt;
    private int consecutiveFailures;
    private readonly Queue<PlaceRequest> queue = new();
    private int skipped;
    private string label = "";
    private readonly List<(GameInventoryType Container, uint Slot, uint ItemId, GameInventoryEvent Type)> events = new();

    private Step step = Step.None;
    private DateTime stepSince;
    private PlaceRequest? current;
    private (InventoryType Container, int Slot) source;
    private int positionAttempt;
    private bool confirmedSale;

    private enum Step { None, WaitMenu, WaitPlaceMode, WaitPlaced }

    public sealed record BagItem(InventoryType Container, int Slot, uint ItemId, string Name);

    public PlacementService(Configuration config, ActionLog log, FurnitureCatalog catalog)
    {
        this.config = config;
        this.log = log;
        this.catalog = catalog;
    }

    public PlacePhase Phase { get; private set; } = PlacePhase.Idle;
    public bool Running => Phase != PlacePhase.Idle;
    public int Placed { get; private set; }
    public int Remaining => queue.Count + (current != null && step != Step.None ? 1 : 0);
    public string Label => label;
    public string Status { get; private set; } = "";
    public bool WindowOpen { get; set; }

    /// <summary>Scatter radius around the player, in yalms.</summary>
    public float Radius { get; set; } = 4f;

    // ---------------- read-only helpers ----------------

    /// <summary>Indoor furnishings in your bags that can go on the floor (wall-mounted items are left out).</summary>
    public List<BagItem> EligibleItems()
    {
        var list = new List<BagItem>();
        var im = InventoryManager.Instance();
        if (im == null) return list;
        foreach (var t in Bags)
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var slot = c->GetInventorySlot(i);
                if (slot == null || slot->ItemId == 0) continue;
                if (!catalog.IsFurniture(slot->ItemId, LayoutScope.Interior)) continue;
                if (catalog.ItemUICategory(slot->ItemId) == WallMountedCategory) continue;
                list.Add(new BagItem(t, i, slot->ItemId, catalog.GetName(slot->ItemId)));
            }
        }
        return list;
    }

    public int WallMountedInBags()
    {
        var count = 0;
        var im = InventoryManager.Instance();
        if (im == null) return 0;
        foreach (var t in Bags)
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var id = c->GetInventorySlot(i)->ItemId;
                if (id != 0 && catalog.IsFurniture(id, LayoutScope.Interior) && catalog.ItemUICategory(id) == WallMountedCategory) count++;
            }
        }
        return count;
    }

    public string? CheckPreconditions()
    {
        if (!Plugin.ClientState.IsLoggedIn) return "Not logged in.";
        var loc = InventoryService.GetLocation(out var perms);
        if (loc != HouseLocation.Indoors) return "Go inside your house.";
        if (!perms) return "You don't have furnishing permissions in this house.";
        if (HousingState.Mode == HousingLayoutMode.None) return "Open the furnishing menu (Housing → Indoor Furnishings).";
        if (ClearHouseService.InventoryAddonId() == 0) return "Open your inventory window.";
        if (Plugin.ObjectTable.LocalPlayer == null) return "Player not available.";
        return null;
    }

    // ---------------- control ----------------

    /// <summary>Random spots around the player for every eligible bag item.</summary>
    public List<PlaceRequest> RandomRequests()
        => EligibleItems().Select(i => new PlaceRequest(i.ItemId, i.Name, null, null)).ToList();

    public void Start(IReadOnlyList<PlaceRequest> requests, string what)
    {
        if (Running) return;
        var problem = CheckPreconditions();
        if (problem != null) { Status = problem; log.Warning($"{what}: {problem}"); return; }

        if (config.DryRun)
        {
            log.Info($"[dry run] {what}: would place {requests.Count} item(s):");
            foreach (var r in requests)
                log.Info(r.Position is { } p
                    ? $"[dry run]   {r.Name} at ({p.X:0.##}, {p.Y:0.##}, {p.Z:0.##}), rotation {(r.Yaw ?? 0) * 180 / MathF.PI:0}°"
                    : $"[dry run]   {r.Name} at a random spot within {Radius:0.#} yalms");
            Status = $"Dry run: {requests.Count} item(s) listed in the log.";
            return;
        }

        if (!HousingFunctions.Resolve(log)) return;
        if (requests.Count == 0) { Status = "Nothing to place."; return; }

        territory = Plugin.ClientState.TerritoryType;
        label = what;
        Placed = 0;
        skipped = 0;
        consecutiveFailures = 0;
        queue.Clear();
        foreach (var r in requests) queue.Enqueue(r);
        current = null;
        step = Step.None;
        nextActionAt = DateTime.UtcNow;

        Plugin.GameInventory.InventoryChangedRaw += OnInventoryChanged;
        Plugin.ClientState.TerritoryChanged += OnTerritoryChanged;
        Plugin.Framework.Update += OnUpdate;
        Phase = PlacePhase.Running;
        log.Action($"{what} started: {requests.Count} item(s), delay {config.ActionDelayMs} ms.");
    }

    public void Pause()
    {
        if (Phase != PlacePhase.Running) return;
        Phase = PlacePhase.Paused;
        log.Info($"{label} paused.");
    }

    public void Resume()
    {
        if (Phase != PlacePhase.Paused) return;
        Phase = PlacePhase.Running;
        nextActionAt = DateTime.UtcNow.AddMilliseconds(config.ActionDelayMs);
        log.Info($"{label} resumed.");
    }

    public void Stop(string reason, bool error = false)
    {
        if (!Running) return;
        Plugin.GameInventory.InventoryChangedRaw -= OnInventoryChanged;
        Plugin.ClientState.TerritoryChanged -= OnTerritoryChanged;
        Plugin.Framework.Update -= OnUpdate;
        Phase = PlacePhase.Idle;
        var stuck = (step is Step.WaitPlaceMode or Step.WaitPlaced) && HousingState.Mode == HousingLayoutMode.Place;
        step = Step.None;
        Status = $"Stopped: {reason} Placed {Placed}." + (stuck ? " An item may still be on your cursor: press Esc / right-click to cancel it." : "");
        if (error) log.Error($"{label} stopped: {reason}");
        else log.Action($"{label} stopped: {reason}");
        if (stuck) log.Warning("An item may still be on your cursor: press Esc or right-click to cancel the placement.");
    }

    public void Dispose() => Stop("plugin unloaded.");

    private void OnTerritoryChanged(uint _) => Stop("zone changed.", true);

    private void OnInventoryChanged(IReadOnlyCollection<InventoryEventArgs> evts)
    {
        foreach (var e in evts)
            events.Add((e.Item.ContainerType, e.Item.InventorySlot, e.Item.ItemId, e.Type));
    }

    private void OnUpdate(IFramework _)
    {
        try { Tick(); }
        catch (Exception ex)
        {
            log.Error($"{label} crashed", ex);
            Stop("internal error, see log.", true);
        }
    }

    // ---------------- state machine ----------------

    private void Tick()
    {
        if (Phase == PlacePhase.Paused) return;
        if (!WindowOpen && step == Step.None) { Pause(); Status = "Paused because the AutoFurnish window was closed."; return; }
        if (Plugin.ClientState.TerritoryType != territory) { Stop("zone changed.", true); return; }
        var loc = InventoryService.GetLocation(out var perms);
        if (loc != HouseLocation.Indoors || !perms) { Stop("left the house or lost permissions.", true); return; }
        if (HousingState.Mode == HousingLayoutMode.None) { Stop("furnishing menu was closed.", true); return; }

        switch (step)
        {
            case Step.None: StartNext(); break;
            case Step.WaitMenu: WaitMenu(); break;
            case Step.WaitPlaceMode: WaitPlaceMode(); break;
            case Step.WaitPlaced: WaitPlaced(); break;
        }
    }

    private void StartNext()
    {
        if (DateTime.UtcNow < nextActionAt) return;
        if (CheckPreconditions() is { } problem) { Stop(problem, true); return; }

        if (queue.Count == 0)
        {
            current = null;
            Stop(skipped > 0 ? $"done, {skipped} item(s) could not be placed." : "done, everything placed.");
            return;
        }

        var next = queue.Dequeue();
        var slot = FindInBags(next.ItemId);
        if (slot == null)
        {
            log.Warning($"  {next.Name} is no longer in your bags, skipped.");
            skipped++;
            return;
        }

        var agent = AgentInventoryContext.Instance();
        if (agent == null) { Stop("inventory context agent not available.", true); return; }

        current = next;
        source = slot.Value;
        positionAttempt = 0;
        confirmedSale = false;
        log.Action($"Placing {next.Name} from {source.Container}[{source.Slot}] ({queue.Count} left after this).");
        events.Clear();
        agent->OpenForItemSlot(source.Container, source.Slot, 0, ClearHouseService.InventoryAddonId());
        Enter(Step.WaitMenu);
    }

    private void WaitMenu()
    {
        var addon = Plugin.GameGui.GetAddonByName("ContextMenu").Address;
        if (addon != 0 && ((AtkUnitBase*)addon)->IsVisible)
        {
            var menu = new AddonMaster.ContextMenu(addon);
            var entries = menu.Entries;
            var idx = Array.FindIndex(entries, e => catalog.PlaceMenuLabels.Contains(e.Text.Trim()));
            if (idx < 0 || !entries[idx].Enabled || !entries[idx].Select())
            {
                var options = string.Join(", ", entries.Select(e => $"\"{e.Text}\""));
                ((AtkUnitBase*)addon)->Close(true);
                Fail($"no usable \"Place\" entry in the menu ({options})");
                return;
            }
            Enter(Step.WaitPlaceMode);
            return;
        }
        if (Waited > StepTimeout) Fail("the item's context menu did not open");
    }

    private void WaitPlaceMode()
    {
        // "Once placed, the item can no longer be put up for sale..." appears for some items.
        var yesnoAddr = Plugin.GameGui.GetAddonByName("SelectYesno").Address;
        if (yesnoAddr != 0 && ((AtkUnitBase*)yesnoAddr)->IsVisible && !confirmedSale)
        {
            confirmedSale = true;
            var yesno = new AddonMaster.SelectYesno(yesnoAddr);
            log.Info($"  confirming: \"{yesno.Text}\"");
            yesno.Yes();
            stepSince = DateTime.UtcNow;
            return;
        }

        var hs = HousingState.Get();
        if (hs != null && hs->Mode == HousingLayoutMode.Place && hs->ActiveItem != 0 && TemporaryItemId() == current!.ItemId)
        {
            Drop();
            return;
        }
        if (Waited > StepTimeout) Fail("the game did not start placing the item");
    }

    private void Drop()
    {
        var hs = HousingState.Get();
        var player = Plugin.ObjectTable.LocalPlayer;
        if (hs == null || hs->ActiveItem == 0 || player == null) { Stop("placement state lost.", true); return; }

        Vector3 pos;
        float yaw;
        if (current!.Position is { } fixedPos)
        {
            pos = fixedPos;
            yaw = current.Yaw ?? 0;
        }
        else
        {
            var angle = rng.NextSingle() * MathF.Tau;
            var dist = MathF.Sqrt(rng.NextSingle()) * Radius; // uniform over the disk
            pos = player.Position + new Vector3(MathF.Cos(angle) * dist, 0, MathF.Sin(angle) * dist);
            yaw = current.Yaw ?? rng.NextSingle() * MathF.Tau;
        }

        // Same as MakePlace: write the active item's transform, then commit like a click does.
        *(Vector3*)(hs->ActiveItem + 0x50) = pos;
        *(Quaternion*)(hs->ActiveItem + 0x60) = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        positionAttempt++;
        events.Clear();
        HousingFunctions.PlaceItem((nint)hs);
        log.Info($"  dropping at ({pos.X:0.##}, {pos.Y:0.##}, {pos.Z:0.##}), rotation {yaw * 180 / MathF.PI:0}°, attempt {positionAttempt}.");
        Enter(Step.WaitPlaced);
    }

    private void WaitPlaced()
    {
        var item = current!;
        var added = events.Any(e => e.Type == GameInventoryEvent.Added && ClearHouseService.IsPlacedContainer(e.Container) && e.ItemId == item.ItemId);
        if (added)
        {
            Placed++;
            consecutiveFailures = 0;
            log.Info($"  → {item.Name} placed.");
            step = Step.None;
            nextActionAt = DateTime.UtcNow.AddMilliseconds(config.ActionDelayMs);
            return;
        }

        if (Waited < PlaceTimeout) return;

        // Not accepted. Random spots: try another one while the item is still on the cursor.
        var hs = HousingState.Get();
        var onCursor = hs != null && hs->Mode == HousingLayoutMode.Place && TemporaryItemId() == item.ItemId;
        if (onCursor && item.Position == null && positionAttempt < PositionAttempts)
        {
            Drop();
            return;
        }
        if (onCursor)
        {
            Stop(item.Position == null
                ? $"the game didn't accept {item.Name} at {PositionAttempts} random spots (house full, or too cramped here?)."
                : $"the game didn't accept {item.Name} at its layout position (blocked, or outside the allowed area?).", true);
            return;
        }
        Fail("no confirmation that the item was placed");
    }

    // ---------------- helpers ----------------

    private TimeSpan Waited => DateTime.UtcNow - stepSince;

    private void Enter(Step s)
    {
        step = s;
        stepSince = DateTime.UtcNow;
    }

    private void Fail(string why)
    {
        log.Warning($"  → skipped {current?.Name}: {why}.");
        skipped++;
        step = Step.None;
        nextActionAt = DateTime.UtcNow.AddMilliseconds(config.ActionDelayMs);
        if (++consecutiveFailures >= MaxConsecutiveFailures)
            Stop($"{MaxConsecutiveFailures} items in a row failed.", true);
    }

    private static (InventoryType Container, int Slot)? FindInBags(uint itemId)
    {
        var im = InventoryManager.Instance();
        if (im == null) return null;
        foreach (var t in Bags)
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
                if (c->GetInventorySlot(i)->ItemId == itemId) return (t, i);
        }
        return null;
    }

    private static uint TemporaryItemId()
    {
        var hm = HousingManager.Instance();
        if (hm == null || hm->IndoorTerritory == null) return 0;
        var inv = hm->IndoorTerritory->TemporaryObject.InventoryItem;
        return inv == null ? 0 : inv->ItemId;
    }
}
