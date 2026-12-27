"""Tests for the triage bot: python -m unittest discover -s tests (from tools/report-triage)."""

import datetime as dt
import io
import json
import os
import sys
import unittest
from contextlib import redirect_stderr
from unittest import mock

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

from triage import db as store  # noqa: E402
from triage import issues, notify, regressions, sync, unsigned  # noqa: E402
from triage.__main__ import run_once, seconds_until  # noqa: E402
from triage.config import Config  # noqa: E402

TODAY = dt.date(2026, 12, 2)


def report(id, kind="crash", sig="aaaaaaaaaaaaaaaa", day="2026-12-01", mods=None, ml="1.14.0", mismatches=None,
           type="System.NullReferenceException", frames=("Diplomacy.War.Tick()", "TaleWorlds.Campaign.Tick()")):
    mods = mods if mods is not None else [["Native", "v1.3.4"], ["Bannerlord.Harmony", "v2.3.3"], ["Diplomacy", "v1.2.13"]]
    return {"id": id, "received": day, "kind": kind, "reason": "exit 1", "sig_type": type if sig else None,
            "sig_frames": json.dumps(list(frames)) if sig else None, "sig_hash": sig, "exit_code": 1, "session_seconds": 60,
            "modderlords": ml, "coop": "0.1.8", "game": "1.3.4", "mod_set": "|".join(m[0] + m[1] for m in mods)[:16],
            "mod_count": len(mods), "mods": mods, "mismatches": mismatches or []}


class FakeExport:
    """Serves export pages from lists, as the dashboard's /export does."""

    def __init__(self, reports, clean=(), sets=(), bundles=(), page=2):
        self.reports, self.clean, self.sets, self.bundles, self.page = list(reports), list(clean), list(sets), list(bundles), page
        self.calls = []

    def __call__(self, after, since):
        self.calls.append((after, since))
        rest = [r for r in self.reports if r["id"] > after]
        return {"schema": 1, "reports": rest[: self.page], "more": len(rest) > self.page,
                "cleanSessions": [c for c in self.clean if c["day"] >= since], "modSets": self.sets, "bundles": self.bundles}


class FakeGitHub:
    def __init__(self):
        self.issues, self.comments, self.labels = {}, [], set()

    def ensure_label(self, name):
        self.labels.add(name)

    def find_by_marker(self, marker, label):
        return next(({"number": n} for n, i in self.issues.items() if marker in i["body"]), None)

    def get(self, number):
        return self.issues[number]

    def create(self, title, body, labels):
        n = len(self.issues) + 1
        self.issues[n] = {"number": n, "title": title, "body": body, "labels": labels, "state": "open"}
        return self.issues[n]

    def update(self, number, title, body):
        self.issues[number].update(title=title, body=body)

    def comment(self, number, body):
        self.comments.append((number, body))


def clean(day, mod_set, sessions, ml="1.14.0"):
    return {"day": day, "mod_set": mod_set, "modderlords": ml, "coop": "0.1.8", "game": "1.3.4", "sessions": sessions, "seconds": 60,
            "peak_players": None}


def cfg(**over):
    c = Config(db_path=":memory:", export_token="t", dashboard_url="https://dash.example")
    for k, v in over.items():
        setattr(c, k, v)
    return c


class SyncTests(unittest.TestCase):
    def test_copies_pages_and_resumes_where_it_stopped(self):
        db = store.connect(":memory:")
        fake = FakeExport([report(i) for i in range(1, 6)], clean=[clean("2026-12-01", "s1", 4)],
                          sets=[{"modSet": "s1", "modCount": 1, "mods": [["Diplomacy", "v1.2.13"]]}],
                          bundles=[{"id": "k1", "report_id": 1, "received": "2026-12-01", "bytes": 10, "uploaded": "2026-12-01"}])
        self.assertEqual(sync.sync(db, fake, day="2026-12-02"), 5)
        self.assertEqual([c[0] for c in fake.calls], [0, 2, 4])
        self.assertEqual(db.execute("SELECT COUNT(*) FROM report_mods").fetchone()[0], 15)
        self.assertEqual(db.execute("SELECT sessions FROM clean_sessions").fetchone()[0], 4)
        self.assertEqual(db.execute("SELECT mod_id FROM report_mods WHERE report_id = 1 ORDER BY position").fetchall()[2][0], "Diplomacy")

        fake.reports.append(report(6))
        fake.clean = [clean("2026-12-01", "s1", 9)]
        self.assertEqual(sync.sync(db, fake, day="2026-12-03"), 1)
        self.assertEqual(fake.calls[-1], (5, "2026-11-29"), "asks again for the last few days' clean sessions")
        self.assertEqual(db.execute("SELECT sessions FROM clean_sessions").fetchone()[0], 9, "a growing day is replaced, not added")

    def test_refuses_an_export_it_does_not_understand(self):
        db = store.connect(":memory:")
        with self.assertRaises(RuntimeError):
            sync.sync(db, lambda a, s: {"schema": 99})


class IssueTests(unittest.TestCase):
    def setUp(self):
        self.db = store.connect(":memory:")
        reps = [report(1), report(2, kind="desync", ml="1.13.0"), report(3, sig="bbbbbbbbbbbbbbbb", type="System.Weird`1")]
        sync.sync(self.db, FakeExport(reps, bundles=[{"id": "k1", "report_id": 1, "received": "2026-12-01", "bytes": 5, "uploaded": "2026-12-01"}]))

    def test_opens_one_issue_per_signature_with_enough_reports(self):
        gh = FakeGitHub()
        done = issues.triage(self.db, cfg(), gh, today=TODAY)
        self.assertEqual(len(gh.issues), 1, "the signature with one report waits for a second")
        issue = gh.issues[1]
        self.assertEqual(issue["labels"], ["crash-report"])
        self.assertEqual(issue["title"], "Crash report: NullReferenceException in Diplomacy.War.Tick()")
        body = issue["body"]
        self.assertIn("| Crashes | 1 | 1 |", body)
        self.assertIn("| Desyncs | 1 | 1 |", body)
        self.assertIn("| `Diplomacy` | 2/2 | `v1.2.13` |", body)
        self.assertNotIn("`Native`", body.split("Most common mod sets")[0], "the game's own modules are left out of the mod table")
        self.assertIn("https://dash.example/bundles?sig=aaaaaaaaaaaaaaaa", body)
        self.assertIn("<!-- triage-sig:aaaaaaaaaaaaaaaa -->", body)
        self.assertIn("ModderLords `1.14.0` (1), `1.13.0` (1)", body)
        self.assertTrue(done[0].startswith("opened #1"))

        # Nothing new: nothing touched. A new report: the same issue is updated, not a second one.
        self.assertEqual(issues.triage(self.db, cfg(), gh, today=TODAY), [])
        sync.sync(self.db, FakeExport([report(4)]))
        done = issues.triage(self.db, cfg(), gh, today=TODAY)
        self.assertEqual(len(gh.issues), 1)
        self.assertIn("| Crashes | 2 | 2 |", gh.issues[1]["body"])
        self.assertTrue(done[0].startswith("updated #1"))

    def test_a_closed_issue_that_comes_back_gets_a_comment(self):
        gh = FakeGitHub()
        issues.triage(self.db, cfg(), gh, today=TODAY)
        gh.issues[1]["state"] = "closed"
        sync.sync(self.db, FakeExport([report(4), report(5)]))
        done = issues.triage(self.db, cfg(), gh, today=TODAY)
        self.assertEqual(gh.comments[0][0], 1)
        self.assertIn("2 new reports", gh.comments[0][1])
        self.assertIn("is closed", done[0])

    def test_finds_its_issue_again_when_its_database_is_lost(self):
        gh = FakeGitHub()
        issues.triage(self.db, cfg(), gh, today=TODAY)
        fresh = store.connect(":memory:")
        sync.sync(fresh, FakeExport([report(1), report(2)]))
        issues.triage(fresh, cfg(), gh, today=TODAY)
        self.assertEqual(len(gh.issues), 1)

    def test_a_dry_run_opens_nothing_and_keeps_its_place(self):
        done = issues.triage(self.db, cfg(), None, today=TODAY)
        self.assertEqual(len(done), 1)
        self.assertTrue(done[0].startswith("would open"))
        self.assertEqual(store.get_state(self.db, "issues_after_id"), None)

    def test_issue_text_never_mentions_anyone_and_survives_backticks(self):
        self.assertEqual(issues.code("A`1"), "`` A`1 ``")
        self.assertEqual(issues.code("a@b"), "`a@​b`")
        f = issues.facts(self.db, "bbbbbbbbbbbbbbbb", ("crash",), today=TODAY)
        self.assertIn("`` System.Weird`1 ``", issues.body(f, "https://d"))

    def test_bodies_hold_no_log_text(self):
        # The bot reads only the export: report fields, never a bundle. Nothing it stores could hold log text.
        cols = {r[1] for r in self.db.execute("PRAGMA table_info(report_bundles)")}
        self.assertEqual(cols, {"id", "report_id", "received", "bytes", "uploaded"})


class RegressionTests(unittest.TestCase):
    def setUp(self):
        self.db = store.connect(":memory:")
        old = [["Native", "v1"], ["Diplomacy", "v1.0"]]
        new = [["Native", "v1"], ["Diplomacy", "v1.1"]]
        reps = [report(i, day="2026-11-01", mods=old, ml="1.13.0") for i in range(1, 3)]
        reps += [report(i, day="2026-11-20", mods=new) for i in range(3, 9)]
        sets = [{"modSet": "old", "modCount": 2, "mods": old}, {"modSet": "new", "modCount": 2, "mods": new}]
        sync.sync(self.db, FakeExport(reps, clean=[clean("2026-11-01", "old", 100, ml="1.13.0"), clean("2026-11-20", "new", 30)], sets=sets))

    def test_flags_a_version_that_crashes_far_more_than_the_one_before(self):
        found = dict(regressions.find(self.db, cfg()))
        self.assertIn("mod:Diplomacy:v1.1", found)
        self.assertIn("Diplomacy v1.1 crashes 20% of sessions (6 in 30), against 2.0% for v1.0 (2 in 100)", found["mod:Diplomacy:v1.1"])
        self.assertIn("modderlords:modderlords:1.14.0", found)
        self.assertNotIn("mod:Native:v1", found, "the game's own modules are not judged")

    def test_says_nothing_without_enough_sessions_and_announces_each_once(self):
        self.assertEqual(regressions.find(self.db, cfg(regression_min_sessions=50)), [])
        c = cfg()
        self.assertEqual(len(regressions.new_alerts(self.db, c)), 2)
        self.assertEqual(regressions.new_alerts(self.db, c), [])


def bundle(id, report_id=None, day=None):
    day = day or sync.today()
    return {"id": id, "report_id": report_id, "received": day, "bytes": 448113, "uploaded": day}


class UnsignedTests(unittest.TestCase):
    """Reports written by hand are announced once each; crashes without a signature share one line a night."""

    def setUp(self):
        self.db, self.sent, self.gh = store.connect(":memory:"), [], FakeGitHub()

    def run_with(self, fake, fails=False, **over):
        def send(_, text):
            if fails:
                raise OSError("no network")
            self.sent.append(text)
        with mock.patch("triage.sync.fetch_page", lambda c, a, s: fake(a, s)), mock.patch("triage.__main__.GitHub", lambda t, r: self.gh):
            run_once(cfg(github_token="g", **over), self.db, type("N", (), {"send": send})())

    def test_a_report_written_by_hand_is_announced_once(self):
        fake = FakeExport([], bundles=[bundle("k1")])
        self.run_with(fake)
        self.assertEqual(len(self.sent), 1)
        self.assertIn(f"- `k1`, 438 KB, {sync.today()}", self.sent[0], "the day alone, where no time was kept")
        self.assertIn("https://dash.example/bundles", self.sent[0])
        self.run_with(fake)
        self.assertEqual(len(self.sent), 1, "the export repeats recent bundles; the message does not")

    def test_a_report_written_by_hand_says_when_it_was_sent(self):
        sent = {**bundle("k4"), "uploaded": f"{sync.today()}T22:27:04Z"}
        self.run_with(FakeExport([], bundles=[sent]))
        self.assertRegex(self.sent[0], r"- `k4`, 438 KB, <t:\d{10}:f>")
        self.assertEqual(unsigned.sent_at("2026-12-25T22:27:04Z"), "<t:1798237624:f>")

    def test_unidentified_crashes_share_one_line(self):
        day = sync.today()
        few = [["Native", "v1"]]
        reps = [report(1, kind="failed-start", sig=None, day=day), report(2, kind="failed-start", sig=None, day=day),
                report(3, kind="game-crash", sig=None, day=day, mods=few), report(4, kind="join-refused", sig=None, day=day)]
        self.run_with(FakeExport(reps, bundles=[bundle("k2", 1)]))
        lines = [x for x in self.sent[0].splitlines() if "Unidentified" in x]
        self.assertEqual(len(lines), 1)
        self.assertIn("2 failed starts, 1 game crash. Mod lists failing most: 2 with 3 mods (", lines[0])
        self.assertIn("latest report 2); 1 with 1 mod (", lines[0])
        self.assertNotIn("k2", self.sent[0], "logs that belong to a report get no line of their own")
        self.run_with(FakeExport([]))
        self.assertEqual(len(self.sent), 1, "nothing new, no message")
        self.run_with(FakeExport([report(5, kind="crash", sig=None, day=day)]))
        self.assertIn("**Unidentified crashes:** 1 crash.", self.sent[1])

    def test_refused_joins_alone_send_nothing(self):
        self.run_with(FakeExport([report(1, kind="join-refused", sig=None, day=sync.today())]))
        self.assertEqual(self.sent, [])

    def test_the_first_run_leaves_old_reports_out(self):
        self.run_with(FakeExport([report(1, sig=None, day="2026-01-01")], bundles=[bundle("old", day="2026-01-01")]))
        self.assertEqual(self.sent, [])

    def test_a_message_that_failed_to_send_goes_out_on_the_next_run(self):
        day = sync.today()
        fake = FakeExport([report(1, day=day), report(2, day=day), report(3, sig=None, day=day)], bundles=[bundle("k3")])
        with self.assertRaises(OSError):
            self.run_with(fake, fails=True)
        self.run_with(fake)
        self.assertEqual(len(self.sent), 1)
        for part in ("opened #1", "`k3`", "1 crash."):
            self.assertIn(part, self.sent[0])
        self.run_with(fake)
        self.assertEqual(len(self.sent), 1)

    def test_a_dry_run_marks_nothing(self):
        fake = FakeExport([report(1, sig=None, day=sync.today())], bundles=[bundle("k4")])
        self.run_with(fake, dry_run=True)
        self.run_with(fake)
        self.assertEqual(len(self.sent), 2)
        self.assertIn("`k4`", self.sent[1])
        self.assertIn("1 crash.", self.sent[1])


class RunTests(unittest.TestCase):
    def test_a_run_messages_only_when_something_is_notable(self):
        db = store.connect(":memory:")
        sent = []
        notifier = type("N", (), {"send": lambda self, t: sent.append(t)})()
        fake = FakeExport([report(1), report(2)])
        gh = FakeGitHub()
        with mock.patch("triage.sync.fetch_page", lambda c, a, s: fake(a, s)), mock.patch("triage.__main__.GitHub", lambda t, r: gh):
            c = cfg(github_token="g")
            run_once(c, db, notifier)
            self.assertEqual(len(sent), 1)
            self.assertIn("2 new reports", sent[0])
            self.assertIn("opened #1", sent[0])
            run_once(c, db, notifier)
            self.assertEqual(len(sent), 1, "a quiet night sends nothing")

    def test_discord_messages_are_split_and_mention_nobody(self):
        calls = []
        with mock.patch("triage.notify.request", lambda m, u, body=None, **k: calls.append(body)):
            notify.DiscordNotifier("https://discord.example/hook").send("x\n" * 1500)
        self.assertEqual(len(calls), 2)
        self.assertTrue(all(len(c["content"]) <= notify.DISCORD_LIMIT for c in calls))
        self.assertEqual(calls[0]["allowed_mentions"], {"parse": []})

    def test_placeholders_count_as_unset_and_fall_back_to_the_log(self):
        env = {"EXPORT_TOKEN": "REPLACE_ME_export", "GITHUB_TOKEN": "", "DISCORD_WEBHOOK_URL": "REPLACE_ME", "ISSUE_MIN_REPORTS": ""}
        with mock.patch.dict(os.environ, env, clear=True):
            c = Config.from_env()
        self.assertEqual(c.missing(), ["EXPORT_TOKEN", "GITHUB_TOKEN", "DISCORD_WEBHOOK_URL"])
        self.assertEqual(c.issue_min_reports, 2)
        self.assertIsInstance(notify.make(c), notify.LogNotifier)
        with redirect_stderr(io.StringIO()):
            notify.make(c).send("hi")

    def test_the_next_run_is_today_or_tomorrow_at_run_at(self):
        now = dt.datetime(2026, 12, 2, 4, 0, tzinfo=dt.timezone.utc)
        self.assertEqual(seconds_until("03:30", now), 23.5 * 3600)
        self.assertEqual(seconds_until("05:00", now), 3600)


if __name__ == "__main__":
    unittest.main()
