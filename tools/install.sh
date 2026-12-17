#!/usr/bin/env bash
# Developer tool: copy freshly built plugins to the machine the game is installed on (Linux, Steam, over ssh).
# Usage: DOW4_HOST=<ssh name> tools/install.sh MapEditor [CustomMaps AutoPlay ...]
# Run tools/build.sh for the same plugins first. Refuses while the game is running. DOW4_BEPINEX overrides the
# BepInEx folder (relative to the home directory on that machine).
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
HOST=${DOW4_HOST:?set DOW4_HOST to the ssh name of the machine the game runs on}
G=${DOW4_BEPINEX:-.local/share/Steam/steamapps/common/DawnOfWar4/DawnOfWar4/BepInEx}
SSH="ssh -o BatchMode=yes $HOST"
[ $# -gt 0 ] || { echo "name at least one plugin, for example: tools/install.sh MapEditor" >&2; exit 1; }
if $SSH "ps -eo args | grep -qE '[D]awnOfWar4\.exe'"; then echo "the game is running; close it first" >&2; exit 1; fi
for pl in "$@"; do
  f="$ROOT/build/$pl/DoW4$pl.dll"
  [ -f "$f" ] || { echo "$f is missing: run tools/build.sh $pl" >&2; exit 1; }
  $SSH "mkdir -p ~/$G/plugins/DoW4$pl"
  scp -q -o BatchMode=yes "$f" "$HOST:$G/plugins/DoW4$pl/"
  echo "installed DoW4$pl.dll ($(sha256sum "$f" | cut -c1-16)) on $HOST"
done
