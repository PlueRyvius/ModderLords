import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import worker from "../src/index.js";
import { validateReport } from "../src/reports.js";

// A D1 database over Node's own SQLite, with reports-schema.sql applied, so the worker's SQL runs for real. `seen`
// collects every value bound into a statement, to prove what is (and is not) stored.
function d1(seen = []) {
  const db = new DatabaseSync(":memory:");
  db.exec(readFileSync(new URL("../reports-schema.sql", import.meta.url), "utf8"));
  const prepare = (sql) => {
    let params = [];
    const stmt = {
      bind: (...p) => { params = p; seen.push(...p); return stmt; },
      first: async () => db.prepare(sql).get(...params) ?? null,
      all: async () => ({ results: db.prepare(sql).all(...params) }),
      run: async () => db.prepare(sql).run(...params),
    };
    return stmt;
  };
  return { prepare, batch: async (stmts) => { for (const s of stmts) await s.run(); }, raw: db };
}
const kv = () => { const m = new Map(); return { get: async (k) => m.get(k) ?? null, put: async (k, v) => { m.set(k, v); } }; };
const env = (seen) => ({ IP_SALT: "s", LIMITS: kv(), REPORTS: d1(seen) });

const report = (over = {}) => ({
  schema: 1,
  kind: "crash",
  reason: "exit 0xE0434352",
  signature: { type: "System.NullReferenceException", frames: ["Diplomacy.Behaviors.WarBehavior.Tick()", "TaleWorlds.CampaignSystem.Campaign.Tick()"] },
  exitCode: -532462766,
  sessionSeconds: 5400,
  versions: { modderLords: "1.11.0", coop: "0.1.8", game: "1.3.4" },
  mods: [{ id: "Native", version: "v1.3.4" }, { id: "Bannerlord.Harmony", version: "v2.3.3" }, { id: "Diplomacy", version: "v1.2.13" }],
  ...over,
});
const post = (e, body, ip = "1.2.3.4") => worker.fetch(new Request("https://w.example/reports", {
  method: "POST", body: typeof body === "string" ? body : JSON.stringify(body),
  headers: { "Content-Type": "application/json", "CF-Connecting-IP": ip },
}), e);
const summary = async (e, q = "") => (await worker.fetch(new Request(`https://w.example/reports/summary${q}`), e)).json();

test("a report is stored with its mods in load order, and the summary counts it per mod and version", async () => {
  const e = env();
  assert.equal((await post(e, report())).status, 201);
  assert.equal((await post(e, report({ kind: "desync", reason: "2 exceptions while serving", exitCode: 0 }))).status, 201);
  assert.equal((await post(e, report({ kind: "failed-start", signature: null, mods: [{ id: "Native", version: "v1.3.4" }, { id: "TAOM", version: "v3.0" }] }))).status, 201);

  const order = e.REPORTS.raw.prepare("SELECT mod_id FROM report_mods WHERE report_id = 1 ORDER BY position").all().map((r) => r.mod_id);
  assert.deepEqual(order, ["Native", "Bannerlord.Harmony", "Diplomacy"]);

  const s = await summary(e);
  assert.deepEqual(s.totals, { reports: 3, crash: 1, desync: 1, failedStart: 1 });
  assert.deepEqual(s.mods.find((m) => m.id === "Diplomacy"), { id: "Diplomacy", version: "v1.2.13", reports: 2, crash: 1, desync: 1, failedStart: 0 });
  assert.ok(!s.mods.some((m) => m.id === "Native"), "the game's own modules are left out by default");
  assert.ok((await summary(e, "?all=1")).mods.some((m) => m.id === "Native"));
  assert.equal(s.signatures.length, 1, "the same type and frames are one signature");
  assert.equal(s.signatures[0].reports, 2);
  assert.deepEqual(s.signatures[0].frames, report().signature.frames);
  assert.equal(s.modSets.length, 2, "two distinct mod sets");
  assert.deepEqual(s.modSets.map((m) => m.reports), [2, 1]);
  assert.deepEqual(s.versions, [{ coop: "0.1.8", game: "1.3.4", reports: 3, crash: 1, desync: 1, failedStart: 1 }]);
});

test("nothing about the sender is stored: no IP, no hash of it, and only the day it arrived", async () => {
  const seen = [];
  const e = env(seen);
  assert.equal((await post(e, report(), "203.0.113.9")).status, 201);
  assert.ok(seen.length > 0);
  assert.ok(!seen.some((p) => String(p).includes("203.0.113.9")));
  const row = e.REPORTS.raw.prepare("SELECT * FROM reports").get();
  assert.match(row.received, /^\d{4}-\d{2}-\d{2}$/);
  const columns = Object.keys(row);
  for (const c of ["ip", "sender", "who", "voter"]) assert.ok(!columns.includes(c), c);
});

test("anything that is not exactly a report is refused, not trimmed", async () => {
  const refused = (over) => validateReport(report(over)).problems;
  assert.equal(validateReport(report()).problems, undefined);
  assert.ok(refused({ steamId: "76561198000000000" }), "unknown top-level field");
  assert.ok(refused({ kind: "hang" }));
  assert.ok(refused({ schema: 2 }));
  assert.ok(refused({ mods: [{ id: "Diplomacy", version: "1", path: "C:\\Users\\andy\\Mods\\Diplomacy" }] }), "unknown mod field");
  assert.ok(refused({ mods: [{ id: "C:\\Users\\andy\\Mods", version: "1" }] }), "a path as a mod id");
  assert.ok(refused({ mods: Array.from({ length: 401 }, (_, i) => ({ id: `M${i}`, version: "1" })) }));
  assert.ok(refused({ reason: "save 'Andy's campaign' failed" }), "quotes mean free text");
  assert.ok(refused({ reason: "C:\\Users\\andy\\save.sav" }));
  assert.ok(refused({ signature: { type: "System.Exception", frames: ["Foo.Bar() in C:\\Users\\andy\\src\\Foo.cs:line 3"] } }), "a frame with a path");
  assert.ok(refused({ signature: { type: "System.Exception: Hero Andy was null", frames: [] } }), "a message after the type");
  assert.ok(refused({ signature: { type: "System.Exception", frames: ["a()", "b()", "c()", "d()", "e()", "f()"] } }));
  assert.ok(refused({ signature: { type: "System.Exception", frames: [], message: "x" } }));
  assert.ok(refused({ versions: { modderLords: "1", coop: "1", game: "1", machine: "DESKTOP-ANDY" } }));
  assert.ok(refused({ sessionSeconds: -1 }));
  assert.ok(refused({ exitCode: 1.5 }));
  assert.ok(refused({ mods: [{ id: "Bad\u0000Id", version: "1" }] }));

  const e = env();
  const res = await post(e, report({ playerName: "Andy" }));
  assert.equal(res.status, 422);
  assert.ok((await res.json()).problems.length > 0);
  assert.equal((await post(e, "{")).status, 400);
  assert.equal((await post(e, "x".repeat(70 * 1024))).status, 413);
  assert.equal((await summary(e)).totals.reports, 0);
});

test("generic, nested and compiler-made method names pass as frames", () => {
  const frames = [
    "System.Collections.Generic.Dictionary`2.FindValue(TKey key)",
    "Coop.Core.Server.Services.<>c__DisplayClass5_0.<Handle>b__0()",
    "DMD<TaleWorlds.CampaignSystem.Campaign.Tick>(Campaign this)",
    "Foo.Bar(Int32[] values, List`1& list)",
  ];
  assert.equal(validateReport(report({ signature: { type: "System.Collections.Generic.KeyNotFoundException", frames } })).problems, undefined);
});

test("the eleventh report in an hour from one sender is refused; others still get through", async () => {
  const e = env();
  for (let i = 0; i < 10; i++) assert.equal((await post(e, report())).status, 201);
  assert.equal((await post(e, report())).status, 429);
  assert.equal((await post(e, report(), "8.8.8.8")).status, 201);
});

test("only POST to /reports and GET of the summary; without the database it says so", async () => {
  const e = env();
  assert.equal((await worker.fetch(new Request("https://w.example/reports"), e)).status, 405);
  assert.equal((await worker.fetch(new Request("https://w.example/reports/summary", { method: "POST" }), e)).status, 405);
  assert.equal((await worker.fetch(new Request("https://w.example/reports/other"), e)).status, 404);
  assert.equal((await worker.fetch(new Request("https://w.example/reports", { method: "POST", body: "{}" }), e)).status, 415);
  delete e.REPORTS;
  assert.equal((await post(e, report())).status, 503);
});
