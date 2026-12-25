import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import worker from "../src/index.js";
import { parseModLink, cleanName } from "../src/suggestions.js";

// A D1 database over Node's own SQLite, with schema.sql applied, so the worker's SQL runs for real.
function d1() {
  const db = new DatabaseSync(":memory:");
  db.exec(readFileSync(new URL("../schema.sql", import.meta.url), "utf8"));
  return {
    prepare(sql) {
      let params = [];
      const stmt = {
        bind: (...p) => { params = p; return stmt; },
        first: async () => db.prepare(sql).get(...params) ?? null,
        all: async () => ({ results: db.prepare(sql).all(...params) }),
        run: async () => db.prepare(sql).run(...params),
      };
      return stmt;
    },
  };
}
const kv = () => { const m = new Map(); return { get: async (k) => m.get(k) ?? null, put: async (k, v) => { m.set(k, v); } }; };
const env = () => ({ IP_SALT: "s", LIMITS: kv(), SUGGESTIONS: d1(), ADMIN_TOKEN: "admin" });

const NEXUS = "https://www.nexusmods.com/mountandblade2bannerlord/mods/1234?tab=files";
const STEAM = "https://steamcommunity.com/sharedfiles/filedetails/?id=2859188632&searchtext=";
const call = (e, method, path, body, ip = "1.2.3.4", headers = {}) => worker.fetch(new Request(`https://w.example${path}`, {
  method, body: body === undefined ? undefined : JSON.stringify(body),
  headers: { "Content-Type": "application/json", "CF-Connecting-IP": ip, ...headers },
}), e);
const list = async (e, ip) => (await (await call(e, "GET", "/suggestions", undefined, ip)).json()).suggestions;

test("Nexus and Steam links are recognised in their usual forms, and nothing else is", () => {
  assert.deepEqual(parseModLink(NEXUS), { site: "nexus", key: "nexus:1234", url: "https://www.nexusmods.com/mountandblade2bannerlord/mods/1234" });
  assert.equal(parseModLink("nexusmods.com/mountandblade2bannerlord/mods/1234"), null, "needs a scheme");
  assert.equal(parseModLink("https://nexusmods.com/games/mountandblade2bannerlord/mods/1234/").key, "nexus:1234");
  assert.equal(parseModLink("https://www.nexusmods.com/skyrimspecialedition/mods/1234"), null, "another game");
  assert.deepEqual(parseModLink(STEAM), { site: "steam", key: "steam:2859188632", url: "https://steamcommunity.com/sharedfiles/filedetails/?id=2859188632" });
  assert.equal(parseModLink("https://steamcommunity.com/workshop/filedetails/?id=2859188632").key, "steam:2859188632");
  assert.equal(parseModLink("https://steamcommunity.com/id/someone"), null);
  assert.equal(parseModLink("https://steamcommunity.evil.example/sharedfiles/filedetails/?id=1"), null);
  assert.equal(parseModLink("javascript:alert(1)"), null);
});

test("names are tidied, and empty, long or link-like names are refused", () => {
  assert.equal(cleanName("  Diplomacy \n Fixes "), "Diplomacy Fixes");
  assert.equal(cleanName("x"), null);
  assert.equal(cleanName("a".repeat(81)), null);
  assert.equal(cleanName("see https://example.com"), null);
  assert.equal(cleanName(42), null);
});

test("a suggestion counts as its sender's vote; suggesting it again from elsewhere adds a vote, not a row", async () => {
  const e = env();
  const first = await call(e, "POST", "/suggestions", { name: "Diplomacy", url: NEXUS });
  assert.equal(first.status, 201);
  const made = (await first.json()).suggestion;
  assert.deepEqual(made, { id: made.id, name: "Diplomacy", url: "https://www.nexusmods.com/mountandblade2bannerlord/mods/1234", site: "nexus", votes: 1, voted: true });

  const again = await call(e, "POST", "/suggestions", { name: "Diplomacy (dupe)", url: "https://nexusmods.com/mountandblade2bannerlord/mods/1234" }, "5.6.7.8");
  assert.equal(again.status, 200);
  assert.equal((await again.json()).existed, true);

  const rows = await list(e, "9.9.9.9");
  assert.equal(rows.length, 1);
  assert.equal(rows[0].name, "Diplomacy", "the first name stays");
  assert.equal(rows[0].votes, 2);
  assert.equal(rows[0].voted, false, "voted is for the caller");
  assert.equal((await list(e, "5.6.7.8"))[0].voted, true);
});

test("one vote per sender, it can be taken back, and the list is most votes first", async () => {
  const e = env();
  const a = (await (await call(e, "POST", "/suggestions", { name: "Mod A", url: NEXUS })).json()).suggestion;
  const b = (await (await call(e, "POST", "/suggestions", { name: "Mod B", url: STEAM })).json()).suggestion;
  for (const ip of ["2.2.2.2", "3.3.3.3"]) assert.equal((await call(e, "POST", `/suggestions/${b.id}/vote`, undefined, ip)).status, 200);
  const twice = await call(e, "POST", `/suggestions/${b.id}/vote`, undefined, "3.3.3.3");
  assert.equal((await twice.json()).suggestion.votes, 3, "a second vote from the same sender changes nothing");

  assert.deepEqual((await list(e)).map((s) => [s.name, s.votes]), [["Mod B", 3], ["Mod A", 1]]);
  const back = await call(e, "DELETE", `/suggestions/${b.id}/vote`, undefined, "3.3.3.3");
  assert.deepEqual([(await back.json()).suggestion.votes, a.votes], [2, 1]);
  assert.equal((await call(e, "POST", "/suggestions/999/vote")).status, 404);
});

test("bad suggestions are refused with reasons", async () => {
  const e = env();
  const res = await call(e, "POST", "/suggestions", { name: "", url: "https://example.com/mod" });
  assert.equal(res.status, 422);
  assert.equal((await res.json()).problems.length, 2);
  assert.equal((await call(e, "POST", "/suggestions", "nope")).status, 422);
  assert.equal((await worker.fetch(new Request("https://w.example/suggestions", { method: "POST", body: "{", headers: { "Content-Type": "application/json" } }), e)).status, 400);
  assert.equal((await call(e, "PUT", "/suggestions", {})).status, 405);
  assert.deepEqual(await list(e), []);
});

test("only the maintainer can hide a suggestion; a hidden one is gone and can't be suggested again", async () => {
  const e = env();
  const s = (await (await call(e, "POST", "/suggestions", { name: "Spam", url: STEAM })).json()).suggestion;
  assert.equal((await call(e, "POST", `/suggestions/${s.id}/hide`)).status, 403);
  assert.equal((await call(e, "POST", `/suggestions/${s.id}/hide`, undefined, "1.2.3.4", { Authorization: "Bearer wrong" })).status, 403);
  assert.equal((await call(e, "POST", `/suggestions/${s.id}/hide`, undefined, "1.2.3.4", { Authorization: "Bearer admin" })).status, 200);
  assert.deepEqual(await list(e), []);
  assert.equal((await call(e, "POST", "/suggestions", { name: "Spam again", url: STEAM }, "7.7.7.7")).status, 422);
  assert.equal((await call(e, "POST", `/suggestions/${s.id}/vote`, undefined, "7.7.7.7")).status, 404);
});

test("the sixth suggestion in an hour from one sender is refused; others are not affected", async () => {
  const e = env();
  for (let i = 1; i <= 5; i++)
    assert.equal((await call(e, "POST", "/suggestions", { name: `Mod ${i}`, url: `https://www.nexusmods.com/mountandblade2bannerlord/mods/${i}` })).status, 201);
  assert.equal((await call(e, "POST", "/suggestions", { name: "Mod 6", url: "https://www.nexusmods.com/mountandblade2bannerlord/mods/6" })).status, 429);
  assert.equal((await call(e, "POST", "/suggestions", { name: "Mod 6", url: "https://www.nexusmods.com/mountandblade2bannerlord/mods/6" }, "8.8.8.8")).status, 201);
});

test("without the database the endpoints say so instead of failing", async () => {
  const e = env();
  delete e.SUGGESTIONS;
  assert.equal((await call(e, "GET", "/suggestions")).status, 503);
});

test("the sender's IP is never stored", async () => {
  const e = env();
  const seen = [];
  const db = e.SUGGESTIONS;
  e.SUGGESTIONS = { prepare: (sql) => { const s = db.prepare(sql); const bind = s.bind; s.bind = (...p) => { seen.push(...p); return bind(...p); }; return s; } };
  await call(e, "POST", "/suggestions", { name: "Mod", url: NEXUS }, "203.0.113.9");
  assert.ok(seen.length > 0);
  assert.ok(!seen.some((p) => String(p).includes("203.0.113.9")));
});

test("a first suggestion is flagged in Discord, a vote for it is not, and a Discord failure loses nothing", async () => {
  const real = globalThis.fetch;
  const sent = [];
  try {
    globalThis.fetch = async (url, init) => { sent.push({ url: String(url), body: JSON.parse(init.body) }); return new Response(null, { status: 204 }); };
    const hook = "https://discord.com/api/webhooks/123/abc-DEF_1";
    const e = { ...env(), DISCORD_WEBHOOK_URL: hook };
    assert.equal((await call(e, "POST", "/suggestions", { name: "Diplomacy @here", url: NEXUS })).status, 201);
    assert.equal(sent.length, 1);
    assert.equal(sent[0].url, hook);
    assert.deepEqual(sent[0].body.allowed_mentions, { parse: [] });
    assert.equal(sent[0].body.content, "App: someone suggested **Diplomacy \\@here** for Coop <https://www.nexusmods.com/mountandblade2bannerlord/mods/1234>");

    assert.equal((await call(e, "POST", "/suggestions", { name: "Diplomacy", url: NEXUS }, "5.6.7.8")).status, 200);
    assert.equal(sent.length, 1, "a second player suggesting the same mod only votes");

    const plainEnv = env();
    assert.equal((await call(plainEnv, "POST", "/suggestions", { name: "Quiet", url: STEAM })).status, 201);
    assert.equal(sent.length, 1, "nothing is sent without the secret");

    globalThis.fetch = async () => { throw new Error("Discord is down"); };
    assert.equal((await call(e, "POST", "/suggestions", { name: "Stored anyway", url: STEAM })).status, 201);
    assert.equal((await list(e)).length, 2);
  } finally {
    globalThis.fetch = real;
  }
});
