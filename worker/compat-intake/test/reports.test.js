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
// R2 as far as the worker uses it: put, get with a body, delete of a list of keys.
function r2() {
  const m = new Map();
  return {
    put: async (k, v, opts) => { m.set(k, { bytes: new Uint8Array(v), opts }); },
    get: async (k) => (m.has(k) ? { body: m.get(k).bytes, size: m.get(k).bytes.length } : null),
    delete: async (keys) => { for (const k of [].concat(keys)) m.delete(k); },
    raw: m,
  };
}
const ADMIN = "admin-secret";
const env = (seen) => ({ IP_SALT: "s", LIMITS: kv(), REPORTS: d1(seen), BUNDLES: r2(), ADMIN_TOKEN: ADMIN });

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
  assert.deepEqual(s.totals, { reports: 3, crash: 1, desync: 1, failedStart: 1, gameCrash: 0, joinRefused: 0, clean: 0, rate: null });
  assert.deepEqual(s.mods.find((m) => m.id === "Diplomacy"), { id: "Diplomacy", version: "v1.2.13", reports: 2, crash: 1, desync: 1, failedStart: 0, gameCrash: 0, joinRefused: 0, clean: 0, rate: null });
  assert.ok(!s.mods.some((m) => m.id === "Native"), "the game's own modules are left out by default");
  assert.ok((await summary(e, "?all=1")).mods.some((m) => m.id === "Native"));
  assert.equal(s.signatures.length, 1, "the same type and frames are one signature");
  assert.equal(s.signatures[0].reports, 2);
  assert.deepEqual(s.signatures[0].frames, report().signature.frames);
  assert.equal(s.modSets.length, 2, "two distinct mod sets");
  assert.deepEqual(s.modSets.map((m) => m.reports), [2, 1]);
  assert.deepEqual(s.versions, [{ coop: "0.1.8", game: "1.3.4", reports: 3, crash: 1, desync: 1, failedStart: 1, gameCrash: 0, joinRefused: 0, clean: 0, rate: null }]);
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

// ---- clean sessions and crash rates --------------------------------------------------------------------------

const clean = (over = {}) => report({ kind: "clean", reason: null, signature: null, exitCode: 0, peakPlayers: 3, ...over });

test("clean sessions are counted, not stored one by one, and turn report counts into rates", async () => {
  const e = env();
  for (let i = 0; i < 4; i++) assert.equal((await post(e, clean({ sessionSeconds: 3600, peakPlayers: i }))).status, 201);
  assert.equal((await post(e, clean({ mods: [{ id: "Native", version: "v1.3.4" }, { id: "TAOM", version: "v3.0" }] }))).status, 201);
  assert.equal((await post(e, report())).status, 201);
  assert.equal((await post(e, report({ kind: "desync", reason: "1 exception while serving", exitCode: 0 }))).status, 201);

  const raw = e.REPORTS.raw;
  assert.equal(raw.prepare("SELECT COUNT(*) AS n FROM clean_sessions").get().n, 2, "one row per day and mod set, not per session");
  const row = raw.prepare("SELECT * FROM clean_sessions WHERE sessions = 4").get();
  assert.equal(row.seconds, 4 * 3600);
  assert.equal(row.peak_players, 3);
  assert.equal(raw.prepare("SELECT COUNT(*) AS n FROM mod_set_mods").get().n, 5, "each mod set's list is written once");
  assert.equal(raw.prepare("SELECT COUNT(*) AS n FROM reports WHERE kind = 'clean'").get().n, 0);

  const s = await summary(e);
  assert.deepEqual(s.totals, { reports: 2, crash: 1, desync: 1, failedStart: 0, gameCrash: 0, joinRefused: 0, clean: 5, rate: 0.4 });
  assert.deepEqual(s.mods.find((m) => m.id === "Diplomacy"), { id: "Diplomacy", version: "v1.2.13", reports: 2, crash: 1, desync: 1, failedStart: 0, gameCrash: 0, joinRefused: 0, clean: 4, rate: 0.5 });
  assert.deepEqual(s.mods.find((m) => m.id === "TAOM"), { id: "TAOM", version: "v3.0", reports: 0, crash: 0, desync: 0, failedStart: 0, gameCrash: 0, joinRefused: 0, clean: 1, rate: 0 });
  assert.ok(!s.mods.some((m) => m.id === "Native"));
  const crashed = s.modSets[0];
  assert.equal(crashed.reports, 2);
  assert.equal(crashed.clean, 4);
  assert.equal(crashed.rate, 0.5);
  assert.equal(crashed.mods, 3);
  assert.deepEqual(s.modSets[1], { modSet: s.modSets[1].modSet, mods: 2, reports: 0, crash: 0, desync: 0, failedStart: 0, gameCrash: 0, joinRefused: 0, clean: 1, rate: 0 });
  assert.deepEqual(s.versions, [{ coop: "0.1.8", game: "1.3.4", reports: 2, crash: 1, desync: 1, failedStart: 0, gameCrash: 0, joinRefused: 0, clean: 5, rate: 0.4 }]);
});

test("a clean session has no reason or error, and the player peak comes only with one", () => {
  assert.equal(validateReport(clean()).problems, undefined);
  assert.equal(validateReport(clean({ peakPlayers: undefined })).problems, undefined, "the peak is optional");
  assert.equal(validateReport(clean({ peakPlayers: null })).problems, undefined);
  assert.ok(validateReport(clean({ reason: "exit 0" })).problems);
  assert.ok(validateReport(clean({ signature: report().signature })).problems);
  assert.ok(validateReport(clean({ peakPlayers: -1 })).problems);
  assert.ok(validateReport(clean({ peakPlayers: 1001 })).problems);
  assert.ok(validateReport(clean({ peakPlayers: 2.5 })).problems);
  assert.ok(validateReport(clean({ peakPlayers: "4" })).problems);
  assert.ok(validateReport(report({ peakPlayers: 3 })).problems, "not with a crash");
});

test("only a crash or failed start gets an id to attach logs to", async () => {
  const e = env();
  const crash = await (await post(e, report())).json();
  assert.match(crash.id, /^[0-9a-z]{4}(-[0-9a-z]{4}){3}$/);
  const failed = await (await post(e, report({ kind: "failed-start" }))).json();
  assert.ok(failed.id && failed.id !== crash.id);
  assert.deepEqual(await (await post(e, report({ kind: "desync" }))).json(), { stored: true });
  assert.deepEqual(await (await post(e, clean())).json(), { stored: true });
});

// ---- logs on request ----------------------------------------------------------------------------------------

const only = (list) => { assert.equal(list.length, 1); return list[0]; };
const zip = (size = 100) => { const b = new Uint8Array(size); b.set([0x50, 0x4b, 0x03, 0x04]); return b; };
const upload = (e, path, body, { ip = "1.2.3.4", type = "application/zip" } = {}) => worker.fetch(new Request(`https://w.example${path}`, {
  method: "POST", body, headers: { "Content-Type": type, "CF-Connecting-IP": ip },
}), e);
const admin = (e, path, token = ADMIN) => worker.fetch(new Request(`https://w.example${path}`, token ? { headers: { Authorization: `Bearer ${token}` } } : {}), e);

test("the logs for a crash are stored once under its id, and only the maintainer can list or download them", async () => {
  const e = env();
  const { id } = await (await post(e, report())).json();
  const res = await upload(e, `/reports/${id}/bundle`, zip(2048));
  assert.equal(res.status, 201);
  assert.deepEqual(await res.json(), { id, report: true });
  assert.ok(e.BUNDLES.raw.has(`bundles/${id}.zip`));
  assert.equal((await upload(e, `/reports/${id}/bundle`, zip())).status, 409, "once only");

  for (const token of [null, "wrong"]) {
    assert.equal((await admin(e, "/reports/bundles", token)).status, 403);
    assert.equal((await admin(e, `/reports/${id}/bundle`, token)).status, 403);
  }
  const list = await (await admin(e, "/reports/bundles")).json();
  const b = only(list.bundles);
  assert.equal(b.id, id);
  assert.equal(b.bytes, 2048);
  assert.equal(b.report.kind, "crash");
  assert.equal(b.report.signature.type, "System.NullReferenceException");
  const sigHash = b.report.signature.hash;
  assert.equal((await summary(e)).signatures[0].hash, sigHash, "the summary's signature hash filters the list");
  assert.equal((await (await admin(e, `/reports/bundles?sig=${sigHash}`)).json()).bundles.length, 1);
  assert.equal((await (await admin(e, "/reports/bundles?sig=0000000000000000")).json()).bundles.length, 0);

  const download = await admin(e, `/reports/${id}/bundle`);
  assert.equal(download.status, 200);
  assert.equal(download.headers.get("Content-Type"), "application/zip");
  assert.equal(new Uint8Array(await download.arrayBuffer()).length, 2048);

  const none = { ...e };
  delete none.ADMIN_TOKEN;
  assert.equal((await admin(none, "/reports/bundles")).status, 403, "no token set means nobody");
});

test("logs without a report get an id of their own", async () => {
  const e = env();
  const res = await upload(e, "/reports/bundles", zip());
  assert.equal(res.status, 201);
  const { id, report: linked } = await res.json();
  assert.match(id, /^[0-9a-z]{4}(-[0-9a-z]{4}){3}$/);
  assert.equal(linked, false);
  const b = only((await (await admin(e, "/reports/bundles")).json()).bundles);
  assert.equal(b.id, id);
  assert.equal(b.report, null);
});

/** A ZIP of uncompressed files, as far as bundle-summary.js reads one. */
function zipOf(files) {
  const text = new TextEncoder();
  const local = [], central = [];
  let at = 0;
  for (const [name, content] of Object.entries(files)) {
    const n = text.encode(name), c = text.encode(content);
    const l = new DataView(new ArrayBuffer(30)), d = new DataView(new ArrayBuffer(46));
    l.setUint32(0, 0x04034b50, true); l.setUint32(18, c.length, true); l.setUint32(22, c.length, true); l.setUint16(26, n.length, true);
    d.setUint32(0, 0x02014b50, true); d.setUint32(20, c.length, true); d.setUint32(24, c.length, true); d.setUint16(28, n.length, true); d.setUint32(42, at, true);
    local.push(new Uint8Array(l.buffer), n, c);
    central.push(new Uint8Array(d.buffer), n);
    at += 30 + n.length + c.length;
  }
  const end = new DataView(new ArrayBuffer(22));
  const size = central.reduce((s, b) => s + b.length, 0), count = Object.keys(files).length;
  end.setUint32(0, 0x06054b50, true); end.setUint16(8, count, true); end.setUint16(10, count, true); end.setUint32(12, size, true); end.setUint32(16, at, true);
  return new Uint8Array(Buffer.concat([...local, ...central, new Uint8Array(end.buffer)]));
}

test("logs a person sends are flagged in Discord without what they wrote; a crash's logs are not, and a failure loses nothing", async () => {
  const real = globalThis.fetch;
  const sent = [];
  const link = "<https://modderlords-report-dashboard.modderlords.workers.dev/bundles>";
  try {
    globalThis.fetch = async (url, init) => { sent.push(JSON.parse(init.body)); return new Response(null, { status: 204 }); };
    const e = { ...env(), DISCORD_WEBHOOK_URL: "https://discord.com/api/webhooks/123/abc-DEF_1" };
    const bundle = (mode, version) => zipOf({
      "environment.json": JSON.stringify({ Mode: mode, ModderLordsVersion: version }), "description.txt": "my secret words @everyone",
    });

    const { id } = await (await upload(e, "/reports/bundles", bundle("Host", "1.26.2"))).json();
    const stored = (key) => e.REPORTS.raw.prepare("SELECT uploaded FROM report_bundles WHERE id = ?").get(key).uploaded;
    const at = (key) => `sent <t:${Date.parse(stored(key)) / 1000}:f>`;
    assert.match(stored(id), /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$/);
    assert.ok(Math.abs(Date.now() - Date.parse(stored(id))) < 60_000);
    assert.equal(only(sent).content, `Problem report from a host on ModderLords 1.26.2: \`${id}\`, ${at(id)}, with a description ${link}`);
    assert.deepEqual(sent[0].allowed_mentions, { parse: [] });

    // What the ZIP says about itself is a stranger's text too.
    const odd = await (await upload(e, "/reports/bundles", bundle("@everyone", "1.0 @here"), { ip: "2.2.2.2" })).json();
    assert.equal(sent[1].content, `Problem report from someone: \`${odd.id}\`, ${at(odd.id)}, with a description ${link}`);
    const bare = await (await upload(e, "/reports/bundles", zip(), { ip: "3.3.3.3" })).json();
    assert.equal(sent[2].content, `Problem report from someone: \`${bare.id}\`, ${at(bare.id)} ${link}`);

    const crash = await (await post(e, report())).json();
    assert.equal((await upload(e, `/reports/${crash.id}/bundle`, bundle("Host", "1.26.2"), { ip: "4.4.4.4" })).status, 201);
    assert.match(stored(crash.id), /^\d{4}-\d\d-\d\d$/, "a crash's logs keep only the day, like its report");
    assert.equal((await upload(e, "/reports/bundles", new Uint8Array(100), { ip: "5.5.5.5" })).status, 400);
    assert.equal((await upload(env(), "/reports/bundles", zip())).status, 201);
    assert.equal(sent.length, 3, "not for a crash's logs, a refused upload or without the secret");

    globalThis.fetch = async () => { throw new Error("Discord is down"); };
    const kept = await upload(e, "/reports/bundles", zip(), { ip: "6.6.6.6" });
    assert.equal(kept.status, 201);
    assert.ok(e.BUNDLES.raw.has(`bundles/${(await kept.json()).id}.zip`));
  } finally {
    globalThis.fetch = real;
  }
});

test("logs are refused when too large, not a ZIP, for no report, too late, or too often", async () => {
  const e = env();
  const { id } = await (await post(e, report())).json();
  assert.equal((await upload(e, `/reports/${id}/bundle`, zip(10 * 1024 * 1024 + 1))).status, 413);
  assert.equal((await upload(e, "/reports/bundles", zip(10 * 1024 * 1024 + 1))).status, 413);
  assert.equal((await upload(e, `/reports/${id}/bundle`, new Uint8Array(100))).status, 400, "no ZIP signature");
  assert.equal((await upload(e, `/reports/${id}/bundle`, zip(), { type: "application/octet-stream" })).status, 415);
  assert.equal((await upload(e, "/reports/aaaa-bbbb-cccc-dddd/bundle", zip())).status, 404, "an id nobody was given");
  assert.equal((await upload(e, "/reports/../bundle", zip())).status, 404);
  assert.equal((await upload(e, "/reports/1/bundle", zip())).status, 404, "a report's row number is not its id");
  assert.equal(e.BUNDLES.raw.size, 0);

  e.REPORTS.raw.prepare("UPDATE report_bundles SET received = '2020-01-01' WHERE id = ?").run(id);
  assert.equal((await upload(e, `/reports/${id}/bundle`, zip())).status, 410);

  const f = env();
  for (let i = 0; i < 3; i++) assert.equal((await upload(f, "/reports/bundles", zip())).status, 201);
  assert.equal((await upload(f, "/reports/bundles", zip())).status, 429);
  assert.equal((await upload(f, "/reports/bundles", zip(), { ip: "8.8.8.8" })).status, 201);
  delete f.BUNDLES;
  assert.equal((await upload(f, "/reports/bundles", zip(), { ip: "9.9.9.9" })).status, 503);
});

test("the list deletes logs past 30 days, and ids whose logs never came", async () => {
  const e = env();
  const { id: old } = await (await post(e, report())).json();
  const { id: unused } = await (await post(e, report())).json();
  const { id: fresh } = await (await post(e, report())).json();
  assert.equal((await upload(e, `/reports/${old}/bundle`, zip())).status, 201);
  assert.equal((await upload(e, `/reports/${fresh}/bundle`, zip())).status, 201);
  const raw = e.REPORTS.raw;
  raw.prepare("UPDATE report_bundles SET uploaded = '2020-01-01' WHERE id = ?").run(old);
  raw.prepare("UPDATE report_bundles SET received = '2020-01-01' WHERE id = ?").run(unused);
  assert.equal((await admin(e, `/reports/${old}/bundle`)).status, 404, "past 30 days even before the list prunes it");

  const list = await (await admin(e, "/reports/bundles")).json();
  assert.deepEqual(list.bundles.map((b) => b.id), [fresh]);
  assert.ok(!e.BUNDLES.raw.has(`bundles/${old}.zip`));
  assert.ok(e.BUNDLES.raw.has(`bundles/${fresh}.zip`));
  assert.deepEqual(raw.prepare("SELECT id FROM report_bundles ORDER BY id").all().map((r) => r.id), [fresh]);
});

// ---- the player's side: game crashes and refused joins --------------------------------------------------------

const refused = (over = {}) => report({
  kind: "join-refused", reason: "module validation", signature: null, exitCode: 0,
  mismatches: [{ id: "Diplomacy", server: "v1.2.13", client: "v1.2.12" }, { id: "TAOM", server: "v3.0", client: null }, { id: "Extra", server: null, client: null }],
  ...over,
});

test("a refused join stores which mods differed, and the summary counts them apart from the crash rate", async () => {
  const e = env();
  const res = await post(e, refused());
  assert.equal(res.status, 201);
  assert.deepEqual(await res.json(), { stored: true }, "no logs for a refused join");
  assert.equal((await post(e, refused({ mismatches: [{ id: "Diplomacy", server: "v1.2.13", client: "v1.2.12" }] }))).status, 201);
  assert.equal((await post(e, clean())).status, 201);
  const game = await (await post(e, report({ kind: "game-crash", reason: "MissingMethodException" }))).json();
  assert.ok(game.id, "a game crash can take logs");

  const rows = e.REPORTS.raw.prepare("SELECT mod_id, server_version, client_version FROM report_mismatches WHERE report_id = 1 ORDER BY position").all();
  assert.deepEqual(rows.map((r) => [r.mod_id, r.server_version, r.client_version]), [["Diplomacy", "v1.2.13", "v1.2.12"], ["TAOM", "v3.0", null], ["Extra", null, null]]);

  const s = await summary(e);
  assert.equal(s.totals.joinRefused, 2);
  assert.equal(s.totals.gameCrash, 1);
  assert.equal(s.totals.reports, 3);
  assert.equal(s.totals.rate, 0, "game crashes and refused joins are not server crashes");
  assert.deepEqual(s.mismatches[0], { id: "Diplomacy", server: "v1.2.13", client: "v1.2.12", reports: 2 });
  assert.equal(s.mismatches.length, 3);
});

test("mismatches come only with a refused join, and only as ids and versions", () => {
  const problems = (over) => validateReport(refused(over)).problems;
  assert.equal(validateReport(refused()).problems, undefined);
  assert.ok(problems({ mismatches: [] }), "a refused join names at least one mod");
  assert.ok(problems({ mismatches: undefined }));
  assert.ok(problems({ mismatches: Array.from({ length: 51 }, (_, i) => ({ id: `M${i}`, server: "1", client: "2" })) }));
  assert.ok(problems({ mismatches: [{ id: "Diplomacy", server: "1", client: "2", player: "Andy" }] }), "unknown field");
  assert.ok(problems({ mismatches: [{ id: "C:\\Users\\andy", server: "1", client: "2" }] }));
  assert.ok(problems({ mismatches: [{ id: "Diplomacy", server: "1", client: "203.0.113.9:5555" }] }), "an address is not a version");
  assert.ok(problems({ mismatches: [{ id: "Diplomacy", server: "it's 1", client: null }] }));
  assert.ok(validateReport(report({ mismatches: [{ id: "Diplomacy", server: "1", client: "2" }] })).problems, "not with a crash");
  assert.equal(validateReport(report({ kind: "game-crash" })).problems, undefined);
  assert.ok(validateReport(report({ kind: "game-crash", peakPlayers: 2 })).problems);
});

const publicStats = async (e) => worker.fetch(new Request("https://w.example/reports/public"), e);
const setOf = (...extra) => [{ id: "Native", version: "v1.3.4" }, { id: "Bannerlord.Harmony", version: "v2.3.3" }, ...extra];

test("the public counts say in how many mod sets a mod crashed this week, with its error seen most", async () => {
  const e = env();
  const diplomacy = { id: "Diplomacy", version: "v1.2.13" };
  const ip = (i) => `10.0.0.${i}`;
  // Diplomacy crashes in three different mod sets, twice in one of them; one of them is also a failed start.
  await post(e, report({ mods: setOf(diplomacy) }), ip(1));
  await post(e, report({ mods: setOf(diplomacy) }), ip(2));
  await post(e, report({ mods: setOf(diplomacy, { id: "TAOM", version: "v3.0" }) }), ip(3));
  await post(e, report({ kind: "failed-start", signature: { type: "System.TypeLoadException", frames: ["Other.Start()"] }, mods: setOf(diplomacy, { id: "Retinues", version: "v2.0" }) }), ip(4));
  // Not crashes: a desync, a player's game crash, a refused join.
  await post(e, report({ kind: "desync", reason: "1 exception while serving", exitCode: 0, mods: setOf({ id: "Calm", version: "v1" }) }), ip(5));
  await post(e, report({ kind: "game-crash", mods: setOf({ id: "Calm", version: "v1" }) }), ip(6));
  await post(e, clean({ mods: setOf(diplomacy) }), ip(7));
  await post(e, clean({ mods: setOf(diplomacy) }), ip(8));

  const response = await publicStats(e);
  assert.equal(response.status, 200);
  assert.match(response.headers.get("Cache-Control"), /public, max-age=\d+/);
  const s = await response.json();
  assert.equal(s.days, 7);
  assert.deepEqual(s.totals, { crashes: 4, clean: 2, rate: 2 });
  const d = s.mods.find((m) => m.id === "Diplomacy");
  assert.deepEqual(d, { id: "Diplomacy", version: "v1.2.13", modSets: 3, crashes: 4, clean: 2, rate: 2,
    top: { type: "System.NullReferenceException", frame: "Diplomacy.Behaviors.WarBehavior.Tick()" } });
  assert.deepEqual(s.mods.slice(0, 2).map((m) => m.id).sort(), ["Bannerlord.Harmony", "Diplomacy"], "the most mod sets first");
  assert.ok(!s.mods.some((m) => m.id === "Native"), "not the game's own modules");
  assert.ok(!s.mods.some((m) => m.id === "Calm"), "desyncs, game crashes and refused joins are not crashes here");
  assert.equal(s.modSets.length, 3);
  assert.deepEqual(Object.keys(s.modSets[0]).sort(), ["clean", "crashes", "modSet", "rate"]);
  assert.deepEqual(s.modSets[0], { ...s.modSets[0], crashes: 2, clean: 2, rate: 1 });
  assert.match(s.modSets[0].modSet, /^[0-9a-f]{16}$/);
  assert.ok(!JSON.stringify(s).includes("10.0.0."), "nothing about who sent them");
});

test("the public counts leave out reports older than a week, and are GET only", async () => {
  const e = env();
  await post(e, report({ mods: setOf({ id: "Old", version: "v1" }) }));
  e.REPORTS.raw.exec("UPDATE reports SET received = '2000-01-01'");
  const s = await (await publicStats(e)).json();
  assert.deepEqual(s.mods, []);
  assert.deepEqual(s.totals, { crashes: 0, clean: 0, rate: null });
  assert.equal((await worker.fetch(new Request("https://w.example/reports/public", { method: "POST" }), e)).status, 405);
});

test("the public counts are served from the edge cache when there is one", async () => {
  const e = env();
  const stored = new Map();
  globalThis.caches = { default: { match: async (r) => stored.get(r.url)?.clone() ?? null, put: async (r, res) => { stored.set(r.url, res); } } };
  try {
    await post(e, report({ mods: setOf({ id: "First", version: "v1" }) }), "10.1.0.1");
    assert.ok((await (await publicStats(e)).json()).mods.some((m) => m.id === "First"));
    await post(e, report({ mods: setOf({ id: "Second", version: "v1" }) }), "10.1.0.2");
    assert.ok(!(await (await publicStats(e)).json()).mods.some((m) => m.id === "Second"), "the cached copy, until it expires");
  } finally { delete globalThis.caches; }
});

// A real ZIP: stored and deflated entries, with a central directory, as the app's bundles are.
async function realZip(files) {
  const { deflateRawSync } = await import("node:zlib");
  const enc = new TextEncoder();
  const locals = [], centrals = [];
  let offset = 0;
  for (const [i, [name, text]] of Object.entries(files).entries()) {
    const data = enc.encode(text), nameBytes = enc.encode(name), method = i % 2 ? 8 : 0;
    const body = method ? new Uint8Array(deflateRawSync(data)) : data;
    const local = new Uint8Array(30 + nameBytes.length + body.length), lv = new DataView(local.buffer);
    lv.setUint32(0, 0x04034b50, true); lv.setUint16(8, method, true); lv.setUint32(18, body.length, true); lv.setUint32(22, data.length, true);
    lv.setUint16(26, nameBytes.length, true); local.set(nameBytes, 30); local.set(body, 30 + nameBytes.length);
    const central = new Uint8Array(46 + nameBytes.length), cv = new DataView(central.buffer);
    cv.setUint32(0, 0x02014b50, true); cv.setUint16(10, method, true); cv.setUint32(20, body.length, true); cv.setUint32(24, data.length, true);
    cv.setUint16(28, nameBytes.length, true); cv.setUint32(42, offset, true); central.set(nameBytes, 46);
    locals.push(local); centrals.push(central); offset += local.length;
  }
  const cdSize = centrals.reduce((a, c) => a + c.length, 0);
  const end = new Uint8Array(22), ev = new DataView(end.buffer);
  ev.setUint32(0, 0x06054b50, true); ev.setUint16(8, centrals.length, true); ev.setUint16(10, centrals.length, true);
  ev.setUint32(12, cdSize, true); ev.setUint32(16, offset, true);
  return new Uint8Array(Buffer.concat([...locals, ...centrals, end]));
}

test("a ZIP sent on its own gets a summary read from it, deleted with it; one that cannot be read still uploads", async () => {
  const e = env();
  const body = await realZip({
    "environment.json": JSON.stringify({ Mode: "Host", ModderLordsVersion: "1.20.0", BannerlordVersion: "v1.5.7", CoopVersion: "v0.1.10" }),
    "modules.json": JSON.stringify({ EffectiveLoadOrder: ["Native", "Sandbox", "Diplomacy"] }),
    "triage.txt": "No .NET exceptions found in 11 log file(s).\nmore",
    "description.txt": "Party names show the wrong text\nafter loading a save.\n",
    "server-session.txt": "hosted: 3fa9c2e1b07d\njoined: 3fa9c2e1b07d\n",
    "launch-changes.txt": "The server last worked (a player reached the map) 2026-12-25 16:50 UTC. Changed since then:\n- BellumCivile went from Server + Client to Client only.\n",
    "configuration/server.json": JSON.stringify({ Found: true, CoopVersion: "v0.1.8" }),
    "decisions.json": JSON.stringify({ Latest: [
      { Key: "host.newWorld.warSails", Outcome: "hidden", Reason: "This Coop server's package has no War Sails." },
      { Key: "server.launch", Outcome: "allowed", Reason: "Ready to start." },
    ], Changes: [] }),
    "logs/ModderLords launch logs/launch-1.log": "10:00:00.000 Milestone  [ModderLords] Engine exited with 0: fine",
    "logs/ModderLords launch logs/launch-2.log": "14:08:46.159 Warning    [ModderLords] 6 warning(s) were raised before this launch; x\n14:08:46.159 Milestone  [ModderLords] Engine exited with -532462766: .NET unhandled exception (0xE0434352).",
  });
  const { id } = await (await upload(e, "/reports/bundles", body)).json();
  const row = e.REPORTS.raw.prepare("SELECT summary FROM bundle_summaries WHERE id = ?").get(id);
  assert.deepEqual(JSON.parse(row.summary), { description: "Party names show the wrong text after loading a save.", hostedLobby: "3fa9c2e1b07d", joinedLobby: "3fa9c2e1b07d", mode: "Host", modderLords: "1.20.0", game: "v1.5.7", coop: "v0.1.10",
    serverCoop: "v0.1.8", decisions: ["host.newWorld.warSails: hidden. This Coop server's package has no War Sails."],
    since: ["The server last worked (a player reached the map) 2026-12-25 16:50 UTC. Changed since then:", "- BellumCivile went from Server + Client to Client only."], mods: 3,
    triage: "No .NET exceptions found in 11 log file(s).", launches: 2, lastLaunch: "Engine exited with -532462766: .NET unhandled exception (0xE0434352).", warnings: 6 });

  const plain = await upload(e, "/reports/bundles", zip(), { ip: "5.6.7.8" });
  assert.equal(plain.status, 201);
  assert.equal(e.REPORTS.raw.prepare("SELECT COUNT(*) AS n FROM bundle_summaries").get().n, 1);

  e.REPORTS.raw.prepare("UPDATE report_bundles SET uploaded = '2000-01-01'").run();
  await admin(e, "/reports/bundles");
  assert.equal(e.REPORTS.raw.prepare("SELECT COUNT(*) AS n FROM bundle_summaries").get().n, 0);
});

// ---- Live Servers ----------------------------------------------------------------------------------------

const LIVE_KEY = "a-live-server-key-that-is-long-enough";
const liveEnv = (seen) => ({ ...env(seen), LIVE_SERVER_KEY: LIVE_KEY });
const live = { server: "lab-rat-1", revision: 3 };
const liveSend = (e, path, body, key = LIVE_KEY, ip = "9.9.9.9") => worker.fetch(new Request(`https://w.example${path}`, {
  method: "POST", body: JSON.stringify(body),
  headers: { "Content-Type": "application/json", "CF-Connecting-IP": ip, ...(key ? { "X-Live-Server-Key": key } : {}) },
}), e);

test("a report that says it is from a Live Server needs the key, and the key must be set", async () => {
  const e = liveEnv();
  assert.equal((await liveSend(e, "/reports", report({ live }), null)).status, 403);
  assert.equal((await liveSend(e, "/reports", report({ live }), "wrong")).status, 403);
  assert.equal((await liveSend(env(), "/reports", report({ live }))).status, 403, "no secret on the worker");
  assert.equal((await liveSend({ ...env(), LIVE_SERVER_KEY: "short" }, "/reports", report({ live }), "short")).status, 403);
  assert.equal(e.REPORTS.raw.prepare("SELECT COUNT(*) AS n FROM reports").get().n, 0);
  const ok = await liveSend(e, "/reports", report({ live }));
  assert.equal(ok.status, 201);
  assert.ok((await ok.json()).id, "it can take logs");
  assert.deepEqual({ ...e.REPORTS.raw.prepare("SELECT server, revision FROM live_reports").get() }, live);
  for (const bad of [{ server: "Lab Rat" }, { revision: 0 }, { revision: "3" }, { player: "x" }])
    assert.equal((await liveSend(e, "/reports", report({ live: { ...live, ...bad } }))).status, 422);
});

test("a Live Server's reports and clean sessions are in none of the counts about hosts' servers", async () => {
  const e = liveEnv();
  await post(e, report());
  const before = [await summary(e, "?all=1"), await (await worker.fetch(new Request("https://w.example/reports/public"), e)).json()];
  const clean = { kind: "clean", reason: null, signature: null, exitCode: 0, sessionSeconds: 3600, peakPlayers: 4 };
  await liveSend(e, "/reports", report({ live }));
  await liveSend(e, "/reports", report({ live, kind: "failed-start" }));
  await liveSend(e, "/reports", report({ live, kind: "join-refused", signature: null, mismatches: [{ id: "Diplomacy", server: "v1", client: null }] }));
  await liveSend(e, "/reports", report({ live, ...clean }));
  await liveSend(e, "/reports", report({ live, ...clean, peakPlayers: 7 }));
  const after = [await summary(e, "?all=1"), await (await worker.fetch(new Request("https://w.example/reports/public"), e)).json()];
  assert.deepEqual(after, before);
  assert.deepEqual({ ...e.REPORTS.raw.prepare("SELECT server, revision, sessions, seconds, peak_players FROM live_sessions").get() },
    { ...live, sessions: 2, seconds: 7200, peak_players: 7 });
});

test("a Live Server has limits of its own, apart from other senders at its address", async () => {
  const e = liveEnv();
  for (let i = 0; i < 10; i++) assert.equal((await post(e, report(), "9.9.9.9")).status, 201);
  assert.equal((await post(e, report(), "9.9.9.9")).status, 429);
  assert.equal((await liveSend(e, "/reports", report({ live }))).status, 201);
});

test("a Live Server's status needs the key to send, shows anyone counts only, and goes unknown when it falls silent", async () => {
  const e = liveEnv();
  const status = { ...live, state: "up", players: 3 };
  const shown = async () => (await (await worker.fetch(new Request("https://w.example/reports/live"), e)).json()).servers;
  assert.deepEqual(await shown(), []);
  assert.equal((await liveSend(e, "/reports/live", status, null)).status, 403);
  assert.equal((await liveSend(e, "/reports/live", { ...status, state: "on fire" })).status, 422);
  assert.equal((await liveSend(e, "/reports/live", { ...status, names: ["x"] })).status, 422);
  assert.equal((await liveSend(e, "/reports/live", status)).status, 200);
  const [one] = await shown();
  assert.deepEqual([one.server, one.revision, one.state, one.players], ["lab-rat-1", 3, "up", 3]);
  await liveSend(e, "/reports/live", { ...live, state: "stopped" });
  assert.equal((await shown())[0].players, null);
  e.REPORTS.raw.prepare("UPDATE live_status SET state = 'up', updated = '2026-01-01T00:00:00Z'").run();
  assert.equal((await shown())[0].state, "unknown");
});

test("the maintainer is told once when a Live Server goes down", async () => {
  const said = [];
  const realFetch = globalThis.fetch;
  globalThis.fetch = async (_, init) => { said.push(JSON.parse(init.body).content); return new Response("", { status: 204 }); };
  try {
    const e = { ...liveEnv(), DISCORD_WEBHOOK_URL: "https://discord.com/api/webhooks/123/abc-DEF_1" };
    for (const state of ["up", "restarting", "down", "down", "up", "down"]) await liveSend(e, "/reports/live", { ...live, state });
    assert.equal(said.length, 2);
    assert.match(said[0], /lab-rat-1.*revision 3.*down/);
  } finally {
    globalThis.fetch = realFetch;
  }
});
