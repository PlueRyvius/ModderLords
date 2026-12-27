#!/bin/bash
# ModderLords: a Live Server's report. Run by modderlords-report@<profile>.service as 'bannerlord', every 2 minutes and
# right after a run ends. The unit runs only where /etc/modderlords/live/<profile>.json exists, so no other server sends
# anything. The reporter (ModderLords.ServerReporter.dll) sends the runs not reported yet, then whether the server is up.
set -uo pipefail
P="$1"
UNIT="modderlords-coop@$P.service"
D="/opt/modderlords/servers/$P/bin/Win64_Shipping_Server/dotnet/dotnet"
[ -x "$D" ] || exit 0
state() { systemctl show -p ActiveState --value "$UNIT"; }
# Right after a stop the unit is still finishing (the save backup); wait for what comes next.
for _ in $(seq 100); do [ "$(state)" = deactivating ] || break; sleep 1; done
case "$(state)" in
  active) S=up ;;
  activating) S=restarting ;;
  # Stopped while it was still loading, it ends with an error; it was asked to, so it is not down.
  failed) if grep -aqxF "[ModderLords] stop requested" "/var/lib/modderlords/$P/server.log"; then S=stopped; else S=down; fi ;;
  *) S=stopped ;;
esac
# The server's own runtime settings are not the reporter's.
unset DOTNET_STARTUP_HOOKS LD_LIBRARY_PATH LD_PRELOAD
export DOTNET_ROOT="${D%/dotnet}" DOTNET_CLI_TELEMETRY_OPTOUT=1
exec "$D" /opt/modderlords/reporter/ModderLords.ServerReporter.dll "/var/lib/modderlords/$P" "$S"
