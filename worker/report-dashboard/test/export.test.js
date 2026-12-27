import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import worker from "../src/index.js";

// The intake's own schema on Node's SQLite; every statement is recorded, to prove the export only reads.
function d1(sqls = []) {
  const db = new DatabaseSync(":memory:");
  db.exec(readFileSync(new URL("../../compat-intake/reports-schema.sql", import.meta.url), "utf8"));
  const prepare = (sql) => {
    sqls.push(sql);
    let params = [];
    const stmt = { bind: (...p) => { params = p; return stmt; }, all: async () => ({ results: db.prepare(sql).all(...params) }) };
    return stmt;
  };
  return { prepare, raw: db };
}

function seed(db) {
  const ins = db.raw.prepare(`INSERT INTO reports (id, received, kind, reason, sig_type, sig_frames, sig_hash, exit_code, session_seconds,
    modderlords, coop, game, mod_set, mod_count) VALUES (?, ?, ?, NULL, 'System.X', '["A.B()"]', 'aaaaaaaaaaaaaaaa', 1, 60, '1.14.0', '0.1.8', '1.3.4', 'set1', 2)`);
  for (let id = 1; id <= 5; id++) {
    ins.run(id, "2026-12-01", id === 5 ? "join-refused" : "crash");
    db.raw.prepare("INSERT INTO report_mods VALUES (?, 0, 'Native', 'v1'), (?, 1, 'Diplomacy', 'v2')").run(id, id);
  }
  db.raw.prepare("INSERT INTO report_mismatches VALUES (5, 0, 'Diplomacy', 'v2', 'v1')").run();
  db.raw.prepare("INSERT INTO mod_sets VALUES ('set1', 2), ('old', 1)").run();
  db.raw.prepare("INSERT INTO mod_set_mods VALUES ('set1', 0, 'Native', 'v1'), ('set1', 1, 'Diplomacy', 'v2'), ('old', 0, 'Native', 'v0')").run();
  db.raw.prepare("INSERT INTO clean_sessions VALUES ('2026-12-01', 'set1', '1.14.0', '0.1.8', '1.3.4', 7, 3600, 4), ('2026-10-01', 'old', '', '', '', 1, 60, NULL)").run();
  db.raw.prepare("INSERT INTO report_bundles VALUES ('k1', 1, '2026-12-01', 2048, '2026-12-01'), ('k2', 2, '2026-12-01', NULL, NULL)").run();
}

const TOKEN = "an-export-token-long-enough-here";
const get = (e, q, auth = `Bearer ${TOKEN}`) =>
  worker.fetch(new Request(`https://dash.example/export${q}`, { headers: auth ? { Authorization: auth } : {} }), e);

test("the export pages through reports with their mods, and sends clean sessions, mod sets and bundles from a day on", async () => {
  const sqls = [];
  const db = d1(sqls);
  seed(db);
  const e = { DASHBOARD_TOKEN: "x".repeat(30), EXPORT_TOKEN: TOKEN, REPORTS: db };

  const first = await (await get(e, "?after=0&limit=2&since=2026-11-01")).json();
  assert.deepEqual(first.reports.map((r) => r.id), [1, 2]);
  assert.equal(first.more, true);
  assert.deepEqual(first.reports[0].mods, [["Native", "v1"], ["Diplomacy", "v2"]]);
  assert.deepEqual(first.cleanSessions.map((c) => c.mod_set), ["set1"]);
  assert.deepEqual(first.modSets, [{ modSet: "set1", modCount: 2, mods: [["Native", "v1"], ["Diplomacy", "v2"]] }]);
  assert.deepEqual(first.bundles.map((b) => b.id), ["k1"], "only bundles whose logs arrived");

  const rest = await (await get(e, "?after=2&limit=10&since=2026-11-01")).json();
  assert.deepEqual(rest.reports.map((r) => r.id), [3, 4, 5]);
  assert.equal(rest.more, false);
  assert.deepEqual(rest.reports[2].mismatches, [["Diplomacy", "v2", "v1"]]);
  assert.deepEqual(rest.reports[0].mismatches, []);

  for (const sql of sqls) assert.match(sql.trim(), /^SELECT\b/i);
});

test("the export needs its own token, and the dashboard cookie does not open it", async () => {
  const db = d1();
  seed(db);
  const e = { DASHBOARD_TOKEN: "x".repeat(30), EXPORT_TOKEN: TOKEN, REPORTS: db };
  assert.equal((await get(e, "", null)).status, 403);
  assert.equal((await get(e, "", "Bearer wrong")).status, 403);
  assert.equal((await get(e, "", `Bearer ${"x".repeat(30)}`)).status, 403);
  assert.equal((await get({ ...e, EXPORT_TOKEN: undefined }, "")).status, 503);
  assert.equal((await get(e, "")).status, 200);
});

test("a Live Server's reports are not exported: the bot's crash rates have no clean sessions to set them against", async () => {
  const db = d1();
  seed(db);
  db.raw.prepare("INSERT INTO live_reports VALUES (3, 'lab-rat-1', 1)").run();
  const all = await (await get({ DASHBOARD_TOKEN: "x".repeat(30), EXPORT_TOKEN: TOKEN, REPORTS: db }, "?after=0&limit=10")).json();
  assert.deepEqual(all.reports.map((r) => r.id), [1, 2, 4, 5]);
});
