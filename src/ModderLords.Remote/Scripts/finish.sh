#!/bin/bash
# ModderLords: keeps the log of a run that just ended. Run by the server's unit after every stop (ExecStopPost), with
# systemd's SERVICE_RESULT, EXIT_CODE (exited, killed, dumped) and EXIT_STATUS (the code, or the signal's name), and by
# start.sh for a run that ended with the machine (SERVICE_RESULT=lost).
#   logs/runs/<UTC start>.log    the server's output: another name for server.log (a hard link), so nothing is copied
#   logs/runs/<UTC start>.info   what ran: mods and versions (run-info.json as it was then)
#   logs/runs/<UTC start>.run    how it ended. Written last: the reporter takes a run once this file is there
# Runs are deleted after 14 days, and the oldest sooner when all of them together pass 4 GB.
set -uo pipefail
shopt -s nullglob
P="$1"
DATA="/var/lib/modderlords/$P"
RUNS="$DATA/logs/runs"
[ -f "$DATA/server.log" ] || exit 0
# Already kept: a start that failed before the server wrote a new log.
[ "$(stat -c %h "$DATA/server.log")" = 1 ] || exit 0
mkdir -p "$RUNS"
STARTED="$(cat "$DATA/run.started" 2>/dev/null || true)"
case "$STARTED" in ''|*[!0-9]*) STARTED="$(stat -c %Y "$DATA/server.log")" ;; esac
# The last line it wrote, for a run nobody saw end.
if [ "${SERVICE_RESULT:-}" = lost ]; then ENDED="$(stat -c %Y "$DATA/server.log")"; else ENDED="$(date +%s)"; fi
ID="$(date -u -d "@$STARTED" +%Y%m%d-%H%M%S)"
[ -e "$RUNS/$ID.log" ] && ID="$ID-$$"
ln "$DATA/server.log" "$RUNS/$ID.log" || exit 1
# live-server.json says which Live Server this is and its revision; other servers have none.
[ -f "$DATA/run-info.json" ] && cp "$DATA/run-info.json" "$RUNS/$ID.info"
[ -f "$DATA/live-server.json" ] && cp "$DATA/live-server.json" "$RUNS/$ID.live"
printf 'started=%s\nended=%s\nresult=%s\ncode=%s\nstatus=%s\n' \
  "$STARTED" "$ENDED" "${SERVICE_RESULT:-}" "${EXIT_CODE:-}" "${EXIT_STATUS:-}" > "$RUNS/$ID.tmp"
mv -f "$RUNS/$ID.tmp" "$RUNS/$ID.run"

find "$RUNS" -type f -mtime +14 -delete
logs=("$RUNS"/*.log)
total=0
for ((i = ${#logs[@]} - 1; i >= 0; i--)); do
  total=$(( total + $(stat -c %s "${logs[$i]}") ))
  # Never the run that just ended.
  if [ "$total" -gt $((4 * 1024 * 1024 * 1024)) ] && [ "${logs[$i]}" != "$RUNS/$ID.log" ]; then
    rm -f "${logs[$i]%.log}".{log,info,live,sent,tried,run,done}
  fi
done
exit 0
