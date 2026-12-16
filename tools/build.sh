#!/usr/bin/env bash
# Build plugins into build/<Plugin>/.  Usage: tools/build.sh [CustomMaps AutoPlay ScenarioDump FileTrace]
# (default: CustomMaps)
#
# Needs a .NET SDK (8 or newer; set DOTNET to its path if it is not on PATH) and a reference folder holding
# copies of the game's BepInEx/core and BepInEx/interop folders. Those appear once the game has been started with
# BepInEx installed. Default location: ref/ in this repo (set DOW4_REF to use another).
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
REF=${DOW4_REF:-$ROOT/ref}
DOTNET=${DOTNET:-dotnet}
if [ ! -d "$REF/core" ] || [ ! -d "$REF/interop" ]; then
  echo "No reference assemblies at $REF: copy the game's BepInEx/core and BepInEx/interop folders there." >&2
  exit 1
fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
for plugin in "${@:-CustomMaps}"; do
  "$DOTNET" build "$ROOT/$plugin" -c Release -p:RefDir="$REF" -o "$ROOT/build/$plugin" -v q
done
