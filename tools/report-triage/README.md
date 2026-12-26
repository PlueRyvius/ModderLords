# Report triage bot

An always-on service for a small Linux VM that makes ModderLords' anonymous crash and desync reports useful. Every
night, at `RUN_AT` (UTC), it:

1. **copies new reports** out of Cloudflare into its own SQLite database (`data/triage.db`), through the report
   dashboard's `GET /export` (`worker/report-dashboard/src/export.js`), so history is kept for as long as the VM keeps
   it;
2. **opens or updates one GitHub issue per crash signature** on `PlueRyvius/ModderLords`, labelled `crash-report`,
   once a signature has `ISSUE_MIN_REPORTS` reports: counts by kind, all time and the last 30 days, the mods in those
   reports, the versions, the most common mod sets, and links to the private dashboard and its log bundles. A
   signature that comes back after its issue was closed gets a comment;
3. **spots regressions**: a mod version, or a ModderLords, Coop or game version, that crashes far more per clean
   session than the version before it. Each is announced once;
4. **lists reports written by hand** (Report a problem's Send): each new one once, by id, size and when it was sent. What the person
   wrote stays on the dashboard;
5. **counts unidentified crashes**: one line for all new crashes, failed starts and game crashes without an error
   signature, which never get an issue, with counts by kind and the mod lists that fail most. Refused joins are left
   out;
6. **sends a message** (Discord first) when an issue opens or comes back, or any of 3 to 5 found something. It goes
   out with the nightly run, not when a report arrives. If the post fails, it is sent on the next run. The first run
   with 4 and 5 looks back 3 days, not at every old report.

Python's standard library only, in Docker Compose. Grafana can run beside it for ad-hoc SQL.

## Privacy

Issues are public, so they hold only what `/reports/summary` already shows anyone: counts, exception types and method
names, mod ids and versions, product versions and days. **The bot never downloads a log bundle**, so it has no log text
to paste: an issue says how many bundles there are and links to the dashboard, which needs the maintainer's sign-in.
Reports hold nothing about who sent them, and nor does anything the bot stores. Messages to Discord are sent with
mentions switched off.

## What Andy needs to create

Three secrets, pasted into `.env` on the VM (`/home/triage/report-triage/.env`) in place of the `REPLACE_ME...` values:

1. **`GITHUB_TOKEN`**: on GitHub, *Settings > Developer settings > Personal access tokens > Fine-grained tokens >
   Generate new token*. Resource owner: the account that owns `PlueRyvius/ModderLords`. Repository access: *Only
   select repositories*, `PlueRyvius/ModderLords`. Repository permissions: **Issues: Read and write** (Metadata: Read
   is added on its own). Nothing else. Issues are opened as that account. The bot creates the `crash-report` label if
   it is missing.
2. **`DISCORD_WEBHOOK_URL`**: in Discord, the channel's *Edit Channel > Integrations > Webhooks > New Webhook*, name it
   (e.g. *ModderLords triage*), *Copy Webhook URL*.
3. **`EXPORT_TOKEN`**: a long random string, the same in `.env` and as the dashboard worker's secret. Make it on the
   VM with `openssl rand -hex 32`, put it in `.env`, then copy it to the worker without it passing through a
   clipboard or chat, from `worker/report-dashboard` on the PC where wrangler is signed in:

   ```powershell
   ssh triage@192.168.1.210 "grep '^EXPORT_TOKEN=' ~/report-triage/.env | cut -d= -f2" | npx wrangler secret put EXPORT_TOKEN
   ```

   and `npx wrangler deploy`.

Then restart the bot: `docker compose up -d`. Until a secret is filled in, the bot skips that part and logs what is
missing (`docker compose logs triage`).

## Setting up the VM

The VM (Proxmox VM 110 `modderlords-triage`, Ubuntu 24.04, Docker and Compose installed, user `triage` in the docker
group) needs only this folder. As `triage`:

```bash
git clone --depth 1 --filter=blob:none --sparse https://github.com/PlueRyvius/ModderLords.git ~/modderlords
cd ~/modderlords && git sparse-checkout set tools/report-triage
ln -s ~/modderlords/tools/report-triage ~/report-triage
cd ~/report-triage
cp .env.example .env && chmod 600 .env
mkdir -p data
docker compose up -d --build
```

Fill in `.env` as above. To check it:

```bash
docker compose logs -f triage
```

```bash
docker compose exec triage python -m triage status
```

```bash
docker compose exec triage python -m triage notify-test
```

A first run, now, rather than at `RUN_AT` (with `DRY_RUN=1` in `.env` it opens no issues and only logs them):

```bash
docker compose exec triage python -m triage run
```

### Updating

```bash
cd ~/modderlords && git pull && cd ~/report-triage && docker compose up -d --build
```

### Backups

Everything is in `data/triage.db`. Proxmox backups of the VM cover it; for a copy of its own:

```bash
sqlite3 ~/report-triage/data/triage.db ".backup '/home/triage/triage-$(date +%F).db'"
```

(`sudo apt install sqlite3` first.) If the database is lost the bot starts again from the first report Cloudflare
still has, and finds its issues again by the `triage-sig:` marker in their bodies.

## Settings

All in `.env`; `.env.example` explains each. The ones to know:

| Setting | Default | |
| --- | --- | --- |
| `RUN_AT` | `03:30` | UTC time of the nightly run |
| `DRY_RUN` | `0` | `1`: copy reports, open no issues, send no messages; log what it would do |
| `ISSUE_MIN_REPORTS` | `2` | reports a signature needs before it gets an issue |
| `ISSUE_KINDS` | `crash,failed-start,desync,game-crash` | which kinds of report get issues |
| `DIGEST` | `notable` | `always` for a message every night, `never` for none |
| `NOTIFIER` | `discord` | or `log` |
| `REGRESSION_*` | 20 sessions, 3 crashes, ×2, +5 points | when a version counts as a regression |

A crash rate is the server's crashes and failed starts per clean session, as the intake's `/reports/public` and the
app's crash notes count it.

### Another notifier

`triage/notify.py`: write a class with `send(text)` and add it to `NOTIFIERS` under a name; `NOTIFIER=<name>` picks it.

## Grafana (optional)

For ad-hoc queries over the full history: set `GRAFANA_ADMIN_PASSWORD` in `.env`, then

```bash
docker compose --profile grafana up -d
```

and open `http://192.168.1.210:3000` on the home network (sign in as `admin`). The bot's database is the default data
source, read only; use *Explore* with SQL such as

```sql
SELECT m.mod_id, m.version, COUNT(*) AS crashes FROM reports r JOIN report_mods m ON m.report_id = r.id
WHERE r.kind = 'crash' GROUP BY 1, 2 ORDER BY 3 DESC LIMIT 20
```

Keep port 3000 on the LAN: don't forward it.

## Commands

| Command (`docker compose exec triage python -m triage ...`) | |
| --- | --- |
| `run` | one full run now |
| `sync` | only copy new reports |
| `status` | row counts, sync position, settings still missing |
| `notify-test` | send a test message |

## Tests

```bash
python -m unittest discover -s tests
```

from this folder, on any machine with Python 3.11 or later. CI runs them.
