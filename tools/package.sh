#!/usr/bin/env bash
# Make the release zip dist/DoW4CustomMaps-<version>.zip. It unpacks into the game folder (next to DawnOfWar4.exe)
# and holds the plugin and the recipes in recipes/ - no game data.
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/CustomMaps/CustomMaps.csproj")
"$ROOT/tools/build.sh" CustomMaps
STAGE=$(mktemp -d)
TARGET="$STAGE/BepInEx/plugins/DoW4CustomMaps"
mkdir -p "$TARGET/recipes" "$ROOT/dist"
cp "$ROOT/build/CustomMaps/DoW4CustomMaps.dll" "$ROOT/README.md" "$ROOT/LICENSE" "$TARGET/"
cp "$ROOT"/recipes/*.json "$TARGET/recipes/"
OUT="$ROOT/dist/DoW4CustomMaps-$VERSION.zip"
rm -f "$OUT"
(cd "$STAGE" && zip -qr "$OUT" BepInEx)
rm -rf "$STAGE"
unzip -l "$OUT"
