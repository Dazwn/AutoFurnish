# AutoFurnish – Research & Feasibility

Date: 2026-12-13. Sources were cloned and read directly; commit hashes are listed so
findings can be re-checked after game patches.

| Source | Commit | Notes |
|---|---|---|
| jawslouis/MakePlacePlugin | `a154d3c` (2024-11-21) | Original plugin. **Stale**: signatures are pre-7.x in places. |
| Lunatory/ReMakePlacePluginUnlocked | `f30980b` (2026-11-25) | Maintained fork of MakePlacePlugin, API 15, uses ECommons. Best current reference. |
| LeonBlade/BDTHPlugin | `0723f05` (2026-10-13) | "Burning Down The House": move/rotate active item. Up-to-date struct offsets. |
| InitialDet/TargetFurniture | (2026-05) | Selects an item from the `HousingGoods` addon list. |
| aers/FFXIVClientStructs | `383b04e` (2026-12-12) | Housing structs, InventoryType, ida/data.yml. |
| goatcorp/SamplePlugin | `b8477da` | Template: `Dalamud.NET.Sdk/15.0.0`, `net10.0-windows`. |
| goatcorp/Dalamud | `ccac3bf` | DalamudVersion 15.0.4.3 → **API level 15**. |
| NightmareXIV/ECommons | `0c175f0` | NuGet 3.2.1.28; net10; TaskManager, Callback, EzThrottler. |

## TL;DR

| Feature | Feasible? | How |
|---|---|---|
| Read layout (MakePlace / Re:MakePlace JSON) | **Yes** | Plain JSON; format documented below. |
| Read inventory + storeroom + placed items | **Yes** (with a caveat) | `InventoryManager` + `InventoryType`. Storeroom container is only filled after the client has requested it (see §3). |
| Compare layout vs. owned vs. placed | **Yes** | Pure data work + Lumina `HousingFurniture` / `HousingYardObject` sheets. |
| Move/rotate an *already placed* item to exact coordinates | **Yes, proven** | Exactly what MakePlace/ReMakePlace do (§2). Needs Rotate mode. |
| Take an item *from storeroom/inventory* and place it | **Partly / unproven** | Starting the placement ("ghost" item on the cursor) is reachable through game UI paths; **committing** the ghost has no known public function or callback. Needs one in-game capture session (§4). |
| Dyes | Later | ReMakePlace already automates the dye window via `ColorantColoring` + `MiragePrismMiragePlateConfirm` callbacks. |
| Outdoor furniture / floors | Later | Same code path as MakePlace; needs plot-rotation table (`Plots.cs`). |

**Bottom line:** Steps 1 and 3 are low risk and can be built now. Step 2 (placing
from storage) can only be finished after you capture, in-game, what the game does when
you place one item by hand. I'll build a recorder tool for that capture. If the commit
step can't be automated safely, the fallback is **semi-automatic**: the plugin picks up
the item, you click once anywhere, and the plugin moves it to the exact spot.

---

## 1. Project baseline (template / API)

- `SamplePlugin.csproj` uses `<Project Sdk="Dalamud.NET.Sdk/15.0.0">`. The SDK sets
  `net10.0-windows`, references Dalamud / ImGui bindings / FFXIVClientStructs / Lumina from
  `DALAMUD_HOME` (default `%AppData%\XIVLauncher\addon\Hooks\dev\`) and runs DalamudPackager.
- Dalamud master is `15.0.4.3` → `DalamudApiLevel = 15`.
- Services by `[PluginService]` injection: `IClientState`, `IGameGui`, `IFramework`,
  `IPluginLog`, `ICommandManager`, `IDataManager`, `ISigScanner`, `IGameInteropProvider`,
  `IAddonLifecycle`, `IChatGui`, `ICondition`.
- ImGui is `Dalamud.Bindings.ImGui` (not ImGuiNET anymore); windows use `Dalamud.Interface.Windowing`.
- **Building on Linux/CI works**: .NET SDK 10 + Dalamud assemblies from
  `https://raw.githubusercontent.com/goatcorp/dalamud-distrib/main/latest.zip`, with
  `DALAMUD_HOME` pointing at the extracted folder. Verified in this repo's dev container.

### ECommons (NuGet `ECommons` 3.2.1.28)
- `ECommonsMain.Init(pi, this)` / `ECommonsMain.Dispose()`; `Svc.*` static services.
- `ECommons.Automation.NeoTaskManager.TaskManager`: queue of `Func<bool?>` tasks with
  per-task timeout, `Abort()`, `Enqueue`, `EnqueueDelay`, `Insert`. ReMakePlace uses it for dyeing.
- `ECommons.Automation.Callback.Fire(AtkUnitBase*, bool updateState, params object[])`: addon callbacks.
- `ECommons.Throttlers.EzThrottler.Throttle(name, ms)`, `FrameThrottler`.
- `GenericHelpers.TryGetAddonByName<T>` / `IsAddonReady`.

Decision: use ECommons for TaskManager/Callback/throttling; keep our own game-state
checks in front of every task.

## 2. How MakePlace moves furniture (proven path)

Files: `MakePlacePlugin.cs`, `Memory.cs`, `Objects/Structs.cs` (ReMakePlace has the same
code with current signatures).

**Global pointers** (sig-scanned static addresses, still valid Nov 2026, BDTH uses the same):
- `HousingModule` – `GetStaticAddressFromSig("48 8B 05 ?? ?? ?? ?? 8B 52")`. ClientStructs
  equivalent: `HousingManager.Instance()` (`CurrentTerritory`, `OutdoorTerritory`,
  `IndoorTerritory`, `WorkshopTerritory`).
- `LayoutWorld` – `GetStaticAddressFromSig("48 8B D1 48 8B 0D ?? ?? ?? ?? 48 85 C9 74 0A", 3)`.
  ClientStructs has `LayoutWorld.Instance()` but does **not** map the housing struct at
  `+0x40`, so we keep a small custom struct for it:

```csharp
[StructLayout(LayoutKind.Explicit)]
struct HousingStructure {            // LayoutWorld + 0x40
  [FieldOffset(0x00)] HousingLayoutMode Mode;      // None, Move, Rotate, Store, Place, Remove=6
  [FieldOffset(0x04)] HousingLayoutMode LastMode;
  [FieldOffset(0x08)] ItemState State;             // None, Hover, SoftSelect, Active
  [FieldOffset(0x10)] HousingItem* HoverItem;
  [FieldOffset(0x18)] HousingItem* ActiveItem;     // SharedGroupLayoutInstance*
  [FieldOffset(0xB8)] bool Rotating;
}
struct HousingItem { [0x50] Vector3 Position; [0x60] Quaternion Rotation; }
```

**Placed objects** (indoor): `HousingObjectManager.Objects[i]` (600 entries indoors, 200
outdoors), each a `HousingObject`/GameObject with `housingRowId` (HousingFurniture row),
X/Y/Z, `rotation`, `color` (stain), `Item` → layout instance.

**Applying a layout** (`ApplyLayout` → `RecursivelyPlaceItems` → `SetItemPosition`), one
item per tick, delayed by `Config.LoadInterval` ms via `Framework.RunOnTick`:
1. Require `HousingStructure->Mode == Rotate` ("CanEditItem").
2. `SelectItem(housingStruct, item->Item)`: hooked game function
   `48 85 D2 0F 84 ?? ?? ?? ?? 53 41 56 48 83 EC ?? 48 89 6C 24` (what clicking does).
3. Write `ActiveItem->Position` and `ActiveItem->Rotation` (yaw-only quaternion).
4. `PlaceItem(housingStruct, 0)`: game function
   `48 89 5C 24 10 48 89 74 24 18 57 48 83 EC 20 4C 8B 41 18 33 FF 0F B6 F2`. It commits the
   active item and the game itself sends the update to the server. **No packet crafting.**
5. Optional "place anywhere": patches 3 bytes (`C6 83 ?? ?? ?? ?? ?? 0F 29 44 24` +6 etc.) so
   collision checks don't reject the position. Restored afterwards.

Matching layout entries to placed objects: by item id + stain (+ material), nearest
position wins; then a second pass ignoring dye. Table/wall-mounted items
(`ItemUICategory` 78/79) are placed last so their surface exists first.

Floor filter (indoor, not apartment): `y < 0` basement, `0 ≤ y < 7` ground, `y ≥ 7` upper.

**Important:** MakePlace explicitly does *not* touch items in inventory/storeroom
("The plugin will not touch furniture that are in your inventory or storage").

## 3. Inventory, storeroom and placed-item containers

From `FFXIVClientStructs/FFXIV/Client/Game/InventoryType.cs`:

| Container | InventoryType |
|---|---|
| Player bags | `Inventory1..4` (0–3) |
| Placed indoor items | `HousingInteriorPlacedItems1..12` (25003–25014) |
| Placed outdoor items | `HousingExteriorPlacedItems` (25001), `HousingExteriorPlacedItems2` (25200) |
| Indoor storeroom | `HousingInteriorStoreroom1..11` (27001–27011) |
| Outdoor storeroom | `HousingExteriorStoreroom` (27000), `HousingExteriorStoreroom2` (27200) |
| Fixtures | `HousingInteriorAppearance` (25002), `HousingExteriorAppearance` (25000) |

Read via `InventoryManager.Instance()->GetInventoryContainer(type)->GetInventorySlot(i)`.

**Caveat (needs in-game check):** housing containers are server-pushed. The storeroom
containers are filled when the Indoor Furnishings → Storeroom tab is opened
(`IndoorTerritory.ShowStoreroomTab`). The plugin must show "storeroom not loaded, open
the storeroom tab once" instead of reporting items as missing.

Item ↔ furniture mapping: Lumina sheet `HousingFurniture` (indoor; `Item`, `ModelKey`,
`HousingItemCategory`) and `HousingYardObject` (outdoor). In memory, indoor furniture ids
are `0x20000 | id`, outdoor `0x30000 | id` (`HousingFurniture.Id` comment).

## 4. Placing from storeroom / inventory: what's known

### Evidence from ClientStructs
- `IndoorTerritory` has fields that only make sense for this flow:
  `StoreroomItemInventoryType` (0x12880), `StoreroomItemInventorySlot` (0x12884),
  `StoreroomItemInventoryIsPadModeEnabled` (0x12886), `StoreroomItemPlacePosition` (0x12890),
  `StoreroomItemPlaceRotation` (0x128A0), plus `TemporaryObject` (`HousingTemporaryObject`, 0x125E0)
  and two `IndoorTerritoryUIEventListener` (each holds an `InventoryItem*` + `AddonId`).
- `HousingTemporaryObject` = the "ghost" item following the cursor; has `InventoryItem*`
  and `SetData(kind, modelKey, housingItemCategory, stainId, isPadModeEnabled)`.
- `ida/data.yml` names `HousingManager.SetTemporaryObject`, `SetTemporaryObjectStain`,
  `DepositItemInStoreroom`, `SetMovingHousingObject`. These have **addresses but no
  signatures/bindings** in ClientStructs, so they are not usable without our own RE.
- `AgentHousing` (AgentId 120) implements `AgentInventoryContext.InventoryContextEvent`:
  the right-click → "Place" entry on a furnishing in the inventory is handled by the
  housing agent. `AgentHousingEditContainer` (229) and `HousingWithdrawStorage` (165) also exist.
- Addon `HousingGoods` = the Indoor/Outdoor Furnishings list (confirmed by TargetFurniture,
  which adds a context-menu entry to it).

### Most likely game flow (to be confirmed in-game)
1. Player chooses "Place" on an item (HousingGoods storeroom tab, or inventory context menu).
2. AgentHousing stores the source (`StoreroomItemInventoryType/Slot`), and
   `SetTemporaryObject` spawns the ghost. Housing mode switches to Place.
3. Player left-clicks (or presses confirm in pad mode) → client sends "place from
   container" with the ghost's position/rotation → server moves the item into
   `HousingInteriorPlacedItemsN` and spawns a real housing object.

### Options for automating it (in order of preference)

| # | Approach | Risk |
|---|---|---|
| A | **Addon callback** on `HousingGoods` (storeroom tab entry) or the inventory context menu, via `Callback.Fire`. Starts the ghost exactly like a click does. | Low. Callback values unknown: capture with the recorder. |
| B | Commit the ghost by calling the **same game function the left-click uses** (found by hooking during a manual placement). Possibly the same `PlaceItem` MakePlace uses, with `Mode == Place`. | Medium: needs RE; must be verified on every patch. |
| C | **Pad mode**: with gamepad placement the ghost sits in front of the player and is confirmed with a button; ECommons can send the key. | Medium: fragile, depends on keybinds and focus. |
| D | **Semi-automatic fallback**: plugin does A, user clicks once anywhere, plugin then moves the new object to the exact layout position (§2). | Low. Always available. |

Not doing: hand-crafted packets (explicitly out of scope; also highest ban/desync risk).

### What I need from you in-game (one session, ~10 minutes)
I'll ship a **Recorder** tab that logs (read-only) every `FireCallback` on
`HousingGoods`/`HousingMenu`/`ContextMenu`/`SelectYesno`, plus housing mode/state, the
`IndoorTerritory.StoreroomItem*` fields and the temporary object, each frame they change.
You'd do: open housing mode → place one item from the storeroom by hand → place one item
from your inventory by hand → copy the log. That tells us whether A + B is possible.

## 5. MakePlace / Re:MakePlace layout JSON

Shape (from `SaveLayoutManager.cs`):

```jsonc
{
  "houseSize": "Small|Medium|Large|Apartment|Island",
  "interiorScale": 1, "exteriorScale": 1,
  "interiorFixture": [ { "type": "...", "name": "...", "itemId": 0, "level": "" } ],
  "interiorFurniture": [
    {
      "name": "Glade Chair", "itemId": 6551,
      "transform": {
        "location": [x, y, z],        // MakePlace axes: game X, game Z, game Y
        "rotation": [qx, qy, qz, qw], // yaw lives in the Z angle
        "scale": [1,1,1]
      },
      "properties": { "color": "RRGGBBAA", "material": { "name": "...", "itemId": 0 } },
      "attachments": [ /* same shape: tabletop/wall items on this one */ ]
    }
  ],
  "exteriorFixture": [], "exteriorFurniture": [],
  "properties": { }
}
```

Conversion used by MakePlace:
- game X = `location[0] / scale`, game Y = `location[2] / scale`, game Z = `location[1] / scale`
- yaw = `-ComputeZAngle(quaternion)`
- stain = closest housing-usable `Stain` colour to `properties.color` (RGB distance)
- item lookup by **name first, then itemId** (names are English in Re:MakePlace files, so
  for non-English clients we should prefer itemId)
- attachments are flattened into the item list

## 6. Safety rules adopted for the design
- All game calls on the framework thread; one action per step; configurable delay (default ≥ 500 ms).
- Before **every** step re-check: logged in, inside own house (`HousingManager.IsInside()` +
  `HasHousePermissions()`), housing mode active with the expected mode, no zone change since start.
- Abort on `TerritoryChanged`, logout, housing mode closed, or any step timeout.
- Dry-run mode: runs the planner and logs what it *would* do, touches nothing.
- No background or unattended runs: queue only runs while the window is open and the user pressed Start.
- "Place anywhere" byte patch: off by default, opt-in, always restored.

## 7. Clearing the house (added 2026-12-13)

Requested: pick up all placed items and discard them.

- **Pickup**: furnishing menu has a Store mode (`HousingLayoutMode.Store = 3`). Selecting an
  item there is expected to prompt where it goes (storeroom / inventory). Automate via
  `SelectItem` (same hook MakePlace uses) + answering the prompt with an addon callback.
  Prompt addon name and callback values: **unknown until a Recorder capture**.
- **Discard**: ClientStructs has `AgentInventoryContext.DiscardItem(item, container, slot, addonId)`,
  which opens the normal "Discard?" `SelectYesno` dialog (then confirm with a callback, after checking
  the dialog text names the right item). There's also `InventoryManager.DiscardItem(container, slot)`,
  which skips the dialog; not used, so the game's own confirmation stays in the loop.
- Bags hold 140 items; a house more. Work in batches: pick up until bags are full, discard that
  batch, repeat. Only slots the plugin itself filled during this run are ever discarded
  (tracked through `IGameInventory.InventoryChangedRaw`).

### Recorder capture (2026-12-13, plugin 0.2.0)

- **Pickup**: in Store mode, clicking a placed item moved it straight to `Inventory1[0]`
  (`Removed HousingInteriorPlacedItems1[22]` + `Added Inventory1[0]` in the same frame). No dialog,
  no addon callback. Furnishing state went `active=y` on the click.
  → Automated by calling the select-item function on the object's `SharedGroupLayoutInstance`
  while in Store mode (to be confirmed in-game; if it only selects, pickups time out and the run stops).
- **Discard**: `ContextMenu` callback `[0, 6, 0]` (entry 6 = Discard, index differs per item) →
  `SelectYesno` with text "Discard the <item>" / "Discard housing item." → callback `[0]` (Yes, close=true)
  → item goes `BlockedItems[0]` then is removed from both.
  → Automated with `AgentInventoryContext.DiscardItem` (opens the same dialog, no menu index), text check,
  then `Callback.Fire(SelectYesno, true, 0)`.

## 8. Plan

1. Scaffold (template, command, window, config, log window). *Can build now.*
2. Layout loader (MakePlace JSON) + inventory/storeroom/placed scan + have/missing/placed table. *Read-only, safe.*
3. Position/rotation of already placed items (MakePlace approach), with queue/pause/stop/dry-run. **Needs in-game test.**
4. Recorder tab (done in 0.2.0), then you capture a manual pickup, discard and placement. **Needs you in-game.**
5. Clear house: pickup + optional discard (§7). Implemented in 0.3.0, **awaiting in-game test**.
6. Placement from storage (approach A+B, else D).
7. Later: dyes, outdoor, floors, save current house as layout.

## 9. Placement from bags: Recorder capture (2026-12-13, plugin 0.3.1)

1. Inventory right-click → `ContextMenu` callback `[0, 0, 0]` (entry 0 = "Place" for that item).
2. `SelectYesno`: "Once placed, the item can no longer be put up for sale…" → `[0]` (Yes). Item moves to `BlockedItems[0]`.
3. The **game itself calls `SelectItem(housing, tempObject)`**: mode becomes `Place`, active item = the ghost
   (`TemporaryObject` kind 76, holds the inventory item).
4. The player's click calls **`PlaceItem(housing, 0)`**; the item is dropped at the active item's current
   position (`+0x50`), then `Added HousingInteriorPlacedItems1[10]`, `Removed Inventory1[11]`; mode returns to Store.
   `StoreroomItemPlacePosition` stayed (0,0,0): not used for this path.

So approach A+B from §4 is confirmed for bags: start with the context-menu "Place" entry (found by its Addon-sheet
label, so it works in every client language), confirm the dialog, write position/rotation to the active item and
call `PlaceItem` like MakePlace does. Implemented in 0.4.0 as "Place from bags" (random spot near the player),
**awaiting in-game test**. Open question: whether `PlaceItem` accepts a position the cursor's collision check
never validated; if not, the run tries 5 spots per item and stops.

## 10. Layout placement (0.5.0)

- Placed objects → item: `GameObject.BaseId` (0x84) is the `HousingFurniture` row (ReMakePlace reads the same
  offset); position `GameObject.Position` (0xB0).
- Layout entries are matched to placed objects of the same item, closest pairs first (`LayoutMatcher`, unit-tested);
  unmatched entries on the current floor (`IndoorTerritory.CurrentFloor`: 0 ground, 1 upstairs, 10 basement;
  height thresholds from MakePlace) whose item is in the bags become placement requests, floor items first.
- Each request goes through the same flow as §9 with the layout's exact position/yaw, one attempt.
