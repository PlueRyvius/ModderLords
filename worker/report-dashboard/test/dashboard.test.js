import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import worker from "../src/index.js";
import { load, filterFrom, pivot } from "../src/data.js";
import { sessionCookie, signedIn, same } from "../src/auth.js";
import { esc } from "../src/page.js";

// A D1 database over Node's own SQLite with the intake's own schema, so the dashboard's SQL runs against the tables
// the intake really writes. Every statement is recorded, to prove the dashboard only reads.
function d1(sqls = []) {
  const db = new DatabaseSync(":memory:");
  db.exec(readFileSync(new URL("../../compat-intake/reports-schema.sql", import.meta.url), "utf8"));
  const prepare = (sql) => {
    sqls.push(sql);
    let params = [];
    const stmt = {
      bind: (...p) => { params = p; return stmt; },
      first: async () => db.prepare(sql).get(...params) ?? null,
      all: async () => ({ results: db.prepare(sql).all(...params) }),
    };
    return stmt;
  };
  return { prepare, raw: db };
}

// Noon today, UTC: the page itself reads the real clock, so the fixture rows must sit in its window.
const NOW = Date.parse(new Date().toISOString().slice(0, 10) + "T12:00:00Z");
const day = (ago) => new Date(NOW - ago * 86400 * 1000).toISOString().slice(0, 10);

let nextId = 1;
function add(db, { ago = 0, kind = "crash", sig = "aaaaaaaaaaaaaaaa", type = "System.NullReferenceException", mods, ml = "1.13.0", coop = "0.1.8", game = "1.3.4", set }) {
  const id = nextId++;
  const list = mods ?? [["Native", "v1.3.4"], ["Bannerlord.Harmony", "v2.3.3"], ["Diplomacy", "v1.2.13"]];
  db.raw.prepare(`INSERT INTO reports (id, received, kind, reason, sig_type, sig_frames, sig_hash, exit_code, session_seconds,
    modderlords, coop, game, mod_set, mod_count) VALUES (?, ?, ?, NULL, ?, ?, ?, 0, 60, ?, ?, ?, ?, ?)`)
    .run(id, day(ago), kind, sig ? type : null, sig ? JSON.stringify(["Diplomacy.War.Tick()"]) : null,
      sig, ml, coop, game, set ?? list.map((m) => m.join("@")).join("|").slice(0, 16), list.length);
  list.forEach(([mod, v], i) => db.raw.prepare("INSERT INTO report_mods VALUES (?, ?, ?, ?)").run(id, i, mod, v));
  return id;
}

/** Clean sessions as the intake counts them: per day, mod set and versions, with the set's mods written once. */
function addClean(db, { ago = 0, sessions = 1, mods, set, ml = "1.14.0", coop = "0.1.8", game = "1.3.4" }) {
  const list = mods ?? [["Native", "v1.3.4"], ["Bannerlord.Harmony", "v2.3.3"], ["Diplomacy", "v1.2.13"]];
  const key = set ?? list.map((m) => m.join("@")).join("|").slice(0, 16);
  db.raw.prepare("INSERT OR IGNORE INTO mod_sets VALUES (?, ?)").run(key, list.length);
  list.forEach(([mod, v], i) => db.raw.prepare("INSERT OR IGNORE INTO mod_set_mods VALUES (?, ?, ?, ?)").run(key, i, mod, v));
  db.raw.prepare(`INSERT INTO clean_sessions VALUES (?, ?, ?, ?, ?, ?, 0, NULL)
    ON CONFLICT DO UPDATE SET sessions = sessions + excluded.sessions`).run(day(ago), key, ml, coop, game, sessions);
}

const TOKEN = "a-test-token-that-is-long-enough";
const env = (db, extra = {}) => ({ DASHBOARD_TOKEN: TOKEN, REPORTS: db, ...extra });
const get = async (e, path, headers = {}) => worker.fetch(new Request(`https://dash.example${path}`, { headers }), e);
const cookie = async () => (await sessionCookie(TOKEN)).split(";")[0];

test("the summary counts kinds, days, mods, signatures and versions, and leaves the game's own modules out", async () => {
  const db = d1();
  add(db, { ago: 0 });
  add(db, { ago: 0, kind: "desync" });
  add(db, { ago: 3, kind: "failed-start", sig: "bbbbbbbbbbbbbbbb", type: "System.IO.FileNotFoundException", mods: [["Native", "v1.3.4"], ["TAOM", "v3.0"]], ml: "1.12.0" });
  add(db, { ago: 40 }); // outside the 30 days

  const d = await load(db, { days: 30, mod: null, sig: null }, NOW);
  assert.deepEqual(d.totals.kinds, { crash: 1, desync: 1, "failed-start": 1 });
  assert.equal(d.hasClean, false);
  assert.deepEqual(d.kinds, ["crash", "failed-start", "desync"]);
  assert.equal(d.daily.length, 30);
  assert.equal(d.daily.at(-1).key, day(0));
  assert.equal(d.daily.at(-1).events, 2);
  assert.equal(d.daily.at(-4).kinds["failed-start"], 1);
  assert.ok(!d.mods.some((m) => m.id === "Native"));
  assert.deepEqual(d.mods.map((m) => m.id), ["Bannerlord.Harmony", "Diplomacy", "TAOM"]);
  assert.equal(d.signatures[0].sig, "aaaaaaaaaaaaaaaa");
  assert.equal(d.signatures[0].events, 2);
  assert.deepEqual(d.signatures[0].frames, ["Diplomacy.War.Tick()"]);
  assert.deepEqual(d.signatures[0].mods.map((m) => m.id), ["Bannerlord.Harmony", "Diplomacy"]);
  assert.deepEqual(d.versions.modderLords.map((v) => v.version), ["1.13.0", "1.12.0"]);
  assert.deepEqual(d.modSets[0].list.map((m) => m.id), ["Native", "Bannerlord.Harmony", "Diplomacy"], "load order");
  assert.equal(d.modVersions.find((m) => m.id === "Diplomacy").trend.reduce((a, b) => a + b), 2);
});

test("crash rates come from clean_sessions: crashes and failed starts per clean session, as /reports/public counts", async () => {
  const db = d1();
  add(db, {});
  add(db, { kind: "failed-start" });
  add(db, { kind: "desync" });
  addClean(db, { sessions: 3 });
  addClean(db, { ago: 1, sessions: 1 });
  addClean(db, { sessions: 4, mods: [["Native", "v1.3.4"], ["Diplomacy", "v1.2.14"]], ml: "1.13.0", coop: "" });
  addClean(db, { ago: 20, sessions: 50 }); // outside 7 days
  const d = await load(db, { days: 7, mod: null, sig: null }, NOW);
  assert.equal(d.hasClean, true);
  assert.equal(d.totals.clean, 8);
  assert.equal(d.totals.rate, 2 / 8);
  assert.equal(d.daily.at(-1).clean, 7);
  assert.equal(d.daily.at(-2).clean, 1);
  assert.equal(d.modVersions.find((m) => m.version === "v1.2.13").rate, 2 / 4);
  const only = d.modVersions.find((m) => m.version === "v1.2.14");
  assert.deepEqual([only.events, only.clean, only.rate], [0, 4, 0], "a version with clean sessions only is listed, at 0%");
  assert.equal(d.mods.find((m) => m.id === "Diplomacy").clean, 8);
  assert.equal(d.modSets[0].clean, 4);
  assert.equal(d.versions.modderLords.find((v) => v.version === "1.13.0").clean, 4);
  assert.equal(d.versions.coop.find((v) => v.version === null).clean, 4, "'' and NULL are both unknown");

  const narrowed = await load(db, { days: 7, mod: "Bannerlord.Harmony", sig: null }, NOW);
  assert.equal(narrowed.totals.clean, 4, "only the sets that have the mod");
  const sig = await load(db, { days: 7, mod: null, sig: "aaaaaaaaaaaaaaaa" }, NOW);
  assert.equal(sig.hasClean, false, "a signature has no clean sessions");
  const text = await (await get(env(db), "/?days=7", { Cookie: await cookie() })).text();
  assert.match(text, /Clean sessions<\/span><b>8<\/b>/);
  assert.match(text, /Crash rate<\/span><b>25%<\/b>/);
});

test("refused joins list the mods that differed", async () => {
  const db = d1();
  const id = add(db, { kind: "join-refused", sig: null });
  db.raw.prepare("INSERT INTO report_mismatches VALUES (?, 0, 'Diplomacy', 'v1.2.13', 'v1.2.12'), (?, 1, 'TAOM', NULL, 'v3.0')").run(id, id);
  const d = await load(db, { days: 7, mod: null, sig: null }, NOW);
  assert.deepEqual(d.mismatches.map((x) => [x.id, x.server, x.client, x.n]), [["Diplomacy", "v1.2.13", "v1.2.12", 1], ["TAOM", null, "v3.0", 1]]);
  const page = await get(env(db), "/", { Cookie: await cookie() });
  const text = await page.text();
  assert.match(text, /Refused joins: mods that differed/);
  assert.match(text, /not running/);
});

test("a new kind shows up without a change, and filters narrow every number", async () => {
  const db = d1();
  add(db, {});
  add(db, { kind: "some-future-kind", sig: "cccccccccccccccc", mods: [["Native", "v1"], ["TAOM", "v3.0"]] });
  add(db, { kind: "game-crash", sig: "dddddddddddddddd" });
  const all = await load(db, filterFrom(new URL("https://x/?days=7")), NOW);
  assert.deepEqual(all.kinds, ["crash", "game-crash", "some-future-kind"]);
  const taom = await load(db, filterFrom(new URL("https://x/?days=7&mod=TAOM")), NOW);
  assert.deepEqual(taom.totals.kinds, { "some-future-kind": 1 });
  const sig = await load(db, filterFrom(new URL("https://x/?sig=aaaaaaaaaaaaaaaa")), NOW);
  assert.deepEqual(sig.totals.kinds, { crash: 1 });
});

test("the filter takes only known windows and well-formed signatures", () => {
  assert.deepEqual(filterFrom(new URL("https://x/?days=9999&sig=nope")), { days: 30, mod: null, sig: null });
  assert.equal(filterFrom(new URL("https://x/?days=90")).days, 90);
});

test("the dashboard only reads", async () => {
  const sqls = [];
  const db = d1(sqls);
  add(db, {});
  await load(db, { days: 365, mod: "Diplomacy", sig: "aaaaaaaaaaaaaaaa" }, NOW);
  assert.ok(sqls.length > 5);
  for (const sql of sqls) assert.match(sql.trim(), /^SELECT\b/i, sql);
});

test("without a session cookie the page asks for the token, and a wrong token gets nothing", async () => {
  const db = d1();
  add(db, { mods: [["Native", "v1"], ["SecretMod", "v1"]] });
  const page = await get(env(db), "/");
  assert.equal(page.status, 200);
  const text = await page.text();
  assert.match(text, /Enter the dashboard token/);
  assert.doesNotMatch(text, /SecretMod/);

  const wrong = await worker.fetch(new Request("https://dash.example/login", { method: "POST", body: new URLSearchParams({ token: "guess" }) }), env(db));
  assert.equal(wrong.status, 401);
  assert.equal(wrong.headers.get("Set-Cookie"), null);

  const right = await worker.fetch(new Request("https://dash.example/login", { method: "POST", body: new URLSearchParams({ token: TOKEN }) }), env(db));
  assert.equal(right.status, 303);
  const set = right.headers.get("Set-Cookie");
  assert.match(set, /HttpOnly; Secure; SameSite=Strict/);
  assert.ok(!set.includes(TOKEN), "the cookie never holds the token");

  const signed = await get(env(db), "/", { Cookie: set.split(";")[0] });
  assert.equal(signed.status, 200);
  assert.match(await signed.text(), /SecretMod/);
  assert.equal((await get(env(db), "/bundles?sig=aaaaaaaaaaaaaaaa")).status, 401);
});

test("cookies expire, and a changed token signs everyone out", async () => {
  const old = (await sessionCookie(TOKEN, NOW - 31 * 86400 * 1000)).split(";")[0];
  const req = (c) => new Request("https://x/", { headers: { Cookie: c } });
  assert.equal(await signedIn(req(old), TOKEN), false);
  const fresh = (await sessionCookie(TOKEN)).split(";")[0];
  assert.equal(await signedIn(req(fresh), TOKEN), true);
  assert.equal(await signedIn(req(fresh), TOKEN + "-changed"), false);
  assert.equal(await signedIn(req(fresh.replace(/.$/, (c) => (c === "0" ? "1" : "0"))), TOKEN), false);
});

test("a short or missing token keeps the dashboard shut", async () => {
  const page = await get({ DASHBOARD_TOKEN: "short", REPORTS: d1() }, "/");
  assert.equal(page.status, 503);
  assert.equal(same("abc", "abd"), false);
  assert.equal(same("abc", "abc"), true);
});

test("the page escapes what reports hold and allows no script", async () => {
  const db = d1();
  add(db, { mods: [["Native", "v1"], ["Tom's <b>Mod</b> & Co", "v1"]] });
  const page = await get(env(db), "/", { Cookie: await cookie() });
  const text = await page.text();
  assert.ok(!text.includes("<b>Mod</b>"));
  assert.ok(text.includes(esc("Tom's <b>Mod</b> & Co")));
  assert.doesNotMatch(text, /<script/i);
  assert.match(page.headers.get("Content-Security-Policy"), /default-src 'none'/);
  assert.equal(page.headers.get("Cache-Control"), "no-store");
});

test("bundles go through the worker with the admin token, which the browser never sees", async () => {
  const db = d1();
  const calls = [];
  const realFetch = globalThis.fetch;
  globalThis.fetch = async (req) => {
    const url = req.url;
    calls.push({ url: String(url), auth: req.headers.get("Authorization") });
    if (String(url).includes("/reports/bundles")) return Response.json({ keptDays: 30, bundles: [{ id: "17", uploaded: "2026-12-01", bytes: 4096,
      report: { kind: "crash", signature: { hash: "aaaaaaaaaaaaaaaa", type: "System.<b>Bad</b>", frames: [] }, versions: { modderLords: "1.14.0" }, mods: 12 } }, { id: "../x" }] });
    return new Response("log", { headers: { "Content-Type": "application/zip" } });
  };
  try {
    const e = env(db, { ADMIN_TOKEN: "admin-secret", INTAKE_URL: "https://intake.example" });
    const list = await get(e, "/bundles?sig=aaaaaaaaaaaaaaaa", { Cookie: await cookie() });
    const text = await list.text();
    assert.match(text, /href="\/bundle\/17"/);
    assert.doesNotMatch(text, /\.\.\/x/, "ids that are not plain are dropped");
    assert.match(text, /2026-12-01 · 4 KB · crash · System\.&lt;b&gt;Bad&lt;\/b&gt; · ModderLords 1\.14\.0 · 12 mods/);
    assert.doesNotMatch(text, /admin-secret/);
    assert.deepEqual(calls[0], { url: "https://intake.example/reports/bundles?sig=aaaaaaaaaaaaaaaa", auth: "Bearer admin-secret" });

    const file = await get(e, "/bundle/17", { Cookie: await cookie() });
    assert.equal(file.headers.get("Content-Disposition"), 'attachment; filename="report-17-bundle.zip"');
    assert.equal(calls[1].url, "https://intake.example/reports/17/bundle");
    assert.equal((await get(e, "/bundle/..%2Fx", { Cookie: await cookie() })).status, 404);
  } finally {
    globalThis.fetch = realFetch;
  }
});

test("pivot counts each kind", () => {
  const [row] = pivot([{ kind: "crash", n: 2 }, { kind: "game-crash", n: 6 }, { kind: "desync", n: 1 }], () => "k");
  assert.equal(row.events, 9);
  assert.deepEqual(row.kinds, { crash: 2, "game-crash": 6, desync: 1 });
});

test("logs sent from Report a problem have their own list, since they have no report or signature", async () => {
  const db = d1();
  const crash = add(db, {});
  db.raw.prepare("INSERT INTO report_bundles VALUES ('with-a-report', ?, ?, 2048, ?)").run(crash, day(0), day(0));
  db.raw.prepare("INSERT INTO report_bundles VALUES ('2e8k-xgvk-ex6y-46te', NULL, ?, 630778, ?)").run(day(1), `${day(1)}T22:27:04Z`);
  db.raw.prepare("INSERT INTO bundle_summaries VALUES ('2e8k-xgvk-ex6y-46te', ?)").run(JSON.stringify({ description: "Party names <i>wrong</i>", mode: "Host", game: "v1.5.7", coop: "v0.1.10", serverCoop: "v0.1.8", mods: 44, warnings: 6, lastLaunch: "Engine exited <b>badly</b>",
    decisions: ["host.newWorld.warSails: hidden. <No> War Sails."],
    since: ["The server last worked 2026-12-25 16:50 UTC. Changed since then:", "- <Bellum> went from Server + Client to Client only."] }));
  db.raw.prepare("INSERT INTO report_bundles VALUES ('never-sent', NULL, ?, NULL, NULL)").run(day(0));
  // A player's send and the host's from the same Steam lobby link to each other; one from another lobby does not.
  db.raw.prepare("INSERT INTO report_bundles VALUES ('host-send', NULL, ?, 100, ?)").run(day(2), day(2));
  db.raw.prepare("INSERT INTO bundle_summaries VALUES ('host-send', ?)").run(JSON.stringify({ mode: "Host", hostedLobby: "aaaaaaaaaaaa", joinedLobby: null }));
  db.raw.prepare("INSERT INTO report_bundles VALUES ('player-send', NULL, ?, 100, ?)").run(day(2), day(2));
  db.raw.prepare("INSERT INTO bundle_summaries VALUES ('player-send', ?)").run(JSON.stringify({ mode: "Player", joinedLobby: "aaaaaaaaaaaa" }));
  db.raw.prepare("INSERT INTO report_bundles VALUES ('other-send', NULL, ?, 100, ?)").run(day(2), day(2));
  db.raw.prepare("INSERT INTO bundle_summaries VALUES ('other-send', ?)").run(JSON.stringify({ mode: "Player", joinedLobby: "bbbbbbbbbbbb" }));
  db.raw.prepare("INSERT INTO report_bundles VALUES ('too-old', NULL, ?, 100, ?)").run(day(40), day(40));
  const d = await load(db, { days: 30, mod: null, sig: null }, NOW);
  assert.deepEqual(d.problems.map((b) => [b.id, b.bytes]), [["2e8k-xgvk-ex6y-46te", 630778], ["other-send", 100], ["player-send", 100], ["host-send", 100]]);
  assert.deepEqual((await load(db, { days: 30, mod: "Diplomacy", sig: null }, NOW)).problems, []);
  const text = await (await get(env(db, { ADMIN_TOKEN: "x" }), "/", { Cookie: await cookie() })).text();
  assert.match(text, /Sent from I have a problem/);
  assert.match(text, /\u201cParty names &lt;i&gt;wrong&lt;\/i&gt;\u201d/, "the player's words, escaped");
  assert.match(text, /href="\/bundle\/2e8k-xgvk-ex6y-46te"/);
  assert.match(text, /616 KB/);
  assert.ok(text.includes(`<td>${day(1)} 22:27 UTC</td>`), "when it was sent, to the minute");
  assert.ok(text.includes(`<td>${day(2)}</td>`), "the day alone for logs sent before times were kept");
  assert.match(text, /Host · game v1\.5\.7 · Coop v0\.1\.10 · server Coop v0\.1\.8 · 44 mods/);
  assert.match(text, /ModderLords chose:<\/b><ul><li>host\.newWorld\.warSails: hidden\. &lt;No&gt; War Sails\.<\/li>/, "the choices, escaped");
  assert.match(text, /<b>The server last worked 2026-12-25 16:50 UTC\. Changed since then:<\/b><br>&bull; &lt;Bellum&gt; went from/, "what changed since it worked, escaped");
  assert.match(text, /Engine exited &lt;b&gt;badly&lt;\/b&gt;/);
  assert.match(text, /6 warnings before it/);
  const row = (id) => new RegExp(`<tr id="send-${id}">[\\s\\S]*?</tr>`).exec(text)?.[0] ?? "";
  assert.match(row("player-send"), /Same server run as<\/b> <a href="#send-host-send"><code>host-send<\/code><\/a> \(host\)/);
  assert.match(row("host-send"), /Same server run as<\/b> <a href="#send-player-send"><code>player-send<\/code><\/a> \(player\)/);
  assert.doesNotMatch(row("other-send"), /Same server run/);
});

test("exit codes are grouped and explained, whether the reason gives them in hex or not", async () => {
  const { codeOf, meaningOf } = await import("../src/exitcodes.js");
  assert.equal(codeOf("exit 0xC0000005", -1073741819), "0xC0000005");
  assert.equal(codeOf("native exception 0xc0000005", 1), "0xC0000005");
  assert.equal(codeOf(null, -532462766), "0xE0434352");
  assert.equal(codeOf("exit 5", 5), "5");
  assert.equal(meaningOf("0xC0000005")[0], "Access violation");
  const db = d1();
  const a = add(db, { kind: "failed-start", sig: null }), b = add(db, { kind: "game-crash", sig: null }), c = add(db, { kind: "desync" });
  db.raw.prepare("UPDATE reports SET reason = 'exit 0xC0000005', exit_code = -1073741819 WHERE id = ?").run(a);
  db.raw.prepare("UPDATE reports SET reason = 'native exception 0xC0000005', exit_code = 1 WHERE id = ?").run(b);
  const d = await load(db, { days: 7, mod: null, sig: null }, NOW);
  assert.deepEqual(d.exitCodes.map((e) => [e.code, e.events]), [["0xC0000005", 2]]);
  const text = await (await get(env(db), "/", { Cookie: await cookie() })).text();
  assert.match(text, /Access violation/);
});

test("with the INTAKE service binding, bundle calls go through it, not through a workers.dev fetch", async () => {
  const seen = [];
  const realFetch = globalThis.fetch;
  globalThis.fetch = async () => { throw new Error("used the public fetch"); };
  try {
    const e = env(d1(), { ADMIN_TOKEN: "admin-secret", INTAKE_URL: "https://intake.example",
      INTAKE: { fetch: async (req) => { seen.push([req.url, req.headers.get("Authorization")]); return new Response("zip", { headers: { "Content-Type": "application/zip" } }); } } });
    const file = await get(e, "/bundle/av8h-kqz8-fqzq-mv7h", { Cookie: await cookie() });
    assert.equal(file.status, 200);
    assert.deepEqual(seen, [["https://intake.example/reports/av8h-kqz8-fqzq-mv7h/bundle", "Bearer admin-secret"]]);
  } finally {
    globalThis.fetch = realFetch;
  }
});

test("Live Servers have a section of their own, by revision, and are in no other count", async () => {
  const db = d1();
  add(db, {});
  const crash = add(db, { sig: null }), desync = add(db, { kind: "desync", sig: "bbbbbbbbbbbbbbbb" }), old = add(db, { kind: "failed-start", sig: null });
  const mark = db.raw.prepare("INSERT INTO live_reports VALUES (?, 'lab-rat-1', ?)");
  mark.run(crash, 2); mark.run(desync, 2); mark.run(old, 1);
  db.raw.prepare("UPDATE reports SET session_seconds = 1800 WHERE id IN (?, ?)").run(crash, desync);
  db.raw.prepare("INSERT INTO live_sessions VALUES (?, 'lab-rat-1', 2, 3, 10800, 6)").run(day(0));
  db.raw.prepare("INSERT INTO live_status VALUES ('lab-rat-1', 2, 'up', 4, ?)").run(new Date().toISOString().slice(0, 19) + "Z");
  db.raw.prepare("INSERT INTO report_bundles VALUES ('av8h-kqz8-fqzq-mv7h', ?, ?, 2048, ?)").run(crash, day(0), day(0));

  const d = await load(db, { days: 7, mod: null, sig: null }, NOW);
  assert.equal(d.totals.events, 1, "only the host's");
  const [s] = d.live;
  assert.deepEqual([s.status.state, s.status.players], ["up", 4]);
  assert.deepEqual(s.revisions.map((r) => [r.revision, r.hours.toFixed(1), r.faults, r.clean, r.perHour]), [[2, "4.0", 2, 3, 0.5], [1, "0.0", 1, 0, null]]);
  const text = await (await get(env(db, { ADMIN_TOKEN: "x" }), "/", { Cookie: await cookie() })).text();
  assert.match(text, /lab-rat-1: up, 4 playing/);
  assert.match(text, /href="\/bundle\/av8h-kqz8-fqzq-mv7h"/, "a crash without a signature still leads to its logs");
});
