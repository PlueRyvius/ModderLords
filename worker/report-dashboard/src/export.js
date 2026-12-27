// A read-only feed of the report tables for the triage bot (tools/report-triage), so it can keep its own copy of the
// history without a Cloudflare API token. Behind its own secret, EXPORT_TOKEN, sent as `Authorization: Bearer`.
//
//   GET /export?after=<report id>&since=<YYYY-MM-DD>&limit=<1-1000>
//
// answers { schema, reports, more, cleanSessions, modSets, bundles }:
//   reports        up to `limit` reports with id > after, in id order, each with its mods (load order) and, for a
//                  refused join, the mods that differed; `more` when there are further ones
//   cleanSessions  every clean_sessions row from `since` on (rows for recent days still grow, so the bot asks again)
//   modSets        the mods of every mod set those rows name
//   bundles        logs stored from `since` on: id, report id and size only, never their contents
//
// Only what the tables hold, which is only what reports hold: nothing about who sent them. Only SELECTs.

import { same, weakToken } from "./auth.js";

export const SCHEMA = 1;
const MAX_LIMIT = 1000;

export async function handleExport(request, env) {
  const json = (status, body) => new Response(JSON.stringify(body), {
    status, headers: { "Content-Type": "application/json", "Cache-Control": "no-store", "X-Robots-Tag": "noindex" },
  });
  if (weakToken(env.EXPORT_TOKEN)) return json(503, { error: "The export is not set up (EXPORT_TOKEN)." });
  const auth = request.headers.get("Authorization") || "";
  if (!same(auth, `Bearer ${env.EXPORT_TOKEN}`)) return json(403, { error: "Not allowed." });
  if (request.method !== "GET") return json(405, { error: "Use GET." });
  if (!env.REPORTS) return json(503, { error: "The REPORTS database is not bound." });

  const url = new URL(request.url);
  const after = Math.max(0, Number.parseInt(url.searchParams.get("after") ?? "0", 10) || 0);
  const limit = Math.min(MAX_LIMIT, Math.max(1, Number.parseInt(url.searchParams.get("limit") ?? `${MAX_LIMIT}`, 10) || MAX_LIMIT));
  const since = /^\d{4}-\d{2}-\d{2}$/.test(url.searchParams.get("since") ?? "") ? url.searchParams.get("since") : "0000-00-00";
  return json(200, await exportRows(env.REPORTS, after, limit, since));
}

export async function exportRows(db, after, limit, since) {
  const all = (sql, ...args) => db.prepare(sql).bind(...args).all().then((r) => r.results);
  // Not the Live Servers' (live_reports): the bot works out crash rates, and their clean sessions are counted apart.
  const reports = await all(`SELECT id, received, kind, reason, sig_type, sig_frames, sig_hash, exit_code, session_seconds,
      modderlords, coop, game, mod_set, mod_count FROM reports r WHERE id > ?
      AND NOT EXISTS (SELECT 1 FROM live_reports l WHERE l.report_id = r.id) ORDER BY id LIMIT ?`, after, limit + 1);
  const more = reports.length > limit;
  if (more) reports.pop();
  const last = reports.at(-1)?.id ?? after;

  // Ranges, not IN lists: D1 binds at most 100 parameters.
  const [mods, mismatches, cleanSessions, setMods, bundles] = await Promise.all([
    reports.length ? all("SELECT report_id, position, mod_id, version FROM report_mods WHERE report_id > ? AND report_id <= ? ORDER BY report_id, position", after, last) : [],
    reports.length ? all("SELECT report_id, position, mod_id, server_version, client_version FROM report_mismatches WHERE report_id > ? AND report_id <= ? ORDER BY report_id, position", after, last) : [],
    all("SELECT day, mod_set, modderlords, coop, game, sessions, seconds, peak_players FROM clean_sessions WHERE day >= ? ORDER BY day, mod_set", since),
    all(`SELECT m.mod_set, s.mod_count, m.position, m.mod_id, m.version FROM mod_set_mods m LEFT JOIN mod_sets s ON s.mod_set = m.mod_set
        WHERE m.mod_set IN (SELECT mod_set FROM clean_sessions WHERE day >= ?) ORDER BY m.mod_set, m.position`, since),
    all("SELECT id, report_id, received, bytes, uploaded FROM report_bundles WHERE bytes IS NOT NULL AND uploaded >= ? ORDER BY uploaded, id", since),
  ]);

  const byReport = (rows) => {
    const m = new Map();
    for (const r of rows) { if (!m.has(r.report_id)) m.set(r.report_id, []); m.get(r.report_id).push(r); }
    return m;
  };
  const modsOf = byReport(mods), mismatchesOf = byReport(mismatches);
  const sets = new Map();
  for (const r of setMods) {
    if (!sets.has(r.mod_set)) sets.set(r.mod_set, { modSet: r.mod_set, modCount: r.mod_count, mods: [] });
    sets.get(r.mod_set).mods.push([r.mod_id, r.version]);
  }
  return {
    schema: SCHEMA,
    reports: reports.map((r) => ({
      ...r,
      mods: (modsOf.get(r.id) ?? []).map((m) => [m.mod_id, m.version]),
      mismatches: (mismatchesOf.get(r.id) ?? []).map((m) => [m.mod_id, m.server_version, m.client_version]),
    })),
    more,
    cleanSessions,
    modSets: [...sets.values()],
    bundles,
  };
}
