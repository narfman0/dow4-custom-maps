#!/usr/bin/env bash
# Developer tool: a queue of unattended runs (tools/autorun.sh), one after the other, for leaving overnight.
# Usage: DOW4_HOST=<ssh name> tools/batchrun.sh <log dir> <step> [<step> ...]
#   match:<scenario id>:<run dir>:<max seconds of play>   AI on every slot; quits when the game decides the match
#   lobby:<scenario id>:<run dir>:<seconds>               through the skirmish lobby, as a player would start it
#   editor:<scenario id>:<run dir>                        open the game's editor, save, close (see WITH_EDITOR in autorun.sh)
#   draft:<recipe json>:<run dir>:<seconds>               a recipe that is not in recipes/ yet, through the lobby
# WAIT_UNTIL=HHMM  wait until then for the machine to answer before giving up (default: do not wait)
# STOP_AFTER=HHMM  start no new run after this time of day (default 0615); times are read as "tonight"
# The game is killed if it is still up after a run, and the machine's screen is kept awake while a run is on.
set -uo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
HOST=${DOW4_HOST:?set DOW4_HOST to the ssh name of the machine the game runs on}
LOGDIR=$1; shift
mkdir -p "$LOGDIR"; LOG="$LOGDIR/batch.log"
SSH="ssh -o BatchMode=yes -o ConnectTimeout=8 $HOST"
say() { echo "$(date +%H:%M:%S) $*" | tee -a "$LOG"; }
# Minutes since yesterday noon, so that 23:50 < 00:10 < 06:15.
clock() { local h=$((10#${1:0:2})) m=$((10#${1:2:2})); echo $(( ((h + 12) % 24) * 60 + m )); }
now() { clock "$(date +%H%M)"; }
running() { $SSH "ps -eo args | grep -cE '[D]awnOfWar4\.exe' || true" 2>/dev/null; }

if ! $SSH true 2>/dev/null; then
  if [ -z "${WAIT_UNTIL:-}" ]; then say "$HOST does not answer; nothing run"; exit 2; fi
  say "$HOST does not answer; waiting until ${WAIT_UNTIL}"
  until $SSH true 2>/dev/null; do
    if [ "$(now)" -ge "$(clock "$WAIT_UNTIL")" ]; then say "$HOST did not come back by ${WAIT_UNTIL}; nothing run"; exit 2; fi
    sleep 60
  done
  say "$HOST is back; giving it two minutes to settle"; sleep 120
fi

STOP=$(clock "${STOP_AFTER:-0615}")
status=0
for step in "$@"; do
  IFS=: read -r kind a b c <<< "$step"
  if [ "$(now)" -ge "$STOP" ]; then say "SKIPPED (past ${STOP_AFTER:-0615}): $step"; continue; fi
  if [ "$(running)" != "0" ]; then say "the game is up before $step; stopping the queue"; status=3; break; fi
  out="$ROOT/$b"; secs=${c:-0}; extra='{}'; editor=0; scenario=$a; cleanup=""
  case $kind in
    match) extra='{"untilFinished": true}'; shot=300 ;;
    lobby) extra='{"mode": "lobby"}'; shot=60 ;;
    editor) extra='{"editor": 30, "editorEdit": true, "editorSave": true, "editorClose": true}'; secs=150; shot=0; editor=1 ;;
    draft)
      scenario=$(python3 -c 'import json,re,sys; print(json.loads("\n".join(re.sub(r"^\s*//.*$", "", l) for l in open(sys.argv[1]).read().splitlines()))["id"])' "$ROOT/$a")
      cleanup="$ROOT/recipes-dev/zz-draft-$scenario.json"; cp "$ROOT/$a" "$cleanup"
      extra='{"mode": "lobby"}'; shot=60 ;;
    *) say "unknown step $step"; continue ;;
  esac
  say "START $kind $scenario -> $b (up to $secs s of play)"
  # Wake the screen and keep it from blanking or locking for the length of the run (the hold ends by itself).
  # With the screen off, Steam's own window stops responding and a launch waits until the screen comes back.
  $SSH "P=\$(pgrep -u \$USER -x steam | head -1); [ -n \"\$P\" ] && eval \$(tr '\\0' '\\n' < /proc/\$P/environ | grep -E '^(DISPLAY|WAYLAND_DISPLAY|XDG_RUNTIME_DIR|DBUS_SESSION_BUS_ADDRESS)=' | sed 's/^/export /') && (setsid nohup kde-inhibit --power --screenSaver sleep $((secs + 900)) >/dev/null 2>&1 &) && kscreen-doctor --dpms on >/dev/null 2>&1" 2>/dev/null || true
  sleep 5
  WITH_EDITOR=$editor EXTRA="$extra" "$ROOT/tools/autorun.sh" "$scenario" "$secs" "$out" "$shot" > "$LOGDIR/$(basename "$b").out" 2>&1
  code=$?
  [ -n "$cleanup" ] && rm -f "$cleanup"
  if [ "$(running)" != "0" ]; then
    say "the game is still up after $b; killing it"
    $SSH "pkill -f '[D]awnOfWar4\.exe'; sleep 20; pkill -9 -f '[D]awnOfWar4\.exe'" 2>/dev/null || true
    sleep 15
  fi
  if grep -q 'Steam is not running\|game never started\|game is already running' "$LOGDIR/$(basename "$b").out"; then
    say "END $b: the game did not start ($(grep -m1 'Steam is not running\|game never started\|game is already running' "$LOGDIR/$(basename "$b").out")); stopping the queue"
    # A request left behind would take over the next launch, whoever starts it.
    $SSH "rm -f ~/${DOW4_BEPINEX:-.local/share/Steam/steamapps/common/DawnOfWar4/DawnOfWar4/BepInEx}/autoplay/request.json" 2>/dev/null || true
    status=4; break
  fi
  if [ ! -f "$out/autoplay.log" ]; then say "END $b: autorun exit $code, no autoplay.log"; continue; fi
  say "END $b: autorun exit $code | $(grep -E 'finished:|phase Quitting' "$out/autoplay.log" | cut -c14-150 | tr '\n' '|')"
  sleep 20
done
say "queue done (status $status)"
exit $status
