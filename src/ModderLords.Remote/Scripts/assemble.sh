#!/bin/bash
# ModderLords: builds one profile's server folder, /opt/modderlords/servers/<profile>, from
#   - TaleWorlds' stock Linux server (/opt/modderlords/stock),
#   - the Coop package's files, uploaded to /opt/modderlords/upload/coop,
#   - the profile's mods, uploaded to /opt/modderlords/upload/mods/<id>, one id per line in <modsfile>.
# Hard links, not copies: a rebuild takes seconds and no disk space. Run as root, with the profile's server stopped.
#
# The folder it replaces is kept as <profile>.old, with that server's launch files in /var/lib/modderlords/<profile>/previous,
# until ModderLords sees the new one serving. A folder that never served does not replace a kept one that did.
#
# The real bin folder is named Win64_Shipping_Server, as on Windows, and Linux64_Shipping_Server links to it: mods
# decide where they run from that name. Each module's bin/Linux64_Shipping_Server links to its Win64_Shipping_Server,
# where the Linux engine looks for module assemblies.
set -euo pipefail
P="$1"; MODS_FILE="$2"
ROOT=/opt/modderlords
S="$ROOT/servers/$P"
NEW="$S.new"
[ -f "$ROOT/stock/bin/Linux64_Shipping_Server/TaleWorlds.Starter.DotNetCore.Linux.dll" ] || { echo "STEP-FAIL the stock server is not installed"; exit 3; }

rm -rf "$NEW"; mkdir -p "$NEW/bin" "$NEW/Modules"
cp -al "$ROOT/stock/bin/Linux64_Shipping_Server" "$NEW/bin/Win64_Shipping_Server"
for d in Shaders XmlSchemas Parameters; do [ -d "$ROOT/stock/$d" ] && cp -al "$ROOT/stock/$d" "$NEW/$d"; done
# Coop over the stock files: tar unpacked these as separate files, so -f replaces the stock links, never the stock files.
cp -alf "$ROOT/upload/coop/." "$NEW/"
rm -f "$NEW/.ml-manifest.json"
while IFS= read -r id; do
  [ -z "$id" ] && continue
  case "$id" in */*|.*) echo "STEP-FAIL bad module id: $id"; exit 3;; esac
  [ -d "$ROOT/upload/mods/$id" ] || { echo "STEP-FAIL module $id was not uploaded"; exit 3; }
  rm -rf "$NEW/Modules/$id"
  cp -al "$ROOT/upload/mods/$id" "$NEW/Modules/$id"
  rm -f "$NEW/Modules/$id/.ml-manifest.json"
done < "$MODS_FILE"

ln -sfn Win64_Shipping_Server "$NEW/bin/Linux64_Shipping_Server"
for m in "$NEW/Modules"/*; do
  if [ -d "$m/bin/Win64_Shipping_Server" ] && [ ! -e "$m/bin/Linux64_Shipping_Server" ]; then
    ln -s Win64_Shipping_Server "$m/bin/Linux64_Shipping_Server"
  fi
done
chmod +x "$NEW/bin/Win64_Shipping_Server/dotnet/dotnet"

# The engine reopens its output onto bin/logs/rgl_log_0.txt; where it cannot write there, the server is left with no
# stdout and dies at the first console write. The server runs as its own user and its folder is root's, so the engine's
# logs go in the profile's data folder.
DATA="/var/lib/modderlords/$P"
mkdir -p "$DATA/logs/engine"; chown -R bannerlord:bannerlord "$DATA/logs"
rm -rf "$NEW/bin/Win64_Shipping_Server/logs"
ln -s "$DATA/logs/engine" "$NEW/bin/Win64_Shipping_Server/logs"

# Its last run was after it was built, and reached serving. Without a marker it was built before there was one.
served() { [ "$DATA/run.started" -nt "$S/.ml-assembled" ] && grep -q SERVING "$DATA/server.log" 2>/dev/null; }
if [ -d "$S" ]; then
  if [ -d "$S.old" ] && ! served; then
    rm -rf "$S"
    echo "STEP the last setup never served, so the server before it stays the one that is kept"
  else
    rm -rf "$S.old" "$DATA/previous"
    mv "$S" "$S.old"
    mkdir -p "$DATA/previous"
    for f in launch.env launch.args run-info.json server-config.json live-server.json; do
      if [ -f "$DATA/$f" ]; then cp -p "$DATA/$f" "$DATA/previous/$f"; fi
    done
  fi
fi
touch "$NEW/.ml-assembled"
mv "$NEW" "$S"
echo "STEP assembled $(ls "$S/Modules" | wc -l) module(s)"
