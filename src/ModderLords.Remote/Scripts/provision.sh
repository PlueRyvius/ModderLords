#!/bin/bash
# ModderLords: prepares a Linux machine to host Bannerlord Coop. Run as root. Safe to run again: each step checks first.
#   - the libraries TaleWorlds' Linux server and steamcmd need
#   - the 'bannerlord' user the server runs as
#   - steamcmd, and TaleWorlds' Linux dedicated server (Steam app 1863440, anonymous) in /opt/modderlords/stock
set -euo pipefail
ROOT=/opt/modderlords
DATA=/var/lib/modderlords
APP=1863440

if [ "$(id -u)" != 0 ]; then echo "STEP-FAIL needs root (log in as root, or a user with passwordless sudo)"; exit 3; fi
if [ "$(uname -m)" != x86_64 ]; then echo "STEP-FAIL TaleWorlds' Linux server is x86-64 only; this machine is $(uname -m)"; exit 3; fi
command -v apt-get >/dev/null || { echo "STEP-FAIL only Debian and Ubuntu are supported (no apt-get here)"; exit 3; }

echo "STEP packages"
export DEBIAN_FRONTEND=noninteractive
need=()
for p in libatomic1 lib32gcc-s1 ca-certificates curl tar; do dpkg -s "$p" >/dev/null 2>&1 || need+=("$p"); done
if ! dpkg -l 'libicu[0-9]*' 2>/dev/null | grep -q '^ii'; then
  icu=$(apt-cache search --names-only '^libicu[0-9]+$' | awk '{print $1}' | sort -V | tail -1)
  [ -n "$icu" ] && need+=("$icu")
fi
if [ ${#need[@]} -gt 0 ]; then
  echo "installing ${need[*]}"
  apt-get update -qq
  apt-get install -y -qq "${need[@]}" >/dev/null
fi

echo "STEP user"
id -u bannerlord >/dev/null 2>&1 || useradd --system --home-dir "$DATA" --create-home --shell /usr/sbin/nologin bannerlord
mkdir -p "$ROOT"/steamcmd "$ROOT"/stock "$ROOT"/upload/coop "$ROOT"/upload/mods "$ROOT"/servers "$DATA"
chown bannerlord:bannerlord "$DATA"

echo "STEP steamcmd"
if [ ! -x "$ROOT/steamcmd/steamcmd.sh" ]; then
  curl -fsSL https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz | tar -xz -C "$ROOT/steamcmd"
fi

echo "STEP stock-server"
ok=0
for attempt in 1 2 3; do
  if "$ROOT/steamcmd/steamcmd.sh" +@sSteamCmdForcePlatformType linux +force_install_dir "$ROOT/stock" \
       +login anonymous +app_update $APP validate +quit; then
    [ -f "$ROOT/stock/bin/Linux64_Shipping_Server/TaleWorlds.Starter.DotNetCore.Linux.dll" ] && { ok=1; break; }
  fi
  echo "steamcmd attempt $attempt did not finish; trying again"
done
[ $ok = 1 ] || { echo "STEP-FAIL could not download TaleWorlds' Linux dedicated server with steamcmd"; exit 4; }

v=$(grep -o '<Version value *= *"[^"]*"' "$ROOT/stock/Modules/Native/SubModule.xml" 2>/dev/null | head -1 | cut -d'"' -f2 || true)
echo "STOCK-VERSION ${v:-unknown}"
echo "STEP done"
