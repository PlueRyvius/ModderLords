#!/bin/bash
# ModderLords: starts one profile's Coop server. Run by systemd (modderlords-coop@<profile>.service) as 'bannerlord',
# with the environment from /var/lib/modderlords/<profile>/launch.env.
#   - arguments: /var/lib/modderlords/<profile>/launch.args, one per line
#   - console output: appended to server.log (the previous run's is server.prev.log; every run's is in logs/runs)
#   - console input: the FIFO console.in; ModderLords writes one command per line into it
set -euo pipefail
P="$1"
DATA="/var/lib/modderlords/$P"
B="/opt/modderlords/servers/$P/bin/Win64_Shipping_Server"
FIFO="$DATA/console.in"
mkdir -p "$DATA/CoopData" "$DATA/logs"
# A log finish.sh never saw: the machine lost power, or was reset. Keep it with the others.
if [ -f "$DATA/server.log" ] && [ "$(stat -c %h "$DATA/server.log")" = 1 ]; then
  SERVICE_RESULT=lost EXIT_CODE= EXIT_STATUS= /opt/modderlords/finish.sh "$P" || true
fi
[ -f "$DATA/server.log" ] && mv -f "$DATA/server.log" "$DATA/server.prev.log"
date +%s > "$DATA/run.started"
[ -p "$FIFO" ] || { rm -f "$FIFO"; mkfifo -m 600 "$FIFO"; }
cd "$B"
# Held open read-write, so the server never reads end-of-file between two commands.
exec 3<>"$FIFO"
mapfile -t ARGS < "$DATA/launch.args"
exec "$B/dotnet/dotnet" "${ARGS[@]}" <&3 >>"$DATA/server.log" 2>&1
