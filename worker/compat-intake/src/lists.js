// Share codes for mod lists: the app's Share tab posts the list it would export and gets back a short code such as
// ML-7KQ2XD; a player types the code into Import and gets the same list back.
//
// Storage is the D1 table shared_lists (lists-schema.sql), in the database bound as LISTS. Nothing about the sender
// is stored with a list. A list is deleted 90 days after it was last read. Sending is rate-limited per sender (the
// salted IP hash the other routes use) and overall; reading is limited per sender, so codes cannot be walked.
//
//   POST /lists          a ModListFile as the app writes it (PascalCase)  -> 201 { "code": "ML-XXXXXX" }
//   GET  /lists/<code>   -> 200 the list, or 404
//
// The list is re-written from the fields below, each checked; anything else is refused, not passed on. The app's
// SharedListClient (src/ModderLords.Core/Export) is the other side.

export const MAX_BYTES = 64 * 1024;
export const MAX_MODS = 400;
export const KEEP_DAYS = 90;
export const ROLES = ["Run", "DependencyOnly", "AsShipped", "ClientOptional"];
const CODE_LENGTH = 6;
const ALPHABET = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

const LIMITS = {
  share: [
    { scope: "h", max: 10, why: "Too many lists shared from here in the last hour. Try again later." },
    { scope: "d", max: 30, why: "Too many lists shared from here today. Try again tomorrow." },
    { scope: "all", max: 2000, why: "Sharing is busy today. Try again tomorrow, or send the exported file instead." },
  ],
  read: [
    { scope: "h", max: 120, why: "Too many share codes looked up from here in the last hour. Try again later." },
  ],
};

// The same character rules as reports: module ids may hold letters, digits and a little punctuation, never a path.
const ID = /^[\p{L}\p{N}_.\-+ ()'&]+$/u;
const VERSION = /^[A-Za-z0-9_.\-+ ]*$/;
const FOLDER = /^[\p{L}\p{N}_.\-+ ()'&]+$/u;
const TOP = new Set(["FormatVersion", "ExportedBy", "ExportedAt", "Name", "Coop", "Mods", "ClientOfficialModules", "ServerAddress"]);
// Where players join a host's server with Direct IP: a host name or IPv4 address, or a bracketed IPv6 one, and a port.
// The app (ModListFile.IsServerAddress) applies the same rule.
const ADDRESS = /^(?:[A-Za-z0-9](?:[A-Za-z0-9.\-]{0,251}[A-Za-z0-9])?|\[[0-9A-Fa-f:.]{2,45}\]):[0-9]{1,5}$/;
// Read-only properties ModListFile also writes; worked out again from Mods on reading, so dropped here.
const DERIVED = new Set(["CoopPositionUnknown", "ClientOptionalIds"]);
const ENTRY = new Set(["Id", "Version", "Source", "Role", "ServerAuthoritative", "ServerExcludedFolders", "ClientExcludedFolders"]);

/**
 * The list as it will be stored, or { problems } when it breaks a rule. ExportedAt is replaced by the day it was
 * shared, so nothing finer than a day is kept.
 */
export function validateList(input) {
  const problems = [];
  const bad = (p) => { if (problems.length < 20) problems.push(p); };
  if (!input || typeof input !== "object" || Array.isArray(input)) return { problems: ["The list must be a JSON object."] };
  for (const key of Object.keys(input)) if (!TOP.has(key) && !DERIVED.has(key)) bad(`Unknown field "${short(key)}".`);

  const format = input.FormatVersion ?? 1;
  if (format !== 1 && format !== 2) bad("FormatVersion must be 1 or 2.");
  const out = { FormatVersion: format, ExportedBy: "ModderLords", ExportedAt: `${today()}T00:00:00+00:00` };
  if (input.Name != null) out.Name = text(input.Name, 80, /^[^\u0000-\u001f\u007f]*$/u, "Name", bad);
  if (input.Coop != null) {
    if (typeof input.Coop !== "object" || Array.isArray(input.Coop)) bad("Coop must be an object.");
    else out.Coop = { Id: text(input.Coop.Id, 100, ID, "Coop.Id", bad), Version: text(input.Coop.Version, 40, VERSION, "Coop.Version", bad, true) };
  }
  if (!Array.isArray(input.Mods) || input.Mods.length === 0) bad("Mods must be a list with at least one mod.");
  else if (input.Mods.length > MAX_MODS) bad(`A list holds at most ${MAX_MODS} mods.`);
  else out.Mods = input.Mods.map((m, i) => entry(m, i, bad));
  if (input.ClientOfficialModules != null) {
    if (!Array.isArray(input.ClientOfficialModules) || input.ClientOfficialModules.length > 50) bad("ClientOfficialModules must be a short list.");
    else out.ClientOfficialModules = input.ClientOfficialModules.map((id, i) => text(id, 100, ID, `ClientOfficialModules[${i}]`, bad));
  }
  if (input.ServerAddress != null) {
    const port = typeof input.ServerAddress === "string" ? Number(input.ServerAddress.slice(input.ServerAddress.lastIndexOf(":") + 1)) : 0;
    if (typeof input.ServerAddress !== "string" || input.ServerAddress.length > 260 || !ADDRESS.test(input.ServerAddress) || port < 1 || port > 65535)
      bad("ServerAddress must be an address and a port, such as 203.0.113.7:4200.");
    else out.ServerAddress = input.ServerAddress;
  }
  return problems.length ? { problems } : { list: out };
}

function entry(m, i, bad) {
  if (!m || typeof m !== "object" || Array.isArray(m)) { bad(`Mods[${i}] must be an object.`); return null; }
  for (const key of Object.keys(m)) if (!ENTRY.has(key)) bad(`Unknown field "Mods[${i}].${short(key)}".`);
  const e = { Id: text(m.Id, 100, ID, `Mods[${i}].Id`, bad), Version: text(m.Version ?? "", 40, VERSION, `Mods[${i}].Version`, bad, true) };
  if (m.Source != null) e.Source = source(m.Source, `Mods[${i}].Source`, bad);
  e.Role = m.Role ?? "Run";
  if (!ROLES.includes(e.Role)) bad(`Mods[${i}].Role must be one of ${ROLES.join(", ")}.`);
  e.ServerAuthoritative = m.ServerAuthoritative === true;
  if (m.ServerAuthoritative != null && typeof m.ServerAuthoritative !== "boolean") bad(`Mods[${i}].ServerAuthoritative must be true or false.`);
  for (const key of ["ServerExcludedFolders", "ClientExcludedFolders"]) {
    if (m[key] == null) continue;
    if (!Array.isArray(m[key]) || m[key].length > 50) bad(`Mods[${i}].${key} must be a short list.`);
    else e[key] = m[key].map((f, j) => text(f, 100, FOLDER, `Mods[${i}].${key}[${j}]`, bad));
  }
  return e;
}

/** Where to get a mod: an https link (a Workshop or Nexus page, a GitHub release), nothing else. */
function source(value, name, bad) {
  if (typeof value !== "string" || value.length > 300) { bad(`${name} must be a link of at most 300 characters.`); return null; }
  let u;
  try { u = new URL(value); } catch { bad(`${name} is not a link.`); return null; }
  if (u.protocol !== "https:" || u.username || u.password) { bad(`${name} must be an https link.`); return null; }
  return u.toString();
}

function text(value, max, pattern, name, bad, allowEmpty = false) {
  if (typeof value !== "string" || (!allowEmpty && value.trim() === "") || value.length > max || !pattern.test(value)) {
    bad(`${name} is missing, too long, or holds characters a mod list never has.`);
    return null;
  }
  return value;
}

/** A code as typed: "ml-7kq2xd", "7KQ2XD", with O for 0 or I and L for 1. Null when it cannot be one. */
export function normalizeCode(text) {
  const raw = String(text ?? "").trim().toUpperCase().replace(/^ML-?/, "").replace(/O/g, "0").replace(/[IL]/g, "1");
  return raw.length === CODE_LENGTH && [...raw].every((c) => ALPHABET.includes(c)) ? raw : null;
}

/** Answers a /lists request. `who` is the sender's salted IP hash. */
export async function handleLists(request, env, url, who, reply) {
  const db = env.LISTS;
  if (!db) return reply(503, { error: "Share codes are not set up on this server." });
  const parts = url.pathname.split("/").filter(Boolean); // ["lists", code?]

  if (parts.length === 1) {
    if (request.method !== "POST") return reply(405, { error: "Use POST." }, { Allow: "POST" });
    if (!(request.headers.get("Content-Type") || "").toLowerCase().startsWith("application/json")) return reply(415, { error: "Send JSON." });
    const raw = await request.text();
    if (new TextEncoder().encode(raw).length > MAX_BYTES) return reply(413, { error: "The list is too large to share." });
    let input;
    try { input = JSON.parse(raw); } catch { return reply(400, { error: "The request is not valid JSON." }); }
    const checked = validateList(input);
    if (checked.problems) return reply(422, { error: "The list was refused.", problems: checked.problems });
    const busy = await overLimit(env, who, "share");
    if (busy) return reply(429, { error: busy }, { "Retry-After": "3600" });

    const day = today();
    await db.prepare("DELETE FROM shared_lists WHERE last_read < ?").bind(cutoff()).run();
    const body = JSON.stringify(checked.list);
    for (let attempt = 0; attempt < 5; attempt++) {
      const code = newCode();
      const done = await db.prepare("INSERT INTO shared_lists (code, body, created, last_read) VALUES (?, ?, ?, ?) ON CONFLICT(code) DO NOTHING")
        .bind(code, body, day, day).run();
      if (changes(done) === 1) return reply(201, { code: `ML-${code}`, keptDays: KEEP_DAYS });
    }
    return reply(503, { error: "No free share code was found. Try again." });
  }

  if (parts.length !== 2) return reply(404, { error: "Not found." });
  if (request.method !== "GET") return reply(405, { error: "Use GET." }, { Allow: "GET" });
  const busy = await overLimit(env, who, "read");
  if (busy) return reply(429, { error: busy }, { "Retry-After": "3600" });
  const code = normalizeCode(decodeURIComponent(parts[1]));
  const row = code && await db.prepare("SELECT body, last_read FROM shared_lists WHERE code = ?").bind(code).first();
  if (!row || row.last_read < cutoff()) return reply(404, { error: "No list has that share code. It may have expired." });
  if (row.last_read !== today()) await db.prepare("UPDATE shared_lists SET last_read = ? WHERE code = ?").bind(today(), code).run();
  return new Response(row.body, { status: 200, headers: { "Content-Type": "application/json" } });
}

function newCode() {
  const bytes = crypto.getRandomValues(new Uint8Array(CODE_LENGTH));
  return [...bytes].map((b) => ALPHABET[b & 31]).join("");
}

const changes = (result) => Number(result?.meta?.changes ?? result?.changes ?? 0);
const today = () => new Date().toISOString().slice(0, 10);
const cutoff = () => new Date(Date.now() - KEEP_DAYS * 86400000).toISOString().slice(0, 10);
const short = (s) => String(s).slice(0, 40);

/** Null when the sender may go ahead, otherwise why not. Counts the action when it is allowed (KV, like the intake). */
async function overLimit(env, who, kind) {
  const now = new Date().toISOString();
  const keys = LIMITS[kind].map((l) => ({
    ...l,
    key: l.scope === "h" ? `lists-${kind}:h:${now.slice(0, 13)}:${who}` : l.scope === "d" ? `lists-${kind}:d:${now.slice(0, 10)}:${who}` : `lists-${kind}:d:${now.slice(0, 10)}:all`,
    ttl: l.scope === "h" ? 3600 * 2 : 86400 * 2,
  }));
  const counts = await Promise.all(keys.map((k) => env.LIMITS.get(k.key).then((v) => Number(v) || 0)));
  const hit = keys.find((k, i) => counts[i] >= k.max);
  if (hit) return hit.why;
  await Promise.all(keys.map((k, i) => env.LIMITS.put(k.key, String(counts[i] + 1), { expirationTtl: k.ttl })));
  return null;
}
