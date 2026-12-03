// Everything the dashboard shows, read from the reports database the intake worker writes
// (worker/compat-intake/reports-schema.sql). Only SELECTs: this worker never writes, and a test checks that.
//
// Each query groups by its own key and by kind, and pivot() folds the kinds into one row, so a kind that 1.14.0 adds
// (a player-side crash, a join failure) shows up without a change here.
//
// Crash rates need clean sessions. They are counted when reports of kind CLEAN exist: a mod version's rate is its
// crashes over its crashes plus clean sessions. Until then the page shows counts only.

export const CLEAN = "clean";
/** Kinds in the order the page shows them; any other kind follows, by name. */
export const KIND_ORDER = ["crash", "failed-start", "desync"];
/** Modules every server runs; left out of the mod lists, as the intake's summary does, since they would top them. */
export const OFFICIAL = ["Native", "SandBoxCore", "Sandbox", "StoryMode", "CustomBattle", "BirthAndDeath", "NavalDLC", "Multiplayer", "Coop", "DedicatedCustomServerHelper"];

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
      item = { key, row, kinds: {}, events: 0, clean: 0 };
      out.set(key, item);
    }
    const n = Number(row.n) || 0;
    if (row.kind === CLEAN) item.clean += n;
    else {
      item.kinds[row.kind] = (item.kinds[row.kind] ?? 0) + n;
      item.events += n;
    }
  }
  for (const item of out.values()) {
    const crash = item.kinds.crash ?? 0;
    item.rate = item.clean + crash > 0 ? crash / (item.clean + crash) : null;
  }
  return [...out.values()];
}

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
  let where = "r.received >= ?";
  const args = [since];
  if (filter.mod) { where += " AND r.id IN (SELECT report_id FROM report_mods WHERE mod_id = ?)"; args.push(filter.mod); }
  if (filter.sig) { where += " AND r.sig_hash = ?"; args.push(filter.sig); }
  const all = (sql, ...extra) => db.prepare(sql).bind(...args, ...extra).all().then((r) => r.results);
  const notOfficial = `m.mod_id NOT IN (${ph(OFFICIAL)})`;

  const [totalRows, dayRows, modRows, sigRows, setRows, mlRows, coopRows, gameRows] = await Promise.all([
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
  ]);

  const totals = pivot(totalRows, () => "all")[0] ?? { kinds: {}, events: 0, clean: 0, rate: null };
  const hasClean = totals.clean > 0;

  // One bar per day, empty days included.
  const days = [];
  for (let i = filter.days - 1; i >= 0; i--) days.push(new Date(now - i * 86400 * 1000).toISOString().slice(0, 10));
  const perDay = new Map(pivot(dayRows, (r) => r.day).map((d) => [d.key, d]));
  const daily = days.map((day) => perDay.get(day) ?? { key: day, kinds: {}, events: 0, clean: 0, rate: null });

  const modVersions = pivot(modRows, (r) => `${r.id}\n${r.version ?? ""}`)
    .map((m) => ({ ...m, id: m.row.id, version: m.row.version }))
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
  const mods = [...modIds.values()].map((m) => ({ ...m, rate: m.clean + (m.kinds.crash ?? 0) > 0 ? (m.kinds.crash ?? 0) / (m.clean + (m.kinds.crash ?? 0)) : null }))
    .sort((a, b) => b.events + b.clean - (a.events + a.clean) || a.id.localeCompare(b.id));

  // A trend per mod version, for the top 30: reports per day, bucketed to at most 30 bars.
  const topVersions = modVersions.slice(0, 30);
  const trends = new Map();
  if (topVersions.length) {
    const ids = [...new Set(topVersions.map((m) => m.id))];
    const trendRows = await all(`SELECT m.mod_id AS id, m.version, r.received AS day, COUNT(*) AS n FROM report_mods m
        JOIN reports r ON r.id = m.report_id WHERE ${where} AND r.kind <> ? AND m.mod_id IN (${ph(ids)})
        GROUP BY m.mod_id, m.version, r.received`, CLEAN, ...ids);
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
  const modSets = pivot(setRows, (r) => r.modSet).map((s) => ({
    ...s, modSet: s.key, mods: Number(s.row.mods) || 0,
    sample: Math.min(...setRows.filter((r) => r.modSet === s.key).map((r) => Number(r.sample))),
  })).sort(byEvents).slice(0, 15);
  if (modSets.length) {
    const samples = modSets.map((s) => s.sample);
    const listed = await db.prepare(`SELECT report_id AS id, mod_id, version FROM report_mods WHERE report_id IN (${ph(samples)})
        ORDER BY report_id, position`).bind(...samples).all();
    for (const s of modSets) s.list = listed.results.filter((r) => r.id === s.sample).map((r) => ({ id: r.mod_id, version: r.version }));
  }

  const versions = (rows) => pivot(rows, (r) => r.v ?? "").map((v) => ({ ...v, version: v.row.v })).sort(byEvents);
  const allItems = [totals, ...modVersions];
  return {
    filter, since, hasClean, totals, daily,
    kinds: kindsOf(allItems.concat(daily, signatures)),
    modVersions: modVersions.slice(0, 100), mods: mods.slice(0, 40),
    signatures, types, modSets,
    versions: { modderLords: versions(mlRows), coop: versions(coopRows), game: versions(gameRows) },
  };
}

function safeFrames(json) {
  try {
    const f = JSON.parse(json ?? "[]");
    return Array.isArray(f) ? f.filter((x) => typeof x === "string") : [];
  } catch {
    return [];
  }
}
