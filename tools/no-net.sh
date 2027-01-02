#!/usr/bin/env bash
# no-net.sh <command ...>: runs it without a network, in namespaces of its own (no root needed). For test games started without
# Steam: with a network the game calls home (Unity, Deep Silver) at every start, and two games fight over one debug port.
# The folder of the X sockets is an empty one of its own: gamescope refuses the real one, which belongs to nobody in here.
exec unshare --user --map-current-user --keep-caps --net --mount sh -c '
  ip link set lo up && mount -t tmpfs -o mode=1777 tmpfs /tmp/.X11-unix || exit 1
  exec setpriv --ambient-caps=-all --inh-caps=-all "$@"' no-net "$@"
