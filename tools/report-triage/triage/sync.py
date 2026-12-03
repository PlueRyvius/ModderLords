"""Copies new reports out of Cloudflare, through the report dashboard's GET /export, into the bot's database."""

import datetime as dt
import json

from . import db as store
from .http import request

# Clean-session rows for recent days still grow, so each run asks again for the last few days.
CLEAN_LOOKBACK_DAYS = 3
SUPPORTED_SCHEMA = 1


def today():
    return dt.datetime.now(dt.timezone.utc).date().isoformat()


def fetch_page(cfg, after, since, limit=1000):
    url = f"{cfg.export_url}?after={int(after)}&since={since}&limit={int(limit)}"
    return request("GET", url, headers={"Authorization": f"Bearer {cfg.export_token}"})


def sync(db, fetch, day=None):
    """Copies everything new. `fetch(after, since)` returns one export page. Returns how many reports were new."""
    day = day or today()
    after = int(store.get_state(db, "last_report_id", "0"))
    last_clean = store.get_state(db, "clean_synced_day")
    since = "0000-00-00"
    if last_clean:
        since = (dt.date.fromisoformat(last_clean) - dt.timedelta(days=CLEAN_LOOKBACK_DAYS)).isoformat()

    new = 0
    first = True
    while True:
        page = fetch(after, since)
        if page.get("schema") != SUPPORTED_SCHEMA:
            raise RuntimeError(f"The export's schema is {page.get('schema')}; this bot reads {SUPPORTED_SCHEMA}.")
        with db:
            for r in page["reports"]:
                db.execute(
                    """INSERT OR IGNORE INTO reports (id, received, kind, reason, sig_type, sig_frames, sig_hash, exit_code,
                       session_seconds, modderlords, coop, game, mod_set, mod_count, synced)
                       VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)""",
                    (r["id"], r["received"], r["kind"], r.get("reason"), r.get("sig_type"), r.get("sig_frames"), r.get("sig_hash"),
                     r.get("exit_code"), r.get("session_seconds"), r.get("modderlords"), r.get("coop"), r.get("game"),
                     r["mod_set"], r["mod_count"], day))
                db.executemany("INSERT OR IGNORE INTO report_mods VALUES (?, ?, ?, ?)",
                               [(r["id"], i, m[0], m[1]) for i, m in enumerate(r.get("mods") or [])])
                db.executemany("INSERT OR IGNORE INTO report_mismatches VALUES (?, ?, ?, ?, ?)",
                               [(r["id"], i, m[0], m[1], m[2]) for i, m in enumerate(r.get("mismatches") or [])])
                after = max(after, r["id"])
                new += 1
            if first:
                # Clean sessions, mod sets and bundles come whole with every page; take them once.
                for c in page.get("cleanSessions") or []:
                    db.execute(
                        """INSERT INTO clean_sessions VALUES (?, ?, ?, ?, ?, ?, ?, ?)
                           ON CONFLICT DO UPDATE SET sessions = excluded.sessions, seconds = excluded.seconds,
                           peak_players = excluded.peak_players""",
                        (c["day"], c["mod_set"], c["modderlords"], c["coop"], c["game"], c["sessions"], c["seconds"], c.get("peak_players")))
                for s in page.get("modSets") or []:
                    db.executemany("INSERT OR IGNORE INTO mod_set_mods VALUES (?, ?, ?, ?)",
                                   [(s["modSet"], i, m[0], m[1]) for i, m in enumerate(s["mods"])])
                for b in page.get("bundles") or []:
                    db.execute(
                        """INSERT INTO report_bundles VALUES (?, ?, ?, ?, ?)
                           ON CONFLICT(id) DO UPDATE SET bytes = excluded.bytes, uploaded = excluded.uploaded""",
                        (b["id"], b.get("report_id"), b.get("received"), b.get("bytes"), b.get("uploaded")))
                first = False
            store.set_state(db, "last_report_id", after)
        if not page.get("more"):
            break
    with db:
        store.set_state(db, "clean_synced_day", day)
    return new


def frames_of(row):
    try:
        f = json.loads(row["sig_frames"] or "[]")
        return [x for x in f if isinstance(x, str)]
    except (TypeError, ValueError):
        return []
