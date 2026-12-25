"""ModderLords report triage.

  python -m triage serve         run every night at RUN_AT (UTC), forever; what the container does
  python -m triage run           one run now: sync, issues, regressions, message
  python -m triage sync          only copy new reports
  python -m triage status        what the database holds and what is not set up yet
  python -m triage notify-test   send a test message
"""

import datetime as dt
import sys
import time
import traceback

from . import db as store
from . import bundles, issues, notify, regressions, sync
from .config import Config
from .github import GitHub


def log(text):
    print(f"{dt.datetime.now(dt.timezone.utc):%Y-%m-%d %H:%M:%S}Z {text}", flush=True)


def run_once(cfg, db, notifier):
    if not cfg.export_token:
        log("EXPORT_TOKEN is not set; nothing to sync.")
        return
    new = sync.sync(db, lambda after, since: sync.fetch_page(cfg, after, since))
    log(f"synced {new} new report{'s' if new != 1 else ''}")

    gh = None if cfg.dry_run or not cfg.github_token else GitHub(cfg.github_token, cfg.github_repo)
    if gh is None:
        log("dry run or no GITHUB_TOKEN: issues are only listed, not opened")
    done = issues.triage(db, cfg, gh)
    for line in done:
        log(f"issue: {line}")

    found = regressions.new_alerts(db, cfg)
    for line in found:
        log(f"regression: {line}")

    logs = bundles.unannounced(db)
    for b in logs:
        log(f"logs: {bundles.line(b)}")

    if cfg.digest == "never":
        return
    if cfg.digest == "notable" and not found and not logs and not any(d.startswith(("opened", "#")) for d in done):
        return
    parts = [f"**ModderLords report triage**: {new} new report{'s' if new != 1 else ''}."]
    if found:
        parts += ["", "**Possible regressions**", *[f"- {x}" for x in found]]
    if logs:
        parts += ["", "**Logs sent**", *[f"- {bundles.line(b)}" for b in logs[:20]]]
        if len(logs) > 20:
            parts.append(f"- and {len(logs) - 20} more")
        parts.append(f"<{cfg.dashboard_url}/bundles>")
    if done:
        parts += ["", "**Issues**", *[f"- {x}" for x in done[:20]]]
        if len(done) > 20:
            parts.append(f"- and {len(done) - 20} more")
    parts += ["", f"<https://github.com/{cfg.github_repo}/issues?q=label%3A{cfg.issue_label}>", f"<{cfg.dashboard_url}>"]
    notifier.send("\n".join(parts))
    # Only once the message is out, and never in a dry run: a failed send is tried again the next night.
    if not cfg.dry_run:
        bundles.mark_announced(db, logs)


def seconds_until(run_at, now=None):
    now = now or dt.datetime.now(dt.timezone.utc)
    hour, minute = (int(x) for x in run_at.split(":"))
    nxt = now.replace(hour=hour, minute=minute, second=0, microsecond=0)
    if nxt <= now:
        nxt += dt.timedelta(days=1)
    return (nxt - now).total_seconds()


def main(argv):
    cfg = Config.from_env()
    command = argv[1] if len(argv) > 1 else "serve"
    db = store.connect(cfg.db_path)
    notifier = notify.make(cfg)
    missing = cfg.missing()
    if missing:
        log(f"not set up yet: {', '.join(missing)} (see README.md)")

    if command == "status":
        for table in ("reports", "clean_sessions", "mod_set_mods", "report_bundles", "issues", "alerts"):
            log(f"{table}: {db.execute(f'SELECT COUNT(*) FROM {table}').fetchone()[0]} rows")
        log(f"last report id {store.get_state(db, 'last_report_id', '0')}, issues after {store.get_state(db, 'issues_after_id', '0')}")
        return 0
    if command == "notify-test":
        notifier.send("ModderLords report triage: test message.")
        return 0
    if command == "sync":
        log(f"synced {sync.sync(db, lambda a, s: sync.fetch_page(cfg, a, s))} new reports")
        return 0
    if command == "run":
        run_once(cfg, db, notifier)
        return 0
    if command != "serve":
        print(__doc__)
        return 2

    log(f"serving: runs every day at {cfg.run_at} UTC")
    while True:
        wait = seconds_until(cfg.run_at)
        log(f"next run in {wait / 3600:.1f} h")
        time.sleep(wait)
        try:
            run_once(cfg, db, notifier)
        except Exception as e:  # keep serving; say what broke, never what a report held
            traceback.print_exc()
            try:
                notifier.send(f"ModderLords report triage failed: {type(e).__name__}: {str(e)[:300]}")
            except Exception:
                traceback.print_exc()


if __name__ == "__main__":
    sys.exit(main(sys.argv))
