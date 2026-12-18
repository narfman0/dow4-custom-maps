#!/usr/bin/env bash
# Make the release zip dist/DoW4CustomMaps-<version>.zip. It unpacks into the game folder (next to DawnOfWar4.exe)
# and holds the plugin and the recipes in recipes/ - no game data. NOBUILD=1 packs the DLL already in build/ (a
# rebuild gives a different file, so a release is packed around the DLL that was tested).
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/CustomMaps/CustomMaps.csproj")
if ! grep -q "BepInPlugin(.*\"$VERSION\")" "$ROOT/CustomMaps/Plugin.cs"; then
  echo "CustomMaps.csproj says $VERSION but the BepInPlugin attribute in Plugin.cs does not: bump both." >&2
  exit 1
fi
if [ "${NOBUILD:-0}" != 1 ]; then "$ROOT/tools/build.sh" CustomMaps; fi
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
