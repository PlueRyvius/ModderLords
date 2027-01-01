# In-game test harness

**Adding tests? Start with `docs/WRITING-TEST-MODULES.md`**: what a step can reach, the run loop and how to make a
test module. This file is the design and its decisions.

Status: **v1 built 2026-11-06 and run in game; v2 designed 2026-11-07, not built.** The v1 decisions are below,
then the v2 design, then how v1 runs and how to write a step.

## Why

Coop 0.1.7 started finishing the inventory screen's Done itself. Our `InventoryExchangeEvent` did it too, and town
stashes doubled. A player found that, not us. The existing smoke test (`ModderLords.Core.Smoke`) proves a client
joins and stays on the map; it proves nothing about gameplay. We want: after a Coop or mod update, one command runs
scripted checks in a real session (dedicated server + client on this PC) and says pass or fail per check, with enough
evidence to diagnose a failure without re-running it.

Checks it must be able to express:

1. Open a town stash, move items in, Done; close and reopen 3 times; the stash's item count is unchanged.
2. Complete a delivery-quest step; quest progress counts once.
3. Edit a hero's level from the host; the client sees the new level.
4. A Living Economy menu action on the client is carried out by the server.

## Decisions

| # | Decision | Why |
|---|---|---|
| 1 | **Every run starts from a known world**, copied fresh. A world is named per suite; for mods that change world generation the harness creates the world for that mod set (the CLI's world creation) and caches it by mod list + versions. | Tests change the world; reusing a live save makes results meaningless. |
| 2 | **Both sides are checked.** A built-in compare primitive reads the same thing on server and client and the launcher compares them. | Coop bugs are mostly desync or double-apply; the server's copy is the one that gets saved. |
| 3 | **Waits are conditions with a timeout**, and "settled" means the value matched and then stayed unchanged for a quiet period (default 2 s). Campaign time is paused during steps. | No fixed sleeps; works on a slower PC. |
| 4 | **Steps call game code, not the UI**, entering through the same entry point the menu uses (e.g. the town menu's stash action). A "menu option exists and is enabled" check covers missing-menu bugs. | Speed and repeatability; Coop's patches (where 0.1.7 changed things) still run. |
| 5 | **Hook API: reference-based only (`InGameTests.Register`), v1, internal-stable.** Only our modules and `coop-compat/` modules use it for now. A reference-free convention for third parties can be added later. | Nobody else uses it yet; don't freeze a contract we haven't lived with. |
| 6 | **Test mode cannot leak into a real session**: on only with a run folder whose one-off token matches; loud log line and "TEST MODE" in the server's player list; Host mode's normal launch never passes the switch. | Test steps cheat (give items, set levels). |
| 7 | **Failures carry their evidence**: step log, state dump from both sides, both sides' log slices, a client screenshot. Every report records game, Coop and ModderLords versions, mod list and world. | A red result you can't diagnose is barely better than none; runs must be comparable across Coop versions. |
| 8 | **Known failures**: a step can be marked known-failing with an issue link. Outcomes: pass, fail, known-fail, unexpectedly-passing (upstream fixed it). | Red must stay meaningful. |
| 9 | **One PC.** Files are the transport (below), behind a small interface so another transport can come later. | Server and client run on the maintainer's machine. |
| 10 | **Players are addressed by slot** (`server`, `client:1`, `client:2`...). A suite naming `client:N` starts N players' games on one PC. | Many Coop bugs need two players; changing the plan format later is costly. |

## v2: modular suites, single-player runs, test modules

Decided with the maintainer 2026-11-07, decisions 11–27; revised 2026-11-08 by decisions 28–31: **tests ship with
ModderLords, never inside other mods**, grouped into test modules a run loads only when picked. That replaces
decisions 14 and 20 and the mod-shipped parts of 23 and 26. Build steps 1 and 2 are built; see the build order.
Decisions 23–27 come from a real
failure while testing Modular Smithing 2 v0.9.49 by hand: the install copied the new DLLs but not the changed
`ModuleData`, so the mod's catalog failed to load and the game never reached the main menu. Every unit test had
passed, `mods.started` would have passed too, and both installs said v0.9.49. One tool, two uses:

- **Fast per-mod development testing**, in single player or Coop: `test --mod ModularArmor2 --single-player`.
- **The full compatibility matrix**: every suite that applies to a profile, recorded per mod, mod version, Coop
  version and game version.

### v2 decisions

| # | Decision | Why |
|---|---|---|
| 11 | **Suites declare what they need**: `requires` (module ids, each with an optional version range), `mode` (`singleplayer`, `coop` or `both`) and `continuity` (bool). An interaction suite can require several mods, e.g. `ModularArmor2` + `CoopWarehouses`. | A suite runs only where it means something; interaction bugs need both mods present. |
| 12 | **With no suite named, a run picks suites itself**: the core suite plus every suite whose `requires` the profile's enabled mods meet and whose `mode` fits the run. All of them go into **one launch**, not one launch per suite. | A launch costs minutes; the matrix is many suites. |
| 13 | **A core suite always runs first**: `game.joined` (Coop), `mods.started` on every side, the `hero.parity` compare (Coop) and the `sync-basics` checks (Coop), plus the checks of decisions 24–26. In single player the Coop-only ones are left out. | The cheapest checks catch the broadest failures (a mod that never started, a desync). |
| 14 | ~~Tests ship inside the mod.~~ **Replaced by decision 28** (2026-11-08): tests ship with ModderLords. A mod still never needs ModderLords to run, since it carries nothing of the harness. | |
| 15 | **A single-player run mode**: just the game, no Coop server. Steps run on side `game`. Same run folder, agent, waits and evidence. | Most mod development is single player, and a Coop launch is slow. |
| 16 | **A clean world per suite by default.** A suite marked `continuity` can use the built-in `game.saveAndReload` step: save, reload (in Coop: restart the server on that save and rejoin), and later steps check what survived. | Isolation by default; save/load bugs need a deliberate reload. |
| 17 | **Worlds are created and cached per mod set** (the mod list with each mod's install fingerprint, decision 23); this builds v1's decision 1. | Overhaul mods change world generation, so a vanilla `.sav` doesn't load or doesn't mean the same thing. |
| 18 | **Results are recorded across runs**: pass or fail per suite, against each mod's id, version and install fingerprint, the Coop version and the game version, in a history file with a summary table. **The file is built (2026-12-28), with the required mods' ids and versions; fingerprints and the table are not.** | That history is the compatibility matrix. Later it could feed the Coodsz compat records; v2 only stores it. |
| 19 | **A suite can opt in to sharing a world** (`"world": "shared"`): it runs on the world the previous suite left, with no reset. Fresh stays the default; the core suite and `continuity` suites always get a fresh world. A shared suite must not assume starting values: it reads "before" and checks the change. The report says which suites shared a world. | In Coop a reset is a server restart and a rejoin, about a minute per suite; most suites touch state no other suite reads. |
| 20 | ~~A mod's test DLL names its entry type with an assembly attribute.~~ **Replaced by decision 30** (2026-11-08): ModderLords owns every test DLL, so the entry type is fixed by name. | |
| 21 | **`--mod X` stays narrow**: the core suite, X's own suites and the suites that require X. `--with-others` adds every other applicable suite. The report marks a suite that also failed in the last recorded run without X as "already failing", so a new failure points at X. | The development loop stays fast; the core suite still catches another mod going quiet or a desync, and the full run (no `--mod`) is the one before a release. |
| 22 | **Worlds are created by code**, stepping through character creation with the game's own creation state and taking the default choice on each page (Worlds, below). When that gets stuck, it fails naming the page, and the fallback is a world made by hand and recorded with `test world save NAME` (designed; the cache and that command are not built yet, see Not done yet). | A scripted screen path breaks on the overhaul mods the cache is for; the game's own page sequence doesn't care which mod added a page. |
| 23 | **Every enabled mod gets an install fingerprint** before launch: a hash of `SubModule.xml`, `bin\` and `ModuleData\`, with other folders by size and date. It goes into the report, the history and the world cache key. Results compare on fingerprints, not version strings. (A mod's own shipped file list is dropped with decision 14.) | A test build and the release can share a version; the MS2 install that broke said the same version as the one that worked. Hashing art folders would make every run slow. |
| 24 | **The copy that loaded must be the copy ModderLords picked**, on every side, read from the game's own "Loading assembly" log lines. The core suite also compares fingerprints across sides (`mods.fingerprint`). Several copies of one mod are not a failure in themselves: `ModuleSelector` already picks one, and a profile can pin one. | A stale Workshop copy beside a local one was only visible in a log the mod writes itself. A server on another build of a mod than the player is a desync waiting to happen. |
| 25 | **Start-up errors are failures, even when the mod started.** Time limits to the main menu (single player) and to `game.joined` (Coop), with a screenshot and the last log lines on a miss. In test mode every on-screen message and pop-up is captured, and the core check `game.noErrors` fails on default error patterns plus a suite's or mod's own `errorPatterns`. New lines in the game's error log are kept as evidence only. | MS2's patches and behaviours were in place, so `mods.started` passed; its data load failed afterwards and said so on screen. A game stuck on load must be a fast, explained red, not a hung run. Vanilla's error log is too noisy to fail on. |
| 26 | **A test module for a mod can register `<ModId>.health`**, reporting the mod's load status as values (MS2: catalog loaded, part count, catalog hash). The core suite runs every registered health step on every side and compares them. | Cheap, and it sees data a mod loads after start-up, which `mods.started` can't. |
| 27 | **Test what ships**: `--package <zip or folder>` installs a mod the way a player would (the whole folder, never DLLs alone) into a scratch copy and runs against it. Saves from each released version are kept as upgrade worlds, and upgrade suites load them with the new build (`continuity`). Once `--package` exists, `docs/RELEASING.md` gets a step that runs the full run against the exact zip and records its SHA-256; mods' own release steps belong in their repos. | The MS2 failure was a hand install that left out data files. Old saves must survive an update, and that is only unit-tested today. |
| 28 | **Tests ship with ModderLords, grouped into test modules by area** (`core`, `stash`, `combat`, `economy`, and one per mod tested, e.g. `smithing` for Modular Smithing 2, `armor` for Modular Armor 2). A module is a folder of suites plus a small `module.json`. Mods never carry test files or a test DLL. | The maintainer's correction: "modular" meant loading only the tests a run needs, not tests living in mods. One place for every test, and nothing for a mod's author or players to ship. |
| 29 | **A run loads only the modules picked** (`--modules combat,stash`, or ticked in the Tests tab), plus `core`, which always runs first. A module can `requires` mods: without them in the profile it is shown unavailable, not failed. With nothing picked, every module that applies runs (decision 12, unchanged). | Fast, focused runs while working on one area; the full run stays for releases and the matrix. |
| 30 | **Step code:** general modules' steps stay in `ModderLords.CompatSync` (inert outside a test run). A module whose steps call a particular mod's code gets its own DLL, `ModderLords.Tests.<Module>.dll`, shipped in ModderLords' `compat\` folder. The game never loads it by itself; the agent loads it only when the run picked the module and the mod is present on that side, and calls `ModderLords.Tests.<Module>.Steps.Register()`. | A step that references MS2's types must not sit in a DLL every launch loads: without MS2 installed it would fail to load. ModderLords owns these DLLs, so a fixed name is enough. |
| 31 | **The same harness behind a Tests tab and the command line.** The app gets a Tests tab: the modules with what each checks and needs (greyed when this profile lacks a mod), single player or Coop, Run, live progress, then a pass or fail per suite and the run folder; later the results table (decision 18). The CLI gains `--modules` and `test --list` (JSON: modules, suites, steps, required mods, and whether this profile can run each), so an AI agent finds what exists without reading the source. Exit codes, the run folder, `report.json` and the evidence stay as they are. | The maintainer runs tests from the app; an agent loops on the CLI and reads the run folder. One engine underneath, so the two never drift apart. |

### The core suite (decisions 13 and 24–26)

| Check | Sides | Fails when |
|---|---|---|
| Time limit to the main menu / `game.joined` | every side | the game doesn't get there in time (stuck loading, a crash, a blocking pop-up) |
| `mods.started` | every side | a mod's code loaded but it shows no patch, behaviour or model |
| loaded copy | every side | the game loaded a different copy of a mod from the one ModderLords picked |
| `mods.fingerprint` compare | Coop | the server and the player run different builds of a mod |
| every `<ModId>.health` compare | every side | a mod reports a failed load, or the sides disagree |
| `game.noErrors` | every side | an on-screen message or pop-up matches an error pattern |
| `hero.parity` compare, `sync-basics` | Coop | the player's hero differs between the sides; a change on the server doesn't reach the player |

### Test modules (decisions 28–31)

```
src/ModderLords.Core/Testing/Modules/          (built in, embedded in the launcher; `test --list` lists every suite)
  core/  stash/  sync/  perks/  parity/  world/  session/  players/  messages/  aging/  away/   (ModderLords' own)
  retinues/  smithing/  taom/  bellum/  fourberie/  the-armor/                              (a mod's own module)
    each: module.json plus one .json per suite
src/ModderLords.Tests.Bellum/                  (bellum's steps: reads Bellum and its compat module by reflection only)
src/ModderLords.Tests.Fourberie/               (fourberie's steps: reads Fourberie and its layer by reflection only)
src/ModderLords.Tests.Retinues/                (retinues' steps: references Retinues' DLL at compile time only)
src/ModderLords.Tests.Smithing/                (smithing's steps: references MS2's DLL at compile time only)
src/ModderLords.Tests.Taom/                    (taom's steps: references TAOM.dll at compile time only)
```

- **`module.json`**: `id`, `title`, `description` (what it checks, for the Tests tab), `requires` (mods, with
  version ranges, as suites), and optionally `steps` (the module's own DLL). A suite's `requires` adds to its
  module's.
- **Suite ids** are `module/suite` (`smithing/ammo`); `--suite stash` still finds a suite by its own name when that is
  unique. Step ids stay `area.verb`, unique across ModderLords.
- **Picking modules:** `--modules a,b` runs `core` plus those modules' suites, v1 suites included (picked by name, they
  run in the mode their sides say). Without `--modules`, only `api: 2` suites are picked, as before. `test --list
  [--profile P]` prints every module, its suites, the steps they name, what each needs, and with a profile whether it
  can run there.
- **Loading a module's DLL:** the launcher lists the picked modules' DLLs in `run.json` (`"load"`). Each game's agent
  loads those whose mods are present on its side, before the run's first step, and registers their steps. A DLL that
  will not load, or registers no steps, fails the run up front with the reason; a side without the mod skips it,
  saying so.
- **Health steps** (decision 26): a module for a mod may register `<ModId>.health`; the core suite runs every one it
  finds, on every side, and compares them.
- The grouping of today's suites above was agreed with the maintainer 2026-11-08.

### Suite file additions

```jsonc
{
  "api": 2,
  "name": "warehouse-armor",
  "requires": [ { "id": "ModularArmor2", "version": ">=1.2" }, { "id": "CoopWarehouses" } ],
  "mode": "coop",                  // singleplayer | coop | both (default both)
  "continuity": false,             // true allows a save and reload (game.save, game.toMainMenu, game.loadSave)
  "world": "auto",                 // auto (default): a fresh copy of the cached world for this mod set (in Coop,
                                   // suites that can share one do: "Shared worlds"); fresh: never shared;
                                   // first: shares, but starts the world (Coop), so nothing ran on it before;
                                   // shared: the previous suite's world, no reset; upgrade: each kept
                                   // upgrade world in turn (decision 27); or a named test world
  "manual": false,                 // true: runs only when named (--suite), e.g. a suite that keeps an upgrade world
  "errorPatterns": [ "\\[MArmor\\].*failed" ],   // added to game.noErrors' defaults (decision 25)
  "steps": [ ... ]                 // side: game (single player), server, client:N (Coop)
}
```

- A `both` suite names `game` for the side that changes the world and `player` for the side that acts as the player.
  In single player both mean `game`; in Coop they mean `server` and `client:1`. Compares across sides are skipped in
  single player and say so in the report.
- `api: 1` suites still load: they mean `mode: coop` (or `singleplayer` when every step is on `game`), no
  `requires`, no continuity. They run by name only: with no suite named, a run picks `api: 2` suites, since a v1
  suite says nothing about where it applies.
- A step in a `both` suite can carry `"mode": "coop"` or `"singleplayer"` to run only in that mode (a join, a gold
  transfer between sides).
- The suite format and the in-game step API are versioned apart: `run.json` asks the games for step API 1 whatever
  the suite's `api`.

### Running (decisions 12 and 15)

```powershell
ModderLords.Cli test --profile "My Host"                                   # core + every applicable suite
ModderLords.Cli test --profile "My Mods" --single-player                   # the same, single-player suites
ModderLords.Cli test --profile "My Mods" --mod ModularArmor2 --single-player [--keep-open-on-fail]
ModderLords.Cli test --profile "My Mods" --package MS2-v0.9.50.zip --single-player   # test the release zip itself
ModderLords.Cli test --package MS2-v0.9.50.zip --package-version v0.9.50 --package-check   # only check the zip
ModderLords.Cli test --profile "My Host" --suite stash                    # one named suite
ModderLords.Cli test --profile "My Host" --suite stash,smithing/ammo      # several, sharing worlds where they can
```

- `--package ZIP` checks the release zip first (`PackageCheck`), and stops the run if it is not fit to publish:
  - it must be a real zip (MS2's first v0.9.50 zip was a tar archive named .zip; the check says so by its bytes);
  - it must hold the mod's folder and nothing beside it, with `<ModId>/SubModule.xml` naming that id and, with
    `--package-version`, that version;
  - it must hold at least the files the mod's test module says a release has (`"package": { "atLeast": ... }` in
    module.json: smithing asks for 1200 files, 1000 of them dye masks);
  - its SHA-256 is printed, to compare with the published digest.
- Then it unpacks the zip into `%LOCALAPPDATA%\ModderLords\package-tests\<Mod>-<version>-<hash>\<Mod>` and pins that
  copy in the profile for the run, in memory, so the installed copy is never touched. With no `--suite` or
  `--modules`, the run picks the test modules that require the mod. `--package-check` stops after the check, with no
  profile and no game. Single player only for now: a Coop run pins the player's copy, and the server keeps its own.
- The steps for a mod's release are in [RELEASING-A-MOD.md](RELEASING-A-MOD.md).

- `--mod X` runs the core suite plus the suites X ships and the suites that require X; `--with-others` adds every
  other applicable suite (decision 21).
- `--keep-open-on-fail` leaves the game (and in Coop, the server) running after the first failure, so the developer
  can look; the run's report is written first.
- **Single player** launches the profile's game with `ModderLords.Compat` added and `/modderlords-test`, and no Coop
  module. The agent loads the world itself from the main menu (game code, as the Load Game screen does), since there
  is no join to wait for. The steps run on side `game`.
- **One launch, many suites.** The launcher runs the suites in order. Before each suite that needs a fresh world it
  resets the world: in single player the agent reloads the fresh copy; in Coop the server restarts on the fresh copy
  and the player's game rejoins (`coop.leave`, then `coop.join`). Shared suites (decision 19) run straight
  after the core suite, on its world, so they need no reset of their own. The report lists each suite's outcome
  separately and which suites shared a world.

### Worlds (decisions 16 and 17)

> **Designed, not built yet.** Today a single-player run makes its world (`mltest-run`) fresh each run, and
> `--world NAME` uses a `.sav` you put in `<data>\test-worlds`. The cache and `test world save` below are the plan.

- The cache key is the sorted list of enabled modules with their install fingerprints (decision 23), hashed, so a
  rebuilt mod with an unchanged version still gets its own world; the world lives in
  `<data>\test-worlds\auto-<hash>.sav`, with a small `.json` beside it recording the list it was made with.
- On a cache miss the harness creates the world (decision 22), by code and without touching the screens:
  1. Start a new Sandbox campaign as the main menu's Sandbox button does (no tutorial).
  2. Step through character creation with the game's own creation state: on each page take the first or default
     choice and move on. The agent doesn't need to know the page, so pages an overhaul mod adds are handled like
     vanilla ones, as long as they follow the game's page pattern. Required fields get fixed values (a clan name).
  3. Dismiss or detect pop-ups after creation (a mod's campaign options, a welcome message), as when loading a save.
  4. On the map, save under the mod set's key. The report lists each page it passed and what it chose. That run is
     reported as world creation, not as a test.
- **When creation gets stuck** (a mod's page with its own logic, or an input the agent can't guess), it fails naming
  that page. The fallback is manual: make the world by hand once in that mod set, and `test world save NAME`, run
  while the game is open, records it into the cache under that mod set's key.
- Worlds are not reproducible (world generation is random), so each is created once and kept; the history records
  which cached world a result came from, since results compare only on the same world.
- A named world (`"world": "vanilla-1"`, `--world`) still works as in v1, and skips the cache.
- **A generating profile's own test world** (built 2026-11-16; `ProfileTestWorld`): a Coop run with no named world,
  on a profile whose world ModderLords generates (TAOM with its full recipe, or the Host tab's "generate the world"
  box), runs on a test world kept for that profile, `test-worlds\profile-<profile>.sav`. The first run generates it
  with the Host tab's own code (`WorldCreationRun`, printing its `worldcreate:` lines) under the server's
  `mltest-profile-<profile>`, and keeps that save, its Coop session file and a note of the enabled mods
  (`.mods.txt`, one id per line in load order). Every run then copies it fresh, like any named world, so each starts
  from the same world. It is generated again when the enabled mods or their order change, when the note is missing,
  or with `--new-world`. The profile's own save is never used by a test run: tests change the world they run on.
  This is a per-profile slice of the per-mod-set cache above; a mod updated in place keeps its world (results then
  compare on the install fingerprints, decision 23).
- **Upgrade worlds** (decision 27): `<data>\test-worlds\upgrade-<ModId>-<version>.sav`, one kept from each released
  version of a mod. An upgrade suite (`"world": "upgrade"`, `continuity`) runs once on each, with the new build, and
  checks that the mod's records survived the load. **Built for single player 2026-11-13:** the run expands an
  upgrade suite into one copy per kept upgrade world of a mod it requires (`suite@version`, oldest first), copies each
  world fresh into the game's saves and loads it before that copy; with none kept, the suite is left out, saying so.
  A world saved on a newer game than the installed one is left out too (added 2026-11-16): an older game crashes
  loading a newer game's save (`MapScreen.HandleInitialize`, seen loading v1.5.7 worlds on v1.4.8). The world's game
  comes from the save's own header (`ApplicationVersion`, "v1.5.7.125802"), else its note's `versions.game.game`; the
  installed one from `bin\Win64_Shipping_Client\Version.xml`. Only major.minor.revision count, and a world whose game
  or the installed game is unknown still runs. The line reads "left out smithing/upgrade@v0.9.49: its world was saved
  on game v1.5.7, newer than the installed v1.4.8"; an older or equal game runs it. In Coop it waits for the server restarting inside one launch, so `"world": "upgrade"` needs `"mode": "singleplayer"`.
- **Keeping a world:** `game.keepWorld` saves the campaign and reports it; when the run ends, the launcher copies that
  save into test-worlds, with a `<world>.kept.json` note naming the run and the versions (`<world>.json` is Coop's
  session file, so one left from a replaced world is deleted). With `upgradeOf: <ModId>` it is kept as
  that mod's upgrade world, named from the version that loaded. A mod's test module ships a `manual` suite that makes
  one; run it by name on the released build: `test --suite smithing/keep-upgrade-world --single-player`.

### Results history (decision 18)

**Built 2026-12-28** (`Core/Testing/TestHistory.cs`), as far as the file and its reader. Not built: the summary table
(`test --history`), install fingerprints, and the `--package` archive's SHA-256.

The run folders cannot answer "what was the last result of each suite": only the newest 50 are kept, their reports
name a suite without its module (`takeover-check` is in two modules), and they record no mod version. The history
can.

- **The file** is `history.jsonl`, JSON Lines, UTF-8. Every launch that reaches a report appends one line per suite
  it was made of. A launch that never reached the campaign map has no report and adds nothing. The closing `end`
  check is not a suite and gets no line.
- **Where:** the tests folder (`<data>\tests\`) unless told otherwise: `test --history-dir DIR`, else the environment
  variable `MODDERLORDS_TEST_HISTORY_DIR` (which the Tests tab's runs read too), else the tests folder. Point both PCs
  at one shared folder and they write one file.
- **It only grows.** The 50-run retention deletes run folders only, never this file, and nothing prunes it. A line is
  about 350 bytes.
- **Two writers:** a writer holds the file for its one write (readers are not shut out), and one that finds it held
  tries again for about 4 seconds. A launch's lines go down together. A history that cannot be written (the share is
  away) is said in the run's output and changes nothing else: the run and its exit code do not depend on it.

One line, wrapped here:

```json
{"v":1,"run":"20261228-060000-selected-ab12","at":"2026-12-28T05:01:30Z","module":"session","suite":"takeover-check",
 "name":"session/takeover-check","result":"pass","game":"v1.5.7","coop":"v0.1.9","modderlords":"0.1.63","mode":"coop",
 "pc":"ETHERCAT","mods":[{"id":"Retinues","version":"v2.0.1"}],"endFailed":false,"launchFailed":false}
```

| Field | What |
|---|---|
| `v` | The line's format, 1. A reader leaves out a line of a format it does not know. |
| `run` | The launch's run id: its folder under the tests folder, while that is kept. A Coop run of several launches has several ids. |
| `at` | When the launch ended, UTC, to the second. |
| `module`, `suite`, `name` | The test module, the suite, and `module/suite`. A suite file that names no module has `""` and its bare name. An upgrade suite's copy is `suite@version`. |
| `result` | `pass`, `fail` or `skipped`: the suite's own steps only (below). |
| `game`, `coop`, `modderlords` | The versions the server reported (single player: the game); `null` when unknown. `coop` is `null` in single player. |
| `mode` | `coop` or `singleplayer`, as a suite's `"mode"` names them. |
| `pc` | The machine's name. |
| `mods` | Each mod the suite requires (its module's `requires` and its own), with the version this run loaded: the one the profile picked, read from that copy's `SubModule.xml`, or the `--package` copy's. `null` when it has no version or the profile does not have it. Empty for a suite that requires nothing. |
| `endFailed` | The launch's closing `end` check ran and did not pass. |
| `launchFailed` | The launch failed outside every suite's steps and outside the `end` check: the launcher's own check (`harness.newPlayer`), or Coop's smoke report failing after every step passed (the game crashed afterwards, or Coop logged a fatal error). |

**`result`**, in the report's terms:

- `pass`: every step of the suite passed, or failed as marked known-failing.
- `fail`: a step failed, gave no result (a crash or a hang), or passed while marked known-failing.
- `skipped`: the suite did not run to an answer. The run stopped before it (an earlier suite's game crashed), or was
  cancelled before or part way through it with nothing failed.

**A failed `end` check does not change any suite's `result`, and fails all of them for a reader.** The check reads
the errors shown since the core suite's own check, on every side, and cannot say which suite they came from. The run
already treats it so: it fails the launch and the run's exit code, running the suites again alone does not settle it
(`SuiteSelection.RerunsSettle`), and the report's own `suites:` line still gives each suite its own PASS or FAIL. So
each line keeps its suite's result and every line of that launch has `endFailed: true`. `launchFailed` is the same
for the two failures that are the launcher's and not a step's. **Count a suite as passed only when `result` is
`pass` and `endFailed` and `launchFailed` are both false** (`TestHistoryEntry.Passed`). An `end` check that never
ran, because the run stopped first, sets neither: the suite that stopped the run is `fail` and the rest are
`skipped`.

A suite that fails in a shared world and runs again alone has two lines, one per launch, and the later one is its
result.

**Reading it:** `TestHistory.Read(folder)` gives the entries in file order, leaving out any line that is not a whole
entry (half written, damaged, another `v`); fields it does not know are passed over. `TestHistory.Latest(entries)`
gives the newest entry of each `module/suite`: the latest `at`, and of two at the same second the later line. A
`skipped` entry never replaces a `pass` or `fail`. Names compare without case. The run folders stay the evidence.

### Questions settled with the maintainer

1. ~~Clean world per suite in one launch~~: decided 2026-11-07, decision 19 (sharing is opt-in, fresh is the default).
2. ~~How the agent finds a test DLL's entry point~~: decided 2026-11-07, decision 20 (an assembly attribute).
3. ~~World creation~~: decided 2026-11-07, decision 22 (by code, with manual capture as the fallback). Loading a
   named save and creating a world by code are both unproven; the first build step is a spike of both.
4. ~~What `--mod X` runs~~: decided 2026-11-07, decision 21 (narrow, plus `--with-others`).
5. ~~Where tests live~~: revised 2026-11-08, decisions 28–31 (with ModderLords, in test modules, picked per run).

### Build order (proposed)

1. Spike: single-player launch, the agent loading a named save, and creating a world by code through character
   creation. **Built and passing in game 2026-11-07** (`sp-world`, the world steps, the `game` side); see "Single
   player" below. Not yet tried with mods that add creation pages.
2. `requires`/`mode`/`continuity`, suite selection and the core suite; multi-suite runs with a world reset.
   **Selection, the core suite and multi-suite runs built and passing in game 2026-11-07** (see "Several suites in
   one run" below); a fresh world in Coop restarts the server, and the player's game rejoins it (2026-11-25). **Install fingerprints, the loaded-copy check and
   `mods.fingerprint` built and passing in game 2026-11-08** (decisions 23 and 24; a mod's own file list waits for
   step 3, and the history for step 4). **`game.noErrors`, `errorPatterns` and the closing check built and passing
   in game 2026-11-08** (decision 25). Time limits: single player's main menu (5 min, then a failed step with its
   screenshot and the log tail); Coop's join keeps the smoke test's limit, and a join that never finishes is reported
   by the smoke report only, since the steps start once the player is on the map.
   With it, the cheap core checks: install fingerprints, the loaded copy, `mods.fingerprint`, the time limits and
   `game.noErrors` (decisions 23–25).
3. Test modules (decisions 28–31), in four PRs:
   1. Modules: today's suites regrouped into `Testing/Modules/<module>/` with `module.json`; `--modules`; `test --list`
      (JSON); module DLL loading through `run.json`; `*.health` steps in the core suite. **Built 2026-11-08**, with
      `docs/WRITING-TEST-MODULES.md`.
   2. The Tests tab in the app, running the same harness, with live progress and per-suite results. **Built
      2026-11-08**: the run itself moved from the CLI into `ModderLords.Coop.Testing.InGameTestRun`, which the CLI's
      `test` and the tab both call. The tab runs the profile as saved, refuses Coop without a test world (Coop steps
      change the world; a generating profile has its own, see Worlds) and while the Server tab's server runs.
   3. The first module for a mod: `retinues` (Retinues and its Coop fork), with its own DLL and `Retinues.health`.
      **Built 2026-11-08**: the `editor` suite (both) drives the troop editor edit by edit and compares the troops
      on both sides. It set up the build wiring (`HasRetinuesAssemblies` in `Directory.Build.props`).
   4. `smithing` (Modular Smithing 2), with its own DLL and `ModularSmithing2.health`.
      Its suites: `health` (both), `ammo`, `tier-preview` (single player), `heal-on-load` (single player,
      continuity), `coop-craft` (Coop), and for the ballista yumi `ballista` (single player, continuity: the first
      battle a step starts, 2026-11-19) and `ballista-coop` (Coop). `pax-vanilla` (single player, continuity,
      2026-11-21) crafts the same 25 recipes with Pax Vanilla off and on: 18 armor pieces in every armor slot, and
      weapons, a shield and ammo; with it on, each slot's best stack matches vanilla's best piece, thickness scales
      as designed, and everything Pax leaves alone comes out the same. `pax-coop` (Coop, 2026-11-23) has a player
      craft with Pax on on both sides, checks the items match vanilla and are the same on the server and the player's
      game, then turns Pax off on the player's game only and checks the server refuses the craft. For MS2's armor dyes, the manual `looks-sample` (three
      looks per slot) and `looks-listed` (looks or dye profiles listed in `test-inputs\ms2-looks.txt`) craft each look
      with a bold color per dye region, rebuild its dye textures in the game, and photograph it on its own, as the designer shows it, from four sides:
      a contact sheet (`evidence\every-look\index.html`) for a person to check after a game update or a dye re-bake.
      They need Harmony and UIExtenderEx (MS2's dye renderer); profile `Nightly-v157-MS2-UI` has them.
   5. `taom` (TAOM), with its own DLL and `TAOM.health`. **Built 2026-11-15** from a support bundle:
      a TAOM server died 0.45 s after a player's supply caravan set out from a village. `supply-lines` (Coop) places
      an order from the player's town and one from the nearest village as the order screen's Confirm does, runs
      campaign time on the server (`taom.setTime`, Coop's `coop.debug.set_time_mode`) and watches every caravan for
      a minute; it crashed the server every time until #305. `navpath` (manual) calls the map pathfinder as TAOM's
      caravans did, with and without region switch costs: the call that crashed. TAOM needs a generated world, so a
      Coop run on a TAOM profile makes one first (#309), and the player's first join compiles TAOM's shaders for
      several minutes (#307).
   6. `bellum` (Bellum Civile with its standalone Coop compat module, `coop-compat/BellumCivileCoopCompat`).
      **Built 2026-11-23** for Bellum 1.5.1 on game 1.5.7. `coop` checks every part of the module found what it
      patches (`bellum.compat` reads the module's own log), starts a rebellion with Bellum's own faction cheat and has
      the server end it through Bellum's settlement queue (which waited for a map screen a dedicated server never has),
      and has a player's new realm propose peace in a war it declared: Bellum's guard refuses a peace it did not make,
      and the module applies the vote as a Bellum treaty. **2026-11-24** (module 1.2.0, `docs/BELLUM-COOP-COVERAGE.md`):
      `server-decides` (a player's PC files no votes on the server, founds no kingdoms, shows none of Bellum's dialogue
      lines, follows a client kingdom's war and the server's relations, and skips Bellum's ticks), `treaty-vote` and
      `treaty-lose` (a Bellum treaty reaches the player's realm as a vote, winning or losing), `alliance-block` (an
      ally's call to arms keeps the war on) and `feud` (a claim feud comes to war and the server ends it).
4. The world cache, then `game.saveAndReload`, then the history file and table. **Single player's save and reload
   built 2026-11-13** as steps (`game.save`, then `game.toMainMenu` and `game.loadSave`); Coop's waits.
5. `--package` and upgrade worlds, then the release step in `docs/RELEASING.md` (decision 27). **Upgrade worlds built
   for single player 2026-11-13**, with `game.keepWorld` and `manual` suites to make them. **`--package` built
   2026-11-13** (the zip check, an unpacked copy pinned for the run), with a mod's release steps in
   `docs/RELEASING-A-MOD.md`. Running against the mod's Workshop copy is deferred: Steam takes weeks to update it.

## Shape

```
  launcher (ModderLords.Core.Testing)          run folder                          game processes
  ───────────────────────────────────          ──────────                          ──────────────
  prepare world (copy / create + cache)
  SmokeRunner gets the session to OnMap  ──►   run.json      (plan + token)    ──► agent on server
  TestRunner appends "go step N" and      ──►  control.jsonl (launcher only)       agent on client:1
  waits for that side's result line       ◄──  results-<side>.jsonl (one writer each)
  collects evidence, writes report        ◄──  evidence/<step>/... (dumps, screenshot)
```

- **Launcher side** (`ModderLords.Core/Testing`, net10, unit-tested): plan model, line codec, sequencer, world
  preparation, report. CLI: `ModderLords.Cli test --suite stash`. An App button can come later.
- **In-game agent** (`ModderLords.CompatSync`, net472, no Coop reference): inert unless test mode is on (decision 6).
  Ticks every frame from the submodule's `OnApplicationTick`, reads `control.jsonl`, runs its side's steps, appends
  results.
- **Coop-touching steps** live in `ModderLords.CompatSync.Coop` and register through the same API.

### Transport: files in a run folder

`<data>\tests\<runId>\` (`<data>` is ModderLords' data folder, `%LOCALAPPDATA%\ModderLords` by default), one writer per file, append-only JSON Lines, readers tail by byte offset
(as `LogTail` does). No port, no firewall prompt, no listener thread in the game; a crash leaves what happened on
disk. Polling costs nothing measurable; a handoff takes under a second.

Run folders are pruned at the start of every run (`TestRunRetention`, 2026-11-16): the newest 50 are kept and older
ones deleted, and a crash dump more than 7 days old is deleted from the folders kept, leaving its logs and reports. A
TAOM server's dump is about 2 GB, and is read once, when the crash is looked into. Only folders named as runs
(`yyyyMMdd-HHmmss-...`) are touched; copy a run elsewhere to keep it.

### The game runs behind other work

Steps run on the game's own tick, never on input, so the game does not need the focus. For the length of a run
(`InGameTestRun.RunAsync`, single player and Coop), `TestRunGameSettings` changes two of the player's files under
`Documents\Mount and Blade II Bannerlord\Configs` and puts both back byte for byte (attributes too) however the run ends:

- `engine_config.txt`: `display_mode = 0`, `display_width = 1280`, `display_height = 720`. The game's own strings name
  the modes (`str_options_type_DisplayMode_N` in Native's `global_strings.xml`): 0 Windowed, 1 Borderless Fullscreen,
  2 Fullscreen.
- `BannerlordConfig.txt`: `StopGameOnFocusLost=False`, or the campaign pauses whenever the game is not in front.

Coop's automatic join has its own guard for `engine_config.txt` (`EngineConfigGuard`, in `SmokeRunner`). It starts
after the run's settings are written and restores them; the run then restores the player's own, so the two nest.

`TestGameWindow` watches the game's windows. Each time the game takes the focus (at start, and again on loading
screens: six times in one single-player run) it gives the focus back to the window that had it and puts the game
behind it. A click on the game window leaves it in front. Win32 dialogs (class `#32770`, as the engine's message boxes
and the crash watchdog) are left in front: they wait for a person. A game kept open (`--keep-client`) is the player's
from the end of the run. If it then saves its settings on close, the test window size may stick; the app puts the files
back again when that game exits.

`--minimized` (or **Minimize the game** in the Tests tab) minimizes the game window instead, and minimizes it again if
it comes back. The steps still advance: the game's tick does not stop while minimized once `StopGameOnFocusLost` is
off, and a minimized game draws almost nothing, so runs are faster.

Runs on 2026-11-13 (v1.5.7.125802), `test --profile Harness --modules world --single-player`, while the maintainer
used the PC:

| Run | Window | Result | Time |
|---|---|---|---|
| `20261113-004345-selected-44b8` | 1280x720 behind other windows; took the focus 6 times, put back each time | 17/17 passed | 417 s (about 3 of them waiting on the engine's mod-change box) |
| `20261113-005858-selected-215e` | `--minimized`: minimized throughout | 17/17 passed | 104 s |

Both config files hashed the same before and after each run. The Coop run
(`--modules stash,sync,parity --world harness-vanilla`, `20261113-005219-selected-5034`) opened the game windowed and
behind, and restored both files byte for byte, but the Workshop's Coop does not load on v1.5.7
(`TypeLoadException` for `SandBox.ViewModelCollection.Map.Tracker.MapTrackerProvider`), so no step ran.

### A crash ends the run at once

A hard crash leaves the process alive: the engine's watchdog asks whether to gather logs, and writes its crash report
(`%ProgramData%\Mount and Blade II Bannerlord\crashes\<date>`, with a dump) only once someone answers. An unattended
run would wait out the step (15 minutes to make a world). `CrashWatch` checks every 2 seconds:

- the watchdog's log, `...\logs\watchdog_log_<pid>.txt`: "Crash occurred" is written the moment it catches one;
- a new crash report folder, if someone did answer: its watchdog log names the exception (MissingMethodException…).

The step waiting fails with "<side> crashed (<the exception, once known>) during: <the engine's last log line>; logs:
<folder>", naming the side whose watchdog log it was (the server or the game; a run watches both). Logs that already said "Crash occurred" when the run
started are earlier runs' and are ignored. Then (built 2026-11-15):

- **The crash prompt is answered No** (`CrashPrompt`: the watchdog's `#32770` dialog asking to collect the necessary
  files; it belongs to no game window, so it is found by its text). The maintainer's choice: Yes only adds the
  watchdog's own report and native dump, and the logs below, with the server's .NET dump, are enough. A No lets the
  crashed process exit. It is answered even with `--keep-client`.
- **Every crashed side's logs are copied** into the run folder's `crash\`: its watchdog and rgl logs, and any new
  crash report folder's files.
- **The server writes a .NET dump** (with heap) into `crash\server-<pid>.dmp`: the run sets `DOTNET_DbgEnableMiniDump`
  on the server, and the dump's managed stacks name the failing mod call, which the watchdog log never does. Writing
  one takes minutes (1.6 GB for a TAOM server took nearly 5), and anything that ends the process first cuts it short:
  three empty dumps on 2026-11-15. So while the server's console says `[createdump] Writing` and not yet `successfully
  written` (`ServerDump`, up to 10 minutes, and no longer than the server lives), the run waits before answering the
  prompt or stopping the server, and steps fail at once with "the server crashed (its dump is being written to ...)"
  instead of each waiting out its timeout. The engine also exits a crashed server about 0.1 s after the dump starts,
  so ModderLords' startup hook holds the process in its exit handler until `createdump` finishes.
- **A server that exits** ends the run at once too: the next step fails naming it, not after its timeout.

Found reproducing a TAOM server crash (2026-11-15, the Supply Lines order): the dump showed the native map pathfinder
call that crashed, which the logs alone did not.

### The mods' game calls are checked before the launch

A game update that removes or changes a method shows only when a mod's call to it first runs: a
MissingMethodException, often inside the engine, which crashes the game (v1.5.7 changed `Campaign`'s constructor,
and `game.createWorld` crashed with nothing but the watchdog's dialog). So before the game starts, `ApiCheck` reads
the metadata of every DLL the launch loads: each community mod's (ModderLords.Compat's included) and each test
module's step DLL. Every call into the game's namespaces (`TaleWorlds.`, `SandBox.`, `StoryMode.`, `Helpers.`) must
resolve against the installed game: its `bin\Win64_Shipping_Client` and the bin folders of the modules the launch
loads, base types included, matched by type, name and parameter count. Nothing is loaded or run, and it takes about a
second for 50 DLLs.

- Only the DLLs a module loads count: those its `SubModule.xml` names, and the DLLs beside them they reference.
  Framework mods ship a build per game version (MCM's `Bannerlord.MBOptionScreen.v1.2.12.dll`, ...) and load the one
  that fits by name; those are not checked.
- A run that finds a missing call stops before launching, naming each DLL and what it calls. `--skip-api-check` runs
  anyway, to see the break fail in the game. `test --profile NAME --api-check [--single-player]` runs the check alone.
- A DLL loaded by name only when another mod is there (ModderLords.CompatSync.Coop with Coop) is not followed.
- Overloads that differ only in parameter types are not told apart.

Found on game v1.5.7 (2026-11-13), Coop launch of `!Modular`: Coop 0.1.7's `GameInterface.dll` makes 43 calls v1.5.7
no longer has (among them `Campaign(CampaignGameMode)`) and `Missions.dll` 2, so Coop does not run on v1.5.7 yet.

### The server's module list is checked before a Coop launch

Coop refuses every player who does not load each community module the server loads. So before the server starts,
`ServerModuleListCheck` compares the server's module list with the profile: every module on it must be one the
dedicated server package ships (the game's own modules, Coop, `DedicatedServer.*`) or one the profile selected.
Anything else stops the run there, naming the module. A module that another tool copied into the server's
`engine\Modules` as a real folder is named as such, with its path.

- Another tool's folders in the server's Modules folder are not loaded unless the profile selects that mod. Each
  launch says one line per folder, so they show in the run's console either way.
- `client-plan --profile NAME` prints the same check as `module check`, without starting anything.

Found on 2026-11-18: the Coodsz Coop Server Tool had installed its mod preset into the server's Modules folder as real
folders, three of them went into the server's list for a profile that had them off, and every join was refused with
"module 'Improved Garrisons' is required".

## Running it

```powershell
ModderLords.Cli test --profile "My Host" --suite stash [--world NAME | --new-world] [--new-hero] [--keep-client] [--keep-server] [--history-dir DIR]
```

`--keep-server` leaves the server running for a person to play on after the suites: the CLI stays, keeps reading the
server's output (an unread output pipe stalls it) and ends when the server exits; Ctrl+C, or ending the CLI, stops
the server too. `--keep-client` leaves the game open.

1. The suite is loaded (built-in name, or a path to a `.json` file) and checked; a mistake stops here.
2. With a world (`--world`, or the suite's `"world"`, which wins), `<data>\test-worlds\NAME.sav` (and its Coop session file) is
   copied over the server's `mltest-NAME` save (the last run's copy is deleted, not kept), and the server loads that.
   Without one, a profile whose world ModderLords generates uses its own test world (Worlds, above; `--new-world`
   makes it again), and any other profile's save is copied fresh, with its Coop session file, over the server's
   `mltest-own-<save>` (built 2026-12-20). The server's shutdown save then lands on that copy, never on the profile's
   own: before, a run on the save itself wrote it back with the test players in its session file, and the next run's
   `newPlayer` suites joined as those players' heroes.
3. A run folder is created under `<data>\tests\`. The server is started with `MODDERLORDS_TEST_RUN` in its launch
   plan; the player's game with `/modderlords-test` (plus the smoke test's automatic join).
4. Once the game is on the campaign map, the steps run in order. Then the game and server are closed.
5. `report.txt` / `report.json`, `evidence\`, both sides' result files, the server console and the smoke test's log
   slices are all in the run folder. The exit code is 0 only when every step passed (or failed as known).
6. Each suite's result is added to the results history, `history.jsonl` (Results history, above).

Built-in suites: `stash` (the 0.1.7 stash doubling), `sync-basics` (gold given on the server reaches the player),
`hero-level` (a level set with the character editor's `modderlords.edit` command reaches the player),
`both-perks` (with the both-perks rule on, a perk confirmed on the server gives its pair on both sides, and both count
the same max hit points) and `parity` (changes nothing: every mod that loaded also started, on both sides, and the
player's hero reads the same on both). Those were the first; `test --list` lists every module and suite now.
`stash` uses `town_EN1` and `grain`, both vanilla.

### Several suites in one run (v2 build step 2)

```powershell
ModderLords.Cli test --profile "My Host"                                   # Coop: core + every suite that applies
ModderLords.Cli test --profile "My Mods" --single-player [--world NAME]    # the same in single player
ModderLords.Cli test --profile "My Mods" --single-player --mod ModularArmor2 [--with-others]
```

- With no `--suite`, the run takes the core suite (`core.json`) and every `api: 2` suite whose `mode` fits and whose
  `requires` the profile's enabled mods meet (versions as they would load). It prints the suites it picked and why
  each other one was left out. `--mod X` keeps only suites that require X; `--with-others` keeps the rest too.
- The core suite runs both ways: `mods.started`, `mods.fingerprint` and `game.noErrors` on every side; in Coop also
  the `mods.fingerprint` and `hero.parity` compares and gold given on the server reaching the player.
- Every run made of suites ends with `game.noErrors` (`new: true`) on each side, as suite `end`: errors shown after
  the core suite's check, even when a suite failed or its world never loaded. Every `game.noErrors` in the run also
  fails on every suite's `errorPatterns`.
- **Single player:** one launch. Before the first suite the run creates its world (`mltest-run`), or loads
  `--world NAME` (copied fresh into the game's saves as `mltest-NAME`); before each later suite it goes back to the
  main menu and loads that world again. A suite with `"world": "shared"` skips the reload.
- **Shared suites run right after core,** on core's world; the suites that need a fresh world follow. The report ends
  with `world 1: core, parity, ... (shared)`, one line per world.
- **Shared worlds (Coop, built 2026-12-23):** `SuiteSelection.ShareWorlds` groups the suites that can share a world
  (`TestPlan.CanShare`), by module, up to 8 to a launch, after core's launch and before the suites that keep their own.
  Each `"world": "first"` suite starts a world of its own, and the others are spread over those worlds.
  Between two suites `game.tidy` runs on the server and `client:1`: it undoes what step code gave
  `StepContext.OnSuiteEnd`, and fails if the player is not on the map. A suite that fails in a group is added to the
  end of the run, alone in a fresh world (`Reruns`); suites that never ran because the game stopped are grouped again.
  The run passes if they pass there, and says which they were. It still fails on a crash, a hang, a failure in core or
  one in the closing `end` check (`RerunsSettle`). `--fresh-worlds` turns grouping off. Single player still loads its
  world again for each suite, which is quick.
- **Coop:** the run's setup waits for the join and stops campaign time before the first suite of a launch. A suite
  that needs a fresh world starts a new launch of the server (on a fresh copy of its world); shared suites run in
  core's launch. **The player's game is started once (built 2026-11-25):** between launches it leaves to the main
  menu (`coop.leave`, while the old server still runs), is told the next run's folder (a `next` control line; its
  agent starts again there and forgets the messages it saw, so each suite's `game.noErrors` sees its own), and once the
  restarted server is serving it joins again (`coop.join`, sent outside the plan with seq 0). Each launch keeps its own
  run folder and report. A kept game that cannot rejoin (the join step fails, or it never reaches the map) is closed
  and that launch runs again with a game of its own; a game that crashed, or could not leave, is closed and the next
  launch starts its own. Coop's log copy (`coop-client-1.log`) stays in the run folder of the game's first launch.
  Each fresh world has no hero for this player, so the smoke test's random character creation would run again on every
  rejoin (about 35 s of the roughly 2.5 minutes a launch takes; the server's start and world load is another 60 s).
  **The run's hero save (built 2026-11-28):** when at least three launches start from the run's world, a setup-only
  launch (`hero-world`: on the map, joined, paused, `game.whoAmI`) runs before the first of them. The server's shutdown
  save of it, with Coop's session file (which player plays which hero), is kept in that launch's run folder, and each
  of those launches starts its server on a fresh copy of the pair, so the kept game joins straight to the map as its
  hero. A copy is kept for later runs (`<data>\hero-worlds`, `HeroWorldCache`) and used, by a run of one suite too,
  while the game, ModderLords, the mods with their versions and order, the world's files and this PC's Steam accounts
  are the ones it was made with. A mod rebuilt with the same version keeps it; `--new-hero` makes a new one, and so
  does `--new-world`. A run of one or two launches that finds none makes its character as before and notes the ask;
  the next such run makes the hero save, so a suite run over and over pays for it once. A launch from a kept save that
  never reaches the map drops the save. A suite with `"newPlayer": true` (core, and the `session` suites, which check the join and the hero a
  player gets) and a suite with `"after"` start from their usual world. If no hero save is made, every launch starts
  from the plain world as before.
  **A new player is new (built 2026-12-20):** a launch with a `newPlayer` suite that starts from the run's world (the
  profile's save, its generated test world or `--world`; not a suite's own `"world"`, not `"after"`) takes the test
  players out of its fresh copy's Coop session file before the server starts: this PC's Steam accounts, and those ids
  ending in `-N` (client:N). Their heroes stay in the world, unowned. A suite's own world is used as it is, since one
  kept with the test player's hero on purpose (`session/takeover-reload`) needs it. If such a launch's player still
  makes no character (the game's ModderLords.Compat log shows none started), the launcher adds a failed step,
  `harness.newPlayer` on `launcher`: the suite tested a returning player.
  A suite with `"playerCulture"` starts its own launch, and its run.json carries the
  culture, which the player's game picks when the join makes its character (otherwise the culture is random).
  A suite with `"joinPort"` starts its own launch too: its server uses that port, with Steam off, and no game is kept
  into or out of that launch, because a game joins only the address it was started with. The profile is not changed.
  The launcher adds a step, `harness.joinPort` on `launcher`: that port is open while the server serves.
  A suite with `"after"` continues the world another
  suite kept with `coop.saveWorld`: it gets the launch after that suite's, its server starts on the kept save (and
  Coop's session file), and it starts with that launch's values (`"$suite/step.key"`). The launcher keeps the save as
  `test-worlds\<world>.sav` with the session file as `<world>.json` and a note as `<world>.kept.json`.
- **The built-in Coop suites share a world** (2026-11-08): `parity`, `perks/both-perks`, `stash`, `sync/hero-level`
  and `sync/sync-basics` are API 2 with `"world": "shared"`, so `--modules stash,sync,perks,parity` is one launch
  instead of six. Each reads its "before" value or checks a total the server reports: `hero.adminLevel` raises the
  level `by` 3 instead of setting 7, and `both-perks` puts the `BothPerks` rule back as it found it. `both-perks` still
  needs a hero without Morning Exercise or Well Built; no other built-in suite opens perks, and its first checks fail
  if one did. `retinues/editor` keeps a fresh world: it gives the player `town_EN1` and 20,000 gold, which the
  shared suites would then run on, and it has not been run shared.
- Step names are prefixed with their suite (`core/me`), so suites can name steps alike. A failure skips the rest of
  its own suite; the next suite still runs. The report groups steps by suite and ends with `suites: core PASS, ...`.
- **First runs, 2026-11-07 (Harness profile, vanilla):** single player picked `core` and passed in 54 s (world
  created, `mods.started`, `whoAmI`); Coop on `harness-vanilla` picked `core` and passed all 11 steps in 18 s after
  the join. No mod ships `api: 2` suites yet, so neither run had a second suite to reset for; build step 3 adds them.

### Single player (v2 build step 1)

A suite whose steps are all on side `game` runs in single player:

```powershell
ModderLords.Cli test --profile "My Mods" --suite sp-world [--keep-client] [--keep-open-on-fail]
```

- The profile's game is started with `ModderLords.Compat` added and Coop left out (in memory; the profile on disk is
  unchanged), and `/modderlords-test` on side `game`. No server, no join.
- The run starts at launch, so the game has up to 10 minutes to load and announce itself.
- The suite makes or loads its own world from the main menu with `game.createWorld` / `game.loadSave` (below).
- Built-in suite: `sp-world` creates a world by code, saves it, goes back to the main menu, loads it again and checks
  it is the same hero, then runs `mods.started`.
- **First runs, 2026-11-07 (game v1.4.8, vanilla):** `sp-world` passes in 70 s. Creation passed all 7 pages: culture,
  face, the six life-story menus, banner, clan name, review and options (`creation-pages.txt`). On the way: a page's
  view-model is found from its view, not by its page index (that isn't always set); the face and banner editors have
  no stage view-model and advance through their view; and `mods.started` ignores `ModderLords.Compat` in single
  player, where the run adds it and it has nothing else to start.

Test mode is visible: each game logs `TEST MODE: ...` at load (`ModderLords.CompatSync` log) and the agent logs each
step. It is not yet shown in the server's player list (decision 6); that is a follow-up.

### Getting to the main menu with nobody at the keyboard

Two things stood between a launch and the main menu. Both were checked on v1.4.8.119303, 2026-11-08.

**The "Mod change detected" box.** The engine itself shows it (`TaleWorlds.Native.dll`; the TaleWorlds launcher is not
involved, and we never start it). The engine keeps the module set its runtime shader cache was built for in
`%ProgramData%\Mount and Blade II Bannerlord\Shaders\CoreShaders\D3D11\shader_mapping.bin`: a uint32 format (`0x783`),
the game build (`119303`) and the active module ids sorted ordinally and joined with `;` (each string an int32 length
and its bytes). When the game starts with another set, it shows a Win32 message box ("A change in your active mods was
detected. Deleting the runtime shader cache to avoid rendering issues.") 1.6 s in. Its only button is OK, and nothing
else loads until someone presses it. On OK it deletes the other files in that `D3D11` folder and writes the new set.
`TerrainShaders` is left alone. That was seen by starting vanilla with a sentinel `.sacx` in the folder: pressing OK
removed the sentinel and rewrote the mapping.

`ClientLaunchSession.Start` now does the same before every client launch (`ShaderCacheMapping.Prepare`). It applies to
test runs, Play and the smoke test alike, because what it does is exactly what the game would do after OK. When the
recorded set differs, it deletes the other files in each renderer folder that has a mapping and writes the new set,
keeping the format and build. It says so in the launch log. A file it cannot parse, or one it fails to write, is left to
the game, which then asks as before. The cache is rebuilt by the game as it would be after OK.

**v1.5.7 (build 125802) changed the file**, checked 2026-11-13: format `0x784`, and after the module list the game
appends 24-byte records (two in a file from a player's own sessions). After OK it wrote the header alone: the new set and
no records, 86 bytes for the harness's single-player set, and the other files in `D3D11` were gone. `Prepare` now reads
`0x784` with its records and writes exactly that. Until then ModderLords logged "not in a layout ModderLords knows" and
an unattended run stopped on the box.

**The intro video.** `Module.SetInitialModuleScreenAsRootScreen` plays `Native/Videos/TWLogo_and_Partners.ivf` once,
at the first main menu, if that file exists and no debugger is attached. There is no launch option or config value for
it, and the player's game runs on .NET Framework, so no startup hook reaches it either. So every launch through
`ClientLaunchSession.Start` moves that one file aside, to `TWLogo_and_Partners.ivf.modderlords-hidden` (`IntroVideo`).
It puts the file back when the game exits, or when ModderLords (the app or the CLI) next starts with no game running.
The path is written to `%LocalAppData%\ModderLords\hidden-intro-video.txt` before the move, so a crash still gets it put back.
If Steam restores the file meanwhile, its copy wins. While the file is hidden, a launch from the TaleWorlds launcher also
skips the video. In a test run the agent also sets the module's private `_splashScreenPlayed` from
`OnBeforeInitialModuleScreenSetAsRoot`, in case the file could not be moved, and logs `TEST MODE: intro video skipped`.
Checked with `play`: the game log shows no `GauntletVideoPlaybackScreen` before the main menu, where vanilla opens one.

First run with both, after a mod change: `test --profile Harness --modules core --single-player` passed in 38 s with no
input. The game's only window was its own, and no message box opened.

## Writing a step (hook API v1)

Reference `ModderLords.CompatSync.dll` (compile-time only, `Private="false"`, like the other modules) and register
steps from your module's `OnSubModuleLoad`. Registering costs nothing when no test runs.

```csharp
using ModderLords.Testing;

InGameTests.Register("warehouse.deposit", StepSide.Client, Deposit);

static IEnumerable<StepWait?> Deposit(StepContext ctx)
{
    var count = ctx.ArgInt("count");
    var before = Warehouse.Count(ctx.Arg("town"));
    Warehouse.Deposit(ctx.Arg("town"), count);                            // call the code the menu calls
    yield return ctx.Settled(() => Warehouse.Count(ctx.Arg("town")), "the warehouse", expected: before + count);
    ctx.Report("value", Warehouse.Count(ctx.Arg("town")));                // for later steps and compares
}
```

Rules:

- **Ids** are `area.verb`, unique across all modules (a later `Register` with the same id replaces the earlier).
- **Side**: `Server` steps change the world (a change made on a player's game is overwritten by Coop's sync);
  `Client` steps act as the player; `Any` steps read state and are what compares use.
- A step is a coroutine on the game's main thread. `yield return null` waits one frame.
- **Wait on conditions, never fixed times.** `ctx.Until(cond, what, timeout?)` waits for a condition.
  `ctx.Settled(read, what, expected?, quiet?, timeout?)` waits until `read()` has stopped changing for `quiet`
  (default 2 s), and with `expected`, also equals it. `ctx.Delay` exists but passes on a fast PC only.
- **Fail** with `ctx.Assert(cond, message)`. Any exception fails the step too, with its type and message. Write
  messages that say what was seen and what was expected: "after reopening 2 time(s) the stash holds 10 grain, expected 5".
- **Report** values with `ctx.Report(key, value)`. Later steps read them as `"$stepName.key"`. A compare reads `value`.
- **Evidence**: `ctx.Dump(name, text)` writes `evidence\<seq>-<step>-<side>\name.txt`; `ctx.Log(line)` goes into the
  result and is printed under a failed step. A failed client step also gets a screenshot.
- `ctx.State` is shared by the steps of one run on one side; across sides, use Report and `$` references.
- Arguments arrive as text: `ctx.Arg`, `ctx.ArgInt`, with or without a fallback.
- **Check against the engine, not against your own numbers.** Where a mod predicts what the engine will do (a tier,
  a price, a stat), do the thing and compare the prediction with what the engine produced, e.g. a crafting preview's
  tier against `ItemObject.Tier` on the item made.
- **Prefer property checks** over simulating play: "every crafted ammo item has missile speed 10, like native ammo"
  catches a whole class of bugs without a battle.

Built-in steps (`src/ModderLords.CompatSync/Testing/BuiltInSteps.cs`): `game.onMap`, `game.pause`, `game.whoAmI`
(reports `heroName`, `hero`, `party`; find a player's hero on another side by `heroName`: its StringId is local),
`game.coopLog` (writes a line through Coop's own logger and checks it reaches Coop's log file; reports the file, the
logger's sinks, and in a test run the stack that first built Coop's logger), `game.joined` (waits for Coop's own
`ClientCampaignReady`, the join finished; the run's setup waits on it once per launch, an API 1 suite starts with it
itself, and the launcher no longer adds a fixed wait),
`party.toTownGate` (server: Coop's own `coop.debug.mobile_party.move_to_settlement ... true` puts the party at the gate;
Coop's server refuses a town entry from further away), `settlement.enter` (the player's party enters a town, as
arriving there does), `settlement.leave` (the player's party leaves the settlement it is in, as the menu's Leave
option does; on v1.5.7 a new character starts inside a town),
`console.run` (any side: runs a console command, `command` with `args` split on spaces; reports the output as
`value`, or with `field` a key read from JSON output, `a.b` for a nested key; `expect` / `notExpect` check the output
holds or lacks a text, `expected` the exact value; `untilSeconds` runs it again each frame until the checks pass, for
state that takes time, such as a mission loading. A mod's own commands become steps with no step DLL: `the-armor`),
`party.settlement`, `hero.addGold`, `hero.gold`, `hero.adminLevel` (server: the character editor's
`modderlords.edit … level=N` command; `by: N` raises the level from where it is), `hero.level`, `hero.addPerk` (server: `HeroDeveloper.AddPerk`, as Coop's
character screen does there; a hero below the perk's skill is first raised to it, since the game drops a perk the hero
lacks the skill for when it loads a save, as a rejoining player's game does), `hero.hasPerk`, `hero.maxHitPoints`, `hero.age` (a hero's age in game days; `expected` with
`toleranceDays`, or `atLeast` plus optional `plusDays`), `hero.addCompanion` and `hero.marry` (server: a free
wanderer joins the hero's clan and party; the hero marries a lord who leads no clan or party, who moves into the
hero's clan; each reports the new hero's id as `hero` and, for the admin commands, `target` (`hero:<id>`)),
`hero.linkSpouse` (server: the hero and `spouse`, a hero's name, become each other's spouse and nothing else changes,
for two players), `hero.leadParty` (server: the hero leads a new party of their clan; reports `party`), `hero.govern`
(server: the hero governs `town`, a fief of their clan),
`hero.pick` (server: a living adult lord of `sex` who leads no clan or party, not `notHero`; reports `hero` and
`target`), `hero.kill` (server: murders a hero who is not a player's and leads no clan, with the game's own
`KillCharacterAction`), `game.console` (any side: runs console `command` with arguments `a1` to `a8`, each split on
spaces and each may be a `$ref`; fails on an admin reply with `"ok":false`, or when the output lacks `expect`),
`clan.giveTown` (server: gives the hero's clan a town no player's clan holds; reports `settlement`),
`clan.joinKingdom` (server: the hero's clan joins `kingdom`, default the first by id; reports `kingdom`),
`faction.declareWar` / `faction.makePeace` (server: a kingdom, `enemy` or the first at peace, declares war on the hero's
kingdom or clan, and makes peace with it; the war reports `enemy`),
`rules.set` (server: sets a ModderLords gameplay rule, on or
off, e.g. `BothPerks`, or to a choice's name, e.g. `OfflineAging` `Self`; reports the rule's `before` value, to put it
back), `party.addItem`, `party.itemCount`, `party.spawnVillagers` (server: a new villager party at each village of the
town `near`, as the game spawns them; reports their `ids`), `party.names` (any side: fails when more than `max`, 0 by
default, active parties carry the game's `unnamedMobileParty` fallback name, which a party without a party component
shows; `near` lists that town's villager parties, `days` first runs the clock in single player), `party.addTroops`
(server: `count` of `troop`, with `upgradeable` the XP to upgrade them), `party.troopCount` (`expected`, or `before`
plus `change`), `party.upgradeOnScreen` (player: upgrades `count` of `troop` on the party screen and presses Done;
reports the upgrade `target`), `stash.count`, and
`stash.deposit` / `stash.reopen` (both open the stash as the town menu does, so the party must be in the town).
`game.whoAmI` also takes an optional `heroName` and fails if the hero is someone else.

`setup.calls` (server, `CreationSteps.cs`): in a Coop test run the server stands in for a mod two ways. Its
`ModderLords.Testing.CoopPlayerSetup` declares a new-player step (named anew in each server process, since test worlds
are copies of one save), and a listener on the game's OnCharacterCreationIsOver event, added at the campaign's load,
declares nothing. Each records who `Hero.MainHero` and `Clan.PlayerClan` were. The step reads the counts for
`heroName`: `step`, `creationEvent`, and `others` (step runs for anyone else). `expectStep`, `expectCreationEvent` and
`expectOthers` wait for an exact count (`timeoutSeconds`, default 60), and the counts must then hold still.
`session/new-player-setup` checks a new player gets the step once, as them, and a rejoin adds none; `session/save` and
`session/reload` check a restarted server runs none.

World steps (`WorldSteps.cs`), from the main menu, for single-player runs:

- `game.createWorld` (`name`, optional `overwrite`): starts a new Sandbox campaign as the main menu's Sandbox button
  does, skips the intro video, and presses Next on each character-creation page as its own Next button does: through
  the page's view-model (found from `CurrentStage.Listener`, the page's view), or through the view itself on a page
  with no stage view-model (the face and banner editors).
  When a page can't advance, it takes the first entry of each list the page offers (through the page's own selection
  method) and fills an empty name field, then tries again; a page that still can't advance, or has no view-model,
  fails the step, naming it. Saves under `name` once on the map. Reports `save`, `heroName`, `culture` and `pages`;
  `creation-pages.txt` lists each page and whether a default was chosen.
- `game.loadSave` (`name`): loads a save as the Load Game screen does, without its pop-ups. The module differences
  that screen would warn about are logged and counted (`moduleWarnings`).
- `game.toMainMenu`: leaves the campaign without saving.
- `game.save` (`name`): saves the campaign as Save As does and waits until it is written. `game.save`,
  `game.toMainMenu` and `game.loadSave` in a row are a save and reload in single player (decision 16).
- `game.keepWorld` (`name`, or `upgradeOf: <ModId>`): saves the campaign and asks the launcher to keep it under
  test-worlds when the run ends (Worlds, above). Reports `keptWorld` and `keptSave`.

Parity steps (`ParitySteps.cs`), for what quietly differs between the sides:

- `mods.started`: every community mod whose code loaded shows it started: a Harmony patch, a campaign behaviour or a
  game model from its own DLLs. A mod can load, fail inside its own start-up, catch the error and go quiet; Both
  Perks does that on a dedicated server, so the player's game grants perks the server never has. `value` is the quiet
  mods or `none`; `ignore` lists mods allowed to show nothing. `mods-started.txt` has each mod's evidence.
- `mods.fingerprint`: hashes every community mod folder this game loaded (`src/Shared/ModuleFingerprint.cs`: data
  and this side's code by content, `SubModule.xml`, every other file by size) and checks each against the copy
  ModderLords picked, which the launcher hashed before launch into `expected-fingerprints-<side>.txt`. A different
  copy (a stale Workshop one, an install that left out changed data) fails, naming the mod and both folders. The server
  is checked on data only: its launch can leave a mod's DLLs out by role. `value` is one hash over the mods' data, so
  the core suite's compare fails when the server and the player run different data. `mods-fingerprint-<side>.txt`
  has every mod's fingerprint and folder; a file a launch view lists but cannot read counts as unreadable.
- `game.noErrors`: from the moment ModderLords.Compat is constructed in a test run, every on-screen message and
  pop-up is kept (the game's own `InformationManager` events; nothing is patched). The step fails on those that match
  an error pattern: whole words error, exception, failed, failure, crash, any case, plus the suite's
  `errorPatterns`. With `new: true` it looks only at messages since the last check. `except` (a list of patterns)
  leaves out messages the suite causes on purpose, such as a refusal its own step expects: every suite's
  `errorPatterns` reach every check in a run, so one suite's error can be another's expected result.
  `messages-<side>.txt` has every
  message; the game's error log (`game-errors-<side>.txt`) and the last 60 lines of its log
  (`game-log-tail-<side>.txt`) are kept as evidence only, since vanilla's asserts make the error log too noisy to fail
  on. `game.showMessage` (`text`) shows a message as a mod does, to check this step itself. `game.sawMessage`
  (`text`) waits until a message or pop-up containing `text` has been shown at any time in the run, for a mod that must
  tell the player something ("that is off in co-op"); one shown while the game joined counts. `game.sawLog` (`text`)
  waits for a line containing `text` among the last 2000 of this side's ModderLords.Compat log, for a handler that
  shows nothing on screen; with `log: game` it reads the game's own log instead (`rgl_log_<pid>.txt`, where the
  standalone co-op compat modules write), waits for `atLeast` matching lines (default 1, or more than `moreThan`, an
  earlier step's `count`) and reports `count`. `game.holdPopup` (`title`) leaves a notice whose title starts with `title` open instead of
  closing it (below), and `game.closePopup` (`title`) answers it once it is on screen and stops holding it.
  `game.screenshot` (`name`, `delaySeconds` default 3) saves the game's screen as `evidence/shots/<name>.bmp`: with
  them, a suite shows a person what a pop-up looks like (the `away` module's away-story and away-quiet do).
- Pop-ups during a run: a one-button pop-up (a notice) is closed as soon as it is the one on screen, whichever of its
  two buttons is the one shown (Retinues' "Version Change" notice shows only its negative button). The run also looks
  at the pop-up on screen each tick, not only those its listener heard: `InformationManager.Clear()` drops the
  listener as a world loads, and a notice shown before it was re-added stayed open and kept campaign time paused.
- `hero.parity`: one line a compare can check: level, health and its maximum, gold, and the attributes, skills, focus
  and perks (each counted and hashed, so a different set of the same size still differs). The full values are in
  `hero-parity-<side>.txt` for the diff.

Session, battle, takeover and live steps (`SessionSteps.cs`, `BattleSteps.cs`, `TakeoverSteps.cs`, `LiveSteps.cs`):

- `coop.saveWorld` (server): keeps the world the server saves when the launch ends as test world `world`; a later
  suite with `"after"` naming this one starts on it.
- `coop.rejoin` (player): leaves to the main menu and joins the same server again; reports the hero's name before
  (`before`) and after (`value`).
- `coop.leave`, `coop.join` (player): the two halves of that, which the launcher runs between suites of one Coop run.
- `battle.placeEnemy` (server): puts the nearest world-made bandit party beside hero `heroName` and holds it there;
  `alone` true moves other parties that could join out of reach. Reports the party id and `men`.
- `battle.fight` (player): attacks party `enemy` as a player does, and lets the AI fight both armies until the
  bandits are down (the hero is made invulnerable).
- `battle.party`: party `enemy` as this side sees it, `gone` or its healthy men; compared across sides.
- `takeover.prepare` (single player): gives the hero gold, food, troops and a companion to lose.
- `takeover.holdings`: everything hero `hero` holds, in one line. `takeover.controls` (player): this player's own
  character is that hero, leading its party.
- `time.passDays` (server): lets `days` game days (and `hours`, default 0) pass, then pauses. With `heroName`, AI
  parties leave that hero's party alone meanwhile.
- `live.preset`, `live.set` (server): apply a mod's settings preset (`mod`, `name`), or set one setting (`mod`,
  `key`, `value`), through the host's live channel as the Host and Mod settings tabs do, and wait for the ack.
- `mods.health`: runs every registered `<ModId>.health` step and reports them together, so a compare fails when the
  sides disagree.

Steps that need Coop's types go in `ModderLords.CompatSync.Coop` and register the same way; nothing in the agent
references Coop.

## Writing a suite

```jsonc
{
  "api": 2,
  "name": "stash",
  "mode": "coop",                               // singleplayer | coop | both
  "world": "shared",                            // optional: run on core's world (decision 19); default a fresh one
  "steps": [
    // No game.onMap / game.joined / game.pause: the run's setup does those once per launch.
    { "id": "game.whoAmI", "side": "client:1", "as": "me" },
    { "id": "party.addItem", "side": "server", "as": "given", "args": { "heroName": "$me.heroName", "item": "grain", "count": 5 } },
    // The stash is opened from the town menu, so the party goes into the town first (the server moves it to the gate).
    { "id": "party.toTownGate", "side": "server", "args": { "heroName": "$me.heroName", "town": "town_EN1" } },
    { "id": "settlement.enter", "side": "client:1", "args": { "town": "town_EN1" } },
    { "id": "stash.deposit", "side": "client:1", "as": "deposit", "args": { "town": "town_EN1", "item": "grain", "count": 5 } },
    { "id": "stash.reopen", "side": "client:1", "timeoutSeconds": 180, "args": { "town": "town_EN1", "item": "grain", "times": 3, "expected": "$deposit.value" } },
    { "compare": "stash.count", "sides": ["server", "client:1"], "args": { "town": "town_EN1", "item": "grain" } },
    { "id": "some.check", "side": "server", "knownFailing": "https://github.com/.../issues/1", "continueOnFail": true }
  ]
}
```

- `side` is `server` or `client:N` in a Coop suite, `game` in a single-player one, and `game` / `player` in a
  both-ways one. A Coop suite naming `client:2` (or higher) starts that many players' games on this PC; see
  "More than one player" in WRITING-TEST-MODULES.md.
- `as` names a step for `$name.key` references (default: its id). A reference must name an earlier step.
- `timeoutSeconds` (default 60) is enforced by the game; the launcher waits 30 s longer before reporting "no result".
- A failure skips the rest of this suite unless `continueOnFail`; the next suite still runs. `knownFailing` turns a
  failure into `KnownFail` (the run still passes) and a pass into `UnexpectedPass` (the run fails, so the mark gets
  removed).
- `"api": 1` (the first format) still loads, but gets none of the run's setup: such a suite must wait for the map and
  the join and stop time itself (`game.onMap` on each side, `game.joined` on `client:1`, `game.pause` on the server),
  and it runs only when its module is picked by name. Write new suites as API 2.
- Before any step runs, every game must announce itself and have every step the suite names; otherwise nothing runs
  and the report says what is missing.

## Files in the run folder

All JSON Lines, one writer per file, UTF-8.

| File | Writer | Lines |
|---|---|---|
| `run.json` | launcher | `{api, runId, suite, token}` |
| `control.jsonl` | launcher | `{"op":"step","seq":N,"side":"client:1","step":"id","args":{...},"timeoutMs":N}`, finally `{"op":"end"}` |
| `results-server.jsonl`, `results-client-1.jsonl` | that game | first `{"op":"hello","side","api","steps":[...],"versions":{game,coop,modderlords},"refused"?}`, then per step `{"op":"result","seq","step","side","status":"pass"/"fail","message","values":{...},"log":[...],"ms"}` |
| `evidence\...` | games | dumps and screenshots; `evidence\video\` holds clips and contact sheets (`video.*` steps) |
| `report.txt`, `report.json` | launcher | the outcome |

Beside the run folders, not in one: `history.jsonl`, one line per suite and launch (Results history, above).

A game's switch value is `folder|side|token`; it refuses a run whose `run.json` token differs, and a server switch
on a player's game (or the reverse).

## Code map

| Where | What |
|---|---|
| `src/ModderLords.CompatSync/Testing/InGameTests.cs` | The hook API: `InGameTests`, `StepContext`, `StepWait`. TaleWorlds-free. |
| `.../Testing/StepRunner.cs`, `TestAgent.cs` | Runs a step's waits; reads control lines, writes results. TaleWorlds-free, linked into the tests. |
| `.../Testing/TestHost.cs`, `BuiltInSteps.cs` | The game's part: the switch, screenshot, versions; the built-in steps. |
| `.../Testing/VideoSteps.cs` | Filming: `video.*` (ffmpeg on a background thread), `camera.set` and `mission.immortal` (applied every frame from `TestHost.Tick`), `hero.equip`. |
| `src/ModderLords.Core/Testing/` | Suite parsing, the sequencer, the run folder, the report, the results history (`TestHistory.cs`), the catalog (`test --list`); the test modules in `Modules/<module>/`. |
| `src/ModderLords.Core/Smoke/SmokeRunner.cs` | `WhileOnMap` and `ExtraLaunchArguments`: the test runs inside the smoke test's join. |
| `src/ModderLords.Coop/Testing/InGameTestRun.cs` | The run: suite selection, launches, worlds, reports. Shared by the CLI and the Tests tab. |
| `src/ModderLords.Cli/Program.cs` (`test`) | Flag parsing, `--list`, `--package-check` and `--api-check`. |
| `tests/ModderLords.Core.Tests/InGameTestHarnessTests.cs` | Suite parsing, waits, and the sequencer against the real agent through a real run folder. |
| `tests/ModderLords.Core.Tests/TestHistoryTests.cs` | The results history: its lines, the `end` check's mark, appending, reading back. |

## What the first runs taught

The stash suite passes on Coop 0.1.7 with PR #263's change (11 real runs; the last two clean). Each failure on the way
was the harness, and each lesson is now in it:

- **Wait for Coop's join, not the map.** A change sent while the server still sends the join data is lost:
  `game.joined` waits for Coop's own `ClientCampaignReady`.
- **Do what the player does, exactly.** The stash is opened from inside the town (Coop's server refuses an entry from
  further than the encounter distance, so `party.toTownGate` comes first), and Done is `CloseScreen(false)` alone:
  that runs `DoneLogic` itself, and calling both sent Coop a second, stale trade that emptied the stash again.
- **A player's own hero is not in `Campaign.Characters` on their game**; steps find it by name through `Hero.MainHero`.
- **Coop's own log is empty in every run** (its logger is built before Coop sets up its log file). `game.coopLog`
  is known-failing on that, and each run keeps a copy, `coop-<side>.log`, in the run folder.
- **Trace instead of guessing.** `game.trace` logs Coop's trade and item-roster messages on both sides; it found the
  double Done in one run.

The first battle (`smithing.yumiBattle`, 2026-11-19) took a day of runs; these are what it taught:

- **A step that starts outside a battle must not name battle-only static fields.** `MovementOrder.MovementOrderCharge`
  in the step's coroutine made .NET Framework run `MovementOrder`'s static setup when the coroutine was compiled, on the
  campaign map. It reads `Mission.Current.CurrentTime`, threw, and left the type broken for the session; every battle
  after that crashed while adding its teams (`Formation.Reset`). Put such calls in a separate
  `[MethodImpl(NoInlining)]` method called inside the battle. A dump of the crashed game found it, after nine crashes
  the engine logs could not explain.
- **The player's agent comes with its AI paused.** Handed to the AI (`Controller = AI`), it stands still until
  `IsPaused` is cleared; it also needs a formation with orders.
- **A screenshot needs a camera that frames the thing.** The player's camera sits over the shoulder: a long bow is
  mostly out of frame. `MissionScreen.CustomCamera` takes a camera's lens but its position only from an entity the
  camera sits on; set above bush height.
- **It finds real bugs.** The side-camera screenshots showed the crafted yumi invisible: MS2 shipped its unpacked
  assets without their `RuntimeDataCache`. Then `ballista-coop` found that an unpacked `Assets` folder crashes the
  dedicated server on start (it has no textures, not even the fallback ones, and overflows the stack); MS2 now ships
  the yumi packed, client only, and the server's overlay now keeps a mod's unpacked `Assets` off the server too (#332,
  #333).

## Not done yet

- A run that shows the stash suite failing without PR #263. This branch cannot build the Coop adapter against the
  installed 0.1.7 (`HeroLevelChanged`, fixed by #263), and the stash put-back lives in that adapter.
- Creating and caching a world per mod set (decision 1), and `test world save`; for now a world is a `.sav` you put in
  `test-worlds`.
- The results history's summary table (`test --history`), and install fingerprints in its lines. The file is written.
- "TEST MODE" in the server's player list (decision 6); the log lines are there.
- The delivery-quest and Living Economy suites.
- Everything in v2 (above) that the build order has not reached.
- Coop battles are covered by the `session` module's `battle` suite (`battle.placeEnemy`, `battle.fight`,
  `battle.party`); a player leaving and joining again by `rejoin` (`coop.rejoin`); a server save and reload by `save`
  and `reload` (`coop.saveWorld`, `"after"`).
- A general battle step. `smithing.yumiBattle` (single player) starts a field battle against a map bandit party, hands
  the hero to the AI and counts shots and hits; its setup (encounter, deployment, AI handover, side camera) could move
  into `BuiltInSteps` for other modules.
