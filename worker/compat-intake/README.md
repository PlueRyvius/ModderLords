# Compat-record intake worker

A Cloudflare Worker that lets ModderLords' **Submit…** send a compat record without the player having a GitHub
account, and without the URL-length and clipboard workaround. It opens the same *Compat record* issue the GitHub
form would, from a bot token, with the `compat-record` label. From there nothing changes: the intake workflow
(`.github/workflows/compat-record.yml`) validates the record and opens a pull request, and the maintainer reviews and
merges it by hand. See `docs/COMPAT-RECORDS.md`.

It is deployed at `https://modderlords-compat-intake.andrewhemphill-ah.workers.dev/submit`, the address in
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

Paste the id it prints into the commented `[[d1_databases]]` block in `wrangler.toml` and uncomment it, then:

```bash
npx wrangler d1 execute modderlords-suggestions --remote --file schema.sql
```

```bash
npx wrangler secret put ADMIN_TOKEN
```

(any long random string), then `npx wrangler deploy`. To hide a suggestion:

```bash
curl -X POST -H "Authorization: Bearer <ADMIN_TOKEN>" https://modderlords-compat-intake.andrewhemphill-ah.workers.dev/suggestions/<id>/hide
```

To try the tab against a local worker (`npx wrangler dev`), start ModderLords with
`MODDERLORDS_SUGGESTIONS=http://localhost:8787/suggestions`.

## Crash and desync reports

Servers hosted with ModderLords send a report when they crash, fail to start or desync, unless the host turned it off
on the Server tab (`src/reports.js`; the app side is `src/ModderLords.Core/Reports`). See the main README's
*Crash and desync reports* for what a report holds.

| Request | What it does |
| --- | --- |
| `POST /reports` | Stores one report. `201` when stored, `422 { "problems" }` for anything that is not exactly a report (an unknown field, a path, free text), `429` over the limits. |
| `GET /reports/summary` | Counts per mod and version, per error signature, per mod set and per Coop and game version, by kind. `?days=N` (1 to 365, default 30); `?all=1` also lists the game's own modules and Coop, left out by default. |

- Nothing about the sender is stored: not the IP, not its hash. The rate limits (10 an hour and 40 a day per sender,
  5,000 a day in all) count the salted IP hash in KV, which expires on its own. A report keeps the day it arrived.
- Mod sets are grouped by a hash of the mod ids and versions in load order.
- `ServerReportTests` in the C# tests checks the app's limits match `MAX` here.

### Setting it up (maintainer, once)

The tables go in the same D1 database as the suggestions, under the `REPORTS` binding already in `wrangler.toml`:

```bash
npx wrangler d1 execute modderlords-suggestions --remote --file reports-schema.sql
```

```bash
npx wrangler deploy
```

Check it with `curl https://modderlords-compat-intake.andrewhemphill-ah.workers.dev/reports/summary`. Until it is
deployed, the app's reports get a 404 and the Console says the report was not sent; nothing else is affected.

To try it against a local worker (`npx wrangler dev`), start ModderLords with
`MODDERLORDS_SERVER_REPORTS=http://localhost:8787/reports`.

## Tests

```bash
npm test
```

`test/fixtures/issue-body.md` is a body the worker builds. Its own tests check it is exactly what `issueFor` returns,
and `CompatIntakeWorkerTests` in the C# tests checks the intake accepts it. Change both together.
