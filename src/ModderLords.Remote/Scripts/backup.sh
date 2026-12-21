#!/bin/bash
# ModderLords: copies of one profile's hosted save on the machine, so a world that goes bad can be rolled back. The
# same scheme as SaveBackups on Windows, done here so it happens whether or not ModderLords is open:
#   backup.sh <profile> start              before the server starts (modderlords-coop@<profile>.service)
#   backup.sh <profile> running            hourly while it runs (modderlords-backup@<profile>.timer); skipped while
#                                          the server is still writing the save
#   backup.sh <profile> stopped            after it stops (kept with the running copies)
#   backup.sh <profile> restore <file>     puts an older version in the save's place, after copying the save aside
#                                          ("replaced"), so going back is never one-way. Run by ModderLords before a
#                                          start, with the server stopped.
# The save to copy is named in /var/lib/modderlords/<profile>/save.name. Each copy is the .sav and Coop's session file
# beside it (<save>.json), as <data>/ModderLords/save-backups/<save>/<UTC yyyyMMdd-HHmmss>-<kind>.sav. A copy is only
# taken when the save changed since the newest one, so a server that crashes at every boot does not push the good
# copies out. Kept: 5 start, 8 running, 5 replaced.
set -uo pipefail
shopt -s nullglob
P="$1"
ACT="$2"
DATA="/var/lib/modderlords/$P"
SAVE="$(head -n1 "$DATA/save.name" 2>/dev/null || true)"
[ -n "$SAVE" ] || exit 0
case "$SAVE" in */*|.*) echo "[ModderLords] save backups: bad save name '$SAVE'"; exit 1 ;; esac
SRC="$DATA/Game Saves/$SAVE.sav"
DIR="$DATA/ModderLords/save-backups/$SAVE"

stamp_of() { stat -c '%s %Y' "$1"; }

# take <kind> <settled 0|1> <always 0|1>
take() {
    local kind="$1" settled="$2" always="$3"
    [ -f "$SRC" ] || return 0
    if [ "$settled" = 1 ] && [ $(( $(date +%s) - $(stat -c %Y "$SRC") )) -lt 30 ]; then
        echo "[ModderLords] save backups: '$SAVE' was written moments ago; copied at the next check"
        return 0
    fi
    mkdir -p "$DIR"
    local all=("$DIR"/*.sav)
    if [ "$always" != 1 ] && [ ${#all[@]} -gt 0 ] && [ "$(stamp_of "${all[-1]}")" = "$(stamp_of "$SRC")" ]; then return 0; fi
    local target
    target="$DIR/$(date -u +%Y%m%d-%H%M%S)-$kind.sav"
    [ -e "$target" ] && return 0
    local before
    before="$(stamp_of "$SRC")"
    cp -p "$SRC" "$target.tmp" && mv -f "$target.tmp" "$target" || { rm -f "$target.tmp"; return 1; }
    # The server wrote while the copy was made: what was copied is a mix of two saves.
    if [ "$(stamp_of "$SRC")" != "$before" ]; then
        rm -f "$target"
        echo "[ModderLords] save backups: '$SAVE' changed while it was copied; copied at the next check"
        return 0
    fi
    [ -f "${SRC%.sav}.json" ] && cp -p "${SRC%.sav}.json" "${target%.sav}.json"
    local keep=5
    [ "$kind" = running ] && keep=8
    local mine=("$DIR"/*-"$kind".sav)
    local n=$(( ${#mine[@]} - keep ))
    for ((i = 0; i < n; i++)); do rm -f "${mine[$i]}" "${mine[$i]%.sav}.json"; done
    echo "[ModderLords] save backups: copied '$SAVE' ($kind)"
}

case "$ACT" in
    start) take start 0 0 ;;
    running) take running 1 0 ;;
    stopped) take running 0 0 ;;
    restore)
        V="${3:-}"
        case "$V" in "$DATA/Game Saves/"*.sav|"$DIR/"*.sav) ;; *) echo "[ModderLords] save backups: not a version of '$SAVE': $V"; exit 1 ;; esac
        [ -f "$V" ] || { echo "[ModderLords] save backups: the chosen version of '$SAVE' is no longer there"; exit 1; }
        [ "$V" = "$SRC" ] && exit 0
        if [ -f "$SRC" ]; then take replaced 0 1 || { echo "[ModderLords] save backups: could not copy '$SAVE' aside; nothing was changed"; exit 1; }; fi
        # The session file first, and removed when the version has none: the current one describes a later world.
        if [ -f "${V%.sav}.json" ]; then cp -p "${V%.sav}.json" "${SRC%.sav}.json.tmp" && mv -f "${SRC%.sav}.json.tmp" "${SRC%.sav}.json" || exit 1
        else rm -f "${SRC%.sav}.json"; fi
        # Not -p: the save is written now as far as anyone looking at it is concerned.
        cp "$V" "$SRC.tmp" && mv -f "$SRC.tmp" "$SRC" || exit 1
        echo "[ModderLords] save backups: '$SAVE' is now the version $(basename "$V")"
        ;;
    *) echo "usage: backup.sh <profile> start|running|stopped|restore <file>"; exit 2 ;;
esac
