#!/usr/bin/env bash
# One run of the sandbox ~/dow4-test/box1 (or env DOW4_BOX) on this machine, without a window; waits for the game to quit and leaves the
# logs and shots in ~/dow4-test/runs/<name>:   tools/boxrun.sh <name> '<AutoPlay request json>'
# Runs in two different sandboxes may overlap: Steam starts a game only once, so the second is started by the first one's steam-wrap.sh.
# With DIRECT=1 in the environment the run needs no Steam: tools/unwrap_dow4.py (see there).
# Before the first run: tools/steam-isolated.sh start. Faction packs go in the sandbox's own plugins/DoW4Factions.
# With Steam offline the lobby makes its player rows late: put a pack in a slot whose recipe faction is its donor
# (Eldar on HiveCity_Manufactorum_Custom_OrkTest_6P: LobbySlots = 3:eld), or the match crashes while loading.
cd "$(dirname "$(readlink -f "$0")")/.." || exit 1
MAIN=$(dirname "$(git rev-parse --path-format=absolute --git-common-dir)")
BOX=${DOW4_BOX:-$HOME/dow4-test/box1}; NAME=$1; O=~/dow4-test/runs/$NAME; B=$BOX/game/DawnOfWar4/BepInEx; mkdir -p "$O" "$B/plugins/DoW4CustomMaps/maps"
cp build/AutoPlay/DoW4AutoPlay.dll "$B/plugins/DoW4AutoPlay/"; rsync -a "$MAIN/packs/" "$B/plugins/DoW4CustomMaps/maps/"
. tools/screen-env.sh
env -u LD_LIBRARY_PATH -u QT_PLUGIN_PATH kscreen-doctor --dpms on >/dev/null 2>&1
rm -rf "$B/autoplay/shots" "$B"/autoplay/{autoplay.log,status.json,ticks.tsv}; printf '%s' "$2" > "$B/autoplay/request.json"
NEXT=~/.config/dow4-test/next; mkdir -p ~/.config/dow4-test
unlist() { ( flock 9; [ ! -e "$NEXT" ] || sed -i "\\#^$BOX\$#d" "$NEXT" ) 9>"$NEXT.lock"; }
listed() { grep -qxF "$BOX" "$NEXT" 2>/dev/null; }
hosted() { ! flock -n "$NEXT.host" true; }      # a steam-wrap.sh is at work and takes new lines
in_steam() { ps -eo args | grep -q '^[^ ]*/reaper SteamLaunch AppId=2272360 '; }
up() { ps -eo args | grep '^[A-Z]:.*DoW4Test\.exe' | grep -qF "\\$(basename "$BOX")\\"; }
# A match can run away with the memory (2026-12-30: a stratagem whose force data the game never loads threw on every tick, filled 60 GB in half a minute and took the machine down).
# A normal one needs 9 to 12 GB. Above BOX_MEM GB, or when the machine has less than 2 GB left, our own game is closed.
MEM=${BOX_MEM:-$(awk '/^MemTotal/{g = $2 / 1048576 / 2 + 2; print int(g > 20 ? 20 : g)}' /proc/meminfo)}
too_big() {
  local r a; r=$(ps -eo rss=,args= | grep -E '^ *[0-9]+ [A-Z]:.*DoW4Test\.exe' | grep -F "\\$(basename "$BOX")\\" | awk '{s += $1} END {print int(s / 1048576)}')
  a=$(awk '/^MemAvailable/{print int($2 / 1048576)}' /proc/meminfo)
  [ "$r" -ge "$MEM" ] || { [ "$a" -lt 2 ] && [ "$r" -ge 8 ]; } || return 1
  echo "MEMORY: the game had $r GB (limit $MEM), $a GB were left on the machine: closed by force at $(date +%T), the logs below are not complete"; }
# only for a run through Steam: a steam-wrap.sh at work for another sandbox would start a DIRECT run a second time
unlist; trap unlist EXIT; [ -n "${DIRECT:-}" ] || ( flock 9; echo "$BOX" >> "$NEXT" ) 9>"$NEXT.lock"
# DIRECT=1: without Steam. The sandbox's exe is the game's own program without Valve's wrapper (tools/unwrap_dow4.py),
# which starts by hand; the game finds no Steam API and plays. No Steam client, no launch dialog, several runs side
# by side as the graphics memory allows. Like the Steam of the other runs it has no network (no-net.sh). The shipped exe is the
# one of the game folder this sandbox was made from; it goes back into the sandbox when this run ends.
if [ -n "${DIRECT:-}" ]; then
  S=$HOME/.local/share/Steam; EXE=$BOX/game/DawnOfWar4/DoW4Test.exe
  DOW4_GAME_EXE=$(dirname "$(readlink -f "$BOX/game/DawnOfWar4/DoW4Test_Data")")/DawnOfWar4.exe; export DOW4_GAME_EXE
  [ -f "$DOW4_GAME_EXE" ] || { echo "DIRECT=1: no game exe at $DOW4_GAME_EXE"; exit 2; }
  trap 'unlist; cp "$DOW4_GAME_EXE" "$EXE"' EXIT
  python3 tools/unwrap_dow4.py build "$EXE" || exit 2
  # gamescope crashes in its own clean-up when the game has closed (mars, every time; harmless): no core dump of that, but still one of the game
  ( ulimit -S -c 0; LAUNCHED_BY_STEAM=1 DIRECT=1 exec tools/no-net.sh tools/sandbox.sh run "$BOX" prlimit --core=unlimited: "$S/steamapps/common/SteamLinuxRuntime_4/_v2-entry-point" --verb=waitforexitandrun -- "$S/steamapps/common/Proton - Experimental/proton" waitforexitandrun "$DOW4_GAME_EXE" ) > "$BOX/run.log" 2>&1 &
  sleep 2
fi
(setsid nohup python3 tools/probe_start.py "$BOX" "$O/probe.txt" >/dev/null 2>&1 &)
date '+launch %T'
# The game said goodbye (status.json "Quitting") more than BOX_QUIT seconds ago and is still there: it hangs on its way out. 2027-01-02: 22 minutes, and every film run waited.
QUIT=${BOX_QUIT:-90}
stuck() {
  local f=$B/autoplay/status.json; [ -f "$f" ] && grep -q '"phase":"Quitting"' "$f" && [ $(($(date +%s) - $(stat -c %Y "$f"))) -ge "$QUIT" ] || return 1
  echo "HUNG AT THE EXIT: $QUIT s after the game closed its match it was still there: closed by force at $(date +%T); the logs are complete up to the goodbye"; }
seen=0; asked=-99
# as long as the request allows the match to last, and 10 minutes for start and loading: leaving earlier frees the sandbox under a running game
LAST=$(python3 -c "import json,sys;print(max(900, int(json.loads(sys.argv[1]).get('maxSeconds', 0)) + 600))" "$2"); END=$((SECONDS + LAST)); i=0
while [ $SECONDS -lt $END ]; do
  # Steam ignores a start while it still counts the game as running, so ask again as long as nobody has taken our line
  if [ -z "${DIRECT:-}" ] && [ $seen = 0 ] && listed && ! hosted && ! in_steam && [ $((SECONDS - asked)) -ge 15 ]; then tools/steam-isolated.sh launch || exit 1; asked=$SECONDS; fi
  sleep 1; i=$((i + 1)); if up; then seen=1; if too_big || stuck; then tools/sandbox.sh stop "$BOX" 2>/dev/null; sleep 3; break; fi; elif [ $seen = 1 ]; then break; elif [ "$i" -gt 90 ]; then echo "never started"; grep GameAction ~/.local/share/Steam/logs/console_log.txt | tail -2; break; fi
done
# hung: it would keep the sandbox busy for everybody
[ $SECONDS -lt $END ] || { echo "STILL RUNNING after $LAST s: closed by force, the logs below are not complete"; tools/sandbox.sh stop "$BOX" 2>/dev/null; sleep 3; }
date '+quit %T'; rsync -a "$B/autoplay/" "$O/"; cp "$BOX"/prefix/pfx/drive_c/users/steamuser/AppData/LocalLow/KingArt\ GmbH/DawnOfWar4/Player.log "$O/"; cp "$B/LogOutput.log" "$O/"
