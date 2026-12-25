// Mod suggestions for the Thank you tab: players suggest a mod for ModderLords to make work with Coop, by its Nexus
// Mods or Steam Workshop page, and vote on each other's suggestions.
//
// Storage is the D1 database bound as SUGGESTIONS (schema.sql): one row per suggestion and one per vote. A voter is
// known only by a salted hash of their IP (the same hash the rate limits use), so one vote per suggestion per
// address. The IP itself is never stored. The maintainer hides spam with POST /suggestions/<id>/hide and the
// ADMIN_TOKEN secret.
//
//   GET    /suggestions             the list, most votes first, with "voted" for the caller
//   POST   /suggestions             { "name", "url" }  suggest a mod (and vote for it); an existing one just gets the vote
//   POST   /suggestions/<id>/vote   vote
//   DELETE /suggestions/<id>/vote   take the vote back
//   POST   /suggestions/<id>/hide   maintainer only (Authorization: Bearer <ADMIN_TOKEN>)
//
// With the DISCORD_WEBHOOK_URL secret set, a mod suggested for the first time is flagged in that Discord channel.

import { flagDiscord, plain } from "./notify.js";

export const MAX_NAME = 80;
export const LIST_LIMIT = 100;

const LIMITS = {
  suggest: [
    { scope: "h", max: 5, why: "Too many suggestions from here in the last hour. Try again later." },
    { scope: "d", max: 20, why: "Too many suggestions from here today. Try again tomorrow." },
    { scope: "all", max: 200, why: "Suggestions are busy today. Try again tomorrow." },
  ],
  vote: [
    { scope: "h", max: 60, why: "Too many votes from here in the last hour. Try again later." },
  ],
};

/**
 * The mod page a link points at, or null when it is not a Bannerlord mod on Nexus Mods or a Steam Workshop item.
 * `key` identifies the mod whatever form the link took; `url` is the plain address shown and opened.
 * The app's ModSuggestionLink.Parse follows the same rules.
 */
export function parseModLink(text) {
  let u;
  try { u = new URL(String(text ?? "").trim()); } catch { return null; }
  if (u.protocol !== "https:" && u.protocol !== "http:") return null;
  const host = u.hostname.toLowerCase();
  if (host === "nexusmods.com" || host === "www.nexusmods.com") {
    const m = /^\/(?:games\/)?mountandblade2bannerlord\/mods\/(\d{1,9})(?:\/|$)/i.exec(u.pathname);
    if (!m) return null;
    const id = String(Number(m[1]));
    return { site: "nexus", key: `nexus:${id}`, url: `https://www.nexusmods.com/mountandblade2bannerlord/mods/${id}` };
  }
  if (host === "steamcommunity.com" || host === "www.steamcommunity.com") {
    if (!/^\/(?:sharedfiles|workshop)\/filedetails\/?$/i.test(u.pathname)) return null;
    const id = u.searchParams.get("id");
    if (!id || !/^\d{1,20}$/.test(id)) return null;
    const clean = id.replace(/^0+(?=\d)/, "");
    return { site: "steam", key: `steam:${clean}`, url: `https://steamcommunity.com/sharedfiles/filedetails/?id=${clean}` };
  }
  return null;
}

/** The name as shown, or null when it is empty, too long or looks like something other than a mod's name. */
export function cleanName(text) {
  if (typeof text !== "string") return null;
  const name = text.replace(/[\u0000-\u001f\u007f]/g, " ").replace(/\s+/g, " ").trim();
  if (name.length < 2 || name.length > MAX_NAME) return null;
  if (/https?:|www\./i.test(name)) return null;
  return name;
}

/** Answers a /suggestions request. `who` is the sender's salted IP hash; `limited(kind)` checks and counts a limit. */
export async function handleSuggestions(request, env, url, who, reply) {
  const db = env.SUGGESTIONS;
  if (!db) return reply(503, { error: "Suggestions are not set up on this server." });
  const parts = url.pathname.split("/").filter(Boolean); // ["suggestions", id?, action?]

  if (parts.length === 1) {
    if (request.method === "GET") return reply(200, { suggestions: await list(db, who) });
    if (request.method !== "POST") return reply(405, { error: "Use GET or POST." }, { Allow: "GET, POST" });
    const input = await readJson(request);
    if (input.error) return reply(input.status, { error: input.error });
    const link = parseModLink(input.value.url);
    const name = cleanName(input.value.name);
    const problems = [];
    if (!link) problems.push("The link must be a Bannerlord mod's page on Nexus Mods or a Steam Workshop item.");
    if (!name) problems.push(`Give the mod's name (2 to ${MAX_NAME} characters, no links).`);
    if (problems.length) return reply(422, { error: "The suggestion was refused.", problems });

    const existing = await db.prepare("SELECT id, hidden FROM suggestions WHERE key = ?").bind(link.key).first();
    if (existing?.hidden) return reply(422, { error: "That mod can't be suggested.", problems: ["That mod can't be suggested."] });
    if (existing) {
      const busy = await overLimit(env, who, "vote");
      if (busy) return reply(429, { error: busy }, { "Retry-After": "3600" });
      await addVote(db, existing.id, who);
      return reply(200, { existed: true, suggestion: await one(db, existing.id, who) });
    }
    const busy = await overLimit(env, who, "suggest");
    if (busy) return reply(429, { error: busy }, { "Retry-After": "3600" });
    const now = new Date().toISOString();
    // A race with another sender suggesting the same mod is settled by the unique key: the loser just votes.
    await db.prepare("INSERT INTO suggestions (key, name, url, site, created) VALUES (?, ?, ?, ?, ?) ON CONFLICT(key) DO NOTHING")
      .bind(link.key, name, link.url, link.site, now).run();
    const row = await db.prepare("SELECT id FROM suggestions WHERE key = ?").bind(link.key).first();
    await addVote(db, row.id, who);
    // A mod nobody had suggested before. Later votes for it are not flagged.
    await flagDiscord(env, `App: someone suggested **${plain(name)}** for Coop`, link.url);
    return reply(201, { existed: false, suggestion: await one(db, row.id, who) });
  }

  const id = Number(parts[1]);
  if (parts.length !== 3 || !Number.isInteger(id) || id <= 0) return reply(404, { error: "Not found." });
  const target = await db.prepare("SELECT id, hidden FROM suggestions WHERE id = ?").bind(id).first();

  if (parts[2] === "hide") {
    if (request.method !== "POST") return reply(405, { error: "Use POST." }, { Allow: "POST" });
    const auth = request.headers.get("Authorization") || "";
    if (!env.ADMIN_TOKEN || auth !== `Bearer ${env.ADMIN_TOKEN}`) return reply(403, { error: "Not allowed." });
    if (!target) return reply(404, { error: "No such suggestion." });
    await db.prepare("UPDATE suggestions SET hidden = 1 WHERE id = ?").bind(id).run();
    return reply(200, { hidden: id });
  }

  if (parts[2] !== "vote") return reply(404, { error: "Not found." });
  if (!target || target.hidden) return reply(404, { error: "No such suggestion." });
  if (request.method !== "POST" && request.method !== "DELETE") return reply(405, { error: "Use POST or DELETE." }, { Allow: "POST, DELETE" });
  const busy = await overLimit(env, who, "vote");
  if (busy) return reply(429, { error: busy }, { "Retry-After": "3600" });
  if (request.method === "POST") await addVote(db, id, who);
  else await db.prepare("DELETE FROM votes WHERE suggestion_id = ? AND voter = ?").bind(id, who).run();
  return reply(200, { suggestion: await one(db, id, who) });
}

const SELECT = `SELECT s.id, s.name, s.url, s.site, COUNT(v.voter) AS votes,
  COALESCE(MAX(v.voter = ?), 0) AS voted
  FROM suggestions s LEFT JOIN votes v ON v.suggestion_id = s.id`;

async function list(db, who) {
  const { results } = await db.prepare(`${SELECT} WHERE s.hidden = 0 GROUP BY s.id ORDER BY votes DESC, s.id ASC LIMIT ${LIST_LIMIT}`)
    .bind(who).all();
  return results.map(shape);
}

async function one(db, id, who) {
  return shape(await db.prepare(`${SELECT} WHERE s.id = ? GROUP BY s.id`).bind(who, id).first());
}

function shape(r) {
  return { id: Number(r.id), name: r.name, url: r.url, site: r.site, votes: Number(r.votes), voted: Number(r.voted) === 1 };
}

function addVote(db, id, who) {
  return db.prepare("INSERT INTO votes (suggestion_id, voter, created) VALUES (?, ?, ?) ON CONFLICT DO NOTHING")
    .bind(id, who, new Date().toISOString()).run();
}

async function readJson(request) {
  if (!(request.headers.get("Content-Type") || "").toLowerCase().startsWith("application/json")) return { status: 415, error: "Send JSON." };
  const raw = await request.text();
  if (raw.length > 4096) return { status: 413, error: "The request is too large." };
  try { return { value: JSON.parse(raw) ?? {} }; } catch { return { status: 400, error: "The request is not valid JSON." }; }
}

/** Null when the sender may go ahead, otherwise why not. Counts the action when it is allowed (KV, like the intake). */
async function overLimit(env, who, kind) {
  const now = new Date().toISOString();
  const keys = LIMITS[kind].map((l) => ({
    ...l,
    key: l.scope === "h" ? `${kind}:h:${now.slice(0, 13)}:${who}` : l.scope === "d" ? `${kind}:d:${now.slice(0, 10)}:${who}` : `${kind}:d:${now.slice(0, 10)}:all`,
    ttl: l.scope === "h" ? 3600 * 2 : 86400 * 2,
  }));
  const counts = await Promise.all(keys.map((k) => env.LIMITS.get(k.key).then((v) => Number(v) || 0)));
  const hit = keys.find((k, i) => counts[i] >= k.max);
  if (hit) return hit.why;
  await Promise.all(keys.map((k, i) => env.LIMITS.put(k.key, String(counts[i] + 1), { expirationTtl: k.ttl })));
  return null;
}
