# Compat-record intake worker

A Cloudflare Worker that lets ModderLords' **Submit…** send a compat record without the player having a GitHub
account, and without the URL-length and clipboard workaround. It opens the same *Compat record* issue the GitHub
form would, from a bot token, with the `compat-record` label. From there nothing changes: the intake workflow
(`.github/workflows/compat-record.yml`) validates the record and opens a pull request, and the maintainer reviews and
merges it by hand. See `docs/COMPAT-RECORDS.md`.

It is deployed at `https://modderlords-compat-intake.modderlords.workers.dev/submit`, the address in
`CompatIntakeClient.DefaultEndpoint` (`src/ModderLords.Core/Compat/CompatIntakeClient.cs`). Whenever a send fails,
Submit… opens the GitHub form exactly as before.

## What it accepts

`POST /submit` with JSON holding the form's fields, nothing more:

```json
{ "mod": "ImprovedGarrisons", "modVersion": "v4.2.0.7", "coopVersion": "v0.1.6", "record": "{ ...record JSON... }", "notes": "..." }
```

It answers `201 { "number", "url" }` with the new issue, `422 { "problems": [...] }` for a submission it refuses,
`429` when a sender or the whole intake is over its limit, and `502` when GitHub refused the issue.

It checks the same limits as `CompatIntake` (a C# test keeps them in step), checks the record is JSON, and defuses
notes lines that would read as one of the form's headings. The full validation is still the intake workflow's.

## Limits and privacy

- 5 submissions an hour and 20 a day per sender, 200 a day in all. Counters live in KV and expire on their own.
- The sender is known only by a salted hash of their IP, used for those counters. The IP is never stored and never
  reaches GitHub. The issue holds only the fields above; its Notes say it came through ModderLords.
- KV is eventually consistent, so the limits stop a flood rather than a careful attacker. The intake's checks and the
  maintainer's review are what keep bad records out, as they are for the form.

## Setting it up (maintainer, once)

1. **A token for the bot.** On GitHub: *Settings > Developer settings > Fine-grained tokens > Generate new token*.
   Repository access: only `PlueRyvius/ModderLords`. Permissions: **Issues: Read and write**, nothing else. Use an
   account you are happy to have shown as the issues' author. Issues it opens do start the intake workflow (only the
   built-in `GITHUB_TOKEN` doesn't).
2. **The worker**, from this folder, signed in to Cloudflare:

   ```bash
   npx wrangler kv namespace create LIMITS
   ```

   Paste the id it prints into `wrangler.toml`, then:

   ```bash
   npx wrangler secret put GITHUB_TOKEN
   ```

   ```bash
   npx wrangler secret put IP_SALT
   ```

   (any long random string), then:

   ```bash
   npx wrangler deploy
   ```

3. **Point the app at it.** Put `https://<worker>.workers.dev/submit` in `CompatIntakeClient.DefaultEndpoint`, in the
   PR for the release that should start using it.

To try a change first, run the worker locally (`npx wrangler dev`) and start ModderLords with
`MODDERLORDS_COMPAT_INTAKE=http://localhost:8787/submit`. Only https addresses, or this PC, are accepted.

## Mod suggestions (Thank you tab)

The same worker serves the Thank you tab's **Suggest a mod** list (`src/suggestions.js`). Players suggest a mod for
ModderLords to make work with Coop, by its page on Nexus Mods (Bannerlord only) or the Steam Workshop, and vote on
each other's suggestions.

| Request | What it does |
| --- | --- |
| `GET /suggestions` | The list, most votes first (up to 100), each with `voted` for the caller |
| `POST /suggestions` `{ "name", "url" }` | Suggests a mod and votes for it. A mod already listed (by its Nexus or Workshop id, whatever form the link took) just gets the vote. |
| `POST /suggestions/<id>/vote` | Votes |
| `DELETE /suggestions/<id>/vote` | Takes the vote back |
| `POST /suggestions/<id>/hide` | Maintainer only, with `Authorization: Bearer <ADMIN_TOKEN>`. Hides spam for good; the mod can't be suggested again. |

- One vote per suggestion per sender. The sender is known by the same salted IP hash the limits use; the hash is
  stored with each vote, and the IP never is. Players behind one address share one vote.
- 5 suggestions an hour and 20 a day per sender, 200 a day in all; 60 votes an hour per sender.
- The app's `ModSuggestionLink.Parse` checks links by the same rules before sending.

### Setting it up (maintainer, once)

```bash
npx wrangler d1 create modderlords-suggestions
```

`wrangler.toml` already binds the existing database (`SUGGESTIONS`, `REPORTS` and `LISTS` all point at it). For a new
database, paste the id it prints as `database_id` in all three `[[d1_databases]]` blocks, then:

```bash
npx wrangler d1 execute modderlords-suggestions --remote --file schema.sql
```

```bash
npx wrangler secret put ADMIN_TOKEN
```

(any long random string), then `npx wrangler deploy`. To hide a suggestion:

```bash
curl -X POST -H "Authorization: Bearer <ADMIN_TOKEN>" https://modderlords-compat-intake.modderlords.workers.dev/suggestions/<id>/hide
```

To try the tab against a local worker (`npx wrangler dev`), start ModderLords with
`MODDERLORDS_SUGGESTIONS=http://localhost:8787/suggestions`.

### A flag in Discord (optional)

Set the `DISCORD_WEBHOOK_URL` secret (`npx wrangler secret put DISCORD_WEBHOOK_URL`) and a mod suggested for the first
time posts one line to that channel: its name and link. Votes for a mod already on the list are not flagged. Without
the secret nothing is sent, and a Discord outage never loses a suggestion.

With the same secret, logs a person sends with **I have a problem…** post one line as they arrive: the id, host or
player, the ModderLords version and a link to the dashboard. It says whether they wrote a description but never quotes
it, since senders are told only the maintainer can read it. Logs sent for a crash report are not flagged.

## Share codes for mod lists

`src/lists.js` turns a mod list into a short code and back, for the app's **Get share code** and **Open a code**.

| Request | What it does |
| --- | --- |
| `POST /lists` | Takes a mod list as `ModListFile.ToJson` writes it (at most 64 KB, 400 mods). Answers `201 { "code": "ML-7KQ2XD", "keptDays": 90 }`. |
| `GET /lists/<code>` | The list, or 404. Codes are read as typed: any case, with or without `ML-`, O for 0, I and L for 1. |

- Every field is checked and the list is re-written from the known ones; an unknown field is refused. The app's
  read-only `CoopPositionUnknown` and `ClientOptionalIds` are accepted and dropped. `ExportedAt` keeps only the day.
- `ServerAddress` (optional): where players join a host's Linux server with Direct IP, `address:port` (IPv6 in
  brackets). Anything else is refused. An app from before this field never sends it; an app that sends it to a
  worker from before it shares the list again without it.
- Nothing about the sender is stored with a list. A list is deleted 90 days after it was last read (reading moves
  that forward, at most once a day); sharing clears out expired ones.
- 10 lists an hour and 30 a day per sender, 2000 a day in all; 120 lookups an hour per sender, so codes (six
  characters, about a billion of them) cannot be walked.
- `SharedListClientTests` (Core) pins the fields the app writes; a new `ModListFile` property must be added here too.

### Setting it up (maintainer, once)

The `LISTS` binding in `wrangler.toml` points at the same D1 database as the suggestions. Create the table, then
deploy:

```bash
npx wrangler d1 execute modderlords-suggestions --remote --file lists-schema.sql
```

```bash
npx wrangler deploy
```

To try it against a local worker (`npx wrangler dev`), start ModderLords with
`MODDERLORDS_SHARED_LISTS=http://localhost:8787/lists`; `off` turns share codes off.

## Crash and desync reports

Servers hosted with ModderLords send a report when they crash, fail to start or desync, unless the host turned it off
on the Server tab (`src/reports.js`; the app side is `src/ModderLords.Core/Reports`). The same switch covers the player's side: `game-crash` when a game started from ModderLords crashes, and `join-refused` with `mismatches` when a hosted server turns a player away over different mods. See the main README's
*Crash and desync reports* for what a report holds.

| Request | What it does |
| --- | --- |
| `POST /reports` | Stores one report. `201 { "stored": true }` when stored, with `"id"` for a `crash`, `failed-start` or `game-crash` (what the logs attach to), `422 { "problems" }` for anything that is not exactly a report (an unknown field, a path, free text), `429` over the limits. A `clean` report only adds one to a count per day, mod set and versions. |
| `GET /reports/summary` | Counts per mod and version, per error signature, per mod set and per Coop and game version, by kind (`crash`, `desync`, `failedStart`, `gameCrash`, `joinRefused`), with `clean` sessions and `rate` (the server's crashes, desyncs and failed starts per clean session, `null` until there is one), and `mismatches`: which mods refused joins named, with the server's and the player's versions. Each signature has a `hash` for the bundle list's `?sig=`. `?days=N` (1 to 365, default 30); `?all=1` also lists the game's own modules and Coop, left out by default. |
| `GET /reports/public` | What every copy of the app reads for the Mods tab's advisory crash notes: the last 7 days of server `crash` and `failed-start` reports (not desyncs, game crashes or refused joins). `totals { crashes, clean, rate }`; `mods`, per mod and version, `modSets` (distinct mod sets it crashed in), `crashes`, `clean`, `rate` and `top { type, frame }` (the error seen most and its first method), the game's own modules and Coop left out, at most 500; `modSets`, per mod-set hash, `crashes`, `clean`, `rate`, at most 1000. Counts only. `Cache-Control: public, max-age=3600`, and served from the edge cache for that hour. |
| `POST /reports/<id>/bundle` | The logs for that report, sent only after the host said Yes: `Content-Type: application/zip`, at most 10 MB, once per id, within two days of the report. `201 { "id" }`; `404` for an id nobody was given, `409` when already sent, `410` too late, `413` too large, `429` over the limits (3 an hour and 6 a day per sender, 100 a day in all). |
| `POST /reports/bundles` | Logs on their own, from Report a problem's **Send to ModderLords**. Same rules; `201 { "id" }`, the id the player quotes in an issue. |
| `GET /reports/bundles` | Maintainer only (`Authorization: Bearer <ADMIN_TOKEN>`): the stored ZIPs, newest first, each with its report's kind, signature, versions and mod set. `?sig=<hash>` for one error signature. Also deletes ZIPs past 30 days and ids whose logs never came. |
| `GET /reports/<id>/bundle` | Maintainer only: downloads one ZIP. |
| `POST /reports/live` | A Live Server's status: `{ server, revision, state, players? }`, `state` one of `up`, `starting`, `restarting`, `stopped`, `down`. Needs the Live Servers' key. Going to `down` posts one line to Discord. |
| `GET /reports/live` | Every Live Server's last status, for anyone. How many are playing, never who. `unknown` after 10 minutes of silence. |

- **Live Servers** (`src/live.js`, `docs/LIVE-SERVERS.md`) are ModderLords' own test servers. Their reports carry
  `live: { server, revision }`, which is refused (`403`) without the `X-Live-Server-Key` header matching the
  `LIVE_SERVER_KEY` secret. They are marked in `live_reports`, and their clean sessions go in `live_sessions`, so
  `/reports/summary` and `/reports/public` count neither. They have a rate limit of their own. Their logs hold players'
  names, Steam ids and addresses.
- Nothing about the sender is stored: not the IP, not its hash. The rate limits (10 an hour and 40 a day per sender,
  5,000 a day in all) count the salted IP hash in KV, which expires on its own. A report keeps the day it arrived,
  and so do its logs; logs sent on their own keep the time too, for the Discord flag and the dashboard.
- Mod sets are grouped by a hash of the mod ids and versions in load order.
- `ServerReportTests` in the C# tests checks the app's limits match `MAX` here.
- As a ZIP arrives, the intake reads a few small files the app wrote into it (`src/bundle-summary.js`): the player's own words
  from `description.txt` (up to 1,000 characters), the lobby codes from `server-session.txt` (the dashboard links
  sends that share one: a player's and the host's, same server run), the mode and versions, the mod count, the triage line and how the last launch ended. That summary goes in `bundle_summaries`, for
  the dashboard, and is deleted with the ZIP. An upload never fails because its ZIP could not be read.

### Setting it up (maintainer, once)

The tables go in the same D1 database as the suggestions, under the `REPORTS` binding already in `wrangler.toml`.
The file is safe to run again; that is also how new tables are added to a database that has the old ones:

```bash
npx wrangler d1 execute modderlords-suggestions --remote --file reports-schema.sql
```

For Live Servers, set their key (at least 24 characters, or it is refused):

```bash
npx wrangler secret put LIVE_SERVER_KEY
```

Order matters when the schema changed: run the schema file first, then deploy this worker, then the dashboard. Both
query the new tables.

The logs go in an R2 bucket (binding `BUNDLES`), which must exist before the worker is deployed with it. The
lifecycle rule deletes each ZIP 30 days after it arrived; the admin list deletes any it finds older than that too.

```bash
npx wrangler r2 bucket create modderlords-report-bundles
npx wrangler r2 bucket lifecycle add modderlords-report-bundles expire-bundles bundles/ --expire-days 30
```

List and download them with the `ADMIN_TOKEN` secret (the one that hides suggestions):

```bash
curl -H "Authorization: Bearer <ADMIN_TOKEN>" https://modderlords-compat-intake.modderlords.workers.dev/reports/bundles
curl -H "Authorization: Bearer <ADMIN_TOKEN>" -o logs.zip https://modderlords-compat-intake.modderlords.workers.dev/reports/<id>/bundle
```

```bash
npx wrangler deploy
```

Check it with `curl https://modderlords-compat-intake.modderlords.workers.dev/reports/summary`. Until it is
deployed, the app's reports get a 404 and the Console says the report was not sent; nothing else is affected.

To try it against a local worker (`npx wrangler dev`), start ModderLords with
`MODDERLORDS_SERVER_REPORTS=http://localhost:8787/reports`.

## Tests

```bash
npm test
```

`test/fixtures/issue-body.md` is a body the worker builds. Its own tests check it is exactly what `issueFor` returns,
and `CompatIntakeWorkerTests` in the C# tests checks the intake accepts it. Change both together.
