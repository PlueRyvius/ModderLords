// Automatic crash and desync reports from servers ModderLords hosts, so we learn which mods and mod sets break
// without anyone having to submit anything. The host can turn them off on the Server tab ("Send crash and desync
// reports"); ModderLords' ServerReport (src/ModderLords.Core/Reports) builds what arrives here.
//
// Storage is the D1 database bound as REPORTS (reports-schema.sql). PRIVACY: a report holds only the mod list (ids,
// versions, load order), the ModderLords, Coop and game versions, the kind of event, an exception type with a few
// method names, the exit code, how long the server ran and, for a clean session, the most players it had at once. No
// IP, no sender hash, no names, no paths, no log text: the rate limits count a salted IP hash in KV, which expires on
// its own, and nothing ties a stored report to who sent it. The day it arrived is stored, not the time. Anything the
// app should never send is refused rather than trimmed.
//
// Two kinds come from the player's side of ModderLords: "game-crash" when the player's own game, started from
// ModderLords, crashed (its load order and versions, the exception the engine's watchdog named, and the methods from
// the game's log), and "join-refused" when a server hosted with ModderLords refused a player because Coop's join check
// found their mods differ: the server's mod list plus "mismatches", which mod ids differed with the server's and the
// player's versions. Nothing about the player: not who, not from where.
//
// Clean sessions (kind "clean") are what turns crash counts into crash rates. There are many more of them than
// crashes, so each is not a row: they are counted per day, mod set and versions in clean_sessions, and a mod set's
// list of mods is written once, the first time it is seen (mod_sets, mod_set_mods).
//
// Logs on request. After a crash or failed-start report the app asks the host "Send the logs for this crash too?";
// only on Yes does it upload the redacted Report a problem ZIP to POST /reports/<id>/bundle, where <id> is the random
// id the report's POST answered with. Report a problem's own Send uploads the same ZIP on its own to POST
// /reports/bundles. The ZIPs go to the R2 bucket bound as BUNDLES, are kept 30 days (an R2 lifecycle rule, and the
// admin list deletes older ones it finds), and only the maintainer can list or download them (ADMIN_TOKEN).
//
//   POST /reports                one report (the shape below); 201 { stored, id? } when stored; id only for crash,
//                                failed-start and game-crash, the kinds that can take logs
//   GET  /reports/summary        counts per mod and version, per signature and per mod set, with crash rates;
//                                ?days=N (1-365, default 30), ?all=1 to include the game's own modules and Coop
//   GET  /reports/public         the last PUBLIC_DAYS of server crashes, per mod and version and per mod set, for the
//                                app's advisory notes on the Mods tab; counts only, cached for PUBLIC_CACHE_SECONDS
//   POST /reports/<id>/bundle    the logs for that report: a ZIP, at most MAX.bundleBytes, once, within ATTACH_DAYS
//   POST /reports/bundles        logs without a report (Report a problem's Send); 201 { id }
//   GET  /reports/bundles        maintainer only: the stored ZIPs, newest first; ?sig=<hash> for one error signature
//   GET  /reports/<id>/bundle    maintainer only: download one
//
// Live Servers (live.js) are the exception to all of the above: ModderLords' own test servers, whose players are told
// that the server's logs are kept. Their reports carry "live" { server, revision } and need a key, they are counted
// apart (never in the summary, the public counts or clean_sessions), and their crash logs come without being asked for.

import { summarize } from "./bundle-summary.js";
import { flagDiscord } from "./notify.js";
import { handleLive, hasLiveKey, liveMark } from "./live.js";

export const SCHEMA = 1;
export const KINDS = ["crash", "desync", "failed-start", "clean", "game-crash", "join-refused"];
/** The kinds the app offers to send logs for; only these get an id back. */
export const BUNDLE_KINDS = ["crash", "failed-start", "game-crash"];
export const MAX = {
  bytes: 64 * 1024,
  mods: 400,
  idLength: 100,
  versionLength: 40,
  reasonLength: 200,
  typeLength: 120,
  frames: 5,
  frameLength: 200,
  sessionSeconds: 366 * 86400,
  peakPlayers: 1000,
  mismatches: 50,
  bundleBytes: 10 * 1024 * 1024,
};
/** How long a stored ZIP is kept. The R2 lifecycle rule uses the same number (README.md). */
export const BUNDLE_DAYS = 30;
/** How long after its report the logs may still be attached. */
export const ATTACH_DAYS = 2;
/** The window of GET /reports/public, and how long a copy of it may be served from cache. */
export const PUBLIC_DAYS = 7;
export const PUBLIC_CACHE_SECONDS = 3600;
/** At most this many rows in each list of GET /reports/public, the most crashes first, so the app's download stays small. */
export const PUBLIC_MAX = { mods: 500, modSets: 1000 };
/** Modules every server runs; left out of the summary unless ?all=1, since they would top every list. */
export const OFFICIAL = ["Native", "SandBoxCore", "Sandbox", "StoryMode", "CustomBattle", "BirthAndDeath", "NavalDLC", "Multiplayer", "Coop", "DedicatedCustomServerHelper"];

const LIMITS = [
  { scope: "h", max: 10, why: "Too many reports from here in the last hour." },
  { scope: "d", max: 40, why: "Too many reports from here today." },
  { scope: "all", max: 5000, why: "Reports are busy today." },
];
// Up to 10 MB each, so far fewer than reports: at most 100 a day in all is 1 GB a day, 30 GB kept at worst.
const BUNDLE_LIMITS = [
  { scope: "h", max: 3, why: "Too many uploads from here in the last hour." },
  { scope: "d", max: 6, why: "Too many uploads from here today." },
  { scope: "all", max: 100, why: "Uploads are busy today." },
];

const TOP = new Set(["schema", "kind", "reason", "signature", "exitCode", "sessionSeconds", "peakPlayers", "mismatches", "versions", "mods", "live"]);
const VERSIONS = new Set(["modderLords", "coop", "game"]);
const ID = /^[\p{L}\p{N}_.\-+ ()'&]+$/u;
const VERSION = /^[A-Za-z0-9_.\-+ ]*$/;
const TYPE = /^[A-Za-z_][A-Za-z0-9_.`+]*$/;
// A method as a stack frame names it: identifiers, generic and array brackets, parameter lists. No ':' or '\', so no
// drive letter or path can get through, and no quotes, so no message text either.
const FRAME = /^[A-Za-z0-9_.`+<>\[\](), &*|$-]+$/;
const REASON = /^[A-Za-z0-9_.,:()\-+ ]+$/;
// A bundle id: 80 random bits as four groups of four Crockford base32 characters, short enough to quote in an issue.
const BUNDLE_ID = /^[0-9a-hjkmnp-tv-z]{4}(?:-[0-9a-hjkmnp-tv-z]{4}){3}$/;
const ALPHABET = "0123456789abcdefghjkmnpqrstvwxyz";

/**
 * The report as it will be stored, or { problems } when it breaks a rule. Unknown fields are refused, not ignored:
 * the app sends exactly these, and anything else is either a bug or not ours.
 */
export function validateReport(input) {
  const problems = [];
  const bad = (p) => { problems.push(p); };
  if (!input || typeof input !== "object" || Array.isArray(input)) return { problems: ["Send a report object."] };
  for (const key of Object.keys(input)) if (!TOP.has(key)) bad(`Unknown field "${short(key)}".`);
  if (input.schema !== SCHEMA) bad(`schema must be ${SCHEMA}.`);
  if (!KINDS.includes(input.kind)) bad(`kind must be one of ${KINDS.join(", ")}.`);
  const clean = input.kind === "clean";
  const reason = text(input.reason, MAX.reasonLength, REASON, "reason", bad, true);
  if (!Number.isInteger(input.exitCode) || input.exitCode < -2147483648 || input.exitCode > 2147483647) bad("exitCode must be a 32-bit integer.");
  if (!Number.isInteger(input.sessionSeconds) || input.sessionSeconds < 0 || input.sessionSeconds > MAX.sessionSeconds) bad("sessionSeconds is out of range.");
  // A clean session has nothing to explain: no reason, no error. The player peak is only counted for clean sessions.
  if (clean && reason != null) bad("A clean session has no reason.");
  if (clean && input.signature != null) bad("A clean session has no signature.");
  let peakPlayers = null;
  if (input.peakPlayers != null) {
    if (!clean) bad("peakPlayers is only sent with a clean session.");
    else if (!Number.isInteger(input.peakPlayers) || input.peakPlayers < 0 || input.peakPlayers > MAX.peakPlayers) bad("peakPlayers is out of range.");
    else peakPlayers = input.peakPlayers;
  }

  let signature = null;
  if (input.signature != null) {
    const s = input.signature;
    if (typeof s !== "object" || Array.isArray(s)) bad("signature must be an object.");
    else {
      for (const key of Object.keys(s)) if (key !== "type" && key !== "frames") bad(`Unknown signature field "${short(key)}".`);
      const type = text(s.type, MAX.typeLength, TYPE, "signature.type", bad, false);
      const frames = Array.isArray(s.frames) ? s.frames : null;
      if (!frames || frames.length > MAX.frames) bad(`signature.frames must be a list of at most ${MAX.frames}.`);
      else frames.forEach((f, i) => text(f, MAX.frameLength, FRAME, `signature.frames[${i}]`, bad, false));
      signature = { type, frames: frames ?? [] };
    }
  }

  const versions = {};
  if (!input.versions || typeof input.versions !== "object" || Array.isArray(input.versions)) bad("versions must be an object.");
  else {
    for (const key of Object.keys(input.versions)) if (!VERSIONS.has(key)) bad(`Unknown version "${short(key)}".`);
    for (const key of VERSIONS) versions[key] = text(input.versions[key], MAX.versionLength, VERSION, `versions.${key}`, bad, true);
  }

  const mods = [];
  if (!Array.isArray(input.mods) || input.mods.length > MAX.mods) bad(`mods must be a list of at most ${MAX.mods}.`);
  else input.mods.forEach((m, i) => {
    if (!m || typeof m !== "object" || Array.isArray(m)) return bad(`mods[${i}] must be an object.`);
    for (const key of Object.keys(m)) if (key !== "id" && key !== "version") bad(`Unknown field "${short(key)}" in mods[${i}].`);
    const id = text(m.id, MAX.idLength, ID, `mods[${i}].id`, bad, false);
    const version = text(m.version, MAX.versionLength, VERSION, `mods[${i}].version`, bad, true);
    mods.push({ id, version });
  });

  // Which mods Coop's join check found different: with a join-refused report only, and never without.
  let mismatches = null;
  if (input.kind === "join-refused") {
    if (!Array.isArray(input.mismatches) || input.mismatches.length === 0 || input.mismatches.length > MAX.mismatches) bad(`mismatches must be a list of 1 to ${MAX.mismatches}.`);
    else {
      mismatches = [];
      input.mismatches.forEach((m, i) => {
        if (!m || typeof m !== "object" || Array.isArray(m)) return bad(`mismatches[${i}] must be an object.`);
        for (const key of Object.keys(m)) if (key !== "id" && key !== "server" && key !== "client") bad(`Unknown field "${short(key)}" in mismatches[${i}].`);
        mismatches.push({
          id: text(m.id, MAX.idLength, ID, `mismatches[${i}].id`, bad, false),
          server: text(m.server, MAX.versionLength, VERSION, `mismatches[${i}].server`, bad, true),
          client: text(m.client, MAX.versionLength, VERSION, `mismatches[${i}].client`, bad, true),
        });
      });
    }
  } else if (input.mismatches != null) bad("mismatches is only sent with a join-refused report.");

  // Which Live Server it is from. Its key is checked by the caller.
  let live = null;
  if (input.live != null) {
    live = liveMark(input.live);
    if (!live) bad("live is not allowed.");
  }

  if (problems.length) return { problems: problems.slice(0, 10) };
  return { report: { live, kind: input.kind, reason, signature, exitCode: input.exitCode, sessionSeconds: input.sessionSeconds, peakPlayers, mismatches, versions, mods } };
}

/** Answers a /reports request. `who` is the sender's salted IP hash, used for the rate limits only. */
export async function handleReports(request, env, url, who, reply) {
  const db = env.REPORTS;
  if (!db) return reply(503, { error: "Reports are not set up on this server." });

  if (url.pathname === "/reports/live") return handleLive(request, env, reply);
  // A Live Server's limits are its own: it may share its address with the maintainer's PC.
  const live = await hasLiveKey(request, env);
  if (live) who = "live";
  if (url.pathname === "/reports/summary") {
    if (request.method !== "GET") return reply(405, { error: "Use GET." }, { Allow: "GET" });
    const days = Math.min(365, Math.max(1, Number.parseInt(url.searchParams.get("days") ?? "30", 10) || 30));
    return reply(200, await summary(db, days, url.searchParams.get("all") === "1"));
  }
  if (url.pathname === "/reports/public") {
    if (request.method !== "GET") return reply(405, { error: "Use GET." }, { Allow: "GET" });
    return publicStats(request, db, reply);
  }
  if (url.pathname === "/reports/bundles") {
    if (request.method === "GET") return listBundles(request, env, url, reply);
    if (request.method === "POST") return uploadBundle(request, env, who, null, reply);
    return reply(405, { error: "Use GET or POST." }, { Allow: "GET, POST" });
  }
  const bundle = /^\/reports\/([^/]+)\/bundle$/.exec(url.pathname);
  if (bundle) {
    const id = bundle[1];
    if (!BUNDLE_ID.test(id)) return reply(404, { error: "No such report." });
    if (request.method === "GET") return downloadBundle(request, env, id, reply);
    if (request.method === "POST") return uploadBundle(request, env, who, id, reply);
    return reply(405, { error: "Use GET or POST." }, { Allow: "GET, POST" });
  }
  if (url.pathname !== "/reports") return reply(404, { error: "Not found." });
  if (request.method !== "POST") return reply(405, { error: "Use POST." }, { Allow: "POST" });
  if (!(request.headers.get("Content-Type") || "").toLowerCase().startsWith("application/json")) return reply(415, { error: "Send JSON." });
  const raw = await request.text();
  if (new TextEncoder().encode(raw).length > MAX.bytes) return reply(413, { error: "The report is too large." });
  let input;
  try { input = JSON.parse(raw); } catch { return reply(400, { error: "The request is not valid JSON." }); }

  const checked = validateReport(input);
  if (checked.problems) return reply(422, { error: "The report was refused.", problems: checked.problems });
  if (checked.report.live && !live) return reply(403, { error: "Not allowed." });
  const busy = await overLimit(env, who, LIMITS, "report");
  if (busy) return reply(429, { error: busy }, { "Retry-After": "3600" });

  const r = checked.report;
  const day = today();
  const modSet = await hash(r.mods.map((m) => `${m.id}@${m.version ?? ""}`).join("\n"));
  if (r.kind === "clean") {
    await (r.live ? storeLiveClean(db, day, r) : storeClean(db, day, modSet, r));
    return reply(201, { stored: true });
  }
  const sigHash = r.signature ? await hash([r.signature.type, ...r.signature.frames].join("\n")) : null;
  const row = await db.prepare(`INSERT INTO reports (received, kind, reason, sig_type, sig_frames, sig_hash, exit_code, session_seconds,
      modderlords, coop, game, mod_set, mod_count) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?) RETURNING id`)
    .bind(day, r.kind, r.reason, r.signature?.type ?? null, r.signature ? JSON.stringify(r.signature.frames) : null, sigHash,
      r.exitCode, r.sessionSeconds, r.versions.modderLords, r.versions.coop, r.versions.game, modSet, r.mods.length).first();
  if (r.live) await db.prepare("INSERT INTO live_reports (report_id, server, revision) VALUES (?, ?, ?)").bind(row.id, r.live.server, r.live.revision).run();
  if (r.mods.length) {
    const insert = "INSERT INTO report_mods (report_id, position, mod_id, version) VALUES (?, ?, ?, ?)";
    await db.batch(r.mods.map((m, i) => db.prepare(insert).bind(row.id, i, m.id, m.version)));
  }
  if (r.mismatches?.length) {
    const insert = "INSERT INTO report_mismatches (report_id, position, mod_id, server_version, client_version) VALUES (?, ?, ?, ?, ?)";
    await db.batch(r.mismatches.map((m, i) => db.prepare(insert).bind(row.id, i, m.id, m.server, m.client)));
  }
  if (!BUNDLE_KINDS.includes(r.kind)) return reply(201, { stored: true });
  // The id the app attaches the logs with, if the host says Yes. Random, so it says nothing and cannot be guessed.
  const id = bundleId();
  await db.prepare("INSERT INTO report_bundles (id, report_id, received) VALUES (?, ?, ?)").bind(id, row.id, day).run();
  return reply(201, { stored: true, id });
}

/**
 * One more clean session for this day, mod set and versions. The mod set's list is written the first time it is seen,
 * so the per-mod crash rates can count clean sessions without a row per session.
 */
async function storeClean(db, day, modSet, r) {
  const known = await db.prepare("SELECT 1 AS known FROM mod_sets WHERE mod_set = ?").bind(modSet).first();
  if (!known) {
    const insert = "INSERT OR IGNORE INTO mod_set_mods (mod_set, position, mod_id, version) VALUES (?, ?, ?, ?)";
    await db.batch([
      db.prepare("INSERT OR IGNORE INTO mod_sets (mod_set, mod_count) VALUES (?, ?)").bind(modSet, r.mods.length),
      ...r.mods.map((m, i) => db.prepare(insert).bind(modSet, i, m.id, m.version)),
    ]);
  }
  // Versions are '' rather than NULL here: NULLs never collide in a primary key, so they would not add up.
  await db.prepare(`INSERT INTO clean_sessions (day, mod_set, modderlords, coop, game, sessions, seconds, peak_players)
      VALUES (?, ?, ?, ?, ?, 1, ?, ?)
      ON CONFLICT (day, mod_set, modderlords, coop, game) DO UPDATE SET sessions = sessions + 1, seconds = seconds + excluded.seconds,
        peak_players = MAX(COALESCE(peak_players, 0), COALESCE(excluded.peak_players, 0))`)
    .bind(day, modSet, r.versions.modderLords ?? "", r.versions.coop ?? "", r.versions.game ?? "", r.sessionSeconds, r.peakPlayers).run();
}

/** One more clean session of a Live Server's revision. Kept apart from clean_sessions, which hosts' crash rates count. */
async function storeLiveClean(db, day, r) {
  await db.prepare(`INSERT INTO live_sessions (day, server, revision, sessions, seconds, peak_players) VALUES (?, ?, ?, 1, ?, ?)
      ON CONFLICT (day, server, revision) DO UPDATE SET sessions = sessions + 1, seconds = seconds + excluded.seconds,
        peak_players = MAX(COALESCE(peak_players, 0), COALESCE(excluded.peak_players, 0))`)
    .bind(day, r.live.server, r.live.revision, r.sessionSeconds, r.peakPlayers).run();
}

/** Leaves Live Servers' reports out of a query over reports r. */
const HOSTS = "NOT EXISTS (SELECT 1 FROM live_reports l WHERE l.report_id = r.id)";

async function summary(db, days, all) {
  const since = new Date(Date.now() - days * 86400 * 1000).toISOString().slice(0, 10);
  const hide = all ? "" : `AND m.mod_id NOT IN (${OFFICIAL.map(() => "?").join(", ")})`;
  const hidden = all ? [] : OFFICIAL;
  const kinds = `SUM(r.kind = 'crash') AS crash, SUM(r.kind = 'desync') AS desync, SUM(r.kind = 'failed-start') AS failedStart,
      SUM(r.kind = 'game-crash') AS gameCrash, SUM(r.kind = 'join-refused') AS joinRefused`;

  const totals = await db.prepare(`SELECT COUNT(*) AS reports, ${kinds} FROM reports r WHERE r.received >= ? AND ${HOSTS}`).bind(since).first();
  const cleanTotal = await db.prepare("SELECT SUM(sessions) AS clean FROM clean_sessions WHERE day >= ?").bind(since).first();
  const mods = await db.prepare(`SELECT m.mod_id AS id, m.version, COUNT(*) AS reports, ${kinds}
      FROM report_mods m JOIN reports r ON r.id = m.report_id WHERE r.received >= ? AND ${HOSTS} ${hide}
      GROUP BY m.mod_id, m.version`).bind(since, ...hidden).all();
  const cleanMods = await db.prepare(`SELECT m.mod_id AS id, m.version, SUM(c.sessions) AS clean
      FROM clean_sessions c JOIN mod_set_mods m ON m.mod_set = c.mod_set WHERE c.day >= ? ${hide}
      GROUP BY m.mod_id, m.version`).bind(since, ...hidden).all();
  const signatures = await db.prepare(`SELECT r.sig_hash AS hash, r.sig_type AS type, r.sig_frames AS frames, COUNT(*) AS reports, ${kinds}
      FROM reports r WHERE r.received >= ? AND ${HOSTS} AND r.sig_hash IS NOT NULL
      GROUP BY r.sig_hash ORDER BY reports DESC LIMIT 50`).bind(since).all();
  const sets = await db.prepare(`SELECT r.mod_set AS modSet, MAX(r.mod_count) AS mods, COUNT(*) AS reports, ${kinds}
      FROM reports r WHERE r.received >= ? AND ${HOSTS} GROUP BY r.mod_set`).bind(since).all();
  const cleanSets = await db.prepare(`SELECT c.mod_set AS modSet, s.mod_count AS mods, SUM(c.sessions) AS clean
      FROM clean_sessions c LEFT JOIN mod_sets s ON s.mod_set = c.mod_set WHERE c.day >= ? GROUP BY c.mod_set`).bind(since).all();
  const mismatches = await db.prepare(`SELECT x.mod_id AS id, x.server_version AS server, x.client_version AS client, COUNT(*) AS reports
      FROM report_mismatches x JOIN reports r ON r.id = x.report_id WHERE r.received >= ? AND ${HOSTS}
      GROUP BY x.mod_id, x.server_version, x.client_version ORDER BY reports DESC, x.mod_id LIMIT 100`).bind(since).all();
  const versions = await db.prepare(`SELECT r.coop, r.game, COUNT(*) AS reports, ${kinds}
      FROM reports r WHERE r.received >= ? AND ${HOSTS} GROUP BY r.coop, r.game`).bind(since).all();
  const cleanVersions = await db.prepare(`SELECT NULLIF(coop, '') AS coop, NULLIF(game, '') AS game, SUM(sessions) AS clean
      FROM clean_sessions WHERE day >= ? GROUP BY coop, game`).bind(since).all();

  const counts = (x) => ({
    reports: Number(x.reports) || 0, crash: Number(x.crash) || 0, desync: Number(x.desync) || 0, failedStart: Number(x.failedStart) || 0,
    gameCrash: Number(x.gameCrash) || 0, joinRefused: Number(x.joinRefused) || 0,
  });
  // The server's reports (crash, desync, failed start) per clean session; null until there is one to divide by.
  // Players' game crashes and refused joins are counted beside them, not in the rate: a clean session is a server's.
  const withRate = (x) => ({ ...x, rate: x.clean > 0 ? Math.round(((x.crash + x.desync + x.failedStart) / x.clean) * 1000) / 1000 : null });
  const order = (a, b) => b.reports - a.reports || b.clean - a.clean;
  return {
    since,
    days,
    totals: withRate({ ...counts(totals ?? {}), clean: Number(cleanTotal?.clean) || 0 }),
    mods: merge(mods.results, cleanMods.results, (m) => `${m.id}\n${m.version ?? ""}`, (m) => ({ id: m.id, version: m.version ?? null }))
      .map(withRate).sort((a, b) => order(a, b) || a.id.localeCompare(b.id)).slice(0, 200),
    signatures: signatures.results.map((s) => ({ hash: s.hash, type: s.type, frames: JSON.parse(s.frames ?? "[]"), ...counts(s) })),
    modSets: merge(sets.results, cleanSets.results, (s) => s.modSet, (s) => ({ modSet: s.modSet, mods: Number(s.mods) || 0 }))
      .map(withRate).sort(order).slice(0, 20),
    mismatches: mismatches.results.map((m) => ({ id: m.id, server: m.server ?? null, client: m.client ?? null, reports: Number(m.reports) || 0 })),
    versions: merge(versions.results, cleanVersions.results, (v) => `${v.coop ?? ""}\n${v.game ?? ""}`, (v) => ({ coop: v.coop ?? null, game: v.game ?? null }))
      .map(withRate).sort(order).slice(0, 50),
  };

  /** Report counts and clean-session counts for the same keys, as one list. */
  function merge(reported, cleaned, key, head) {
    const byKey = new Map();
    for (const x of reported) byKey.set(key(x), { ...head(x), ...counts(x), clean: 0 });
    for (const x of cleaned) {
      const k = key(x);
      const row = byKey.get(k) ?? { ...head(x), ...counts({}), clean: 0 };
      row.clean = Number(x.clean) || 0;
      byKey.set(k, row);
    }
    return [...byKey.values()];
  }
}

// ---- public crash counts ------------------------------------------------------------------------------

/**
 * What any copy of ModderLords may read: the last PUBLIC_DAYS of servers' crashes and failed starts (not desyncs, not
 * players' game crashes or refused joins), counted per mod and version and per mod set. A mod row says in how many
 * distinct mod sets it crashed (the nearest thing to "how many servers" that stores nothing about servers), how many
 * crashes that was, the clean sessions beside them and the first method of the error seen most. A mod set is its hash
 * only. Nothing here is more than the summary already shows; it is just smaller and cached.
 */
async function publicStats(request, db, reply) {
  const cache = globalThis.caches?.default;
  const key = new Request(new URL("/reports/public", request.url).toString(), { method: "GET" });
  const hit = cache ? await cache.match(key) : null;
  if (hit) return hit;

  const since = new Date(Date.now() - PUBLIC_DAYS * 86400 * 1000).toISOString().slice(0, 10);
  const hide = `AND m.mod_id NOT IN (${OFFICIAL.map(() => "?").join(", ")})`;
  const crashed = "r.kind IN ('crash', 'failed-start')";
  const mods = await db.prepare(`SELECT m.mod_id AS id, m.version, COUNT(DISTINCT r.mod_set) AS modSets, COUNT(*) AS crashes
      FROM report_mods m JOIN reports r ON r.id = m.report_id WHERE r.received >= ? AND ${HOSTS} AND ${crashed} ${hide}
      GROUP BY m.mod_id, m.version`).bind(since, ...OFFICIAL).all();
  const cleanMods = await db.prepare(`SELECT m.mod_id AS id, m.version, SUM(c.sessions) AS clean
      FROM clean_sessions c JOIN mod_set_mods m ON m.mod_set = c.mod_set WHERE c.day >= ? ${hide}
      GROUP BY m.mod_id, m.version`).bind(since, ...OFFICIAL).all();
  const sigs = await db.prepare(`SELECT m.mod_id AS id, m.version, r.sig_type AS type, r.sig_frames AS frames, COUNT(*) AS n
      FROM report_mods m JOIN reports r ON r.id = m.report_id WHERE r.received >= ? AND ${HOSTS} AND ${crashed} AND r.sig_hash IS NOT NULL ${hide}
      GROUP BY m.mod_id, m.version, r.sig_hash`).bind(since, ...OFFICIAL).all();
  const sets = await db.prepare(`SELECT r.mod_set AS modSet, COUNT(*) AS crashes FROM reports r WHERE r.received >= ? AND ${HOSTS} AND ${crashed}
      GROUP BY r.mod_set`).bind(since).all();
  const cleanSets = await db.prepare("SELECT mod_set AS modSet, SUM(sessions) AS clean FROM clean_sessions WHERE day >= ? GROUP BY mod_set").bind(since).all();
  const totals = await db.prepare(`SELECT COUNT(*) AS crashes FROM reports r WHERE r.received >= ? AND ${HOSTS} AND ${crashed}`).bind(since).first();
  const cleanTotal = await db.prepare("SELECT SUM(sessions) AS clean FROM clean_sessions WHERE day >= ?").bind(since).first();

  const modKey = (x) => `${x.id}\n${x.version ?? ""}`;
  const cleanByMod = new Map(cleanMods.results.map((x) => [modKey(x), Number(x.clean) || 0]));
  const top = new Map();
  for (const s of sigs.results) {
    const k = modKey(s);
    const best = top.get(k);
    if (!best || s.n > best.n || (s.n === best.n && (s.type ?? "") < (best.type ?? ""))) top.set(k, s);
  }
  const rate = (crashes, clean) => (clean > 0 ? Math.round((crashes / clean) * 1000) / 1000 : null);
  const cleanBySet = new Map(cleanSets.results.map((x) => [x.modSet, Number(x.clean) || 0]));
  const crashes = Number(totals?.crashes) || 0;
  const clean = Number(cleanTotal?.clean) || 0;
  const body = {
    since,
    days: PUBLIC_DAYS,
    totals: { crashes, clean, rate: rate(crashes, clean) },
    mods: mods.results.map((m) => {
      const k = modKey(m);
      const c = Number(m.crashes) || 0;
      const s = top.get(k);
      const frames = s ? JSON.parse(s.frames ?? "[]") : [];
      return {
        id: m.id, version: m.version ?? null, modSets: Number(m.modSets) || 0, crashes: c, clean: cleanByMod.get(k) ?? 0,
        rate: rate(c, cleanByMod.get(k) ?? 0), top: s ? { type: s.type ?? null, frame: frames[0] ?? null } : null,
      };
    }).sort((a, b) => b.modSets - a.modSets || b.crashes - a.crashes || a.id.localeCompare(b.id)).slice(0, PUBLIC_MAX.mods),
    modSets: sets.results.map((s) => {
      const c = Number(s.crashes) || 0;
      const n = cleanBySet.get(s.modSet) ?? 0;
      return { modSet: s.modSet, crashes: c, clean: n, rate: rate(c, n) };
    }).sort((a, b) => b.crashes - a.crashes || a.modSet.localeCompare(b.modSet)).slice(0, PUBLIC_MAX.modSets),
  };
  const response = reply(200, body, { "Cache-Control": `public, max-age=${PUBLIC_CACHE_SECONDS}` });
  if (cache) await cache.put(key, response.clone());
  return response;
}

// ---- logs on request ----------------------------------------------------------------------------------

/** Stores a ZIP, for a report (`id`) or on its own (`id` null). Never without the app's per-event Yes. */
async function uploadBundle(request, env, who, id, reply) {
  const bucket = env.BUNDLES;
  if (!bucket) return reply(503, { error: "Log uploads are not set up on this server." });
  if ((request.headers.get("Content-Type") || "").toLowerCase() !== "application/zip") return reply(415, { error: "Send a ZIP (application/zip)." });
  const declared = Number(request.headers.get("Content-Length"));
  if (declared > MAX.bundleBytes) return reply(413, { error: tooLarge() });
  const body = new Uint8Array(await request.arrayBuffer());
  if (body.length > MAX.bundleBytes) return reply(413, { error: tooLarge() });
  if (body.length < 22 || body[0] !== 0x50 || body[1] !== 0x4b || body[2] !== 0x03 || body[3] !== 0x04) return reply(400, { error: "That is not a ZIP." });

  const db = env.REPORTS;
  const day = today();
  let reportId = null;
  if (id) {
    const row = await db.prepare("SELECT report_id, received, bytes FROM report_bundles WHERE id = ?").bind(id).first();
    if (!row || row.report_id == null) return reply(404, { error: "No such report." });
    if (row.bytes != null) return reply(409, { error: "The logs for this report were already sent." });
    if (row.received < daysAgo(ATTACH_DAYS)) return reply(410, { error: "This report is too old to add logs to." });
    reportId = row.report_id;
  }
  const busy = await overLimit(env, who, BUNDLE_LIMITS, "bundle");
  if (busy) return reply(429, { error: busy }, { "Retry-After": "3600" });

  const key = id ?? bundleId();
  // Logs a person chose to send keep the time they came. A crash's logs keep only the day, like its report: the app's
  // README promises that. Both compare as text with a day, so a row's age is worked out the same way.
  const uploaded = id ? day : new Date().toISOString().slice(0, 19) + "Z";
  await bucket.put(objectKey(key), body, { httpMetadata: { contentType: "application/zip" }, customMetadata: { uploaded } });
  if (id) await db.prepare("UPDATE report_bundles SET bytes = ?, uploaded = ? WHERE id = ?").bind(body.length, day, id).run();
  else await db.prepare("INSERT INTO report_bundles (id, report_id, received, bytes, uploaded) VALUES (?, NULL, ?, ?, ?)").bind(key, day, body.length, uploaded).run();
  // A summary for the dashboard. Best effort: an upload never fails because its ZIP could not be read.
  const summary = await summarize(body);
  if (summary) {
    await db.prepare("INSERT OR REPLACE INTO bundle_summaries (id, summary) VALUES (?, ?)").bind(key, JSON.stringify(summary)).run()
      .catch(() => {});
  }
  if (!id) await flagDiscord(env, handSentLine(key, uploaded, summary), DASHBOARD_BUNDLES);
  return reply(201, { id: key, report: reportId != null });
}

/**
 * The Discord line for logs a person sent with "I have a problem". Senders are told only the maintainer can read them
 * and that they are deleted after 30 days, so nothing they wrote goes in it, only that they wrote something. The ZIP's
 * contents come from a stranger, so its mode and version are used only when they look like one. <t:N:f> is Discord's
 * own markup: each reader sees the time in their own time zone.
 */
function handSentLine(id, uploaded, summary) {
  const mode = { Host: "a host", Player: "a player" }[summary?.mode] ?? "someone";
  const version = /^\d{1,4}(\.\d{1,5}){1,3}$/.test(summary?.modderLords ?? "") ? ` on ModderLords ${summary.modderLords}` : "";
  const sent = `<t:${Math.floor(Date.parse(uploaded) / 1000)}:f>`;
  return `Problem report from ${mode}${version}: \`${id}\`, sent ${sent}${summary?.description ? ", with a description" : ""}`;
}

/** The maintainer's list of stored ZIPs. Deletes what is past BUNDLE_DAYS, and ids that never got their logs. */
async function listBundles(request, env, url, reply) {
  if (!isAdmin(request, env)) return reply(403, { error: "Not allowed." });
  const db = env.REPORTS;
  await prune(env);
  const sig = url.searchParams.get("sig");
  const filter = sig ? "AND r.sig_hash = ?" : "";
  const rows = await db.prepare(`SELECT b.id, b.uploaded, b.bytes, r.kind, r.reason, r.sig_hash AS sigHash, r.sig_type AS sigType, r.sig_frames AS sigFrames,
      r.modderlords, r.coop, r.game, r.mod_set AS modSet, r.mod_count AS mods
      FROM report_bundles b LEFT JOIN reports r ON r.id = b.report_id
      WHERE b.bytes IS NOT NULL ${filter} ORDER BY b.uploaded DESC, b.rowid DESC LIMIT 500`).bind(...(sig ? [sig] : [])).all();
  return reply(200, {
    keptDays: BUNDLE_DAYS,
    bundles: rows.results.map((b) => ({
      id: b.id,
      uploaded: b.uploaded,
      bytes: b.bytes,
      report: b.kind == null ? null : {
        kind: b.kind, reason: b.reason, signature: b.sigHash ? { hash: b.sigHash, type: b.sigType, frames: JSON.parse(b.sigFrames ?? "[]") } : null,
        versions: { modderLords: b.modderlords, coop: b.coop, game: b.game }, modSet: b.modSet, mods: b.mods,
      },
    })),
  });
}

async function downloadBundle(request, env, id, reply) {
  if (!isAdmin(request, env)) return reply(403, { error: "Not allowed." });
  if (!env.BUNDLES) return reply(503, { error: "Log uploads are not set up on this server." });
  const row = await env.REPORTS.prepare("SELECT uploaded FROM report_bundles WHERE id = ? AND bytes IS NOT NULL").bind(id).first();
  if (!row || row.uploaded < daysAgo(BUNDLE_DAYS)) return reply(404, { error: "No logs for that id (or they are past 30 days)." });
  const object = await env.BUNDLES.get(objectKey(id));
  if (!object) return reply(404, { error: "No logs for that id (or they are past 30 days)." });
  return new Response(object.body, {
    status: 200,
    headers: { "Content-Type": "application/zip", "Content-Disposition": `attachment; filename="modderlords-${id}.zip"`, "Cache-Control": "no-store" },
  });
}

/** Deletes ZIPs past BUNDLE_DAYS, in case the lifecycle rule is missing, and ids whose logs never came. */
async function prune(env) {
  const db = env.REPORTS;
  const old = await db.prepare("SELECT id FROM report_bundles WHERE bytes IS NOT NULL AND uploaded < ? LIMIT 1000").bind(daysAgo(BUNDLE_DAYS)).all();
  if (old.results.length) {
    if (env.BUNDLES) await env.BUNDLES.delete(old.results.map((r) => objectKey(r.id)));
    await db.batch(old.results.flatMap((r) => [db.prepare("DELETE FROM bundle_summaries WHERE id = ?").bind(r.id),
      db.prepare("DELETE FROM report_bundles WHERE id = ?").bind(r.id)]));
  }
  await db.prepare("DELETE FROM report_bundles WHERE bytes IS NULL AND received < ?").bind(daysAgo(ATTACH_DAYS + 1)).run();
}

/** The same check as the suggestions' hide: Authorization: Bearer <ADMIN_TOKEN>. */
function isAdmin(request, env) {
  const auth = request.headers.get("Authorization") || "";
  return Boolean(env.ADMIN_TOKEN) && auth === `Bearer ${env.ADMIN_TOKEN}`;
}

/** Where the maintainer reads sent logs; signed in only (worker/report-dashboard). */
const DASHBOARD_BUNDLES = "https://modderlords-report-dashboard.modderlords.workers.dev/bundles";
const objectKey = (id) => `bundles/${id}.zip`;
const tooLarge = () => `The logs are larger than ${MAX.bundleBytes / (1024 * 1024)} MB.`;

function bundleId() {
  const bytes = crypto.getRandomValues(new Uint8Array(10));
  let bits = 0, value = 0, out = "";
  for (const b of bytes) {
    value = (value << 8) | b;
    bits += 8;
    while (bits >= 5) { out += ALPHABET[(value >>> (bits - 5)) & 31]; bits -= 5; }
  }
  return out.match(/.{4}/g).join("-");
}

// ---- helpers --------------------------------------------------------------------------------------------

const today = () => new Date().toISOString().slice(0, 10);
const daysAgo = (n) => new Date(Date.now() - n * 86400 * 1000).toISOString().slice(0, 10);

/** The value, or null when it is optional and missing; a problem when it breaks the rules. Control characters never pass. */
function text(value, max, pattern, name, bad, optional) {
  if (value == null || value === "") {
    if (!optional) bad(`${name} is required.`);
    return null;
  }
  if (typeof value !== "string" || value.length > max || !pattern.test(value)) { bad(`${name} is not allowed (at most ${max} characters, no paths or free text).`); return null; }
  return value;
}

const short = (s) => String(s).slice(0, 40).replace(/[^\w.-]/g, "?");

/** Null when the sender may go ahead, otherwise why not. Counts the request when it is allowed (KV, like the intake). */
async function overLimit(env, who, limits, prefix) {
  const now = new Date().toISOString();
  const keys = limits.map((l) => ({
    ...l,
    key: l.scope === "h" ? `${prefix}:h:${now.slice(0, 13)}:${who}` : l.scope === "d" ? `${prefix}:d:${now.slice(0, 10)}:${who}` : `${prefix}:d:${now.slice(0, 10)}:all`,
    ttl: l.scope === "h" ? 3600 * 2 : 86400 * 2,
  }));
  const counts = await Promise.all(keys.map((k) => env.LIMITS.get(k.key).then((v) => Number(v) || 0)));
  const hit = keys.find((k, i) => counts[i] >= k.max);
  if (hit) return hit.why;
  await Promise.all(keys.map((k, i) => env.LIMITS.put(k.key, String(counts[i] + 1), { expirationTtl: k.ttl })));
  return null;
}

async function hash(text) {
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text));
  return [...new Uint8Array(digest)].slice(0, 8).map((b) => b.toString(16).padStart(2, "0")).join("");
}
