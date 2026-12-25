// A short summary of a log ZIP, read from the ZIP as it arrives, so the maintainer can see what a Report a problem
// send is about without downloading it: the player's own description, the mode and versions, how many mods, and how
// the last launch ended. It only
// reads files the app wrote into the ZIP, already redacted, and it works for every app version that sends one.
//
// Reading a ZIP: the end-of-central-directory record gives the central directory; each entry there gives its name,
// method (0 stored, 8 deflate), sizes and where its local header is. Deflate is inflated with DecompressionStream.

const MAX_FILE = 1024 * 1024;
const LAUNCH_LOGS = "logs/ModderLords launch logs/";
const clip = (s, n) => (typeof s === "string" ? s.replace(/[\u0000-\u001f\u007f]+/g, " ").trim().slice(0, n) || null : null);

/** The ZIP's entries: name to { method, compressed, size, offset }. Empty when it is not a ZIP this can read. */
export function entries(bytes) {
  const v = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  let end = -1;
  for (let i = bytes.length - 22; i >= Math.max(0, bytes.length - 65557); i--) {
    if (v.getUint32(i, true) === 0x06054b50) { end = i; break; }
  }
  const out = new Map();
  if (end < 0) return out;
  const count = v.getUint16(end + 10, true);
  let p = v.getUint32(end + 16, true);
  const decoder = new TextDecoder();
  for (let i = 0; i < count && p + 46 <= bytes.length; i++) {
    if (v.getUint32(p, true) !== 0x02014b50) break;
    const nameLen = v.getUint16(p + 28, true), extraLen = v.getUint16(p + 30, true), commentLen = v.getUint16(p + 32, true);
    const name = decoder.decode(bytes.subarray(p + 46, p + 46 + nameLen)).replace(/\\/g, "/");
    out.set(name, { method: v.getUint16(p + 10, true), compressed: v.getUint32(p + 20, true), size: v.getUint32(p + 24, true), offset: v.getUint32(p + 42, true) });
    p += 46 + nameLen + extraLen + commentLen;
  }
  return out;
}

/** One entry's text, or null when it is missing, too large or cannot be read. */
export async function readText(bytes, entry) {
  if (!entry || entry.size > MAX_FILE) return null;
  const v = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const at = entry.offset;
  if (at + 30 > bytes.length || v.getUint32(at, true) !== 0x04034b50) return null;
  const start = at + 30 + v.getUint16(at + 26, true) + v.getUint16(at + 28, true);
  const raw = bytes.subarray(start, start + entry.compressed);
  try {
    if (entry.method === 0) return new TextDecoder().decode(raw);
    if (entry.method !== 8) return null;
    const stream = new Blob([raw]).stream().pipeThrough(new DecompressionStream("deflate-raw"));
    return await new Response(stream).text();
  } catch {
    return null;
  }
}

/** The summary of a ZIP, or null when nothing in it could be read. Never throws. */
/** Outcomes that take nothing away; the summary lists only the others. Keep in step with DecisionRecord.NormalOutcomes. */
const NORMAL = new Set(["shown", "allowed", "included", "picked", "found", "loaded", "matches", "clean", "not used",
  "client only", "dependency only", "as shipped", "opt-in off", "server's own copy"]);

export async function summarize(bytes) {
  try {
    const list = entries(bytes);
    if (!list.size) return null;
    const json = async (name) => { try { return JSON.parse((await readText(bytes, list.get(name))) ?? "null"); } catch { return null; } };
    const env = (await json("environment.json")) ?? {};
    const modules = await json("modules.json");
    const triage = await readText(bytes, list.get("triage.txt"));
    // The newest launch against the last one that worked (src/ModderLords.Core/Support/LaunchComparison.cs).
    const since = ((await readText(bytes, list.get("launch-changes.txt"))) ?? "").split(/\r?\n/).map((l) => clip(l, 200)).filter(Boolean).slice(0, 16);
    const description = await readText(bytes, list.get("description.txt"));
    const session = (await readText(bytes, list.get("server-session.txt"))) ?? "";
    const lobby = (side) => new RegExp(`^${side}: ([0-9a-f]{12})\\s*$`, "m").exec(session)?.[1] ?? null;
    const launches = [...list.keys()].filter((n) => n.startsWith(LAUNCH_LOGS)).sort();
    const launch = launches.length ? await readText(bytes, list.get(launches.at(-1))) : null;
    const lines = launch ? launch.split(/\r?\n/) : [];
    const milestone = lines.filter((l) => /\bMilestone\b/.test(l)).at(-1);
    const warned = launch && /(\d+) warning\(s\) were raised before this launch/.exec(launch);
    // The server that would run (configuration/server.json), and the choices ModderLords made that took something away:
    // hidden, refused, left out (decisions.json, src/ModderLords.Core/Support/DecisionRecord.cs). Normal outcomes are
    // left out so the few that matter show.
    const server = (await json("configuration/server.json")) ?? {};
    const record = await json("decisions.json");
    const decisions = Array.isArray(record?.Latest)
      ? record.Latest.filter((d) => d && typeof d.Outcome === "string" && !NORMAL.has(d.Outcome.toLowerCase()))
          .slice(0, 12).map((d) => clip(`${d.Key}: ${d.Outcome}. ${d.Reason ?? ""}`, 300))
      : [];
    const summary = {
      description: clip(description, 1000),
      // A code for the Steam lobby this PC hosted or joined (src/ModderLords.Core/Support/LobbyLink.cs): the same code
      // on a player's send and the host's ties them together.
      hostedLobby: lobby("hosted"),
      joinedLobby: lobby("joined"),
      mode: clip(env.Mode, 20),
      modderLords: clip(env.ModderLordsVersion, 40),
      game: clip(env.BannerlordVersion, 40),
      coop: clip(env.CoopVersion, 40),
      serverCoop: clip(server.CoopVersion, 40),
      decisions: decisions.length ? decisions : null,
      since: since.length ? since : null,
      mods: Array.isArray(modules?.EffectiveLoadOrder) ? modules.EffectiveLoadOrder.length : null,
      triage: clip(triage?.split(/\r?\n/)[0], 200),
      launches: launches.length,
      lastLaunch: clip(milestone?.replace(/^[\d:.]+\s+Milestone\s+(\[ModderLords\]\s*)?/, ""), 400),
      warnings: warned ? Number(warned[1]) : null,
    };
    return Object.values(summary).some((x) => x != null && x !== 0) ? summary : null;
  } catch {
    return null;
  }
}
