#!/usr/bin/env bash
# Steam for the second test machine, in offline mode and without a network: steam-isolated.sh start|launch|stop [own]
# stop = every Steam of this user; stop own = only the one without a network, a Steam the player opened meanwhile stays.
# Without this the Steam on the player's machine sees that this one has the game too, and answers every launch there
# with a "Steam Remote Play: stream it from ..." prompt instead of starting the game. Turning Remote Play off here is
# not enough to be sure: Steam goes on announcing itself.
set -u
ALL=1; [ "${2:-}" = own ] && ALL=0
pids() {
  local p n r=1 me; me=$(readlink /proc/self/ns/net)
  for p in $(pgrep -u "$USER" -x steam); do
    n=$(readlink "/proc/$p/ns/net"); [ $ALL = 1 ] || { [ -n "$n" ] && [ "$n" != "$me" ]; } || continue
    echo "$p"; r=0
  done; return $r
}
offline() { sed -i -E "s/(\"(WantsOfflineMode|SkipOfflineModeWarning)\"\s+)\"[01]\"/\1\"$1\"/" ~/.local/share/Steam/config/loginusers.vdf; }
case "${1:-}" in
stop)
  for p in $(pids); do kill -TERM "$p"; done
  for _ in $(seq 1 25); do pids >/dev/null || break; sleep 1; done
  for p in $(pids); do kill -KILL "$p"; done; sleep 1
  if pids >/dev/null; then echo "Steam still runs"; exit 1; fi
  offline 0; rm -f ~/.config/dow4-test/next; rm -rf "/run/user/$(id -u)"/dow4-x11.*
  echo "Steam closed; the next normal start is online again" ;;
start)
  pids >/dev/null && { echo "Steam runs already: stop it first"; exit 1; }
  offline 1
  P=$(pgrep -u "$USER" -x plasmashell | head -1)
  while IFS= read -r l; do export "${l?}"; done < <(tr '\0' '\n' < /proc/"$P"/environ | grep -E '^(DISPLAY|WAYLAND_DISPLAY|XDG_RUNTIME_DIR|DBUS_SESSION_BUS_ADDRESS|XAUTHORITY)=')
  setsid nohup env -i HOME="$HOME" USER="$USER" PATH=/usr/bin:/bin:/usr/sbin LANG=C.UTF-8 DISPLAY="$DISPLAY" WAYLAND_DISPLAY="${WAYLAND_DISPLAY:-}" XDG_RUNTIME_DIR="$XDG_RUNTIME_DIR" DBUS_SESSION_BUS_ADDRESS="$DBUS_SESSION_BUS_ADDRESS" XAUTHORITY="${XAUTHORITY:-}" \
    unshare --user --map-current-user --keep-caps --net --mount sh -c '
      ip link set lo up
      # gamescope wants the X socket folder to be its own or root'"'"'s; in here the real one is nobody'"'"'s
      X=$(mktemp -d "$XDG_RUNTIME_DIR/dow4-x11.XXXX"); chmod 1777 "$X"
      for x in /tmp/.X11-unix/X*; do : > "$X/${x##*/}"; mount --bind "$x" "$X/${x##*/}"; done
      mount --rbind "$X" /tmp/.X11-unix
      exec setpriv --ambient-caps=-all --inh-caps=-all steam -silent' >/tmp/steam-isolated.log 2>&1 &
  # up = the client has logged its start, not only that a process exists (it can sit behind an error box)
  LOG=~/.local/share/Steam/logs/console_log.txt; N=$(grep -ac 'System startup time' "$LOG")
  for _ in $(seq 1 60); do sleep 1; [ "$(grep -ac 'System startup time' "$LOG")" -gt "$N" ] && { sleep 5; offline 0; echo "Steam up, no network"; exit 0; }; done   # offline 0: a Steam the player opens now comes up online
  echo "Steam did not start"; tail -5 /tmp/steam-isolated.log; exit 1 ;;
launch)
  # a plain "steam -applaunch" does not find the isolated Steam and starts a second one, with a network
  S=$(pids | tail -1); [ -n "$S" ] || { echo "Steam is not running"; exit 1; }
  [ "$(readlink /proc/"$S"/ns/net)" != "$(readlink /proc/self/ns/net)" ] || { echo "the running Steam has a network: stop it first"; exit 1; }
  D=$(tr '\0' '\n' < /proc/"$S"/environ | sed -n 's/^DISPLAY=//p')
  env -i HOME="$HOME" USER="$USER" PATH=/usr/bin:/bin:/usr/sbin LANG=C.UTF-8 DISPLAY="$D" XDG_RUNTIME_DIR="/run/user/$(id -u)" \
    nsenter -t "$S" -U -n --preserve-credentials steam -applaunch 2272360 >/dev/null 2>&1 & ;;
*) echo "steam-isolated.sh start|launch|stop [own]"; exit 1 ;;
esac
