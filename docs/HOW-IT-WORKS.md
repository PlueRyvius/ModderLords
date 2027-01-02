# How ModderLords works

This is the overview: what every part of ModderLords does, and how it does it. It has two parts.

- **[Part 1: Using it](#part-1-using-it)** is for players and hosts: every tab and feature in plain words.
- **[Part 2: How it works underneath](#part-2-how-it-works-underneath)** is for modders and contributors: the pieces
  inside, and why they are built the way they are.

The [README](../README.md) has the full reference for each tab and setting. This page links to it rather than repeat it.

Part 1 is also the app's own help: **Help** on the top bar (or F1) shows it, searchable, one heading per article. Keep
each heading's section readable on its own. The `<!-- help-keywords: … -->` comments under some headings are extra
search words for the app (GitHub does not show them), and `<!-- help-tab: … -->` names the tab an article is about, so
F1 on that tab opens it and the article offers to go there.

---

# Part 1: Using it

## The big picture
<!-- help-keywords: overview, what is, start, introduction, about, video, tutorial, walkthrough, youtube, watch, setup, getting started -->

ModderLords does two jobs:

1. **A mod loader.** Pick mods, set their order, and start Bannerlord with exactly those. If your TaleWorlds
   launcher's list has to change for that, ModderLords shows each change first and backs the old list up.
2. **A Bannerlord Coop host.** Run the official Coop dedicated server, from the Steam Workshop, with your mods on it.
   ModderLords also makes those mods behave in co-op.

The second job is the hard one. In Coop **the server runs the campaign**. Players' games show what the server tells
them and ask the server when they want to change something. Most mods were written for single player and change the
world directly, so in co-op they either do nothing, or do it only on one player's PC and leave everyone out of step.
Most of ModderLords exists to fix that.

**Prefer to watch?** The [setup video](https://www.youtube.com/watch?v=dyRXLNTYopo) (6 minutes) shows the whole setup: the download, playing with mods,
then hosting a Coop server and joining it.

## How do I…
<!-- help-keywords: how to, faq, questions, tasks -->

Short answers to common questions. Each links to the section with the details.

### Add mods I downloaded?
<!-- help-keywords: install, add, import, zip, 7z, rar, archive, nexus, download, unzip, new mod -->

Drag the zip, 7z or rar (or the mod's folder) onto the ModderLords window, or press **Add files…** on the top bar.
A preview lists every mod found and how it compares with what you have; nothing is installed until you confirm.
Workshop mods need nothing: subscribe on Steam and press **Rescan mods**. [More](#dropping-files)

### Start the game with a set of mods?
<!-- help-keywords: play, start game, launch game, load order, enable, tick, single player -->

On the **Mods** tab tick the mods, drag them into order, and press **Launch client** on the top bar. It shows any
change your TaleWorlds launcher's list needs before it makes one. [More](#playing-with-mods)

### Keep different mod sets?
<!-- help-keywords: profile, profiles, mod set, switch, ctrl+p, export profile, import profile -->

Each set is a profile. The profile button on the top bar switches between them; **Manage profiles…** (Ctrl+P) makes,
copies, pins and groups them. To move one to another PC, use **Export…** and **Import…** on the **Share** tab. [More](#playing-with-mods)

### Send my mod list to a friend?
<!-- help-keywords: share, share code, code, ML-, friend, send list, export list, import list, same mods -->

On the **Share** tab press **Get share code** and send the code (such as `ML-7KQ2XD`), or **Export** a file. Your
friend opens the code with **Open a code**, or drops the file on their window, and sees which mods they lack and where
to get them. [More](#share-codes)

### Host a Coop server?
<!-- help-keywords: host, server, coop, multiplayer, co-op, dedicated server, friends, launch server, firewall, .net host, allow access -->

Tick the server's mods, pick a world on **Saves**, and press **Launch server**. The first time, Windows may ask to let
**.NET Host** through the firewall: that is the Coop server, so allow it. Then send players your list from **Share**.
[More](#hosting)

### Host on a Linux server or VPS?
<!-- help-keywords: linux, vps, remote, ssh, headless, ubuntu, debian, rent a server, 24/7, always on, another machine, are you cool, cool -->

First tick **Are you Cool?** at the bottom of the **Thank you** tab; until then the Host tab doesn't show it. Then, on
the **Host** tab, press **Add Linux server…** and give its address, user and password, check that it is picked under
**Run this profile's server on**, and press **Launch server**. ModderLords sets the machine up and sends Coop and your mods. The
server keeps running when you close ModderLords, and players join it by address. [More](#hosting-on-a-linux-machine)

### Am I connected to my server, and how do I get back to it?
<!-- help-keywords: connect, connected, disconnect, reconnect, manage server, not connected, switch profile, leave server, lost the connection -->

In Host mode the line under the top buttons says which server you are connected to, whether it is up and how many are
playing. A server belongs to the profile it was launched from. On the **Host** tab, **Your servers** lists them: **Manage**
opens a server's profile and connects to it.
**Disconnect** leaves a server on a Linux machine running, and **Connect** goes back to it. [More](#hosting-on-a-linux-machine)

### Start a new world with my mods and War Sails?
<!-- help-keywords: new world, new save, new campaign, create new world, dlc, war sails, navaldlc, difficulty, vanilla world, no mods in save, generate, create world, load save, existing save -->

Press **Create new world**, beside **Launch server**. A **New world** box asks how to make it. Tick **Make the world
with your mods**, and **Make the world with War Sails** if you want it. **Launch server** keeps hosting the save
picked on **Saves**. [More](#a-new-world)

### Play on the server I host, on the same PC?
<!-- help-keywords: join, launch client, own server, same pc, connect, direct, join co-op sandbox, password -->

Press **Launch client** while the server runs. It matches your game's mod list to the server's first, and shows every
change before it makes one. The game opens at its main menu: choose **Join Co-op Sandbox**, then **Direct**, type the
server's password and join. [More](#hosting)

### Join one of ModderLords' own servers?
<!-- help-keywords: live server, live servers, lab rat, test server, official server, public server, join -->

Open the **Live Servers** tab, press **Get ready to join** on a server's card, then **Join**. The tab is there
while a server is running. [More](#the-live-servers-tab)

### Get Bannerlord Coop?
<!-- help-keywords: install coop, download coop, coop missing, nightly, server package, only the module, server only -->

When ModderLords finds no Coop it offers **Download Coop**. Tick what you want and say Yes: the Coop game module
(every player needs it) and the dedicated server (only hosts need it).
**Updates** on the top bar checks for a newer Coop too. [More](#getting-coop)

### Find out why the game or server crashed?
<!-- help-keywords: crash, crashed, logs, error, rgl, watchdog, why, diagnose, exception, freeze -->

Drop the game's crash folder or log file on the window. ModderLords says what crashed, which mods' code was involved,
and how often those mods crashed for others this week. Nothing is sent. [More](#dropping-files)

### Ask for help with a problem?
<!-- help-keywords: report, bug, support, issue, github, help, contact, crash, broken, black screen, which mod, describe, something weird -->

Press **I have a problem…** on the top bar. It first reads your last game's logs and names the mod most likely behind
the error, with a button to turn it off. Still stuck, or it wasn't a crash? Describe what happened, and it packs your
words and the logs that matter into a redacted zip and opens the GitHub bug form, or sends the zip straight to
ModderLords if you choose. [More](#i-have-a-problem)

### Change a mod's settings for everyone on my server?
<!-- help-keywords: mcm, mod settings, settings sync, config, options, same settings, retinues settings, settings.ini -->

Change the settings on **Mod settings**, live or before the next launch. This needs **Settings sync** on the **Server**
tab, which is on in a new profile; an older profile may have it off. Players get the server's settings when they join.
Retinues 2.0's settings are there too, in its own sections; Retinues saves them to the server's `Documents\Retinues\settings.ini` and sends them to players itself.
[More](#settings-sync)

### Stop players acting against each other in Fourberie, or allow it?
<!-- help-keywords: fourberie, pvp, player vs player, players against each other, murder, kidnap, blackmail, robbery, sabotage, prison break, alley, workshop, bandit followers, contract, scheme -->
<!-- help-tab: Mod settings -->

It is off unless you turn it on. On **Mod settings**, pick **Fourberie Coop Settings** and change **Players May Act
Against Each Other**, live or before the next launch.

- **Off**: the server refuses a player's Fourberie schemes, robberies, sabotage and prison breaks against another player
  or what their clan owns, and keeps their alleys, workshops and bandit followers theirs. No contract names another
  player's clan. The player who tried gets one line saying why. Money and agents already spent on a refused scheme are
  not given back.
- **On**: ModderLords does not step in.

Bribing another player and finding out where they are stay possible either way. The setting covers Fourberie only, not
wars, battles or the game's own prison break.

### Host a world I started in single player?
<!-- help-keywords: import save, import world, campaign, single player save, seed, modded world, existing save -->

Start a campaign in Bannerlord with the profile's mods and save it. Then on
**Saves** open **Import a world from the game**, pick the save and press **Import selected**. To keep playing your
character, tick **A player keeps this save's character** first. [More](#keeping-your-single-player-character)

### Go back to an older save?
<!-- help-keywords: backup, restore, rollback, older save, lost progress, revert -->

On **Saves**, open the hosted save's backups and pick an older one. The next launch loads it. [More](#save-backups)

### Change or move a player's character?
<!-- help-keywords: edit character, skills, gold, appearance, face, revive, marry, transfer, mlchar, kick, ban -->

With the server running, select the player on **Characters** and press **Edit…**, or **Export…** to move them to
another world. [More](#the-characters-tab)

### Get a mod made to work in Coop?
<!-- help-keywords: commission, commissions, commissions board, request, request a mod, request a coop patch, donate, donation, fund, patch, coop patch, want a mod in coop, mod doesn't work in coop, make it work, suggest -->

Press **Want a mod in Coop? Request it here** on the bottom bar. It opens the commissions board in your browser:
request a mod there, or donate toward one already on it. Donations pay for the AI compute a Coop patch takes, and every
patch is released free for everyone. For one mod, right-click it on **Mods** and choose **Request a Coop patch for this
mod…**. On **Supported mods**, a mod on the board has **Donate toward full Coop support**. On **Thank you**,
each suggested mod has **Donate toward it**.
[More](#the-commissions-board)

### Change the language?
<!-- help-keywords: chinese, 中文, english, translate, language -->

Use the globe list at the bottom right. It takes effect when ModderLords restarts. [More](#languages)

## The tabs
<!-- help-keywords: tabs, overview, where is -->

| Tab | What it is for |
|---|---|
| **Mods** | Every mod on this PC. Tick, order, pick a role (where a mod's code runs), see a compatibility verdict. Drop mod archives on the window to add them. [More](../README.md#mods) |
| **Saves** | Pick the world to host (**Create new world** makes a new one), or import a world you started in the game. Shows how a save differs from your mods, and keeps automatic backups. [More](../README.md#saves-host-mode) |
| **Server** | Server name, port, password, Steam visibility, autosave, world generation, the [compat files' version](#which-version-of-the-compat-files), crash-report sending, and the switches for the two ModderLords modules (Experimental compatibility is under Advanced). [More](../README.md#server-host-mode) |
| **Host** | Running the server day to day: campaign time, scheduled restarts, updating a running server, gameplay rules and mod presets. [Below](#the-host-tab) |
| **Gameplay** | Coop's own `mod-config.json`: difficulty, fast forward, cheats, and so on. [More](../README.md#gameplay-host-mode) |
| **Mod settings** | Every mod's settings on the server, changed live or ahead of the next launch. [More](../README.md#mod-settings-host-side-live-or-offline) |
| **Console** | The server's output, sorted and filterable, plus a box for server commands. [More](../README.md#console-host-mode) |
| **Characters** | Players, companions and fiefs on the running server: edit, export, import, kick, ban, give fiefs. [Below](#the-characters-tab) |
| **Smoke test** | Checks on its own that this PC can join the server and stay on it. [More](../README.md#smoke-test-host-mode) |
| **Tests** | Runs scripted checks inside a real game, single player or Coop, and says pass or fail per check. Pick the test modules you need. [More](../README.md#tests) |
| **Live Servers** | ModderLords' own test servers, and getting this PC ready to join one. Shown while there is one. [Below](#the-live-servers-tab) |
| **Share** | The exact mod list to send players (as a file, or as a short share code such as `ML-7KQ2XD`), and a check that a PC matches the server. [More](../README.md#share) |
| **Performance** | Tick rate, frame times, CPU, memory and network, compared with this session's own normal range. [More](../README.md#performance) |
| **Supported mods** | Which popular mods work in co-op, and how ModderLords supports each. [Below](#the-supported-mods-tab) |
| **Thank you** | The donors who support ModderLords, the work that went into it (and what building it with Claude Code took), and a place to suggest the next mod to make work with Coop and vote on others' suggestions, with **Donate toward it** on each one and a link to the [commissions board](#the-commissions-board). **Are you Cool?** at the bottom shows the Host tab's Linux server choice. |

## The top bar, bottom bar and banners
<!-- help-keywords: buttons, toolbar, top bar, status, theme, dark, light, folders, game not found, unblock, blocked, banner, why, why?, refused, left out, missing option -->

- **Profile** button: switch profiles, or **Manage profiles…** (Ctrl+P).
- **Save**, **Rescan mods**, **Add files…** and **Mods folder**: keep the profile, pick up new mods, add mods from
  files, open the folder ModderLords keeps added mods in.
- **Folders…**: where this profile finds the game, the Coop server and extra mod folders. Only needed when they are
  not found on their own (a GOG, Xbox or copied install). **Set game folder…** on the bottom bar opens it when the game
  was not found.
- **Re-sync junctions**: links the server's mods again, after a Workshop update or a Steam re-download of the server.
- **Help** (F1), **I have a problem…**, **Updates**, and **Dark** / **Light** for the theme.
- **Launch client**, **Create new world**, **Launch server** and **Stop**: start your game, make a new world and host
  it, host the save picked on **Saves**, stop the server. While a world is being created, a progress bar on the top
  bar follows it.
- The bottom bar has the status line, the server and game folders in use, the gold **Want a mod in Coop? Request it
  here** button (the [commissions board](#the-commissions-board)), the language list, and a **Buy me a coffee** link.
- **Why?** appears beside the status line when ModderLords refused or changed something on the last launch or join: a
  launch that didn't start, a check that failed before starting, a save whose War Sails didn't match, Coop's terms not
  accepted, a player refused because their mods differ, or your game loading a different Coop than the profile names.
  Hover over it for the reason, or click it. It goes away once that thing works again.

Banners above the tabs say when something needs you: Windows blocking a downloaded mod's files (**Unblock them**,
then restart the game), a new ModderLords release (**Update now**, **What's new**, **Later**, **Skip this version**),
a mod that updated while the server ran, the Coop you load being built for another game version than yours (see
[Coop version](#coop-version)), or a crash whose logs you can send (**Send the logs** or **No**).

## Playing with mods
<!-- help-keywords: load order, play, profiles, verified, duplicate, two versions -->

Tick mods on the **Mods** tab, drag them into order, and press **Launch client** on the top bar. The right-hand panel
shows the order the game will actually use after dependencies are sorted out. Frameworks such as Harmony and MCM are
placed ahead of the game's own modules, as the TaleWorlds launcher does. When an order would crash the game, **Fix
load order** puts it right. **Save** keeps the profile; **Rescan mods** picks up mods added outside ModderLords.

After a launch, a **Why?** beside a mod's name means it wasn't loaded as ticked: it was left off the server or wasn't
found on this PC. Hover over it or click it to see why. A mod that loads normally shows nothing.

**Launch client** starts the profile's mods with Coop, so the same game can join the server. Before it starts, it
brings your TaleWorlds launcher's list in line with them: it shows every mod it turns on, off or moves, writes
nothing until you accept, and backs the old list up to `%LOCALAPPDATA%\ModderLords\launcher-backups`. **Don't ask
again for this profile** applies the changes silently from then on.

If one of the modules the game itself needs (Native, SandBoxCore or Sandbox) isn't in the game's `Modules` folder,
your game isn't started, because it would only crash. ModderLords names what is missing and the folder it looked in.
Check the game folder under **Folders…**. If it is right, the game's files are damaged: verify them in Steam, or repair
or reinstall a GOG, Xbox or copied install. These modules stay on the **Mods** tab as missing and can't be removed; they
are used again once they are back.

If a mod is installed twice at different versions (a local copy and the Workshop one), both are listed and you pick
which loads. **Profiles** keep named mod sets. The profile button on the top bar switches between pinned and recent
ones; its **Manage profiles…** (Ctrl+P) opens the Profiles window, with groups, pins, search (by name or by a mod in
it) and a status per profile (ready, mods missing, or mods changed since its last launch). Right-click a profile to
rename, duplicate, pin, move or delete it; a deleted one waits in **Recently deleted**, where **Restore** brings it
back. To move a mod set to another PC, use **Export…** and **Import…** on the **Share** tab.

**Verified by ModderLords**, in the Profiles window, lists mod sets the maintainer has checked work together, each
with its badge (gold: the maintainer; silver: Coodsz; green: players' reports). Use one directly; **Get missing mods…** subscribes to the ones you
lack on the Workshop, and downloads the maintainer's own mods from their GitHub release when the Workshop does not
have that version yet. Changing a verified profile's mods saves a copy of your own; the verified one never changes
under its badge. [Below](#verified-profiles)

### Dropping files
<!-- help-keywords: drop, drag, add files, install, zip, 7z, rar, archive, mods folder, logs, crash, save, character, mod list -->

Drag a zip, 7z or rar of mods (or a mod folder) onto the window, or use **Add files…** on the
top bar. Dropped on a profile in the Profiles window, the mods go into that profile. Nothing happens until a preview lists each mod with its version and whether it is new, newer, the same,
older or a different build of what you have, plus any required mods you lack. Mods are kept in the `Mods` folder
beside ModderLords.exe (or `%LOCALAPPDATA%\ModderLords\mods` when that folder is read-only or inside OneDrive), one
folder per version (**Mods folder** on the top bar opens it), and the chosen profile (the open one unless you pick
another) points at that copy. Some mods put out several builds with one version number. Those that ModderLords downloaded
from GitHub each have their own row on the **Mods** tab, named after the release: tick the one to use, or go back to. The game's Modules folder and Workshop folders are never written. Deleting the
ModderLords folder removes the store with it.

Other files dropped the same way: a Coop client or server package (see Getting Coop below), a shared mod list (opens
the import), a character file (onto the player selected on **Characters**, while the server runs), and a `.sav` (into the server's saves under the name you give), and game, watchdog or Coop logs (a log file, a crash
folder, or a zip of one). For logs, ModderLords says what crashed, the errors and their first lines of code, which
mods' code is in them, which mods were loaded and at what version, and the week's public crash counts for those mods.
The logs are read on this PC only and nothing is sent; **Copy** puts the summary on the clipboard to share it. Each has a tick box in the preview and nothing happens
to it unticked.

## Hosting
<!-- help-keywords: host, server, coop, multiplayer, launch server, launch client, players, join, map mod, distance cache, firewall, .net host, join port, 4200, port forward, direct ip -->

1. Tick the server's mods on **Mods** and save.
2. Pick a world on **Saves**, or use **Create new world** instead of **Launch server** in step 4 for a new one.
3. Set a password on **Server** if you want one. Leave **Join port** at 4200 unless something else on the PC uses it.
   With another port, forward that one, and players who join by address add it: `203.0.113.7:4277`.
   A port outside 1 to 65535 stops the launch with a message. Coop can only use another port when **Steam visibility**
   is Public or **Steam discoverability** is off; otherwise the server stays on 4200, and the Server tab and the Console
   say so.
4. Press **Launch server**. The status line reads *SERVING, waiting for clients* when it is ready. When the launch
   has to create its world first (TAOM, or **Generate a new world with the active mods** on Server), a progress bar on the top bar
   follows it. The first time a server starts, Windows may ask whether to let **.NET Host** through the firewall.
   That is the Coop server: allow it, or players cannot reach it.
5. Send players the list from **Share**.
6. To play on the same PC, use **Launch client**. It also brings your game's mod list in line with the server's, and
   shows you every change before it makes one. It doesn't join by itself: the game opens at its main menu, where you
   choose **Join Co-op Sandbox**, then **Direct**, type the server's password and join.

ModderLords never copies or edits your mods. It links them into the server, so Workshop updates arrive by
themselves. The banner tells you when a mod updated, because the server needs a restart and players need the update too.

A mod that replaces the campaign map (TAOM_Map, Europe1100) needs nothing set: the launch uses the map's own settlement
distance cache by itself and says so in the log. [More](../README.md#hosting-a-map-replacing-mod)

### A new world
<!-- help-keywords: new world, new save, new campaign, dlc, war sails, navaldlc, don't own war sails, exit code 9, difficulty, preset, vanilla world, no mods in save, mods missing, generate, create world, create new world, load save, default_new_game, settings sync, server guards, password, server name, steam, mod settings, mcm, dependency-only, mod list, which mods, mods in the world -->

A world remembers some things from the day it is made: whether your mods were loaded when the campaign was made, and
whether War Sails was on. Neither can be changed later. **Create new world** (beside **Launch server**) shows a **New
world** box with these first, then makes the world and hosts it. **Launch server** hosts the save picked on **Saves**;
it shows the same box only when there is nothing to load yet (no save name, or a name with no save on disk).

- **Save name**: the new world's name. It offers `world_` and the date (`taom_` for TAOM), or the profile's save name when that
  names no save yet. A name that is already a save is refused: pick that save on **Saves** and press **Launch server**.
- **Make the world with your mods (recommended)**: the Server tab's **Generate a new world with the active mods**.
  Off, the world is a copy of Coop's vanilla world and has none of your mods in it. On, the engine runs once with your
  mods loaded and makes the world from them, which takes a few extra minutes. TAOM worlds are always made this way;
  with no mods enabled there is nothing to choose. When the world is made this way the box also says:
  - which mods are **Client only** on the Mods tab (apart from libraries such as Harmony and ButterLib). Their code
    doesn't run while the world is made, so anything they set up when a campaign starts is missing from it for good.
  - that some mods read their settings only when a campaign starts, with **Review mod settings** (when Settings sync
    is on), which closes the box, launches nothing and opens the Mod settings tab.
- **Make the world with War Sails**: `modOptions.warSails` in `mod-config.json` (off by default). Shown only when the
  installed Coop server can run War Sails: Coop's build for Bannerlord v1.5.7 or later. Owning War Sails is not
  enough; with an older server the box says so and points at **Updates** and **Folders…**. A world copied from Coop's vanilla world gets War Sails from Coop's War
  Sails template (`default_new_game_warsails.sav`); a server with no such template needs **Make the world with your
  mods** for it, and the box says so. Coop's server ships War Sails whether or not you own it, so when your own game
  has no War Sails (no `Modules\NavalDLC` in the game folder) the box starts with it unticked and says you couldn't
  join such a world: every player needs the DLC.
- **Difficulty**: the Gameplay tab's presets (Freebooter, Warrior, Bannerlord). Coop applies difficulty at every
  server start, so this one can be changed later. **Review Gameplay settings** closes the box, launches nothing and
  opens the Gameplay tab.
- **Server**: the Server tab settings a new host should decide on before the first launch: **Server name**,
  **Password**, **Advertise on Steam** and who sees it (everyone, your Steam friends, or nobody), **Settings sync** (players install ModderLords.Compat too),
  and **Server guards**. These can be changed later on the Server tab. When the
  profile has TAOM, Living Economy, Fourberie or Client optional mods, Create stays disabled until Settings sync is
  ticked, because the launch would stop without it.

Beside the settings, **In this world** lists the mods the world is made with, by name and in load order, so you can
check them before pressing Create. Client optional mods are left out, because the server doesn't load them, and
Client only mods (other than libraries) are greyed. With **Make the world with your mods** off the list is empty: the world is Coop's
vanilla world. A long list scrolls on its own.

**Create and launch** saves the choices to the profile and `mod-config.json`, the same as changing them on the Server
and Gameplay tabs, and launches. The new world becomes the profile's save, so the next **Launch server** hosts it. **Cancel** launches
nothing and changes nothing: the profile keeps the save it had.

### Keeping your single-player character
<!-- help-tab: Saves -->
<!-- help-keywords: my character, hero, keep character, single player, takeover, take over, convert, steam id, new character -->

A world made in single player has one character, yours, and Coop knows nothing about it: without help, everyone who
joins makes a new one and your hero stands in the world unplayed. To keep playing it, on **Saves** open **Import a
world from the game**, pick the save, tick **A player keeps this save's character**, choose who, and press **Import
selected**. The list holds the Steam accounts that have signed in on this PC; for someone else, type their 17-digit
Steam ID.

When the server first loads the world, that player's hero gets the save's party (troops, prisoners, items and party
roles) and keeps its clan, gold and holdings. They join straight to the map as that hero. Everyone else makes a new
character as usual.

- Your own save is not changed: the server hosts a copy.
- It needs **Settings sync** on (the **Server** tab), and the save's mods on the server and every player.
- A save that already comes with a co-op session file has its players, so the box does nothing for it.
- The party leaves any army it was in. Ships are not carried over. A hero saved as a prisoner comes back as a
  prisoner, without the items the empty party held.
- If the server log says *character takeover failed*, stop the server without saving and import the save again.

### Getting Coop
<!-- help-keywords: install coop, download coop, nightly, server package, dedicated server, update coop, only the module, server only, untick -->

If the PC has neither Coop nor its dedicated server, ModderLords offers to download both when it
starts ("Download Coop"). Each has a tick box, both ticked to start with: the game module (about 12 MB, which every
player needs to join) and the dedicated server (a 2.5 GB download, only needed to host). Untick the one you don't want;
**Yes** needs at least one ticked. On Yes it installs Coop in the game's `Modules\Coop` and the server in a folder you
choose, and points the profile at it. When Coop publishes a newer release it offers that too, for the parts you have.
A part you untick is not offered again for that release when ModderLords starts; **Updates** on the top bar offers it
again. Nothing is downloaded until you
say Yes, and Workshop or nightly copies of Coop are left alone. A Coop package you drop on the window is installed the
same way: a release into `Modules\Coop`, a nightly into `Modules\CoopNightly` (the nightly it replaces is kept in
`replaced-modules`), a dedicated server package into a new folder you name in the preview.

### Mods copied into the server
<!-- help-keywords: moved aside, real folder, junction, mod settings empty, copied mods -->

Don't copy mods into the dedicated server's `Modules` folder yourself. ModderLords
links each mod in, and it never touches a real folder of the same mod there, so the server would load your copy
instead. A copy taken from the game has no server files, so the mod never runs on the server and its settings never
reach **Mod settings**. If **Launch server** finds such copies of the profile's mods, it offers to move them to
`<server>\ModderLords moved aside\<time>` first. Nothing is deleted.

### Roles: where a mod's code runs
<!-- help-keywords: role, client only, client optional, server only, mod decides, server + client -->

Each mod on the server has a role:

- **Server + Client**: runs on the server and on players' games. The default for gameplay mods.
- **Client only**: listed on the server so Coop's join check matches, but its code runs on players' games only.
  Frameworks such as Harmony, ButterLib and MCM default to this.
- **Client optional**: not on the server at all, and each player chooses whether to use it. For mods that only change
  what one player sees: overlays, cameras, interface. Needs Settings sync.
- **Mod decides**: the mod's own manifest decides. Only for mods built for dedicated servers.
- **Server only** (experimental): the mod's background logic runs on the server and players' games skip it. Offered
  only with **Experimental compatibility** on (Server tab, Advanced), and needs Settings sync. See
  [recipes](#recipes-server-only-logic).

### Will this mod work in co-op?
<!-- help-keywords: compat, compatibility, likely works, unknown, auto, works, broken, needs recipe, verdict, data only, saves its own data, save, notes -->
<!-- help-tab: Mods -->

The **Compat** column on **Mods** says what is known about a mod under Coop.

- **Works**, **Needs recipe** or **Broken** come from a record: somebody tested the mod. A record always wins.
- **Likely works (auto)**, in italics, is ModderLords' own guess for a mod nobody has recorded. It is given only to:
  - **data-only mods**: items, troops and other XML, with no code to run on the server;
  - **code mods** whose code uses nothing a dedicated server lacks, and whose entry points need no Coop work (nothing
    to run on the server only, relay or sync).
- **Unknown (auto)** means ModderLords could not tell. Hover to see why. Common reasons: the mod's code uses the
  game's interface, its manifest marks it client-only, or Coop was not found so its code could not be checked.
- A crash for that mod version in this week's crash reports keeps it at Unknown.
- For a mod with Coop support written for parts of it, the tooltip ends with **Coop support for parts of this mod**:
  what each part is, where its support comes from (another mod, such as CoopModPatch or TAOM.CoopCompat, or
  ModderLords itself), whether that mod is installed, and whether the support was made for another version of a mod
  than yours.

"Likely works" is a guess from the mod's files, not a test. Every player still needs the same version. Once you have
hosted the mod, **Submit…** sends a real record.

**Saves its own data.** The **Notes** column says _saves its own data_ for a mod whose code writes data of its own
into the save (hover for how). Taking such a mod out of a world that has used it loses that data, and a mod that
defines its own save types can stop the save from loading. In Coop that data lives in the server's world, so decide
before the first session whether the mod stays.

**Folders left off the server.** For a data-only mod with no record, the server is not given the folders TaleWorlds'
own server copy of the game leaves out: `EmAssetPackages`, `GUI`, `Music`, `SceneEditData`, `TileSets`, `Videos`,
`Shaders`, `AssetSources` and `RuntimeDataCache`. Players' games keep everything. **Folders: server and client…** shows
these as **Client only**; choose **Server + Client** to give one back.

### The commissions board
<!-- help-keywords: commission, commissions, commissions board, request, request a coop patch, right-click, donate, donation, donate toward it, fund, funding, patch, coop patch, broken, unknown, want a mod in coop -->
<!-- help-tab: Mods -->

The commissions board is a web page where players ask for a mod to be made to work in Coop and donate toward it.
Donations pay for the AI compute a patch takes, not for the patch: every patch is released free for everyone, and
donors get no early access or extras. When a mod's donations are enough, its patch is built, tested in a real Coop
game and released. The board is not affiliated with the mods' authors.

ModderLords links to it in four places:

- **Want a mod in Coop? Request it here**, in the middle of the bottom bar, opens the board.
- **Donate toward full Coop support**, on the **Supported mods** card of each mod on the board, opens the board at
  that mod. A banner at the top of that tab opens the board itself.
- **Request a Coop patch for this mod…**, in the right-click menu on **Mods**, opens the board at the selected mod.
  Use it for a mod whose **Compat** column says **Broken** or **Unknown**.
- **Donate toward it**, on each suggested mod on **Thank you**, opens the board at that mod. **Open the commissions
  board** sits above the list.

Opening the board at a mod sends only the mod's name and its Nexus Mods or Steam Workshop page (the link set with **Set
download link…**, else the Workshop item it was installed from). If the mod is on the board, its card comes first, with
its **Donate** button. If not, the board's request form is filled in for you; it is sent only when you press **Send
request**.

### The two ModderLords modules
<!-- help-keywords: compat, modderlords.compat, server guards, settings sync, player module, bellum, living economy, module validation failed, kingdom decision type, new character, character creation, joining player, starting troops -->

Two small in-game modules ship with ModderLords. Both are on in a new profile (**Server** tab):

- **Server guards** (`DedicatedServer.ModderLordsCompat`) runs on the server only. Single-player mods sometimes open
  pop-ups or screens, and a dedicated server has no screen, so it would crash. The guards answer those pop-ups and
  swallow the screens. Players need nothing for it.
- **ModderLords Compat** (`ModderLords.Compat`) runs on the server **and on every player's game**. It powers settings
  sync, recipes, the per-mod support below, the Host tab's gameplay rules and the Characters tab. It loads with
  **Settings sync** on the Server tab. **Launch client** installs and updates the player's copy, so nobody copies it
  by hand.

  A player's copy only updates when they start the game from ModderLords (Play or Launch client). Their ModderLords
  must also have the host's version of ModderLords Compat: a newer ModderLords ships a newer one, and Coop refuses
  the join when the versions differ.

  **Updates itself to join.** When Coop refuses a game started from ModderLords because the server has another version of
  ModderLords Compat (or of a co-op compat module), ModderLords closes the game, gets the server's version, newer or
  older, and starts the game again. Join the server again from the game's server list. The profile remembers that
  version, so the next start is not refused; it shows under
  [Compat files](#which-version-of-the-compat-files) on the **Server** tab.
  - If that version was not released on its own, ModderLords updates itself to the latest release when the server's is
    newer. When it is older, nothing changes, and the status bar says the host should update.
  - While you host from the same profile, your game follows your own server, so the choice is not changed.
  - The game must have ModderLords Compat already: without it, nothing tells ModderLords what the server wants.
  - The host's Console also says which copy differed. Dropping the player's logs onto ModderLords says the same.

When a player makes a new character on a server that is already running, ModderLords Compat runs the setup steps
mods declare for a new player on the server too, once, using the server's settings. Before, a player who joined a
running server and made a character missed the setup such a mod does when a character is made.

Some mods also get a **standalone co-op compat module**: Bellum Civile (`BellumCivile.CoopCompat`) and Living Economy
(`BetterEconomy.CoopCompat`). It
works without ModderLords, so it can be shared with players on other launchers. When the mod is on the server's list,
ModderLords adds its compat module right after it, and installs it on players' games the same way as ModderLords Compat.

Keep these two mods on **Server + Client** on the Mods tab. On **Client only** the server runs the compat module without
its mod: Coop can then refuse players even though their mods match, with a message such as "This client syncs kingdom
decision type … but the server does not", and the world is saved without the mod's own data. ModderLords warns about it
in the Console when the server starts, and again when a player is refused over it, naming the mod and the role to
set. To fix it, set the role back, and load a save backup from before the change.

### Which version of the compat files?
<!-- help-tab: Server -->
<!-- help-keywords: compat files, compat version, newest, older version, go back, roll back, downgrade, bundled, version differs, refused, test build, withdrawn -->

Fixes to ModderLords Compat and the co-op compat modules can come out between ModderLords versions. **Compat files** on
the **Server** tab picks the version this profile uses, one box per module. A co-op compat module is listed when its mod
is ticked.

- **The one that came with ModderLords** is the default. Leave it there unless you need something else: players who start
  the game outside ModderLords can't get another version by themselves, and Coop would refuse them.
- **Newest** follows the releases: each server start gets the newest one that isn't a test build. Without a
  connection, the server starts with the newest one already on this PC, and the Console says so.
- **A version** stays on that one, to try a fix or to go back to the last good one. If it can't be downloaded, the
  server doesn't start, because with another version players would be refused.

A change applies at the next server start. Players who start the game from ModderLords get the server's version by
themselves. **Also export ModderLords.Compat to** on the Host tab copies the chosen version too.

**Going back a version:** the module keeps data in the world. When the save was last played with a newer version than
this launch would use, ModderLords asks before it starts the server. A scheduled restart doesn't ask; the Console has
the warning. It isn't checked for a server on a Linux machine, whose saves are not on this PC.

## The Host tab
<!-- help-tab: Host -->
<!-- help-keywords: pause, speed, time, restart, upkeep, update server, update mods, new version, warn players, cancel update, gameplay rules, presets, freeze, protect kingdoms, perks, age, aging, old age, offline, away, while you were away, summary, news, rejoin -->

- **Your servers**: every server on the Linux machines you added, whether it is up and how many are playing, and a
  server running on this PC. **Manage** opens a running server's profile and connects to it; **Open** opens a stopped
  one's. **Refresh** looks again, which also happens every 30 seconds while the tab is open. It shows once **Are you
  Cool?** is ticked at the bottom of the **Thank you** tab, or a Linux machine was added.
- **Run this profile's server on**: **This PC**, or a Linux machine you added with **Add Linux server…**. It is the open
  profile's own setting, and doesn't connect to a server that is already running. Saved with the profile; it cannot
  change while the server runs. It shows once **Are you Cool?** is ticked, or when the profile already runs on a Linux
  server. [Hosting on a Linux machine](#hosting-on-a-linux-machine) says how that works.
- **Campaign time**: Pause, 1x and 2x buttons that work while the server runs. **Pause while a player is joining**
  holds the world still from the moment someone connects until they reach the map, then goes back to the speed it
  ran at.
- **Server upkeep**: restart the server every N hours. The restart saves the campaign. Players are warned on screen
  10 minutes and 1 minute before. For a server on a Linux machine, the machine does the restarts itself, so they
  happen while ModderLords is closed too; the hours count from each start.
- **Update server**: restarts a running server with the newest mods and compat files. The yellow bar that says mod
  versions changed has the same button.
  - It shows what changes first, and checks that the server can start with it. Your server is only stopped if it can.
  - You choose when: now, or in 1, 5 or 10 minutes. Players are told on screen at once and again at 1 minute.
    **Cancel update** calls it off, and tells the players. Messages to players need **Settings sync** (Server tab), as
    a scheduled restart's do.
  - The server then saves, stops, backs the world up and starts again. The line under the button says when it is back,
    or why it is not.
  - Players need the same versions as the server to join again.
  - It updates to what is on this PC: Steam has to have downloaded a Workshop mod's new version, and other mods you
    replace yourself.
  - Windows does not let you replace a mod's DLL while the server on this PC uses it. For a mod you replace yourself,
    press **Stop**, replace the whole mod folder, then press **Launch server**. Copying over a running mod can leave new
    and old files mixed.
- **Also export ModderLords.Compat to**: a folder, such as shared Dropbox or OneDrive, that always gets an up-to-date
  copy of the player module for friends to copy into their game.
- **Gameplay rules** (need Settings sync):
  - **Freeze offline players' gold and XP**: an offline player's caravans, workshops and fiefs stop paying them, and
    trading stops raising their Trade skill.
  - **Stop aging while offline**: while a player is offline, the heroes you pick here do not age, so their age, face
    and old-age risk stay as they left them. Pick their own hero, their hero with spouse and children, their hero and
    the heroes in their party, or their whole clan (companions included). Off by default. Everyone else ages as
    usual. A player's own hero depends only on whether that player is online, even when they are married to another
    player or share a clan with one. Relatives and clan members keep aging while they lead or ride with another
    party or govern a fief, and while another player they also belong to is online. Nothing extra is saved: turning
    it off, or playing the save without ModderLords, just lets them age again from where they are.
  - **Show returning players what happened while they were away** (on by default): while a player is offline, the
    server notes what happens to them, each with its in-game date: their clan's towns and castles lost, taken or
    besieged, villages raided, caravans destroyed; their kingdom's wars, peace, votes and new ruler, and clans joining
    or leaving it; births, deaths, marriages and captivity in their family and clan (companions included). When they
    are back on the map they get one pop-up, "While you were away": how long they were gone, then the list, newest
    first. A long list scrolls, and **OK** closes it at once. The same notice goes to the message log. After a day or
    more away with nothing to tell, the pop-up says "Nothing affected you."; after a shorter absence with nothing to
    tell, such as a dropped connection, there is none.
  - **Protect player kingdoms from AI wars**: AI kingdoms never target a kingdom a player belongs to. A war that
    starts anyway is ended with peace. Optionally the same for rebellions. Wars a player starts are allowed.
  - **Heroes get both perks of a pair**: taking a perk also gives the other perk of its pair, to players' heroes and
    the heroes of their clans. Perks already taken get their pair too. The server gives them and Coop sends them to
    the players, so the server's health limit counts both (the Both Perks mod only gives them on each player's own
    game, and its server copy fails to start, so health stopped regenerating at the server's lower limit).
- **Mod presets** (need Settings sync and a running server): one button per preset for mods that offer host presets,
  such as Retinues 2.0's Default, Freeform and Realistic. A preset rewrites that mod's settings on the server, which in
  co-op are every player's rules, so it asks first. The mod saves the result and the settings sync sends it to players.

### Hosting on a Linux machine
<!-- help-tab: Host -->
<!-- help-keywords: linux, vps, remote, ssh, headless, ubuntu, debian, add linux server, where the server runs, your servers, manage, direct ip, address, keeps running, reconnect, connect, disconnect, join port, already runs, 24/7, fingerprint, ssh key, scheduled restart, mod settings, ban, save backup, copy to this pc, download save, crash, restarts itself, reboot, logs -->

The server can run on a Linux machine instead of this PC: a rented VPS or a spare PC, so it stays up when your PC is
off. It needs Ubuntu 22.04 or 24.04 or Debian 12 on a 64-bit Intel or AMD processor, and a login as root (or a user
that can use sudo without a password). Coop and your mods still have to be on this PC: ModderLords sends them from
here.

- **Showing it.** Tick **Are you Cool?** at the bottom of the **Thank you** tab. It is saved for this PC, not per
  profile. Until then the Host tab hides **Your servers** and **Run this profile's server on**, unless you already use a Linux
  server.
- **Adding the machine.** On the **Host** tab, press **Add Linux server…**. Give it a name, its address, the SSH port
  (usually 22), the user and the password.
  - ModderLords shows the machine's SSH key to confirm. Your provider's panel usually shows the same key. If it ever
    changes, ModderLords refuses to connect, because that is what someone in the middle would look like.
  - The password is used once, to install a key ModderLords makes for that machine, and is never saved.
- **Using it.** Pick it under **Run this profile's server on**, then press **Launch server** as usual. Adding a machine
  picks it for the open profile.
  - Each launch first brings the machine up to date. The first time it installs a few packages and downloads
    TaleWorlds' Linux server (about 2 GB), then sends Coop and your mods. Later launches send only what changed.
  - The Console shows each step, then the server's own output, as for a server on this PC. Stop, the console,
    players, kicks and bans work the same way.
  - The world goes up from this PC the first time. After that the machine's copy is the live one.
- **Joining.** There is no Steam listing for a Linux server. Players join by address, with **Direct IP** in Coop's
  server list: the machine's address and the join port from the **Server** tab. The Server tab hides the Steam
  settings for it. If the machine has a firewall (ufw) on, the join port is opened.
- **Connecting.** The server belongs to the profile it was launched from. **Manage**, under **Your servers** on the Host
  tab, opens that profile and connects to it: the Console fills with the server's output from the start of its run, and
  Stop, Mod settings and the rest work. Opening the profile any other way connects too.
  - The line under the top buttons says what you are connected to, on every tab. When it isn't connected it says why,
    and **Connect** tries again. When another of your servers is running it names it, with **Manage**.
  - Connecting only watches. It changes nothing on the machine or on this PC, and works without the Coop server package.
  - Picking the machine under **Run this profile's server on** in another profile says where that profile runs a server
    of its own. When the machine already runs one of your servers, ModderLords asks whether you meant to manage that one.
  - A server that no profile on this PC is set to run is listed while it runs, but can't be managed from this PC.
- **Disconnecting.** **Disconnect**, opening another profile and closing ModderLords all leave the server running, and
  nobody playing notices. Only **Stop** stops it. While it is starting, stopping or restarting, ModderLords asks you to
  wait.
- **More than one server on a machine** works when each has its own join port (the **Server** tab). **Launch server**
  refuses a port that another running server there uses, and names a free one. It also refuses when two profiles' names
  are so alike that they would share a folder there ("Lab Rat 1" and "lab-rat-1"); rename one.
- **Mod settings and gameplay rules** work as for a server on this PC: the **Mod settings** tab and the Host tab's
  **Gameplay rules** change the running server, while ModderLords is open.
- **Bans** made on the **Characters** tab reach the machine at the next launch, and at once while ModderLords is open.
- **Scheduled restarts** (**Restart every N hours**) are done by the machine, so they happen while ModderLords is
  closed too, with the same warnings to players. With ModderLords open, it reconnects once the server is back.
- **Update server** sends the changed files and restarts the server there. It never changes the game version of the
  server on the machine; if Coop on this PC is for another game version, it says so and changes nothing. **Stop**, then
  **Launch server**, moves that server too. The server that ran before is kept on the machine until the new one is up. If
  it does not come up, the Console says where the old one is.
- **After a crash or a reboot** the machine starts the server again by itself, with ModderLords open or closed. After a
  crash it tries at most 3 times in 15 minutes, then leaves the server stopped. When the machine shuts down, the server
  saves the world first. A server you stopped with **Stop** stays stopped. A problem a new start cannot fix, such as
  Coop's terms not accepted, is not retried.
- **Logs.** The machine keeps the log of each run for 14 days (at most 4 GB in all), in
  `/var/lib/modderlords/<profile>/logs/runs`.
- **Save backups** are taken by the machine too: before each start, every hour while the server runs, and after it
  stops. Open a save on the **Saves** tab with **+** to see its versions on the machine, and pick one for the next
  launch to load; the save there is copied aside first. **Copy this version to this PC** puts the chosen version in
  that save's place here (the copy here is backed up first), to keep it or to host it on this PC again. A save the
  machine does not have yet lists no versions.

## The Characters tab
<!-- help-tab: Characters -->
<!-- help-keywords: players, companions, holdings, fiefs, kick, ban, unban, export, import, mlchar -->

Three lists, read from the running server:

- **Players**: everyone with a character, with whether they are online, in a battle or a siege.
  - **Edit…** opens the character editor (below).
  - **Export…** and **Import…** move a character between worlds as a `.mlchar` file. On import the server cleans the
    file for the world it runs: anything from a mod this world lacks is dropped, values are brought within limits,
    and you see every change first.
  - **Kick** and **Ban…** (by Steam id and address, with an optional reason), and **Unban** from the Banned list.
- **Companions**: the other heroes of the players' clans, with the same editor.
- **Holdings**: every town and castle. Give one to another clan. Its villages go with it, through the same change the
  game uses for a granted fief.

### The character editor
<!-- help-tab: Characters -->
<!-- help-keywords: edit, skills, attributes, gold, level, appearance, face, dna, family, revive, marry, divorce, adopt -->

Its **Character** tab covers:

- **Stats**: name, age, level, gold, health, attributes, skills, focus, traits (modded ones too), and a perk reset.
- **Appearance**: gender, and the face and body "DNA". Copy, paste, export and import it, or copy it from another hero.
- **Face library**: save a look under a name, then use it on any hero, on any server. The library stays on your PC.

Its **Family** tab shows the hero's family as a tree: parents, spouse, children and siblings, including relatives
outside the clan and the dead. Click anyone to open them. From there:

- **Revive** a dead hero. They come back in their home settlement. Death takes a hero's skills, perks and equipment,
  so these are rebuilt the way the game first made them.
- **Change the family**:
  - marry (the game's own wedding, with its rules) or divorce
  - set or remove a father or mother
  - adopt (the hero moves into the parent's clan)
  - move a hero to another clan

  Leave the search box empty to list every living lord and lady.

The server checks every edit against the game's own limits before making it, and Coop's own sync carries the result
to every player. Edits are refused while the hero is in a battle or a siege.

## The Live Servers tab
<!-- help-tab: Live Servers -->
<!-- help-keywords: live server, live servers, lab rat, test server, public server, official server, get ready to join, update needed, you are ahead, direct ip, copy address, update and play -->

Test servers run by ModderLords that anyone can join. Their mods change often, as patches are made, and what the servers
log shows how those patches hold up in real play. **By joining one, you agree that its logs, player names included, are
sent to ModderLords.** The tab is there while a server is listed.

Each card shows what the server is for, what changed last, what to try, its mods and when its world was started.

1. Press **Get ready to join**. ModderLords gets what is missing and makes a profile for that server, in the **Live
   Servers** group of the Profiles window. Your other profiles stay as they are.
   - ModderLords' own mods and compat files come from GitHub.
   - Workshop mods come through the usual subscribe window. Steam may need a moment; press the button again after.
   - A mod that is only on Nexus gets a link on the card. Download that version, drop the file on the window, and press
     the button again.
2. Press **Join**. It opens that profile, starts Bannerlord with the server's mods, and joins the server from the main
   menu. If Coop shows something there first, answer it and the join goes on. Its **Additional Modules Detected** notice
   comes up on every start until you choose **Don't Show Again**.

If the connection fails, or you left and want back in, choose **Join** and the server's name in the game's main menu.
**Launch client** and **Play** join too while the server's profile is open.

A server that asks for a password, or whose ModderLords.Compat is older than 0.1.71, has **Start the game** instead. In
the game choose **Join Co-op Sandbox**, then **Direct IP**, and enter the address on the card (**Copy address**). Only
such a server's card shows an address.

| The card says | What it means |
|---|---|
| **Not set up** | You have no profile for this server yet. |
| **Ready** | You have what the server runs. |
| **Update needed** | The server moved on, or one of its mods changed on this PC. The card names what; press **Update**. |
| **You are ahead** | Steam already gave you a newer version of a mod than the server runs. Steam gives out only the newest, so wait for the server. |
| **Needs a newer ModderLords** | The server's compat files need a newer ModderLords. Press **Updates** at the top. |

**Launch client** checks the server's list first when a Live Server's profile is open. If the server moved on, it offers
to update before the game starts. If the list can't be read, the game starts as it is. When the server refuses you
because it has just moved on, ModderLords updates the profile and restarts the game.

The profile's mods stay the ones the server runs: changing them saves a profile of your own instead. With data
downloads turned off, the tab says that it can't read the list.

## The Supported mods tab
<!-- help-tab: Supported mods -->
<!-- help-keywords: compatible, compatibility, works in coop, taom, bellum, fourberie, living economy, commission, donate, request, full coop support -->

A card for each mod ModderLords knows: whether it works, works with Settings sync, works partly, or is broken, plus
what works, what to turn on and what does not work. Mods you have installed are listed first, in two columns, with a
search box and filters for installed mods and verdict. The **For every mod** box above them can be collapsed once
read, and stays that way. The highlights:

- **The Age of Men (TAOM)**: worlds can be created and hosted, and TAOM's per-player features run on the server for
  each player.
- **Bannerlord Living Economy**: the server runs the economy; each player's towns, gold and menu actions are their own.
- **Fourberie**: each player runs their own criminal empire; a few of its fights are not available in co-op. Players
  cannot act against each other through it unless the host allows it on **Mod settings**.
- **Bellum Civile**: its votes, peace and treaties go through Coop's kingdom votes. Players can be awarded fiefs and
  lobby lords before the vote. They are asked before they join a feud, when their realm elects its ruler, when rebels
  offer their realm peace, and how to judge the houses they defeat. Made for Bellum 1.5.9, where they are also asked
  before their own feud or conspiracy comes to a head, when a realm demands fiefs back after a civil war, and when one
  offers to exchange prisoners. A realm a player rules has a working court, and the kingdom screen's buttons work:
  a councillor's work, sponsoring a court faction, abdicating, giving a fief back, leaving with your lands, and pacts.
  A player convicted of treason chooses to submit or defy. Bellum's news about their realm and house reaches each
  player, in the server's language. They can offer terms in their own civil war, lords' houses offer them marriages,
  and a player whose heir is a child plays on as a regent until the heir comes of age. A player ruler can give an estate
  to another player, and a player who is a lawful heir can challenge the ruler for the crown. A companion can lead
  a clan party only with an estate or an indenture (a paid contract, agreed by talking to them); without one the clan
  screen says so and makes no party. Its betrothals of children, marshal's campaigns, army orders and council tasks are not
  available in co-op yet.
- **Improved Garrisons**, **Modular Smithing 2**, **CoopMarriage**, **CoopModPatch** and art packs work. Frameworks
  are kept for Coop's join check.
- **Europe 1100**'s own code still crashes the server.

A banner at the top opens the [commissions board](#the-commissions-board), for a mod that is missing here or only
partly works. A mod on the board, taking donations toward more Coop support, has a gold **Donate toward full Coop
support** button on its card that opens the board at that mod.

## Smaller things worth knowing
<!-- help-keywords: tips, misc -->

Features that fit on no single tab.

### Give gold
<!-- help-keywords: gold, money, give, transfer gold, console command -->

A player can type `modderlords.give <player> <amount>` in their own console to hand gold to another
player. It only moves gold they have, so it works with cheats off. Both players get a message saying how much was
given.

### Another save than last time
<!-- help-tab: Saves -->
<!-- help-keywords: lost save, lost world, missing save, missing character, wrong world, wrong save, wrong character, old character, different save, save to host, find saves, save folder -->

Clicking a save on **Saves** makes it the one the next launch hosts, even while a server is running. So when **Launch
server** or **Update server** is about to host another save than this profile hosted last, ModderLords asks first and
names both. **Cancel** launches nothing; **OK** hosts the save you picked. The other save is not changed either way.

If you got an old world or an old character, your newest world is most likely still there: stop the server, pick it on
**Saves** and press **Launch server**. The saves are in `CoopData\DedicatedServer\Game Saves`, in your Documents folder's
`Mount and Blade II Bannerlord`, not in the game's folder.

A scheduled restart doesn't ask: it always brings back the world that was running, as it was saved at the stop, whatever
is picked on **Saves**. ModderLords doesn't ask about a new world either, nor when the save hosted last was deleted or
renamed.

### Going on after closing ModderLords
<!-- help-keywords: reopen, restart modderlords, continue, resume, pick up where I left off, close, last profile, last save, remember, same server -->

ModderLords opens with the profile you had open last, and with the save that profile launched last picked on **Saves**.
So after closing it, press **Launch server** to go on with the same world. If you had picked another save without
launching it, the status bar and the Console say so; pick yours again on **Saves** to host it. A save this profile never launched,
such as a world you just imported, stays picked.

### Save backups
<!-- help-keywords: backup, restore, older save, rollback, revert -->

Copies of the hosted save at start, hourly while running, and after stopping. Pick an older one
on the Saves tab and the next launch loads it. For a server on a Linux machine the copies are made and kept on that
machine; see Hosting on a Linux machine.

### I have a problem
<!-- help-keywords: report a problem, report, bug, support, zip, logs, send logs, issue, crash, error, which mod, broken screen, black screen, turn off mod, describe, description, not a crash, something weird, option missing, hidden, greyed out, why -->

**I have a problem…** on the top bar first reads the logs of your last game session on this PC and looks for an error
thrown by a mod's own code. When it finds one it says which mod, where you were (the party screen, a battle, loading
a save) and what that kind of error usually means. **Turn off** unticks that mod in this profile and saves it; tick it
again on the Mods tab to undo. In co-op everyone's mods must match, so the host turns it off too. **Copy details**
copies what it found.

It reads only this PC's logs. If you play on someone else's server and nothing is found, the error may be on their
side: ask the host to open **I have a problem…** too. When you host on the same PC as your game, both sides are read.

**What changed since it last worked** appears when your newest launch went wrong and an earlier one worked. It gives
the time of the one that worked and lists what is different: a mod turned on or off, a role, a version, a mod's files
that changed without a new version, the load order, a setting, the save, or an update of ModderLords, Coop or the game.
It does not know which of them is the cause, so start with the first and try putting it back. For a host, a launch
worked when a player reached the map; for a player, when the game ran a few minutes and closed normally. A host also
sees the list in the Console after a crash or a refused join. ModderLords keeps this from version 1.26.3 on, so it needs
one launch that worked after that update.

**Still stuck? Send a report** starts with **Describe what happened**: type what you saw, where in the game and what
you were doing, such as "party names show the wrong text after loading a save". It is optional, but it is the only
way to report something that went wrong without an error in the logs. It opens by itself when no error was found.
Your words go into the zip as `description.txt`, redacted like the logs.

Every report also says what ModderLords decided for you and why: an option it hid (such as **Make the world with War
Sails** when the Coop server can't run it), a launch or join it refused, a mod it left off the server, a setting it
added. Many of these never show up in a log, so a report without them can't explain the problem. For a host it also
names the Coop server that actually runs, with its own Coop and game versions, which can differ from the player's.
It also lists your last 50 launches of the server and the game: which mods ran, with which version and role, whether
their files changed, and how each launch ended. And it has the order you did things in, such as changing a role,
picking another save to host, changing settings (which ones, not their values), copying or restoring a profile, editing
a compat record, loading an older save or updating ModderLords. For a host it lists every save the server has, with when
it was last written and how many backups there are, so a "lost" world can be found. Saves and profiles are short codes there, and players are never named.
Nothing to do: this is collected as you use the app, and stays on this PC unless you send a report. The same list shows under **What ModderLords chose for you**
in this window, so you can read it before sending anything; it only appears when there is something on it.

When a player and the host both send a report about the same server run, the maintainer sees them side by side: the
zip carries a short code made from the Steam lobby Coop logged on each side, never the lobby itself. Nothing to type.
Players who joined by address rather than through Steam aren't linked.

The report builds a redacted support zip of the logs that matter, with your description and what was found in
`triage.txt`, and opens the GitHub bug form, where you attach it. Or press **Send to ModderLords**: the same zip
(never a save) goes privately to the maintainer, is deleted after 30 days, and you get an id to quote in your issue.
See [the support report](#the-support-report).

### Updates
<!-- help-keywords: update, new version, upgrade, release, skip version -->

A banner offers each new release. **Update now** downloads it, checks it against GitHub's checksum,
replaces the app and restarts. Profiles are kept.

### Straight to the main menu
<!-- help-keywords: intro video, mod change detected, shader cache -->

Games started from ModderLords skip the intro video, and no longer stop on the
game's "Mod change detected" box after the mod set changes. ModderLords does what pressing OK would have done
before the game starts. [How](#your-own-game)

### A mod stops the server while it loads
<!-- help-keywords: server won't start, failed to start, exit code, world creation stopped, no usable save, OnSubModuleLoad, client only, which mod -->

Some mods can't start on a dedicated server, which has no screen and lacks the game's interface files. One such mod
ends the server, or the making of a new world, within seconds. ModderLords then reads the game engine's own log and says in the status
line and the Console which mod it was and the error it gave. When the mod's code was set to run on the server, it also suggests **Client only** on the Mods
tab. That fits a mod that only changes what players see; for any other, update it or turn it off. When the
log names no mod, you get the exit code and what it usually means.

### Crash reports
<!-- help-keywords: crash, desync, telemetry, privacy, anonymous, send reports -->

When a server you host crashes, fails to start (or crashes while making a new world) or desyncs, ModderLords sends a short
anonymous report (the mod list with versions, the versions of ModderLords, Coop and the game, and the error's type
and methods; nothing personal), so we learn which mods break. A session that ends cleanly is counted too, so crashes
become crash rates. Your own game crashing (started from ModderLords) and your server refusing a player whose mods
differ are reported too, the latter with which mods and versions differed. After a crash it asks whether to send
that crash's logs as well; nothing more goes without that Yes. The one exception is ModderLords' own test servers, the Live Servers: they send their
logs after a crash by themselves, and those hold the names, Steam ids and addresses of the players on them. Untick **Send crash and desync reports** on the Server tab to stop it. The Mods tab notes mods, and whole mod sets, that crashed in several mod sets this week; advisory only. [What is sent](#crash-and-desync-reports)

### Share codes
<!-- help-keywords: share code, code, ML-, mod list, friend, open a code, server address, direct ip, join address -->

**Get share code** on the Share tab sends the list Export would write (its name, the mods with
their versions, roles and download links, and where Coop loads; nothing else) to ModderLords' server and shows a
code such as `ML-7KQ2XD`. A player types it into **Open a code** and gets the same import as from the file. Nothing
is sent until you press the button, nothing about you is kept with the list, and a list is deleted 90 days after
its code was last used.

When the profile's server runs on a Linux machine, the list (code or exported file) also carries where to join it:
the machine's address and the join port, such as `203.0.113.7:4200`. There is no Steam listing for such a server, so
the import window shows that address with a **Copy** button, for **Direct IP** in Coop's server list. The password
is never in the list. A server on this PC adds no address: players find it on Steam.

### Languages
<!-- help-keywords: language, chinese, 中文, translation -->

English and Simplified Chinese. Pick one with the globe list at the bottom right of the window; **System default**
follows Windows. It takes effect when ModderLords restarts. This help, the server console and logs stay in English.

### Coop version
<!-- help-keywords: coop version, game version, v1.5.7, v1.4.8, 0.1.9, 0.1.8, 0.1.7, ServerTUI -->

Tested against Bannerlord Coop 0.1.9 on Bannerlord v1.5.7 (0.1.8 still works), and Coop 0.1.7 on v1.4.8. Coop 0.1.9
renamed its server program to ServerTUI.exe; ModderLords finds a server folder by either name. Each
Coop build runs on one game version. ModderLords goes by the game installed on this PC: it hosts from a server
package built for that game (the profile's folder, else one it finds), and loads the player's Coop built for it.
A banner says so when the installed Coop makes calls the installed game no longer has, since then nobody on that
game version can join. Coop 0.1.7 and later sync town stashes and the inventory screen's trades themselves, so
ModderLords leaves those to them.

### War Sails on a server
<!-- help-keywords: war sails, navaldlc, naval, dlc, save, exit code 9, exit code 10 -->

Coop's v1.5.7 server packages include War Sails (NavalDLC). The server loads it only
when `modOptions.warSails` in the server's `mod-config.json` is on (off by default), as Coop's own host does.

Whether a Coop build can run War Sails is read from its package (a NavalDLC module and the `warSails` switch in its
own `mod-config.default.json`), not from your saved `CoopData\mod-config.json`. That saved copy is made once and kept
when Coop updates, so ModderLords adds any setting a newer Coop added (such as `warSails`) with Coop's default, keeping
your values and a backup under `config-backups`. Updating Coop needs nothing else for War Sails to be offered.

A save remembers whether it was made with War Sails, and Coop won't load it with the setting the other way round (exit
code 9). So before **Launch server** starts the server, ModderLords reads the chosen save and compares.
When they disagree, a **War Sails** box offers to turn the setting on or off to match the save and launch (**OK**), or
to launch nothing (**Cancel**). If the save needs War Sails and this Coop build can't run it (its package has no
NavalDLC module or no `warSails` switch; turned on anyway, it stops with exit code 10), the box says so and nothing
starts: pick another save or a Coop build that supports War Sails.

### Coop's server terms
<!-- help-keywords: eula, license, terms, exit code 6, accept -->

Coop's server won't start until its host accepts Coop's EULA and license, and it can't
ask when ModderLords starts it (it stops with exit code 6). A **Bannerlord Coop server terms** window then shows both
documents in full, as the server package ships them. **Accept and start the server** unlocks only after the host has
scrolled each to its end and ticked "I have read … and agree". ModderLords then starts the server once more with Coop's own acceptance switch (`DS_ACCEPT_EULA`),
and Coop records the acceptance itself. Declining starts nothing. ModderLords never accepts for anyone.

### Bannerlord v1.5.7
<!-- help-keywords: mod change detected, v1.5.7 -->

The "Mod change detected" box stays away there too (v1.5.7 changed the file it reads).

---

# Part 2: How it works underneath

## The projects

| Project | What it is |
|---|---|
| `ModderLords.Core` | The mod loader: module catalogue, load order, profiles, the compatibility database, support bundles. No Coop code. |
| `ModderLords.Coop` | Hosting: finding the server, preparing a launch, running and watching the engine, server and gameplay config, saves. |
| `ModderLords.App` | The WPF desktop app. `ModderLords.Cli` is the same engine from a command line. |
| `ModderLords.Remote` | A profile's server on a Linux machine, over SSH ([below](#a-server-on-a-linux-machine)). |
| `ModderLords.ServerReporter` | A Live Server's own reports: a small program `ModderLords.Remote` carries and puts on the Linux machine ([below](#a-server-on-a-linux-machine)). |
| `ModderLords.Hook` | A startup hook loaded into the server engine that finds mods' DLLs. It patches nothing. |
| `ModderLords.Compat` | The server guards module, id `DedicatedServer.ModderLordsCompat` (net472, server only). Not the `ModderLords.Compat` module the next two rows build. |
| `ModderLords.CompatSync` | The `ModderLords.Compat` module's entry point. It references nothing of Coop's. |
| `ModderLords.CompatSync.Coop` | The part of `ModderLords.Compat` that talks to Coop. It is loaded by hand once Coop is present. |
| `ModderLords.Operations`, `ModderLords.Analysis` | Operation contracts: the checked, opt-in compatibility adapters ([below](#operation-contracts)). |
| `ModderLords.Tests.<Mod>` | Step DLLs for test modules whose steps call a mod's own code (Bellum, Retinues, Smithing, TAOM); shipped in `compat\` ([WRITING-TEST-MODULES.md](WRITING-TEST-MODULES.md)). |
| `ModderLords.Foundry`, `ModderLords.Foundry.Core` | The maintainer's app for making and maintaining compat mods. Not part of a release ([FOUNDRY.md](FOUNDRY.md)). |

`Core` must never reference Coop, so the mod loader builds and runs on a PC without Coop installed.
[DEVELOPMENT.md](DEVELOPMENT.md) has the build details.

## Launching

### Your own game

The game takes its module list on the command line, and that list replaces `LauncherData.xml`, so the TaleWorlds
launcher's selection is never touched. When two copies of a mod exist, or a mod lives in a custom folder, the game is
started from a private folder of links (`client-launches`) that points at exactly the chosen copies. That folder copies
Steam's layout (the game under `common\<game folder>`, beside a `workshop` link to the real `steamapps\workshop`), so
mods that find Workshop files by counting folders up from the game's exe still find them.

A mod that ships its own program (an `.exe`, like Limitless's patcher) gets a real folder there instead of a link:
Windows shows a program the real path behind a link, so the program and the mod would disagree about where the mod is.
Its top-level files and the folders holding programs are copied; its other folders stay links. `ClientViewCopies` lists
what was copied in a ledger (`copied-files.json`), and takes files the game changed or added back to the installed mod
when the game exits, before the next such launch, or when the app next starts with no game running. A file that also
changed in the installed mod since the launch is left alone there.

`ClientLaunchSession.Prepare` always asks for the required modules (`OfficialModules.RequiredIds`), whatever the
profile's saved list says, and puts any it cannot find in `ClientLaunchPlan.MissingBaseModules`. `Start`, which every
launch of the player's game goes through, refuses such a plan. Optional modules never block this way.

Two things happen before the game starts, so it reaches the main menu with nobody at the keyboard:

- **The shader cache's module list.** The engine keeps the module set its shader cache was built for in
  `%ProgramData%\Mount and Blade II Bannerlord\Shaders\CoreShaders\<api>\shader_mapping.bin`, and shows an OK-only
  "Mod change detected" box when the set differs. `ShaderCacheMapping.Prepare` does what OK does: it clears that
  folder's cached shaders and records the new set. A file it cannot read is left to the game, which then asks as
  before.
- **The intro video.** The game plays `Native\Videos\TWLogo_and_Partners.ivf` only if the file exists, and has no
  launch option for it. `IntroVideo.Hide` renames it for the launch and puts it back when the game exits, or at the
  next start of the app with no game running. A ledger written before the rename makes sure a crash still gets it
  back.

The load order (`LoadOrder.Compute`) is yours as far as the manifests allow. A mod that patches Coop goes right after
Coop, or after the last other mod it needs when that comes later (`Limitless.CoopCompat` needs both Coop and Limitless).
On the server, where Coop loads after the other mods, a mod that needs Coop in either way a manifest can say it
(`DependedModule` or a `LoadBeforeThis` metadata entry) follows Coop, and so does a mod that needs one of those.

### The server

Before preparing, the Host tab's **New world** box (`NewWorldChoices`, `NewWorldWindow`) runs for **Create new world**
(`CreateNewWorldCommand`, which offers a fresh name even when the profile's save exists) and for **Launch server** when
the save name is empty or not on disk. `NewWorldChoices` is the decision without WPF: `Asks` (when it shows), `Problem` (what keeps
Create disabled) and `ChangesFor` (the profile's save name and `GenerateWorldWithActiveMods`, and the `mod-config.json`
keys to set through `ModConfig.Apply`, only keys the file has, plus `ServerChoices`, the Server tab settings it shows). It is skipped for the relaunch after accepting Coop's
terms, for scheduled restarts and for **Update server**. The CLI and the test harness don't show it.

Next, `DifferentSaveCheck` compares the profile's save with the one in its last launch that served, from the launch
history. The history holds codes, so the last save's name comes from matching them against the saves folder; no match,
no question. `HostViewModel.ConfirmDifferentSave` asks. **Update server** asks it before the stop, so its restart only notes the
change in the Console. A scheduled restart passes the running save to `RestartAsync`, and `LaunchSnapshot` puts it in the
profile copy that is launched; an older version picked under a save waits for the host's own launch too.

At startup `MainViewModel.ProfileToOpen` takes the newest entry of `profile-index.json`, and `ContinueLastSave` picks the
save of the profile's last launch in the history (`DifferentSaveCheck.ToContinue`), in memory only until the next save or
launch.

**Update server** (`HostViewModel.Update.cs`, with `ServerUpdate` for the parts without WPF) is Stop and then the normal
launch, so the save, the backup and the setup are the launch's own. What it adds comes before the stop:

- It downloads the chosen compat versions and prepares a preview. `Prepared.Refusals` is everything a real launch would
  refuse, so a problem is found while the server still runs.
- It compares what runs with what would (`ServerRunInfo`: the running launch's on this PC, `run-info.json` on a Linux
  machine) and shows that in `UpdateServerWindow`.
- For a Linux machine it reads the version of TaleWorlds' server there and stops when Coop here is for another. The launch
  then skips `provision.sh`, so steamcmd never runs in an update.
- `RestartAsync` is shared with the scheduled restart. Nothing is asked until the server serves or has ended.
- For a Live Server whose mods changed, the revision goes up by one between the stop and the start, and `LiveServerList`
  writes the next list to `live-servers.next.json` in the data folder before the restart. It keeps what a person wrote
  on the card, and the Console names each mod whose source it cannot tell. ModderLords publishes nothing: the maintainer
  joins once, then puts the list on GitHub.

`LaunchSession.Prepare` turns a profile into a launch plan:

1. **Select** the modules and resolve the load order. On the server Coop always loads last, as the official host does.
2. **Link** each mod into the server's `Modules` folder with an NTFS junction. No copies, and no admin rights. On
   exFAT or FAT32 drives, which cannot hold junctions, the server runs from a private view instead.
   A real folder already sitting at a mod's place blocks its link. Before preparing, the Host tab looks for real
   folders that are copies of the profile's mods (`ServerModuleCopies`) and offers to move them aside.
3. **Overlay**: a mod whose manifest says "client only" gets a shadow copy of its `SubModule.xml` so the headless
   server accepts it. Folders a profile keeps off the server ("Folders: server and client") are left out the same way.
   The mod's own files are never changed.
4. **Write config**: `server-config.json`, with a backup each time. The save and password are normally also passed
   as arguments (`/coopsave`, `/cooppassword`), but `/coopsave` makes Coop listen on UDP 4200 whatever the file says. So
   for another join port they are left out and the server takes all three from the file
   (`LaunchPlan.ServeFromConfigFile`). The file has no Steam visibility, so a server listed on Steam for friends only or
   not at all keeps the arguments and port 4200 (`ServerSettings.JoinPortInUse`), with a warning. A named save that is not on disk yet and is not
   being generated is copied from Coop's template: `default_new_game.sav`, or `default_new_game_warsails.sav` when
   `modOptions.warSails` is on (`SavePreparer.FindTemplate`). With War Sails on and no War Sails template the launch
   stops and says why, since the plain template has no NavalDLC and Coop would stop with exit code 9.
   A world that is generated runs the engine once first (`WorldCreationRun`), with `server-config.json` naming a
   scratch save, `modderlords-creating-` and 8 characters (`StandInName`). Coop makes that save from its template,
   which passes its War Sails check, and the creation hook then starts a new game instead and saves it under the real
   name. The scratch save is deleted afterwards. No name made Coop fall back to `saveauto1` and check that save's War
   Sails instead; the real name made Coop create it from the template first, so the hook refused to overwrite it.
5. **Write the recipe** (below) into the bundled `ModderLords.Compat`, or into the server's own copy of a chosen release
   ([Compat files on their own](#compat-files-on-their-own)).
6. **Start the engine** with `ModderLords.Hook` as a .NET startup hook. The engine looks up every DLL by bare name, so
   the hook resolves each mod's own libraries, and the client-only UI assemblies some mods reference.

The engine's output is read line by line and sorted (engine chatter, module load, Coop, warnings, errors,
milestones). That feeds the Console, the status line, the Performance tab and the player list. The server is tied to
the app's process, so it can never keep running headless after ModderLords closes.

**Map mods** need one exception: the server's settlement distance cache path is hardcoded to the vanilla file, so a
map mod's own cache is swapped in, with a permanent backup of the original. That is the only file ModderLords ever
writes inside the server package. It is decided on every launch, not set: `DistanceCacheOverride.Needed` is true when
an enabled mod other than SandBox ships `ModuleData\DistanceCaches\settlements_distance_cache_Default.bin`, and
`Sync` puts SandBox's original back on the first launch without one. [Why](../README.md#hosting-a-map-replacing-mod).

### A server on a Linux machine

`ModderLords.Remote` sets up and runs a profile's server on a Linux machine over SSH, from the Host tab (**Run this
profile's server on**) or the CLI: `ModderLords.Cli remote add|setup|start|stop|status|logs|send|servers|live`.

- **Access.** `remote add` uses the password once, to install an SSH key that ModderLords makes. The key is kept in
  `remote\` under the profiles folder, encrypted for the Windows user. The machine's host key is trusted on first use
  and pinned in `remote\hosts.json`. If it changes later, the connection is refused.
- **The server.** TaleWorlds' own Linux dedicated server (Steam app 1863440, an anonymous steamcmd download), with
  the Coop package from this PC laid over it. `LinuxServerLayout` picks which files go and rewrites the starter's
  `deps.json` for Linux.
  - The bin folder keeps its Windows name, `Win64_Shipping_Server`, and `Linux64_Shipping_Server` links to it. Mods
    tell where they run from that name.
  - `ModderLords.Hook` gives the CPU fault signals back to .NET, because the engine takes them and Harmony patching
    needs them. It also answers `0Harmony` with Coop's own build.
  - No mod is changed for Linux.
- **The mods.** `LaunchSession.Prepare` runs on this PC exactly as for a local launch. Each mod is then uploaded as the
  engine would see it, through its links.
  - The upload is by hash: a manifest on the machine lists what it has, and only changed files go, as one archive.
  - The server folder is built from hard links: the stock server, then Coop, then the mods.
- **Running.** A systemd unit, `modderlords-coop@<profile>`, runs the server as its own user, `bannerlord`, and it
  keeps running when ModderLords closes.
  - Output goes to `/var/lib/modderlords/<profile>/server.log`.
  - The console reads from a FIFO next to it, so `stop` saves the world as it does locally.
  - The launch arguments and environment are the local plan's, rebuilt for Linux (`RemoteLaunchSpec`).
- **Controlling it.** `LinuxServerHost` is the Linux server behind the Host tab's `IServerHost`, the same interface
  `LocalServerHost` gives a server on this PC. `HostViewModel` makes one when the profile's `Server.RemoteHost` names
  a machine in `remote\hosts.json`.
  - Lines come from `tail -F --pid` on server.log, started once the process writes to this run's log. When the
    connection drops while the server still runs, the tail resumes after the last line seen.
  - Commands go into the console FIFO. Start and stop go through systemctl, and the exit code is systemd's record of
    the run (128 + the signal when it was killed).
  - CPU and memory come from `/proc` on the machine every 10 s, as a share of all its cores.
  - Disposing it stops watching, not the server. `AttachAsync` picks a running server up again, with its log from
    the first line of this run.
- **The Host tab.** A launch runs `LaunchSession.Prepare` on this PC as usual, then `LinuxServerHost`'s prepare step
  does what `remote setup` does: provision, upload Coop and the mods, install the unit. A server that is already
  running is attached to instead, because installing stops it.
  - When a profile is selected (including when the app opens), the app checks the unit over SSH and attaches when it
    is active. Closing the app disposes the host without stopping the server.
  - Skipped for a Linux server: the local port check and this PC's save backups.
  - `RemoteServerList` reads a machine's servers with one command: state, join port, the full profile name setup writes to
    `profile.name`, the Live Server mark, and from the end of the log whether it is up and how many play (the
    dedicated server's own pulse line). It changes nothing. `remote servers` prints the same list.
  - Your servers (`HostViewModel.Servers.cs`) reads every machine at once, in the background, when a profile opens, when
    the connection changes, and every 30 s while the Host tab is in front. A server belongs to the profile set to run on
    that machine whose name shortens to its folder. The connected one's line comes from the live connection instead.
  - Before a launch, `Conflict` refuses a join port in use and a folder that belongs to
    another profile on this PC.
  - Connecting (`HostViewModel.Connection.cs`) plans with `applySideEffects: false`, and goes on without a plan when this
    PC cannot make one. `Leave` cancels `LinuxServerHost.Exited`, so the launch flow ends without recording a stop, a
    crash or a report, and sends the machine nothing. What the left server still says is dropped by its session number.
  - Save backups run on the machine. `backup.sh` keeps the same scheme as `SaveBackups`: the .sav and its session file,
    as `ModderLords/save-backups/<save>/<UTC stamp>-<kind>.sav` in the server's user folder, only when the save changed,
    pruned per kind. The server unit runs it before each start (`ExecStartPre`) and after each stop, and starts
    `modderlords-backup@<profile>.timer` for hourly copies, which skip a save written in the last 30 s. The save to
    copy is named in `save.name`, written at each setup. The Saves tab lists the versions over SFTP
    (`RemoteSaveVersions`); a chosen one is put in place by `backup.sh restore` during the next setup, while the
    server is stopped, and **Copy this version to this PC** downloads one in place of the save here.
  - The live-settings channel: the server's `MODDERLORDS_LIVE_DIR` is `/var/lib/modderlords/<profile>/live`, emptied at
    each start but for the staged overrides.json. `RemoteLiveSync` keeps the folder on this PC in step with it every
    second over SFTP (`LiveFolderMirror`): settings.json and acks come here, requests and overrides go there, and a
    request the server took is removed here. The Mod settings tab and the Host tab's rules use the folder on this PC
    unchanged. The same loop sends the ban list (`ModderLords/bans.json` in the server's user folder) when it changes.
  - Scheduled restarts run on the machine. `restart.sh` warns players through the console (`modderlords.announce`) at
    10 and 1 minutes, asks the server to stop, and starts it again. It is run by `modderlords-restart@<profile>.service`,
    from a timer whose `OnActiveSec` (hours, less 10 minutes) is a drop-in per profile. The server unit restarts the
    timer when it starts and stops it when it stops, so the hours count from each start. The app's own restart timer is
    off for a Linux server; when the server stops without Stop pressed, the app reconnects once it is running again.
  - `assemble.sh` keeps the server folder it replaces as `servers/<profile>.old`, and that server's launch files, mod
    list and Live Server mark in `/var/lib/modderlords/<profile>/previous`. Both go once the app sees the new one
    serving (`ForgetPrevious`). When the last setup never served, the next one replaces that and leaves the kept folder
    alone, so what is kept is always a server that worked. Nothing is put back by itself.
- **Looking after itself.** The unit has `Restart=on-failure`: a crash is followed by a new start after 15 s, at most 3
  in 15 minutes. Exit codes that are a setup problem (`ServerSessionWatch.SetupExitCodes`) are left out with
  `RestartPreventExitStatus`; a test keeps the two in step. **Launch server** enables the unit, so it starts at boot, and
  **Stop** disables it.
  - `stop.sh` (`ExecStop`) asks the server to stop through its console, so a shutdown of the machine saves the world.
  - Every stop somebody asked for puts the line `[ModderLords] stop requested` in the log, so it does not count as a crash
    whatever code the server ends with. A `stop` typed in the Host console does not add it, and leaves the unit enabled.
  - `finish.sh` (`ExecStopPost`) keeps each run in `logs/runs`: the log (a hard link, so nothing is copied), what ran
    (`run-info.json`, written at each setup) and how it ended. `start.sh` does the same for a run the machine took down.
- **Live Servers** are ModderLords' own test servers ([LIVE-SERVERS.md](LIVE-SERVERS.md)). `remote live` marks one with its
  name and a revision, and asks for the report server's key, which stays on the machine in
  `/etc/modderlords/live/<profile>.json`, readable by root only. No other server has that file, and without it the report
  service does not run, so an ordinary Linux server sends nothing by itself.
  - `modderlords-report@<profile>` runs after each stop and every 2 minutes, on the server's own .NET. It compiles in
    the app's code for reading a log and sending a report, so both judge a run alike.
  - It sends each finished run as the report the app would send, plus the server's name and the revision that ran. After a
    crash or failed start it also sends the logs, once per error and revision. Names, Steam ids and addresses stay in
    them; passwords and keys are removed. What could not be sent is tried again for 2 days.
  - It also sends whether the server is up and how many are playing, never who. The app sends no reports for a Live
    Server, or each run would count twice.
  - `--notice TEXT` is shown to each player as they reach the map: `ModderLords.Compat` reads the file named in
    `MODDERLORDS_JOIN_NOTICE_FILE` when a player's game asks for its away summary, which it does once per join.
  - Coop's terms: a refusal on the box offers the same terms window; the relaunch writes `DS_ACCEPT_EULA` into the
    box's launch environment.
- **Joining.** There is no Steam lobby on Linux, so players join by address (Direct IP). The Share tab's list carries
  it as `ModListFile.ServerAddress` (`HostViewModel.ServerAddressForPlayers`: the machine's address and the join
  port); the share server checks it like every other field, and `SharedListClient` shares again without it when a
  share server from before the field refuses it.

## Inside ModderLords.Compat

The module the server and every player load. It is split in two because of how the game loads modules:

- **`ModderLords.CompatSync.dll`** is the submodule the game loads. It references only the game, never Coop. The game
  checks a submodule's references when it loads, and Coop loads last, so a Coop reference here would fail.
- **`ModderLords.CompatSync.Coop.dll`** holds everything that touches Coop. `CompatSync` loads it by hand once Coop's
  assemblies are present. Before anything uses a Coop type, `CoopProbe` checks every type and member it needs by
  name. If Coop changed, the adapter stays off with a warning instead of crashing the game.

**Join refused over our own module** (`JoinRefusalNotice`, in `CompatSync`, client only): Coop shows its refusal
reason on screen and in a pop-up, and writes it to no log the player's ModderLords reads. The notice listens to the
game's `InformationManager.DisplayMessageInternal` and `OnShowInquiry` events (no patch). When the reason names
`ModderLords.Compat` or a bundled co-op compat module, it writes `ModLogs\ModderLords.update-request-client.json`
with the game's pid and each module's server and client version. ModderLords watches for that file while a game it
started runs (`ClientUpdateRequest`). It asks the game's window to close and kills the game only when that has not
worked after 20 seconds (`GameClose`): Coop writes a crash report for a killed game. Then it reinstalls and restarts
the game, or updates itself and restarts with `--play`, which starts the game once the window is up. When the profile
chose a version of the module itself, it only says so: a restart would load that version again.

Inside the adapter:

- **Character takeover** (`CharacterTakeoverHook`): a single-player save imported with a player chosen has that
  player's id in `<save>.takeover.json` beside it. While Coop's session file does not list them, a launch of that save
  names the file in `MODDERLORDS_CHARACTER_TAKEOVER`, and only then does the server patch anything. Coop removes the
  loaded world's main party before it restores saved players; the hook first moves that party's rosters, items and
  roles into a new lord party of the same hero and adds the player to the loaded session's list, so Coop's own restore
  finds the party by its owner. The server's own `Hero.MainHero` stays that hero, as it does for its template world.

- **Handlers**: Coop finds message handlers by namespace (`Coop.Core.Server.*`, `Coop.Core.Client.*`) and creates them
  when a session starts. Messages are `[ProtoContract]` types, and a message's wire id is a hash of its full type name.
  **Never rename one**: old and new versions would stop talking.
- **The tick**: every 3 seconds, on both sides, each feature does its periodic work. Each step runs on its own, so one
  that fails does not stop the rest.
- **`GameThread.RunSafe`**: network messages arrive on Coop's thread, and anything that touches the campaign is moved
  onto the game's thread first.
- **Start-up setup** (world creation, the headless map setup, installing the standalone compat modules) runs when
  the game sets its first screen. Coop 0.1.7's dedicated server never sets one, so there it runs on the first tick
  instead.

### Settings sync

When a player joins, the server sends the value of every MCM setting it has (toggles, numbers, text, choices). The
player's game applies them in memory for the session, so mod settings match the host's. Changes the host makes
mid-session are sent out again. Players' own settings files are never written.

It also finds settings in mods without MCM: plain `Settings`, `Config` or `Options` classes reached through a static
`Instance`. The **Mod settings** tab is built on the same channel. Edits go to the server, which applies them on its
next tick and saves them where it can. Edits made while the server is stopped become overrides for the next launch.

A mod whose settings are neither MCM nor plain properties can list them itself with a public static class
`HostSettings`: `string[] Keys`, `string[] Describe(string key)` (section, name, description, kind, min, max,
choices, restart), `string Get(string key)` and `string Set(string key, string value)`. Found by reflection and never
referenced, as Host presets are. The mod saves and syncs these itself, so Settings sync leaves them out of what it
sends players. Retinues 2.0 uses it.

**Host presets** ride the same channel. A mod offers them with a public static class `HostPresets` (`string[] Names`,
`string Apply(string name)`), found by reflection and never referenced. The server lists them in `settings.json`; an
apply request naming a preset calls the mod's `Apply` on the game thread and answers with the mod's one-line result.

### Recipes: server-only logic

Many mods do background work: campaign behaviours (map and campaign logic) and mission behaviours (battle and scene
logic). If that runs on every player's PC as well as the server, the world drifts out of step. A **recipe** says, per
mod, which of those should run only on the server.

1. At launch, ModderLords reads each mod's DLLs, without running them (an IL metadata scan), and lists its behaviours.
2. It writes them to `recipes.json` in the `ModderLords.Compat` the server runs.
3. A joining player's game asks the server for the recipe before its campaign loads.
4. `BehaviorGate`, a Harmony prefix, stops those behaviours registering on the player's game. Mission behaviours of a
   gated type are dropped there too.

Menus, screens and visuals stay. Only the world-changing background logic is held back. The verification line in each
side's log proves it: counts above zero on the server, zero on the player's game.

### The player channel

Some things cannot be done by Coop's own sync: a mod's button that has to run on the server as *that* player, a pop-up
only one player should see, a mod's saved data that Coop does not sync. For these the adapter has its own channel.
It was built first for TAOM, and Living Economy and Fourberie reuse it:

- **Actions**: the player's game sends "feature, operation, arguments". The server runs it on its own campaign, as
  that player's hero and party, then answers with the outcome and any data. Everything goes through the game's normal
  logic on the server, so Coop syncs the results to everyone.
- **Notices**: messages the server's mod shows while acting for a player are forwarded to that player's screen.
- **State mirror**: a mod's own saved records (a TAOM refuge, Living Economy's books) are sent to players when they
  join and again when they change, so their menus show the right numbers.
- **Relay**: some vanilla actions that Coop does not carry are captured on the player's game and replayed on the
  server.

### A player who makes a character on a running server

Mods often set a player up when a campaign starts or a character is made: Retinues unlocks the clan's troops on the
game's OnCharacterCreationIsOver event, others give starting items or flags, or loop over clans at session launch. On a
Coop server all of that ran when the server made or loaded its world, before the player's hero existed. A joining
player's own game makes their character in a campaign it then throws away (it loads the server's save next), and the
server only adds the finished hero. So that setup never reached anyone who joined a running server, whatever the
host's settings said.

Nothing is rerun by default. Replaying those events for the new player is not safe: a listener may assume a
brand-new campaign (Retinues' doctrines listener resets every clan's doctrines), hand out gold twice or spawn world
parties again. So a mod declares named steps, each for one player's hero and clan only. `NewPlayerSetup` (server)
looks for a public static class named `CoopPlayerSetup` in every mod's assemblies, found by reflection and never
referenced, as `HostSettings` is: `string[] Steps` (a static property or field) and `string Run(string step, string
heroId)`.

- A step runs for a player hero that did not exist when the campaign loaded, once it has a clan and a party. A hero
  from the save (a rejoin, a restarted server, a taken-over single-player hero) never gets one.
- It runs as that player (the player channel's `PlayerScope`: `Hero.MainHero`, `Clan.PlayerClan` and
  `MobileParty.MainParty` are theirs for the call), so a mod's single-player setup code works unchanged. It must touch
  that hero and clan only, never the whole world.
- Each run, a failed one included, is recorded once per step and hero in a ledger per campaign
  (`ModderLords\new-player-setup\<campaign id>.tsv` in the server's Bannerlord user folder), so a rejoin, a reload or a
  restart never runs it again. Runs recorded at a campaign time later than the loaded save are forgotten: the host went
  back to an older save, which never had them.
- The server log says `new player setup:` with each step run, its hero and clan and the mod's answer, and names the
  mods' OnCharacterCreationIsOver listeners that were not run, so a mod that needs a step shows up there.

A mod counts as one when its assembly was loaded from a module folder that is not the game's, an official one,
Coop's or a shared library's.

ModderLords' own per-mod support can declare a step the same way for a mod that offers none
(`NewPlayerSetup.Declare(module, step, run)`); none does yet. An audit on 2026-12-20 of every supported mod's
campaign-start listeners found no setup a late joiner misses that ModderLords does not already cover (TAOM's
character-creation package comes from the TAOM layer's join grant).

### Per-mod support

On top of that channel each supported mod has its own layer:

- **TAOM**: world creation for TAOM's map, a joining player's culture, race and career applied on the server, careers,
  special resources, the refuge, field camps and commissions, supply lines, siege defence, and the party components
  TAOM adds. A supply caravan's route is the straight line to the player: TAOM's map pathfinding with region switch
  costs crashes the server natively, so it is never called. Orders whose owner is offline wait for them.
- **Living Economy**: the economy runs only on the server, and each player's actions and treaties run there as that
  player, with the state mirrored back. All of it lives in the standalone module `coop-compat/BetterEconomyCoopCompat`,
  messages included: its records and players' clicks can't travel any other way, so it has its own versioned messages
  in a separate Coop adapter DLL (`BetterEconomy.CoopCompat.Coop.dll`), and a player's game starts relaying only after
  the server accepts its hello. It says hello for every campaign it gets ready, so a player who leaves and joins again
  without restarting the game is accepted again from the new connection. When the module is loaded, ModderLords.Compat's own Living Economy layer stays off.
  Settings sync still carries Living Economy's settings from the host.
- **Fourberie**: each player's books, crimes, prompts and effects run on the server as that player and are mirrored
  back to them. Crime ratings are Coop's own, kept per player; Fourberie's part of the daily change comes from that
  player's book. Whether players may act against each other (`FourberieCoopSettings`, off by default, registered through
  `StaticSettingsSource.Own`) is decided in `FbPvp` from the server's own value: when a scheme is reported or comes due,
  when a contract is offered, when reported gold, kills, captures, alleys, destroyed parties and lowered town numbers are
  replayed, and when Coop is asked to free a prisoner.
- **Bellum Civile**: Peace Parley is replaced by Coop's peace vote, and a treaty for a player's realm becomes a vote.
  Votes Bellum adds reach players, and kingdoms players rule stay in step. A player's clan, a minor faction to the game,
  counts as a noble house in Bellum's code, and a fief their realm takes is deliberated before its vote. Bellum asks the
  player, not its AI, for a side in a claim feud, a vote for a sovereign, terms to end a civil war, and judgment on the
  defeated; from 1.5.9 also for an ultimatum or feud petition of their own, fiefs demanded back, and a prisoner exchange.
  The court of a realm a player rules runs on the server as that player (`CourtRulers`), and a verdict of treason, a
  hostage's fate or another player's demand for a title is put to the player (`Verdicts`). The clan screen on a player's PC refuses a
  companion Bellum would relieve of command, ahead of Coop's own patch (`PartyLeaders`). Its news is offered to each
  connected player as that player (`News`), and heirs follow its law, with a regent for a child (`Regencies`).
  Realms and houses it tells apart by their ids are known by those ids, though Coop gives them others (`RealmIds`).
  Ticks and vote types that newer Bellum versions add are read from its code when the module installs. The parley, voted peace, treaty vote,
  kingdom founding and thread-safety fixes live in the standalone module `coop-compat/BellumCivileCoopCompat`, built
  to the community Coop Compat repo's rules: no dependency on ModderLords, Coop read by reflection, no messages of its
  own. When it is loaded, ModderLords.Compat leaves its own copy of those patches off (`StandaloneBellum`) and plugs
  its chat notices and the vote deadline into the module's `Hooks` class. Bellum's player actions and prompts stay in
  ModderLords.Compat, since they need the operation plan below.
- **The mod off the server, its module on it** (Client only or Client optional): `LaunchSession.CompanionWithoutMod` adds
  a launch warning for each standalone module, since Coop's module list matches and only the registered types differ.

General co-op fixes that are not tied to one mod live here too:

- **Kingdom decisions** of a mod's own type reach players. Coop's converter only knows vanilla's types.
- **Encounter menus** wait until the server's battle has reached the player, so a click is not lost.
- **The load-menu guard** stops a saved town menu crashing a game that loads with no town.
- **Field battles** skip scenes that would crash players' graphics.
- **The inventory exchange event** is raised in co-op too, so the quests and mods that listen for it work. Coop 0.1.7
  and later finish the inventory screen's Done themselves (the player's game gets the server's rosters and raises the
  event), so there this patch stands down, and so does putting a town stash back after Done. Doing either again doubled
  stashes and counted delivery quests twice.
- **Client optional mods** are left out of Coop's join check.
- **Offline freeze** and **player kingdom protection** back the Host tab's gameplay rules.
- **Offline aging** (`OfflineAging`, server only) backs **Stop aging while offline**. The game works a hero's age out
  from the birthday (now minus `BirthDay`), so the server moves the birthday of each held hero forward by the time
  that passed, with the game's own `Hero.SetBirthDay`, which Coop sends to every player. The shift is collected and
  applied once a game day, before every save (`OnBeforeSaveEvent`), and at once when a hero stops being held, so
  neither a returning player nor a restart loses an hour. It saves nothing of its own. A player's hero is held by that
  player's connection alone; the others a scope adds are never players' heroes, and age while they are in an online
  player's scope, govern, or are in a party other than the offline player's own (which Coop takes off the map).
- **Away summary** (`AwaySummary`) backs **Show returning players what happened while they were away**. The server
  listens to campaign events (settlement owner changed, war, peace, kingdom decision, clan changed kingdom, ruling
  clan, hero killed, birth, marriage, prisoner taken and released, siege started, village looted, party destroyed) and
  writes a line for every offline player the event concerns. Lines are kept per Coop controller id in
  `ModderLords\away\<campaign id>.json` under the server's user folder, so a restart keeps them; a player offline when
  the server starts counts as away from then. When a player's game reaches the map (`CampaignReady`) it sends
  `NetworkRequestAwaySummary`; the server answers with `NetworkAwaySummary` (days away and the lines, newest first),
  the game shows the vanilla text pop-up (its text scrolls above a fixed OK button) once the map state is up, then
  sends `NetworkAwaySummaryShown` and the server forgets the lines. A summary with no lines is sent too, once the
  player was away at least a game day; a shorter one is forgotten when asked for, and one never asked for is
  forgotten 10 minutes after the player is back, so it never dates their next absence.

### Admin commands

The Characters tab, the Host tab's time buttons and announcements work through the server's console:

1. The app writes `modderlords.<command> <request id> <arguments>` to the server process's input.
2. The command runs on the server's game thread.
3. The server answers with an `@ML@` line of JSON, which the app reads from the output.
4. Coop's own sync carries the result (a new skill value, a marriage) to every player.

Where Coop misses something, such as a revived hero's rebuilt skills, or a child left in an old parent's list, the
server sends it to players itself.

A level edit is one such case. Coop 0.1.7 syncs a hero's level only when the game's own methods change it, so the
editor's write goes through Coop's own sync for that field rather than setting it directly.

`@DS@` lines report player events: joining, loading, creating a character, on the map. These drive the Characters
list, pause-on-join and the Performance tab's player count.

## Operation contracts

Some support goes further than recipes: running a mod's player actions on the server, or answering its prompts for a
player. Bellum Civile's player actions are the main case. These **operation contracts** are deliberately strict:

- A contract ships compiled, and only for the exact binaries it was tested against. It activates only if the
  installed mod's files match its fingerprints, and it has passed offline and in-game validation.
- At launch, the app writes an **operation plan**: which contracts are active, the module order, and the hashes of
  the files loaded. The server and each player's game check the plan against what they actually loaded. Any
  difference turns the contract off, with the reason in the log.
- **Automatic validated contracts** on the Mods tab turns them all off.
- The Compat tooltip sums up each contract for a mod (`ContractCoverage`): its provider, whether the provider is
  installed, and whether a strictly pinned file differs from the copy on this PC. It reads only those files; the launch
  still decides with the full plan.
- **Analyze operations…** on the Mods tab shows the analysis behind them, for whoever writes a contract. It is there
  only with **Experimental compatibility** on; a launch runs the analysis by itself when a contract applies.

This is why parts of Bellum's support need ModderLords' launcher: the plan is what proves both sides run the same
thing.

## The compatibility database

The **Compat** column comes from `compat-db.json`: per mod, a verdict (Works, Needs recipe, Broken), the versions it
was tested with, notes, and the defaults ModderLords should use (role, server-only logic, folders to keep off the
server or the game). A mod new to a profile takes those defaults; mods already in it are never changed.

- **Bundled**: shipped with each release.
- **Downloaded**: the latest copy from GitHub, fetched quietly at start. It is used only if it checks out and is newer.
- **Yours**: your own records, laid over the bundled ones field by field.
- **Submit…** turns a working setup into a GitHub issue for the maintainer. A server you hosted with the mod, where a
  player reached the map, counts as proof that it works. The record is sent to the intake worker
  (`worker/compat-intake`) and needs no GitHub account; if sending fails, a prefilled GitHub form opens.

The **Supported mods** tab is separate: written descriptions of how each mod is supported, embedded in the app.

### The automatic verdict

A mod with no record gets a verdict of its own (`AutoCompat`, source `Auto`), worked out on the Mods tab's background
scan. It is never stored and never shown over a record (`CompatBadge.WithAuto`). It reads signals that already exist:

1. `DiscoveredModule.HasCode`. A data-only mod skips the code checks.
2. The crash counts (`CrashStats.ForMod`). A note for this version keeps the mod Unknown.
3. The manifest: client-only tags (`HasHeadlessExclusions`), and server submodule classes its DLLs lack
   (`OverlayPlanner.MissingServerSubmoduleClasses`, the check that makes a launch fall back to Client only).
4. `AssemblyScan`'s `ServerVerdict`. Only `ServerSafe` passes; `Guarded`, `NeedsReview` (UI, StoryMode or desktop
   framework references) and an unscanned mod stay Unknown.
5. The authority classifier (`AuthorityScan.Classify`, against the installed Coop's `GameInterface.dll`), run last and
   only for code mods that passed 1-4. Any entry point in `ActionNeeded` (ServerOnly, NeedsStateSync, NeedsRelay,
   PlayerStateUnsynced, LeakingPostfix, Review) keeps the mod Unknown. Without Coop it is not run, and the mod stays
   Unknown with that reason.

"Likely works" is `CompatVerdict.Unknown` with `Source = Auto`: nothing downstream that reads a record's verdict (the
role a launch trusts, `VouchedForRunning`) treats it as tested.

### Automatic server folder exclusions

`OverlayPlanner.RequestedExclusions` decides the "Client only" list for each mod: the profile's list when it has one
(an empty one included), else the compat record's (a record with an empty list included), else, for a **data-only**
mod only, `ServerFolderExclusions.AutoForDataOnly`: its top-level folders named in `RenderOnlyFolders`. The list
comes from the Coop dedicated server's own `engine\Modules\Native` (measured 2026-12-12), which keeps `Atmospheres`,
`DsAssetPackages`, `ModuleData`, `ModuleSounds`, `NavMeshPrefabs`, `Prefabs`, `SceneObj` and `Sounds`, and lacks the
client's `EmAssetPackages`, `GUI`, `Music`, `SceneEditData`, `TileSets` and `Videos`. `Shaders` (render-only) and
`AssetSources`/`RuntimeDataCache` (editor sources and cache) are added. `DsAssetPackages` is kept on purpose: it is the
pack built for dedicated servers. `AssetPackages` and unpacked `Assets` were already never shown
(`NeverShownToServer`), and `HeadlessAssetProjection` still supplies a projected `DsAssetPackages` where it is used.
Code mods get no automatic list: their code may read their own folders.

The launch log marks the list with `(automatic: …)`. The folders dialog starts from it as it would from a record's, and
Submit… writes it into the record it sends, so a record built from a hosted session keeps leaving out what that
session left out.

## Verified profiles

`verified-profiles.json` lists mod sets by id, version and Workshop id, each with its verifications (who checked it,
when, and which tests passed). It is bundled and fetched between releases the same way as the compatibility database,
through the shared `RemoteDataFile`. A downloaded copy is refused if it lists far fewer profiles than the bundled one
or is older than it. A profile with no verifications is a draft, which only development builds list.

- **Using one** writes a normal profile file tied to the entry (`VerifiedId`), with this PC's game folder, so
  launching works as for any profile. Saving a change to its mods saves a copy of your own instead.
- **Each mod is compared** with the version the entry names: matches, a different version, or missing.
- **The maintainer's own mods** can carry a GitHub release: repository (only `PlueRyvius` ones are accepted), tag,
  zip and the zip's SHA-256. When the Workshop does not serve that version, **Get missing mods…** downloads the zip,
  refuses it unless the hash matches, checks the mod's id and version inside, and unpacks it whole into
  ModderLords' mod store, `<store>\<Id>\<version>\<Id>`. The profile pins that folder. The game's Modules folder and
  the Workshop folder are never written. [PROFILE-MANAGER.md](PROFILE-MANAGER.md) has the design.
- **The mod store** is a `Mods` folder beside ModderLords.exe, so deleting the app's folder takes its mods with it.
  When that folder cannot be written (ModderLords in Program Files) or sits inside OneDrive (synced placeholders and
  sync locks stop the game loading DLLs), the store is `%LOCALAPPDATA%\ModderLords\mods`, where every copy lived
  before 1.15. Copies there are still read either way.

## Live Servers in the app

The list is `live-servers.json`, bundled (empty when no server runs) and fetched through the shared `RemoteDataFile`. A
**Live Server is a verified profile with an address**: `LiveServer` derives from `VerifiedProfile`, and the same code
compares, fetches, writes the profile and keeps its mods unchanged. [LIVE-SERVERS.md](LIVE-SERVERS.md) has the design.

- **An entry** has the server's id, name, address, whether it has War Sails or a password, when its world was started, a
  revision with its date, changes and things to try, and its mods in load order. A mod says where it comes from:
  `gitHub`, `workshopId`, or `page` (Nexus only). A compat module takes only a version; `compat-releases.json` is what
  vouches for it.
- **An empty list is accepted**, which is how the only server is taken down. A server never goes back a revision from the
  bundled file.
- **The profile** has `VerifiedId` `live:<id>` and `LiveRevision`. Every mod but the compat modules is pinned to the folder
  that was compared, and the compat versions are the profile's own **Compat files** choice. What the open profile hosts
  is not copied into it.
- **GitHub before the Workshop.** A Live Server's mod with a pinned release is downloaded from there even when the Workshop
  has the same version: Steam gives out only its newest, which strands players when it moves ahead of the server.
- **Builds that share a version.** When a mod's GitHub tag is more than its version (`v2.0.0.16-coop.10-pre` for v2.0.0.16,
  `VerifiedMod.NamesABuild`), only the copy downloaded from that release counts, kept in a folder named after the tag.
  Other mods go by version, from wherever the copy came. On the host's side `run-info.json` has a fingerprint of each mod
  (`Builds`), so Update server sees a new build of the same version as a change. In the **Mods** tab each such copy in the
  store is a row of its own (`DownloadedMods.BuildOf`, `ModuleCopies.Distinct`) once the profile names the mod. They are
  added after `ModuleSelector.Pick`, so having one never changes which copy loads.
- **The game joins by itself.** `JoinOnLaunch` (Core) adds `/modderlords-join host:port name` to the game's command line
  for every launch of a listed Live Server's profile. `JoinOnLaunch` in ModderLords.Compat reads it, waits until the
  main menu has had no question open for 1.5 s, and publishes Coop's `AttemptJoin`, the message Coop's own Direct IP
  button sends. It joins once per game; a main menu entry does it again. Coop's `/autoconnect` is not used, because it
  rewrites `engine_config.txt`.
- **Launch client** plans a Live Server's profile as a player's, also on a PC that has the dedicated server installed.
- **Looking again** happens when the tab opens, on **Get ready to join**, on **Join** and before the game starts,
  where a network that hangs is given up after 10 seconds.
- **Trying a server before it is listed:** name a list of your own in the environment variable `MODDERLORDS_LIVE_SERVERS`. It is
  read in place of the bundled and downloaded ones.

## The support report

**I have a problem…** first runs the crash triage (`Core/Support/CrashTriage.cs`) on this PC's logs: the newest game
log (`rgl_log_<pid>.txt`, one per game process) marks when the last session started, and only logs written since
then are read, so an old error is not blamed. It parses .NET exceptions, collapses repeats, and blames the first one
whose stack has a mod's own code in it, matched by the DLL names in the mods' `SubModule.xml`; the engine's
`OnSubModuleLoad failed for` line, which has no stack, is matched by the DLL it names; libraries that run
other mods' code (Harmony, ButterLib, UIExtenderEx, MCM, Coop) are blamed only when no other mod is in the trace. The
result goes into the bundle as `triage.txt`, and the player's own words from **Describe what happened** as
`description.txt` (trimmed to 4,000 characters, redacted like the rest). `server-session.txt` links a player's bundle
to the host's (`Core/Support/LobbyLink.cs`): Coop logs `Steam lobby N created` on the server and `Joined session Steam
lobby N` in the player's game, and each side writes `hosted:` / `joined:` with the first 12 hex digits of SHA-256 of
the lobby id, never the id. A lobby lasts one server run; joins by address log none. `ModderLords.Cli triage BUNDLE.zip` runs the same on a bundle someone
sent. The bundle itself gathers the launch plan, profile, module list and the recent logs that matter from the launcher,
server, game, Coop, crash folder and mods. It redacts them: folder paths, user and PC names, passwords and keys, IP
addresses and Steam ids. It packs a zip with a manifest of every file and its hash. A save is only added if you pick
one, and goes in a second zip. Nothing is uploaded unless you say so: you attach the zip to the GitHub form yourself,
or press **Send to ModderLords**, which builds the same zip without a save, held under 10 MB, and posts it to the
worker's `POST /reports/bundles` (`SupportUpload`, `ServerReportClient.UploadBundleAsync`). The worker keeps it in R2
for 30 days, where only the maintainer can read it, and answers with an id to quote in an issue. It also tells the
maintainer's Discord channel the id, host or player, the ModderLords version and when it was sent, never what was
written. That time is kept with the zip; a crash report's logs keep only the day, like the report. The crash banner's
**Send the logs** uploads the same zip for one crash report (below).

**The profile change log** (`Core/Profiles/ProfileChangeLog.cs`, `logs\profile-changes.jsonl`) says what changed a
profile's mods. Every `ProfileStore.Save` is compared with the file it replaces, and a line names each mod whose role,
tick or other setting changed, from what to what, and the code that saved. Opening a profile writes its ticked mods and
their roles; the Role drop-down and adding dropped mods write a line of their own, saved or not. `OtherWriter` marks a
file that something else changed since this process last read or wrote it, such as a second copy of ModderLords. Profiles
are short codes rather than names, and settings other than the mods' are named without values. Lines of kind `did` give
the order of events: launching and stopping the server, starting the game, loading an older version of a save,
importing a save or a mod list, renaming, copying, deleting or restoring a profile, editing, removing or importing compat
records, and updating ModderLords (`ProfileChangeLog.Did`). Their
save codes match the launch history's. The save to host gets a line as soon as it changes (`SaveChosen`), with the old
and new codes and whether the list, the name box (once, on leaving it) or ModderLords chose it. Settings kept outside the
profile, which are the gameplay settings, a mod's own and the Host tab's options, are named when saved or cleared, never
with values (`SettingsChanged`). It starts afresh past
256 KB, the old file kept as `profile-changes.old.jsonl`, and the bundle carries both beside the decision record.

**The list of saves** (`Coop/Saves/SaveListReport.cs`, `saves.json` in the bundle) has every save in the server's folder
under the same codes: last written, size, campaign day, whether it is the selected one, whether its header can be read
(the Saves tab leaves out one that can't), and its backups. A save with only backups left is listed too. For a server on
another machine it says so, since these are this PC's saves.

**The launch history** (`Core/Support/LaunchHistory.cs`, `logs\launch-history.json`) keeps the last 50 server and game
launches, because launch logs are large and a report carries only the newest few. An entry holds the versions, each mod
in load order with its version, role and a fingerprint of its files (Workshop updates often keep the version), and the
settings that decide how mods run. It is written when the launch starts and updated as the server comes up, a player
reaches the map ("player entered the campaign", which Coop's server prints by itself), a join is refused and the run
ends, so an entry with no end means ModderLords or the PC went down first. The last launch that worked is kept for each
save however old it is. `LaunchComparison` lists what differs between the newest launch and the last one that worked for
the same save, or else the same profile (`launch-changes.txt` in the bundle, which the dashboard shows too). A hosted launch worked when a player reached the map and it did not crash; a player's game when
it ran five minutes and closed normally. Saves and profiles are short codes, and no player is named. The bundle carries it.

**The decision record** (`Core/Support/DecisionRecord.cs`). Choices that change what someone sees or gets are recorded
where they are made: an option shown or hidden, a launch, join or Create allowed or refused, a mod included, left
out or given a smaller role, a copy picked among several, a setting added or changed. Each has a key, such as
`host.newWorld.warSails` or `server.mod.<id>`, plus an outcome, a reason written for the player, and the values the
choice was based on. Recording the same outcome again changes nothing. The app keeps the latest outcome per key and
the last 300 changes, and appends each change to `logs\decisions.jsonl` (started afresh past 512 KB, the old one kept
as `decisions.old.jsonl`). The bundle carries `decisions.json` (this run's latest and changes) and both files. Most
choices are recorded at a few places they all pass through:
- `LaunchSession.Prepare`, through `LaunchDecisions`: the launch allowed or refused, its warnings, and each ticked mod's
  fate on the server;
- the server package picker (`server.package`);
- `Preflight` (`server.preflight`);
- `ModConfig.AddMissing` (`server.gameplaySettings.added`);
- `JoinRefusalWatch` (`server.join`): every refusal, including ones where the mod lists match and wordings ModderLords
  does not know. Only differences in the lists are sent as a join-refused report;
- `ModuleSelector` (`server.copy.<id>` / `client.copy.<id>`);
- `ClientLaunchSession` (`client.game`, `client.baseModules`, `client.coop`);
- `ClientManifest.CompareWithLauncherData` (`client.matchesServer`).

A few UI choices record themselves too (the War Sails box, **Create**, the Linux server choice, the experimental
columns, Coop's terms, the War Sails save check). `configuration/server.json` describes the server package that
would run: its Coop and game versions, its stock modules, and whether it can run War Sails. The worker's summary of
an uploaded bundle (`bundle-summary.js`) keeps the server's Coop version and the record's notable outcomes, meaning
anything not in `DecisionRecord.NormalOutcomes` (the two lists are tested to match). The report dashboard shows them
under **ModderLords chose**. New code that hides or refuses something should record it the same way. Our code running
inside the game still reports through its own logs (`ModLogs`), which the bundle already carries.

The app shows the same record to the player. `Controls/WhyLink` is a **Why?** link that takes one or more keys and
shows only while the newest of them is notable. Its tooltip and click show the reason, and it follows
`DecisionRecord.Changed`. It sits beside the status line (launch, preflight, server package, War Sails save, Coop's
terms, joins, the client's game and Coop, the launcher check) and in a narrow Mods tab column (`server.mod.<id>`,
`server.copy.<id>`, `client.copy.<id>`). **I have a problem…** lists every notable choice under **What ModderLords
chose for you** (`ChoseItem`), with a plain name for each key. Reasons are recorded in English; a fixed reason
translates through `Loc` like any other text, and one with values filled in stays English.

## The in-game test harness

CI has no game, so behaviour in a real game is checked by the **Tests** tab, or `ModderLords.Cli test`. It starts a
player's game in test mode (and, for Coop, the server too), and a small agent inside `ModderLords.Compat` runs a
suite's steps on each side (give an item, enter a town, use the stash, compare both sides).

- **Test modules** group suites by area (the stash, server-to-player sync, perks, worlds made by code, Retinues).
  Each is a folder of suites embedded in ModderLords; a module whose steps call a mod's own code adds a step DLL
  (`ModderLords.Tests.<Mod>.dll`). A mod's own module can be added the same way
  ([WRITING-TEST-MODULES.md](WRITING-TEST-MODULES.md)).
- **The core checks** always run and change nothing: every mod that loaded also started, each game loaded the mod
  copies ModderLords picked (by fingerprint), no mod showed an error on screen, and in Coop a player's hero reads the
  same on both sides.
- **Single player** runs leave Coop out and make a world by code; **Coop** runs need a test world, so a real campaign
  is never changed. A profile whose world ModderLords generates has one of its own, generated once and copied fresh
  for every run.
- **Before launching**, every DLL the launch loads is read (metadata only) and each call into the game is checked
  against the installed version. The same check gives the Coop and game version banner.
- **Crashes** end a run at once. The crash prompt is answered No; the logs, and the server's own .NET dump, are kept
  in the run folder.
- **Mod releases**: `--package` checks a mod's zip and tests the unpacked copy; upgrade worlds kept from a mod's
  released versions check that old saves still load.
- **Suites share a world where they can.** Coop suites of one module run one after another on the same world, up to 8
  to a launch; between them, options a suite changed are put back. One that fails there runs again alone in a fresh
  world, and that result counts; the run names it at the end. A suite marked `"world": "first"` starts one of the
  shared worlds, and the suites that do not mind follow it. A suite that needs a fresh world (a new player, two
  players, saving) restarts the server on a fresh copy, and the player's game, still open, goes back to the main menu
  and joins again. A suite can set the server's join port (`"joinPort"`), and then has a game of its own too, since a
  game joins only the address it was started with. `--fresh-worlds` gives every suite its own.
- **The test player's character is made once.** The world saved with it is kept between runs, and used while the game,
  the mods' versions and the world are the same; `--new-hero` makes a new one.
- **More than one player**: a Coop suite that names `client:2` (or higher) starts that many players' games on one PC.
  So they join as separate players, each extra game reports its own Coop player id. That patch is installed only when
  the test switch names client:2 or higher; normal play and hosting never install it.
- **Filming**: a suite can record the game window to an MP4 (with ffmpeg, which ModderLords does not ship) and frame
  the shot: gear on the hero, the hero unhurt, a camera that orbits the hero in a battle. The clip, and a contact
  sheet of stills, go in the run folder's evidence (the `video` module).

Each run leaves a report, evidence and each side's logs in a run folder; the newest 50 are kept, and a crash dump
for a week. Each suite's result is also added to a results history (`tests\history.jsonl`, `Core/Testing/TestHistory.cs`),
one line per suite with its module, the game and Coop versions and the version of each mod it requires. That file is
never pruned, and its folder can be a share several PCs write to (`test --history-dir`, or
`MODDERLORDS_TEST_HISTORY_DIR`). Test mode is off unless the launch switches
it on. [INGAME-TEST-HARNESS.md](INGAME-TEST-HARNESS.md) has the details.

## Crash and desync reports

`ServerSessionWatch` (`ModderLords.Core/Reports`) reads every line the hosted server prints. When the engine exits,
it decides whether the run is worth a report: an error exit after SERVING is a crash, one before it a failed start,
and a run that ended cleanly (or by the host's Stop) but logged an exception with a stack trace while serving is a
desync, since Coop's server prints nothing of its own when worlds drift apart. An exception logged as a warning or
below (caught, and the server went on) and a failed web call (the host's internet) do not count. Setup exits (Coop's terms, a modified
Coop, War Sails settings, a creation pass stopping itself) are skipped. The report keeps the exception's type and up to five method
names, cut down to identifier characters so no path or message survives, plus the mod list in load order and the
versions. A mod that throws while loading ends the engine before the console shows anything, so a failed start's
exception type comes from the engine's own log (below) when it has one; its message and DLL are not sent. A run that served and ended without any of these is a clean session, sent with how long it ran and the most
players it had at once (from the Coop adapter's perf lines, when Settings sync is on); clean sessions are what turn
the other counts into rates. `HostViewModel` sends it in the background to the worker's `POST /reports`
(`worker/compat-intake/src/reports.js`) unless the Server tab's checkbox (`UiState.SendServerReports`) is off. The
worker refuses any field it does not know, stores no IP or sender hash, counts clean sessions per day, mod set and
versions rather than storing each, and answers `GET /reports/summary` with counts per mod and version, per error and
per mod set, each with its reports per clean session.

**A mod that fails to load.** The engine's last line is then `OnSubModuleLoad failed for <submodule> (<dll>):
<exception>: <message>`, only in `C:\ProgramData\Mount and Blade II Bannerlord\logs\rgl_log_<pid>.txt`.
`SubModuleLoadFailure` (`Core/Support`) reads it for the server's process id, skipping a log older than the run, and
finds the mod by the DLL names in the manifests (many mods share the submodule name "Bannerlord Module Loader", so the
name is no help). `ServerLoadFailure` (`ModderLords.Coop/Launch`) words it for the host and decides whether to
suggest Client only: not for the game's, Coop's or our own modules, nor for TAOM's. The Host tab, `WorldCreationRun` (so
the test harness too) and `ModderLords.Cli launch` use it. A world creation
whose engine died is reported as a failed start (`HostViewModel.ReportCreation`, from `WorldCreationFailedException`);
one stopped at the time limit or by the host, or that ended itself with a setup exit code, is not. The CLI and
harness send nothing.

Two kinds come from the player's side. **Play** and **Launch client** hand the started game to
`MainViewModel.WatchGame`, which waits for it to exit off the UI thread and asks `GameSessionReport` whether it
crashed: the engine's watchdog wrote "Crash occurred" in `watchdog_log_<pid>.txt`, or the exit code is an exception
(0xC......., 0xE0434352; not Ctrl+C or a killed process). The reason is the exception the watchdog names
(`CrashWatch.ExceptionName`), the signature the last exception with frames in `rgl_log_<pid>.txt`, scrubbed by the
same `ServerSessionWatch`. In Host mode it goes through `HostViewModel.SendReport`, so the Console says so and the
logs banner asks. And while the server runs, `JoinRefusalWatch` reads Coop's "Join validation denied ...
ModuleValidation" warning and keeps only the module ids with the server's and the player's versions (never the peer
or its address); `ReportJoinRefused` sends each distinct set of differences once, at most five a launch. The player's
own ModderLords cannot see that refusal: Coop's client shows it on screen but does not log it.

For a crash, failed start or game crash the worker answers with a random id, and a banner asks the host whether to send the logs
for that crash too. Only on **Send the logs** does the app build the support zip (below) and post it to
`POST /reports/<id>/bundle`; **No** sends nothing more. The worker takes one zip per id, within two days of the report,
up to 10 MB, keeps it in the R2 bucket `BUNDLES` for 30 days, and lets only the maintainer list or download it
(`ADMIN_TOKEN`).

The counts come back to hosts as advisory notes. The worker's `GET /reports/public` gives the past 7 days of server
crashes and failed starts per mod version (distinct mod sets, crashes, clean sessions, rate and the first method of the
error seen most) and per mod-set hash, cached at the edge for an hour. `CrashStatsCache` (`ModderLords.Core/Reports`)
fetches it after the window has drawn when its copy in `crash-stats.json` is over 6 hours old, refuses anything over
512 KB or not shaped like the answer, keeps the last good copy, and drops one over a week old; it never throws.
`CrashStats` decides what is worth a note: a mod version that crashed in 3 or more mod sets, a mod set that crashed
twice or more, and in either case not when 10 or more clean sessions show a rate no worse than 1.5 times everyone's
(which keeps Harmony and the like, present in every crashed set, out). In Host mode `MainViewModel.ApplyCrashNotes`
puts the mod notes on the rows' Notes column, and each preview hashes the planned server mod list exactly as a
report would (`CrashStats.ModSetHash` over `ServerReportScrubber.Mods`) for the note above the list. Nothing reads
the notes at launch.

## Releases and updates

`scripts/package-release.ps1` builds the self-contained app, the hook, both in-game modules, the standalone co-op compat
modules, test modules' step DLLs, the compatibility and verified-profiles databases and the list of compat releases into one zip. It refuses to package if the version numbers disagree, or if the code of a module players install changed without a version
bump. That bump is what makes installed launchers update players' copies. The app checks GitHub's latest release at
start, downloads the zip on request, checks its SHA-256 against GitHub's digest, and swaps itself in place, keeping
the old files in `.previous`. [RELEASING.md](RELEASING.md) has the steps.

### Compat files on their own

The modules players install (`ModderLords.Compat`, `BellumCivile.CoopCompat`, `BetterEconomy.CoopCompat`) can also be
released one at a time, in the PlueRyvius/ModderLords-Compat repository. `compat-releases.json` lists each release: version,
file, SHA-256, the ModderLords versions it works with, and whether it is a test build or withdrawn. It is bundled and
fetched between releases like the compatibility database. A downloaded list is refused if it drops a release this
ModderLords already knows, changes its SHA-256, or takes back a withdrawal.

- **Choosing:** **Compat files** on the Server tab, or `ModderLords.Cli compat list`, `compat get` and `compat use`. The Live
  Servers tab comes later ([LIVE-SERVERS.md](LIVE-SERVERS.md)).
- **Where they are kept:** `%LOCALAPPDATA%\ModderLords\compat-releases\<Id>\<version>\<Id>`, apart from the mod store. A
  file that does not match its listed SHA-256 is refused, also one given by hand.
- **A profile chooses a version**, or `newest`, in `CompatVersions`. With no choice, it uses the copy that came with
  ModderLords. `CompatReleaseStore.DownloadChosenAsync` gets what is missing before each launch. A chosen version that is
  still not on this PC, or does not work with this ModderLords, stops the launch: another version in its place would get
  players refused without a reason they can see. A withdrawn one still starts, with a warning. `newest` never stops it: it
  falls back to the newest one here.
- **A refused join** (`ClientUpdateRequest.Switch`) sets the player's choice to the server's version, when it is listed
  and works with this ModderLords. A choice that already equals the server's version is not tried again, so the game
  cannot restart in a loop.
- **Older than the save:** `LaunchSession.OlderThanSave` compares the versions the game wrote in the save's header with the
  ones the launch would use.
- **The game** loads the chosen folder through its private view, so the copy in the game's Modules folder, which every
  profile shares, stays as it is. **Launch client** uses the versions the server runs.
- **The server** runs its own copy, `%LOCALAPPDATA%\ModderLords\compat-host\<profile>\ModderLords.Compat`, because
  `recipes.json` is written beside the module. In the shared folder, this PC's game would read one server's recipe while
  playing on another.

**Coop itself** is offered the same way (`CoopInstaller` and `CoopPackageDownloader` in Core). The app reads the
latest release of Bannerlord-Coop-Team/BannerlordCoop on GitHub and its `manifest.json`, which names the client zip
and the dedicated server's `.7z` with their sizes and SHA-256. Each file is downloaded with resume, checked against that hash, and
installed: the client first, after checking it fits the installed game, then the server, unpacked with SharpCompress
into a staging folder and renamed into place. Workshop folders are never written, and a `CoopNightly` only when the
user drops a nightly package on the window.
`coop-installs.json` records the servers it installed so other profiles and the CLI find them.

## Ground rules

- **Never copy code** from Bannerlord Coop or HexTool. Both are source-available only. ModderLords runs Coop's
  official binaries and talks to them through their public types.
- **Never edit a mod, a save or the server package**, apart from the one distance cache file. Everything else is
  links, overlays and private copies under `%LOCALAPPDATA%\ModderLords`.
- **Fail safe**: a missing type, member or patch target is logged and skipped. It must never crash the game.
