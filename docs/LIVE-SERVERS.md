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
| 8 | Every host gets a **Compat files** choice on the **Server** tab: the one that came with ModderLords, **Newest**, or a version. | A host can try a fix, or go back to the last good version, without changing their ModderLords version. |
| 9 | Every host gets **Update server** on the **Host** tab, for a server on this PC too. | Updating a running server's mods is the same job for everyone. |
| 10 | Live Server logs keep player names, Steam ids and addresses. | It is the server's own information, and needed to trace a problem. |

## What a player does

1. Opens **Live Servers** and picks a server. Its card shows the name, what is being tested, the mods with their versions,
   when the world was last reset, and the line: "This is a test server. By joining, you agree that its logs, player names included, are sent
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
2. Presses **Update server**. It prepares the new public list, warns the players, saves, backs the world up, sends the
   changed files, restarts and waits until the server is serving. If it does not come up, the public list stays as it was.
3. Joins once to check, then publishes the new list.

## Pull requests

Five, each from fresh `origin/main` after the one before it has merged. None is stacked. Reviewed on 2026-12-27 for faults
and for improvements; the results are worked in below.

### 1. Compat files as their own releases

The modules, each with its own version: `ModderLords.Compat`, `BellumCivile.CoopCompat` and `BetterEconomy.CoopCompat`.
The server guards (`DedicatedServer.ModderLordsCompat`) stay with the app, so a fix to them needs an app release.

- **Try first, by hand:** a server and a player both loading `ModderLords.Compat` from the mod store. The rest rests on it.
- A script packages each module on its own. It refuses code that changed without a version bump, compared with that module's
  last compat release **and** the last app release. Today's check covers only `ModderLords.Compat`, and only app releases.
- **A pinned index** in this repository, `compat-releases.json`, is the only thing that vouches for a version: module,
  version, repository, file, SHA-256, the app versions it works with, whether it is a test build, whether it is withdrawn.
  The app accepts nothing that is not in it.
- The app can fetch a listed version into the mod store and use it for one launch or profile. The copy in the game's Modules
  folder is not replaced: `ClientModuleInstaller` never downgrades it, and every profile shares it.
- **recipes.json:** the host writes it beside the module, and the module reads it from there. A server running a stored
  version needs a copy of its own for that. It must never be written into the shared store folder, where the same PC's
  game would apply it on someone else's server.
- **Releases go in a repository of their own.** The app updater reads this one's `releases/latest`, so a compat release here
  could hide app updates.

### 2. The Compat files choice, for every host

- **Server** tab, **Compat files**, saved with the profile:
  - **The one that came with ModderLords**: the default, and what happens today;
  - **Newest**: the newest release that is not a test build;
  - a version from the index.
- The default is not Newest, because players who start the game outside ModderLords could not follow and would be refused.
- When Coop refuses a player over these files (`ClientUpdateRequest`), their app gets the server's version, older or newer,
  if the index lists it and has not withdrawn it, and restarts the game. The choice is remembered for that profile, so
  the next launch is not refused again.
  - It needs `ModderLords.Compat` in the player's game, which leaves the note. In 29 of the 44 reported mismatches over
    it, the player did not have it at all (2026-12-03 to 12-27).
- The compat version is recorded for each save, and hosting it with an older one warns first: the module keeps data in the
  world.
- `docs/HOW-IT-WORKS.md` and `README.md`.

### 3. The Live Servers tab

- **A Live Server is a verified profile with an address**, not a second system. `VerifiedProfiles` already compares, makes
  the profile and fetches what is missing, only from `PlueRyvius` repositories and pinned by SHA-256.
- A `live-servers.json` on the default branch, fetched through `RemoteDataFile`. Beyond the verified-profile fields: address,
  a version for each compat module, world start date, and a **revision** with its date, what changed and what to try.
- An empty list is valid, so the only server can be taken down. Verified profiles refuse a file that shrank by half.
- The list is refreshed when the tab opens, on **Get ready to join**, and on **Play** for a Live Server's profile. If the
  server moved on, Play offers **Update and play**. If the list cannot be fetched, the game still starts.
- With data downloads turned off, the tab says so instead of showing an old list.
- **A mod newer than the server's** is its own state: "You are ahead: the server has not updated yet." Steam serves only the
  newest version, so there is nothing for the player to do.
- `docs/HOW-IT-WORKS.md` and `README.md`.

### 4. Update server

- On the **Host** tab beside the scheduled restart, for every host. It warns the players, saves, backs the world up,
  updates the mods and compat files, restarts, and waits until the server is serving.
- The banner that says a mod updated while the server ran offers it too.
- On this PC it restarts through the normal launch. On a Linux machine it uses `ModderLords.Remote`. Linux stays behind its
  switch.
- **Linux, the stock server:** every launch now runs steamcmd, which can move TaleWorlds' server to a newer game version.
  Update server skips that unless asked, and stops if the game version would change.
- **Linux, going back:** the previous server folder is now deleted as soon as the new one is in place. Keep it, and the
  previous mod list, until the new one is serving. If the server does not come up, say why and keep both; nothing is
  rolled back by itself.
- For a Live Server only, it opens the `live-servers.json` change **before** the restart, so only the merge waits for
  "serving". Merging stays a separate step, so publishing remains the maintainer's act.
- Serving is not proof that people can join. For a Live Server, join once with the smoke test (`--join-host`) before merging.
- `docs/HOW-IT-WORKS.md` and `README.md`.

### 5. A server that looks after itself

For the Linux machine, while the app is closed:

- **Restart after a crash**, at most 3 times in 15 minutes, then stay down and alert the maintainer. Not for setup exits,
  which a retry cannot fix. Start again when the machine reboots. Today a crash or a reboot leaves the server down.
- **Keep each run's log**, pruned by age. Today only one older log is kept, so a second restart erases the crash.
- **Send the existing reports, and the logs after a crash without asking**, written in C# on the code the app uses
  (`ServerSessionWatch`, `ServerReportClient`). One upload per error, because the intake takes 6 a day.
- **The server's logs are kept whole**: player and character names, Steam ids and addresses stay in, as any online game's
  server would have them, so a problem can be traced to the player and moment it happened. Only passwords and keys are
  removed. The logs go to the maintainer alone, as crash logs do today, and nothing public shows who played.
- **Tell players who never saw the card** (they typed the address into Coop): show the notice in the game on joining, with
  the revision and what to try.
- Reports carry the server and its revision, so the dashboard can show each revision beside the one before, per hour played.
  They stay out of the public crash notes, **clean sessions included**, or the public rates would be wrong the other way.
- It says whether the server is up and how many are playing, which the tab then shows.
- The marker and the status need a secret, so nobody else can send them. The worker is deployed first, on the maintainer's
  word: it refuses fields it does not know.
- A player's own game behaves as it does today: an anonymous crash report, and logs only after a Yes.
- `docs/HOW-IT-WORKS.md`, the worker's README, and `README.md`, which promises that logs are never sent without a Yes. Say
  there that Live Servers are the exception.

## Before a public listing

- [ ] Memory, CPU and upload measured with real players. The most seen on any reported server so far is 5.
- [ ] A join over the internet on the VPS, by a player outside the LAN.
- [ ] **Player identity.** With Direct IP the player's game supplies its own Steam id. Check whether Coop's server verifies
      it. If not, someone could join as another player and take their character, and bans by Steam id mean little.
- [ ] A clear yes from the Retinues author to offering the Coop fork in the app. The upstream repository has no licence file.
- [ ] A restore of a world from a backup, tried once.

- [ ] A crash and a reboot both bring the server back by themselves.

## Open questions

1. **The first server's mods.** Proposed: Coop, Harmony, ButterLib, UIExtenderEx, MCM and the Retinues Coop fork. No Nexus
   downloads, and Retinues is in about half of the reported clean sessions (214 of 416, 2026-12-03 to 12-27).
2. **World resets.** Proposed: only when a change breaks the save, with the date on the card.
3. **Password.** Proposed: one during the invited stage, none once public.
4. **Linux hosting in the app** stays hidden and out of release notes. Does a public Live Server change that?

5. **Order.** Pull request 5 could go first. A private server can run today: invited players can get the mod list and address
   from a share code. The logging would then be in place from the first session, and real use would inform the rest.

## Assumptions not tested

- A profile can load `ModderLords.Compat` from the mod store on both the player's and the server's side.
- The reporting code, support zip included, can run on the Linux machine.
- A small VPS is fast enough for the campaign server.

## Later

- **"It worked" and "Something went wrong"** after a Live Server session, the second opening **I have a problem…** with the
  server and revision filled in. Bundles from joins by address are not linked to the host's today.
- **"Go back to the previous version"** beside **Update server**: the previous mod list and its world backup together.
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
