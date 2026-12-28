# Commissions board

A public page of the mods being funded for a free Bannerlord Coop patch. Players donate on Buy Me a Coffee; when a mod's
donations are enough the patch is built and released free. Donations pay for AI usage, not the maintainer's time,
and buy nothing: the board never calls them payments or prices.

- `/`: the board. Each mod shows the amount raised (and its goal, if it has one), backers and status (Funding, In progress, Released), with a
  "Donate" or "Download free" button. Filter with `?status=funding|in_progress|released`.
- `/request` (POST): the public request form. Requests are never shown publicly.
- `/admin`: the maintainer's page. Read and delete requests, put one on the board (as **Hidden**, so nothing is public
  before you have looked at it), add or edit mods, track what each mod's author said, and add payments.
  It has two tabs. **Mods** lists the mods on the left and opens one on the right: its donations, its fields and its
  removal. **Requests** holds what people asked for. Tabs and list rows are links, so the page runs no script.

**The Foundry's key (optional).** With the `FOUNDRY_KEY` secret set (24 characters or more), the maintainer's Foundry
app can use two paths, sending the key as `Authorization: Bearer <key>`:

- `GET /api/requests`: what people asked for, one line per mod (name, link, how many asked), and the board's mods. What
  a sender wrote about themselves is left out.
- `POST /api/mod` with `{ "name", "link", "size", "why", "features" }`: sets the size, the "why it's this size" text
  and the feature list of the mod with that link (or name). A mod the board does not have is added hidden.

The key is not the admin token and can do nothing else: no donations, statuses, author notes or deletions. Without the
secret the paths answer 404.

**The feature list.** `features` is `[{ "label", "state", "count", "note" }]` with a state of `working`,
`in_progress`, `off`, `blocked` or `not_started`. At most 60 features; a longer list is refused whole. `count` is how
much the feature counts for by importance, a whole number from 1 to 999 (anything else is read as 1). The Foundry
adds up the weights of what the feature stands for, so a count is not a number of things. A card that has a list
shows a bar, "40% working in Coop, by importance", and the list under "What works so far", which opens with one line
on how the bar is counted. The admin page shows the sums: "4 of 10 working, by importance (40% on the card)". The
percentage never says 0 once something works, or 100 while something is left. A request body may be 40,000
characters, which holds 60 full features with a full "why". A board made before it needs `migrate-features.sql` run once.

**Sizes.** A mod is `small`, `medium`, `large` or `huge`; huge is for several mods' worth of work in one. A board made
before `huge` needs `migrate-huge.sql` run once: the size rule is part of the table, so the script rebuilds the table
and copies every row across.

Totals are entered by hand on the admin page: one form per payment. Backers put the mod's name in their Buy Me a
Coffee message.

## Rules the board keeps

People pay for the work, not for the patch: every patch is free for everyone.

- **Wording stays true.** The board says the money pays for AI usage, and that a target is a best guess at that usage, not a price or a
  guarantee. If it ever covers more (time, hosting), change
  it to "funds the work (mostly AI usage)".
- **No backer perks** tied to a patch: no early access, no backers-only downloads. Perks would turn it into selling the
  mod.
- **Every entry says** "Not affiliated with or endorsed by the mod's author."
- **Mod authors are told, not asked first.** The admin page tracks each one: not yet told, told, agreed, objected.
  Setting *objected* hides the mod at once; then refund the backers or move the money to another mod. This status is
  never public.
- **Usage data** (how many servers run a mod, which mods break in Coop) may go on the admin page to help pick what's
  next, never on the public board or in any public feed.
- **Release patches on Steam Workshop and GitHub.** Not Nexus, or ask Nexus first: its rules forbid modding-related
  services in exchange for money, and funded work fits that wording even when the result is free.

## Security

- **Admin** is behind one secret, `ADMIN_TOKEN` (24+ characters). The cookie holds an HMAC, never the token, lasts 30
  days and is `SameSite=Strict`. For a second lock, put **Cloudflare Access** on `/admin*` (below).
- **Forms from other sites are refused** (`Sec-Fetch-Site`, else `Origin`).
- **Everything shown is escaped** and every SQL value bound. Links must be `http(s)`. Pages forbid framing; admin pages
  run no script, and the public page runs only Turnstile's.
- **Spam**: Cloudflare Turnstile, a hidden field bots fill, and a rate limit of 3 requests an hour per IP and 50 a day
  in all. The limit stores a salted hash of the IP, never the IP.
- On the free Workers plan, heavy traffic is cut off at the limits; it does not run up a bill.

## A flag in Discord (optional)

Set the `DISCORD_WEBHOOK_URL` secret (`npx wrangler secret put DISCORD_WEBHOOK_URL`) and each new request posts one
line to that channel: the mod's name and its link. The sender's details and contact stay on the admin page. Without the
secret nothing is sent, and a Discord outage never loses a request.

## Setting it up (maintainer, once)

From this folder, signed in to Cloudflare (`npx wrangler login`).

1. Make the database, paste its id into `wrangler.toml`, and create the tables:

   ```bash
   npx wrangler d1 create modderlords-commissions
   npx wrangler d1 execute modderlords-commissions --remote --file=schema.sql
   ```

2. In `wrangler.toml`, set `SUPPORT_URL` to your Buy Me a Coffee page.
3. Turnstile: in the Cloudflare dashboard, *Turnstile > Add widget*, hostname `modderlords-commissions.<you>.workers.dev`
   (and your own domain later). Put the **site key** in `TURNSTILE_SITE_KEY` in `wrangler.toml`.
4. Secrets. Make each long random value with:

   ```powershell
   -join ((48..57 + 65..90 + 97..122) | Get-Random -Count 40 | % { [char]$_ })
   ```

   ```bash
   npx wrangler secret put ADMIN_TOKEN
   npx wrangler secret put IP_SALT
   npx wrangler secret put TURNSTILE_SECRET
   ```

5. Deploy: `npm run deploy`.
6. Optional, recommended: *Zero Trust > Access > Applications > Add* a self-hosted app for
   `modderlords-commissions.<you>.workers.dev/admin*`, allowing only your email.

A custom domain later: *Workers & Pages > modderlords-commissions > Settings > Domains & Routes*, then add it to the
Turnstile widget's hostnames.

## Local

```bash
npx wrangler d1 execute modderlords-commissions --local --file=schema.sql
npx wrangler dev
```

Put `ADMIN_TOKEN` and `IP_SALT` in `.dev.vars` (ignored by git). Tests: `npm test`.
