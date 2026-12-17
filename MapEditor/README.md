# DoW4 Map Editor

A BepInEx plugin for Warhammer 40,000: Dawn of War IV that opens the editor the developers left inside the game
(their in-game mission and map editor), and keeps that editor from writing to the game's files.

**Status: experimental, and not yet used by hand.** Opening, saving and closing were tested by a script, on Linux
(Proton), game Patch 1 (build 27288060). Whether the editor's panels respond to mouse and keyboard in the retail
game is not known yet. Single-player only.

## What it does

- **Ctrl+Shift+E** during a single-player match opens the editor on the map you are playing. The match ends when
  it opens. The same key closes it; the map is loaded again and the match starts over.
- The editor saves by writing into the game's own config, and it does that by itself the moment it opens. This
  plugin catches every such write, deletion and new folder, and puts the files in
  `BepInEx/mapeditor/sessions/<start time>/` instead: `opened/` is the map as the editor found it, `saved/` is
  what a save wrote. Nothing in the game folder is changed.
- Until you quit the game, your saved version is what the game reads back, so closing the editor plays the map
  with your changes.
- If the plugin cannot install every one of its write hooks, it keeps the editor closed.

## Install

1. Install the **DoW4 BepInEx Pack** from Nexus Mods and start the game once.
2. Unpack the zip into the game folder, next to `DawnOfWar4.exe`. It adds `BepInEx/plugins/DoW4MapEditor/`.

To remove it, delete `BepInEx/plugins/DoW4MapEditor/`. `BepInEx/mapeditor/` holds your sessions and the log.

## Things to know

- **Restart the game after using the editor**, before multiplayer or anything that should use the unedited maps.
  Opening the editor changes the map the game holds in memory.
- **Your edits last until you quit.** A saved session stays on disk, but the game does not load it again by itself.
  Turning a session into a map in the skirmish list is done with `tools/editor_import.py` from the
  [source repository](https://github.com/narfman0/dow4-custom-maps) and needs the DoW4 Custom Maps plugin. A saved
  session contains game data: keep it to yourself.
- **Do not use F5 or F9 as the hotkey.** They are the game's quick save and quick load, and the game acts on them
  too. The key is `Hotkey` in `BepInEx/config/narfman0.dow4.mapeditor.cfg`.
- **Maps from DoW4 Custom Maps** open and save, but the editor then refuses to close on them (its own check
  rejects the added players' colours and base blueprints). Quit the game instead; the save is kept.
- **Minimap pictures are off.** On save the editor wants to render one into the game folder; set `BakeMinimap`
  in the config file to allow it.
- The editor leaves its window layout in `imgui.ini` next to `DawnOfWar4.exe`. It is safe to delete.
- If the key does nothing, `BepInEx/mapeditor/mapeditor.log` says why. The game only opens its editor in a local
  match that is running, not in the menus, a replay or multiplayer.

Unofficial fan-made mod, not affiliated with the game's developer or publisher. MIT licence.
