"""One GitHub issue per crash signature, opened when a signature has enough reports and kept up to date each night.

PRIVACY. An issue is public. It holds only what /reports/summary already shows anyone: counts, the exception type and
method names, mod ids and versions, product versions, days. It never holds log text: the bot never downloads a log
bundle, and links to them go through the private dashboard.
"""

import datetime as dt
import json

from . import db as store

MARKER = "triage-sig:"
OFFICIAL = {"Native", "SandBoxCore", "Sandbox", "StoryMode", "CustomBattle", "BirthAndDeath", "NavalDLC", "Multiplayer", "Coop",
            "DedicatedCustomServerHelper"}
LABELS = {"crash": "Crashes", "failed-start": "Failed starts", "desync": "Desyncs", "game-crash": "Game crashes"}


def code(text):
    """Inline code that survives a backtick inside (generic type names have them). Report fields cannot hold '@',
    but neutralise it anyway so nothing in an issue mentions anyone."""
    text = str(text).replace("@", "@​").replace("\n", " ")
    return f"`` {text} ``" if "`" in text else f"`{text}`"


def facts(db, sig, kinds, recent_days=30, today=None):
    """Everything an issue says about one signature, from the bot's database."""
    today = today or dt.datetime.now(dt.timezone.utc).date()
    since = (today - dt.timedelta(days=recent_days - 1)).isoformat()
    ph = ", ".join("?" for _ in kinds)
    base = f"FROM reports r WHERE r.sig_hash = ? AND r.kind IN ({ph})"
    args = (sig, *kinds)
    head = db.execute(f"SELECT r.sig_type AS type, r.sig_frames AS frames, COUNT(*) AS n, MIN(r.received) AS first, MAX(r.received) AS last, "
                      f"COUNT(DISTINCT r.mod_set) AS sets {base}", args).fetchone()
    if not head or not head["n"]:
        return None
    by_kind = {r["kind"]: (r["n"], r["recent"]) for r in db.execute(
        f"SELECT r.kind, COUNT(*) AS n, SUM(r.received >= ?) AS recent {base} GROUP BY r.kind", (since, *args))}
    mods = db.execute(f"""SELECT m.mod_id AS id, COUNT(DISTINCT r.id) AS n, GROUP_CONCAT(DISTINCT m.version) AS versions
        FROM report_mods m JOIN reports r ON r.id = m.report_id WHERE r.sig_hash = ? AND r.kind IN ({ph})
        GROUP BY m.mod_id ORDER BY n DESC, m.mod_id""", args).fetchall()
    versions = {}
    for col in ("modderlords", "coop", "game"):
        versions[col] = db.execute(f"SELECT r.{col} AS v, COUNT(*) AS n {base} GROUP BY r.{col} ORDER BY n DESC, v DESC LIMIT 6", args).fetchall()
    sets = db.execute(f"SELECT r.mod_set, MAX(r.mod_count) AS mods, COUNT(*) AS n, MIN(r.id) AS sample {base} "
                      f"GROUP BY r.mod_set ORDER BY n DESC LIMIT 3", args).fetchall()
    set_mods = {s["mod_set"]: db.execute("SELECT mod_id, version FROM report_mods WHERE report_id = ? ORDER BY position",
                                         (s["sample"],)).fetchall() for s in sets}
    bundles = db.execute(f"""SELECT COUNT(*) AS n FROM report_bundles b JOIN reports r ON r.id = b.report_id
        WHERE r.sig_hash = ? AND r.kind IN ({ph}) AND b.bytes IS NOT NULL""", args).fetchone()["n"]
    try:
        frames = [f for f in json.loads(head["frames"] or "[]") if isinstance(f, str)]
    except ValueError:
        frames = []
    return {
        "sig": sig, "type": head["type"] or "(unknown)", "frames": frames, "reports": head["n"], "first": head["first"],
        "last": head["last"], "sets": head["sets"], "by_kind": by_kind, "recent_days": recent_days,
        "mods": [m for m in mods if m["id"] not in OFFICIAL], "versions": versions, "top_sets": sets, "set_mods": set_mods,
        "bundles": bundles,
    }


def title(f):
    where = f" in {f['frames'][0]}" if f["frames"] else ""
    t = f"Crash report: {f['type'].split('.')[-1]}{where}"
    return t if len(t) <= 120 else t[:117] + "..."


def body(f, dashboard_url):
    n = f["reports"]
    lines = [
        f"Automatic issue for one error signature in ModderLords' anonymous crash and desync reports. The triage bot "
        f"updates it every night; edits to this text are overwritten, so discuss below.",
        "",
        f"**{code(f['type'])}**",
        "",
    ]
    if f["frames"]:
        lines += ["~~~", *[x.replace("~", "-") for x in f["frames"]], "~~~", ""]
    lines += ["| | All time | Last %d days |" % f["recent_days"], "| --- | ---: | ---: |"]
    for kind, (total, recent) in sorted(f["by_kind"].items(), key=lambda kv: -kv[1][0]):
        lines.append(f"| {LABELS.get(kind, kind)} | {total} | {recent or 0} |")
    lines += ["", f"First seen {f['first']}, last seen {f['last']}, in {f['sets']} mod set{'s' if f['sets'] != 1 else ''}.", ""]

    if f["mods"]:
        lines += ["**Mods in these reports** (the game's own modules and Coop left out)", "", "| Mod | Reports | Versions |", "| --- | ---: | --- |"]
        for m in f["mods"][:15]:
            vs = ", ".join(code(v) for v in sorted(set((m["versions"] or "").split(",")) - {""})[:5])
            lines.append(f"| {code(m['id'])} | {m['n']}/{n} | {vs} |")
        if len(f["mods"]) > 15:
            lines.append(f"| and {len(f['mods']) - 15} more | | |")
        lines.append("")

    names = {"modderlords": "ModderLords", "coop": "Coop", "game": "Game"}
    lines.append("**Versions:** " + "; ".join(
        f"{names[col]} " + ", ".join(f"{code(r['v']) if r['v'] else 'unknown'} ({r['n']})" for r in rows)
        for col, rows in f["versions"].items() if rows))
    lines.append("")

    if f["top_sets"]:
        lines += ["**Most common mod sets**", ""]
        for s in f["top_sets"]:
            mods = f["set_mods"].get(s["mod_set"], [])
            lines += [f"<details><summary>{s['n']} report{'s' if s['n'] != 1 else ''}, {s['mods']} mods ({code(s['mod_set'])})</summary>", "",
                      *[f"{i + 1}. {code(m['mod_id'])} {code(m['version']) if m['version'] else ''}".rstrip() for i, m in enumerate(mods)],
                      "", "</details>"]
        lines.append("")

    lines += [
        f"**Dashboard:** {dashboard_url}/?days=365&sig={f['sig']} (maintainer only)",
        f"**Log bundles:** {f['bundles']} sent by hosts; {dashboard_url}/bundles?sig={f['sig']} (maintainer only; never "
        "paste log text here)" if f["bundles"] else "**Log bundles:** none sent yet.",
        "",
        f"<!-- {MARKER}{f['sig']} -->",
    ]
    return "\n".join(lines)


def triage(db, cfg, gh, today=None):
    """Opens or updates the issues for every signature with reports since the last run. Returns what it did, as
    lines for the night's message."""
    after = int(store.get_state(db, "issues_after_id", "0"))
    kinds = cfg.issue_kinds
    ph = ", ".join("?" for _ in kinds)
    touched = db.execute(f"""SELECT sig_hash, COUNT(*) AS new FROM reports WHERE id > ? AND sig_hash IS NOT NULL AND kind IN ({ph})
        GROUP BY sig_hash ORDER BY new DESC""", (after, *kinds)).fetchall()
    top = db.execute("SELECT MAX(id) AS id FROM reports").fetchone()["id"] or 0
    done = []
    if touched and gh:
        gh.ensure_label(cfg.issue_label)
    for row in touched:
        sig, new = row["sig_hash"], row["new"]
        f = facts(db, sig, kinds, today=today)
        if not f:
            continue
        known = db.execute("SELECT number, reports FROM issues WHERE sig_hash = ?", (sig,)).fetchone()
        number = known["number"] if known else None
        if gh is None:
            if number or f["reports"] >= cfg.issue_min_reports:
                done.append(f"would {'update #' + str(number) if number else 'open an issue'} for {f['type']} ({f['reports']} reports, {new} new)")
            continue
        if number is None:
            found = gh.find_by_marker(f"{MARKER}{sig}", cfg.issue_label)
            number = found["number"] if found else None
        if number is None and f["reports"] < cfg.issue_min_reports:
            continue
        t, b = title(f), body(f, cfg.dashboard_url)
        if number is None:
            issue = gh.create(t, b, [cfg.issue_label])
            number = issue["number"]
            done.append(f"opened #{number}: {f['type']} ({f['reports']} reports)")
        else:
            issue = gh.get(number)
            gh.update(number, t, b)
            if issue.get("state") == "closed":
                latest = ", ".join(f"ModderLords {r['v']}" for r in f["versions"]["modderlords"][:2] if r["v"])
                gh.comment(number, f"{new} new report{'s' if new != 1 else ''} of this signature since the last run, after "
                                   f"this issue was closed (most from {latest or 'unknown versions'}). Reopen it if the fix did not hold.")
                done.append(f"#{number} is closed but got {new} new report{'s' if new != 1 else ''}: {f['type']}")
            else:
                done.append(f"updated #{number}: {f['type']} (+{new}, {f['reports']} in all)")
        with db:
            db.execute("""INSERT INTO issues VALUES (?, ?, ?, ?) ON CONFLICT(sig_hash) DO UPDATE SET number = excluded.number,
                reports = excluded.reports, updated = excluded.updated""", (sig, number, f["reports"], dt.date.today().isoformat()))
    if gh is not None:
        with db:
            store.set_state(db, "issues_after_id", top)
    return done
