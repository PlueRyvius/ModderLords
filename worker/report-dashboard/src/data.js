// Everything the dashboard shows, read from the reports database the intake worker writes
// (worker/compat-intake/reports-schema.sql). Only SELECTs: this worker never writes, and a test checks that.
//
// Each query groups by its own key and by kind, and pivot() folds the kinds into one row, so a kind that 1.14.0 adds
// (a player-side crash, a join failure) shows up without a change here.
//
// Crash rates come from clean sessions, which the intake counts per day, mod set and versions in clean_sessions (with
// each mod set's mods in mod_set_mods) rather than as reports. A rate is crashes and failed starts per clean session,
// as the intake's /reports/public works it out for the app's crash notes, so the two agree. Until there are clean
// sessions the page shows counts only.

/** Kinds in the order the page shows them; any other kind follows, by name. */
export const KIND_ORDER = ["crash", "failed-start", "desync", "game-crash", "join-refused"];
/** The kinds a rate counts: the server's own crashes, the same as /reports/public. */
export const RATED = ["crash", "failed-start"];
/** Modules every server runs; left out of the mod lists, as the intake's summary does, since they would top them. */
export const OFFICIAL = ["Native", "SandBoxCore", "Sandbox", "StoryMode", "CustomBattle", "BirthAndDeath", "NavalDLC", "Multiplayer", "Coop", "DedicatedCustomServerHelper"];

import { codeOf } from "./exitcodes.js";

export const DAYS = [7, 30, 90, 365];
const MAX_ID = 100;

/** The page's filter from the query string: a window in days and, optionally, one mod or one signature. */
export function filterFrom(url) {
  const asked = Number.parseInt(url.searchParams.get("days") ?? "30", 10);
  const days = DAYS.includes(asked) ? asked : 30;
  const mod = (url.searchParams.get("mod") ?? "").slice(0, MAX_ID) || null;
  const sig = /^[0-9a-f]{16}$/.test(url.searchParams.get("sig") ?? "") ? url.searchParams.get("sig") : null;
  return { days, mod, sig };
}

export const sinceDay = (days, now = Date.now()) => new Date(now - (days - 1) * 86400 * 1000).toISOString().slice(0, 10);

const ph = (list) => list.map(() => "?").join(", ");

/** Folds rows of { ...key, kind, n } into one row per key with a count per kind. */
export function pivot(rows, keyOf) {
  const out = new Map();
  for (const row of rows) {
    const key = keyOf(row);
    let item = out.get(key);
    if (!item) {
      item = { key, row, kinds: {}, events: 0, clean: 0, rate: null };
      out.set(key, item);
    }
    const n = Number(row.n) || 0;
    item.kinds[row.kind] = (item.kinds[row.kind] ?? 0) + n;
    item.events += n;
  }
  return [...out.values()];
}

/** Crashes and failed starts per clean session; null with no clean session to divide by. */
export const rateOf = (item) => (item.clean > 0 ? RATED.reduce((a, k) => a + (item.kinds[k] ?? 0), 0) / item.clean : null);

/** Gives each item its clean sessions from `clean` (key to count), and its rate; adds items that only had clean ones. */
function withClean(items, clean, make) {
  const byKey = new Map(items.map((i) => [i.key, i]));
  for (const [key, n] of clean) {
    let item = byKey.get(key);
    if (!item && make) { item = make(key); items.push(item); byKey.set(key, item); }
    if (item) item.clean += n;
  }
  for (const item of items) item.rate = rateOf(item);
  return items;
}
const cleanMap = (rows, keyOf) => {
  const m = new Map();
  for (const r of rows) m.set(keyOf(r), (m.get(keyOf(r)) ?? 0) + (Number(r.n) || 0));
  return m;
};
const empty = (key, extra = {}) => ({ key, row: {}, kinds: {}, events: 0, clean: 0, rate: null, ...extra });

const byEvents = (a, b) => b.events - a.events || b.clean - a.clean || String(a.key).localeCompare(String(b.key));

/** The kinds seen, in page order. */
export function kindsOf(items) {
  const seen = new Set();
  for (const i of items) for (const k of Object.keys(i.kinds)) seen.add(k);
  return [...KIND_ORDER.filter((k) => seen.has(k)), ...[...seen].filter((k) => !KIND_ORDER.includes(k)).sort()];
}

/**
 * The whole dashboard for one filter. `db` is a D1 database.
 */
export async function load(db, filter, now = Date.now()) {
  const since = sinceDay(filter.days, now);
  // Every query reads reports r in the window, narrowed to one mod or one signature when asked.
  // ModderLords' own Live Servers are counted apart (liveServers): their mods change to try patches out.
  let where = "r.received >= ? AND NOT EXISTS (SELECT 1 FROM live_reports l WHERE l.report_id = r.id)";
  const args = [since];
  if (filter.mod) { where += " AND r.id IN (SELECT report_id FROM report_mods WHERE mod_id = ?)"; args.push(filter.mod); }
  if (filter.sig) { where += " AND r.sig_hash = ?"; args.push(filter.sig); }
  const all = (sql, ...extra) => db.prepare(sql).bind(...args, ...extra).all().then((r) => r.results);
  const notOfficial = `m.mod_id NOT IN (${ph(OFFICIAL)})`;
  // Clean sessions in the same window, narrowed to mod sets with the mod. A signature has none: they are not errors.
  let cwhere = "c.day >= ?";
  const cargs = [since];
  if (filter.mod) { cwhere += " AND c.mod_set IN (SELECT mod_set FROM mod_set_mods WHERE mod_id = ?)"; cargs.push(filter.mod); }
  const cleanQ = (sql, ...extra) => (filter.sig ? Promise.resolve([]) : db.prepare(sql).bind(...cargs, ...extra).all().then((r) => r.results));

  const [totalRows, dayRows, modRows, sigRows, setRows, mlRows, coopRows, gameRows, mismatchRows] = await Promise.all([
    all(`SELECT r.kind, COUNT(*) AS n FROM reports r WHERE ${where} GROUP BY r.kind`),
    all(`SELECT r.received AS day, r.kind, COUNT(*) AS n FROM reports r WHERE ${where} GROUP BY r.received, r.kind`),
    all(`SELECT m.mod_id AS id, m.version, r.kind, COUNT(*) AS n FROM report_mods m JOIN reports r ON r.id = m.report_id
         WHERE ${where} AND ${notOfficial} GROUP BY m.mod_id, m.version, r.kind`, ...OFFICIAL),
    all(`SELECT r.sig_hash AS sig, r.sig_type AS type, r.sig_frames AS frames, r.kind, COUNT(*) AS n,
         MIN(r.received) AS first, MAX(r.received) AS last, COUNT(DISTINCT r.mod_set) AS sets
         FROM reports r WHERE ${where} AND r.sig_hash IS NOT NULL GROUP BY r.sig_hash, r.kind`),
    all(`SELECT r.mod_set AS modSet, MAX(r.mod_count) AS mods, MIN(r.id) AS sample, r.kind, COUNT(*) AS n
         FROM reports r WHERE ${where} GROUP BY r.mod_set, r.kind`),
    all(`SELECT r.modderlords AS v, r.kind, COUNT(*) AS n FROM reports r WHERE ${where} GROUP BY r.modderlords, r.kind`),
    all(`SELECT r.coop AS v, r.kind, COUNT(*) AS n FROM reports r WHERE ${where} GROUP BY r.coop, r.kind`),
    all(`SELECT r.game AS v, r.kind, COUNT(*) AS n FROM reports r WHERE ${where} GROUP BY r.game, r.kind`),
    all(`SELECT x.mod_id AS id, x.server_version AS server, x.client_version AS client, COUNT(*) AS n
         FROM report_mismatches x JOIN reports r ON r.id = x.report_id WHERE ${where}
         GROUP BY x.mod_id, x.server_version, x.client_version ORDER BY n DESC, x.mod_id LIMIT 50`),
  ]);
  const [cleanTotal, cleanDays, cleanMods, cleanSets, cleanMl, cleanCoop, cleanGame] = await Promise.all([
    cleanQ(`SELECT SUM(c.sessions) AS n FROM clean_sessions c WHERE ${cwhere}`),
    cleanQ(`SELECT c.day, SUM(c.sessions) AS n FROM clean_sessions c WHERE ${cwhere} GROUP BY c.day`),
    cleanQ(`SELECT m.mod_id AS id, m.version, SUM(c.sessions) AS n FROM clean_sessions c JOIN mod_set_mods m ON m.mod_set = c.mod_set
         WHERE ${cwhere} AND ${notOfficial} GROUP BY m.mod_id, m.version`, ...OFFICIAL),
    cleanQ(`SELECT c.mod_set AS modSet, SUM(c.sessions) AS n FROM clean_sessions c WHERE ${cwhere} GROUP BY c.mod_set`),
    cleanQ(`SELECT c.modderlords AS v, SUM(c.sessions) AS n FROM clean_sessions c WHERE ${cwhere} GROUP BY c.modderlords`),
    cleanQ(`SELECT c.coop AS v, SUM(c.sessions) AS n FROM clean_sessions c WHERE ${cwhere} GROUP BY c.coop`),
    cleanQ(`SELECT c.game AS v, SUM(c.sessions) AS n FROM clean_sessions c WHERE ${cwhere} GROUP BY c.game`),
  ]);

  // Report a problem's Send: logs a player sent on their own, with no report and so no signature. Not narrowed by a
  // mod or a signature filter, which they have neither of.
  const problems = filter.mod || filter.sig ? [] : (await db.prepare(`SELECT b.id, b.uploaded, b.bytes, s.summary FROM report_bundles b
      LEFT JOIN bundle_summaries s ON s.id = b.id WHERE b.report_id IS NULL AND b.bytes IS NOT NULL AND b.uploaded >= ? ORDER BY b.uploaded DESC, b.rowid DESC LIMIT 100`)
    .bind(since).all()).results.map((b) => ({ id: b.id, uploaded: b.uploaded, bytes: Number(b.bytes) || 0, summary: parseSummary(b.summary) }));

  // Exit codes of what crashed: the server's crashes and failed starts and the player's game crashes.
  const exitRows = await all(`SELECT r.reason, r.exit_code AS code, r.kind, COUNT(*) AS n FROM reports r
      WHERE ${where} AND r.kind IN ('crash', 'failed-start', 'game-crash') GROUP BY r.reason, r.exit_code, r.kind`);
  const exitCodes = pivot(exitRows, (r) => codeOf(r.reason, r.code)).map((e) => ({ ...e, code: e.key })).sort(byEvents);

  const totals = withClean([pivot(totalRows, () => "all")[0] ?? empty("all")], [["all", Number(cleanTotal[0]?.n) || 0]])[0];
  const hasClean = totals.clean > 0;

  // One bar per day, empty days included.
  const days = [];
  for (let i = filter.days - 1; i >= 0; i--) days.push(new Date(now - i * 86400 * 1000).toISOString().slice(0, 10));
  const perDay = new Map(withClean(pivot(dayRows, (r) => r.day), cleanMap(cleanDays, (r) => r.day), (k) => empty(k)).map((d) => [d.key, d]));
  const daily = days.map((day) => perDay.get(day) ?? empty(day));

  const modKey = (r) => `${r.id}\n${r.version ?? ""}`;
  const modVersions = withClean(pivot(modRows, modKey).map((m) => ({ ...m, id: m.row.id, version: m.row.version })),
    cleanMap(cleanMods, modKey), (k) => { const [id, version] = k.split("\n"); return empty(k, { id, version: version || null }); })
    .sort(byEvents);
  // The most common mods, any version: how many reports each was in.
  const modIds = new Map();
  for (const m of modVersions) {
    const t = modIds.get(m.id) ?? { key: m.id, id: m.id, kinds: {}, events: 0, clean: 0, versions: 0 };
    for (const [k, n] of Object.entries(m.kinds)) t.kinds[k] = (t.kinds[k] ?? 0) + n;
    t.events += m.events;
    t.clean += m.clean;
    t.versions += 1;
    modIds.set(m.id, t);
  }
  const mods = [...modIds.values()].map((m) => ({ ...m, rate: rateOf(m) }))
    .sort((a, b) => b.events + b.clean - (a.events + a.clean) || a.id.localeCompare(b.id));

  // A trend per mod version, for the top 30: reports per day, bucketed to at most 30 bars.
  const topVersions = modVersions.slice(0, 30);
  const trends = new Map();
  if (topVersions.length) {
    const ids = [...new Set(topVersions.map((m) => m.id))];
    const trendRows = await all(`SELECT m.mod_id AS id, m.version, r.received AS day, COUNT(*) AS n FROM report_mods m
        JOIN reports r ON r.id = m.report_id WHERE ${where} AND m.mod_id IN (${ph(ids)})
        GROUP BY m.mod_id, m.version, r.received`, ...ids);
    const index = new Map(days.map((d, i) => [d, i]));
    const width = Math.ceil(days.length / 30);
    for (const row of trendRows) {
      const key = `${row.id}\n${row.version ?? ""}`;
      if (!trends.has(key)) trends.set(key, new Array(Math.ceil(days.length / width)).fill(0));
      const i = index.get(row.day);
      if (i != null) trends.get(key)[Math.floor(i / width)] += Number(row.n) || 0;
    }
  }
  for (const m of modVersions) m.trend = trends.get(m.key) ?? null;

  // Signatures: one per hash (the same exception type and frames), with the mods their reports most often had.
  const signatures = pivot(sigRows, (r) => r.sig).map((s) => {
    const rows = sigRows.filter((r) => r.sig === s.key);
    return {
      ...s, sig: s.key, type: s.row.type, frames: safeFrames(s.row.frames),
      first: rows.reduce((a, r) => (r.first < a ? r.first : a), s.row.first),
      last: rows.reduce((a, r) => (r.last > a ? r.last : a), s.row.last),
      sets: Math.max(...rows.map((r) => Number(r.sets) || 0)),
    };
  }).sort(byEvents).slice(0, 30);
  if (signatures.length) {
    const hashes = signatures.map((s) => s.sig);
    const sigMods = await all(`SELECT r.sig_hash AS sig, m.mod_id AS id, COUNT(DISTINCT r.id) AS n FROM reports r
        JOIN report_mods m ON m.report_id = r.id WHERE ${where} AND r.sig_hash IN (${ph(hashes)}) AND ${notOfficial}
        GROUP BY r.sig_hash, m.mod_id`, ...hashes, ...OFFICIAL);
    for (const s of signatures) {
      s.mods = sigMods.filter((r) => r.sig === s.sig).map((r) => ({ id: r.id, n: Number(r.n) }))
        .sort((a, b) => b.n - a.n || a.id.localeCompare(b.id)).slice(0, 6);
    }
  }
  // The same signatures grouped by exception type, for a first look at what kind of failure dominates.
  const types = pivot(sigRows, (r) => r.type ?? "(none)").sort(byEvents);

  // Mod sets: the top 15, each with its mods in load order, from one of its reports.
  const modSets = withClean(pivot(setRows, (r) => r.modSet).map((s) => ({
    ...s, modSet: s.key, mods: Number(s.row.mods) || 0,
    sample: Math.min(...setRows.filter((r) => r.modSet === s.key).map((r) => Number(r.sample))),
  })), cleanMap(cleanSets, (r) => r.modSet)).sort(byEvents).slice(0, 15);
  if (modSets.length) {
    const samples = modSets.map((s) => s.sample);
    const listed = await db.prepare(`SELECT report_id AS id, mod_id, version FROM report_mods WHERE report_id IN (${ph(samples)})
        ORDER BY report_id, position`).bind(...samples).all();
    for (const s of modSets) s.list = listed.results.filter((r) => r.id === s.sample).map((r) => ({ id: r.mod_id, version: r.version }));
  }

  const live = filter.mod || filter.sig ? [] : await liveServers(db, since);

  // Clean sessions store an unknown version as '', reports as NULL: both are the same key here.
  const versions = (rows, clean) => withClean(pivot(rows, (r) => r.v ?? "").map((v) => ({ ...v, version: v.row.v || null })),
    cleanMap(clean, (r) => r.v ?? ""), (k) => empty(k, { version: k || null })).sort(byEvents);
  const allItems = [totals, ...modVersions];
  return {
    filter, since, hasClean, totals, daily, problems, exitCodes, live,
    kinds: kindsOf(allItems.concat(daily, signatures)),
    modVersions: modVersions.slice(0, 100), mods: mods.slice(0, 40),
    signatures, types, modSets,
    versions: { modderLords: versions(mlRows, cleanMl), coop: versions(coopRows, cleanCoop), game: versions(gameRows, cleanGame) },
    mismatches: mismatchRows.map((x) => ({ id: x.id, server: x.server, client: x.client, n: Number(x.n) || 0 })),
  };
}

/** A server not heard from for this long is not known to be up (the intake's SILENT_AFTER_SECONDS). */
const SILENT_AFTER_MS = 10 * 60 * 1000;

/**
 * Each Live Server (worker/compat-intake/src/live.js): its last status, and its revisions, newest first, with what went
 * wrong per hour the server ran, so one can be read beside the one before. A refused join is a player's, not a run.
 */
export async function liveServers(db, since, now = Date.now()) {
  const all = (sql, ...args) => db.prepare(sql).bind(...args).all().then((r) => r.results);
  const [status, reports, clean, sigs, logs] = await Promise.all([
    all("SELECT server, revision, state, players, updated FROM live_status"),
    all(`SELECT l.server, l.revision, r.kind, COUNT(*) AS n, SUM(r.session_seconds) AS seconds, MIN(r.received) AS first
         FROM live_reports l JOIN reports r ON r.id = l.report_id WHERE r.received >= ? GROUP BY l.server, l.revision, r.kind`, since),
    all(`SELECT server, revision, SUM(sessions) AS n, SUM(seconds) AS seconds, MAX(peak_players) AS peak, MIN(day) AS first
         FROM live_sessions WHERE day >= ? GROUP BY server, revision`, since),
    all(`SELECT l.server, l.revision, r.sig_hash AS sig, r.sig_type AS type, r.sig_frames AS frames, COUNT(*) AS n
         FROM live_reports l JOIN reports r ON r.id = l.report_id WHERE r.received >= ? AND r.sig_hash IS NOT NULL
         GROUP BY l.server, l.revision, r.sig_hash ORDER BY n DESC`, since),
    // By report, not by signature: a crash in the engine itself has none.
    all(`SELECT l.server, l.revision, b.id, b.uploaded, b.bytes, r.kind, r.reason FROM live_reports l JOIN reports r ON r.id = l.report_id
         JOIN report_bundles b ON b.report_id = r.id WHERE r.received >= ? AND b.bytes IS NOT NULL ORDER BY r.id DESC LIMIT 50`, since),
  ]);
  const servers = new Map();
  const server = (name) => servers.get(name) ?? servers.set(name, { name, status: null, revisions: new Map(), logs: [] }).get(name);
  const revision = (row) => {
    const list = server(row.server).revisions;
    const r = list.get(row.revision) ?? { revision: row.revision, first: row.first, kinds: {}, clean: 0, seconds: 0, peak: null, errors: [] };
    if (row.first && row.first < r.first) r.first = row.first;
    list.set(row.revision, r);
    return r;
  };
  for (const s of status) {
    const silent = now - Date.parse(s.updated) > SILENT_AFTER_MS;
    server(s.server).status = { revision: s.revision, state: silent ? "unknown" : s.state, players: silent ? null : s.players, updated: s.updated };
  }
  for (const row of reports) {
    const r = revision(row);
    r.kinds[row.kind] = Number(row.n) || 0;
    if (row.kind !== "join-refused") r.seconds += Number(row.seconds) || 0;
  }
  for (const row of clean) {
    const r = revision(row);
    r.clean = Number(row.n) || 0;
    r.seconds += Number(row.seconds) || 0;
    r.peak = row.peak;
  }
  for (const s of sigs) {
    const r = revision(s);
    if (r.errors.length < 5) r.errors.push({ sig: s.sig, type: s.type, frame: safeFrames(s.frames)[0] ?? null, n: Number(s.n) || 0 });
  }
  for (const b of logs) server(b.server).logs.push({ id: b.id, revision: b.revision, uploaded: b.uploaded, bytes: Number(b.bytes) || 0, kind: b.kind, reason: b.reason });
  return [...servers.values()].sort((a, b) => a.name.localeCompare(b.name)).map((s) => ({
    ...s,
    revisions: [...s.revisions.values()].sort((a, b) => b.revision - a.revision).map((r) => {
      const hours = r.seconds / 3600;
      const faults = (r.kinds.crash ?? 0) + (r.kinds["failed-start"] ?? 0) + (r.kinds.desync ?? 0);
      // Under an hour says nothing about a rate.
      return { ...r, hours, faults, perHour: hours >= 1 ? faults / hours : null };
    }),
  }));
}

/** A bundle's summary as the intake stored it, or null. */
function parseSummary(json) {
  try {
    const s = JSON.parse(json ?? "null");
    return s && typeof s === "object" && !Array.isArray(s) ? s : null;
  } catch {
    return null;
  }
}

function safeFrames(json) {
  try {
    const f = JSON.parse(json ?? "[]");
    return Array.isArray(f) ? f.filter((x) => typeof x === "string") : [];
  } catch {
    return [];
  }
}
