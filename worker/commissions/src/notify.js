// Tells the maintainer's Discord channel that someone asked for a mod. Optional: with no DISCORD_WEBHOOK_URL secret it
// does nothing. It never throws and never waits long, so a Discord outage cannot lose or delay a request.

const HOOK = /^https:\/\/(?:discord|discordapp)\.com\/api\/webhooks\/\d+\/[\w-]+$/;

/** Text from a stranger, made safe to show in a Discord message: no formatting, no line breaks, no pings. */
export const plain = (text, max = 120) =>
  String(text ?? "").replace(/\s+/g, " ").trim().slice(0, max).replace(/[\\`*_~|>\[\]()@#:<]/g, (c) => "\\" + c);

/** Posts one line. `link` must already be a checked http(s) address; it is shown without a preview. */
export async function flagDiscord(env, line, link) {
  const hook = env.DISCORD_WEBHOOK_URL;
  if (typeof hook !== "string" || !HOOK.test(hook)) return;
  const content = link ? `${line} <${String(link).replace(/[<>\s]/g, "")}>` : line;
  try {
    await fetch(hook, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ content: content.slice(0, 1900), allowed_mentions: { parse: [] } }),
      signal: AbortSignal.timeout(3000),
    });
  } catch {
    // The request is already stored; the flag is only a nudge.
  }
}
