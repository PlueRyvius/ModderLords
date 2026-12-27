#!/bin/bash
# ModderLords: a scheduled restart of one profile's Coop server, run as root by modderlords-restart@<profile>.service
# when its timer fires, ten minutes before the restart is due. It runs on the machine, so restarts happen whether or
# not ModderLords is open:
#   - warns the players in game at 10 minutes and at 1 minute (modderlords.announce, as the app's own restart does);
#   - asks the server to stop through its console (it saves first), and has systemd stop it after 90 s if it has not;
#   - starts it again. Starting re-arms the timer for the next restart.
set -uo pipefail
P="$1"
UNIT="modderlords-coop@$P.service"
FIFO="/var/lib/modderlords/$P/console.in"
systemctl is-active --quiet "$UNIT" || exit 0

say() { [ -p "$FIFO" ] && timeout 5 sh -c 'printf "%s\n" "$1" > "$2"' _ "$1" "$FIFO"; }
announce() { say "modderlords.announce - $(printf '%s' "$1" | od -An -tx1 | tr -d ' \n')"; }
echo "[ModderLords] scheduled restart of $UNIT in 10 minutes"

announce "The server restarts in 10 minutes. The campaign is saved first; rejoin once it is back."
sleep 540
systemctl is-active --quiet "$UNIT" || exit 0
announce "The server restarts in 1 minute. The campaign is saved first; rejoin once it is back."
sleep 60
systemctl is-active --quiet "$UNIT" || exit 0

echo "[ModderLords] scheduled restart: stopping the server"
# So the run's log says it was asked to stop, and what it logs while stopping is not taken for a fault.
echo "[ModderLords] stop requested" >> "/var/lib/modderlords/$P/server.log"
say "stop"
for _ in $(seq 90); do systemctl is-active --quiet "$UNIT" || break; sleep 1; done
# Also when it has stopped: if it ended with an error, systemd is about to start it by itself.
systemctl stop "$UNIT"
echo "[ModderLords] scheduled restart: starting the server again"
# A scheduled start is not one of the few allowed after crashes.
systemctl reset-failed "$UNIT" 2>/dev/null
systemctl start "$UNIT"
