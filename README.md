# ModderLords

**A mod loader for Mount & Blade II: Bannerlord.** Pick a set of mods, put them in the order you want, and launch
the game — without the TaleWorlds launcher. Mods load from wherever they already live, whether that is your game's
`Modules` folder or a Steam Workshop subscription. Installed mods are never rewritten or moved. If your
TaleWorlds launcher's mod list has to change, ModderLords shows you each change first and backs the old list up.
Ambiguous copies and custom mod folders use a private launch view.

It also **hosts the Bannerlord Coop dedicated server**, using the untouched official server from the Steam Workshop.

Works on Mount & Blade II: Bannerlord v1.5.7 with Bannerlord Coop v0.1.9 (and v0.1.8). Bannerlord v1.4.8 with Coop v0.1.7 still
works: ModderLords picks the Coop build that fits the game version you have installed.

![The Mods tab: every mod found on this PC, with tick boxes, load order and per-mod compatibility, and the engine's resolved load order on the right](docs/images/mods-tab.png)

**New here?** [How ModderLords works](docs/HOW-IT-WORKS.md) is the overview: every feature in plain words, then how it works underneath. [The project page](docs/PROJECT.md) says where the project stands, in three pages.

**Prefer to watch?** The [setup video](https://www.youtube.com/watch?v=dyRXLNTYopo) (6 minutes) goes from the download to playing with mods, then to hosting a Coop server and joining it.

**Start here:** [Quick start](#quick-start) · [Hosting a coop server](#quick-start-hosting-a-coop-server) · [Hosting a map-replacing mod](#hosting-a-map-replacing-mod) · [Troubleshooting](#troubleshooting)

**Reference:** [What it does](#what-it-does) · [Requirements](#requirements) · [Install](#install) · [What is in the download](#what-is-in-the-download) · [Player mode and Host mode](#player-mode-and-host-mode) · [Playing on the machine that runs the server](#playing-on-the-machine-that-runs-the-server-host-mode) · [Performance](#performance) · [Sharing a mod list](#sharing-a-mod-list) · [The tabs](#the-tabs) · [App settings](#app-settings) · [Where things live](#where-things-live) · [Notes](#notes) · [Settings sync](#settings-sync-optional-players-install-one-extra-mod) · [Server-only logic](#server-only-logic-layer-1-needs-settings-sync-on) · [Mod settings](#mod-settings-host-side-live-or-offline) · [Compatibility database](#compatibility-database) · [Licence](#licence)

---

## Quick start

**What you need:** Windows 10/11 64-bit, and Mount & Blade II: Bannerlord v1.5.7 (or v1.4.8) installed through Steam. Your mods
installed the normal way — under the game's `Modules` folder, or subscribed on the Workshop. Nothing else: the
download is self-contained and needs no separate .NET install. Hosting a coop server needs one more thing; see
[Requirements](#requirements).

### 1. Unzip anywhere and run `ModderLords.exe`

![The unzipped release: ModderLords.exe beside the bin, compat, data and docs folders, LICENSE and README](docs/images/download-contents.png)

Nothing needs installing — run the exe from wherever you unzipped it. Keep the files together: hosting needs the
`bin` and `compat` folders next to the exe. If Windows SmartScreen warns about an unknown
publisher, choose "More info" then "Run anyway"; [Install](#install) explains what the app does and does not touch.

### 2. Tick your mods, set the order, press Launch client

On the **Mods** tab, tick the mods you want. Drag rows, or use **Move up** / **Move down**, to set the order; the
panel on the right shows the order the engine will actually use. Click **Save** to keep the selection in the current
profile, then click **Launch client** on the top bar — Bannerlord starts with exactly those mods.

That is the whole loop. If your TaleWorlds launcher's mod list has to change for that, Launch client shows each
change first and backs the old list up before writing it.

### If the bottom bar says the game install was not found

Click **Folders…** on the top bar and point it at your Bannerlord folder — the one containing `bin` and `Modules`.
The list rescans straight away.

![The Folders dialog, showing the automatically detected game and coop server folders and a box for extra mod folders](docs/images/folders-dialog.png)

Leave a box empty to keep finding it automatically in your Steam libraries. Mods kept somewhere other than the game's
`Modules` folder or the Workshop go under **Extra mod folders** in the same dialog.

#### Coop builds for different game versions

Each Coop build runs on one game version: Coop 0.1.9 and 0.1.8 on v1.5.7, Coop 0.1.7 on v1.4.8. The Steam Workshop item is
the main way to get Coop, but it can lag behind a new release; [bannerlordcoop.com](https://bannerlordcoop.com/) has
new releases first. Coop's nightlies install as a separate module, `CoopNightly`. When more than one is installed,
ModderLords goes by the game version installed on your PC:

- **Hosting:** it uses the Coop server for your game version. It looks in the Workshop item and in the nightly
  installer's default folder, `Downloads\BannerlordCoop Dedicated Server`; a server you downloaded somewhere else is
  set with **Folders…**. A server folder you set yourself is used while it runs
  your game version; if it runs another one, the launch log says so and hosts from the one that fits. The Folders
  dialog shows which game version each server runs.
- **Playing:** a profile ticks one Coop. If that one was built for another game version and the other Coop fits
  yours, the game loads the other one, and the launch log says so. If both are ticked, only the one that fits loads.

**Something else wrong?** [Troubleshooting](#troubleshooting) covers the failures people actually hit.

---

## Quick start: hosting a coop server

Hosting needs **Bannerlord Coop** and its dedicated server. **If your PC has neither, ModderLords offers to download
both** the first time it starts ("Download Coop and the Coop dedicated server?"). Each has a tick box, so a player who
only joins servers can untick the 2.5 GB server and take just the game module. On Yes it fetches what is ticked from the Coop
team's own GitHub release, checks each file's SHA-256, puts Coop in the game's `Modules\Coop` and the server in a
folder you can change (by default `Documents\BannerlordCoop Dedicated Server v<version>`), and points your profile at
it. When Coop publishes a newer release than the one you have, it offers that too; **Updates** asks again if you said
No or unticked a part. Nothing is downloaded until you say Yes.

You can also install Coop yourself: subscribe on the Steam Workshop (item 3770450698), whose dedicated server
ModderLords finds automatically, or download it from [bannerlordcoop.com](https://bannerlordcoop.com/) and point
**Folders…** at the dedicated server folder.

1. **Mods tab**: tick the mods you want on the server. Leave the roles at their defaults (see
   [The tabs → Mods](#mods)). Click **Save**.

   **Replacing the campaign map?** A total conversion such as TAOM_Map or Europe1100 needs one setting changed before
   the server can load the world at all — see [Hosting a map-replacing mod](#hosting-a-map-replacing-mod).
2. **Saves tab**: pick the save to host, or press **Create new world** (beside **Launch server**) for a fresh one; a
   **New world** box asks how to make it, then creates the world and hosts it. The box below the
   list shows how the selected save differs from your current mod set — the engine loads a mismatched save anyway,
   and nothing is ever rewritten.

   ![The Saves tab: every save with its character, level, day, and the community mods it was written with](docs/images/saves-tab.png)

   *Starting a new TAOM campaign:* select the TAOM, TAOM_Map and LOTRLOME_Armory modules and press **Create new
   world** (TAOM.Dependencies comes along on its own as a declared dependency — you do not have to tick it). The
   launcher prepares the server-safe files in its private data folder, creates a unique campaign, and then starts the
   server; creating the world takes about three minutes before hosting begins. A progress bar on the top bar
   follows it (timed from this profile's last creation), and the Console tab shows `worldcreate: phase=...` lines. If you already have a TAOM save, select it instead; when it only exists in
   Bannerlord's own save folder, open **Import a world from the game** on Saves and press **Import selected**.
3. **Server tab**: set a password if you want one, leave the join port at 4200 (forward UDP 4200 on your router for
   direct connections; Steam joins need no forwarding).

   ![The Server tab: server name, join port, password, Steam discoverability and visibility, autosave, server guards, settings sync, new-world generation and log file](docs/images/server-tab.png)

4. Click **Launch server**. The first time, Coop's server asks you to accept its terms: a **Bannerlord Coop server
   terms** window shows them in full, and once you have read them and agree, **Accept and start the server** starts it. ModderLords never accepts them for you. The
   Console tab shows progress; the status line reads *SERVING, waiting for clients* when
   the server is ready. First load takes about a minute. The first time a server starts, Windows may ask whether to
   let **.NET Host** through the firewall: that is the Coop server, so allow it, or players cannot reach it.

   ![The Console tab during startup, with the module-load lines classified and filterable by category](docs/images/console-tab.png)

5. **Share tab**: click **Copy** and send the list to your players. They enable exactly those mods and join through
   the Coop mod's server browser (Steam) or by direct IP.

   ![The Share tab: the exact mod list to hand players, with versions and Workshop links, and buttons to check or match this PC's launcher](docs/images/share-tab.png)

6. Hosting and playing on the same PC? Use **Launch client** rather than Steam's Play button — see
   [Playing on the machine that runs the server](#playing-on-the-machine-that-runs-the-server-host-mode). The game
   opens at its main menu; join with **Join Co-op Sandbox**, then **Direct**, and the server's password.
7. When you are done, click **Stop**. The server shuts down cleanly and autosaves.

**A player rejected, a mod crashing the server, a port already in use?** [Troubleshooting](#troubleshooting).

---
## Hosting a map-replacing mod

A mod that replaces the campaign map — TAOM_Map, Europe1100, any total conversion — needs its own settlement distance
cache on the server, and without it the server cannot load the world at all. **ModderLords does this by itself**: when
an enabled mod ships `ModuleData\DistanceCaches\settlements_distance_cache_Default.bin`, the launch uses that file, and
the launch log says so. There is nothing to tick. (Up to 1.21.0 this was the Server tab's "Use a map mod's distance
cache"; the CLI still accepts `--mod-distance-cache` and ignores it.)

### Why

The engine's path to the settlement distance cache is hardcoded to SandBox's copy, which was built for the vanilla
map. A map mod ships its own rebuilt cache — TAOM_Map's is 10 MB, 988 settlements — and the server never reads it.
Deserialising vanilla settlement pairs against the mod's settlements produces entries whose settlement is null, and
hashing one throws inside `NavigationCache.Deserialize`. The campaign then re-enters and tries again, forever: a
measured run sat for 2h15m without passing 81 seconds of progress, reloading the map 159,872 times. There is no error
screen and the server looks busy the whole time.

So the launcher replaces that one file with the cache your map mod ships.

### What it does to your install

This is **the only file the launcher ever writes inside the DedicatedServer package**. It is replaced only while a
map mod is enabled. Before touching anything the launcher takes a keep-forever backup of the original beside it
(`settlements_distance_cache_Default.bin.modderlords-original`), and the first launch without a map mod puts the
original back. Nothing else in the server folder is modified. If two enabled mods ship a cache, the one last in load
order wins, and the launch log says which.

### Field battles

Field battles on a modded map work, with one known gap. The server's scene choice is what every client loads, so the
launcher excludes battle scenes that ship without a terrain shader cache — a client entering one dies in
`rglGPU_device::create_texture_array`. Of TAOM's 81 selectable battle scenes, 2 ship without that cache and are
skipped automatically; the other 79 load. You do not have to configure this.

### Load order

Map mods are also where a manifest's declared load order is most likely to be wrong: TAOM_Map's manifest asks to load
before TAOM, contradicting the order TAOM's own authors publish. If you need the order you typed to survive, tick
**My order wins** on the Mods tab — conflicts are still reported, you just get the final say.

### Where Coop loads

Coop appears in the mod list, and its position is **where Coop loads on players' machines**. Mods that
patch Coop — CoopMarriage, CoopModPatch — must sit below it, or their patches find nothing to patch and Bannerlord
crashes at startup before the main menu. None of them say so in their manifest, so ModderLords keeps the rule in its
compatibility database and moves them for you; if a profile already has one above Coop, the Mods tab says so and
offers **Fix load order**.

On the dedicated server the position is not a choice: the official host always loads Coop after every mod, with its
own server module last. ModderLords does the same, whatever the list says — so the Coop row in Host mode is only ever
about the players' game, which is the copy the host is handing out.

---


## What it does

### As a mod loader

- **Launches your game directly** with exactly the mods you ticked, in the order you chose. If your TaleWorlds launcher's
  list has to change for that, it shows each change first and backs the old list up (see
  [Playing on the machine that runs the server](#playing-on-the-machine-that-runs-the-server-host-mode)).
- **Finds mods wherever they are**: the game's `Modules` folder and every Steam Workshop subscription. Workshop ids
  resolve on their own, so nothing is copied or linked for playing.
- **Gets the load order right.** Frameworks whose manifest says the game's own modules load after them — Harmony,
  ButterLib, UIExtenderEx, MCM — are placed ahead of `Native`, exactly as the TaleWorlds launcher does. Get this
  wrong and ButterLib opens a pop-up recommending you close the game.
- **Shows every installed copy.** If a mod exists twice at different versions (a local build in `Modules` and the
  Workshop release, say), both are listed and you choose which one loads. Ticking one unticks the other, because the
  engine loads a module id once. When necessary, a private launch folder links the selected copies into its own
  `Modules` directory so the game resolves the requested version. The original installations stay in place.
- **Profiles**: named mod sets with order, saved and switched freely. Share one as a file; import somebody else's.
  The **profile button** on the top bar switches profiles: pinned and recent ones first, then the rest.
  **Manage profiles…** (Ctrl+P) opens the Profiles window: groups, pins, a status per profile (**Ready**, mods
  **missing**, or mods changed since its last launch), search by name or by a mod it contains, and right-click to
  rename, duplicate, pin, move to a group (or drag it onto one) and delete. Right-click a group to rename or delete it
  (its profiles move to Ungrouped). A deleted profile goes to **Recently deleted**, where right-click → **Restore**
  brings it back.
  **Verified by ModderLords** lists mod sets we have checked work, each with who vouches for it (gold: the
  maintainer; silver: Coodsz; green: players' reports) and the exact versions it was checked with; a mod you have at
  another version says so. **Use this profile** opens one as it is, and **Get missing mods…** subscribes to what you
  lack on the Workshop. The maintainer's own mods (Modular Smithing 2, Modular Warehouses) come from their GitHub
  release when the Workshop does not have that version yet: the download is checked against the hash in the verified
  profile and goes to ModderLords' own `mods` folder, never to your game's Modules folder.

### As a coop host

- **Launches the official server engine directly** with the module list and load order you choose.
- **Uses mods where they are.** Your game `Modules` folder and Steam Workshop items are linked into the server with
  NTFS junctions (no admin rights). Removing a mod removes only the link. Workshop updates flow through automatically.
- **Works when Steam is on an exFAT or FAT32 drive.** Those drives cannot hold junctions, so the server is started
  from a private view under `%LOCALAPPDATA%\ModderLords\server-view` that links back to the real install. Still
  nothing is copied, and the console says when this is in use.
- **Loads client-only mods on the server.** Mods that only ship a client build, or whose manifest says "client only", get
  a small shadow copy of their `SubModule.xml` so the headless server accepts them; the mod folder itself is never edited.
- **Resolves mod DLLs the engine cannot find.** A tiny helper is loaded into the engine that finds each mod's own
  libraries and the client-only UI assemblies mods reference. It patches nothing.
- **Saves**: reads every save's header (character, level, day, mods it was written with) and shows how it differs from
  your profile. Never blocks a launch and never rewrites a save; the engine loads mismatched saves with a warning.
- **Server settings** rendered into `server-config.json` (port, password, Steam discoverability, autosave, log file),
  with a backup of the previous file each time.
- **Gameplay settings** (`mod-config.json`: difficulty, fast forward, auto pause, cheats, looter multiplier, and so on)
  edited in place, keeping the Coop mod's own comments.
- **Readable console**: every engine line is classified (engine chatter, module loading, server, Coop, warnings,
  errors, milestones). Filter by category, search, show errors only, send console commands, and stop cleanly.
- **Player mod list**: a copyable list of exactly what players must enable (Coop requires an exact match of community
  mods and versions), plus a "check my client" button that compares this PC's Bannerlord launcher selection to the server.
- **Version drift banner**: if a mod updated since your last launch, you are told players must update and the server
  needs a restart.
- **Coop and game version check**: if the installed Coop makes calls the installed game no longer has (Coop 0.1.7 on
  Bannerlord v1.5.7), a banner and the launch messages say that players on that game version cannot join. Install
  the Coop built for your game version (0.1.9 for v1.5.7), or keep the game on the version your Coop supports
  (Steam: Bannerlord, Properties, Betas). With Coop builds for both versions installed, ModderLords hosts and plays
  with the one that fits the installed game, and the Folders window names the game version each server runs.
- **Coop's terms**: Coop's server will not start until its host accepts Coop's EULA and licence. ModderLords shows
  both in full in a window of their own and starts the server once you agree; it never accepts them for you.
- **Safety**: a server on this PC is tied to the launcher, so it can never linger headless if the launcher closes; errors
  are logged instead of crashing the app. A server on a Linux machine (Host tab, **Run this profile's server on**) is meant to
  keep running, and the launcher reconnects to it.
- **Server guards** (the bundled `DedicatedServer.ModderLordsCompat` module): single-player mods that open inquiries or
  screens on the headless server get their pop-ups answered and their screen pushes swallowed instead of crashing.
  Server-only; players need nothing extra.
- **Server upkeep and house rules** (Host tab): scheduled restarts with a warning to players, updating a running server
  to your newest mods with one button, pausing while someone
  joins, and optional rules such as freezing offline players' gold and XP, stopping offline players' heroes (and, if you
  choose, their family, party or clan) from aging, or keeping AI kingdoms from declaring war on players. A returning
  player gets a "While you were away" list of what happened to their fiefs, kingdom, family and clan.

---

## Requirements

To play with mods:

- Windows 10/11, 64-bit.
- Mount & Blade II: Bannerlord v1.5.7 (or v1.4.8) installed through Steam (ModderLords finds it in any Steam library).
- Your mods installed the normal way: under the game's `Modules` folder or subscribed on the Workshop.

To host a coop server, additionally:

- **Bannerlord Coop** built for your game version:
  - **v1.5.7**: Coop 0.1.9 or 0.1.8 (a client module and a dedicated server package). New Coop releases reach
    [bannerlordcoop.com](https://bannerlordcoop.com/) before the Workshop. ModderLords offers to download and install
    both for you. To do it by hand, put the client's `Coop` module in the game's `Modules` folder, unpack the dedicated
    server package, and pick its folder under **Folders…** (ModderLords also finds it in
    `Downloads\BannerlordCoop Dedicated Server`).
  - **v1.4.8**: Coop 0.1.7, subscribed on the Steam Workshop (item 3770450698). Its dedicated server lives inside that
    workshop item; ModderLords finds it automatically. Coop 0.1.7 does not run on v1.5.7.

  ModderLords is tested against Coop 0.1.9 on Bannerlord v1.5.7. Coop 0.1.9 renamed its server program to `ServerTUI.exe`; ModderLords before 1.17.0 does not recognise a 0.1.9 server folder.
- Everyone who joins needs the same community mods and versions enabled in their own Bannerlord launcher. Use the
  Share tab to hand them the list.
- **War Sails** works with Coop 0.1.8 and later on v1.5.7, but it is off on the server unless the host turns on
  `modOptions.warSails` in `mod-config.json`. Players match the server: War Sails on if the server has it on, off if
  not. On Coop 0.1.7, players must disable it.

The release zip is self-contained; no separate .NET install is needed.

---

## Install

1. Unzip the release anywhere you can write to (for example `C:\Games\ModderLords`; not Program Files, where updates
   cannot install). Keep all files together — hosting needs the `bin` and `compat` folders next to the exe; playing needs neither, but there is no reason to
   split them up.
2. Run `ModderLords.exe`. It opens on the Mods tab with your installed mods listed; there is nothing to set up. When
   it finds no Bannerlord Coop it offers to download it: that is only needed for hosting, so **No** is fine if you only
   play.
3. If Windows SmartScreen warns about an unknown publisher, choose "More info" then "Run anyway". When it starts
   it checks GitHub for a newer ModderLords and Coop release, and refreshes the compatibility database, the verified
   profiles and this week's crash statistics; a newer ModderLords or Coop is downloaded only when you say so (see
   [Updates](#updates)). Servers you host send short anonymous crash and desync reports unless you untick that on
   the Server tab (see [Crash and desync reports](#crash-and-desync-reports)). It changes nothing outside the folders listed under
   "Where things live".

   <a id="updates"></a>**Updates.** When a newer release exists, a green banner offers **What's new**, **Update now**,
   **Later** and **Skip this version**. Update now downloads the release, checks it against the checksum GitHub
   publishes, replaces this copy and restarts; your profiles are kept, and the files it replaced are kept in a
   `.previous` folder beside the exe. **Updates** on the top bar checks straight away. It cannot update a copy in a
   folder you cannot write to (such as Program Files) and opens the download page instead. To turn the startup checks
   for ModderLords and Coop off, set `"CheckForUpdates": false` in `%LOCALAPPDATA%\ModderLords\ui-state.json`.

To uninstall: delete the folder; mods ModderLords installed for you are in its `Mods` folder and go with it (or in
`%LOCALAPPDATA%\ModderLords\mods` when that folder could not be written). Playing
with mods creates nothing inside your game install, so there is nothing else to clean up.
If you hosted, remove the links it created inside the server: first delete each profile in the
Profiles window (that removes its junctions), or delete `%LOCALAPPDATA%\ModderLords` and the junctions under
the server folder's `engine\Modules` (for the Workshop's 0.1.7 server,
`...\steamapps\workshop\content\261550\3770450698\DedicatedServer\engine\Modules`). Delete only the entries that are
links, never the server's own folders.

> **Upgrading from Modular Bannerlords Coop?** This is the same project under a new name. Your profiles, local
> compatibility records and settings caches are copied automatically on first run from `%LOCALAPPDATA%\ModularCoop`
> to `%LOCALAPPDATA%\ModderLords`; the old folder is left untouched and can be deleted once you are happy. The
> launcher's own in-game modules were renamed too, so delete the leftover `ModularCoop.Compat` and
> `DedicatedServer.ModularCoopCompat` folders from your game's `Modules` directory — the Mods tab reminds you if
> they are still there. From v0.9.0 the licence is [PolyForm Noncommercial](LICENSE): you may now share and modify
> this, noncommercially.

---

## What is in the download

```
ModderLords.exe   the launcher (everything it needs is inside it)
README.txt                   this guide
LICENSE
bin\                         the assembly-resolution hook the server loads
compat\                      the in-game modules: server guards, the shared sync module players install, standalone
                             co-op compat modules, and test modules' step DLLs
data\                        the bundled compatibility database
docs\                        this guide as markdown, the roadmap, third-party notices
```

Nothing needs unpacking or installing: run the exe from wherever you unzipped it.

---

## Player mode and Host mode

Since 1.2.6 ModderLords always runs in Host mode: it no longer asks on first run, and the toolbar's mode button is
hidden. A copy that was in Player mode is moved to Host mode the next time it starts.

- **Host mode** is the mod loader — the **Mods** and **Share** tabs — plus running the Bannerlord Coop dedicated
  server: the Saves, Server, Host, Gameplay, Mod settings, Console, Characters, Smoke test and Performance tabs, the server buttons, and the server
  half of the Share tab.
- **Player mode** was the mod loader alone, with nothing about dedicated servers shown. The descriptions of it below
  are kept for reference; it cannot currently be selected.

Your window size, theme and selected tab are remembered between runs.

---

## Playing on the machine that runs the server *(Host mode)*

> In Player mode the same button reads **Play** and does something simpler: it passes your mod list to the game on
> the command line and writes nothing to disk. Everything below is about Host mode, where the point is to join the
> server you are running, so the *server's* mod list is the one that has to be matched.

While the coop server is up, Steam's **Play** button for Bannerlord is unavailable: the Coop mod logs the server on
to Steam as a game server for Bannerlord, so Steam treats the game as already running. This is part of the official
Coop dedicated server package (its assemblies are hash-verified at boot, so it cannot be turned off) and not
something this launcher does.

**Launch client** in the top bar starts Bannerlord directly with an explicit module selection matching the server,
including its Coop client module. If the server is running, its captured launch selection is used even while you
edit another profile. The client is independent of this app — closing ModderLords does not close your game.

Before it starts the game it also brings your module list in line with the server, so the join is not refused over
a mismatched mod list. It shows you exactly what it will change first — which mods it turns on, which it turns off
(Coop rejects a client that has community mods the server does not), and any it reorders to match the server's load
order — and nothing is written until you accept. Tick **Don't ask again for this profile** to have it apply silently
from then on.

The official module selection is reconciled with the profile; your multiplayer mod list and the launcher's DLL
list are left alone. The previous file is copied to
`%LOCALAPPDATA%\ModderLords\launcher-backups\<timestamp>\` before every change. What it cannot do is install a
missing mod or change a version already on disk. Missing selected modules and versions that do not match the server
stop the launch with an explanation, so an incomplete set is not started accidentally.

A mod you subscribed to since the Bannerlord launcher last ran is not in that file at all — the launcher only lists
what it has scanned — so the sync adds the entry itself rather than telling you the mod is missing. It also warns
when a mod is still ticked in the launcher but its folder has gone from this PC.

Launch client also keeps the shared `ModderLords.Compat` module installed for you. When a profile uses Settings
sync, the launcher copies its own bundled build into `<game>\Modules\ModderLords.Compat`, and replaces it whenever
the build it carries is newer than the one already there — so you never copy it out of the release zip by hand, and
it cannot fall behind. It never downgrades a newer copy, never touches any other module, and keeps the copy it
replaced under `%LOCALAPPDATA%\ModderLords\module-backups\`. If your game lives somewhere Windows will not let the
launcher write, it says so instead of failing quietly.

**Share tab → Match server…** shows the same comparison on demand, including when there is nothing to change, so
you can check what Launch client would do without launching anything.

---

## Performance

The **Performance** tab shows how the server is running: tick rate, the worst single frame in each window, the
engine process's CPU share and memory, how much data the server sends and receives, plus whether campaign time is
actually moving.

![The Performance tab: tick rate, worst frame, engine CPU and memory, each judged against this session's own normal range rather than fixed thresholds](docs/images/performance-tab.png)

There are no fixed good/bad numbers, because there aren't any — what is normal depends on your machine, your mod
set and how many people are on. Instead it learns what YOUR server does: the first minute after launch is ignored
as world load, and after that each reading is compared against the session's own normal range. It only says
something is wrong when a metric has sat outside that range for 30 seconds, so a save write or someone joining does
not raise a false alarm.

Measuring is deliberately cheap. The server counts frames in a few variables and prints one line every ten seconds;
CPU and memory are read by the launcher watching the process, which costs the server nothing at all. Those two are
the numbers that would have shown v0.8.3's runaway long before the stutter was noticeable. Tick rate needs the
compat guards module (on by default); the player count needs Settings sync, and the tab says so when it is missing.

**Upload** and **Download** are the server's traffic with all players together, in kbit/s or Mbit/s, and the line
above the meters adds how much data the session has moved in total. Upload is the one to hold against your
connection's upload speed. They also need Settings sync.

- Nothing inspects packets. Coop's network library keeps running totals of what it sends and receives; the server
  reads those every ten seconds and prints one line.
- The figures include an allowance for each packet's IP and UDP headers, so they are close to what a router shows.
- They cover Coop's game traffic only, not Steam or anything else the machine is doing.
- Traffic follows how many players are on and what they are doing, so these two meters show their usual range but
  never raise the "outside the normal range" warning. With nobody connected they read zero and are not recorded.

Each session's summary is written to `%LOCALAPPDATA%\ModderLords\perf\` so real thresholds can be worked out later
from real data.

---

## Sharing a mod list

Handing somebody your modpack is what a mod loader is for.

**Share tab → Export…** writes the mod list to a `.json` file: every mod with its version and workshop link, the
Coop build you are running, the server-side roles, and — as the order of the list itself — the load order. Send that
file to whoever needs it. Optional official modules and DLC selections are included too; older lists that do not
specify them retain the default behavior. Sharing and export refresh the current selection automatically.

The order written to the file is always the **player's** order, including where Coop sits. Lists written before ModderLords 1.0.3 did not record
Coop's position; importing one leaves your Coop where it is and says so.

Imported modules that are not installed remain visible as **Missing**, with their requested versions and download
links retained. They are not passed to the engine. Download them and click **Rescan mods** to resolve them, or untick them
to launch an intentionally reduced set. Exporting again preserves the missing requirements.

In Host mode, the shared list is labeled with the running server's profile and stays tied to its launch snapshot.
Edits to another profile take effect on a later server launch.

**Get share code** on the Share tab sends the same list as a short code such as `ML-7KQ2XD` instead of a file;
**Open a code** reads one (see [Share](#share)).

Private client launch views live under `%LOCALAPPDATA%\ModderLords\client-launches`. They contain directory links
and copies of the game root's small top-level files, not copies of installed mods (a mod with a **Server only**
folder is a folder of links plus copies of the files directly inside it). They remain after ModderLords
closes so a detached game can keep using them. Do not remove a view while its game is running.

**Import…** reads one back and offers the two things it is good for, either or both:

- **Create a profile.** Same mods, same order — and, for another host, the same roles — ready to launch. Copies are
  found by id on their PC, so your folder layout does not have to be reproduced.
- **Set up my Bannerlord launcher to match.** For somebody who still plays through the TaleWorlds launcher, or is
  joining a server: it ticks the right mods, unticks the rest and puts them in your order, showing you the changes
  first.

The file cannot install mods. Anything the importer does not have is listed as missing, with the workshop link where
one is known.

---

## The tabs

Every tab is always shown (ModderLords always runs in Host mode): **Mods**, **Saves**, **Server**, **Host**,
**Gameplay**, **Mod settings**, **Console**, **Characters**, **Smoke test**, **Tests**, **Share**, **Performance**,
**Supported mods** and **Thank you**. **Live Servers** is there while ModderLords runs a test server to join.

### Mods


![The Mods tab with its Kind, Version, Role, Settings, Bins, Compat, Notes and Folder columns](docs/images/mods-tab.png)
Every module found on this PC, in three bands:

1. **Frameworks** — mods whose manifest says the game's own modules load *after* them (Harmony, ButterLib,
   UIExtenderEx, MCM). They sit above the game, as the TaleWorlds launcher also places them.
2. **Game** — the game's own modules and DLC. You can turn these on and off; the engine decides their order.
3. **Mods** — everything else, loading after the game.

A row is dragged, or moved with **Move up** / **Move down**, freely inside its band and never out of it: which band a
mod is in comes from its manifest, not from preference, so a move across would simply be undone by the next sort. The
buttons grey out at the ends of a band, and a drag shows a line where the row will land.

A mod installed more than once at **different versions** gets one row per version, with the folder shown, so you can
pick the copy that loads. Ticking one unticks the others; the engine loads a module id once. Two copies at the same
version are one row, except builds that ModderLords downloaded from GitHub: each has its own row, named after its
release (such as `v2.0.0.16-coop.10-pre`), so you can switch to another build or go back.

Stock server modules and Coop itself are never listed.

For a mod that does not work in Coop yet, right-click it and choose **Request a Coop patch for this mod…**. It opens the
[commissions board](docs/HOW-IT-WORKS.md#the-commissions-board) at that mod, to request a Coop patch or donate toward
one. **Want a mod in Coop? Request it here** on the bottom bar opens the board itself, and each
suggestion on the **Thank you** tab has **Donate toward it**.

| Column | Meaning |
|---|---|
| On | Load this mod (single click). |
| Kind | `Framework`, `Game`, `DLC` or `Mod` — which band the row is in, and why it sits where it does. |
| Version | What the mod's `SubModule.xml` says. Bannerlord versions are a prefix letter then numbers only (`v1.2.3`, `e1.4.6`); anything else is read as `a0.0.0` by the game and everything else, so a version that cannot be parsed is shown as written and flagged in Notes. |
| Role | Host mode only. See below. |
| Bins | Host mode only. Which builds the mod ships: `server` (made for dedicated servers), `client`, or both. |
| Compat | Host mode only. The curated verdict from the compatibility database (see below): green **Works**, amber **Needs recipe** (works with Server-only logic and the recorded behaviours), red **Broken**, grey **Unknown**. `· untested version` means your copy is not one of the versions the record was checked with. Hover for notes, tested versions and where the record came from. With no record, ModderLords' own guess in italics: **Likely works (auto)** for data-only mods and for server-safe code mods whose entry points need no Coop work, otherwise **Unknown (auto)**; hover for the reasons ([how it decides](docs/HOW-IT-WORKS.md#the-automatic-verdict)). For a mod with Coop support written for parts of it (TAOM, Improved Garrisons, My Little Warband, Bellum Civile, Europe 1100), the tooltip also says where that support comes from, whether that mod is installed, and whether it was made for another version than yours. Empty while the scan is still running. |
| Settings | What the Mod settings tab will find for this mod: `MCM`, `own settings (N values)` (a plain settings class found by the scan), both, or `none found`. Hover for the class names. |
| Locked to host | With Settings sync on: ticked, players get this mod's settings from the server and their own changes are put back; unticked, each player keeps their own. Leave it ticked for mods whose settings change the shared world. |
| Source | Where this copy was found (game `Modules`, Workshop, an extra folder), or `MISSING` for a mod in the profile that is not on this PC. |
| Notes | Host mode only. `version the game cannot read`: the manifest's version is not a form Bannerlord parses. `client-only tags`: its manifest asks servers to skip it (handled by the Server + Client role). `data only`: XML content, no code. `saves its own data`: its code writes data of its own into the save, so removing it from a world that has used it loses that data or can stop the save loading. |
| Folder | Where the mod lives. A number as the folder name means a Steam Workshop item. |

**Roles** (Host mode only)

The Role column says where a mod's code runs. The name in brackets is what profiles, shared mod lists, the launch log
and the command line call the same thing.

- **Server + Client** (`Run`): load the mod's code on the server as well as on players' games. The default for
  gameplay mods.
- **Client only** (`DependencyOnly`): keep the mod in the server's list so the Coop handshake matches players, but
  load none of its code there; it runs on players' games only. The default for client-side frameworks: Harmony,
  ButterLib, UIExtenderEx, MCM (MCM's settings core is still loaded so mods that read settings work).
- **Client optional** (`ClientOptional`): the mod is not on the server at all, and each player chooses whether to run
  it. For mods that only change what one player sees: overlays, camera and interface mods. The server is told which
  mods these are and leaves them out of its join check, so players with and without them can both join; every other
  mod is still matched exactly. Your own **Launch client** runs the ones you have ticked. A shared mod list marks them,
  and a player who does not have one is not asked to get it. Needs Settings sync, because the join check is relaxed
  inside the ModderLords module the server loads. Do not use it for a mod that changes gameplay: players would be out
  of step with each other and with the server.
- **Mod decides** (`AsShipped`): hand the manifest to the engine unchanged and let the mod's own tags decide what the
  server loads. Only for mods built for dedicated servers.
- **Server only** (`Run` with **Server-only logic** ticked): the mod's behaviours run on the server and players' games
  skip them. Experimental: it is offered only with **Experimental compatibility** on (Server tab → Advanced) and needs
  Settings sync. See [Server-only logic](#server-only-logic-layer-1-needs-settings-sync-on). With the switch off, a mod
  set this way shows as Server + Client, which is how it launches, and the tick is kept for when the switch is back on.

**Order**: the right-hand panel shows the full engine order — what will actually be loaded, after dependencies are
resolved. **Use engine order** sorts the list to match it. Messages about missing dependencies, duplicate versions and
unreadable version numbers appear under it.

**Rescan mods** re-reads the disk. **Re-sync junctions** (Host mode) recreates the links inside the server after a
Workshop update or after Steam re-downloaded the server.

**Toggles above the list**

| Toggle | Default | What it does, and when to change it |
|---|---|---|
| My order wins | off | Use the list exactly as you wrote it, even where a mod's manifest declares a different order. Conflicts are still listed under the order preview, so you can see what you are overriding. Leave it off unless a mod's declared order is wrong — which does happen; see [Hosting a map-replacing mod](#hosting-a-map-replacing-mod). |
| Automatic validated contracts | on | Let a shipped compatibility contract activate itself when it fingerprint-matches the exact binaries you have installed **and** has passed offline and integration validation. Nothing activates on a guess. Turn it off to run with no automatic adapters at all. |
| Server-only logic | off per mod | Only visible with **Experimental compatibility** on (Server tab → Advanced). Ticking it on a Server + Client mod is the same as choosing **Server only** in the Role column. See [Server-only logic](#server-only-logic-layer-1-needs-settings-sync-on). |

### Saves *(Host mode)*

Every `.sav` in the server's save folder with the character, level, day and the community mods it was written with.
Selecting one sets it as the save to host, also while a server runs; when that is another save than this profile hosted
last, **Launch server** asks before hosting it. ModderLords opens with the profile open last and the save it launched
last, so **Launch server** goes on where you were. The box below lists differences between that save and your current mod set.
The engine loads such a save anyway and logs *module mismatch ... Forcing load anyway*; the tool never rewrites a save.

A save started with **Campaign** (Story Mode) instead of **Sandbox** cannot be hosted: the server has no StoryMode
module and crashes while loading it. The box and the launch log say so when the selected save is one.

**Backups.** The server autosaves and saves on stop over the one file it hosts, so ModderLords keeps copies of it in
`CoopData\DedicatedServer\ModderLords\save-backups\<save>\`: one when the server starts, one an hour while it runs (a
save written in the last 30 seconds waits for the next check), and one after it stops. Coop's session file, which
records which player owns which character, is copied with each one. A copy is only taken when the save changed, so a
server that crashes on every boot does not replace the good copies with the broken one. The last 5 start copies and the
last 8 others are kept, separately, so a long session cannot push out the copy from before it began. Budget for 13
copies of the save on disk (plus up to 5 taken when an older version is loaded).

Each save is listed once. A save with older versions has a **+**: it opens them under the save, the save as it is now
first, then Coop's own two previous saves (`<save>.backup1`/`.backup2`, which no longer clutter the list) and the
copies above. Click the version the next **Launch** should load; the **Loads** column shows the choice ("newest" unless
you picked another). Choosing changes nothing on disk. At Launch, the save as it is now is backed up (with its player
file) and the chosen version takes its place, so you can always come back from the same list. A version without a
player file loads without one, and players make new characters.

**Launch server** hosts the save picked here. **Create new world**, beside it, makes a new one (so does Launch server
when the profile has no save yet). Before launching, a **New world** box shows what the world keeps:
the save name, **Make the world with your mods** (the Server tab's **Generate a new world with the active mods**),
**Make the world with War Sails** (`modOptions.warSails`, when the Coop server can run it; unticked when your own game
has no War Sails, since every player needs it), the difficulty preset
with a link to the Gameplay tab, and the main Server tab settings (server name, password, Steam, Settings sync, Server
guards), with a side list of the mods the world is made with. **Create and launch** saves the choices; **Cancel** launches nothing. Left off, the
world is copied from the official `default_new_game.sav` (or `default_new_game_warsails.sav` with War Sails on) and is
a **vanilla** world without your mods. When the selected
modules include TAOM, TAOM_Map and LOTRLOME_Armory and the name is new, the launcher creates that campaign in a
private preparation phase before hosting it. The launcher does not ask users to copy `AssetPackages`, `DsAssetPackages`,
or any other game files.

**Keeping a single-player character.** Importing a world from the game has a box, **A player keeps this save's
character**: that player joins as the save's own hero, with its party, clan and holdings, instead of making a new one.
From the command line it is `import-save --from NAME --takeover [STEAMID]`.

### Server *(Host mode)*

![The Server tab: server name, join port, password, Steam discoverability and visibility, autosave, server guards, settings sync, new-world generation, the stall warning, log file, engine port, the trace switches and crash reports](docs/images/server-tab.png)

Everything here is saved in the profile, apart from crash-report sending and Experimental compatibility, which belong
to this install. The **New world** box a launch shows before making a new save also offers
the server name, password, Steam, Server guards and Settings sync. The connection settings are written into `server-config.json` at launch, with
a backup of the previous file under `config-backups`; the rest change how the launcher prepares and watches the server.

| Setting | Default | What it does, and when to change it |
|---|---|---|
| Join port | 4200 | The UDP port players connect to. Forward it on your router for direct joins; Steam joins need no forwarding. Change it only if something else on the machine already has 4200. Another port needs Steam visibility Public or Steam discoverability off; otherwise the server stays on 4200 and says so. |
| Password | empty | Players are prompted for it. Empty means anyone who can reach the server may join. |
| Steam discoverability | on | Advertise the server on Steam, so players can find it in the Coop mod's browser without port forwarding. Needs a logged-in Steam client running on this machine. Turn it off for a private, direct-IP-only server. |
| Steam visibility | Public | Who sees the advertised server: public, friends only, or none. Only meaningful with discoverability on. |
| Autosave minutes | 5 | How often the server autosaves. `0` disables it — don't, unless you are testing. |
| **Server guards** (Compat module) | **on** | Loads the launcher's `DedicatedServer.ModderLordsCompat` module, which answers inquiries and swallows screen pushes so single-player mods do not crash the headless host. Server-side only; players need nothing. Leave it on — turn it off only to prove a crash is not caused by the guards. |
| **Settings sync** (ModderLords.Compat) | **on** | Pushes the server's MCM settings to joining players, and enables the [Mod settings](#mod-settings-host-side-live-or-offline) tab. It adds the shared `ModderLords.Compat` module to the server **and to the player mod list**, so every player must install and enable it — see [Settings sync](#settings-sync-optional-players-install-one-extra-mod). Leave it on for mod settings decided by the host rather than by each player's local file. A profile made when this was off by default keeps its own setting. |
| **Compat files** | the one that came with ModderLords | Which version of `ModderLords.Compat`, and of the co-op compat module of a mod you ticked, this profile uses: the one that came with ModderLords, **Newest**, or a version. Versions are downloaded when the server starts. See [which version of the compat files](docs/HOW-IT-WORKS.md#which-version-of-the-compat-files). |
| **Generate a new world with the active mods** | **off** | Also set by the **New world** box that a launch shows before making a new save. Only applies when a **new** save has to be made. On, the launcher runs the engine once with your mods loaded and generates the campaign from them; off, it copies the vanilla `default_new_game.sav`, which lists only Native, SandBoxCore, Sandbox and Coop — so the world will not contain your mods, and the launch says so. An existing save is always loaded untouched, whatever this is set to. Generating costs one extra engine run before the server starts (up to 15 minutes with heavy mods). |
| **Bannerlord.Harmony / ButterLib / MBOptionScreen role** | **Client only** (`DependencyOnly`) | The launcher refuses to start if any of these is set to Server + Client (`Run`) or Mod decides (`AsShipped`). They are client-side infrastructure and need Mono.Cecil and the MonoMod assemblies, which the DedicatedServer package does not ship; the engine dies during assembly load about five seconds in. If you need a mod whose setup runs through Harmony at campaign creation, build that campaign in the real game and bring it over with **Import a world from the game** on the Saves tab. |
| **Warn if loading stalls** (seconds) | empty (5 minutes) | How long the launch console waits with no loading progress before saying so. `0` turns the warning off. Heavy mods can legitimately load for a very long time — TAOM's authors quote up to two hours — so raise it or set `0` for those rather than being nagged. |
| Server log file | on | Also write the server's own `logs\coop-server-*.log`, separate from the launcher's per-launch log. |
| Engine port / region | 7210 / EU | Internal engine values; leave them alone unless you know why you are changing them. |
| Trace tick / publish / bandits | off | **Diagnostics only.** These make the engine print hundreds of thousands of lines a second: the launch log grows by gigabytes a minute and the whole machine slows down. Use them to chase a specific bug, then turn them back off. |

Below the table, **Send crash and desync reports to help make more mods work** is on by default and remembered for
this install, not per profile. See [Crash and desync reports](#crash-and-desync-reports) for exactly what is sent.

Under **Advanced** there is one more:

| Setting | Default | What it does, and when to change it |
|---|---|---|
| Experimental compatibility | off | Enables the **Server-only logic** column on the Mods tab, its **Behaviours…**, **Authority…** and **Analyze operations…** buttons, and opt-in tracing. While it is off, Server-only logic ticks are kept in the profile but ignored at launch, and the launch console says so. It changes how a mod's own code runs and works for some mods only — see [Server-only logic](#server-only-logic-layer-1-needs-settings-sync-on). Applies to the next launch. Saved for this install, not per profile. |


### Host *(Host mode)*

How the server runs once it is up. Everything here is saved with the profile.

- **Your servers**: every server on the Linux machines you added and one running on this PC, whether it is up and how many
  are playing. **Manage** opens a running server's profile and connects to it, without changing or restarting anything.
- **Run this profile's server on**: **This PC**, or a Linux machine (a VPS or a spare PC on Ubuntu 22.04/24.04 or Debian 12)
  added with **Add Linux server…**. It shows once **Are you Cool?** is ticked at the bottom of the **Thank you** tab.
  The password is used once, to install ModderLords' own SSH key, and never saved.
  Each launch brings the machine up to date (TaleWorlds' Linux server, Coop and your mods; only what changed is sent).
  The server keeps running when ModderLords closes, and ModderLords reconnects to it when it opens. The line under the
  top buttons says which server you are connected to; **Disconnect** or opening another profile leaves it running. Players join by
  address (Direct IP), so the Steam settings are hidden for it. Mod settings, gameplay rules and bans reach it as they do
  a server on this PC, and the machine does the scheduled restarts and save backups itself, so they happen while
  ModderLords is closed. It also starts the server again after a crash (at most 3 times in 15 minutes) or a reboot, and
  keeps each run's log for 14 days. The Saves tab lists the backups there, and can copy one to this PC.
- **Server upkeep**: **Restart every N hours** stops the server (the stop saves the campaign) and launches it again
  with the same world, whatever is picked on the Saves tab; the Console and every player get a warning 10 minutes and 1 minute before. **Also export ModderLords.Compat to**
  keeps an up-to-date copy of the client module in a folder you choose (a shared Dropbox or OneDrive folder, say), so
  friends can copy it into their game.
- **Update server**: restarts a running server with the newest mods and compat files on this PC. It shows what changes and
  checks that the server can start with it, warns the players (now, or 1, 5 or 10 minutes ahead; **Cancel update** calls
  it off), then saves, stops, backs the world up and starts it again. On a Linux machine it leaves the server's game
  version alone, and keeps the old server until the new one is up.
  Windows locks a mod's DLL while the server on this PC uses it: press **Stop** before you replace a mod by hand, then
  **Launch server**.
- **Campaign time**: pause the running server, and **Pause while a player is joining** holds it at Pause from the
  moment a player connects until they reach the map.
- **Gameplay rules** (need Settings sync): freeze offline players' gold and XP; stop aging while offline (off, own
  hero, family, party or whole clan); show returning players what happened while they were away (on by default);
  protect player kingdoms from AI wars,
  and optionally from rebellions; heroes get both perks of a pair. **Apply** sends them to a running server at once.
- **Mod presets** (need Settings sync and a running server): mods that offer their host settings presets list them
  here, one button each. Retinues 2.0 offers Default, Freeform and Realistic; in Coop its players' own preset buttons
  are off, because a preset rewrites every Retinues setting and the server's settings are every player's rules. The
  server applies the preset and the mod saves it; the settings sync sends it to players within a few seconds. A mod
  offers presets with a public static class `HostPresets` (`string[] Names`, `string Apply(string name)`).
- **Coop's terms**: when Coop's server stops because its EULA has not been accepted (exit code 6), a **Bannerlord Coop server terms** window shows the
  EULA and licence in full. Read to the end of each and agree, and the server starts. Coop records the acceptance
  itself; ModderLords never accepts for anyone.

### Gameplay *(Host mode)*

The Coop mod's `mod-config.json`: campaign difficulty (VeryEasy / Easy / Realistic per category), births and deaths,
fast forward, auto pause, client cheats, gold and food rules, wanderer limit, kingdom clan tier, smithing stamina,
looter multipliers, executions, nameplates. **Difficulty preset** sets the difficulty rows to one of the game's presets at once (or shows Custom when they
match none). Edit, then **Save to mod-config.json**; **Reload** reads the file again. Applies on the next server start.

![The Gameplay tab: the Coop mod's mod-config.json rendered as editable rows, each showing its current and previous value](docs/images/gameplay-tab.png)

### Console *(Host mode)*

Filters: **Engine** (the engine's own chatter, off by default), **Module load**, **Server**, **Coop**, **Warnings**,
**DLL probes** (see Troubleshooting), **Errors + milestones only**, **Auto-scroll** (follow the end; scrolling up
pins the view). **ModderLords only** hides everything but ModderLords' own lines, and **Console input + replies** shows only what
was typed and its answers. **Find** filters by text; **Copy shown** copies what is displayed. Type a server command in
the box and press Enter or **Send** (`help` lists them; `stop` shuts down). **Logs folder** opens the launcher's own
per-launch logs.

### Characters *(Host mode)*

Three sub tabs: **Players**, **Companions** and **Holdings**. **Refresh**, above them, reads all three from the running
server again.

**Players** is everyone with a character on the running server: name, clan, level, gold, whether they are online (and
in a battle or a siege), their Steam id and the address they connected from. The list updates by itself when someone
joins or leaves.

- **Edit…** opens the selected player's character: name, age, level, gold, hit points, unspent attribute and focus points,
  every attribute, skill (level and focus) and trait this world has, modded ones included. Type new values and press
  **Apply**; only what you changed is sent, the server checks every value against the game's own limits before it
  changes any, and the player's game picks the change up through Coop's own sync. Skills are set to exactly the value
  typed and do not change the character's level. Edits are refused while the player is in a battle or a siege.
  **Reset perks…** in the same window takes away every perk the character has chosen, so they can be chosen again in
  the game's character screen; skills, focus and attributes stay. The editor also changes the character's appearance
  and, on its **Family** tab, revives, marries, sets parents and moves clan: see
  [the character editor](docs/HOW-IT-WORKS.md#the-character-editor).
- **Export…** saves the selected player's character to a `.mlchar` file: name, look (face, body, gender,
  age), gold, attributes, skills, focus, traits, perks and battle and civilian gear, all by game id, plus the mod list of
  the world it came from. Nothing tied to that world comes with it (party, clan, fiefs, relations, quests).
- **Import…** brings a `.mlchar` file onto the selected player's existing character, so a player who joins a new
  world makes a throwaway character and the host puts their old one on it. The server first cleans the file for the
  world it is running: a skill, trait, perk, item or modifier from a mod this world does not have is dropped, a value
  over this world's limits is brought within them, and the host sees every such change before anything happens. Then
  pick what to bring across (stats, gold, look, gear, name; name is off by default) and press **Import**.
- **Kick** disconnects the selected player. Their character stays in the world and they can rejoin.
- **Ban** disconnects them and refuses them from then on, by Steam id and by the address they connected from (an
  address ban also refuses anyone else joining from that network). **Reason** is kept with the ban.
- **Unban** removes the selected ban.

**Companions** lists the other heroes of the players' clans, companions and family, with the player they belong to.
**Edit…** opens the same editor on one of them, perk reset and rename included.

**Holdings** lists every town and castle with the clan and kingdom that own it. Select one, pick a clan under **New
owner** (players' clans are listed first) and press **Give…**. The villages bound to it go with it and it joins the new
owner's kingdom. The change is the game's own, the one a granted fief goes through, so the garrison changes owner and
the governor is removed. It is refused while the settlement is under siege or in a battle. This list is read when the
server starts and on **Refresh**, not on every join.

Bans are a file, not a server setting, so they can be managed while the server is stopped and hold for every profile
this PC hosts. A game started without Steam has no id of its own, and a game on this PC connects from this PC's own
address; neither is ever banned, so a ban can never lock out everyone without Steam, or the host.

### Tests

Runs scripted checks inside a real game on this profile, without anyone playing, and says pass or fail per check. The
checks come in **test modules**, one per area (the stash, server-to-player sync, perks, worlds made by code...); tick
the ones you want. The **core checks** always run: every mod that loaded also started and loaded the copy ModderLords
picked, no mod showed an error on screen, and in Coop the server and your game agree on your hero.

- **Single player** starts just the game, with ModderLords.Compat added and Coop left out, and makes a world by code
  each run (or loads the **Test world** you pick). **Coop** also starts the server and joins it, and needs a test
  world: Coop checks change the world they run on, so your own campaign is never used. A profile whose world
  ModderLords generates (TAOM, or **Generate a new world with the active mods**) gets one of its own: the first run
  generates it (several minutes), and every run starts from a fresh copy. It is made again when the profile's mods
  change. The built-in checks run one after another on one world, so a Coop run starts the server and the game once.
- **Before the game starts**, every mod's calls into the game are checked against the installed version; a call the
  game no longer has stops the run there, naming it, instead of crashing the game.
- **A crash** ends the run at once: the game's crash prompt is answered No, and the crashed side's logs (and, for the
  server, a .NET dump that names the failing mod call) go into the run folder's `crash\` folder.
- **Run tests** uses the profile as saved; it refuses while the Server tab's server runs (Coop) or Bannerlord is open.
  The game opens in a small window behind your other windows and keeps running there, so you can go on using the PC;
  its display settings are put back afterwards. **Minimize the game** runs it minimized instead, which is also faster.
- After a run: a pass or fail per suite, each step with its message, and the run's log. **Open run folder** shows the
  report and the evidence (screenshots, logs, what each game saw); **Copy report** puts the report on the clipboard.
- Test worlds are saves you put in `%LOCALAPPDATA%\ModderLords\test-worlds\`. The newest 50 run folders are kept,
  and a crash dump for 7 days.

From a command line: `ModderLords.Cli test --profile NAME --modules stash,sync [--single-player]`, and
`test --list` for what exists. Mods with their own modules: Retinues, Modular Smithing 2, Bellum Civile and TAOM (Supply Lines).
`test --package <zip>` checks a mod's release zip and runs its modules against the zip's contents. Writing new checks: `docs/WRITING-TEST-MODULES.md`; to send someone the links,
`docs/WRITING-TESTS-LINKS.md`.

### Smoke test *(Host mode)*

Checks, without anyone playing, that this PC's game can join the server and stay on it. **Run smoke test** starts the
server if it is not running, then starts Bannerlord with the same mod list **Launch client** uses, plus Coop's own
automatic join. It waits for the campaign map, keeps the game there for **Seconds on the map** (60 by default), and
shows a checklist. **Run campaign time** lets the world's date move on meanwhile, **Close the game when done** and
**Stop the server afterwards if the test started it** tidy up after it (all three on by default), and **Cancel**
stops a run.

| Check | What it means |
|---|---|
| Server is serving | the server reached *SERVING* |
| Game started | Bannerlord started and began its automatic join (it fails at once if Bannerlord is already open) |
| Joined the server | the server listed a new player |
| World received | the server sent its world and the game loaded it |
| On the campaign map | the game got to the map. With no character for you in this world, ModderLords.Compat creates one at random (named "Smoke" and a number); it is a warning only when that could not happen (no Settings sync) |
| Server sees the player on the map | the server's own view of the player |
| ModderLords channel round trip | the game pinged the server through the channel every ModderLords layer uses, and the server answered (time in ms) |
| Stayed connected | no drop while on the map |
| No crash | neither process ended by itself, no new crash report, no fatal Coop error |
| No ModderLords warnings | neither side's compat module warned, which a test of the server alone cannot see |

Below those, for information: Coop's error counts by source (Coop logs thousands in a healthy session, so they do not
fail the test), server error lines during the join, the game's engine errors, and Coop's frame rate. Each run's report
and log slices are saved; **Open report folder** shows them and **Copy report** puts the checklist on the clipboard.

Don't use the PC while it runs: the game window comes to the front. It refuses to start while Bannerlord is already
running, and on a server with a password (the automatic join cannot send one). Coop's automatic join marks
`engine_config.txt` read-only; the test puts it back as it was.

From a command line: `ModderLords.Cli smoke --profile NAME`, or `smoke --attach --server-log PATH --profile-file PATH`
against a server that is already running somewhere else. The exit code is 1 when the test fails.

### Supported mods

What ModderLords does to make mods work in co-op. **For every mod** covers what any mod gets; **Mods with specific
support** lists the mods with their own compatibility work, installed ones first. Click a mod for what works, the
host setup it needs, and its limits. A mod on the commissions board has **Donate toward full Coop support** on its card, which opens
the [commissions board](docs/HOW-IT-WORKS.md#the-commissions-board) at that mod; a banner above opens the board.

### Live Servers

ModderLords' own test servers, one card each, while there is one. **Get ready to join** gets the exact mods the server
runs and makes a separate profile for it; **Join** starts Bannerlord with it and joins the server. By joining, you agree that the server's logs, player names included, are sent to ModderLords.
[More](docs/HOW-IT-WORKS.md#the-live-servers-tab)

### Share

Left: the exact mod list to hand somebody, with Workshop links where known, plus **Copy**, **Export…**
and **Import…**. **Get share code** turns the list into a short code such as `ML-7KQ2XD` instead of a file, and
**Open a code** reads one somebody gave you, then goes on as Import does. What a code sends is the list Export writes
and nothing else; it is kept until 90 days after it was last used. For a server on a Linux machine the list also says
where to join it (address and join port, for Direct IP), and the import window shows it with a Copy button.

Right: **Check my client** reads this PC's Bannerlord launcher selection and reports what the Coop
validator would say (missing, not enabled, version differs, extra mod enabled, DLC enabled), and **Match server…**
shows what would change and offers to apply it.

---

## App settings

These are the launcher's own, not a profile's. Most have a control in the app; the file is
`%LOCALAPPDATA%\ModderLords\ui-state.json`, read at startup and written on exit — **close ModderLords before editing
it by hand**, or your edit will be overwritten.

| Setting | Where | What it does |
|---|---|---|
| Mode | not changeable since 1.2.6 | Always Host mode; see [Player mode and Host mode](#player-mode-and-host-mode). |
| Theme | **Light** / **Dark** button on the top bar | Remembered between runs. |
| `Language` | globe list beside **Buy me a coffee**, bottom right | **System default** follows the Windows display language; **English** or **简体中文** (Simplified Chinese) picks one. Takes effect on restart. Text with no translation yet shows in English; server console and log output always stay in English. |
| `CheckForUpdates` | `ui-state.json` only | `false` stops the check on startup. **Updates** on the top bar still checks on demand. See [Updates](#updates). |
| `SkippedVersion` | set by **Skip this version** on the update banner | That one version is never mentioned again; a later one still is. Clear it to be offered the skipped version again. |
| `SendServerReports` | **Send crash and desync reports** on the Server tab | On by default. `false` sends nothing. See [Crash and desync reports](#crash-and-desync-reports). |
| Window size, position, selected tab | remembered automatically | — |

Per-profile things without a tab of their own:

| Setting | Where | What it does |
|---|---|---|
| Don't ask again for this profile | the **Launch client** confirmation dialog | Applies the launcher-list changes silently from then on. Warnings the sync cannot fix are still reported either way. |
| Extra mod folders | **Folders…** on the top bar | Folders holding mods outside the game's `Modules` folder and the Workshop. Pick the folder that *contains* the mods. |
| Game and coop server folders | **Folders…** | Leave empty to keep finding them automatically in your Steam libraries (and the Coop nightly installer's default folder). Set them for a GOG, Xbox or copied install. A server for another game version than yours is passed over for one that fits. |

---

## Crash and desync reports

When a server you host crashes, fails to start or desyncs, ModderLords sends a short report so we learn which mods and
mod sets break, without anyone having to write in. When a session ends without a problem it sends a shorter one, so
that crashes can be counted against the sessions that ran fine. Two more come from the player's side: when your own
game, started with **Launch client**, crashes, and when your server turns a player away because their
mods differ from the server's. The Console says each time one is sent.

**It is on by default. To turn it off, untick _Send crash and desync reports to help make more mods work_ on the
Server tab.** The choice is remembered for this install. Setting the environment variable
`MODDERLORDS_SERVER_REPORTS=off` also stops every report.

A report holds exactly this, and the server refuses anything else:

- the mods the server ran, with their versions, in load order (for a `game-crash`, the mods your game ran);
- the ModderLords, Coop and game versions;
- what happened: `crash` (the server stopped with an error after it was serving), `failed-start` (it stopped with an
  error before), `desync` (it kept running but logged an error with a stack trace while serving: Coop's server
  prints no message of its own when players' worlds drift apart, and a synced change that throws on the server is how
  they do), `clean` (it was serving and ended without any of those: a clean stop, your own **Stop**, or a
  scheduled restart), `game-crash` (your own game, started from ModderLords, crashed: the engine's crash watchdog
  caught it, or it exited with an exception code; closing the game or ending it in Task Manager is not a crash), or
  `join-refused` (your server turned a player away because Coop's join check found their mods differ);
- the exit code, the exception's type (such as `System.NullReferenceException`, or for a `game-crash` the one the
  crash watchdog names) and up to five method names from its stack trace, with file paths and line numbers cut off (a
  `clean` or `join-refused` report has no exception);
- how long the server ran (for a `game-crash`, how long the game ran);
- for a `clean` report only, the most players connected at once, when the server said (it does with Settings sync
  on); never who they were;
- for a `join-refused` report only, which mods differed: each mod's id with the server's version and the player's
  (empty when that side does not have the mod). Never the player, their address or anything else Coop logged about
  them. The same differences are sent once per server start, and at most 5 refused joins per start.

It never holds Steam ids, player or hero names, save names, IP addresses, machine or user names, file paths,
exception messages or log files. The report server keeps no IP or anything derived from one with the report, and
stores the day it arrived, not the time. `clean` reports are not even kept one by one: the server only adds one to a
count for that day, mod set and versions. A server stopped before it was serving, and exits that are a setup problem
rather than a mod's (Coop's terms not accepted, a modified Coop, War Sails settings), send nothing.
A new world whose making ended in a crash is a `failed-start`; one that ran out of time, or that ModderLords' own
world step gave up on, sends nothing.

**The logs, only if you say so.** After a `crash`, `failed-start` or `game-crash` report is sent, a banner asks _Send
the logs for this crash too?_ Only **Send the logs** uploads them: the same redacted ZIP that **I have a problem…** makes (see
[Reporting a problem](#troubleshooting)), never with a save, at most 10 MB. It goes to the ModderLords maintainer only, is not
public, and is deleted after 30 days. **No** sends nothing more, and the question is asked again only for the next
crash. Your logs are never sent without that Yes, whatever the checkbox says.

**Live Servers are the exception.** These are test servers ModderLords itself runs. After a crash they send their own logs
without asking, and those logs keep the names, Steam ids and addresses of the players who were on. Only the maintainer
can read them, and they are deleted after 30 days like any others. No server you host does this.

**Crash notes on the Mods tab (Host mode).** Every few hours ModderLords downloads the past week's crash counts from
the same report server: per mod version, in how many different mod sets it crashed, how many crashes that was, the
clean sessions beside them and the method of the error seen most; and per mod set, its crash count, by the mod set's
hash only. Only server crashes and failed starts are counted, not desyncs, players' game crashes or refused joins.
A mod that crashed in 3 or more mod sets this week gets a note in its **Notes** cell, such as _crashed in 9 mod sets
this week_, with the method it was mostly in on its tooltip. When the mod set the next launch would run, exactly and in
that order, crashed twice or more this week, a note above the list says so. A mod or mod set whose crash rate is no
worse than everyone's (with at least 10 clean sessions to tell) gets no note, so mods that every server runs, such as
Harmony, are not named for being in every crashed set. The notes are advisory only: they block nothing, and a mod
named may only have been beside the one that crashed. The download sends nothing about you or your mods: it is the
same request from every copy, and the counts are kept in `%LOCALAPPDATA%\ModderLords\crash-stats.json` (not used once
they are a week old). It follows `MODDERLORDS_SERVER_REPORTS`: `off` stops the download too; the checkbox only stops
what is sent.

---

## Where things live

| What | Where |
|---|---|
| Profiles | `%LOCALAPPDATA%\ModderLords\profiles\<name>.json` |
| Recent profiles and group names | `%LOCALAPPDATA%\ModderLords\profile-index.json` |
| Deleted profiles (to put back by hand) | `%LOCALAPPDATA%\ModderLords\deleted-profiles\<name>-<date-time>\` |
| Live Servers list | `live-servers.json` in the launcher's `data\` folder (bundled); the newer copy downloaded between releases in `%LOCALAPPDATA%\ModderLords\live-servers.remote.json` |
| Verified profiles | `verified-profiles.json` in the launcher's `data\` folder (bundled); the newer copy downloaded between releases in `%LOCALAPPDATA%\ModderLords\verified-profiles.remote.json` (with `verified-profiles.remote.meta.json`) |
| Mods downloaded for a verified profile, or added by dropping them on the window | `Mods\<Id>\<version>\<Id>\` beside `ModderLords.exe`; `%LOCALAPPDATA%\ModderLords\mods\` instead when that folder can't be written or is synced by OneDrive (and for copies from before 1.15) |
| Theme, window size, app settings | `%LOCALAPPDATA%\ModderLords\ui-state.json` |
| Compatibility database | `compat-db.json` next to the launcher (bundled); the newer copy downloaded between releases in `%LOCALAPPDATA%\ModderLords\compat-db.remote.json` (with `compat-db.remote.meta.json`); your records in `%LOCALAPPDATA%\ModderLords\compat-db.local.json` |
| Public crash counts (the Mods tab's crash notes) | `%LOCALAPPDATA%\ModderLords\crash-stats.json` |
| Mod settings overrides / cache | `%LOCALAPPDATA%\ModderLords\profiles\<profile>.settings.json`, `%LOCALAPPDATA%\ModderLords\cache\<profile>.settings-cache.json` |
| Shadow mod folders (rewritten manifests + links) | `%LOCALAPPDATA%\ModderLords\overlay\<profile>\` |
| Launcher logs | `%LOCALAPPDATA%\ModderLords\logs\launch-*.log`, `app-errors.log` |
| Support bundles you created | `%LOCALAPPDATA%\ModderLords\support\` |
| Smoke test reports (last 20) | `%LOCALAPPDATA%\ModderLords\smoke\<date-time>\` |
| Ban list (Characters tab) | `Documents\Mount and Blade II Bannerlord\CoopData\DedicatedServer\ModderLords\bans.json` |
| Server data (saves, server-config.json, server logs, config backups) | `Documents\Mount and Blade II Bannerlord\CoopData\DedicatedServer\` |
| Gameplay config | `Documents\Mount and Blade II Bannerlord\CoopData\mod-config.json` |
| The server itself (untouched except for links under `engine\Modules`) | `...\steamapps\workshop\content\261550\3770450698\DedicatedServer\` |

---

## Troubleshooting

**The console shows grey "Cannot load: X.dll" lines during startup.** Normal. The engine tries every referenced DLL by
bare name first, logs a miss, then the helper resolves it. They are hidden unless **DLL probes** is ticked. A real
failure shows in red right after.

**A mod is installed and enabled but does nothing — no menus, no settings page, and the server says the player does
not have it.** Windows blocked it. Files extracted from a downloaded zip are tagged as coming from the internet, and
the .NET loader then refuses the mod's DLLs — silently: the folder loads, the code never runs. The launcher checks for
this on every scan and shows a banner naming the affected mods, with **Unblock them** to clear it; restart Bannerlord
afterwards. To avoid it in the first place, right-click the **zip** before extracting → Properties → **Unblock**. If a
file refuses to clear, close Bannerlord and its launcher and press the button again. By hand:

```powershell
Get-ChildItem -Recurse '...\Mount & Blade II Bannerlord\Modules' | Unblock-File
```

**Mod settings is empty, or a mod does nothing on the server, and the launch log says "is a real folder (not a
junction)".** The mod was copied into the dedicated server's `Modules` folder by hand. ModderLords will not replace a
real folder there, so the server loads that copy, and a copy taken from the game has no server files. **Launch
server** offers to move such copies to `<server>\ModderLords moved aside\<time>`; say Yes. Nothing is deleted.

**A player is rejected with "module X is required" or "wrong version".** Community mods must match exactly, both ways.
Send the Share tab list again and have them run **Check my client** on their PC with this tool, or compare versions by hand.

**"DLC is not supported".** The player has War Sails on and the server does not run it. Coop 0.1.7 does not support
War Sails at all, so players must disable it. On Coop 0.1.8 and later either the players disable it, or the host turns on
`modOptions.warSails` in `mod-config.json` and restarts the server.

**The server exits with code 9 or 10.** War Sails. Code 9: the save was made with War Sails on and the server has it
off, or the other way round. Code 10: War Sails is on and this Coop build cannot run it. Both are set by
`modOptions.warSails` in `mod-config.json`. ModderLords before 1.10.0 loaded every module in a Coop 0.1.8
server package, War Sails included, so update an older copy. The file in use is
`Documents\Mount and Blade II Bannerlord\CoopData\mod-config.json` (the Gameplay tab edits it).

**The server exits with code 6, or a "Bannerlord Coop server terms" window opens.** Coop's server won't start until you
accept Coop's EULA and license. ModderLords shows both in full; read each to the end, tick the box if you agree, and
press **Accept and start the server**. Coop remembers it, so this happens once per PC. You can also run
`ServerTUI.exe` (`BannerlordCoopServer.exe` before Coop 0.1.9) once from the server folder and accept there.

**The server exits with code 4.** The Coop module inside the server was modified. Verify the workshop item's files in Steam.

**The server exits with code 2 or hangs at "loading... state=<none>".** The save could not be loaded. Check the Saves
tab shows it; a save from a different Bannerlord version may not load.

**Players crash while joining, or the server crashes a few seconds after loading the map, after someone was in a town.**
The save remembers the menu that was open for the player whose character the campaign was started with, and the game
reopens it on load. Under Coop that menu can be a town's while the party loading it is in no town (a joining player
is on the map; once Coop has parked a disconnected player's party it can be in none), and the game then crashes
reading the town (`NullReferenceException` in
`encounter_menu_ui_castle_on_init`). The compat module drops such a menu and opens on the campaign map instead,
and the server log says `load menu guard: the stored menu 'town_outside' ...` when it does. Players need the compat
module too (Settings sync) for their side of it.

**A mod crashes the server on start (red lines, then exit).** ModderLords names the mod in the status line and the Console when
the game engine's log does. Otherwise look at the last red lines. If the error mentions UI or view
types, the mod runs UI code at startup; set its role to **Client only** (`DependencyOnly`) if players only need it locally, or leave it
off. Mods shipping a `Win64_Shipping_Server` build are the safest.

**"Not launched: UDP port 4200 is already in use" or "an engine ... is already running".** Another server (this tool,
the official `ServerTUI.exe` or `BannerlordCoopServer.exe`, or an older launcher) is still up. Stop it, or change the join port, then launch again.

**Steam re-downloaded the server and my mods vanished.** Click **Re-sync junctions**.

**A mod updated.** The yellow banner tells you. Restart the server and have players update.

**Nothing in the Mods tab, or "game install not found" in the bottom bar.** The game was not found in any Steam
library (a GOG or Xbox install, or a copied folder). Click **Folders…** on the top bar, browse to the Bannerlord folder
(the one containing `bin` and `Modules`), and press OK; the list rescans straight away. Mods kept somewhere other than
the game's `Modules` folder or the Workshop can be added there too, under **Extra mod folders**.

**Help in the app.** Press **Help** on the top bar, or F1, for searchable help on how to do things; F1 opens the
article for the tab you are on. It is Part 1 of [How ModderLords works](docs/HOW-IT-WORKS.md).

**Reporting a problem.** Click **I have a problem…** at the top of the window. ModderLords first reads your last
game's logs and names the mod most likely behind the error, with a **Turn off** button for it. Under **Still stuck?
Send a report** you can describe what happened in your own words (the way to report something odd that is not a
crash; it goes into the ZIP as `description.txt`), it shows what a report would contain (including what
ModderLords hid, refused or left out for you and why, and the Coop server's own versions; the same list shows in the
window as **What ModderLords chose for you**, and a **Why?** link beside the status line or a mod's name explains a
refused launch or a mod left off the server), then creates a redacted support ZIP and opens the GitHub bug-report form with the ZIP selected in Explorer. Drag it into
the form. Nothing is uploaded automatically. GitHub issues and attachments are public, so review the ZIP before
posting it. Saves are never included unless you choose one, are packaged separately, and cannot be captured while
the server is running. **Send to ModderLords** instead uploads the same redacted ZIP, never a save, to the
ModderLords maintainer only; it is not public, is stored with the time it was sent, and is
deleted after 30 days. You get an id (such as `7k2m-q9xd-0hfa-3wvz`, also copied to the clipboard) to quote in a GitHub issue.

---

## Notes

- Bannerlord Coop is source-available software by the Bannerlord Coop Team. This tool launches the official binaries
  and relies only on their public interfaces; it contains none of their code.
- Mods loaded with the **Run** role on a server were mostly written for single player. Many work, some need fixes like
  those CoopModPatch provides. See [docs/ROADMAP.md](docs/ROADMAP.md) for where this is heading.
- Report problems with **I have a problem…**; its bundle includes the relevant launcher, server and crash logs plus
  the exact mod inventory and redacted configuration.

## Settings sync (optional, players install one extra mod)

With **Settings sync** ticked on the Server tab (a new profile has it ticked), the launcher also loads the shared
`ModderLords.Compat` module on the server. It is a normal community mod, so it appears in the Share tab list and **every player needs it enabled** on
their side too.

The launcher installs it on start, so it is simply there before any server asks for it, and again when the player
joins with **Launch client** (or presses **Match server**): it copies
its own bundled build into `...\Mount & Blade II Bannerlord\Modules\ModderLords.Compat` and keeps it up to date. The
folder on its own changes nothing — the module still has to be enabled in the Bannerlord launcher, which the mod-list
sync does whenever the *server's* list carries it, so the joining player never has to tick Settings sync on their own
profile. The host's `recipes.json` is deliberately never copied to a client: clients are sent the authoritative
recipe by the server they actually join. If the game lives somewhere non-elevated
writes are refused (usually Program Files), the launcher says so — run it as administrator once.

Installing by hand still works: copy the folder `compat\ModderLords.Compat` from the launcher folder into the game's
`Modules` folder and enable it in the Bannerlord launcher, anywhere after the frameworks. If you extracted the release
zip with Explorer, Windows marks every file in it as coming from the internet and the game refuses to load the DLLs
("blocked"). Right-click the **zip** before extracting → Properties → **Unblock**, or clear it afterwards with:

```powershell
Get-ChildItem -Recurse '...\Mount & Blade II Bannerlord\Modules\ModderLords.Compat' | Unblock-File
```

The launcher-installed copy is unblocked for you, including a hand-installed copy it finds already in place.

What it does: when a player joins, the server sends the values of every MCM settings page it has (toggles, numbers,
text, enum choices) and the client applies them in memory for the session, so mod settings match the host instead of
each player's local file. When the host changes a setting during the session, the new values are broadcast. Nothing is
written to the players' own settings files. Mods without MCM settings are unaffected. The console shows
`[ModderLords.Compat] settings sync: '<settings id>' from server: N changed` on the client.

Both bundled modules only ever load code from the launcher folder; nothing of Coop's is included.

## Server-only logic (Layer 1, needs Settings sync on)

**Experimental, off by default.** Turn it on under **Server tab → Advanced → Experimental compatibility**; until then the
column is hidden and ticks are ignored at launch. It works for some behaviour-plus-settings mods only.

On the Mods tab, set the Role to **Server only** (or tick **Server-only logic**, which is the same thing) for a mod whose gameplay should be decided by the host: garrison managers,
economy tweaks, battle effects. The launcher scans the mod's DLL for its campaign behaviours and mission behaviours and
writes a recipe into the shared `ModderLords.Compat` module. On the server everything runs as before. Joining players
receive the recipe before their campaign loads and their copy of the mod stops registering those behaviours, so only
the host's copy acts and the results reach players through Coop's normal sync. The **Behaviours** column shows what a
mod has to gate. Players need `ModderLords.Compat` installed for this (see the section above).

Operation analysis is a tool for writing operation contracts: **Analyze operations…** on the Mods tab (shown with
**Experimental compatibility** on) and the CLI's `analyze`. A launch runs it by itself when a validated contract applies,
so hosts never need to. It reports authority, player interaction,
provider coverage, replication gaps, and separate offline/runtime verification. Recognition of an installed provider
is not proof that its patches installed. TAOM Make Camp remains suppressed by its existing provider.

Experimental compatibility enables explicit legacy whole-behavior gates and opt-in tracing only. Generated handler
gates, player-check rewrites, relays, and static-state synchronization are diagnostic proposals, never automatic
runtime transformations. Whole-behavior gates may hide UI registered by that behavior; choose them deliberately.

New automatic support requires a shipped compiled contract matching the selected binaries and passing offline and
native validation. The Europe1100 resource-adder adapter remains inactive pending native acceptance; this release
does not claim Europe1100-wide support. Existing TAOM.CoopCompat and CoopModPatch adapters remain in control of
features they already provide. See [operation compatibility](docs/OPERATION-COMPATIBILITY.md).

## Checking that server-only logic worked

After a session, open the two logs in `Documents\Mount and Blade II Bannerlord\Configs\ModLogs`:

- `ModderLords.Compat-server.log` should show `verification (server): ...=N` with counts above zero for the gated
  behaviours once players have been on and time has advanced.
- `ModderLords.Compat-client.log` should show `verification (client): gated behaviours ran 0 times` plus
  `RegisterEvents skipped on client: ...` lines. Zero on the client is the proof: those behaviours ran only on the host.

(An empty server shows 0 because the campaign clock is paused until a player joins.)

## Mod settings (host-side, live or offline)

With **Settings sync** on, the **Mod settings** tab shows the settings of every mod on the server and lets you change
them without a restart. It covers three kinds of mod:

- **MCM mods** (Mod Configuration Menu): every settings object MCM knows about, with groups, hints and ranges.
- **Mods with their own settings** (no MCM): the shared module looks, by reflection, for plain settings classes in
  each community mod, e.g. a `Config`/`Settings`/`Options` class reached through a static `Instance`, or through a
  manager's `Instance.Config`. Their public booleans, numbers, text and enum values are listed under one "General"
  group; the tooltip names the class and member. ImprovedGarrisons' configuration (53 values) is found this way.
  Per-town or per-save data stored inside the save is not a setting and is not shown.
- **Mods that list their own settings** through a `HostSettings` class (Retinues 2.0): every setting, in the mod's
  own sections and with its own descriptions. The mod saves the change itself (Retinues to its `settings.ini`) and
  sends it to its players itself, so Settings sync never sends these to players. The Settings column shows
  `own settings (listed by the mod)`.

ModderLords adds one object of its own when Fourberie is active: **Fourberie Coop Settings**, with **Players May Act
Against Each Other** (off by default). While it is off, the server refuses what one player does to another through
Fourberie.

The **Settings** column on the Mods tab tells you in advance what the scan expects: `MCM`, `own settings (N values)`,
both, or `none found` (hover for the class names). If a mod's settings class is missed or a data class is picked up by
mistake, add its full type name to `SettingsTypes` or `IgnoreSettingsTypes` in your compat record
(`%LOCALAPPDATA%\ModderLords\compat-db.local.json`); the hint travels to the module through `recipes.json`.

**Live** (server running):

1. Launch the server. The tab reads "Waiting for the server's settings…" until the shared module has loaded (about a
   minute), then "Live, N settings object(s), updated hh:mm:ss". Settings classes a mod creates lazily appear when
   the mod creates them, usually once the campaign is up.
2. Pick a settings object on the left, change values on the right (bold = changed, red text = out of range), press
   **Apply**.
3. The server applies the values on its next tick (up to 3 s), saves them through MCM or the mod's own save method
   when one can be found, and the existing settings sync pushes them to connected players on the following tick.
   The result line under the editor and a `[ModderLords.Compat] live apply …` line in the Console say what changed;
   the same appears in `Documents\Mount and Blade II Bannerlord\Configs\ModLogs\ModderLords.Compat-server.log`.

**Offline** (server stopped): the tab stays enabled with the last values the server reported. Edits you Apply become
**host overrides** for the profile, staged at the next launch and applied once the mod has created its settings
(Console: `N override(s) applied at start`). Every live Apply is stored as an override too, so a value survives a
restart even for a mod that has no way to save it (result line `not persisted (overrides re-applied at launch)`).
Values with an override carry an "override" tag; **Clear overrides** forgets them for the selected object. Overrides
are re-applied when a campaign is loaded mid-session, in case the mod restores its own values then.

**Revert** drops unsent edits; **Reload** re-reads what the server last reported (or the cached copy). A fresh
description arrives whenever a value changes on the server, so an edit made elsewhere shows up here too (your own
unsent edits are kept).

What is not editable here: dropdowns, colours, buttons and other custom types are listed greyed with their type name
(the sync module only carries booleans, numbers, text and enums); a mod's `Version` string is shown but locked. A
setting the mod marks *restart required* is applied and saved, but the mod may not act on it until the next start.
Files: `%LOCALAPPDATA%\ModderLords\live\<profile>\` (recreated at each launch), `profiles\<profile>.settings.json`
(overrides) and `cache\<profile>.settings-cache.json` (last description).

## Compatibility database

The **Compat** column on the Mods tab comes from a small curated database, not from the code scan. It records which mods
are known to run under Coop, which need the Server-only logic recipe, and which are broken, together with the settings
the launcher should default to for that mod: its role, whether Server-only logic is on, and which behaviours stay on
players' clients. When a mod first appears in a profile it takes those defaults; mods already in the profile are never
changed.

- **Bundled**: `compat-db.json` next to the launcher, updated with each release. Holds the frameworks (Harmony,
  ButterLib, UIExtenderEx, MCM) and the mods the maintainer has tested in co-op.
- **Downloaded**: records added on GitHub after your release reach you without waiting for the next one. On startup
  the launcher quietly fetches the current `compat-db.json` from the project's repository and, if it checks out, uses it
  in place of the bundled file from the next **Rescan mods** or restart. Messages says so (`compat db: using the
  database downloaded …`) whenever a downloaded copy is in use. Offline, or handed a file that is damaged, cut short or
  older than the bundled one, the launcher keeps what it had. The request sends nothing about you or your mods. To turn
  it off, set the environment variable `MODDERLORDS_COMPAT_REMOTE=0`, or `"DownloadCompatDb": false` in
  `ui-state.json`; deleting `compat-db.remote.json` goes back to the bundled file until the next download.
- **Yours**: `%LOCALAPPDATA%\ModderLords\compat-db.local.json`. Select a mod and press **Record…** after testing it:
  pick the verdict, tick *Tested with this version* (records the mod and Coop versions), add notes, and press *Use
  current row as defaults* to store the Role / Server-only logic / behaviours you settled on. Only what you change is
  stored. Where the bundled database also has the mod, your record is laid over the bundled one field by field: what you
  set wins, everything else still comes from the bundled record, so a later release can improve it without your record
  hiding the improvement. Your verdict brings its own tested versions and notes with it, since those describe your test;
  per-setting defaults merge value by value; a list you fill in replaces the bundled list. One consequence: leaving a
  field empty means "no opinion", so you cannot blank a bundled value, only replace it with another. *Remove local
  record* brings the bundled record back whole.
- **Sharing**: **Export…** writes the selected mod's record (or, with nothing selected, all your local records) to a
  `.json` file. It writes your record as stored, without the bundled values that show through it; a mod you have no
  record for exports the bundled one. **Import…** merges such a file into your local database; when both sides have a
  record for the same mod the newer one wins and the kept ones are listed under Messages.
- **Submitting**: **Submit…** offers the selected mod's settings to the maintainer for the bundled database, as a
  compatibility record. What is sent is the mod's record with its settings on the Mods tab written into it: the Role,
  the Server-only logic tick, and both folder lists from *Folders: server and client…*.
  - You do not have to write a record first. Host a server with the mod and have a player reach the campaign map (the
    Smoke test tab does both by itself). ModderLords notes that the set-up worked, and Submit… then sends it as
    **Works** for that mod version and Coop version, with the date it was seen working.
  - That note covers exactly the version and settings that were hosted. Change the mod's role or folders, or update
    the mod or Coop, and you host once more before Submit… offers it again.
  - A record you wrote with Record… can be submitted without hosting; the form then does not claim it was tried.
  - One hosted session covers every mod in it. When other mods also have something to send, Submit… names them and
    asks: **Yes** puts them all in the same issue, **No** sends the selected mod alone. Either way you are shown what
    goes in before it is sent.
  - A record the GitHub form would refuse is stopped here, and the status line says why.
  - It sends the record to ModderLords' intake, which posts it as a public GitHub issue; you need no GitHub account.
    Nothing else about your PC, your profile or your other mods goes with it, and nothing about who joined. If sending
    fails, a prefilled GitHub issue form opens instead, and nothing is posted until you press Submit there; a record
    too large for a link is copied to the clipboard, to paste into the form.

The badge is a claim about what someone tested, so `· untested version` appears whenever your copy's version is not in
the record; the mod may still work.

### Folders for the server, the game, or both

Some mods ship folders only a player's game uses (`RuntimeDataCache`, for example), and some ship folders only the
dedicated server needs. Right-click the mod on the Mods tab → **Folders: server and client…** to see every folder
directly inside the mod and choose who gets each one:

- **Server + Client**: the dedicated server and the game both get the folder. This is what every folder is until you
  change it.
- **Server only**: the game is started without the folder.
- **Client only**: the dedicated server is started without the folder. Use this if you suspect a client-only folder
  of upsetting the server.

The mod's own files are never changed. The server, or the game, is given the mod through a private folder of links
that leaves the chosen folders out. The launch log says what was left out, from which copy of the mod, and which
names matched nothing.

A **data-only** mod with no compat record starts with its render-only folders as **Client only**: `EmAssetPackages`,
`GUI`, `Music`, `SceneEditData`, `TileSets`, `Videos`, `Shaders`, `AssetSources` and `RuntimeDataCache`, the folders
TaleWorlds' own dedicated server copy of the game goes without. `ModuleData`, `SceneObj`, `DsAssetPackages`, `Prefabs`,
`Sounds` and everything else stay **Server + Client**. The launch log marks this list `(automatic: …)`. Choose
**Server + Client** for a folder to give it back. For every other mod nothing is left out unless you ask.

Things to know:

- The choices are saved in the profile and travel with a shared mod list, because whoever receives it may host or
  may play. A launcher from before this feature still reads such a list; it ignores the choices.
- **Server only** applies to games started from ModderLords: on this PC, and by anyone else using the profile. A game
  started from Steam or the Bannerlord launcher still sees every folder.
- `bin` is always **Server + Client**: it is the mod's code. `AssetPackages` is always **Client only**: the dedicated
  server is never shown it.
- A folder the profile remembers but this copy of the mod does not have is still listed, marked as not present, so
  you can see it and set it back to **Server + Client** to forget it.

A compat record can carry both lists: **Client only** as `ServerExcludedFolders` and **Server only** as
`ClientExcludedFolders`. Submit… fills them in from your choices here. A record's list applies to every profile that
has not made its own choice for that mod. Once you change a folder's choice the profile's own list replaces the
record's, and choosing **Server + Client** for everything means "leave nothing out" even when the record names
folders.

---

## Credits

- **Coodsz** and the Coodsz Ryvius Coop Compat project. The two projects share the compat record format, keep
  settings sync from running twice, and follow the same rules for standalone Coop compat modules (`coop-compat/`).
  Thank you for the work and the review.

---

## Licence

ModderLords is released under the [PolyForm Noncommercial License 1.0.0](LICENSE).

In plain terms:

- **Use it all you like** for anything noncommercial — play, host servers, stream, mod your own game with it.
- **Share it and publish changed versions**, noncommercially, as long as the licence and copyright notice
  travel with them.
- **Do not use it commercially.**

Up to v0.8.x this project used the stricter PolyForm Strict licence, which allowed neither sharing nor
modification. That was the wrong fit for a community mod loader, so from v0.9.0 both are allowed. If you fix
something, a pull request helps everyone more than a private fork does. For commercial use, open an issue and ask.

This is a source-available licence, not an open-source one, and that is deliberate.

The licence covers this repository's code only. It grants no rights over Mount & Blade II: Bannerlord, over
the Bannerlord Coop mod, or over the third-party components inside the release archive — see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). No game or Coop code is copied, patched, or redistributed
by this project; the launcher runs what is already installed on your machine.
