#!/usr/bin/env bash
# Every text of the game from one short start of the sandbox: dumps/build-<build>/texts.tsv (the language the sandbox runs in: English)
# and texts-<code>.tsv for every language the game has (git-ignored, game data, never publish). About 2 minutes once the sandbox is free; waits for other sessions' runs.
#   tools/textdump.sh [build id, default 27447005]
# Needs build/TextDump and build/AutoPlay (tools/build.sh TextDump AutoPlay) and ../dow4-factions (tools/box_wait.sh).
set -euo pipefail
cd "$(dirname "$(readlink -f "$0")")/.."
BUILD=${1:-27447005}; B=~/dow4-test/box1/game/DawnOfWar4/BepInEx
[ -f build/TextDump/DoW4TextDump.dll ] || { echo "build it first: tools/build.sh TextDump" >&2; exit 2; }
. ../dow4-factions/tools/box_wait.sh; box_wait || exit 3
if [ -n "${DIRECT:-}" ]; then :   # no Steam needed
else S=$(pgrep -u "$USER" -x steam | tail -1 || true)
if [ -z "$S" ]; then tools/steam-isolated.sh start
elif [ "$(readlink "/proc/$S/ns/net")" = "$(readlink /proc/self/ns/net)" ]; then echo "a Steam with a network runs here" >&2; exit 3; fi; fi
trap 'kill $BOX_MARK 2>/dev/null; rm -rf "$B/plugins/DoW4TextDump"' EXIT
rm -rf "$B/dumps/TextDump"; mkdir -p "$B/plugins/DoW4TextDump"; cp build/TextDump/DoW4TextDump.dll "$B/plugins/DoW4TextDump/"
tools/boxrun.sh textdump '{"scenario": "HiveCity_Manufactorum_Custom_OrkTest_6P", "mode": "lobby", "start": false, "seconds": 5, "maxSeconds": 240, "fast": true}'
mkdir -p "dumps/build-$BUILD"; cp "$B"/dumps/TextDump/texts*.tsv "dumps/build-$BUILD/"
wc -l "dumps/build-$BUILD"/texts*.tsv
