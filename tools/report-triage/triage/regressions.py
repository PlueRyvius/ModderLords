"""Spots versions that crash far more than the version before them: a mod version against the mod's previous version,
and the same for ModderLords, Coop and the game.

A rate is the server's crashes and failed starts per clean session, as the intake's /reports/public and the app's crash
notes count it. Versions are ordered by the day the bot first saw them. A version is flagged when it and the version
before it each have enough clean sessions to say anything, it has a few crashes, and its rate is both `factor` times
and `min_delta` above the previous one. Each flagged version is announced once.
"""

import datetime as dt

from .issues import OFFICIAL

RATED = ("crash", "failed-start")


def _rates(db, scope):
    """{ (subject, version): {crashes, clean, first} } for one scope: 'mod', or a version column of the reports."""
    out = {}

    def add(key, crashes=0, clean=0, first=None):
        item = out.setdefault(key, {"crashes": 0, "clean": 0, "first": first})
        item["crashes"] += crashes or 0
        item["clean"] += clean or 0
        if first and (item["first"] is None or first < item["first"]):
            item["first"] = first

    rated = ", ".join(f"'{k}'" for k in RATED)
    if scope == "mod":
        for r in db.execute(f"""SELECT m.mod_id AS s, m.version AS v, SUM(r.kind IN ({rated})) AS crashes, MIN(r.received) AS first
                FROM report_mods m JOIN reports r ON r.id = m.report_id GROUP BY m.mod_id, m.version"""):
            if r["s"] not in OFFICIAL:
                add((r["s"], r["v"] or ""), crashes=r["crashes"], first=r["first"])
        for r in db.execute("""SELECT m.mod_id AS s, m.version AS v, SUM(c.sessions) AS clean, MIN(c.day) AS first
                FROM clean_sessions c JOIN mod_set_mods m ON m.mod_set = c.mod_set GROUP BY m.mod_id, m.version"""):
            if r["s"] not in OFFICIAL:
                add((r["s"], r["v"] or ""), clean=r["clean"], first=r["first"])
    else:
        for r in db.execute(f"SELECT {scope} AS v, SUM(kind IN ({rated})) AS crashes, MIN(received) AS first FROM reports GROUP BY {scope}"):
            if r["v"]:
                add((scope, r["v"]), crashes=r["crashes"], first=r["first"])
        for r in db.execute(f"SELECT {scope} AS v, SUM(sessions) AS clean, MIN(day) AS first FROM clean_sessions GROUP BY {scope}"):
            if r["v"]:
                add((scope, r["v"]), clean=r["clean"], first=r["first"])
    return out


def find(db, cfg):
    """[(alert key, message)] for every version that crashes far more than the one before it."""
    found = []
    names = {"modderlords": "ModderLords", "coop": "Coop", "game": "The game"}
    for scope in ("mod", "modderlords", "coop", "game"):
        by_subject = {}
        for (subject, version), item in _rates(db, scope).items():
            by_subject.setdefault(subject, []).append((item["first"] or "9999", version, item))
        for subject, versions in by_subject.items():
            versions.sort(key=lambda x: (x[0], x[1]))
            for (_, old_v, old), (_, new_v, new) in zip(versions, versions[1:]):
                if old["clean"] < cfg.regression_min_sessions or new["clean"] < cfg.regression_min_sessions:
                    continue
                if new["crashes"] < cfg.regression_min_crashes:
                    continue
                old_rate, new_rate = old["crashes"] / old["clean"], new["crashes"] / new["clean"]
                if new_rate < cfg.regression_factor * old_rate or new_rate - old_rate < cfg.regression_min_delta:
                    continue
                who = names.get(subject, subject)
                found.append((f"{scope}:{subject}:{new_v}",
                              f"{who} {new_v or '(no version)'} crashes {pct(new_rate)} of sessions ({new['crashes']} in {new['clean']}), "
                              f"against {pct(old_rate)} for {old_v or '(no version)'} ({old['crashes']} in {old['clean']})."))
    return found


def pct(r):
    return f"{r * 100:.1f}%" if r < 0.1 else f"{r * 100:.0f}%"


def new_alerts(db, cfg):
    """The regressions not announced before; marks them announced."""
    out = []
    for key, text in find(db, cfg):
        if db.execute("SELECT 1 FROM alerts WHERE key = ?", (key,)).fetchone():
            continue
        out.append(text)
        if not cfg.dry_run:
            with db:
                db.execute("INSERT INTO alerts VALUES (?, ?, ?)", (key, dt.date.today().isoformat(), text))
    return out
