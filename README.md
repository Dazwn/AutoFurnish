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

## Install for testing

1. In game: `/xlsettings` → **Experimental** → **Dev Plugin Locations**.
2. Add the full path to `AutoFurnish/bin/Release/AutoFurnish.dll`, save.
3. `/xlplugins` → **Dev Tools** → **Installed Dev Plugins** → enable AutoFurnish.

`repo.json` is a custom-repository manifest for later, once GitHub releases exist.

## Usage

- `/autofurnish` opens the main window, `/autofurnish log` opens the log.
- Dry run is **on** by default: nothing in the game is changed until you turn it off.
