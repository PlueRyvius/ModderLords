# Live Servers

Status: **plan, designed 2026-12-27 with the maintainer. Nothing is built.** Building starts on the maintainer's
go-ahead.

Test servers run by ModderLords that anyone can join from the app. Their mod list changes often, as patches are made,
and what they log shows how those patches hold up in real play.

## Decisions

| # | Decision | Why |
|---|---|---|
| 1 | The tab is called **Live Servers**. Not "Official". | "Official" promises too much. "Servers" is too close to the **Server** tab. |
| 2 | **Compat files get their own releases**, separate from the app: `ModderLords.Compat` and the standalone co-op compat modules. | A server and its players can then use the same version whatever app version each has, and a fix needs no app release. |
| 3 | One **Update server** button updates the server first and the public list last. | Players are never told to get a version the server does not run yet. |
| 4 | The server is measured on a private test machine with invited players, then moves to a rented VPS before it is listed publicly. | Everyone who joins sees the server's address, and the load is unknown. |
| 5 | Joining is the agreement to log. One line by the join button says so; there is no tick box. | These are test servers. The line is what makes joining an informed choice. |
| 6 | No player cap set by us. | Real load is what we want to learn about. |
| 7 | Nexus mods stay a manual download. | ModderLords does not download from Nexus. |
| 8 | Every host gets a **Compat files** choice on the **Server** tab: **Newest**, or a version. | A host can try a fix, or go back to the last good version, without changing their ModderLords version. |
| 9 | Every host gets **Update server** on the **Host** tab, for a server on this PC too. | Updating a running server's mods is the same job for everyone. |

## What a player does

1. Opens **Live Servers** and picks a server. Its card shows the name, what is being tested, the mods with their versions,
   when the world was last reset, and the line: "This is a test server. By joining, you agree that its logs are sent
   to ModderLords."
2. Presses **Get ready to join**. ModderLords makes a separate profile for that server and gets what is missing:
   - our own mods and compat files, from their GitHub releases, checked by SHA-256;
   - Workshop mods, through the existing subscribe window;
   - Nexus mods, as a link. The player drops the zip on the window.
3. Starts the game and joins with **Direct IP**, using the card's **Copy address** button.

When the server's list changes, the card says **Update needed** and names what changed. The player's other profiles are
not touched.

## What the maintainer does

1. Publishes the patched mod or compat files as a GitHub release. Each release still needs the maintainer's go-ahead.
2. Presses **Update server**. It warns the players, saves, backs the world up, sends the changed files, restarts and waits
   until the server is serving. If it does not come up, the public list stays as it was.
3. Publishes the new list, which the button has prepared.

## Pull requests

Four, each from fresh `origin/main` after the one before it has merged. None is stacked.

### 1. Compat files as their own releases

- A script packages the compat files on their own, with the version check `package-release.ps1` already makes.
- The app can fetch a named version into the mod store and use it **for one launch or profile only**. The copy in the
  game's Modules folder is not replaced. `ClientModuleInstaller` never downgrades, so a test build put there would get the
  player refused by ordinary servers.
- **Server** tab, **Compat files**: **Newest** (the default, the copy that ships with the app or a later release) or a
  version, saved with the profile. The server then runs that version in place of the copy beside the exe.
- When Coop refuses a join over these files (`ClientUpdateRequest`), the player's app gets the version the server names,
  older or newer, and restarts the game with it. Today an older server only gets the message that the host should update.
  - This works only when the player's game runs `ModderLords.Compat`, which leaves the note. In 29 of the 44 reported
    mismatches over it, the player did not have it at all (2026-12-03 to 12-27).
  - The version must be one we released. A server cannot name a download address, only a version.
- `docs/HOW-IT-WORKS.md` and `README.md`: the new setting, and joining a server with a different version.
- **The app updater reads `releases/latest`.** A compat release in this repository must never become "latest", or installed
  apps would stop seeing app updates. Use a separate releases repository, as Modular Smithing 2 does.
- Each compat release names the oldest app version it works with.

### 2. The Live Servers tab

- A `live-servers.json` on the default branch, bundled and fetched through `RemoteDataFile`: name, description, address,
  game and Coop version, compat version, mods in load order (the same fields as verified profiles), world start date.
- Downloads keep the verified-profile rules: only `PlueRyvius` repositories, always pinned by SHA-256.
- The tab, the profile it makes, and the "what is missing or out of date" check.
- With no servers in the file, the tab says so.
- `docs/HOW-IT-WORKS.md`, `README.md`.

### 3. Update server

- On the **Host** tab beside the scheduled restart, for every host. It warns the players, saves, backs the world up,
  updates the mods and compat files, restarts, and waits until the server is serving.
- The banner that says a mod updated while the server ran offers it too.
- On this PC it restarts through the normal launch. On a Linux machine it uses `ModderLords.Remote`, which already sends
  only changed files, keeps backups and warns before restarts. Linux stays behind its switch.
- If the server does not come back up, it says why and keeps the backup. It does not roll back by itself.
- For a Live Server only, it prepares the `live-servers.json` change. Merging that stays a separate step, so publishing
  remains the maintainer's act.
- `docs/HOW-IT-WORKS.md` and `README.md`.

### 4. Reports from the server itself

- Today the app sends the reports, so a Linux server sends none while the app is closed.
- A small service on the machine sends the existing report kinds, and the logs after a crash without asking, through the
  existing intake. The logs get the support report's redaction: names, IP addresses, Steam ids, paths, passwords.
- Reports are marked as coming from a Live Server, so the dashboard can filter them. They are left out of the public crash
  notes, which would otherwise be skewed by unfinished builds.
- It also says whether the server is up and how many are playing, which the tab then shows.
- A player's own game behaves as it does today: an anonymous crash report, and logs only after a Yes.
- Needs a change to the intake worker and its database, deployed on the maintainer's word.

## Before a public listing

- [ ] Memory, CPU and upload measured with real players. The most seen on any reported server so far is 5.
- [ ] A join over the internet on the VPS, by a player outside the LAN.
- [ ] **Player identity.** With Direct IP the player's game supplies its own Steam id. Check whether Coop's server verifies
      it. If not, someone could join as another player and take their character, and bans by Steam id mean little.
- [ ] A clear yes from the Retinues author to offering the Coop fork in the app. The upstream repository has no licence file.
- [ ] A restore of a world from a backup, tried once.

## Open questions

1. **The first server's mods.** Proposed: Coop, Harmony, ButterLib, UIExtenderEx, MCM and the Retinues Coop fork. No Nexus
   downloads, and Retinues is in about half of the reported clean sessions (214 of 416, 2026-12-03 to 12-27).
2. **World resets.** Proposed: only when a change breaks the save, with the date on the card.
3. **Password.** Proposed: one during the invited stage, none once public.
4. **Linux hosting in the app** stays hidden and out of release notes. Does a public Live Server change that?

## Assumptions not tested

- A profile can load `ModderLords.Compat` from the mod store on both the player's and the server's side.
- The support report's redaction can run on the Linux machine.
- A small VPS is fast enough for the campaign server.

## Later

- **A share code that stays current**, so any host's players see "Update needed" as on a Live Server. It needs a way to
  prove who owns a code. Its own PR, once the tab works.
- **"Can players reach my server?"**, a check of the join port from outside the host's network. It needs a machine to test
  from, such as the VPS.
- One-click join. Coop has `/autoconnect`, which only our smoke test uses. It rewrites the player's graphics
  configuration file and leaves it read-only, so the file must be put back every time.
- Following Workshop updates automatically. Steam serves only the newest version, so until then an updated Workshop mod
  means pressing **Update server**.
- Several servers on one machine. This needs the custom join port fix (PlueRyvius/ModderLords#586), which has not been
  tried on Linux.
