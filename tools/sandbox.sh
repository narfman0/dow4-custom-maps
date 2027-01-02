#!/usr/bin/env bash
# A test copy of the game beside the installed one, run without a window. Runs ON the machine that has the game (or a
# copy of its files) and a running Steam client; autorun-style tools call it over ssh.
#
#   sandbox.sh setup <sandbox dir> [game dir]   make or refresh the copy: big data folders are links to the game dir,
#                                               only the program files and BepInEx are its own
#   sandbox.sh run <sandbox dir> <command>      only from steam-wrap.sh: takes the command Steam would run for the
#                                               installed game and points it at the copy
#   sandbox.sh stop <sandbox dir>               kill it
#
# What the copy has of its own: BepInEx (plugins, config, autoplay folder), Proton prefix (saves, settings, Player.log),
# graphics settings (settings.json below). The installed game, its plugins and the player's settings are not touched.
# The program is called DoW4Test.exe, so checks for a running DawnOfWar4.exe do not see it.
#
# env (run): WINDOW=1  a normal window instead of headless gamescope
#            RES=1280x720   WARMUP=1 keeps the shader warmup (9 s)   QUALITY=low
# A file <sandbox dir>/picture with lines RES=1920x1080 and QUALITY=medium sets those for the next run only (Steam starts
# the game, so an environment cannot be handed over); it is removed when read.
set -euo pipefail
CMD=${1:?setup, run or stop}; BOX=$(realpath -m "${2:?sandbox dir}"); shift 2
STEAM=$HOME/.local/share/Steam
case "$CMD" in
setup)
  SRC=$(realpath "${1:-$STEAM/steamapps/common/DawnOfWar4}")
  G=$BOX/game/DawnOfWar4
  mkdir -p "$G" "$BOX/prefix"
  for d in Addressables biomes Config Lang; do ln -sfn "$SRC/$d" "$BOX/game/$d"; done
  cp -u "$SRC/flags.bin" "$SRC/version.txt" "$BOX/game/"
  for f in "$SRC"/DawnOfWar4/*; do
    n=$(basename "$f")
    case "$n" in
      DawnOfWar4.exe) cp -u --reflink=auto "$f" "$G/DoW4Test.exe" ;;
      DawnOfWar4_Data) ln -sfn "$f" "$G/DoW4Test_Data" ;;
      BepInEx | imgui.ini) ;;
      *) if [ -d "$f" ]; then ln -sfn "$f" "$G/$n"; else cp -u --reflink=auto "$f" "$G/$n"; fi ;;
    esac
  done
  mkdir -p "$G/BepInEx"/{plugins,config,autoplay/cmd,patchers}
  for d in core interop unity-libs; do rsync -a --delete "$SRC/DawnOfWar4/BepInEx/$d" "$G/BepInEx/"; done
  [ -f "$G/BepInEx/config/BepInEx.cfg" ] || cp "$SRC/DawnOfWar4/BepInEx/config/BepInEx.cfg" "$G/BepInEx/config/"
  # loading every interop assembly ahead of the plugins takes 43 s under Proton
  sed -i -E 's/^(PreloadIL2CPPInteropAssemblies = )[a-z]+/\1false/' "$G/BepInEx/config/BepInEx.cfg"
  echo "sandbox at $BOX (build $(cat "$BOX/game/version.txt" | tr -d '\r\n'))"
  ;;
run)
  G=$BOX/game/DawnOfWar4
  if [ -f "$BOX/picture" ]; then
    while IFS== read -r k v; do case "$k=$v" in RES=[0-9]*x[0-9]*) RES=$v ;; QUALITY=low|QUALITY=medium|QUALITY=high) QUALITY=$v ;; esac; done < "$BOX/picture"
    rm -f "$BOX/picture"; EDGE=0
  fi
  RES=${RES:-1280x720}; W=${RES%x*}; H=${RES#*x}
  [ "${LAUNCHED_BY_STEAM:-0}" = 1 ] || { echo "Steam has to start the game: see steam-wrap.sh"; exit 1; }
  if [ -n "${DIRECT:-}" ]; then   # started by hand on the unwrapped exe: Steam's fixed variables, no client
    S=$HOME/.local/share/Steam
    export SteamAppId=2272360 SteamGameId=2272360 STEAM_COMPAT_APP_ID=2272360 STEAM_COMPAT_CLIENT_INSTALL_PATH="$S" \
      STEAM_COMPAT_TOOL_PATHS="$S/steamapps/common/Proton - Experimental:$S/steamapps/common/SteamLinuxRuntime_4" \
      STEAM_COMPAT_LIBRARY_PATHS="$S/steamapps" STEAM_COMPAT_SHADER_PATH="$S/steamapps/shadercache/2272360" \
      STEAM_COMPAT_MEDIA_PATH="$S/steamapps/shadercache/2272360/fozmediav1" STEAM_COMPAT_TRANSCODED_MEDIA_PATH="$S/steamapps/shadercache/2272360" \
      DXVK_STATE_CACHE_PATH="$S/steamapps/shadercache/2272360/DXVK_state_cache"
    # the prefix must not know a running Steam (its pid and ports), or the game would still find the client
    python3 - "$BOX/prefix/pfx/user.reg" <<'PY2'
import re, sys
p = sys.argv[1]
raw = open(p, 'rb').read()
enc = 'utf-16' if raw[:2] == b'\xff\xfe' else 'latin-1'
s = raw.decode(enc)
s, n = re.subn(r'^(pid|ipc_core|ipc_steamui|ipc_screen|pid_steamui)=[^\r\n]*', r'\1=dword:00000000', s, flags=re.M)
if n:
    open(p, 'wb').write(s.encode(enc))
PY2
  fi
  U=$BOX/prefix/pfx/drive_c/users/steamuser/Documents/DawnOfWar4
  mkdir -p "$U"
  python3 - "$U/dow4test.json" "$W x $H" "${QUALITY:-low}" "${EDGE:-}" <<'PY'
import json, sys
s = {"display_resolution": sys.argv[2], "display_fullscreen": "window", "framerate_cap": "none", "v_sync": "off",
     "quality_preset": "custom", "aliasing": "off", "motion_blur": "off", "master_volume": "0"}
for k in ("texture", "shadow", "vfx", "light", "environment", "dynamic_objects", "postprocessing", "model", "model_preview"):
    s[k + "_quality"] = sys.argv[3]
if sys.argv[4]:  # picture runs: the idle mouse pointer lies at the screen edge and scrolls the view away
    s["mouse_edge_scroll_speed"] = sys.argv[4]
json.dump([{"Key": k, "Value": v} for k, v in s.items()], open(sys.argv[1], "w"), indent=2)
PY
  export STEAM_COMPAT_DATA_PATH=$BOX/prefix STEAM_COMPAT_INSTALL_PATH=$BOX/game WINEDLLOVERRIDES="winhttp=n,b" \
    DXVK_LOG_LEVEL=none
  # what only this machine needs (shell lines with export), e.g. WINE_CPU_TOPOLOGY on a CPU with two cores
  if [ -f ~/.config/dow4-test/env ]; then . ~/.config/dow4-test/env; fi
  # the links point outside the sandbox: the container has to see their targets
  MOUNTS=$(find "$BOX/game" -maxdepth 2 -type l -exec readlink -f {} \; | sort -u | tr '\n' ':')
  export STEAM_COMPAT_MOUNTS=${STEAM_COMPAT_MOUNTS:-}:$MOUNTS
  # Steam's command ends in the exe of the installed game (and its arguments): put the copy's there
  RUN=()
  for a in "$@"; do case "$a" in */DawnOfWar4.exe) RUN+=("$G/DoW4Test.exe") ;; *) RUN+=("$a") ;; esac; done
  ARGS=(-game_settings dow4test -screen-fullscreen 0 -screen-width "$W" -screen-height "$H")
  [ "${WARMUP:-0}" = 1 ] || ARGS+=(-disableshaderwarmup)
  WRAP=(gamescope --backend headless -W "$W" -H "$H" -w "$W" -h "$H" -r 1000 --)
  [ "${WINDOW:-0}" = 1 ] && WRAP=()
  cd "$G"
  exec "${WRAP[@]}" "${RUN[@]}" "${ARGS[@]}"
  ;;
stop)
  for p in /proc/[0-9]*; do
    if tr '\0' '\n' < "$p/environ" 2>/dev/null | grep -qx "STEAM_COMPAT_DATA_PATH=$BOX/prefix"; then kill -9 "${p#/proc/}" 2>/dev/null || true; fi
  done
  ;;
*) echo "setup, run or stop"; exit 2 ;;
esac
