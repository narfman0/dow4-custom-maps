#!/usr/bin/env bash
# Steam launch option for Dawn of War IV on a test machine:   /path/to/steam-wrap.sh %command%
#
# Steam has to start the game itself (its exe checks that), so test runs start through Steam like any other launch and
# this script decides what is started. With ~/.config/dow4-test/next present (written by the test tools: one sandbox
# folder per line, see sandbox.sh) it starts those test copies without a window; without it, the installed game starts
# as always. The file is used once. Steam starts a game only once at a time: while copies run, this script takes further lines
# of a new file and starts those beside them, and it ends with the last one. It holds next.host locked for as long as it does that.
export WINEDLLOVERRIDES="winhttp=n,b"
NEXT=$HOME/.config/dow4-test/next
[ -s "$NEXT" ] || exec "$@"
HERE=$(cd "$(dirname "$(readlink -f "$0")")" && pwd)
exec 8>"$NEXT.lock" 9>"$NEXT.host"; flock 9
while :; do
  flock 8; BOXES=()
  if [ -s "$NEXT" ]; then mapfile -t BOXES < "$NEXT"; rm -f "$NEXT"
  elif [ -z "$(jobs -rp)" ]; then exit 0; fi      # both locks go together: whoever adds a line now finds nobody here and asks Steam
  flock -u 8
  for b in "${BOXES[@]}"; do
    [ -n "$b" ] || continue
    LAUNCHED_BY_STEAM=1 "$HERE/sandbox.sh" run "$b" "$@" > "$b/run.log" 2>&1 8>&- 9>&- &
  done
  sleep 1 8>&- 9>&-
done
