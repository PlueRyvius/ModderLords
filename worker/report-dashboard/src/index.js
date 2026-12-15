// ModderLords' private report dashboard: one page over the anonymous crash, failed-start and desync reports that the
// compat-intake worker stores (worker/compat-intake/src/reports.js), for the maintainer only.
//
// Bindings (wrangler.toml):
//   REPORTS          the intake's D1 database, read only (this worker runs SELECTs and nothing else)
//   INTAKE           service binding to the intake worker, for the admin log-bundle endpoints (a workers.dev fetch
//                    between two workers of one account is refused with a 404)
//   INTAKE_URL       the intake's address; with INTAKE bound it only builds the URLs
//   DASHBOARD_TOKEN  secret: what the maintainer types to sign in (at least 24 characters)
//   ADMIN_TOKEN      secret, optional: the intake's admin token, so the dashboard can list and fetch log bundles. It
//                    stays in this worker; the browser only ever sees the dashboard's own links.
//   EXPORT_TOKEN     secret, optional: lets the triage bot read GET /export (src/export.js)
//
// PRIVACY. The page shows only what reports hold (mod ids and versions, product versions, kinds, exception types and
// method names, exit codes, timings) and links to bundles, which stay behind the admin token. Nothing is stored here.

import { signedIn, sessionCookie, clearCookie, same, weakToken } from "./auth.js";
import { load, filterFrom } from "./data.js";
import { loginPage, notSetUpPage, dashboardPage, bundlesPage } from "./page.js";
import { handleExport } from "./export.js";

const HEADERS = {
  "Content-Security-Policy": "default-src 'none'; style-src 'unsafe-inline'; img-src data:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'",
  "Cache-Control": "no-store",
  "Referrer-Policy": "no-referrer",
  "X-Content-Type-Options": "nosniff",
  "X-Robots-Tag": "noindex, nofollow",
};

const html = (status, body, extra = {}) =>
  new Response(body, { status, headers: { ...HEADERS, "Content-Type": "text/html; charset=utf-8", ...extra } });
const redirect = (to, extra = {}) => new Response(null, { status: 303, headers: { ...HEADERS, Location: to, ...extra } });

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    // The triage bot's feed, with its own token; no cookie, no page.
    if (url.pathname === "/export") return handleExport(request, env);
    const token = env.DASHBOARD_TOKEN;
    if (weakToken(token)) return html(503, notSetUpPage());

    if (url.pathname === "/login") {
      if (request.method !== "POST") return redirect("/");
      const form = await request.formData().catch(() => null);
      const typed = form?.get("token");
      if (!same(typeof typed === "string" ? typed : "", token)) return html(401, loginPage("That is not the token."));
      return redirect("/", { "Set-Cookie": await sessionCookie(token) });
    }
    if (url.pathname === "/logout") return redirect("/", { "Set-Cookie": clearCookie });

    if (!(await signedIn(request, token))) return html(url.pathname === "/" ? 200 : 401, loginPage());
    if (request.method !== "GET") return html(405, "Use GET.", { Allow: "GET" });

    if (url.pathname === "/") {
      if (!env.REPORTS) return html(503, "The REPORTS database is not bound.");
      const data = await load(env.REPORTS, filterFrom(url));
      return html(200, dashboardPage(data, { bundles: Boolean(env.ADMIN_TOKEN) }));
    }
    if (url.pathname === "/bundles") {
      const sig = url.searchParams.get("sig") ?? "";
      if (!/^[0-9a-f]{16}$/.test(sig)) return html(400, bundlesPage("", null, "That is not a signature."));
      const answer = await intake(env, `/reports/bundles?sig=${sig}`);
      if (!answer.ok) return html(answer.status === 404 ? 200 : 502, bundlesPage(sig, null, problem(answer.status)));
      const body = await answer.json().catch(() => null);
      const list = Array.isArray(body) ? body : Array.isArray(body?.bundles) ? body.bundles : null;
      return html(200, bundlesPage(sig, list, list ? null : "The intake answered with something that is not a bundle list."));
    }
    const bundle = url.pathname.match(/^\/bundle\/([A-Za-z0-9_-]{1,80})$/);
    if (bundle) {
      const answer = await intake(env, `/reports/${bundle[1]}/bundle`);
      if (!answer.ok) return html(answer.status === 404 ? 404 : 502, bundlesPage("", null, problem(answer.status)));
      // Always a download, never rendered: a bundle is a host's log, however well redacted.
      return new Response(answer.body, {
        status: 200,
        headers: {
          ...HEADERS,
          "Content-Type": "application/octet-stream",
          "Content-Disposition": `attachment; filename="report-${bundle[1]}-bundle${extension(answer.headers.get("Content-Type"))}"`,
        },
      });
    }
    return html(404, "Not found.");
  },
};

async function intake(env, path) {
  if (!env.ADMIN_TOKEN || !env.INTAKE_URL) return { ok: false, status: 501 };
  const request = new Request(new URL(path, env.INTAKE_URL), {
    headers: { Authorization: `Bearer ${env.ADMIN_TOKEN}`, "User-Agent": "modderlords-report-dashboard" },
  });
  try {
    return await (env.INTAKE ? env.INTAKE.fetch(request) : fetch(request));
  } catch {
    return { ok: false, status: 502 };
  }
}

function problem(status) {
  if (status === 501) return "Log bundles need the ADMIN_TOKEN secret and INTAKE_URL.";
  if (status === 404) return "Not found: no bundle, or the intake does not serve bundles yet.";
  if (status === 401 || status === 403) return "The intake refused the admin token.";
  return `The intake answered ${status}.`;
}

const extension = (type) => (/zip/.test(type ?? "") ? ".zip" : /gzip/.test(type ?? "") ? ".gz" : /json/.test(type ?? "") ? ".json" : /text/.test(type ?? "") ? ".txt" : "");
