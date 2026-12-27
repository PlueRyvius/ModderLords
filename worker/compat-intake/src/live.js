// Live Servers: test servers ModderLords runs, that anyone can join (docs/LIVE-SERVERS.md). They are the only senders
// that say who they are: a report from one carries "live" { server, revision }, and one says every few minutes whether
// it is up. Both need the LIVE_SERVER_KEY secret in the X-Live-Server-Key header, so nobody else can speak for one.
//
//   POST /reports/live           a server's status: { server, revision, state, players? }; the key is needed
//   GET  /reports/live           every Live Server's last status, for anyone; counts only, never who is playing

import { flagDiscord } from "./notify.js";

export const STATES = ["up", "starting", "restarting", "stopped", "down"];
export const MAX_REVISION = 1_000_000;
/** A server not heard from for this long is not known to be up: its machine or its network is down. It says every 2 minutes. */
export const SILENT_AFTER_SECONDS = 10 * 60;
const MAX_PLAYERS = 1000;
const NAME = /^[a-z0-9][a-z0-9-]{0,39}$/;

/** { server, revision } when it is one, else null. */
export function liveMark(value) {
  if (!value || typeof value !== "object" || Array.isArray(value)) return null;
  if (Object.keys(value).some((k) => k !== "server" && k !== "revision")) return null;
  if (typeof value.server !== "string" || !NAME.test(value.server)) return null;
  if (!Number.isInteger(value.revision) || value.revision < 1 || value.revision > MAX_REVISION) return null;
  return { server: value.server, revision: value.revision };
}

/** Whether the request carries the Live Servers' key. Never when the secret is unset or short. */
export async function hasLiveKey(request, env) {
  const given = request.headers.get("X-Live-Server-Key");
  const want = env.LIVE_SERVER_KEY;
  if (!given || typeof want !== "string" || want.length < 24) return false;
  // Compared as digests, so the time taken says nothing about the key.
  const digest = async (s) => new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(s)));
  const [a, b] = await Promise.all([digest(given), digest(want)]);
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a[i] ^ b[i];
  return diff === 0;
}

export async function handleLive(request, env, reply) {
  if (request.method === "GET") return reply(200, { servers: await statuses(env.REPORTS) }, { "Cache-Control": "public, max-age=60" });
  if (request.method !== "POST") return reply(405, { error: "Use GET or POST." }, { Allow: "GET, POST" });
  if (!(await hasLiveKey(request, env))) return reply(403, { error: "Not allowed." });
  let input;
  try { input = JSON.parse((await request.text()).slice(0, 2000)); } catch { return reply(400, { error: "The request is not valid JSON." }); }
  const { state, players = null, ...rest } = input && typeof input === "object" && !Array.isArray(input) ? input : {};
  const mark = liveMark(rest);
  if (!mark || !STATES.includes(state) || (players !== null && (!Number.isInteger(players) || players < 0 || players > MAX_PLAYERS)))
    return reply(422, { error: "The status was refused." });

  const db = env.REPORTS;
  const before = await db.prepare("SELECT state FROM live_status WHERE server = ?").bind(mark.server).first();
  await db.prepare(`INSERT INTO live_status (server, revision, state, players, updated) VALUES (?, ?, ?, ?, ?)
      ON CONFLICT (server) DO UPDATE SET revision = excluded.revision, state = excluded.state, players = excluded.players, updated = excluded.updated`)
    .bind(mark.server, mark.revision, state, state === "up" ? players : null, new Date().toISOString().slice(0, 19) + "Z").run();
  // Once, when it goes down: it crashed too often to be started again, or a start failed in a way another cannot fix.
  if (state === "down" && before?.state !== "down")
    await flagDiscord(env, `Live Server \`${mark.server}\` (revision ${mark.revision}) is down and will not start again by itself.`);
  return reply(200, { stored: true });
}

/** Every Live Server's last word; "unknown" once it has been silent too long. */
export async function statuses(db, now = Date.now()) {
  const rows = await db.prepare("SELECT server, revision, state, players, updated FROM live_status ORDER BY server").all();
  return rows.results.map((r) => {
    const silent = now - Date.parse(r.updated) > SILENT_AFTER_SECONDS * 1000;
    return { server: r.server, revision: r.revision, state: silent ? "unknown" : r.state, players: silent ? null : r.players ?? null, updated: r.updated };
  });
}
