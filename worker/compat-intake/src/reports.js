// Automatic crash and desync reports from servers ModderLords hosts, so we learn which mods and mod sets break
// without anyone having to submit anything. The host can turn them off on the Server tab ("Send crash and desync
// reports"); ModderLords' ServerReport (src/ModderLords.Core/Reports) builds what arrives here.
//
// Storage is the D1 database bound as REPORTS (reports-schema.sql). PRIVACY: a report holds only the mod list (ids,
// versions, load order), the ModderLords, Coop and game versions, the kind of event, an exception type with a few
// method names, the exit code and how long the server ran. No IP, no sender hash, no names, no paths, no log text:
// the rate limits count a salted IP hash in KV, which expires on its own, and nothing ties a stored report to who sent
// it. The day it arrived is stored, not the time. Anything the app should never send is refused rather than trimmed.
//
//   POST /reports           one report (the shape below); 201 when stored
//   GET  /reports/summary   counts per mod and version, per signature and per mod set; ?days=N (1-365, default 30),
//                           ?all=1 to include the game's own modules and Coop

export const SCHEMA = 1;
export const KINDS = ["crash", "desync", "failed-start"];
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
};
/** Modules every server runs; left out of the summary unless ?all=1, since they would top every list. */
export const OFFICIAL = ["Native", "SandBoxCore", "Sandbox", "StoryMode", "CustomBattle", "BirthAndDeath", "NavalDLC", "Multiplayer", "Coop", "DedicatedCustomServerHelper"];

const LIMITS = [
  { scope: "h", max: 10, why: "Too many reports from here in the last hour." },
  { scope: "d", max: 40, why: "Too many reports from here today." },
  { scope: "all", max: 5000, why: "Reports are busy today." },
];

const TOP = new Set(["schema", "kind", "reason", "signature", "exitCode", "sessionSeconds", "versions", "mods"]);
const VERSIONS = new Set(["modderLords", "coop", "game"]);
const ID = /^[\p{L}\p{N}_.\-+ ()'&]+$/u;
const VERSION = /^[A-Za-z0-9_.\-+ ]*$/;
const TYPE = /^[A-Za-z_][A-Za-z0-9_.`+]*$/;
// A method as a stack frame names it: identifiers, generic and array brackets, parameter lists. No ':' or '\', so no
// drive letter or path can get through, and no quotes, so no message text either.
const FRAME = /^[A-Za-z0-9_.`+<>\[\](), &*|$-]+$/;
const REASON = /^[A-Za-z0-9_.,:()\-+ ]+$/;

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
  const reason = text(input.reason, MAX.reasonLength, REASON, "reason", bad, true);
  if (!Number.isInteger(input.exitCode) || input.exitCode < -2147483648 || input.exitCode > 2147483647) bad("exitCode must be a 32-bit integer.");
  if (!Number.isInteger(input.sessionSeconds) || input.sessionSeconds < 0 || input.sessionSeconds > MAX.sessionSeconds) bad("sessionSeconds is out of range.");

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

  if (problems.length) return { problems: problems.slice(0, 10) };
  return { report: { kind: input.kind, reason, signature, exitCode: input.exitCode, sessionSeconds: input.sessionSeconds, versions, mods } };
}

/** Answers a /reports request. `who` is the sender's salted IP hash, used for the rate limits only. */
export async function handleReports(request, env, url, who, reply) {
  const db = env.REPORTS;
  if (!db) return reply(503, { error: "Reports are not set up on this server." });

  if (url.pathname === "/reports/summary") {
    if (request.method !== "GET") return reply(405, { error: "Use GET." }, { Allow: "GET" });
    const days = Math.min(365, Math.max(1, Number.parseInt(url.searchParams.get("days") ?? "30", 10) || 30));
    return reply(200, await summary(db, days, url.searchParams.get("all") === "1"));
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
  const busy = await overLimit(env, who);
  if (busy) return reply(429, { error: busy }, { "Retry-After": "3600" });

  const r = checked.report;
  const day = new Date().toISOString().slice(0, 10);
  const modSet = await hash(r.mods.map((m) => `${m.id}@${m.version ?? ""}`).join("\n"));
  const sigHash = r.signature ? await hash([r.signature.type, ...r.signature.frames].join("\n")) : null;
  const row = await db.prepare(`INSERT INTO reports (received, kind, reason, sig_type, sig_frames, sig_hash, exit_code, session_seconds,
      modderlords, coop, game, mod_set, mod_count) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?) RETURNING id`)
    .bind(day, r.kind, r.reason, r.signature?.type ?? null, r.signature ? JSON.stringify(r.signature.frames) : null, sigHash,
      r.exitCode, r.sessionSeconds, r.versions.modderLords, r.versions.coop, r.versions.game, modSet, r.mods.length).first();
  if (r.mods.length) {
    const insert = "INSERT INTO report_mods (report_id, position, mod_id, version) VALUES (?, ?, ?, ?)";
    await db.batch(r.mods.map((m, i) => db.prepare(insert).bind(row.id, i, m.id, m.version)));
  }
  return reply(201, { stored: true });
}

async function summary(db, days, all) {
  const since = new Date(Date.now() - days * 86400 * 1000).toISOString().slice(0, 10);
  const hide = all ? "" : `AND m.mod_id NOT IN (${OFFICIAL.map(() => "?").join(", ")})`;
  const hidden = all ? [] : OFFICIAL;
  const kinds = `SUM(r.kind = 'crash') AS crash, SUM(r.kind = 'desync') AS desync, SUM(r.kind = 'failed-start') AS failedStart`;

  const totals = await db.prepare(`SELECT COUNT(*) AS reports, ${kinds} FROM reports r WHERE r.received >= ?`).bind(since).first();
  const mods = await db.prepare(`SELECT m.mod_id AS id, m.version, COUNT(*) AS reports, ${kinds}
      FROM report_mods m JOIN reports r ON r.id = m.report_id WHERE r.received >= ? ${hide}
      GROUP BY m.mod_id, m.version ORDER BY reports DESC, m.mod_id LIMIT 200`).bind(since, ...hidden).all();
  const signatures = await db.prepare(`SELECT r.sig_type AS type, r.sig_frames AS frames, COUNT(*) AS reports, ${kinds}
      FROM reports r WHERE r.received >= ? AND r.sig_hash IS NOT NULL
      GROUP BY r.sig_hash ORDER BY reports DESC LIMIT 50`).bind(since).all();
  const sets = await db.prepare(`SELECT r.mod_set AS modSet, MAX(r.mod_count) AS mods, COUNT(*) AS reports, ${kinds}
      FROM reports r WHERE r.received >= ? GROUP BY r.mod_set ORDER BY reports DESC LIMIT 20`).bind(since).all();
  const versions = await db.prepare(`SELECT r.coop, r.game, COUNT(*) AS reports, ${kinds}
      FROM reports r WHERE r.received >= ? GROUP BY r.coop, r.game ORDER BY reports DESC LIMIT 50`).bind(since).all();

  const counts = (x) => ({ reports: Number(x.reports) || 0, crash: Number(x.crash) || 0, desync: Number(x.desync) || 0, failedStart: Number(x.failedStart) || 0 });
  return {
    since,
    days,
    totals: counts(totals ?? {}),
    mods: mods.results.map((m) => ({ id: m.id, version: m.version, ...counts(m) })),
    signatures: signatures.results.map((s) => ({ type: s.type, frames: JSON.parse(s.frames ?? "[]"), ...counts(s) })),
    modSets: sets.results.map((s) => ({ modSet: s.modSet, mods: Number(s.mods), ...counts(s) })),
    versions: versions.results.map((v) => ({ coop: v.coop, game: v.game, ...counts(v) })),
  };
}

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

/** Null when the sender may go ahead, otherwise why not. Counts the report when it is allowed (KV, like the intake). */
async function overLimit(env, who) {
  const now = new Date().toISOString();
  const keys = LIMITS.map((l) => ({
    ...l,
    key: l.scope === "h" ? `report:h:${now.slice(0, 13)}:${who}` : l.scope === "d" ? `report:d:${now.slice(0, 10)}:${who}` : `report:d:${now.slice(0, 10)}:all`,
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
