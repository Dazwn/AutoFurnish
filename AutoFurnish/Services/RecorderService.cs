using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Hooking;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AutoFurnish.Services;

/// <summary>
/// Read-only capture of what the game does during a manual housing action: addon callbacks,
/// addons opening/closing (with their text), inventory moves and housing-mode state changes.
/// Nothing is modified; the callback hook only logs and then calls the original function.
/// </summary>
public sealed unsafe class RecorderService : IDisposable
{
    private const int MaxLines = 5000;

    private readonly List<string> lines = new();
    private readonly object gate = new();
    private Hook<AtkUnitBase.Delegates.FireCallback>? fireCallbackHook;

    // Housing functions used by MakePlace; hooked here only to see when the game itself calls them.
    private const string SelectItemSig = "48 85 D2 0F 84 ?? ?? ?? ?? 53 41 56 48 83 EC ?? 48 89 6C 24";
    private const string PlaceItemSig = "48 89 5C 24 10 48 89 74 24 18 57 48 83 EC 20 4C 8B 41 18 33 FF 0F B6 F2";
    private delegate void HousingItemDelegate(nint housingStruct, nint arg);
    private Hook<HousingItemDelegate>? selectItemHook;
    private Hook<HousingItemDelegate>? placeItemHook;
    private string lastState = "";
    private DateTime startedAt;

    public bool Recording { get; private set; }
    public int LineCount { get { lock (gate) return lines.Count; } }

    public IReadOnlyList<string> Snapshot()
    {
        lock (gate) return lines.ToArray();
    }

    public void Clear()
    {
        lock (gate) lines.Clear();
    }

    public void Start()
    {
        if (Recording) return;
        try
        {
            fireCallbackHook ??= Plugin.GameInterop.HookFromAddress<AtkUnitBase.Delegates.FireCallback>(
                AtkUnitBase.Addresses.FireCallback.Value, FireCallbackDetour);
            fireCallbackHook.Enable();
        }
        catch (Exception ex)
        {
            Add($"!! could not hook FireCallback: {ex.Message}");
        }

        selectItemHook ??= TryHook(SelectItemSig, SelectItemDetour, "SelectItem");
        placeItemHook ??= TryHook(PlaceItemSig, PlaceItemDetour, "PlaceItem");
        selectItemHook?.Enable();
        placeItemHook?.Enable();

        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, OnAddonSetup);
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, OnAddonFinalize);
        Plugin.GameInventory.InventoryChangedRaw += OnInventoryChanged;
        Plugin.Framework.Update += OnUpdate;

        startedAt = DateTime.Now;
        lastState = "";
        Recording = true;
        Add($"=== recording started {startedAt:yyyy-MM-dd HH:mm:ss}, plugin {typeof(RecorderService).Assembly.GetName().Version} ===");
    }

    public void Stop()
    {
        if (!Recording) return;
        fireCallbackHook?.Disable();
        selectItemHook?.Disable();
        placeItemHook?.Disable();
        Plugin.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, OnAddonSetup);
        Plugin.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, OnAddonFinalize);
        Plugin.GameInventory.InventoryChangedRaw -= OnInventoryChanged;
        Plugin.Framework.Update -= OnUpdate;
        Recording = false;
        Add("=== recording stopped ===");
    }

    public void Dispose()
    {
        Stop();
        fireCallbackHook?.Dispose();
        selectItemHook?.Dispose();
        placeItemHook?.Dispose();
    }

    private Hook<HousingItemDelegate>? TryHook(string sig, HousingItemDelegate detour, string name)
    {
        try
        {
            return Plugin.GameInterop.HookFromAddress<HousingItemDelegate>(Plugin.SigScanner.ScanText(sig), detour);
        }
        catch (Exception ex)
        {
            Add($"!! could not hook {name}: {ex.Message}");
            return null;
        }
    }

    private void SelectItemDetour(nint housingStruct, nint item)
    {
        Add($"CALL SelectItem item={(item != 0 ? "y" : "0")} {DescribeActive(item)}");
        selectItemHook!.Original(housingStruct, item);
    }

    private void PlaceItemDetour(nint housingStruct, nint arg)
    {
        Add($"CALL PlaceItem arg={arg & 0xFF} {DescribeActive(0)}");
        placeItemHook!.Original(housingStruct, arg);
    }

    /// <summary>Position/rotation of the given item, or of the furnishing-mode active item, and the placement fields.</summary>
    private static string DescribeActive(nint item)
    {
        try
        {
            var hs = HousingState.Get();
            var target = item != 0 ? item : hs != null ? hs->ActiveItem : 0;
            var sb = new StringBuilder();
            if (target != 0)
            {
                var pos = *(System.Numerics.Vector3*)(target + 0x50);
                var rot = *(System.Numerics.Quaternion*)(target + 0x60);
                sb.Append($"pos=({pos.X:0.###},{pos.Y:0.###},{pos.Z:0.###}) rot=({rot.X:0.###},{rot.Y:0.###},{rot.Z:0.###},{rot.W:0.###})");
            }
            var hm = HousingManager.Instance();
            if (hm != null && hm->IndoorTerritory != null)
            {
                var it = hm->IndoorTerritory;
                var p = it->StoreroomItemPlacePosition;
                var t = it->TemporaryObject;
                sb.Append($" placePos=({p.X:0.###},{p.Y:0.###},{p.Z:0.###}) placeRot={it->StoreroomItemPlaceRotation:0.###}");
                sb.Append($" tempKind={t.Data.Kind} tempModel={t.Data.ModelKey} tempItem={(t.InventoryItem != null ? t.InventoryItem->ItemId.ToString() : "-")}");
            }
            return sb.ToString();
        }
        catch (Exception ex)
        {
            return $"(unreadable: {ex.Message})";
        }
    }

    private void Add(string line)
    {
        var stamp = Recording ? $"+{(DateTime.Now - startedAt).TotalSeconds,7:0.000}s " : "";
        lock (gate)
        {
            lines.Add(stamp + line);
            if (lines.Count > MaxLines) lines.RemoveRange(0, lines.Count - MaxLines);
        }
    }

    private bool FireCallbackDetour(AtkUnitBase* addon, uint valueCount, AtkValue* values, bool close)
    {
        try
        {
            Add($"CALLBACK {addon->NameString} close={close} [{FormatValues(values, (int)valueCount)}]");
        }
        catch (Exception ex)
        {
            Add($"!! callback log failed: {ex.Message}");
        }
        return fireCallbackHook!.Original(addon, valueCount, values, close);
    }

    private void OnAddonSetup(AddonEvent type, AddonArgs args)
    {
        try
        {
            var addon = (AtkUnitBase*)args.Addon.Address;
            var text = addon == null ? "" : FormatStrings(addon->AtkValues, addon->AtkValuesCount);
            Add($"OPEN {args.AddonName}{(text.Length > 0 ? $" text: {text}" : "")}");
        }
        catch (Exception ex)
        {
            Add($"OPEN {args.AddonName} (text unreadable: {ex.Message})");
        }
    }

    private void OnAddonFinalize(AddonEvent type, AddonArgs args) => Add($"CLOSE {args.AddonName}");

    private void OnInventoryChanged(IReadOnlyCollection<InventoryEventArgs> events)
    {
        foreach (var e in events)
            Add($"INVENTORY {e.Type} {e.Item.ContainerType}[{e.Item.InventorySlot}] item={e.Item.ItemId} qty={e.Item.Quantity}");
    }

    private void OnUpdate(IFramework _)
    {
        string state;
        try { state = DescribeState(); }
        catch (Exception ex) { state = $"unreadable: {ex.Message}"; }
        if (state == lastState) return;
        lastState = state;
        Add($"STATE {state}");
    }

    private static string DescribeState()
    {
        var sb = new StringBuilder();
        var hs = HousingState.Get();
        if (hs == null) sb.Append("housing=n/a");
        else sb.Append($"mode={hs->Mode} last={hs->LastMode} item={hs->State} hover={(hs->HoverItem != 0 ? "y" : "n")} active={(hs->ActiveItem != 0 ? "y" : "n")}");

        var hm = HousingManager.Instance();
        if (hm != null && hm->IndoorTerritory != null)
        {
            var it = hm->IndoorTerritory;
            var temp = it->TemporaryObject.InventoryItem;
            sb.Append($" | floor={it->CurrentFloor} storeSrc={it->StoreroomItemInventoryType}[{it->StoreroomItemInventorySlot}]");
            sb.Append($" temp={(temp != null ? temp->ItemId.ToString() : "-")}");
            sb.Append($" moving={(it->MovingHousingObject != null ? "y" : "n")} targeted={(it->TargetedHousingObject != null ? "y" : "n")}");
        }
        return sb.ToString();
    }

    private static string FormatValues(AtkValue* values, int count)
    {
        if (values == null) return "";
        var parts = new List<string>(count);
        for (var i = 0; i < count; i++) parts.Add(FormatValue(values[i]));
        return string.Join(", ", parts);
    }

    private static string FormatStrings(AtkValue* values, int count)
    {
        if (values == null) return "";
        var parts = new List<string>();
        for (var i = 0; i < count && parts.Count < 12; i++)
        {
            var v = values[i];
            if (v.Type is AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString)
            {
                var s = ReadText(v);
                if (!string.IsNullOrWhiteSpace(s)) parts.Add($"[{i}]\"{Shorten(s)}\"");
            }
        }
        return string.Join(" ", parts);
    }

    private static string FormatValue(AtkValue v) => v.Type switch
    {
        AtkValueType.Int => $"i:{v.Int}",
        AtkValueType.UInt => $"u:{v.UInt}",
        AtkValueType.Bool => $"b:{v.Byte != 0}",
        AtkValueType.Float => $"f:{v.Float}",
        AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString => v.String.HasValue ? $"s:\"{Shorten(ReadText(v))}\"" : "s:null",
        _ => $"{v.Type}",
    };

    /// <summary>Decodes the game's SeString (strips colour/icon payloads that showed up as garbage).</summary>
    private static string ReadText(AtkValue v)
        => v.String.HasValue ? MemoryHelper.ReadSeStringNullTerminated((nint)v.String.Value).TextValue : "";

    private static string Shorten(string s)
    {
        s = new string(s.Where(c => !char.IsControl(c)).ToArray());
        return s.Length > 80 ? s[..80] + "…" : s;
    }
}
