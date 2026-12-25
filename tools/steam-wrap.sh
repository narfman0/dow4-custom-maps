#!/usr/bin/env bash
# Steam launch option for Dawn of War IV on a test machine:   /path/to/steam-wrap.sh %command%
#
# Steam has to start the game itself (its exe checks that), so test runs start through Steam like any other launch and
# this script decides what is started. With ~/.config/dow4-test/next present (written by the test tools: one sandbox
# folder per line, see sandbox.sh) it starts those test copies without a window; without it, the installed game starts
# as always. The file is used once.
export WINEDLLOVERRIDES="winhttp=n,b"
NEXT=$HOME/.config/dow4-test/next
[ -s "$NEXT" ] || exec "$@"
mapfile -t BOXES < "$NEXT"
rm -f "$NEXT"
HERE=$(cd "$(dirname "$(readlink -f "$0")")" && pwd)
for b in "${BOXES[@]}"; do
  [ -n "$b" ] || continue
  LAUNCHED_BY_STEAM=1 "$HERE/sandbox.sh" run "$b" "$@" > "$b/run.log" 2>&1 &
done
wait
