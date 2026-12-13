# AutoFurnish

Dalamud plugin for FFXIV that takes a MakePlace / Re:MakePlace layout (`.json`), compares it
with your inventory, storeroom and already placed furniture, and places/positions the items
for you, one step at a time, while you watch.

> Status: early development. See [docs/research.md](docs/research.md) for what is feasible.

## Build

Requirements: .NET SDK 10, and the Dalamud dev assemblies.

- **Windows with XIVLauncher**: the SDK finds Dalamud in `%AppData%\XIVLauncher\addon\Hooks\dev\` automatically.
- **Linux / CI**: download `https://raw.githubusercontent.com/goatcorp/dalamud-distrib/main/latest.zip`,
  extract it, and set `DALAMUD_HOME` to that folder (with a trailing slash).

```bash
dotnet build AutoFurnish.slnx -c Release
```

Output: `AutoFurnish/bin/Release/AutoFurnish.dll` (plus `AutoFurnish/bin/Release/AutoFurnish/latest.zip`).

## Install (plugin installer)

1. In game: `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
2. Add `https://github.com/dazwn/autofurnish/releases/latest/download/repo.json`, tick **Enabled**, then **Save and Close**.
3. `/xlplugins` → search **AutoFurnish** → **Install**. Updates arrive through the installer like any other plugin.

This is a third-party repository, not the official Dalamud list.

### Releasing (maintainers)

Bump `AssemblyVersion` in `repo.json` (four parts, e.g. `0.1.1.0`) and push to the default branch.
GitHub Actions (`.github/workflows/release.yml`) runs the tests, builds with that version and, if no
release `v<version>` exists yet, creates the tag and publishes a release with `latest.zip` and `repo.json`.
Every other push/PR only builds and tests.

## Install from a local build (development)

1. In game: `/xlsettings` → **Experimental** → **Dev Plugin Locations**.
2. Add the full path to `AutoFurnish/bin/Release/AutoFurnish.dll`, save.
3. `/xlplugins` → **Dev Tools** → **Installed Dev Plugins** → enable AutoFurnish.

`repo.json` is the template for the custom repository; the release workflow fills in the version.

## Usage

- `/autofurnish` opens the main window, `/autofurnish log` opens the log.
- Dry run is **on** by default: nothing in the game is changed until you turn it off.

### Layout tab (read-only)

1. **Browse** or paste the path to a MakePlace / Re:MakePlace `.json` and press **Load**.
   Items are matched by item id first, then by English name, then by client-language name.
   Unknown items are listed as warnings (hover the warning count, or see the log).
2. Go into your house. Scope **Auto** picks interior when you're inside, exterior in the yard.
3. Open *Housing → Indoor/Outdoor Furnishings → Storeroom* once so the game loads the storeroom;
   the table refreshes every 2 s while the window is open.
4. The table shows per item: needed, placed, in storeroom, in bags, how many would come from
   the storeroom / bags, and how many are missing. **Copy missing list** puts a shopping list on the clipboard.

Colours: green = placed, blue = can be placed from storage, yellow = partly owned, red = not owned.

**Place missing items from bags** (Layout tab, indoors): for the floor you're standing on, places every layout
item that isn't in the house yet and is in your bags, at its exact layout position and rotation, wall-mounted
and tabletop items included (those go last, so their table/wall support exists first). Already-placed copies are
matched to the nearest layout entry and left alone. Needs the furnishing menu and your inventory open. Take items
out of the storeroom first; run it once per floor.

### Recorder tab (read-only)

Captures what the game does while you perform a housing action by hand: UI callbacks, dialogs
opening/closing with their text, inventory moves and furnishing-mode state. It changes nothing.
Start it, do one action by hand (e.g. put a placed item back into your inventory, discard it),
stop, press **Copy** and share the text. This is how new automations are worked out.

### Place from bags tab (indoors)

Places every indoor furnishing in your bags at a random spot within a radius around you
(right-click → Place → Yes → drop, done for you). Wall-mounted items stay in your bags.

1. In your house: open *Housing → Indoor Furnishings* and your inventory window.
2. `/autofurnish` → **Place from bags**. Dry run first: it lists what would be placed.
3. Pick a scatter radius, turn dry run off, **Start**. Move to another room and run again to spread items out.

Notes: placing makes tradeable items untradeable (the game asks, the plugin answers Yes). If the game rejects
5 random spots for an item, the run stops; the item may still be on your cursor (Esc / right-click cancels it).

### Clear house tab (indoors)

Picks up every placed indoor item, one at a time, exactly like clicking it in Store mode, and can
discard what it picked up.

1. In your house: *Housing → Indoor Furnishings → Store*. Open your inventory if you'll discard.
2. `/autofurnish` → **Clear house**. Leave **Dry run** on first: it lists what would be picked up.
3. Turn dry run off, press **Start: pick up**. Tick **Discard** to also discard; that needs you to type `DISCARD`.

Safeguards:
- Only items the plugin itself just moved from the house into your bags are discarded; before each
  discard it checks the slot still holds that item, and the game's own "Discard?" dialog must name it,
  otherwise it answers **No** and stops.
- When your bags are full it discards that batch (if enabled) and carries on; otherwise it stops.
- Stops on zone change, leaving Store mode, losing permissions, 5 failed pickups in a row, or anything
  unexpected. Closing the AutoFurnish window pauses it. Pause/Resume/Stop at any time.
- Items the game won't let go of (e.g. a table with something on it) are skipped and retried once at the end.

## Known limitations

- Counting is per item, not per dye/material: a red chair counts as the layout's blue chair.
- The comparison counts the whole house, not per floor.
- Retainers, armoury chest and saddlebags are not counted.
- Items already in the house are not moved to their layout positions yet (planned next).
- Layout placement uses your bags only; storeroom items must be taken out first.
- Positions from a layout designed in MakePlace may be refused by the game (MakePlace can ignore collision rules); such items stop the run.
- Clear house is indoor only. Discard confirmation compares the dialog text with the item name, which
  may not match in every client language; if it doesn't, the plugin answers No and stops (nothing lost).
