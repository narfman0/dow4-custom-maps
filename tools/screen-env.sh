# Sourced by boxrun.sh and steam-isolated.sh, which usually come in over ssh: the variables of the screen that Steam draws on.
# With a KDE desktop that is the desktop's. A machine without one (text mode) gets a small virtual screen :50 (Xvfb) for
# as long as Steam needs it; the game itself draws into its own headless gamescope either way.
P=$(pgrep -u "$USER" -x plasmashell | head -1)
if [ -n "$P" ]; then
  while IFS= read -r l; do export "${l?}"; done < <(tr '\0' '\n' < /proc/"$P"/environ | grep -E '^(DISPLAY|WAYLAND_DISPLAY|XDG_RUNTIME_DIR|DBUS_SESSION_BUS_ADDRESS|XAUTHORITY)=')
else
  XDG_RUNTIME_DIR=/run/user/$(id -u); DISPLAY=:50; export XDG_RUNTIME_DIR DISPLAY DBUS_SESSION_BUS_ADDRESS="unix:path=$XDG_RUNTIME_DIR/bus"
  unset WAYLAND_DISPLAY XAUTHORITY
  if [ ! -S /tmp/.X11-unix/X50 ] || ! pgrep -u "$USER" -x Xvfb >/dev/null; then
    systemd-run --user --collect -q --unit=dow4-screen Xvfb :50 -screen 0 1000x700x24 -nolisten tcp
    for _ in $(seq 1 20); do [ -S /tmp/.X11-unix/X50 ] && break; sleep 0.5; done
  fi
fi
