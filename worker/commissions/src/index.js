// The commissions board: a public page of the mods being funded for a free Coop patch, a request form, and an admin
// page for the maintainer.
//
// Bindings (wrangler.toml):
//   DB                  D1 database, tables in schema.sql
//   SUPPORT_URL         where "Donate" goes (Buy Me a Coffee)
//   TURNSTILE_SITE_KEY  public key for the form's Turnstile check; empty = no check (local dev only)
//   TURNSTILE_SECRET    secret: Turnstile's server key
//   ADMIN_TOKEN         secret: what the maintainer types to sign in (24 characters or more)
//   IP_SALT             secret: salts the rate-limit hash, so no IP is stored
//   FOUNDRY_KEY         secret, optional: lets the maintainer's Foundry app read requests and publish (api.js)
//
// SECURITY. Every POST must come from this site (Origin check) and the admin cookie is SameSite=Strict, so other sites
// cannot drive the admin forms. Every value shown is escaped (page.js) and every SQL value bound (data.js). Requests
// are never shown publicly. Links must be http(s).

import { signedIn, sessionCookie, clearCookie, same, weakToken } from "./auth.js";
import * as data from "./data.js";
import { boardPage, loginPage, notSetUpPage, adminPage } from "./page.js";
import { flagDiscord, plain } from "./notify.js";
import { handleApi } from "./api.js";

const BASE = {
  "Referrer-Policy": "same-origin",
  "X-Content-Type-Options": "nosniff",
};
const CSP_PUBLIC = "default-src 'none'; style-src 'unsafe-inline'; script-src https://challenges.cloudflare.com; frame-src https://challenges.cloudflare.com; connect-src https://challenges.cloudflare.com; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
const CSP_ADMIN = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";

const html = (status, body, csp, extra = {}) => new Response(body, {
  status, headers: { ...BASE, "Content-Security-Policy": csp, "Content-Type": "text/html; charset=utf-8", ...extra },
});
const admin = (status, body, extra = {}) =>
  html(status, body, CSP_ADMIN, { "Cache-Control": "no-store", "X-Robots-Tag": "noindex, nofollow", ...extra });
const redirect = (to, extra = {}) => new Response(null, { status: 303, headers: { ...BASE, Location: to, ...extra } });

const MESSAGES = {
  sent: { text: "Thanks! Your request is in. I'll look at it and let the mod's author know." },
  limit: { text: "Too many requests just now. Please try again later.", bad: true },
  invalid: { text: "Please give the mod's name.", bad: true },
  check: { text: "The human check did not pass. Please try again.", bad: true },
};
const DONE = { saved: "Saved.", paid: "Donation added.", deleted: "Deleted.", promoted: "Added to the board as hidden. Tell the author, then set its status (and a goal, if you want one).", bad: "That did not look right; nothing changed.", why: 'The "why this size" text was not saved and nothing else changed: it must be the JSON the Foundry writes, with a "why", under 4,000 characters.' };

/** A POST from another site is refused. Browsers say so in Sec-Fetch-Site; older ones only send Origin. */
function fromHere(request, url) {
  const site = request.headers.get("Sec-Fetch-Site");
  if (site) return site === "same-origin";
  return request.headers.get("Origin") === url.origin;
}

async function ipHash(request, salt) {
  const ip = request.headers.get("CF-Connecting-IP") || "unknown";
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(`${salt}:${ip}`));
  return [...new Uint8Array(digest)].map((b) => b.toString(16).padStart(2, "0")).join("").slice(0, 32);
}

async function turnstileOk(env, token, request) {
  if (!env.TURNSTILE_SITE_KEY) return true;
  if (!env.TURNSTILE_SECRET || typeof token !== "string" || !token) return false;
  const body = new FormData();
  body.append("secret", env.TURNSTILE_SECRET);
  body.append("response", token);
  const ip = request.headers.get("CF-Connecting-IP");
  if (ip) body.append("remoteip", ip);
  try {
    const res = await fetch("https://challenges.cloudflare.com/turnstile/v0/siteverify", { method: "POST", body });
    return (await res.json()).success === true;
  } catch {
    return false;
  }
}

async function handleRequest(request, env) {
  const form = await request.formData().catch(() => null);
  if (!form) return redirect("/?m=invalid#request");
  if (data.clean(form.get("website"), 10)) return redirect("/?m=sent#request"); // a bot filled the hidden field
  if (!(await turnstileOk(env, form.get("cf-turnstile-response"), request))) return redirect("/?m=check#request");
  const name = data.clean(form.get("mod_name"), data.LIMITS.name);
  if (!name) return redirect("/?m=invalid#request");
  const hash = await ipHash(request, env.IP_SALT || "");
  if (!(await data.mayRequest(env.DB, hash))) return redirect("/?m=limit#request");
  await data.addRequest(env.DB, {
    mod_name: name,
    link: data.cleanLink(form.get("link")),
    details: data.clean(form.get("details"), data.LIMITS.details),
    contact: data.clean(form.get("contact"), data.LIMITS.contact),
  });
  await data.noteRequest(env.DB, hash);
  // Only the mod's name and link: what the sender wrote about themselves stays on the admin page.
  await flagDiscord(env, `Board: someone asked for a Coop patch for **${plain(name)}**`, data.cleanLink(form.get("link")));
  return redirect("/?m=sent#request");
}

const intIn = (v, max = 1e9) => (/^\d{1,9}$/.test(String(v ?? "").trim()) ? Math.min(Number(v), max) : null);

function modFrom(form) {
  const goal = data.parseMoney(form.get("goal") ?? "0");
  const raised = data.parseMoney(form.get("raised") ?? "0");
  const backers = intIn(form.get("backers") ?? "0");
  const name = data.clean(form.get("name"), data.LIMITS.name);
  const size = form.get("size"), status = form.get("status"), author = form.get("author_status") ?? "not_told";
  if (!name || goal === null || raised === null || backers === null || !data.SIZES.includes(size) || !data.STATUSES.includes(status) || !data.AUTHOR_STATUSES.includes(author)) return null;
  const id = form.get("id") ? intIn(form.get("id")) : null;
  const why = data.cleanWhy(form.get("why"));
  if (why.error) return { error: why.error };
  return {
    why: why.value ? JSON.stringify(why.value) : null,
    id, name, size, status, author_status: author, goal_cents: goal, raised_cents: raised, backers,
    link: data.cleanLink(form.get("link")),
    note: data.clean(form.get("note"), data.LIMITS.note),
    release_link: data.cleanLink(form.get("release_link")),
  };
}

async function handleAdmin(request, env, url) {
  const token = env.ADMIN_TOKEN;
  if (weakToken(token)) return admin(503, notSetUpPage());
  const path = url.pathname;
  const post = request.method === "POST";
  if (post && !fromHere(request, url)) return admin(403, "Refused: that form did not come from this site.");

  if (path === "/admin/login") {
    if (!post) return redirect("/admin");
    const form = await request.formData().catch(() => null);
    const typed = form?.get("token");
    if (!same(typeof typed === "string" ? typed : "", token)) return admin(401, loginPage("That is not the token."));
    return redirect("/admin", { "Set-Cookie": await sessionCookie(token) });
  }
  if (path === "/admin/logout" && post) return redirect("/", { "Set-Cookie": clearCookie });

  if (!(await signedIn(request, token))) return admin(path === "/admin" ? 200 : 401, loginPage());

  if (path === "/admin" && !post) {
    const [mods, requests] = await Promise.all([data.allMods(env.DB), data.allRequests(env.DB)]);
    return admin(200, adminPage(mods, requests, DONE[url.searchParams.get("done")], { tab: url.searchParams.get("tab") ?? "mods", modId: url.searchParams.get("mod") ?? undefined }));
  }
  if (!post) return admin(405, "Use POST.", { Allow: "POST" });
  const form = await request.formData().catch(() => null);
  if (!form) return redirect("/admin?done=bad");

  if (path === "/admin/mod") {
    const mod = modFrom(form);
    if (!mod) return redirect("/admin?done=bad");
    if (mod.error) return redirect("/admin?done=why");
    await data.saveMod(env.DB, mod);
    return redirect(`/admin?done=saved${mod.id ? `&mod=${mod.id}` : ""}`);
  }
  let m;
  if ((m = path.match(/^\/admin\/mod\/(\d{1,9})\/payment$/))) {
    const cents = data.parseMoney(form.get("amount") ?? "");
    if (!cents) return redirect(`/admin?done=bad&mod=${Number(m[1])}`);
    await data.addPayment(env.DB, Number(m[1]), cents, form.get("new_backer") === "1");
    return redirect(`/admin?done=paid&mod=${Number(m[1])}`);
  }
  if ((m = path.match(/^\/admin\/mod\/(\d{1,9})\/delete$/))) {
    await data.deleteMod(env.DB, Number(m[1]));
    return redirect("/admin?done=deleted");
  }
  if ((m = path.match(/^\/admin\/request\/(\d{1,9})\/(promote|delete)$/))) {
    if (m[2] === "delete") { await data.deleteRequest(env.DB, Number(m[1])); return redirect("/admin?tab=requests&done=deleted"); }
    return redirect(`/admin?tab=requests&done=${(await data.promoteRequest(env.DB, Number(m[1]))) ? "promoted" : "bad"}`);
  }
  return admin(404, "Not found.");
}

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (!env.DB) return new Response("The DB database is not bound.", { status: 503 });
    if (url.pathname === "/admin" || url.pathname.startsWith("/admin/")) return handleAdmin(request, env, url);
    if (url.pathname.startsWith("/api/")) return handleApi(request, env, url);

    if (url.pathname === "/request") {
      if (request.method !== "POST") return redirect("/#request");
      if (!fromHere(request, url)) return new Response("Refused.", { status: 403, headers: BASE });
      return handleRequest(request, env);
    }
    if (url.pathname === "/" && request.method === "GET") {
      const status = url.searchParams.get("status");
      const filter = data.PUBLIC_STATUSES.includes(status) ? status : "all";
      const mods = await data.publicMods(env.DB);
      // ?mod=&link=: the ModderLords app sends players here for one mod. Its card goes first, or the form is filled in.
      const wanted = { name: data.clean(url.searchParams.get("mod"), data.LIMITS.name), link: data.cleanLink(url.searchParams.get("link")) };
      return html(200, boardPage(mods, {
        filter, wanted, supportUrl: env.SUPPORT_URL, siteKey: env.TURNSTILE_SITE_KEY,
        message: MESSAGES[url.searchParams.get("m")],
      }), CSP_PUBLIC, { "Cache-Control": "no-cache" });
    }
    return new Response("Not found.", { status: 404, headers: BASE });
  },
};
