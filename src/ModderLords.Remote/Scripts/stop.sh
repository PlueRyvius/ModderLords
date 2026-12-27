#!/bin/bash
# ModderLords: asks one profile's server to stop, so it saves the world first. Run by its unit (ExecStop) for any stop
# that did not come through ModderLords, such as the machine shutting down; systemd signals the server after it.
# systemd also runs this when the server ended by itself without an error, and then there is nothing to ask.
set -uo pipefail
P="$1"
DATA="/var/lib/modderlords/$P"
[ -n "${MAINPID:-}" ] && kill -0 "$MAINPID" 2>/dev/null || exit 0
# So the run's log says it was asked to stop, whatever code it ends with.
echo "[ModderLords] stop requested" >> "$DATA/server.log"
# Still loading: there is nothing to save, and it does not read its console yet.
grep -aqm1 SERVING "$DATA/server.log" || exit 0
[ -p "$DATA/console.in" ] && timeout 5 sh -c 'printf "stop\n" > "$1"' _ "$DATA/console.in"
for _ in $(seq 60); do kill -0 "$MAINPID" 2>/dev/null || exit 0; sleep 1; done
