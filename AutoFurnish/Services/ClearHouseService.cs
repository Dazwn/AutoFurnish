using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using ECommons.Automation;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AutoFurnish.Services;

public enum ClearPhase { Idle, PickingUp, Discarding, Paused }

/// <summary>
/// Picks up every placed indoor item (furnishing Store mode, like clicking each item) and, if asked,
/// discards the items it picked up. Only slots this service itself filled are ever discarded.
/// One action per step, re-checking the game state before each one; stops on anything unexpected.
/// </summary>
public sealed unsafe class ClearHouseService : IDisposable
{
    // Same function MakePlace/ReMakePlace call to select a housing item (what a mouse click does).
    private const string SelectItemSig = "48 85 D2 0F 84 ?? ?? ?? ?? 53 41 56 48 83 EC ?? 48 89 6C 24";
    private delegate void SelectItemDelegate(nint housingStruct, nint item);

    private static readonly TimeSpan PickupTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DiscardTimeout = TimeSpan.FromSeconds(4);
    private const int MaxConsecutiveFailures = 5;

    private readonly Configuration config;
    private readonly ActionLog log;
    private readonly FurnitureCatalog catalog;
    private SelectItemDelegate? selectItem;
    private bool sigResolved;

    // Run state.
    private ClearPhase phaseBeforePause;
    private bool discard;
    private uint territory;
    private DateTime nextActionAt;
    private int consecutiveFailures;
    private bool retriedSkipped;
    private readonly HashSet<nint> skippedObjects = new();
    private readonly Queue<PickedItem> toDiscard = new();

    // Waiting for the result of the last action.
    private Pending pending = Pending.None;
    private DateTime pendingSince;
    private nint pendingObject;
    private PickedItem? pendingDiscard;
    private readonly List<(GameInventoryType Container, uint Slot, uint ItemId, GameInventoryEvent Type)> events = new();

    private enum Pending { None, Pickup, DiscardDialog, DiscardDone }

    private sealed record PickedItem(GameInventoryType Container, uint Slot, uint ItemId);

    public ClearHouseService(Configuration config, ActionLog log, FurnitureCatalog catalog)
    {
        this.config = config;
        this.log = log;
        this.catalog = catalog;
    }

    public ClearPhase Phase { get; private set; } = ClearPhase.Idle;
    public bool Running => Phase != ClearPhase.Idle;
    public int PickedUp { get; private set; }
    public int Discarded { get; private set; }
    public int PendingDiscard => toDiscard.Count;
    public string Status { get; private set; } = "";

    /// <summary>The main window sets this; the run pauses whenever the window is closed.</summary>
    public bool WindowOpen { get; set; }

    // ---------------- read-only helpers used by the UI ----------------

    public static int FreeBagSlots()
    {
        var im = InventoryManager.Instance();
        if (im == null) return 0;
        var free = 0;
        foreach (var t in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 })
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
                if (c->GetInventorySlot(i)->ItemId == 0) free++;
        }
        return free;
    }

    /// <summary>Placed indoor objects currently loaded: (object address, layout instance, name).</summary>
    public static List<(nint Object, nint Item, string Name)> PlacedObjects()
    {
        var result = new List<(nint, nint, string)>();
        var hm = HousingManager.Instance();
        if (hm == null || hm->IndoorTerritory == null) return result;
        foreach (var p in hm->IndoorTerritory->FurnitureManager.ObjectManager.ObjectArray.Objects)
        {
            var obj = p.Value;
            if (obj == null || obj->SharedGroupLayoutInstance == null) continue;
            result.Add(((nint)obj, (nint)obj->SharedGroupLayoutInstance, obj->NameString));
        }
        return result;
    }

    /// <summary>Why a run can't start/continue right now, or null if it can.</summary>
    public string? CheckPreconditions()
    {
        if (!Plugin.ClientState.IsLoggedIn) return "Not logged in.";
        var loc = InventoryService.GetLocation(out var perms);
        if (loc != HouseLocation.Indoors) return "Go inside your house (clearing the yard isn't supported yet).";
        if (!perms) return "You don't have furnishing permissions in this house.";
        if (HousingState.Mode != HousingLayoutMode.Store)
            return "Switch the furnishing menu to Store mode (Housing → Indoor Furnishings → Store).";
        return null;
    }

    // ---------------- control ----------------

    public void Start(bool discardItems)
    {
        if (Running) return;
        var problem = CheckPreconditions();
        if (problem != null) { log.Warning($"Clear house: {problem}"); Status = problem; return; }

        if (!ResolveSelectItem()) return;

        var objects = PlacedObjects();
        if (config.DryRun)
        {
            log.Info($"[dry run] Clear house would pick up {objects.Count} item(s){(discardItems ? " and discard them" : "")}:");
            foreach (var g in objects.GroupBy(o => o.Name).OrderBy(g => g.Key))
                log.Info($"[dry run]   {g.Count()}x {g.Key}");
            log.Info($"[dry run] Free bag slots: {FreeBagSlots()}. Nothing was changed.");
            Status = $"Dry run: {objects.Count} item(s) listed in the log.";
            return;
        }

        discard = discardItems;
        territory = Plugin.ClientState.TerritoryType;
        PickedUp = Discarded = 0;
        consecutiveFailures = 0;
        skippedObjects.Clear();
        retriedSkipped = false;
        toDiscard.Clear();
        pending = Pending.None;
        nextActionAt = DateTime.UtcNow;

        Plugin.GameInventory.InventoryChangedRaw += OnInventoryChanged;
        Plugin.ClientState.TerritoryChanged += OnTerritoryChanged;
        Plugin.Framework.Update += OnUpdate;

        Phase = ClearPhase.PickingUp;
        log.Action($"Clear house started: {objects.Count} item(s), discard={(discard ? "yes" : "no")}, delay {config.ActionDelayMs} ms.");
    }

    public void Pause()
    {
        if (Phase is ClearPhase.PickingUp or ClearPhase.Discarding)
        {
            phaseBeforePause = Phase;
            Phase = ClearPhase.Paused;
            log.Info("Clear house paused.");
        }
    }

    public void Resume()
    {
        if (Phase != ClearPhase.Paused) return;
        Phase = phaseBeforePause;
        nextActionAt = DateTime.UtcNow.AddMilliseconds(config.ActionDelayMs);
        log.Info("Clear house resumed.");
    }

    public void Stop(string reason, bool error = false)
    {
        if (!Running) return;
        Plugin.GameInventory.InventoryChangedRaw -= OnInventoryChanged;
        Plugin.ClientState.TerritoryChanged -= OnTerritoryChanged;
        Plugin.Framework.Update -= OnUpdate;
        Phase = ClearPhase.Idle;
        pending = Pending.None;
        Status = $"Stopped: {reason} Picked up {PickedUp}, discarded {Discarded}.";
        if (error) log.Error($"Clear house stopped: {reason}");
        else log.Action($"Clear house stopped: {reason}");
        log.Info($"Picked up {PickedUp}, discarded {Discarded}, {toDiscard.Count} picked-up item(s) left in bags.");
    }

    public void Dispose() => Stop("plugin unloaded.");

    // ---------------- event plumbing ----------------

    private void OnTerritoryChanged(uint _) => Stop("zone changed.", true);

    private void OnInventoryChanged(IReadOnlyCollection<InventoryEventArgs> evts)
    {
        foreach (var e in evts)
            events.Add((e.Item.ContainerType, e.Item.InventorySlot, e.Item.ItemId, e.Type));
    }

    private void OnUpdate(IFramework _)
    {
        try
        {
            Tick();
        }
        catch (Exception ex)
        {
            log.Error("Clear house crashed", ex);
            Stop("internal error, see log.", true);
        }
    }

    // ---------------- the state machine ----------------

    private void Tick()
    {
        if (Phase == ClearPhase.Paused) return;

        // Safety checks before anything else, every frame.
        if (!WindowOpen) { Pause(); Status = "Paused because the AutoFurnish window was closed."; return; }
        if (Plugin.ClientState.TerritoryType != territory) { Stop("zone changed.", true); return; }
        var problem = CheckPreconditions();
        if (problem != null) { Stop(problem, true); return; }

        if (pending != Pending.None) { CheckPending(); return; }
        if (DateTime.UtcNow < nextActionAt) return;

        if (Phase == ClearPhase.PickingUp) DoPickup();
        else if (Phase == ClearPhase.Discarding) DoDiscard();
    }

    private void DoPickup()
    {
        var objects = PlacedObjects().Where(o => !skippedObjects.Contains(o.Object)).ToList();
        var free = FreeBagSlots();

        // Items the game refused (e.g. a table with something on it) get one more try at the end.
        if (objects.Count == 0 && skippedObjects.Count > 0 && !retriedSkipped)
        {
            retriedSkipped = true;
            consecutiveFailures = 0;
            log.Info($"Retrying {skippedObjects.Count} skipped item(s).");
            skippedObjects.Clear();
            return;
        }

        if (objects.Count == 0 || free == 0)
        {
            if (discard && toDiscard.Count > 0)
            {
                Phase = ClearPhase.Discarding;
                log.Info(free == 0 ? $"Bags full, discarding {toDiscard.Count} picked-up item(s)." : $"Discarding {toDiscard.Count} picked-up item(s).");
                return;
            }
            Stop(objects.Count == 0
                ? (skippedObjects.Count > 0 ? $"done, {skippedObjects.Count} item(s) could not be picked up." : "done, no placed items left.")
                : "your bags are full.");
            return;
        }

        var target = objects[0];
        var hs = HousingState.Get();
        if (hs == null) { Stop("furnishing state not available.", true); return; }

        log.Action($"Picking up {target.Name} ({objects.Count} left, {free} free bag slots).");
        events.Clear();
        pending = Pending.Pickup;
        pendingSince = DateTime.UtcNow;
        pendingObject = target.Object;
        selectItem!((nint)hs, target.Item);
    }

    private void DoDiscard()
    {
        if (toDiscard.Count == 0)
        {
            Phase = ClearPhase.PickingUp;
            return;
        }

        var item = toDiscard.Peek();
        var slot = GetSlot(item);
        if (slot == null || slot->ItemId != item.ItemId)
        {
            // Something moved the item; never discard whatever is there now.
            log.Warning($"{catalog.GetName(item.ItemId)} is no longer in {item.Container}[{item.Slot}], not discarding it.");
            toDiscard.Dequeue();
            return;
        }

        var agent = AgentInventoryContext.Instance();
        if (agent == null) { Stop("inventory context agent not available.", true); return; }

        log.Action($"Discarding {catalog.GetName(item.ItemId)} from {item.Container}[{item.Slot}].");
        events.Clear();
        pending = Pending.DiscardDialog;
        pendingSince = DateTime.UtcNow;
        pendingDiscard = item;
        agent->DiscardItem(slot, (InventoryType)item.Container, (int)item.Slot, InventoryAddonId());
    }

    private void CheckPending()
    {
        var waited = DateTime.UtcNow - pendingSince;
        switch (pending)
        {
            case Pending.Pickup:
            {
                var removed = events.FirstOrDefault(e => e.Type == GameInventoryEvent.Removed && IsPlacedContainer(e.Container));
                var added = events.FirstOrDefault(e => e.Type == GameInventoryEvent.Added && IsBag(e.Container));
                if (removed.ItemId != 0 && added.ItemId == removed.ItemId)
                {
                    PickedUp++;
                    consecutiveFailures = 0;
                    if (discard) toDiscard.Enqueue(new PickedItem(added.Container, added.Slot, added.ItemId));
                    log.Info($"  → {catalog.GetName(added.ItemId)} now in {added.Container}[{added.Slot}].");
                    Done();
                }
                else if (waited > PickupTimeout && events.Count > 0)
                {
                    Stop($"unexpected inventory change while picking up: {string.Join("; ", events.Select(e => $"{e.Type} {e.Container}[{e.Slot}] {e.ItemId}"))}.", true);
                }
                else if (waited > PickupTimeout)
                {
                    log.Warning("  → no response from the game, skipping this item.");
                    skippedObjects.Add(pendingObject);
                    if (++consecutiveFailures >= MaxConsecutiveFailures)
                        Stop($"{MaxConsecutiveFailures} items in a row could not be picked up.", true);
                    else Done();
                }
                break;
            }

            case Pending.DiscardDialog:
            {
                var yesno = (AtkUnitBase*)Plugin.GameGui.GetAddonByName("SelectYesno").Address;
                if (yesno != null && yesno->IsVisible && yesno->AtkValuesCount > 0)
                {
                    var text = MemoryHelper.ReadSeStringNullTerminated((nint)yesno->AtkValues[0].String.Value).TextValue;
                    var name = catalog.GetName(pendingDiscard!.ItemId);
                    if (!text.Contains(name, StringComparison.OrdinalIgnoreCase))
                    {
                        Callback.Fire(yesno, true, 1); // "No"
                        Stop($"discard dialog didn't name the expected item ('{name}'): \"{text}\". Answered No.", true);
                        return;
                    }
                    Callback.Fire(yesno, true, 0); // "Yes", same values the game sent in the recording
                    pending = Pending.DiscardDone;
                    pendingSince = DateTime.UtcNow;
                }
                else if (waited > DialogTimeout)
                {
                    Stop("the discard dialog did not open. Try again with your inventory window open.", true);
                }
                break;
            }

            case Pending.DiscardDone:
            {
                var item = pendingDiscard!;
                if (events.Any(e => e.Type == GameInventoryEvent.Removed && e.Container == item.Container && e.Slot == item.Slot && e.ItemId == item.ItemId))
                {
                    Discarded++;
                    toDiscard.Dequeue();
                    Done();
                }
                else if (waited > DiscardTimeout)
                {
                    Stop($"{catalog.GetName(item.ItemId)} was not removed after confirming the discard.", true);
                }
                break;
            }
        }

        void Done()
        {
            pending = Pending.None;
            nextActionAt = DateTime.UtcNow.AddMilliseconds(config.ActionDelayMs);
        }
    }

    // ---------------- helpers ----------------

    private bool ResolveSelectItem()
    {
        if (sigResolved) return selectItem != null;
        sigResolved = true;
        try
        {
            var addr = Plugin.SigScanner.ScanText(SelectItemSig);
            selectItem = Marshal.GetDelegateForFunctionPointer<SelectItemDelegate>(addr);
            return true;
        }
        catch (Exception ex)
        {
            log.Error("Could not find the game's select-item function (probably changed by a game patch); clearing is disabled", ex);
            return false;
        }
    }

    private static bool IsBag(GameInventoryType t) =>
        t is GameInventoryType.Inventory1 or GameInventoryType.Inventory2 or GameInventoryType.Inventory3 or GameInventoryType.Inventory4;

    private static bool IsPlacedContainer(GameInventoryType t) =>
        (int)t is >= (int)InventoryType.HousingInteriorPlacedItems1 and <= (int)InventoryType.HousingInteriorPlacedItems12;

    private static InventoryItem* GetSlot(PickedItem item)
    {
        var im = InventoryManager.Instance();
        if (im == null) return null;
        var c = im->GetInventoryContainer((InventoryType)item.Container);
        if (c == null || !c->IsLoaded || item.Slot >= c->Size) return null;
        return c->GetInventorySlot((int)item.Slot);
    }

    /// <summary>Id of an open inventory window, as the game passes it when discarding from the context menu.</summary>
    private static uint InventoryAddonId()
    {
        foreach (var name in new[] { "Inventory", "InventoryLarge", "InventoryExpansion" })
        {
            var addon = (AtkUnitBase*)Plugin.GameGui.GetAddonByName(name).Address;
            if (addon != null && addon->IsVisible) return addon->Id;
        }
        return 0;
    }
}
