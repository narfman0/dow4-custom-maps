# DoW4 Custom Maps

A BepInEx plugin for Warhammer 40,000: Dawn of War IV that adds custom skirmish maps, including maps with more
than six players. It ships with eight maps, each a bigger version of one of the game's own: six for eight players
and two for six.

Maps are described by small *recipe* files: a list of changes to a map that ships with the game. The plugin builds
the map on your machine from your own game files when the game starts. This repository and its releases contain no
game data, and nothing in the game folder is modified.

**Status: experimental.** Made and tested on one machine, on Linux (Proton), against game Patch 1
(build 27288060). See [What is and is not tested](#what-is-and-is-not-tested) before relying on it.

## What you get

Eight more maps in the skirmish map list:

| Map | Players | Default teams | Requisition / power (original) |
|---|---|---|---|
| Labyrinth of Steel (8 players) | 6 → 8 | 4v4 | 15 / 8 (11 / 6) |
| Scarred Land (8 players) | 6 → 8 | 4v4 | 18 / 11 (14 / 9) |
| Shallow Crossing (8 players) | 6 → 8 | 4v4 | 10 / 8 (8 / 6) |
| Wrecked Sprawl (8 players) | 4 → 8 | four teams of two | 22 / 17 (12 / 9) |
| Cold Haven (8 players) | 4 → 8 | 4v4 | 16 / 8 (8 / 4) |
| Badzones (8 players) | 4 → 8 | 4v4 | 16 / 13 (8 / 7) |
| Cold Haven (6 players) | 4 → 6 | 3v3 | 12 / 6 (8 / 4) |
| Badzones (6 players) | 4 → 6 | 3v3 | 12 / 9 (8 / 7) |

- Each new player gets what the original players get: headquarters, starting turrets, hero, starting units and
  base plots for the AI to build on.
- New bases are placed deep: beside or between bases of their own team, as far from the enemy as the map allows.
  On Labyrinth of Steel they sit in the two unused pockets of the map. On Wrecked Sprawl, a free-for-all map, each
  original player gets a neighbour on its team; change teams in the lobby for a free-for-all or 4v4.
- More resource points, so every player has about the share players have on the original. They are placed in
  pairs, one per side.
- A skirmish lobby that shows a row for every player. The game draws six rows whatever the map; the plugin adds
  the rest, and the game fills them in like the others (faction, team, colour, AI difficulty). The list scrolls.
- As many teams to choose from as the map has players.

| | |
|---|---|
| ![Labyrinth of Steel with eight bases](docs/labyrinth-8p.jpg) | ![Scarred Land with eight bases](docs/scarred-land-8p.jpg) |
| ![Shallow Crossing with eight bases](docs/shallow-crossing-8p.jpg) | ![Wrecked Sprawl with eight bases](docs/wrecked-sprawl-8p.jpg) |
| ![Cold Haven with eight bases](docs/cold-haven-8p.jpg) | ![Badzones with eight bases](docs/badzones-8p.jpg) |
| ![Cold Haven with six bases](docs/cold-haven-6p.jpg) | ![Badzones with six bases](docs/badzones-6p.jpg) |

Rings are headquarters as they spawned in a test match (the highest-numbered players are the new ones), yellow R
requisition points, blue P power nodes.

## Install

1. Install the **DoW4 BepInEx Pack** from Nexus Mods (the stock BepInEx build does not work with this game) and
   start the game once so it finishes its first-run setup.
2. Download the zip from this repository's Releases page and unpack it into the game folder, next to
   `DawnOfWar4.exe`. It adds one folder: `BepInEx/plugins/DoW4CustomMaps/`.
3. Start the game. The maps are in the skirmish map list.

On Linux/Proton the BepInEx pack needs the Steam launch option `WINEDLLOVERRIDES="winhttp=n,b" %command%`.

To remove the mod, delete `BepInEx/plugins/DoW4CustomMaps/`.

## What is and is not tested

Tested, in single-player skirmish against the AI:

- All eight maps load from the skirmish menu, and every player gets a base and plays. Each map was run at least
  once for about three minutes with the default teams, and all eight were run again on the released build.
- Labyrinth of Steel was left running for 30 minutes with the AI on every player: no crash, and all eight were
  still building and producing units at the end.
- The lobby shows a row per player, and an AI difficulty set on a row is the one the match starts with (checked on
  Labyrinth of Steel).
- Rows 7 and 8 work with the mouse (faction, team and AI difficulty). The list has to be scrolled to reach row 8.
- The AI captures added resource points, and the new players' AI builds production buildings, on every map.

Not tested:

- **A match played to the end.** The 30-minute match had no winner yet; the other test matches were stopped after
  a few minutes.
- **Multiplayer.** The game is lockstep peer-to-peer, so every player would need the identical mod and recipes.
  Nothing here has been tried online. Do not take a modded game into ranked or public matches: turn BepInEx off
  first (`enabled = false` in `doorstop_config.ini`).
- **Domination and Dropzone** on these maps.
- **Team setups other than the default** (the maps offer a team per player, but only the defaults were played).
- **How the new bases look on the ground.** Positions were chosen from map data (open ground, distance from walls
  and props) and checked by where things spawned, not by eye. Some new bases sit close to an existing power node.
- **Windows.** The game runs the same Windows build under Proton, so it should behave the same, but it has only
  been run on Linux.
- **Other game versions.** After a game update the plugin logs a warning if the source map changed, and skips a
  map whose recipe no longer fits. Look in `BepInEx/LogOutput.log` for lines from `DoW4 Custom Maps`.

## Writing a recipe

A recipe is a JSON file in `BepInEx/plugins/DoW4CustomMaps/recipes/`. It names a game map and the changes to make:

```jsonc
{
  "id": "HiveCity_Manufactorum_Custom_Labyrinth_8P",         // id of the new map
  "source": "HiveCity_Manufactorum_HiveCity_01_Skirmish_6P_01", // the game map it is made from
  "baseTemplate": "HC_MF_6P_01_BP_Template_01",               // that map's base layout
  "title": "Labyrinth of Steel (8 players)",
  "description": "...",
  "addSlots": [
    {"slot": 7, "like": 3, "team": 1, "hq": [262, 160], "muster": [222, 160], "cameraRotation": 45,
     "color": [1.0, 0.5, 0.0], "turretPlots": [128, 132], "heavyTurretPlots": [127]}
  ],
  "teams": 8,
  "resources": [
    {"kind": "requisition", "at": [-110, 23]},
    {"kind": "power_edge", "at": [110, -267], "facing": 180}
  ]
}
```

- `addSlots` adds a player as a copy of player `like`. `hq` is where the headquarters goes, `muster` where the
  hero and starting units appear. `turretPlots` and `heavyTurretPlots` are ids of existing fortification plots that
  nobody owns.
- `heavyTurrets` (a list of structure ids) says what the `heavyTurretPlots` start with, for maps that differ from
  the usual pair.
- `removePlots` (`{"buildings": [49], "connectors": [494]}`) takes plots out of the base layout. Open ground is
  usually covered in building plots, so a new headquarters tends to stand on one.
- `remapSlots` (`{"1": 4, "4": 1}`) makes players trade starting positions.
- `resources` adds capture points: `requisition`, `power_edge`, `power_open` or `power_corner`.
- `expect` holds fingerprints of the game data the recipe was written for; the plugin warns when they differ.

The full format is documented at the top of [`CustomMaps/MapBuilder.cs`](CustomMaps/MapBuilder.cs), and
[`recipes/`](recipes) and [`recipes-dev/`](recipes-dev) hold working examples. Custom maps reuse the terrain of an
existing map; new terrain is not possible this way. Positions and plot ids come from the game's map data, which you
can dump from your own copy with the ScenarioDump plugin below.

Setting `Diagnostics = true` in `BepInEx/config/narfman0.dow4.custommaps.cfg` writes every built map to
`BepInEx/dumps/CustomMaps/built/` so you can see what a recipe produced.

## The game's own editor (experimental)

The developers' in-game editor is still inside the retail game. `MapEditor/` is a second plugin,
`DoW4MapEditor.dll`, that opens it with a hotkey and keeps it from writing to the game's files. It is a separate mod
with its own zip (`tools/package.sh MapEditor`) and its own [README](MapEditor/README.md); it is not in the Custom
Maps release zip.

- **Open and close:** Ctrl+Shift+E during a single-player match (change `Hotkey` in
  `BepInEx/config/narfman0.dow4.mapeditor.cfg`; not F5 or F9, which are the game's quick save and quick load). The
  match ends when the editor opens; closing the editor reloads the map and starts it again.
- **Saving:** the editor saves by writing into the game's config, and it does that by itself the moment it opens.
  The plugin answers those writes instead and keeps the files under `BepInEx/mapeditor/sessions/<start time>/`:
  `opened/` is the map as the editor found it, `saved/` is what a save wrote. For the rest of that run of the game,
  the saved files are handed back when the game reads them, so closing the editor plays the edited map.
- **Making a map of it:** `tools/editor_import.py <scenario id> --name MyMap` turns the newest save of that map
  into `packs/<Biome>_<World>_Custom_MyMap_<N>P/`, which CustomMaps loads from its `maps/` folder. A pack holds game
  data, so it is for your own use, not for sharing.
- **Restart afterwards:** opening the editor changes the map held in memory. Restart the game before playing
  multiplayer or anything that should use the unedited maps.
- **Left behind:** the editor keeps its window layout in `imgui.ini` next to `DawnOfWar4.exe` and its settings in
  the game's user-data folder. Both are safe to delete.

State of testing, all from unattended runs (nobody has worked in the editor by hand yet):

- On one of the game's own maps: the editor opens, what it writes on opening and on save is kept and not written,
  closing reads the saved files back, and the match starts again.
- On a CustomMaps map: it opens with the map's data and saves, and a saved change is what the game loads
  afterwards. It then refuses to close, because its own check rejects the added players' colours and the map's base
  blueprints; quit the game instead. The save is kept either way.
- Not tested: whether the editor's controls respond to mouse and keyboard, and any edit made by hand.

## Building from source

You need a .NET SDK (8 or newer) and a copy of the game's `BepInEx/core` and `BepInEx/interop` folders in `ref/`
(they appear once the game has been started with BepInEx installed).

```sh
tools/build.sh              # builds CustomMaps into build/CustomMaps/
tools/package.sh            # builds and makes dist/DoW4CustomMaps-<version>.zip
tools/build.sh MapEditor    # builds the editor plugin into build/MapEditor/
```

The plugin cannot be built on GitHub's servers, because compiling needs assemblies generated from the game.

## Repository layout

| Path | What it is |
|---|---|
| `CustomMaps/` | The plugin. `MapBuilder.cs` applies recipes and uses no game types, so it runs outside the game too. |
| `recipes/` | Recipes that go into the release. |
| `recipes-dev/` | Test recipes (a 6-player Labyrinth with the two sides swapped). |
| `ScenarioDump/` | Developer plugin: writes every scenario, battlefield and skirmish battle plan to JSON. |
| `FileTrace/` | Developer plugin: logs which config files the game reads; used to find the base layouts. |
| `AutoPlay/` | Developer plugin: starts a scenario and plays it AI against AI unattended, with screenshots and a log of every spawn. Inert unless a request file is present. |
| `MapEditor/` | Plugin that opens the game's own editor and keeps its saves out of the game's files (see above). |
| `tools/editor_import.py` | Turns what the editor saved into a map pack. |
| `tools/editorcheck/` | Checks the MapEditor plugin's own logic outside the game. |
| `tools/install.sh` | Copies built plugins to the machine the game is on, over ssh. |
| `tools/make_pack.py` | Reference implementation of the map builder, working on a local dump. |
| `tools/buildcheck/` | Runs `MapBuilder.cs` outside the game and compares its output with `make_pack.py`'s. |
| `tools/survey.py` | Ranks the game's maps by room for extra bases and proposes mirrored pairs of base sites. |
| `tools/propose.py` | Drafts a whole recipe for a map: base sites, plots to remove, muster points, turret plots and resource points. Six of the shipped recipes started as its output. |
| `tools/draw_map.py`, `tools/mapgeo.py` | Draw a map's walkable area and plots; measure clearance when choosing positions. |
| `tools/autorun.sh` | Runs the game unattended on a Linux machine over ssh for testing. |
| `tools/batchrun.sh` | A queue of such runs for leaving overnight: whole matches, lobby checks, editor checks, draft recipes. |
| `tools/runcheck.py` | Summarises such a run against the recipe: bases, teams, what the new players built, resource points. |

The developer tools work on a dump of your own game data in `dumps/`, which is deliberately not in this repository.

## License and credits

MIT, see [LICENSE](LICENSE). Built on [BepInEx](https://github.com/BepInEx/BepInEx).

This is an unofficial fan-made mod. It is not affiliated with or endorsed by KING Art Games, the game's publisher,
Games Workshop or anyone else connected with Dawn of War IV. Warhammer 40,000: Dawn of War IV and all related
names are the property of their owners.
