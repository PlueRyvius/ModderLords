// Reads and writes for the commissions board. Every statement binds its values; none is built from input.

export const STATUSES = ["funding", "in_progress", "released", "hidden"];
export const PUBLIC_STATUSES = ["funding", "in_progress", "released"];
export const SIZES = ["small", "medium", "large"];
export const AUTHOR_STATUSES = ["not_told", "told", "agreed", "objected"];


export const LIMITS = { name: 100, link: 300, details: 2000, contact: 100, note: 200, why: 4000 };

/** Text trimmed and cut to a length, or null when empty. */
export function clean(value, max) {
  if (typeof value !== "string") return null;
  const text = value.replace(/[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]/g, "").trim();
  return text ? text.slice(0, max) : null;
}

/** An http(s) link, or null. Anything else (javascript:, data:, relative) is dropped. */
export function cleanLink(value) {
  const text = clean(value, LIMITS.link);
  if (!text) return null;
  try {
    const url = new URL(text);
    return url.protocol === "https:" || url.protocol === "http:" ? url.href : null;
  } catch {
    return null;
  }
}

const WHY = { does: 400, why: 700, label: 60, off: 200, version: 24, work: 10, offs: 8 };

/**
 * The public "why it's this size" text for a mod, pasted on the admin page as JSON (the Foundry writes it):
 *   { "does", "why", "work": [{ "label", "count" }], "off": ["..."], "assessed": "2026-12-25", "mod_version", "coop_version" }
 * Returns { value } with only the known fields, cut to length (value is null for an empty paste), or { error }.
 * Everything in it is shown as text, never as HTML.
 */
export function cleanWhy(text) {
  const raw = clean(text, LIMITS.why * 2);
  if (!raw) return { value: null };
  if (raw.length > LIMITS.why) return { error: `The "why this size" text is over ${LIMITS.why} characters.` };
  let o;
  try { o = JSON.parse(raw); } catch { return { error: 'The "why this size" text is not valid JSON.' }; }
  if (!o || typeof o !== "object" || Array.isArray(o)) return { error: 'The "why this size" text must be one JSON object.' };
  const why = clean(o.why, WHY.why);
  if (!why) return { error: 'The "why this size" text needs a "why".' };
  const work = (Array.isArray(o.work) ? o.work : []).slice(0, WHY.work)
    .map((w) => ({ label: clean(w?.label, WHY.label), count: Number.isInteger(w?.count) && w.count > 0 && w.count < 1000 ? w.count : null }))
    .filter((w) => w.label && w.count);
  const off = (Array.isArray(o.off) ? o.off : []).slice(0, WHY.offs).map((x) => clean(x, WHY.off)).filter(Boolean);
  const assessed = typeof o.assessed === "string" && /^\d{4}-\d{2}-\d{2}$/.test(o.assessed) ? o.assessed : null;
  return { value: { does: clean(o.does, WHY.does), why, work, off, assessed, mod_version: clean(o.mod_version, WHY.version), coop_version: clean(o.coop_version, WHY.version) } };
}

/** A stored "why" as an object, or null when there is none or it cannot be read. */
export function readWhy(stored) {
  if (!stored) return null;
  try { return cleanWhy(stored).value ?? null; } catch { return null; }
}

/**
 * The mod a Nexus or Steam Workshop link points at, as "nexus:123" or "steam:456", whatever form the link took; null
 * for any other link. The same rules as the app's ModSuggestionLink.Parse, so the app and the board agree on a mod.
 */
export function modKey(value) {
  let url;
  try { url = new URL(String(value ?? "").trim()); } catch { return null; }
  if (url.protocol !== "https:" && url.protocol !== "http:") return null;
  const host = url.hostname.toLowerCase();
  if (host === "nexusmods.com" || host === "www.nexusmods.com") {
    const m = url.pathname.match(/^\/(?:games\/)?mountandblade2bannerlord\/mods\/(\d{1,9})(?:\/|$)/i);
    return m ? `nexus:${Number(m[1])}` : null;
  }
  if (host === "steamcommunity.com" || host === "www.steamcommunity.com") {
    if (!/^\/(?:sharedfiles|workshop)\/filedetails\/?$/i.test(url.pathname)) return null;
    const id = url.searchParams.get("id");
    return id && /^\d{1,20}$/.test(id) ? `steam:${id.replace(/^0+(?=\d)/, "")}` : null;
  }
  return null;
}

/** The board mod a visitor came for (?mod=&link=): the same Nexus or Workshop mod, else the same name ignoring case. */
export function findMod(mods, wanted) {
  const key = modKey(wanted?.link);
  if (key) {
    const byLink = mods.find((m) => modKey(m.link) === key);
    if (byLink) return byLink;
  }
  const name = wanted?.name?.toLowerCase();
  return name ? mods.find((m) => m.name.toLowerCase() === name) ?? null : null;
}

/** "12", "12.5", "$12.50" as cents; null when not a sensible amount. */
export function parseMoney(value) {
  const text = typeof value === "string" ? value.trim().replace(/^\$/, "") : "";
  if (!/^\d{1,6}(\.\d{1,2})?$/.test(text)) return null;
  const [whole, frac = ""] = text.split(".");
  return Number(whole) * 100 + Number(frac.padEnd(2, "0"));
}

export const money = (cents) => (cents % 100 ? `$${(cents / 100).toFixed(2)}` : `$${cents / 100}`);

const now = () => new Date().toISOString();

export async function publicMods(db) {
  const { results } = await db.prepare(
    `SELECT id, name, link, size, goal_cents, raised_cents, backers, status, note, release_link, why FROM mods
     WHERE status IN ('funding', 'in_progress', 'released')
     ORDER BY CASE status WHEN 'funding' THEN 0 WHEN 'in_progress' THEN 1 ELSE 2 END, updated DESC`).all();
  return results;
}

export async function allMods(db) {
  const { results } = await db.prepare("SELECT * FROM mods ORDER BY updated DESC").all();
  return results;
}

export async function allRequests(db) {
  const { results } = await db.prepare("SELECT * FROM requests ORDER BY received DESC LIMIT 200").all();
  return results;
}

export async function addRequest(db, r) {
  await db.prepare("INSERT INTO requests (received, mod_name, link, details, contact) VALUES (?, ?, ?, ?, ?)")
    .bind(now(), r.mod_name, r.link, r.details, r.contact).run();
}

export async function deleteRequest(db, id) {
  await db.prepare("DELETE FROM requests WHERE id = ?").bind(id).run();
}

/** Puts a request on the board as a hidden mod (so nothing goes public before the maintainer has looked), then drops it. */
export async function promoteRequest(db, id) {
  const r = await db.prepare("SELECT * FROM requests WHERE id = ?").bind(id).first();
  if (!r) return false;
  await db.prepare(`INSERT INTO mods (name, link, size, goal_cents, status, updated) VALUES (?, ?, 'medium', 0, 'hidden', ?)`)
    .bind(r.mod_name, r.link, now()).run();
  await deleteRequest(db, id);
  return true;
}

export async function saveMod(db, m) {
  // An author who objects takes the mod off the board, whatever status was picked.
  const status = m.author_status === "objected" ? "hidden" : m.status;
  if (m.id) {
    await db.prepare(`UPDATE mods SET name = ?, link = ?, size = ?, goal_cents = ?, raised_cents = ?, backers = ?,
      status = ?, author_status = ?, note = ?, release_link = ?, why = ?, updated = ? WHERE id = ?`)
      .bind(m.name, m.link, m.size, m.goal_cents, m.raised_cents, m.backers, status, m.author_status, m.note, m.release_link, m.why ?? null, now(), m.id).run();
  } else {
    await db.prepare(`INSERT INTO mods (name, link, size, goal_cents, raised_cents, backers, status, author_status, note, release_link, why, updated)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`)
      .bind(m.name, m.link, m.size, m.goal_cents, m.raised_cents, m.backers, status, m.author_status, m.note, m.release_link, m.why ?? null, now()).run();
  }
}

/** Adds one payment: the amount to raised, and one backer unless told otherwise. */
export async function addPayment(db, id, cents, newBacker) {
  await db.prepare("UPDATE mods SET raised_cents = raised_cents + ?, backers = backers + ?, updated = ? WHERE id = ?")
    .bind(cents, newBacker ? 1 : 0, now(), id).run();
}

export async function deleteMod(db, id) {
  await db.prepare("DELETE FROM mods WHERE id = ?").bind(id).run();
}

/** True when this IP hash may send another request: at most 3 an hour per IP, 50 a day in all. */
export async function mayRequest(db, ipHash, at = Date.now()) {
  await db.prepare("DELETE FROM request_limits WHERE at < ?").bind(at - 86400 * 1000).run();
  const mine = await db.prepare("SELECT COUNT(*) AS n FROM request_limits WHERE ip_hash = ? AND at > ?")
    .bind(ipHash, at - 3600 * 1000).first();
  const all = await db.prepare("SELECT COUNT(*) AS n FROM request_limits").first();
  return (mine?.n ?? 0) < 3 && (all?.n ?? 0) < 50;
}

export async function noteRequest(db, ipHash, at = Date.now()) {
  await db.prepare("INSERT INTO request_limits (ip_hash, at) VALUES (?, ?)").bind(ipHash, at).run();
}
