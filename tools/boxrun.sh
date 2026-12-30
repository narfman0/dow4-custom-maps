#!/usr/bin/env bash
# One run of the sandbox ~/dow4-test/box1 on this machine, without a window; waits for the game to quit and leaves the
# logs and shots in ~/dow4-test/runs/<name>:   tools/boxrun.sh <name> '<AutoPlay request json>'
# Before the first run: tools/steam-isolated.sh start. Faction packs go in the sandbox's own plugins/DoW4Factions.
# With Steam offline the lobby makes its player rows late: put a pack in a slot whose recipe faction is its donor
# (Eldar on HiveCity_Manufactorum_Custom_OrkTest_6P: LobbySlots = 3:eld), or the match crashes while loading.
cd "$(dirname "$(readlink -f "$0")")/.." || exit 1
MAIN=$(dirname "$(git rev-parse --path-format=absolute --git-common-dir)")
NAME=$1; O=~/dow4-test/runs/$NAME; B=~/dow4-test/box1/game/DawnOfWar4/BepInEx; mkdir -p "$O" "$B/plugins/DoW4CustomMaps/maps"
cp build/AutoPlay/DoW4AutoPlay.dll "$B/plugins/DoW4AutoPlay/"; rsync -a "$MAIN/packs/" "$B/plugins/DoW4CustomMaps/maps/"
P=$(pgrep -u "$USER" -x plasmashell | head -1)
while IFS= read -r l; do export "${l?}"; done < <(tr '\0' '\n' < /proc/"$P"/environ | grep -E '^(DISPLAY|WAYLAND_DISPLAY|XDG_RUNTIME_DIR|DBUS_SESSION_BUS_ADDRESS|XAUTHORITY)=')
env -u LD_LIBRARY_PATH -u QT_PLUGIN_PATH kscreen-doctor --dpms on >/dev/null 2>&1
rm -rf "$B/autoplay/shots" "$B"/autoplay/{autoplay.log,status.json,ticks.tsv}; printf '%s' "$2" > "$B/autoplay/request.json"
mkdir -p ~/.config/dow4-test; echo ~/dow4-test/box1 > ~/.config/dow4-test/next
(setsid nohup python3 tools/probe_start.py ~/dow4-test/box1 "$O/probe.txt" >/dev/null 2>&1 &)
date '+launch %T'
tools/steam-isolated.sh launch || exit 1
seen=0
# as long as the request allows the match to last, and 10 minutes for start and loading: leaving earlier frees the sandbox under a running game
LAST=$(python3 -c "import json,sys;print(max(900, int(json.loads(sys.argv[1]).get('maxSeconds', 0)) + 600))" "$2"); END=$((SECONDS + LAST)); i=0
while [ $SECONDS -lt $END ]; do sleep 1; i=$((i + 1)); if ps -eo args | grep -q '^[A-Z]:.*[D]oW4Test.exe'; then seen=1; elif [ $seen = 1 ]; then break; elif [ "$i" -gt 90 ]; then echo "never started"; grep GameAction ~/.local/share/Steam/logs/console_log.txt | tail -2; break; fi; done
# hung: it would keep the sandbox busy for everybody
[ $SECONDS -lt $END ] || { echo "STILL RUNNING after $LAST s: closed by force, the logs below are not complete"; tools/sandbox.sh stop ~/dow4-test/box1; sleep 3; }
date '+quit %T'; rsync -a "$B/autoplay/" "$O/"; cp ~/dow4-test/box1/prefix/pfx/drive_c/users/steamuser/AppData/LocalLow/KingArt\ GmbH/DawnOfWar4/Player.log "$O/"; cp "$B/LogOutput.log" "$O/"
