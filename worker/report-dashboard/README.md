# Report dashboard

A private page over the anonymous crash, failed-start and desync reports that hosted servers send
(`worker/compat-intake`, *Crash and desync reports*). For the maintainer only. It shows, for the last 7, 30, 90 or 365
days:

- counts per kind, per day, and crash rates once servers send clean-session counts;
- the top error signatures (the same exception type and method names), grouped by exception type, with the mods their
  reports most often had and a link to their log bundles;
- the most common mods, each mod version with its trend, and the most common mod sets with their load order;
- exit codes of crashes, failed starts and game crashes, each with what it means (`src/exitcodes.js`);
- the ModderLords, Coop and game version spread;
- logs players sent with Report a problem's Send, which have no report or signature, so are listed on their own
  (newest first, with a download link when `ADMIN_TOKEN` is set) and the summary the intake read from each ZIP: mode,
  versions, mod count and how the last launch ended.

**Live Servers** have a section of their own: whether each is up, and per revision the hours played, faults, clean sessions
and faults per hour, with links to their logs. Their reports are in no other count on the page, nor in the export. Their
logs keep players' names, Steam ids and addresses, so keep them private.

Long lists show their first few rows and fold the rest; a bar under the totals jumps to each section.

Click a mod to see only the reports that had it; *Only this signature* does the same for a signature.

It is a separate Cloudflare Worker that reads the intake's D1 database directly, so it can show what the public
`/reports/summary` leaves out (days, ModderLords versions, signature ids). It only runs `SELECT`s; a test checks that.
It never stores anything and adds nothing to what reports hold.

## Sign-in

One secret, `DASHBOARD_TOKEN`, typed once per device. The cookie it sets lasts 30 days and holds an HMAC, not the
token. Changing the token signs every device out. The page refuses to run with a token shorter than 24 characters.
There is no lockout, so use a long random token (the command below makes one).

The page has no script at all, and its Content-Security-Policy forbids any.

### Optional: Cloudflare Access in front

For a second lock (a one-time PIN by email, or GitHub sign-in), put Cloudflare Access in front of the worker: in the
Cloudflare dashboard, *Workers & Pages > modderlords-report-dashboard > Settings > Domains & Routes*, enable
*Cloudflare Access* on the `workers.dev` route and allow your own email. The token stays as well.

## Log bundles

With the intake's `ADMIN_TOKEN` set here too, each signature links to its log bundles, listed from
`GET /reports/bundles?sig=<id>` and downloaded from `GET /reports/<id>/bundle` on the intake. The worker makes those
calls through a service binding (`INTAKE` to `modderlords-compat-intake` in `wrangler.toml`), because a worker cannot
fetch another worker of the same account by its `workers.dev` address (Cloudflare answers 404, error 1042);
`INTAKE_URL` only names the paths. The browser never sees the admin token. Bundles always download, never open in the page. They are redacted
host logs: keep them private, and never paste them into an issue.

Until the intake is deployed with its R2 bucket, the bundle page says it found none.

## Export for the triage bot

`GET /export` (`src/export.js`) gives the triage bot (`tools/report-triage`) the report rows it copies into its own
database: reports with their mods, clean-session counts, mod sets and bundle ids and sizes (never their contents). It
needs its own secret, `EXPORT_TOKEN`, as `Authorization: Bearer`; the dashboard's sign-in does not open it. Without the
secret it answers 503.

```bash
npx wrangler secret put EXPORT_TOKEN
```

## Crash rates

Crash rates come from the intake's `clean_sessions` table (with each mod set's mods in `mod_set_mods`): a rate is the
server's crashes and failed starts per clean session, the same as `/reports/public` and the app's crash notes. A kind
the page does not know yet shows up as its own column and colour with no change here. Refused joins list which mods
differed.

## Setting it up (maintainer, once)

From this folder, signed in to Cloudflare (`npx wrangler login`). The D1 binding in `wrangler.toml` is the intake's
own database. Deploy the intake worker first: the `INTAKE` service binding needs it to exist.

Make a token and keep it in your password manager:

```powershell
-join ((48..57 + 65..90 + 97..122) | Get-Random -Count 40 | % { [char]$_ })
```

```bash
npx wrangler secret put DASHBOARD_TOKEN
```

For bundle links, the intake's admin token (the same value as the intake worker's `ADMIN_TOKEN`):

```bash
npx wrangler secret put ADMIN_TOKEN
```

```bash
npx wrangler deploy
```

It is then at `https://modderlords-report-dashboard.<account>.workers.dev`
(`https://modderlords-report-dashboard.modderlords.workers.dev` on the ModderLords account).

## Trying it locally

```bash
npx wrangler dev --remote
```

reads the real database; put `DASHBOARD_TOKEN=...` in a `.dev.vars` file here first (never commit it).

## Tests

```bash
npm test
```

They run the dashboard's SQL on Node's own SQLite with the intake's `reports-schema.sql`, so a schema change there
that breaks the dashboard fails here.
