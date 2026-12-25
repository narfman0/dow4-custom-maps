#!/usr/bin/env bash
# Developer tool: run the game by itself on the machine it is installed on (Linux, Steam, reachable over ssh):
# install the recipes and the freshly built plugins, start a scenario with the AutoPlay plugin, wait for the game
# to quit, fetch logs and screenshots.
# Usage: DOW4_HOST=<ssh name> autorun.sh <scenario id> <seconds to play> <output dir> [seconds between screenshots]
# EXTRA='{"mode": "lobby", "views": [[x, y, "name"]], "viewsAt": 60}' adds request fields (a JSON object; see
# AutoPlay/Plugin.cs). WITH_EDITOR=1 installs the map editor plugin too (github.com/narfman0/dow4-map-editor, built
# in a checkout next to this one, or DOW4_MAPEDITOR_DLL). DOW4_BEPINEX overrides the BepInEx folder (relative to the
# home directory on that machine).
# FAST=1 cuts the time to the battle: the "fast" request field, and BepInEx does not load every interop assembly ahead
# of the plugins for this run (its config is put back afterwards). SPEED=5 plays the match at that game speed.
set -euo pipefail
SCENARIO=$1; SECONDS_TO_PLAY=$2; OUT=$3; SHOT=${4:-30}
ROOT=$(cd "$(dirname "$0")/.." && pwd)
HOST=${DOW4_HOST:?set DOW4_HOST to the ssh name of the machine the game runs on}
G=${DOW4_BEPINEX:-.local/share/Steam/steamapps/common/DawnOfWar4/DawnOfWar4/BepInEx}
SSH="ssh -o BatchMode=yes $HOST"
if $SSH "ps -eo args | grep -qE '[D]awnOfWar4\.exe'"; then echo "game is already running; not starting another"; exit 1; fi
# Maps are built in the game from recipes/ (and the test recipes in recipes-dev/). SYNC_PACKS=1 also installs the
# reference packs from packs/ (made by make_pack.py; a pack wins over a recipe with the same id).
STAGE=$(mktemp -d); mkdir -p "$STAGE/recipes" "$STAGE/maps"
cp "$ROOT"/recipes/*.json "$STAGE/recipes/"; cp "$ROOT"/recipes-dev/*.json "$STAGE/recipes/" 2>/dev/null || true
if [ "${SYNC_PACKS:-0}" = 1 ]; then cp -r "$ROOT"/packs/. "$STAGE/maps/"; fi
rsync -a --delete -e 'ssh -o BatchMode=yes' "$STAGE/recipes/" "$HOST:$G/plugins/DoW4CustomMaps/recipes/"
rsync -a --delete -e 'ssh -o BatchMode=yes' "$STAGE/maps/" "$HOST:$G/plugins/DoW4CustomMaps/maps/"
rm -rf "$STAGE"
for pl in CustomMaps AutoPlay; do f="$ROOT/build/$pl/DoW4$pl.dll"; if [ -f "$f" ]; then $SSH "mkdir -p ~/$G/plugins/DoW4$pl"; scp -q -o BatchMode=yes "$f" "$HOST:$G/plugins/DoW4$pl/"; fi; done
# WITH_EDITOR=1 also installs the map editor plugin (needed for the "editor" request fields).
if [ "${WITH_EDITOR:-0}" = 1 ]; then
  f=${DOW4_MAPEDITOR_DLL:-$ROOT/../dow4-map-editor/build/MapEditor/DoW4MapEditor.dll}
  [ -f "$f" ] || { echo "no map editor plugin at $f: build github.com/narfman0/dow4-map-editor or set DOW4_MAPEDITOR_DLL"; exit 1; }
  $SSH "mkdir -p ~/$G/plugins/DoW4MapEditor"; scp -q -o BatchMode=yes "$f" "$HOST:$G/plugins/DoW4MapEditor/"
fi
LIMIT=$((SECONDS_TO_PLAY + 600))
REQ=$(mktemp)
FAST=${FAST:-0} SPEED=${SPEED:-} python3 - "$SCENARIO" "$SECONDS_TO_PLAY" "$LIMIT" "$SHOT" "${EXTRA:-}" > "$REQ" <<'PY'
import json, os, sys
request = {"scenario": sys.argv[1], "seconds": float(sys.argv[2]), "maxSeconds": float(sys.argv[3]), "shotEvery": float(sys.argv[4])}
if os.environ["FAST"] == "1":
    request["fast"] = True
if os.environ["SPEED"]:
    request["speed"] = float(os.environ["SPEED"])
request.update(json.loads(sys.argv[5] or "{}"))
print(json.dumps(request))
PY
$SSH "mkdir -p ~/$G/autoplay && rm -f ~/$G/autoplay/status.json ~/$G/autoplay/autoplay.log ~/$G/autoplay/spawns.tsv && rm -rf ~/$G/autoplay/shots"
scp -q -o BatchMode=yes "$REQ" "$HOST:$G/autoplay/request.json"; rm -f "$REQ"
# Loading all ~190 interop assemblies up front takes 43 s under Proton; the plugins' own ones load when asked for.
CFG="$G/config/BepInEx.cfg"
preload() { $SSH "sed -i -E 's/^(PreloadIL2CPPInteropAssemblies = )[a-z]+/\\1$1/' ~/$CFG"; }
if [ "${FAST:-0}" = 1 ]; then preload false; trap 'preload true' EXIT; fi
$SSH "P=\$(pgrep -u \$USER -x steam | head -1); [ -n \"\$P\" ] || { echo 'Steam is not running'; exit 1; }
eval \$(tr '\0' '\n' < /proc/\$P/environ | grep -E '^(DISPLAY|WAYLAND_DISPLAY|XDG_RUNTIME_DIR|DBUS_SESSION_BUS_ADDRESS|XAUTHORITY)=' | sed 's/^/export /')
(setsid nohup steam steam://rungameid/2272360 >/tmp/dow4_steam_launch.log 2>&1 &)"
echo "launched; waiting"
seen=0
STEP=10; [ "${FAST:-0}" = 1 ] && STEP=2
for i in $(seq 1 $(( (LIMIT + 300) / STEP ))); do
  sleep $STEP
  running=$($SSH "ps -eo args | grep -cE '[D]awnOfWar4\.exe' || true")
  if [ "$running" != "0" ]; then seen=1; fi
  if [ "$seen" = 1 ] && [ "$running" = "0" ]; then break; fi
  if [ "$seen" = 0 ] && [ "$i" -gt $((300 / STEP)) ]; then echo "game never started"; $SSH "rm -f ~/$G/autoplay/request.json"; break; fi
  if [ $((i % (60 / STEP))) = 0 ]; then $SSH "cat ~/$G/autoplay/status.json 2>/dev/null" || true; echo; fi
done
mkdir -p "$OUT"
$SSH "cp ~/.local/share/Steam/steamapps/compatdata/2272360/pfx/drive_c/users/steamuser/AppData/LocalLow/KingArt\ GmbH/DawnOfWar4/Player.log ~/$G/autoplay/Player.log; cp ~/$G/dumps/CustomMaps/custommaps.log ~/$G/autoplay/ 2>/dev/null; rm -rf ~/$G/autoplay/built; cp -r ~/$G/dumps/CustomMaps/built ~/$G/autoplay/ 2>/dev/null; cp ~/$G/LogOutput.log ~/$G/autoplay/ 2>/dev/null; rm -rf ~/$G/autoplay/mapeditor; if [ -f ~/$G/mapeditor/mapeditor.log ]; then mkdir -p ~/$G/autoplay/mapeditor; cp ~/$G/mapeditor/mapeditor.log ~/$G/autoplay/mapeditor/; L=\$(ls -d ~/$G/mapeditor/sessions/*/ 2>/dev/null | tail -1); [ -n \"\$L\" ] && cp -r \"\$L\" ~/$G/autoplay/mapeditor/; fi" || true
rsync -a --delete -e 'ssh -o BatchMode=yes' "$HOST:$G/autoplay/" "$OUT/"
echo "--- autoplay.log"; cut -c1-300 "$OUT/autoplay.log"
echo "--- results in $OUT"; ls "$OUT" "$OUT/shots" | tr '\n' ' '
