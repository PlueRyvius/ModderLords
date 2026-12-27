"""What issues cannot cover, because it has no error signature: reports written by hand, and unidentified crashes.

A report sent from Report a problem is a log bundle with no report behind it. Each is announced once, by id: the bot
never downloads a log bundle, so what the sender wrote stays on the dashboard. Crashes nobody can identify get one
line a night between them, with counts and the mod sets behind most of them.
"""

import datetime as dt

from . import db as store

# The first run looks this many days back, not at everything the database already holds.
FIRST_RUN_DAYS = 3
KINDS = {"crash": ("crash", "crashes"), "failed-start": ("failed start", "failed starts"), "game-crash": ("game crash", "game crashes")}
TOP_SETS = 3


def first_day(today=None):
    today = today or dt.datetime.now(dt.timezone.utc).date()
    return (today - dt.timedelta(days=FIRST_RUN_DAYS)).isoformat()


def handwritten(db, today=None):
    """Hand-sent reports no message has named yet, oldest first."""
    since = store.get_state(db, "handwritten_since") or first_day(today)
    return db.execute("""SELECT b.id, b.bytes, b.uploaded FROM report_bundles b
        WHERE b.report_id IS NULL AND b.uploaded >= ?
        AND NOT EXISTS (SELECT 1 FROM alerts a WHERE a.key = 'bundle:' || b.id)
        ORDER BY b.uploaded, b.id""", (since,)).fetchall()


def sent_at(uploaded):
    """Discord's own markup for a time, which each reader sees in their time zone; the day alone where only that was kept."""
    if "T" not in (uploaded or ""):
        return uploaded
    return f"<t:{int(dt.datetime.fromisoformat(uploaded.replace('Z', '+00:00')).timestamp())}:f>"


def handwritten_line(b):
    return f"`{b['id']}`, {max(1, round((b['bytes'] or 0) / 1024))} KB, {sent_at(b['uploaded'])}"


def unidentified_line(db, today=None):
    """One line on the crashes without a signature since the last message, or None when there are none."""
    after = store.get_state(db, "unidentified_after_id")
    where, arg = ("id > ?", int(after)) if after is not None else ("received >= ?", first_day(today))
    where = f"sig_hash IS NULL AND kind IN ({', '.join('?' for _ in KINDS)}) AND {where}"
    args = (*KINDS, arg)
    counts = {r["kind"]: r["n"] for r in db.execute(f"SELECT kind, COUNT(*) AS n FROM reports WHERE {where} GROUP BY kind", args)}
    if not counts:
        return None
    kinds = ", ".join(f"{counts[k]} {names[counts[k] != 1]}" for k, names in KINDS.items() if k in counts)
    sets = db.execute(f"""SELECT mod_set, MAX(mod_count) AS mods, COUNT(*) AS n, MAX(id) AS latest FROM reports WHERE {where}
        GROUP BY mod_set ORDER BY n DESC, latest DESC LIMIT {TOP_SETS}""", args).fetchall()
    top = "; ".join(f"{s['n']} with {s['mods']} mod{'s' if s['mods'] != 1 else ''} (`{s['mod_set']}`, latest report {s['latest']})" for s in sets)
    return f"{kinds}. Mod lists failing most: {top}."


def mark_announced(db, rows, today=None):
    """Records what a message covers. Call inside a transaction, together with saving that message."""
    now = dt.datetime.now(dt.timezone.utc).isoformat(timespec="seconds")
    db.executemany("INSERT OR IGNORE INTO alerts VALUES (?, ?, ?)",
                   [(f"bundle:{b['id']}", now, handwritten_line(b)) for b in rows])
    if store.get_state(db, "handwritten_since") is None:
        store.set_state(db, "handwritten_since", first_day(today))
    top = db.execute("SELECT MAX(id) AS id FROM reports").fetchone()["id"] or 0
    store.set_state(db, "unidentified_after_id", top)
