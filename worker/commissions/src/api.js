// The Foundry's door to the board: the maintainer's own app reads what people asked for and publishes a mod's size,
// "why it's this size" text and feature list. It signs in with FOUNDRY_KEY, a secret of its own, sent as
// "Authorization: Bearer <key>". The key cannot do what the admin page can: it never touches donations, statuses,
// author notes or deletions, and a mod it adds starts hidden. With no key set, these paths do not exist.

import { same, weakToken } from "./auth.js";
import * as data from "./data.js";

const json = (status, body) => new Response(JSON.stringify(body), {
  status, headers: { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store", "X-Content-Type-Options": "nosniff", "X-Robots-Tag": "noindex, nofollow" },
});

// Sixty full features with a full "why" come to about 20,000 characters.
const MAX_BODY = 40000;

export async function handleApi(request, env, url) {
  const key = env.FOUNDRY_KEY;
  if (weakToken(key)) return json(404, { error: "Not found." });
  const sent = request.headers.get("Authorization") || "";
  if (!sent.startsWith("Bearer ") || !same(sent.slice(7), key)) return json(401, { error: "That is not the key." });

  if (url.pathname === "/api/requests" && request.method === "GET") {
    const [requests, mods] = await Promise.all([data.requestSummary(env.DB), data.allMods(env.DB)]);
    // What a sender wrote about themselves (details, contact) stays on the admin page.
    return json(200, { requests, mods: mods.map((m) => ({ id: m.id, name: m.name, link: m.link, size: m.size, status: m.status, has_why: !!m.why, has_features: !!m.features })) });
  }

  if (url.pathname === "/api/mod" && request.method === "POST") {
    const text = await request.text().catch(() => "");
    if (!text || text.length > MAX_BODY) return json(400, { error: "The body is missing or too long." });
    let o;
    try { o = JSON.parse(text); } catch { return json(400, { error: "The body is not valid JSON." }); }
    if (!o || typeof o !== "object" || Array.isArray(o)) return json(400, { error: "The body must be one JSON object." });
    const name = data.clean(o.name, data.LIMITS.name);
    if (!name) return json(400, { error: "A name is needed." });
    const change = { name, link: data.cleanLink(o.link) };
    if (o.size !== undefined) {
      if (!data.SIZES.includes(o.size)) return json(400, { error: "The size must be small, medium, large or huge." });
      change.size = o.size;
    }
    if (o.why !== undefined) {
      const why = data.cleanWhy(typeof o.why === "string" ? o.why : JSON.stringify(o.why));
      if (why.error) return json(400, { error: why.error });
      change.why = why.value ? JSON.stringify(why.value) : null;
    }
    if (o.features !== undefined) {
      const features = data.cleanFeatures(o.features);
      if (features.error) return json(400, { error: features.error });
      change.features = features.value.length ? JSON.stringify(features.value) : null;
    }
    return json(200, await data.publishMod(env.DB, change));
  }
  return json(404, { error: "Not found." });
}
