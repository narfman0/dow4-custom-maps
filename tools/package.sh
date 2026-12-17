#!/usr/bin/env bash
# Make a release zip in dist/. It unpacks into the game folder (next to DawnOfWar4.exe) and holds no game data.
#   tools/package.sh              dist/DoW4CustomMaps-<version>.zip: the plugin and the recipes in recipes/
#   tools/package.sh MapEditor    dist/DoW4MapEditor-<version>.zip: the editor plugin
# The version comes from the plugin's csproj. NOBUILD=1 packs the DLL already in build/ (a rebuild gives a
# different file, so a release is packed around the DLL that was tested).
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
PLUGIN=${1:-CustomMaps}
VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/$PLUGIN/$PLUGIN.csproj")
if [ "${NOBUILD:-0}" != 1 ]; then "$ROOT/tools/build.sh" "$PLUGIN"; fi
STAGE=$(mktemp -d)
TARGET="$STAGE/BepInEx/plugins/DoW4$PLUGIN"
mkdir -p "$TARGET" "$ROOT/dist"
cp "$ROOT/build/$PLUGIN/DoW4$PLUGIN.dll" "$ROOT/LICENSE" "$TARGET/"
if [ "$PLUGIN" = CustomMaps ]; then
  cp "$ROOT/README.md" "$TARGET/"
  mkdir -p "$TARGET/recipes"; cp "$ROOT"/recipes/*.json "$TARGET/recipes/"
else
  cp "$ROOT/$PLUGIN/README.md" "$TARGET/"
fi
OUT="$ROOT/dist/DoW4$PLUGIN-$VERSION.zip"
rm -f "$OUT"
(cd "$STAGE" && zip -qr "$OUT" BepInEx)
rm -rf "$STAGE"
unzip -l "$OUT"
