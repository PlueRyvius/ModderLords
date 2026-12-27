// The dashboard's HTML. Server-rendered, no script at all (the CSP forbids it): charts are inline SVG whose <title>s
// are the hover tooltips, and every chart has its numbers in a table beside it.

import { DAYS, KIND_ORDER } from "./data.js";
import { meaningOf } from "./exitcodes.js";

export const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);

const LABEL = { crash: "Crashes", "failed-start": "Failed starts", desync: "Desyncs", "game-crash": "Game crashes", "join-refused": "Refused joins" };
const label = (kind) => LABEL[kind] ?? kind.replace(/^./, (c) => c.toUpperCase()).replace(/-/g, " ");
/** A kind's colour follows the kind, never its rank: the known kinds keep their slots, new ones take the next. */
const slot = (kind, kinds) => {
  const known = KIND_ORDER.indexOf(kind);
  if (known >= 0) return known + 1;
  const extra = kinds.filter((k) => !KIND_ORDER.includes(k));
  return Math.min(8, KIND_ORDER.length + 1 + extra.indexOf(kind));
};
/** When logs were sent: "2026-12-25 22:27 UTC", or the day alone where only that is kept. */
const sentAt = (s) => typeof s === "string" ? s.replace(/^(\d{4}-\d\d-\d\d)T(\d\d:\d\d).*$/, "$1 $2 UTC") : s;
const n = (x) => Number(x || 0).toLocaleString("en-US");
const pct = (r) => (r == null ? "" : `${(r * 100).toFixed(r < 0.1 ? 1 : 0)}%`);

const STYLE = `
:root{color-scheme:light;--surface:#fff;--surface-2:#f6f6f4;--line:#e3e3e0;--text:#191919;--text-2:#666;--link:#1b64be;
--s1:#257de0;--s2:#f47230;--s3:#00b894;--s4:#f2a600;--s5:#ee7fac;--s6:#008a17;--s7:#6a4ce2;--s8:#ec4647}
@media (prefers-color-scheme:dark){:root{color-scheme:dark;--surface:#191919;--surface-2:#222;--line:#333;--text:#efefef;
--text-2:#9c9c9c;--link:#84b9f3;--s1:#338ced;--s2:#e76624;--s3:#00a888;--s4:#d28e05;--s5:#e24d8b;--s6:#0aac23;--s7:#9887ef;--s8:#eb6263}}
*{box-sizing:border-box}body{margin:0;background:var(--surface);color:var(--text);font:15px/1.45 system-ui,-apple-system,"Segoe UI",sans-serif}
main{max-width:1100px;margin:0 auto;padding:12px 14px 40px}a{color:var(--link)}h1{font-size:20px;margin:4px 0 8px}
h2{font-size:17px;margin:28px 0 8px;padding-top:8px;border-top:1px solid var(--line)}h3{font-size:15px;margin:0 0 4px}
.bar{display:flex;flex-wrap:wrap;gap:6px;align-items:center}.pill{display:inline-block;padding:5px 11px;border:1px solid var(--line);
border-radius:999px;text-decoration:none;color:var(--text);background:var(--surface-2);min-height:32px}.pill[aria-current]{background:var(--text);color:var(--surface)}
.muted{color:var(--text-2)}.small{font-size:13px}.tiles{display:grid;grid-template-columns:repeat(auto-fill,minmax(130px,1fr));gap:8px;margin:12px 0}
.tile{background:var(--surface-2);border-radius:10px;padding:10px 12px}.tile b{display:block;font-size:24px;font-variant-numeric:tabular-nums}
.key{display:inline-block;width:10px;height:10px;border-radius:2px;margin-right:5px;vertical-align:-1px}
.scroll{overflow-x:auto;-webkit-overflow-scrolling:touch}table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums}
th,td{text-align:left;padding:6px 8px;border-bottom:1px solid var(--line);white-space:nowrap;vertical-align:top}th{font-weight:600;font-size:13px;color:var(--text-2)}
td.num,th.num{text-align:right}td.wrap{white-space:normal;word-break:break-word;min-width:160px}
.card{background:var(--surface-2);border-radius:10px;padding:12px;margin:8px 0}code{font:12.5px/1.4 ui-monospace,Consolas,monospace;word-break:break-all}
ol.frames{margin:6px 0;padding-left:20px}details summary{cursor:pointer;padding:4px 0}svg text{fill:var(--text-2);font-size:11px}
svg.chart{display:block;max-height:260px}nav.jump{position:sticky;top:0;z-index:1;background:var(--surface);padding:6px 0;border-bottom:1px solid var(--line);font-size:13px;gap:12px}
h2 .count{font-weight:400;color:var(--text-2);font-size:14px}tr:hover td{background:var(--surface-2)}details.more>summary{color:var(--link);font-size:14px}.said{font-style:italic;margin-bottom:4px}svg .grid{stroke:var(--line)}form{display:flex;gap:8px;flex-wrap:wrap}input{font:inherit;padding:8px;min-width:260px;border:1px solid var(--line);border-radius:8px;background:var(--surface);color:var(--text)}
button{font:inherit;padding:8px 14px;border-radius:8px;border:0;background:var(--text);color:var(--surface)}
${[1, 2, 3, 4, 5, 6, 7, 8].map((i) => `.k${i}{fill:var(--s${i});background:var(--s${i})}`).join("")}
`;

function shell(title, body) {
  return `<!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<meta name="robots" content="noindex"><title>${esc(title)}</title><style>${STYLE}</style></head><body><main>${body}</main></body></html>`;
}

export function loginPage(problem) {
  return shell("ModderLords reports: sign in", `<h1>ModderLords reports</h1>
<p class="muted">Private dashboard. Enter the dashboard token.</p>
${problem ? `<p role="alert"><b>${esc(problem)}</b></p>` : ""}
<form method="post" action="/login"><input type="password" name="token" autocomplete="current-password" aria-label="Token" required autofocus>
<button type="submit">Sign in</button></form>`);
}

export function notSetUpPage() {
  return shell("ModderLords reports", `<h1>ModderLords reports</h1><p>The dashboard is not set up: set a <code>DASHBOARD_TOKEN</code>
secret of at least 24 characters (see the worker's README).</p>`);
}

/** A link to the dashboard with this filter, changed by `over`. */
function href(filter, over = {}) {
  const f = { ...filter, ...over };
  const q = new URLSearchParams();
  if (f.days !== 30) q.set("days", String(f.days));
  if (f.mod) q.set("mod", f.mod);
  if (f.sig) q.set("sig", f.sig);
  const s = q.toString();
  return s ? `/?${esc(s)}` : "/";
}

function kindCells(item, kinds) {
  return kinds.map((k) => `<td class="num">${item.kinds[k] ? n(item.kinds[k]) : ''}</td>`).join("");
}
const kindHeads = (kinds) => kinds.map((k) => `<th class="num"><span class="key k${slot(k, kinds)}"></span>${esc(label(k))}</th>`).join("");

/** Stacked bars, one per day, one segment per kind. */
export function dailyChart(daily, kinds) {
  const W = 480, H = 200, top = 14, bottom = 22, left = 28;
  const max = Math.max(1, ...daily.map((d) => d.events));
  const step = (W - left) / daily.length;
  const bw = Math.max(1, step - (daily.length > 60 ? 1 : 2));
  const y = (v) => top + (H - top - bottom) * (1 - v / max);
  let bars = "";
  daily.forEach((d, i) => {
    let base = 0;
    const x = left + i * step;
    const parts = kinds.filter((k) => d.kinds[k]).map((k) => `${label(k)} ${n(d.kinds[k])}`).join(", ") || "nothing";
    bars += `<g><title>${esc(d.key)}: ${esc(parts)}${d.clean ? `, clean sessions ${n(d.clean)}` : ""}</title>`;
    bars += `<rect x="${x}" y="${top}" width="${step}" height="${H - top - bottom}" fill="transparent"/>`;
    for (const k of kinds) {
      const v = d.kinds[k] ?? 0;
      if (!v) continue;
      const y1 = y(base + v), y0 = y(base);
      const gap = base > 0 ? 2 : 0;
      bars += `<rect class="k${slot(k, kinds)}" x="${x.toFixed(1)}" y="${y1.toFixed(1)}" width="${bw.toFixed(1)}" height="${Math.max(0.5, y0 - y1 - gap).toFixed(1)}" rx="${bw > 6 ? 1.5 : 0}"/>`;
      base += v;
    }
    bars += "</g>";
  });
  const grid = `<line class="grid" x1="${left}" x2="${W}" y1="${y(max)}" y2="${y(max)}"/><line class="grid" x1="${left}" x2="${W}" y1="${y(0)}" y2="${y(0)}"/>`
    + `<text x="${left - 4}" y="${y(max) + 4}" text-anchor="end">${n(max)}</text><text x="${left - 4}" y="${y(0) + 4}" text-anchor="end">0</text>`
    + `<text x="${left}" y="${H - 6}">${esc(daily[0]?.key ?? "")}</text><text x="${W}" y="${H - 6}" text-anchor="end">${esc(daily.at(-1)?.key ?? "")}</text>`;
  return `<svg class="chart" viewBox="0 0 ${W} ${H}" width="100%" role="img" aria-label="Reports per day">${grid}${bars}</svg>`;
}

function sparkline(values) {
  if (!values) return "";
  const W = 90, H = 20, max = Math.max(1, ...values), w = W / values.length;
  const bars = values.map((v, i) => (v ? `<rect class="k1" x="${(i * w).toFixed(1)}" y="${(H - (H * v) / max).toFixed(1)}" width="${Math.max(1, w - 1).toFixed(1)}" height="${((H * v) / max).toFixed(1)}"/>` : "")).join("");
  return `<svg viewBox="0 0 ${W} ${H}" width="${W}" height="${H}" role="img" aria-label="Reports over the window"><title>${values.join(", ")}</title>${bars}</svg>`;
}

function legend(kinds) {
  return `<p class="bar small">${kinds.map((k) => `<span><span class="key k${slot(k, kinds)}"></span>${esc(label(k))}</span>`).join(" ")}</p>`;
}

function versionTable(title, rows, kinds, hasClean) {
  if (!rows.length) return "";
  return `<div><h3>${esc(title)}</h3><div class="scroll"><table><tr><th>Version</th>${kindHeads(kinds)}${hasClean ? '<th class="num">Clean</th><th class="num">Crash rate</th>' : ""}</tr>
${rows.slice(0, 15).map((v) => `<tr><td>${v.version ? esc(v.version) : '<span class="muted">unknown</span>'}</td>${kindCells(v, kinds)}${hasClean ? `<td class="num">${n(v.clean)}</td><td class="num">${pct(v.rate)}</td>` : ""}</tr>`).join("")}
</table></div></div>`;
}

/** The first `keep` items as they are; the rest behind a "N more" fold. */
function fold(items, keep, wrap = (x) => x) {
  if (items.length <= keep) return wrap(items.join(""));
  return wrap(items.slice(0, keep).join("")) + `<details class="more"><summary>${items.length - keep} more</summary>${wrap(items.slice(keep).join(""))}</details>`;
}
const kb = (b) => `${n(Math.max(1, Math.round(b / 1024)))} KB`;

/** ModderLords' own test servers: whether each is up, its revisions side by side, and its crash logs. */
function liveSection(servers, filter, opts) {
  if (!servers.length) return "";
  const of = (r, kind) => `<td class="num">${r.kinds[kind] ? n(r.kinds[kind]) : ""}</td>`;
  return `<h2 id="live">Live Servers</h2><p class="muted small">ModderLords' own test servers, counted here and nowhere else on this page. Their logs hold players' names, Steam ids and addresses: keep them private.</p>
${servers.map((s) => {
    const st = s.status;
    const now = st ? `${esc(st.state)}${st.players != null ? `, ${n(st.players)} playing` : ""} <span class="muted small">revision ${n(st.revision)}, last heard ${esc(sentAt(st.updated))}</span>` : '<span class="muted">no status yet</span>';
    const rows = s.revisions.map((r) => `<tr><td>${n(r.revision)}</td><td>${esc(r.first)}</td><td class="num">${r.hours.toFixed(1)}</td><td class="num">${n(r.clean)}</td>
${of(r, "crash")}${of(r, "failed-start")}${of(r, "desync")}${of(r, "join-refused")}<td class="num">${r.perHour == null ? "" : r.perHour.toFixed(2)}</td><td class="num">${r.peak == null ? "" : n(r.peak)}</td>
<td class="wrap small">${r.errors.map((e) => `<code>${esc(e.type)}</code>${e.frame ? ` in <code>${esc(e.frame)}</code>` : ""} <span class="muted">\u00d7${n(e.n)}</span>`).join("<br>")}</td></tr>`).join("");
    const logs = s.logs.length ? `<details><summary>Logs (${s.logs.length})</summary><div class="scroll"><table><tr><th>Sent</th><th>Revision</th><th>What</th><th>Logs</th></tr>
${s.logs.map((b) => `<tr><td>${esc(sentAt(b.uploaded))}</td><td>${n(b.revision)}</td><td>${esc(label(b.kind))}${b.reason ? ` <span class="muted small">${esc(b.reason)}</span>` : ""}</td>
<td>${opts.bundles ? `<a href="/bundle/${esc(b.id)}">Download</a>` : '<span class="muted">needs ADMIN_TOKEN</span>'} <span class="muted small">${kb(b.bytes)}</span></td></tr>`).join("")}</table></div></details>` : "";
    return `<div class="card"><h3>${esc(s.name)}: ${now}</h3>${rows ? `<div class="scroll"><table><tr><th>Revision</th><th>Since</th><th class="num">Hours</th><th class="num">Clean</th><th class="num">Crashes</th><th class="num">Failed starts</th>
<th class="num">Desyncs</th><th class="num">Refused joins</th><th class="num">Problems per hour</th><th class="num">Most players</th><th>Errors</th></tr>${rows}</table></div>` : ""}${logs}</div>`;
  }).join("")}`;
}

export function dashboardPage(d, opts = {}) {
  const { filter, kinds, hasClean } = d;
  const k = kinds.length ? kinds : ["crash"];
  const windows = DAYS.map((days) => `<a class="pill" href="${href(filter, { days })}"${days === filter.days ? ' aria-current="page"' : ""}>${days} days</a>`).join("");
  const chips = [
    filter.mod ? `<a class="pill" href="${href(filter, { mod: null })}" title="Show every mod">Mod: ${esc(filter.mod)} ✕</a>` : "",
    filter.sig ? `<a class="pill" href="${href(filter, { sig: null })}" title="Show every signature">Signature ${esc(filter.sig)} ✕</a>` : "",
  ].join("");

  const tiles = k.map((kind) => `<div class="tile"><span class="small"><span class="key k${slot(kind, k)}"></span>${esc(label(kind))}</span><b>${n(d.totals.kinds[kind])}</b></div>`).join("")
    + (hasClean ? `<div class="tile"><span class="small">Clean sessions</span><b>${n(d.totals.clean)}</b></div>
<div class="tile"><span class="small">Crash rate</span><b>${pct(d.totals.rate)}</b></div>` : "");

  const types = d.types.length > 1 ? `<details><summary>By exception type (${d.types.length})</summary><div class="scroll"><table>
<tr><th>Type</th>${kindHeads(k)}</tr>${d.types.map((t) => `<tr><td><code>${esc(t.key)}</code></td>${kindCells(t, k)}</tr>`).join("")}</table></div></details>` : "";

  const sigList = d.signatures.map((s) => `<div class="card"><h3><code>${esc(s.type)}</code></h3>
<p class="small">${k.filter((x) => s.kinds[x]).map((x) => `<span class="key k${slot(x, k)}"></span>${esc(label(x))} <b>${n(s.kinds[x])}</b>`).join(" &nbsp;")}
<span class="muted"> · ${esc(s.first)} to ${esc(s.last)} · ${n(s.sets)} mod set${s.sets === 1 ? "" : "s"}</span></p>
${s.frames.length ? `<ol class="frames">${s.frames.map((f) => `<li><code>${esc(f)}</code></li>`).join("")}</ol>` : ""}
${s.mods?.length ? `<p class="small">Mods in these reports: ${s.mods.map((m) => `<a href="${href(filter, { mod: m.id })}">${esc(m.id)}</a> <span class="muted">${n(m.n)}/${n(s.events + s.clean)}</span>`).join(", ")}</p>` : ""}
<p class="bar small"><a class="pill" href="${href(filter, { sig: s.sig })}">Only this signature</a>${opts.bundles ? `<a class="pill" href="/bundles?sig=${esc(s.sig)}">Log bundles</a>` : ""}
<span class="muted">${esc(s.sig)}</span></p></div>`);
  const sigs = sigList.length ? fold(sigList, 5) : "";

  const rateHeads = hasClean ? '<th class="num">Clean</th><th class="num">Crash rate</th>' : "";
  const rateCells = (m) => (hasClean ? `<td class="num">${n(m.clean)}</td><td class="num">${pct(m.rate)}</td>` : "");

  const modHead = `<tr><th>Mod</th><th class="num">Versions</th>${kindHeads(k)}${rateHeads}</tr>`;
  const mods = d.mods.length ? fold(d.mods.map((m) => `<tr><td><a href="${href(filter, { mod: m.id })}">${esc(m.id)}</a></td><td class="num">${n(m.versions)}</td>${kindCells(m, k)}${rateCells(m)}</tr>`), 10, (rows) => `<div class="scroll"><table>${modHead}${rows}</table></div>`) : '<p class="muted">No reports in this window.</p>';

  const verHead = `<tr><th>Mod</th><th>Version</th>${kindHeads(k)}${rateHeads}<th>Over time</th></tr>`;
  const modVersions = d.modVersions.length ? fold(d.modVersions.map((m) => `<tr><td><a href="${href(filter, { mod: m.id })}">${esc(m.id)}</a></td><td>${esc(m.version ?? "")}</td>${kindCells(m, k)}${rateCells(m)}<td>${sparkline(m.trend)}</td></tr>`), 10, (rows) => `<div class="scroll"><table>${verHead}${rows}</table></div>`) : '<p class="muted">No reports in this window.</p>';

  const setList = d.modSets.map((s) => `<details class="card"><summary><b>${n(s.events)}</b> report${s.events === 1 ? "" : "s"}
<span class="small">${k.filter((x) => s.kinds[x]).map((x) => `<span class="key k${slot(x, k)}"></span>${n(s.kinds[x])}`).join(" ")}</span>
<span class="muted small"> · ${n(s.mods)} mods${hasClean ? ` · ${n(s.clean)} clean · ${pct(s.rate)}` : ""} · <code>${esc(s.modSet)}</code></span></summary>
<ol class="small">${(s.list ?? []).map((m) => `<li><a href="${href(filter, { mod: m.id })}">${esc(m.id)}</a> <span class="muted">${esc(m.version ?? "")}</span></li>`).join("")}</ol></details>`);
  const sets = setList.length ? fold(setList, 5) : "";

  const mismatches = d.mismatches?.length ? `<h2 id="joins">Refused joins: mods that differed</h2><div class="scroll"><table>
<tr><th>Mod</th><th>Server</th><th>Player</th><th class="num">Reports</th></tr>
${d.mismatches.map((x) => `<tr><td><a href="${href(filter, { mod: x.id })}">${esc(x.id)}</a></td><td>${x.server ? esc(x.server) : '<span class="muted">not running</span>'}</td>
<td>${x.client ? esc(x.client) : '<span class="muted">not running</span>'}</td><td class="num">${n(x.n)}</td></tr>`).join("")}</table></div>` : "";

  const live = liveSection(d.live ?? [], filter, opts);

  const problems = d.problems ?? [];
  // Sends that hosted or joined the same Steam lobby are from the same server run: a player's and the host's.
  const lobbyOf = (b, side) => { const c = b.summary?.[side]; return typeof c === "string" && /^[0-9a-f]{12}$/.test(c) ? c : null; };
  const byLobby = new Map();
  for (const b of problems) for (const side of ["hostedLobby", "joinedLobby"]) {
    const c = lobbyOf(b, side);
    if (c) byLobby.set(c, [...(byLobby.get(c) ?? []), { id: b.id, host: side === "hostedLobby" }]);
  }
  const problemRows = problems.map((b) => {
    const s = b.summary ?? {};
    const mine = [lobbyOf(b, "hostedLobby"), lobbyOf(b, "joinedLobby")].filter(Boolean);
    const others = new Map();
    for (const c of mine) for (const o of byLobby.get(c)) if (o.id !== b.id) others.set(o.id, (others.get(o.id) ?? false) || o.host);
    const linked = others.size ? `<div class="small"><b>Same server run as</b> ${[...others].map(([id, host]) =>
      `<a href="#send-${esc(id)}"><code>${esc(id)}</code></a>${host ? " (host)" : " (player)"}`).join(", ")}</div>` : "";
    const setup = [s.mode, s.modderLords && `ModderLords ${s.modderLords}`, s.game && `game ${s.game}`, s.coop && `Coop ${s.coop}`,
      s.serverCoop && s.serverCoop !== s.coop ? `server Coop ${s.serverCoop}` : null,
      typeof s.mods === "number" ? `${s.mods} mods` : null].filter((x) => typeof x === "string" && x).map(esc).join(" · ");
    const said = typeof s.description === "string" && s.description ? `<div class="said">\u201c${esc(s.description)}\u201d</div>` : "";
    const what = [s.lastLaunch ? `<b>Last launch:</b> ${esc(s.lastLaunch)}` : "", typeof s.warnings === "number" && s.warnings ? `${n(s.warnings)} warning${s.warnings === 1 ? "" : "s"} before it` : "",
      s.triage ? esc(s.triage) : ""].filter(Boolean).join("<br>");
    // What ModderLords hid, refused or left out on that PC, and why (decisions.json in the ZIP).
    const chose = Array.isArray(s.decisions) && s.decisions.length
      ? `<div class="small"><b>ModderLords chose:</b><ul>${s.decisions.filter((d) => typeof d === "string").map((d) => `<li>${esc(d)}</li>`).join("")}</ul></div>` : "";
    // What is different from the last launch that worked (launch-changes.txt): a heading line, then "- change" lines.
    const since = Array.isArray(s.since) && s.since.length
      ? `<div class="small">${s.since.filter((l) => typeof l === "string").map((l) => l.startsWith("- ") ? `&bull; ${esc(l.slice(2))}` : `<b>${esc(l)}</b>`).join("<br>")}</div>` : "";
    return `<tr id="send-${esc(b.id)}"><td>${esc(sentAt(b.uploaded))}</td><td><code>${esc(b.id)}</code><br><span class="muted small">${kb(b.bytes)}</span></td>
<td class="wrap small">${said}${setup || '<span class="muted">No summary (sent before summaries)</span>'}${what ? `<br><span class="muted">${what}</span>` : ""}${since}${chose}${linked}</td>
<td>${opts.bundles ? `<a href="/bundle/${esc(b.id)}">Download</a>` : '<span class="muted">needs ADMIN_TOKEN</span>'}</td></tr>`;
  });
  const problemSection = filter.mod || filter.sig ? "" : `<h2 id="problems">Sent from I have a problem <span class="count">${n(problems.length)}</span></h2>
<p class="muted small">Logs a player sent with I have a problem's Send. They come with no crash report, so they are not under any signature. The player's id is the one Send showed them. A quote is what the player typed under Describe what happened. Sends from the same Steam lobby (a player's and the host's, one server run) link to each other.</p>
${problems.length ? fold(problemRows, 10, (rows) => `<div class="scroll"><table><tr><th>Sent</th><th>Id</th><th>What it is</th><th></th></tr>${rows}</table></div>`) : '<p class="muted">None in this window.</p>'}`;

  const exitKinds = k.filter((x) => ["crash", "failed-start", "game-crash"].includes(x));
  const exitList = (d.exitCodes ?? []).map((e) => {
    const m = meaningOf(e.code);
    return `<tr><td><code>${esc(e.code)}</code></td><td class="wrap">${m ? `<b>${esc(m[0])}</b><br><span class="small">${esc(m[1])}</span>` : '<span class="muted">Not one the page knows.</span>'}</td>${kindCells(e, exitKinds)}</tr>`;
  });
  const exitSection = exitList.length ? `<h2 id="exits">Exit codes</h2><p class="muted small">How crashes, failed starts and game crashes ended. A code with no stack trace means the log bundle is the only lead.</p>
${fold(exitList, 8, (rows) => `<div class="scroll"><table><tr><th>Code</th><th>What it means</th>${kindHeads(exitKinds)}</tr>${rows}</table></div>`)}` : "";

  const jump = [live ? ["live", "Live Servers"] : null, filter.mod || filter.sig ? null : ["problems", "Report a problem"], ["time", "Over time"], exitList.length ? ["exits", "Exit codes"] : null, ["signatures", "Signatures"], ["mods", "Mods"],
    ["sets", "Mod sets"], d.mismatches?.length ? ["joins", "Refused joins"] : null, ["versions", "Versions"]]
    .filter(Boolean).map(([id, t]) => `<a href="#${id}">${t}</a>`).join("");

  const body = `<h1>ModderLords reports</h1>
<nav class="bar">${windows}${chips}<a class="pill" href="/logout">Sign out</a></nav>
<p class="muted small">From ${esc(d.since)}${filter.mod ? `, reports with ${esc(filter.mod)}` : ""}${filter.sig ? ", one signature" : ""}. Days are UTC, as the reports store them.</p>
<div class="tiles">${tiles}</div>
<nav class="bar jump">${jump}</nav>
${live}
${problemSection}
<h2 id="time">Over time</h2>${legend(k)}${dailyChart(d.daily, k)}
<details><summary class="small">As a table</summary><div class="scroll"><table><tr><th>Day</th>${kindHeads(k)}${hasClean ? '<th class="num">Clean</th>' : ""}</tr>
${d.daily.filter((x) => x.events || x.clean).reverse().map((x) => `<tr><td>${esc(x.key)}</td>${kindCells(x, k)}${hasClean ? `<td class="num">${n(x.clean)}</td>` : ""}</tr>`).join("")}</table></div></details>
${exitSection}
<h2 id="signatures">Top signatures <span class="count">${n(d.signatures.length)}</span></h2>${types}${sigs || '<p class="muted">No signatures in this window.</p>'}
<h2 id="mods">Most common mods</h2>${mods}
<h3 style="margin-top:16px">By version</h3>${modVersions}
<h2 id="sets">Mod sets</h2><p class="muted small">The same mods at the same versions in the same order are one set.</p>${sets || '<p class="muted">No reports in this window.</p>'}
${mismatches}
<h2 id="versions">Versions</h2><div class="tiles" style="grid-template-columns:repeat(auto-fill,minmax(300px,1fr))">
${versionTable("ModderLords", d.versions.modderLords, k, hasClean)}${versionTable("Coop", d.versions.coop, k, hasClean)}${versionTable("Game", d.versions.game, k, hasClean)}</div>
<p class="muted small">${hasClean ? "Crash rate: the server's crashes and failed starts per clean session, as the app's crash notes count it. " : "Crash rates appear once servers send clean-session counts (1.14.0). "}
The game's own modules and Coop are left out of the mod lists. Reports hold mod ids and versions, product versions, the kind of event,
an exception type with method names, the exit code and how long the server ran: nothing about who sent them.</p>`;
  return shell("ModderLords reports", body);
}

export function bundlesPage(sig, bundles, problem) {
  const rows = (bundles ?? []).map((b) => {
    const id = String(b.id ?? "");
    const r = b.report && typeof b.report === "object" ? b.report : {};
    const facts = [sentAt(b.uploaded), typeof b.bytes === "number" ? `${Math.max(1, Math.round(b.bytes / 1024))} KB` : null, r.kind,
      r.signature?.type, r.versions?.modderLords && `ModderLords ${r.versions.modderLords}`, r.versions?.coop && `Coop ${r.versions.coop}`,
      typeof r.mods === "number" ? `${r.mods} mods` : null].filter((x) => typeof x === "string" && x).map(esc).join(" · ");
    return /^[A-Za-z0-9_-]{1,80}$/.test(id) ? `<li><a href="/bundle/${esc(id)}">Bundle ${esc(id)}</a> <span class="muted small">${facts}</span></li>` : "";
  }).join("");
  return shell("Log bundles", `<h1>Log bundles</h1><nav class="bar"><a class="pill" href="/?sig=${esc(sig)}">Back to the signature</a></nav>
<p class="muted small">Signature <code>${esc(sig)}</code>. Bundles are redacted logs that hosts chose to send. Keep them private: never paste them into an issue.</p>
${problem ? `<p>${esc(problem)}</p>` : rows ? `<ul>${rows}</ul>` : '<p class="muted">No bundles for this signature.</p>'}`);
}
