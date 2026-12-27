// The board's pages, built on the server. Every value from the database or a form goes through esc(). The public page
// runs no script of its own; the only script is Cloudflare Turnstile's, when it is set up.

import { findMod, money, readWhy, readFeatures, PUBLIC_STATUSES, STATUSES, SIZES, AUTHOR_STATUSES, LIMITS } from "./data.js";

export const esc = (v) => String(v ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);

const LABEL = { funding: "Taking donations", in_progress: "In progress", released: "Released", hidden: "Hidden" };
const AUTHOR_LABEL = { not_told: "Author not yet told", told: "Author told", agreed: "Author agreed", objected: "Author objected" };
const SIZE_LABEL = { small: "Small", medium: "Medium", large: "Large", huge: "Huge" };

const CSS = `
*{box-sizing:border-box}body{margin:0;background:#15171a;color:#e8e6e1;font:16px/1.5 system-ui,-apple-system,"Segoe UI",sans-serif}
a{color:#f0b35a}a:hover{color:#ffd08a}
.wrap{max-width:1120px;margin:0 auto;padding:48px 24px 80px;display:flex;flex-direction:column;gap:36px}
h1,h2{color:#f5f3ee;margin:0;line-height:1.2}h1{font-size:40px}h2{font-size:22px}
.eyebrow{font-size:13px;letter-spacing:.12em;text-transform:uppercase;color:#f0b35a;font-weight:600}
.lead{color:#b9b6ae;max-width:640px;margin:0}
.head{display:flex;flex-wrap:wrap;gap:24px;justify-content:space-between;align-items:flex-end}
.btn{display:inline-flex;align-items:center;justify-content:center;min-height:44px;padding:0 20px;border-radius:10px;background:#f0b35a;color:#1a1408;font-weight:600;text-decoration:none;border:0;font-size:15px;cursor:pointer}
.btn:hover{background:#ffd08a;color:#1a1408}.btn.line{background:transparent;color:#f0b35a;border:1px solid #f0b35a}
.stats{display:grid;grid-template-columns:repeat(auto-fit,minmax(200px,1fr));gap:16px}
.card{background:#1e2126;border:1px solid #2c3037;border-radius:14px;padding:20px}
.stat small{color:#9d9a92;font-size:13px}.stat b{display:block;font-size:30px;margin-top:4px}
.filters{display:flex;flex-wrap:wrap;gap:8px}
.filters a{display:inline-flex;align-items:center;min-height:44px;padding:0 18px;border-radius:999px;border:1px solid #3a3f47;color:#c9c6be;text-decoration:none;font-size:14px}
.filters a.on{background:#f0b35a;border-color:#f0b35a;color:#1a1408}
.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(320px,1fr));gap:20px}
.mod{display:flex;flex-direction:column;gap:12px}.mod .top{display:flex;justify-content:space-between;gap:12px;align-items:flex-start}
.badge{flex:none;font-size:12px;font-weight:600;padding:4px 10px;border-radius:999px}
.funding{background:#3a2c12;color:#f0b35a}.in_progress{background:#132a3a;color:#7cc4f0}.released{background:#163221;color:#7fd6a0}.hidden{background:#2c3037;color:#c9c6be}
.meta{font-size:13px;color:#9d9a92}.bar{height:10px;border-radius:999px;background:#2c3037;overflow:hidden}.bar i{display:block;height:100%;border-radius:999px}
.bar .funding{background:#f0b35a}.bar .in_progress{background:#7cc4f0}.bar .released{background:#7fd6a0}
.sum{display:flex;justify-content:space-between;font-size:14px;color:#9d9a92}.sum b{color:#f5f3ee}
.how{display:flex;flex-wrap:wrap;gap:32px}.how>*{flex:1 1 320px}.how ol{padding-left:20px;margin:12px 0 0;color:#c9c6be;display:flex;flex-direction:column;gap:8px}
form.stack{display:flex;flex-direction:column;gap:14px}
label{display:flex;flex-direction:column;gap:6px;font-size:14px;color:#c9c6be}
input,textarea,select{min-height:44px;padding:8px 12px;border-radius:8px;border:1px solid #3a3f47;background:#15171a;color:#f5f3ee;font:15px system-ui,sans-serif}
.trap{position:absolute;left:-9999px;width:1px;height:1px;overflow:hidden}
.msg{padding:14px 18px;border-radius:10px;background:#163221;color:#7fd6a0}.msg.bad{background:#3a1616;color:#f0a0a0}
.empty{color:#9d9a92}.mod.wanted{border-color:#f0b35a;box-shadow:0 0 0 2px #f0b35a55}
table{width:100%;border-collapse:collapse;font-size:14px}td,th{padding:8px;border-bottom:1px solid #2c3037;text-align:left;vertical-align:top}
.row{display:flex;flex-wrap:wrap;gap:8px;align-items:flex-end}.row label{flex:1 1 140px}
.scroll{overflow-x:auto}
.why{border-top:1px solid #2c3037;padding-top:10px;font-size:14px;color:#c9c6be}
.why summary{cursor:pointer;padding:12px 0;color:#f0b35a;font-weight:600}
.why summary:focus-visible{outline:2px solid #f0b35a;outline-offset:2px;border-radius:6px}
.why h3{margin:14px 0 4px;font-size:13px;letter-spacing:.06em;text-transform:uppercase;color:#9d9a92;font-weight:600}
.feat{display:grid;gap:8px}.bar.two{display:flex}.bar.two i{border-radius:0}
.why .states{list-style:none;padding:0}.states li{display:flex;justify-content:space-between;align-items:center;gap:10px;padding:8px 0;border-top:1px solid #2c3037}
.states small{display:block;color:#9d9a92;font-size:12px}.st{font-style:normal;font-size:12px;white-space:nowrap;padding:2px 9px;border-radius:999px;background:#2c3037;color:#c9c6be}
.st.working{background:#1d3a2a;color:#9fe3b8}.st.in_progress{background:#1c3446;color:#a5d8f5}.st.off{background:#40331a;color:#f3cd8c}.st.blocked{background:#44201f;color:#f5aaa5}
.why p{margin:0 0 6px;line-height:1.5}.why ul{margin:0;padding-left:20px;line-height:1.6}.why b{color:#f5f3ee}
`;

function shell(title, body, { turnstile = false } = {}) {
  return `<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>${esc(title)}</title><style>${CSS}</style>${turnstile ? '<script src="https://challenges.cloudflare.com/turnstile/v0/api.js" async defer></script>' : ""}</head>
<body><main class="wrap">${body}</main></body></html>`;
}

const SIZE_WORD = { small: "a small", medium: "a medium", large: "a large", huge: "a huge" };

/** The "why it's this size" section of a card: closed until opened, and plain text throughout. */
function whyBlock(m) {
  const w = readWhy(m.why);
  if (!w) return "";
  const total = w.work.reduce((n, x) => n + x.count, 0);
  const work = w.work.length
    ? `<h3>The work</h3><p>${total} thing${total === 1 ? "" : "s"} to make work in Coop:</p><ul>${w.work.map((x) => `<li><b>${x.count}</b> ${esc(x.label)}</li>`).join("")}</ul>` : "";
  const off = w.off.length ? `<h3>May be switched off in Coop</h3><ul>${w.off.map((x) => `<li>${esc(x)}</li>`).join("")}</ul>` : "";
  const versions = [w.mod_version && `mod version ${esc(w.mod_version)}`, w.coop_version && `Coop ${esc(w.coop_version)}`].filter(Boolean).join(", ");
  const when = w.assessed || versions ? `<p class="meta">Looked at${w.assessed ? ` on ${esc(w.assessed)}` : ""}${versions ? `: ${versions}` : ""}. An estimate from reading the mod, before any work starts.</p>` : "";
  return `<details class="why"><summary>Why it&#39;s ${SIZE_WORD[m.size]} project</summary>
${w.does ? `<h3>What the mod does</h3><p>${esc(w.does)}</p>` : ""}<h3>Why this size</h3><p>${esc(w.why)}</p>${work}${off}${when}</details>`;
}

const STATE_LABEL = { working: "Working", in_progress: "In progress", off: "Off for now", blocked: "Blocked", not_started: "Not started" };

/** How far the patch is: a bar and a line that are always shown, and the feature list, closed until opened. */
function featureBlock(m) {
  const list = readFeatures(m.features);
  if (!list.length) return "";
  const total = list.reduce((n, f) => n + f.count, 0);
  const of = (state) => list.filter((f) => f.state === state).reduce((n, f) => n + f.count, 0);
  const working = of("working"), doing = of("in_progress");
  const pct = (n) => Math.round((n / total) * 1000) / 10;
  return `<div class="feat"><div class="bar two" role="img" aria-label="${working} of ${total} working, ${doing} in progress"><i class="released" style="width:${pct(working)}%"></i><i class="in_progress" style="width:${pct(doing)}%"></i></div>
<div class="sum"><span><b>${working} of ${total}</b> feature${total === 1 ? "" : "s"} working in Coop</span></div>
<details class="why"><summary>What works so far</summary><ul class="states">${list.map((f) => `<li><span>${esc(f.label)}${f.note ? `<small>${esc(f.note)}</small>` : ""}</span><em class="st ${f.state}">${STATE_LABEL[f.state]}</em></li>`).join("")}</ul></details></div>`;
}

function modCard(m, supportUrl, wanted = false) {
  const pct = m.goal_cents ? Math.min(100, Math.round((m.raised_cents / m.goal_cents) * 100)) : 0;
  const progress = m.goal_cents
    ? `<div class="bar"><i class="${m.status}" style="width:${pct}%"></i></div>
<div class="sum"><span><b>${money(m.raised_cents)}</b> of ${money(m.goal_cents)}</span><span>${m.backers} donor${m.backers === 1 ? "" : "s"}</span></div>
<div class="meta">Target: a best guess at the AI usage this patch needs.</div>`
    : `<div class="sum"><span><b>${money(m.raised_cents)}</b> donated</span><span>${m.backers} donor${m.backers === 1 ? "" : "s"}</span></div>`;
  const action = m.status === "released" && m.release_link
    ? `<a class="btn line" href="${esc(m.release_link)}" rel="noopener">Download free</a>`
    : m.status === "funding" ? `<a class="btn line" href="${esc(supportUrl)}" rel="noopener">Donate</a>` : "";
  const name = m.link ? `<a href="${esc(m.link)}" rel="noopener nofollow">${esc(m.name)}</a>` : esc(m.name);
  return `<article class="card mod${wanted ? " wanted" : ""}" id="mod-${Number(m.id)}">
<div class="top"><h2>${name}</h2><span class="badge ${m.status}">${LABEL[m.status]}</span></div>
<div class="meta">${SIZE_LABEL[m.size]}${m.note ? ` · ${esc(m.note)}` : ""}</div>
${featureBlock(m)}
${whyBlock(m)}
${progress}
${action}
<div class="meta">Not affiliated with or endorsed by the mod&#39;s author.</div></article>`;
}

export function boardPage(mods, { filter = "all", supportUrl, siteKey, message, wanted } = {}) {
  // The mod the visitor came for goes first, whatever the filter, so its Donate button is the first thing they see.
  const match = wanted?.name || wanted?.link ? findMod(mods, wanted) : null;
  const shown = [...(match ? [match] : []), ...(filter === "all" ? mods : mods.filter((m) => m.status === filter)).filter((m) => m !== match)];
  const ask = match ? null : wanted?.name || wanted?.link ? wanted : null;
  const came = match
    ? `<div class="msg" role="status">${esc(match.name)} is on the board, first below.${match.status === "funding" ? " To donate toward it, put its name in your Buy Me a Coffee message." : ""}</div>`
    : ask ? `<div class="msg" role="status">${ask.name ? esc(ask.name) : "That mod"} isn&#39;t on the board yet. <a href="#request">Request it</a>: the form is filled in for you.</div>` : "";
  const filters = ["all", ...PUBLIC_STATUSES].map((f) =>
    `<a href="/${f === "all" ? "" : `?status=${f}`}" class="${f === filter ? "on" : ""}"${f === filter ? ' aria-current="page"' : ""}>${f === "all" ? "All" : LABEL[f]}</a>`).join("");
  const msg = message ? `<div class="msg${message.bad ? " bad" : ""}" role="status">${esc(message.text)}</div>` : "";
  return shell("Help bring a mod to Coop · ModderLords", `
<header class="head"><div style="flex:1 1 520px;display:flex;flex-direction:column;gap:10px">
<div class="eyebrow">ModderLords Coop patches</div>
<h1>Help bring your favourite mod to Coop</h1>
<p class="lead">Donations pay for the AI usage it takes to make a Coop patch. Each mod&#39;s target is my best guess at that usage, not a price and not a guarantee. When a mod&#39;s donations are enough, I work on it and release the patch free for everyone. A donation doesn&#39;t buy the patch or anything else.</p>
</div><a class="btn" href="#request">Request a mod</a></header>
${msg}${came}
<section class="stats" aria-label="Totals">
<div class="card stat"><small>Taking donations</small><b>${mods.filter((m) => m.status === "funding").length}</b></div>
<div class="card stat"><small>Patches released</small><b>${mods.filter((m) => m.status === "released").length}</b></div>
</section>
<nav class="filters" aria-label="Filter by status">${filters}</nav>
<section class="grid">${shown.length ? shown.map((m) => modCard(m, supportUrl, m === match)).join("") : '<p class="empty">Nothing here yet.</p>'}</section>
<section id="request" class="card how">
<div><h2>How it works</h2><ol>
<li>Request a mod. I check how big the job is.</li>
<li>It goes on the board.</li>
<li>Donate on Buy Me a Coffee and put the mod's name in your message. Donors get no early access or extras: everyone gets the same free patch.</li>
<li>When a mod's donations are enough, I build it, test it in a real Coop game, and release it free.</li>
<li>Small fixes are free when I can get to them. If a game or Coop update means heavy rework, it may need more donations.</li>
<li>A target is an estimate of the AI usage a patch needs. If the work takes less, the rest goes toward the next mod.</li>
</ol></div>
<form class="stack" method="post" action="/request">
<h2>Request a mod</h2>
<label>Mod name<input name="mod_name" required maxlength="${LIMITS.name}"${ask?.name ? ` value="${esc(ask.name)}"` : ""}></label>
<label>Workshop or Nexus link<input name="link" type="url" maxlength="${LIMITS.link}" placeholder="https://"${ask?.link ? ` value="${esc(ask.link)}"` : ""}></label>
<label>What breaks in Coop?<textarea name="details" rows="3" maxlength="${LIMITS.details}"></textarea></label>
<label>Contact, optional (e.g. Discord name)<input name="contact" maxlength="${LIMITS.contact}"></label>
<div class="trap" aria-hidden="true"><label>Leave empty<input name="website" tabindex="-1" autocomplete="off"></label></div>
${siteKey ? `<div class="cf-turnstile" data-sitekey="${esc(siteKey)}" data-theme="dark"></div>` : ""}
<button class="btn" type="submit">Send request</button>
</form></section>`, { turnstile: Boolean(siteKey) });
}

export function loginPage(error) {
  return shell("Sign in · Commissions", `<h1>Commissions admin</h1>
${error ? `<div class="msg bad" role="alert">${esc(error)}</div>` : ""}
<form class="stack card" method="post" action="/admin/login" style="max-width:420px">
<label>Admin token<input name="token" type="password" autocomplete="current-password" required></label>
<button class="btn" type="submit">Sign in</button></form>`);
}

export const notSetUpPage = () => shell("Not set up", "<h1>Not set up</h1><p>Set the ADMIN_TOKEN secret (24 characters or more).</p>");

const opts = (list, current, labels) => list.map((v) => `<option value="${v}"${v === current ? " selected" : ""}>${labels[v]}</option>`).join("");
const dollars = (c) => (c / 100).toFixed(2);

function modForm(m = {}) {
  const id = m.id ? `<input type="hidden" name="id" value="${m.id}">` : "";
  return `<form class="stack" method="post" action="/admin/mod">${id}
<div class="row"><label>Name<input name="name" required maxlength="${LIMITS.name}" value="${esc(m.name)}"></label>
<label>Mod link<input name="link" maxlength="${LIMITS.link}" value="${esc(m.link)}"></label></div>
<div class="row"><label>Size<select name="size">${opts(SIZES, m.size ?? "medium", SIZE_LABEL)}</select></label>
<label>Status<select name="status">${opts(STATUSES, m.status ?? "hidden", LABEL)}</select></label>
<label>Author<select name="author_status">${opts(AUTHOR_STATUSES, m.author_status ?? "not_told", AUTHOR_LABEL)}</select></label>
<label>Target ($, 0 = none)<input name="goal" inputmode="decimal" value="${dollars(m.goal_cents ?? 0)}"></label>
<label>Raised ($)<input name="raised" inputmode="decimal" value="${dollars(m.raised_cents ?? 0)}"></label>
<label>Donors<input name="backers" inputmode="numeric" value="${m.backers ?? 0}"></label></div>
<div class="row"><label>Public note<input name="note" maxlength="${LIMITS.note}" value="${esc(m.note)}"></label>
<label>Release link<input name="release_link" maxlength="${LIMITS.link}" value="${esc(m.release_link)}"></label></div>
<label>Why it&#39;s this size (public; paste the board text from the Foundry, or leave empty)<textarea name="why" rows="5" maxlength="${LIMITS.why}" spellcheck="false">${esc(m.why)}</textarea></label>
<div class="row"><button class="btn" type="submit">${m.id ? "Save" : "Add mod"}</button></div></form>`;
}

export function adminPage(mods, requests, message) {
  const modRows = mods.map((m) => `<section class="card stack" style="display:flex;flex-direction:column;gap:14px">
<div class="top" style="display:flex;justify-content:space-between;gap:12px"><h2>${esc(m.name)}</h2><span><span class="badge ${m.status}">${LABEL[m.status]}</span> <span class="badge hidden">${AUTHOR_LABEL[m.author_status]}</span></span></div>
<form class="row" method="post" action="/admin/mod/${m.id}/payment">
<label>Add a donation ($)<input name="amount" inputmode="decimal" required></label>
<label style="flex:0 0 auto;flex-direction:row;align-items:center"><input type="checkbox" name="new_backer" value="1" checked style="min-height:auto"> New donor</label>
<button class="btn" type="submit">Add</button></form>
<details><summary>Edit</summary>${modForm(m)}
<form method="post" action="/admin/mod/${m.id}/delete" style="margin-top:12px"><button class="btn line" type="submit">Delete this mod</button></form></details>
</section>`).join("");
  const reqRows = requests.map((r) => `<tr><td>${esc(r.received.slice(0, 10))}</td><td>${esc(r.mod_name)}</td>
<td>${r.link ? `<a href="${esc(r.link)}" rel="noopener noreferrer nofollow">link</a>` : ""}</td><td>${esc(r.details)}</td><td>${esc(r.contact)}</td>
<td><form method="post" action="/admin/request/${r.id}/promote"><button class="btn line" type="submit">Add to board (hidden)</button></form>
<form method="post" action="/admin/request/${r.id}/delete" style="margin-top:6px"><button class="btn line" type="submit">Delete</button></form></td></tr>`).join("");
  return shell("Admin · Commissions", `<div class="head"><h1>Commissions admin</h1><div class="row"><a class="btn line" href="/">View board</a>
<form method="post" action="/admin/logout"><button class="btn line" type="submit">Sign out</button></form></div></div>
${message ? `<div class="msg" role="status">${esc(message)}</div>` : ""}
<section class="card"><h2>Requests</h2><p class="meta">Links are from the public. Treat them as untrusted.</p>
${requests.length ? `<div class="scroll"><table><thead><tr><th>Date</th><th>Mod</th><th>Link</th><th>Details</th><th>Contact</th><th></th></tr></thead><tbody>${reqRows}</tbody></table></div>` : '<p class="empty">No requests.</p>'}</section>
<section class="card"><h2>Add a mod</h2>${modForm()}</section>
${modRows}`);
}
