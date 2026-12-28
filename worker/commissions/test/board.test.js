import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import worker from "../src/index.js";
import { parseMoney, cleanLink, money, cleanWhy, cleanFeatures } from "../src/data.js";

// A D1 database over Node's own SQLite with the board's schema.
function d1() {
  const db = new DatabaseSync(":memory:");
  db.exec(readFileSync(new URL("../schema.sql", import.meta.url), "utf8"));
  const prepare = (sql) => {
    let params = [];
    const stmt = {
      bind: (...p) => { params = p; return stmt; },
      first: async () => db.prepare(sql).get(...params) ?? null,
      all: async () => ({ results: db.prepare(sql).all(...params) }),
      run: async () => db.prepare(sql).run(...params),
    };
    return stmt;
  };
  return { prepare, raw: db };
}

const TOKEN = "a-test-admin-token-that-is-long-enough";
const ORIGIN = "https://board.example";
const envWith = (extra = {}) => ({ DB: d1(), ADMIN_TOKEN: TOKEN, IP_SALT: "salt", SUPPORT_URL: "https://buymeacoffee.com/x", TURNSTILE_SITE_KEY: "", ...extra });

const get = (env, path, headers = {}) => worker.fetch(new Request(ORIGIN + path, { headers }), env);
const post = (env, path, fields, headers = {}) => {
  const body = new FormData();
  for (const [k, v] of Object.entries(fields)) body.append(k, v);
  return worker.fetch(new Request(ORIGIN + path, { method: "POST", body, headers: { Origin: ORIGIN, "CF-Connecting-IP": "1.2.3.4", ...headers } }), env);
};

async function login(env) {
  const res = await post(env, "/admin/login", { token: TOKEN });
  assert.equal(res.status, 303);
  return res.headers.get("Set-Cookie").split(";")[0];
}

function addMod(env, fields) {
  env.DB.raw.prepare(`INSERT INTO mods (name, link, size, goal_cents, raised_cents, backers, status, note, release_link, updated)
    VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, '2026-12-16')`).run(fields.name, fields.link ?? null, fields.size ?? "medium",
    fields.goal ?? 10000, fields.raised ?? 0, fields.backers ?? 0, fields.status ?? "funding", fields.note ?? null, null);
}

test("money parsing and formatting", () => {
  assert.equal(parseMoney("12"), 1200);
  assert.equal(parseMoney("$12.5"), 1250);
  assert.equal(parseMoney("0.05"), 5);
  assert.equal(parseMoney("-3"), null);
  assert.equal(parseMoney("1e5"), null);
  assert.equal(money(1250), "$12.50");
  assert.equal(money(4000), "$40");
});

test("links must be http(s)", () => {
  assert.equal(cleanLink("javascript:alert(1)"), null);
  assert.equal(cleanLink("data:text/html,x"), null);
  assert.equal(cleanLink("/relative"), null);
  assert.equal(cleanLink("https://steamcommunity.com/x"), "https://steamcommunity.com/x");
});

test("the board shows public mods, escaped, and never hidden ones", async () => {
  const env = envWith();
  addMod(env, { name: "<script>alert(1)</script>", raised: 5000, goal: 10000, backers: 3 });
  addMod(env, { name: "Secret mod", status: "hidden" });
  const res = await get(env, "/");
  const page = await res.text();
  assert.equal(res.status, 200);
  assert.ok(!page.includes("<script>alert"));
  assert.ok(page.includes("&lt;script&gt;"));
  assert.ok(!page.includes("Secret mod"));
  assert.ok(page.includes("$50</b> of $100"));
  assert.ok(page.includes("Not affiliated with or endorsed"));
  assert.ok(!page.includes("Author not yet told"));
  assert.match(res.headers.get("Content-Security-Policy"), /frame-ancestors 'none'/);
});

test("the status filter shows only that status", async () => {
  const env = envWith();
  addMod(env, { name: "Funding one" });
  addMod(env, { name: "Done one", status: "released" });
  addMod(env, { name: "No goal", goal: 0, raised: 1500 });
  assert.ok((await (await get(env, "/")).text()).includes("$15</b> donated"));
  const page = await (await get(env, "/?status=released")).text();
  assert.ok(page.includes("Done one"));
  assert.ok(!page.includes("Funding one"));
});

test("a request is stored, not shown publicly, and rate limited", async () => {
  const env = envWith();
  for (let i = 0; i < 3; i++) {
    const res = await post(env, "/request", { mod_name: `Mod ${i}`, link: "javascript:x", details: "breaks" });
    assert.equal(res.headers.get("Location"), "/?m=sent#request");
  }
  const rows = env.DB.raw.prepare("SELECT * FROM requests").all();
  assert.equal(rows.length, 3);
  assert.equal(rows[0].link, null);
  const fourth = await post(env, "/request", { mod_name: "Mod 4" });
  assert.equal(fourth.headers.get("Location"), "/?m=limit#request");
  assert.ok(!(await (await get(env, "/")).text()).includes("Mod 0"));
  assert.ok(!JSON.stringify(env.DB.raw.prepare("SELECT * FROM request_limits").all()).includes("1.2.3.4"));
});

test("the hidden field catches bots and a missing name is refused", async () => {
  const env = envWith();
  await post(env, "/request", { mod_name: "Spam", website: "http://spam" });
  assert.equal((await post(env, "/request", { mod_name: "  " })).headers.get("Location"), "/?m=invalid#request");
  assert.equal(env.DB.raw.prepare("SELECT COUNT(*) AS n FROM requests").get().n, 0);
});

test("with Turnstile set, a request without its token is refused", async () => {
  const env = envWith({ TURNSTILE_SITE_KEY: "site", TURNSTILE_SECRET: "secret" });
  assert.equal((await post(env, "/request", { mod_name: "X" })).headers.get("Location"), "/?m=check#request");
});

test("posts from another site are refused", async () => {
  const env = envWith();
  assert.equal((await post(env, "/request", { mod_name: "X" }, { Origin: "https://evil.example" })).status, 403);
  const cookie = await login(env);
  const res = await post(env, "/admin/mod", { name: "X" }, { Origin: "https://evil.example", Cookie: cookie });
  assert.equal(res.status, 403);
  assert.equal((await post(env, "/request", { mod_name: "X" }, { "Sec-Fetch-Site": "cross-site" })).status, 403);
  assert.equal((await post(env, "/request", { mod_name: "X" }, { "Sec-Fetch-Site": "same-origin", Origin: "null" })).status, 303);
});

test("admin needs the token; a wrong one is refused", async () => {
  const env = envWith();
  assert.ok((await (await get(env, "/admin")).text()).includes("Admin token"));
  assert.equal((await post(env, "/admin/login", { token: "wrong" })).status, 401);
  assert.equal((await post(env, "/admin/mod", { name: "X" })).status, 401);
  assert.equal((await get(envWith({ ADMIN_TOKEN: "short" }), "/admin")).status, 503);
});

test("admin adds a mod, takes a payment, and promotes a request as hidden", async () => {
  const env = envWith();
  const cookie = await login(env);
  const h = { Cookie: cookie };
  await post(env, "/admin/mod", { name: "Diplomacy", size: "small", status: "funding", goal: "40", raised: "0", backers: "0" }, h);
  const mod = env.DB.raw.prepare("SELECT * FROM mods").get();
  assert.equal(mod.goal_cents, 4000);
  await post(env, `/admin/mod/${mod.id}/payment`, { amount: "12.50", new_backer: "1" }, h);
  const paid = env.DB.raw.prepare("SELECT * FROM mods").get();
  assert.equal(paid.raised_cents, 1250);
  assert.equal(paid.backers, 1);
  await post(env, "/admin/mod", { id: String(mod.id), name: "Diplomacy", size: "small", status: "funding", author_status: "objected", goal: "40", raised: "12.50", backers: "1" }, h);
  assert.equal(env.DB.raw.prepare("SELECT status FROM mods").get().status, "hidden");
  assert.ok(!(await (await get(env, "/")).text()).includes("Diplomacy"));
  assert.equal((await post(env, "/admin/mod", { name: "Bad", size: "enormous", status: "funding", goal: "1" }, h)).headers.get("Location"), "/admin?done=bad");

  await post(env, "/request", { mod_name: "<b>Requested</b>" });
  const adminView = await (await get(env, "/admin?tab=requests", h)).text();
  assert.ok(adminView.includes("&lt;b&gt;Requested"));
  assert.ok(!(await (await get(env, "/admin", h)).text()).includes("&lt;b&gt;Requested"), "requests have their own tab");
  const req = env.DB.raw.prepare("SELECT id FROM requests").get();
  await post(env, `/admin/request/${req.id}/promote`, {}, h);
  const promoted = env.DB.raw.prepare("SELECT * FROM mods WHERE name = '<b>Requested</b>'").get();
  assert.equal(promoted.status, "hidden");
  assert.equal(env.DB.raw.prepare("SELECT COUNT(*) AS n FROM requests").get().n, 0);
});

test("the admin page has tabs, a list of mods and one mod open at a time, and returns to the mod it changed", async () => {
  const env = envWith();
  const h = { Cookie: await login(env) };
  await post(env, "/admin/mod", { name: "First <i>Mod</i>", size: "small", status: "funding", author_status: "told", goal: "40", raised: "10", backers: "1" }, h);
  await post(env, "/admin/mod", { name: "Second Mod", size: "huge", status: "hidden", author_status: "not_told", goal: "0", raised: "0", backers: "0" }, h);
  const [a, b] = env.DB.raw.prepare("SELECT id, name FROM mods ORDER BY id").all();
  const first = await (await get(env, "/admin", h)).text();
  assert.match(first, /Mods \(2\)/);
  assert.match(first, /Requests \(0\)/);
  assert.equal(first.split('name="amount"').length - 1, 1, "one mod is open, not all of them");
  assert.ok(!first.includes("<script"), "the admin page runs no script");
  assert.ok(first.includes("First &lt;i&gt;Mod&lt;/i&gt;") && !first.includes("<i>Mod</i>"), "names are escaped in the list and the detail");
  const second = await (await get(env, `/admin?mod=${b.id}`, h)).text();
  assert.ok(second.includes(`action="/admin/mod/${b.id}/payment"`) && !second.includes(`action="/admin/mod/${a.id}/payment"`));
  assert.match(second, /Huge · hidden · no target/);
  const adding = await (await get(env, "/admin?mod=new", h)).text();
  assert.ok(adding.includes("Add a mod</h2>") && !adding.includes('name="amount"'));
  assert.ok((await (await get(env, "/admin?mod=999", h)).text()).includes('name="amount"'), "an unknown mod falls back to the first");
  assert.equal((await post(env, `/admin/mod/${b.id}/payment`, { amount: "5" }, h)).headers.get("Location"), `/admin?done=paid&mod=${b.id}`);
  assert.equal((await post(env, "/admin/mod", { id: String(b.id), name: "Second Mod", size: "huge", status: "hidden", author_status: "not_told", goal: "0", raised: "5", backers: "1" }, h)).headers.get("Location"), `/admin?done=saved&mod=${b.id}`);
  await post(env, "/request", { mod_name: "Asked For" });
  const req = env.DB.raw.prepare("SELECT id FROM requests").get();
  assert.equal((await post(env, `/admin/request/${req.id}/delete`, {}, h)).headers.get("Location"), "/admin?tab=requests&done=deleted");
});

test("modKey reads Nexus and Workshop links the way the app does", async () => {
  const { modKey } = await import("../src/data.js");
  assert.equal(modKey("https://www.nexusmods.com/mountandblade2bannerlord/mods/0123?tab=files"), "nexus:123");
  assert.equal(modKey("https://nexusmods.com/games/mountandblade2bannerlord/mods/123"), "nexus:123");
  assert.equal(modKey("https://steamcommunity.com/sharedfiles/filedetails/?id=2859238197&x=1"), "steam:2859238197");
  assert.equal(modKey("https://steamcommunity.com/workshop/filedetails?id=007"), "steam:7");
  assert.equal(modKey("https://example.com/mods/1"), null);
  assert.equal(modKey("javascript:alert(1)"), null);
});

test("?mod=&link= puts that mod's card first, matched by its link", async () => {
  const env = envWith();
  addMod(env, { name: "Other Mod" });
  addMod(env, { name: "Diplomacy", link: "https://www.nexusmods.com/mountandblade2bannerlord/mods/832" });
  const page = await (await get(env, "/?mod=Something+else&link=" + encodeURIComponent("https://nexusmods.com/mountandblade2bannerlord/mods/832/"))).text();
  assert.match(page, /Diplomacy is on the board, first below/);
  assert.ok(page.indexOf("mod wanted") < page.indexOf("Other Mod"));
  assert.doesNotMatch(page, /name="mod_name" required maxlength="\d+" value=/);
});

test("?mod= matches by name, ignoring case, and survives a status filter", async () => {
  const env = envWith();
  addMod(env, { name: "Banner Kings", status: "released" });
  const page = await (await get(env, "/?status=funding&mod=banner%20kings")).text();
  assert.match(page, /class="card mod wanted"/);
});

test("a mod not on the board fills in the request form, escaped", async () => {
  const env = envWith();
  const page = await (await get(env, "/?mod=%3Cb%3EBad%3C%2Fb%3E&link=" + encodeURIComponent("https://steamcommunity.com/sharedfiles/filedetails/?id=5"))).text();
  assert.match(page, /isn&#39;t on the board yet/);
  assert.match(page, /name="mod_name" required maxlength="\d+" value="&lt;b&gt;Bad&lt;\/b&gt;"/);
  assert.match(page, /name="link"[^>]*value="https:\/\/steamcommunity\.com\/sharedfiles\/filedetails\/\?id=5"/);
  assert.doesNotMatch(page, /<b>Bad/);
  const bad = await (await get(env, "/?link=javascript:alert(1)")).text();
  assert.doesNotMatch(bad, /javascript:/);
});

test("a request is flagged in Discord with only the mod's name and link, and a Discord failure loses nothing", async () => {
  const real = globalThis.fetch;
  const sent = [];
  try {
    globalThis.fetch = async (url, init) => { sent.push({ url: String(url), body: JSON.parse(init.body) }); return new Response(null, { status: 204 }); };
    const hook = "https://discord.com/api/webhooks/123/abc-DEF_1";
    const env = envWith({ DISCORD_WEBHOOK_URL: hook });
    await post(env, "/request", { mod_name: "@everyone [Fancy](http://x) *Mod*", link: "https://www.nexusmods.com/mountandblade2bannerlord/mods/1", details: "private notes", contact: "me@example.com" });
    assert.equal(sent.length, 1);
    assert.equal(sent[0].url, hook);
    assert.deepEqual(sent[0].body.allowed_mentions, { parse: [] });
    assert.match(sent[0].body.content, /<https:\/\/www\.nexusmods\.com\/mountandblade2bannerlord\/mods\/1>$/);
    assert.ok(sent[0].body.content.includes("\\@everyone \\[Fancy\\]\\(http\\://x\\) \\*Mod\\*"), sent[0].body.content);
    assert.ok(!sent[0].body.content.includes("private notes") && !sent[0].body.content.includes("me@example.com"));

    await post(env, "/request", { mod_name: "Bot", website: "http://spam" });
    assert.equal(sent.length, 1, "a bot's request is not flagged");

    await post(envWith(), "/request", { mod_name: "No hook" });
    await post(envWith({ DISCORD_WEBHOOK_URL: "https://evil.example/hook" }), "/request", { mod_name: "Bad hook" });
    assert.equal(sent.length, 1, "nothing is sent without a Discord webhook address");

    globalThis.fetch = async () => { throw new Error("Discord is down"); };
    const down = envWith({ DISCORD_WEBHOOK_URL: hook });
    const res = await post(down, "/request", { mod_name: "Still stored" });
    assert.equal(res.headers.get("Location"), "/?m=sent#request");
    assert.equal(down.DB.raw.prepare("SELECT COUNT(*) AS n FROM requests").get().n, 1);
  } finally {
    globalThis.fetch = real;
  }
});

const WHY = {
  does: "Turns soldiers into <b>companions</b>.", why: "Most of it runs on the player's PC.",
  work: [{ label: "player actions", count: 9 }, { label: "battle features", count: 5 }, { label: "bad", count: 0 }, { label: "", count: 3 }],
  off: ["Companion swap"], assessed: "2026-12-25", mod_version: "1.5.3.3", coop_version: "0.1.9",
  permission: "private: ask the author first", risks: ["private risk"],
};
const modFields = (extra = {}) => ({ name: "Why Mod", size: "large", status: "funding", author_status: "told", goal: "0", raised: "0", backers: "0", ...extra });

test("the why text keeps only its known fields and refuses what is not the Foundry's JSON", () => {
  const v = cleanWhy(JSON.stringify(WHY)).value;
  assert.deepEqual(Object.keys(v), ["does", "why", "work", "off", "assessed", "mod_version", "coop_version"]);
  assert.deepEqual(v.work, [{ label: "player actions", count: 9 }, { label: "battle features", count: 5 }]);
  assert.deepEqual(cleanWhy("   "), { value: null });
  assert.ok(cleanWhy("not json").error);
  assert.ok(cleanWhy("[1]").error);
  assert.ok(cleanWhy(JSON.stringify({ does: "x" })).error, "a why is required");
  assert.ok(cleanWhy(JSON.stringify({ why: "x".repeat(5000) })).error, "too long");
  assert.equal(cleanWhy(JSON.stringify({ why: "x", assessed: "yesterday", work: "no", off: [3, "  ok  "] })).value.assessed, null);
});

test("a huge mod is saved, labelled and published as huge", async () => {
  const env = envWith({ FOUNDRY_KEY: KEY });
  const h = { Cookie: await login(env) };
  assert.equal((await post(env, "/admin/mod", modFields({ name: "Huge Mod", size: "huge", why: JSON.stringify(WHY) }), h)).headers.get("Location"), "/admin?done=saved");
  const page = await (await get(env, "/")).text();
  assert.match(page, /Why it&#39;s a huge project/);
  assert.match(page, /<div class="meta">Huge/);
  assert.equal((await api(env, "/api/mod", { name: "Other Mod", size: "huge" })).status, 200);
  assert.equal((await api(env, "/api/mod", { name: "Other Mod", size: "enormous" })).status, 400);
});

test("a mod's why section shows on the board, escaped, without the private fields; a mod without one has none", async () => {
  const env = envWith();
  const h = { Cookie: await login(env) };
  assert.equal((await post(env, "/admin/mod", modFields({ why: JSON.stringify(WHY) }), h)).headers.get("Location"), "/admin?done=saved");
  await post(env, "/admin/mod", modFields({ name: "Plain Mod", size: "small" }), h);
  const page = await (await get(env, "/")).text();
  assert.equal(page.split("<details").length - 1, 1, "only the mod with a why gets the section");
  assert.match(page, /Why it&#39;s a large project/);
  assert.ok(page.includes("Turns soldiers into &lt;b&gt;companions&lt;/b&gt;."));
  assert.ok(page.includes("14 things to make work in Coop") && page.includes("<b>9</b> player actions"));
  assert.ok(page.includes("Companion swap") && page.includes("mod version 1.5.3.3, Coop 0.1.9"));
  assert.ok(!page.includes("private"), "fields the board does not know are dropped");
  assert.ok(!page.includes("<script"), "the section needs no script");
  const stored = JSON.parse(env.DB.raw.prepare("SELECT why FROM mods WHERE name = 'Why Mod'").get().why);
  assert.equal(stored.permission, undefined);
});

test("a bad why text saves nothing and says so; an empty one clears it", async () => {
  const env = envWith();
  const h = { Cookie: await login(env) };
  assert.equal((await post(env, "/admin/mod", modFields({ why: "{oops" }), h)).headers.get("Location"), "/admin?done=why");
  assert.equal(env.DB.raw.prepare("SELECT COUNT(*) AS n FROM mods").get().n, 0);
  assert.match(await (await get(env, "/admin?done=why", h)).text(), /was not saved/);
  await post(env, "/admin/mod", modFields({ why: JSON.stringify(WHY) }), h);
  const id = env.DB.raw.prepare("SELECT id FROM mods").get().id;
  assert.match(await (await get(env, "/admin", h)).text(), /&quot;why&quot;:&quot;Most of it runs/, "the saved text is back in the form to edit");
  await post(env, "/admin/mod", modFields({ id: String(id), why: "" }), h);
  assert.equal(env.DB.raw.prepare("SELECT why FROM mods").get().why, null);
});

test("the board says donations pay for AI usage and that a target is a best guess", async () => {
  const env = envWith();
  const h = { Cookie: await login(env) };
  await post(env, "/admin/mod", modFields({ name: "With Target", goal: "40" }), h);
  await post(env, "/admin/mod", modFields({ name: "No Target" }), h);
  const page = await (await get(env, "/")).text();
  assert.match(page, /Donations pay for the AI usage/);
  assert.match(page, /not a price and not a guarantee/);
  assert.match(page, /the rest goes toward the next mod/);
  assert.equal(page.split("Target: a best guess at the AI usage").length - 1, 1, "only a mod with a target carries the line");
});

const KEY = "a-test-foundry-key-that-is-long-enough";
const api = (env, path, body, key = KEY) => worker.fetch(new Request(ORIGIN + path, {
  method: body === undefined ? "GET" : "POST", body: body === undefined ? undefined : JSON.stringify(body),
  headers: key ? { Authorization: `Bearer ${key}` } : {},
}), env);
const FEATURES = [
  { label: "Runs on a server", state: "working", count: 4 },
  { label: "Guard <b>parties</b>", state: "in_progress", count: 5, fix: "private fix note" },
  { label: "Guards joining your battle", state: "off", note: "Not tested in a Coop battle yet" },
];

test("the Foundry's door is shut without a key, and to the wrong one", async () => {
  assert.equal((await api(envWith(), "/api/requests")).status, 404, "no key set: the path does not exist");
  const env = envWith({ FOUNDRY_KEY: KEY });
  assert.equal((await api(env, "/api/requests", undefined, null)).status, 401);
  assert.equal((await api(env, "/api/requests", undefined, "wrong")).status, 401);
  assert.equal((await api(env, "/api/requests", undefined, TOKEN)).status, 401, "the admin token is not the key");
  assert.equal((await api(env, "/api/mod", { name: "X", size: "enormous" })).status, 400);
  assert.equal((await api(env, "/api/elsewhere")).status, 404);
  assert.equal((await api(envWith({ FOUNDRY_KEY: "short" }), "/api/requests", undefined, "short")).status, 404, "a weak key is no key");
});

test("the Foundry reads what was asked for, one line per mod, without what senders wrote about themselves", async () => {
  const env = envWith({ FOUNDRY_KEY: KEY });
  const nexus = "https://www.nexusmods.com/mountandblade2bannerlord/mods/10493";
  await post(env, "/request", { mod_name: "Proven Steel", link: nexus, details: "secret details", contact: "me@example.com" });
  await post(env, "/request", { mod_name: "proven steel!!", link: nexus + "?tab=files" }, { "CF-Connecting-IP": "5.6.7.8" });
  await post(env, "/request", { mod_name: "Other Mod" }, { "CF-Connecting-IP": "9.9.9.9" });
  const res = await api(env, "/api/requests");
  const text = await res.text();
  const body = JSON.parse(text);
  assert.equal(body.requests.length, 2);
  assert.equal(body.requests.find((r) => r.link?.includes("10493")).count, 2);
  assert.ok(!text.includes("secret details") && !text.includes("me@example.com"));
  assert.equal(res.headers.get("Cache-Control"), "no-store");
});

test("publishing adds an unknown mod hidden, and changes only size, why and features on a known one", async () => {
  const env = envWith({ FOUNDRY_KEY: KEY });
  const link = "https://www.nexusmods.com/mountandblade2bannerlord/mods/10493";
  const first = await (await api(env, "/api/mod", { name: "Proven Steel", link, size: "large", why: WHY, features: FEATURES })).json();
  assert.deepEqual([first.status, first.created], ["hidden", true]);
  assert.ok(!(await (await get(env, "/")).text()).includes("Proven Steel"), "a published mod is not public until the maintainer says so");

  const h = { Cookie: await login(env) };
  await post(env, "/admin/mod", modFields({ id: String(first.id), name: "Proven Steel", link, size: "large", goal: "40", raised: "25", backers: "2", why: JSON.stringify(WHY) }), h);
  const again = await (await api(env, "/api/mod", { name: "renamed in the Foundry", link: link + "?tab=posts", size: "medium", features: FEATURES.slice(0, 1) })).json();
  assert.deepEqual([again.id, again.status, again.created], [first.id, "funding", false]);
  const row = env.DB.raw.prepare("SELECT * FROM mods").all();
  assert.equal(row.length, 1);
  assert.deepEqual([row[0].name, row[0].size, row[0].raised_cents, row[0].backers, row[0].goal_cents, row[0].status], ["Proven Steel", "medium", 2500, 2, 4000, "funding"]);
  assert.ok(row[0].why, "a why that was not sent is kept");
  assert.equal(JSON.parse(row[0].features).length, 1);
  await post(env, "/admin/mod", modFields({ id: String(first.id), name: "Proven Steel", link }), h);
  assert.ok(env.DB.raw.prepare("SELECT features FROM mods").get().features, "saving the admin form keeps the feature list");
});

test("a published feature list shows on the card, escaped, with its progress and without private fields", async () => {
  const env = envWith({ FOUNDRY_KEY: KEY });
  const { id } = await (await api(env, "/api/mod", { name: "Proven Steel", size: "large", features: FEATURES })).json();
  await post(env, "/admin/mod", modFields({ id: String(id), name: "Proven Steel" }), { Cookie: await login(env) });
  const page = await (await get(env, "/")).text();
  assert.ok(page.includes("<b>40%</b> working in Coop, by importance"));
  assert.ok(page.includes('aria-label="40% working, 50% in progress, by importance"'));
  assert.ok(page.includes("The bar counts each feature by how much it matters in play"));
  const admin = await (await get(env, `/admin?mod=${id}`, { Cookie: await login(env) })).text();
  assert.ok(admin.includes("4 of 10 working, by importance (40% on the card)"));
  assert.ok(page.includes("Guard &lt;b&gt;parties&lt;/b&gt;") && page.includes("Not tested in a Coop battle yet"));
  assert.ok(page.includes('class="st off">Off for now'));
  assert.ok(!page.includes("private fix note") && !page.includes("<script"));
});

test("a feature list the board does not understand is refused whole", () => {
  assert.ok(cleanFeatures([{ label: "x", state: "done" }]).error);
  assert.ok(cleanFeatures([{ state: "working" }]).error);
  assert.ok(cleanFeatures("nope").error);
  assert.equal(cleanFeatures(Array.from({ length: 60 }, () => ({ label: "x", state: "working" }))).value.length, 60);
  assert.ok(cleanFeatures(Array.from({ length: 61 }, () => ({ label: "x", state: "working" }))).error);
  assert.equal(cleanFeatures([{ label: "x", state: "working", count: 999 }]).value[0].count, 999);
  assert.equal(cleanFeatures([{ label: "x", state: "working", count: 1000 }]).value[0].count, 1, "the Foundry refuses to send this");
  assert.deepEqual(cleanFeatures([{ label: " x ", state: "working", count: -2 }]).value, [{ label: "x", state: "working", count: 1, note: null }]);
});

test("sixty full features with a full why fit in one publish, and sixty-one are refused", async () => {
  const env = envWith({ FOUNDRY_KEY: KEY });
  const why = {
    does: "d".repeat(400), why: "w".repeat(700), work: Array.from({ length: 10 }, () => ({ label: "l".repeat(60), count: 999 })),
    off: Array.from({ length: 8 }, () => "o".repeat(200)), assessed: "2026-12-28", mod_version: "v".repeat(24), coop_version: "c".repeat(24),
  };
  assert.ok(JSON.stringify(why).length <= 4000 && JSON.stringify(why).length > 3500, "as long as a why gets");
  const full = (n) => Array.from({ length: n }, (_, i) => ({ label: String(i).padStart(80, "f"), state: "not_started", count: 999, note: "n".repeat(120) }));
  const body = { name: "n".repeat(100), link: "https://www.nexusmods.com/mountandblade2bannerlord/mods/10493", size: "huge", why, features: full(60) };
  assert.ok(JSON.stringify(body).length > 18000, "close to what the old limit of 20,000 allowed");
  const res = await api(env, "/api/mod", body);
  assert.equal(res.status, 200);
  const stored = JSON.parse(env.DB.raw.prepare("SELECT features FROM mods").get().features);
  assert.deepEqual([stored.length, stored[59].label.length, stored[59].note.length, stored[59].count], [60, 80, 120, 999]);

  const over = await api(env, "/api/mod", { ...body, features: full(61) });
  assert.equal(over.status, 400);
  assert.match((await over.json()).error, /more than 60/);
  assert.equal(JSON.parse(env.DB.raw.prepare("SELECT features FROM mods").get().features).length, 60, "the refused list changed nothing");
  assert.equal((await api(env, "/api/mod", { name: "x", why: { why: "y".repeat(41000) } })).status, 400, "a body over the limit is refused");
});
