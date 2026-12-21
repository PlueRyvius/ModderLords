import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import worker from "../src/index.js";
import { validateList, normalizeCode, KEEP_DAYS } from "../src/lists.js";

// A D1 database over Node's own SQLite, with lists-schema.sql applied, so the worker's SQL runs for real.
function d1() {
  const db = new DatabaseSync(":memory:");
  db.exec(readFileSync(new URL("../lists-schema.sql", import.meta.url), "utf8"));
  return {
    raw: db,
    prepare(sql) {
      let params = [];
      const stmt = {
        bind: (...p) => { params = p; return stmt; },
        first: async () => db.prepare(sql).get(...params) ?? null,
        all: async () => ({ results: db.prepare(sql).all(...params) }),
        run: async () => { const r = db.prepare(sql).run(...params); return { meta: { changes: Number(r.changes) } }; },
      };
      return stmt;
    },
  };
}
const kv = () => { const m = new Map(); return { get: async (k) => m.get(k) ?? null, put: async (k, v) => { m.set(k, v); } }; };
const env = () => ({ IP_SALT: "s", LIMITS: kv(), LISTS: d1() });
const call = (e, method, path, body, ip = "1.2.3.4") => worker.fetch(new Request(`https://w.example${path}`, {
  method, body: body === undefined ? undefined : typeof body === "string" ? body : JSON.stringify(body),
  headers: { "Content-Type": "application/json", "CF-Connecting-IP": ip },
}), e);

// As the app writes it (ModListFile.ToJson), format 2.
const LIST = {
  FormatVersion: 2,
  ExportedBy: "ModderLords",
  ExportedAt: "2026-12-04T19:07:12.345+00:00",
  Name: "Weekend campaign",
  Coop: { Id: "Coop", Version: "v0.1.8" },
  Mods: [
    { Id: "Bannerlord.Harmony", Version: "v2.4.2.248", Source: "https://steamcommunity.com/sharedfiles/filedetails/?id=2859188632", Role: "Run", ServerAuthoritative: false },
    { Id: "Coop", Version: "v0.1.8", Source: null, Role: "Run", ServerAuthoritative: false },
    { Id: "Better Time", Version: "v1.2.0", Source: null, Role: "ClientOptional", ServerAuthoritative: true, ServerExcludedFolders: ["GUI"] },
  ],
  ClientOfficialModules: ["Native", "SandBoxCore", "Sandbox"],
};

test("a list is shared, read back by its code in any case, and keeps only what was checked", async () => {
  const e = env();
  const sent = await call(e, "POST", "/lists", LIST);
  assert.equal(sent.status, 201);
  const { code, keptDays } = await sent.json();
  assert.match(code, /^ML-[0-9A-HJKMNP-TV-Z]{6}$/);
  assert.equal(keptDays, KEEP_DAYS);

  const got = await call(e, "GET", `/lists/${code.toLowerCase()}`);
  assert.equal(got.status, 200);
  const list = await got.json();
  assert.equal(list.Name, "Weekend campaign");
  assert.deepEqual(list.Mods.map((m) => m.Id), ["Bannerlord.Harmony", "Coop", "Better Time"]);
  assert.deepEqual(list.Mods[2].ServerExcludedFolders, ["GUI"]);
  assert.equal(list.Mods[2].Role, "ClientOptional");
  assert.match(list.ExportedAt, /^\d{4}-\d\d-\d\dT00:00:00\+00:00$/, "the time of day is not kept");
  assert.equal(e.LISTS.raw.prepare("SELECT COUNT(*) AS n FROM shared_lists").get().n, 1);
  assert.deepEqual(Object.keys(e.LISTS.raw.prepare("SELECT * FROM shared_lists").get()), ["code", "body", "created", "last_read"], "nothing about the sender");
});

test("unknown fields, paths, bad roles and non-https sources are refused", () => {
  assert.ok(validateList({ ...LIST, Secret: 1 }).problems.some((p) => p.includes("Secret")));
  assert.ok(validateList({ ...LIST, Mods: [{ Id: "C:\\Users\\me\\Mod", Version: "v1" }] }).problems.length);
  assert.ok(validateList({ ...LIST, Mods: [{ Id: "Mod", Version: "v1", Role: "Everything" }] }).problems.length);
  assert.ok(validateList({ ...LIST, Mods: [{ Id: "Mod", Version: "v1", Source: "http://example.com/x" }] }).problems.length);
  assert.ok(validateList({ ...LIST, Mods: [{ Id: "Mod", Version: "v1", ServerExcludedFolders: ["..\\bin"] }] }).problems.length);
  assert.ok(validateList({ ...LIST, Mods: [] }).problems.length);
  assert.ok(validateList([]).problems.length);
  assert.ok(validateList({ Mods: [{ Id: "Mod", Version: "v1" }] }).list, "format 1, nothing else, is fine");
  const derived = validateList({ ...LIST, CoopPositionUnknown: false, ClientOptionalIds: ["Better Time"] });
  assert.ok(derived.list, "the app's read-only properties are accepted");
  assert.equal(derived.list.ClientOptionalIds, undefined, "and not stored");
});

test("a server address to join is kept when it is plainly an address and a port", () => {
  for (const a of ["203.0.113.7:4200", "play.example.org:7210", "[2001:db8::7]:4200"])
    assert.equal(validateList({ ...LIST, ServerAddress: a }).list?.ServerAddress, a, a);
  for (const a of ["203.0.113.7", "203.0.113.7:0", "203.0.113.7:70000", "http://x:1", "a b:1", "x:1\nEvil", 4200, ":4200"])
    assert.ok(validateList({ ...LIST, ServerAddress: a }).problems?.some((p) => p.includes("ServerAddress")), String(a));
  assert.equal(validateList(LIST).list.ServerAddress, undefined, "absent stays absent");
});

test("codes are read the way people type them", () => {
  assert.equal(normalizeCode("ml-7kq2xd"), "7KQ2XD");
  assert.equal(normalizeCode(" ML7KQ2XD "), "7KQ2XD");
  assert.equal(normalizeCode("7KQ2OI"), "7KQ201");
  assert.equal(normalizeCode("7KQ2X"), null);
  assert.equal(normalizeCode("7KQ2XU"), null, "U is not in the alphabet");
});

test("an unknown or expired code is 404, and reading moves the expiry forward", async () => {
  const e = env();
  assert.equal((await call(e, "GET", "/lists/ML-000000")).status, 404);
  assert.equal((await call(e, "GET", "/lists/nonsense")).status, 404);
  const old = new Date(Date.now() - (KEEP_DAYS + 1) * 86400000).toISOString().slice(0, 10);
  e.LISTS.raw.prepare("INSERT INTO shared_lists VALUES ('AAAAAA', '{}', ?, ?)").run(old, old);
  assert.equal((await call(e, "GET", "/lists/ML-AAAAAA")).status, 404);
  const recent = new Date(Date.now() - 10 * 86400000).toISOString().slice(0, 10);
  e.LISTS.raw.prepare("INSERT INTO shared_lists VALUES ('BBBBBB', '{\"Mods\":[]}', ?, ?)").run(recent, recent);
  assert.equal((await call(e, "GET", "/lists/ML-BBBBBB")).status, 200);
  assert.equal(e.LISTS.raw.prepare("SELECT last_read FROM shared_lists WHERE code = 'BBBBBB'").get().last_read, new Date().toISOString().slice(0, 10));
  await call(e, "POST", "/lists", LIST);
  assert.equal(e.LISTS.raw.prepare("SELECT COUNT(*) AS n FROM shared_lists WHERE code = 'AAAAAA'").get().n, 0, "sharing clears out expired lists");
});

test("sharing is limited per sender and per hour; others can still share", async () => {
  const e = env();
  for (let i = 0; i < 10; i++) assert.equal((await call(e, "POST", "/lists", LIST)).status, 201);
  const refused = await call(e, "POST", "/lists", LIST);
  assert.equal(refused.status, 429);
  assert.equal((await call(e, "POST", "/lists", LIST, "5.6.7.8")).status, 201);
});

test("bad requests say what is wrong", async () => {
  const e = env();
  assert.equal((await call(e, "GET", "/lists")).status, 405);
  assert.equal((await call(e, "POST", "/lists", "{not json")).status, 400);
  assert.equal((await call(e, "POST", "/lists", { Mods: [] })).status, 422);
  assert.equal((await call(e, "POST", "/lists", "x".repeat(70 * 1024))).status, 413);
  assert.equal((await call(e, "DELETE", "/lists/ML-000000")).status, 405);
  assert.equal((await call({ IP_SALT: "s", LIMITS: kv() }, "GET", "/lists/ML-000000")).status, 503);
});
