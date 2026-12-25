"""Logs people sent, each announced once.

Issues need an error signature, so on their own they miss logs sent from Report a problem (which come without a
report) and logs for failed starts and game crashes (whose reports often have no signature). Somebody chose to send
every one of these, so each is worth a line. Only the id, the kind of report and the size: the bot never downloads a
log bundle, so what the sender wrote stays on the dashboard.
"""

import datetime as dt

from . import db as store
from .issues import LABELS

# The first run announces this many days back, not every bundle the database already holds.
FIRST_RUN_DAYS = 3


def unannounced(db, today=None):
    """Bundles stored since the bot began announcing them that no message has named yet, oldest first."""
    since = store.get_state(db, "bundles_since")
    if since is None:
        today = today or dt.datetime.now(dt.timezone.utc).date()
        since = (today - dt.timedelta(days=FIRST_RUN_DAYS)).isoformat()
        with db:
            store.set_state(db, "bundles_since", since)
    return db.execute("""SELECT b.id, b.report_id, b.bytes, b.uploaded, r.kind FROM report_bundles b
        LEFT JOIN reports r ON r.id = b.report_id
        WHERE b.uploaded >= ? AND NOT EXISTS (SELECT 1 FROM alerts a WHERE a.key = 'bundle:' || b.id)
        ORDER BY b.uploaded, b.id""", (since,)).fetchall()


def line(b):
    if b["report_id"] is None:
        what = "sent by hand from Report a problem"
    else:
        what = f"with report {b['report_id']}" + (f" ({LABELS.get(b['kind'], b['kind'])})" if b["kind"] else "")
    return f"`{b['id']}` {what}, {max(1, round((b['bytes'] or 0) / 1024))} KB, {b['uploaded']}"


def mark_announced(db, rows):
    now = dt.datetime.now(dt.timezone.utc).isoformat(timespec="seconds")
    with db:
        db.executemany("INSERT OR IGNORE INTO alerts VALUES (?, ?, ?)", [(f"bundle:{b['id']}", now, line(b)) for b in rows])
