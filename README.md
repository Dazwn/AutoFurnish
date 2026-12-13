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

### Recorder tab (read-only)

Captures what the game does while you perform a housing action by hand: UI callbacks, dialogs
opening/closing with their text, inventory moves and furnishing-mode state. It changes nothing.
Start it, do one action by hand (e.g. put a placed item back into your inventory, discard it),
stop, press **Copy** and share the text. This is how new automations are worked out.

## Planned: clear house

Pick up every placed item one at a time and, optionally, discard the picked-up items.
Discard only ever touches items the plugin itself just took out of the house, works in batches
when your bags are full, starts in dry run, and needs a typed confirmation for a real run.
Waiting on a Recorder capture of a manual pickup + discard.

## Known limitations

- Counting is per item, not per dye/material: a red chair counts as the layout's blue chair.
- The comparison counts the whole house, not per floor.
- Retainers, armoury chest and saddlebags are not counted.
- Placing, positioning and clearing are not implemented yet (see docs/research.md).
