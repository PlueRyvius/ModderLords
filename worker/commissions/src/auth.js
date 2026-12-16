// Sign-in for the commissions admin: one secret, ADMIN_TOKEN, typed once per device. The cookie holds an expiry and an
// HMAC of it keyed by the token, never the token itself, so a copied cookie stops working when it expires and every
// cookie stops working when the token is changed.

export const COOKIE = "ml_comm";
export const SESSION_DAYS = 30;

const enc = new TextEncoder();

async function hmac(secret, text) {
  const key = await crypto.subtle.importKey("raw", enc.encode(secret), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  const mac = await crypto.subtle.sign("HMAC", key, enc.encode(text));
  return [...new Uint8Array(mac)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

/** Equal strings, in time that does not depend on where they differ. */
export function same(a, b) {
  if (typeof a !== "string" || typeof b !== "string") return false;
  const x = enc.encode(a), y = enc.encode(b);
  let diff = x.length ^ y.length;
  for (let i = 0; i < Math.max(x.length, y.length); i++) diff |= (x[i] ?? 0) ^ (y[i] ?? 0);
  return diff === 0;
}

/** A token the admin page refuses to run with: missing or too short to stand up to guessing. */
export const weakToken = (token) => typeof token !== "string" || token.length < 24;

/** The Set-Cookie value for a new session. */
export async function sessionCookie(token, now = Date.now()) {
  const expires = now + SESSION_DAYS * 86400 * 1000;
  const value = `${expires}.${await hmac(token, `session:${expires}`)}`;
  return `${COOKIE}=${value}; Path=/; Max-Age=${SESSION_DAYS * 86400}; HttpOnly; Secure; SameSite=Strict`;
}

export const clearCookie = `${COOKIE}=; Path=/; Max-Age=0; HttpOnly; Secure; SameSite=Strict`;

/** True when the request carries a session cookie made with this token that has not expired. */
export async function signedIn(request, token, now = Date.now()) {
  if (weakToken(token)) return false;
  const cookies = request.headers.get("Cookie") || "";
  const match = cookies.split(/;\s*/).find((c) => c.startsWith(`${COOKIE}=`));
  if (!match) return false;
  const [expires, mac] = match.slice(COOKIE.length + 1).split(".");
  if (!/^\d+$/.test(expires || "") || Number(expires) < now) return false;
  return same(mac, await hmac(token, `session:${expires}`));
}
