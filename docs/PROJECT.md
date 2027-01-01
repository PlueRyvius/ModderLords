# ModderLords: project page

The one page that says what is true now. Last checked on 29 December 2026 against version 1.29.2 (commit `bd1b371`), by reading the code and documents.
Size limit: 8,000 characters. To add something, shorten or remove something else.

## Part 1: In plain words

**What it is.** A free Windows app for people who play Mount & Blade II: Bannerlord with mods, or host it in co-op. It does two jobs:

1. **Mod loader.** Pick mods, put them in order and start the game with exactly those.
2. **Co-op host.** Run the official Bannerlord Coop server with your mods on it, on your own PC or a Linux machine.

**Why it exists.** In co-op, the server runs the world and players' games follow it. Most mods were written for one player, so in co-op they do nothing or put players out of step. Most of the work here goes into fixing that.

**Versions it works with.** Bannerlord 1.5.7 with Coop 0.1.9 or 0.1.8, and Bannerlord 1.4.8 with Coop 0.1.7.

**How well mods work in co-op**

| Mod | State |
|---|---|
| The Age of Men (TAOM), Living Economy, Improved Garrisons | Work with Settings sync on, with some limits |
| Modular Smithing 2, CoopMarriage, CoopModPatch | Work |
| Bellum Civile, Fourberie | Partly work |
| Diplomacy, Europe 1100 | Don't work on the server |

**Settings sync** sends the host's mod settings to every player who joins. New profiles have it turned on (**Server** tab). The app's **Supported mods** tab has the full list, with each mod's limits.

**Where it stands**

- **Next priority: Live Servers.** Finish the five open checks under "Before a public listing" in [LIVE-SERVERS](LIVE-SERVERS.md), then open the servers to more players.
- The first public test server, Lab Rat 1, is listed in the app.
- Paused: automatic fixes meant to work for any mod. They sit behind the **Experimental compatibility** switch, which is off by default.

**Big decisions, and why**

| Decision | Why |
|---|---|
| Never change a player's mods, saves or the official server | Updates keep working, and nothing of theirs gets broken. The app uses links and private copies instead. |
| Give important mods their own support | Automatic fixes for every mod only went so far. |
| Release compat files separately from the app | A server and its players can match versions without everyone updating the app. |
| Ask the maintainer before every release | Every installed copy is offered a new release straight away. |

## Part 2: For agents and developers

**Read first:** [AGENTS.md](../AGENTS.md) has the working rules, and wins if this page disagrees with it.

**Main parts** (C#, .NET 10, WPF; in-game modules are .NET Framework 4.7.2)

| Where | What it does |
|---|---|
| `src/ModderLords.Core` | Mod loader, profiles, compat database, updates. **Must never reference Coop.** |
| `src/ModderLords.Coop` | Prepares, starts and watches the server |
| `src/ModderLords.App`, `ModderLords.Cli` | The desktop app, and the same engine from a command line |
| `src/ModderLords.Remote` | Servers on Linux machines, over SSH |
| `src/ModderLords.Compat` | **Not the module of the same name.** It holds the server guards, which stop pop-ups and screens crashing the server. Module id: `DedicatedServer.ModderLordsCompat` |
| `src/ModderLords.CompatSync` and `.Coop` | The module the server and players load. Module id: `ModderLords.Compat`. Only the `.Coop` half touches Coop. |
| `coop-compat/` | Co-op modules for Bellum Civile and Living Economy, shipped with the app. **Change these**, not the older copies in `CompatSync.Coop`, which stay off when these are loaded. New compat for a mod goes here too. |
| `src/ModderLords.Foundry` | The maintainer's tool; not in releases |
| `worker/`, `tools/report-triage` | Online services: reports, compat records, commissions board |

**Build and test**

```powershell
dotnet build src/ModderLords.App/ModderLords.App.csproj
dotnet test tests/ModderLords.Core.Tests/ModderLords.Core.Tests.csproj
dotnet test tests/ModderLords.App.Tests/ModderLords.App.Tests.csproj
```

- Close any running ModderLords before you build.
- CI has no game and no Coop, so it can't build `CompatSync.Coop` or show that a mod works in play. Build that part on a PC with Coop installed.
- Check game behaviour with the in-game tests (`ModderLords.Cli test`). A suite is one set of steps; a test module is a group of suites. After a fix, run only the suites it touches, then the whole test module once before the pull request.
- For a screen change, run the app and look at it.

**How a change reaches players**

The package script refuses a release whose module changed without a new version. An agent merges a pull request only when the maintainer says so for that one, even if it's green.

| You changed | How it ships | Version to raise |
|---|---|---|
| The app, or the server guards | App release | `Directory.Build.props` |
| `ModderLords.Compat` (`CompatSync`, `CompatSync.Coop`, `Operations` or `src/Shared`) | App release, or a compat release on its own | `src/ModderLords.CompatSync/_Module/SubModule.xml` |
| A module in `coop-compat/` | The same two ways | Its own `SubModule.xml` |
| `compat-db.json`, `verified-profiles.json`, `compat-releases.json` or `live-servers.json`, in `src/ModderLords.Core` | **On merge, with no release.** The app fetches them when it next starts; the server list, also when its tab opens. | None |

- Publishing any release needs the maintainer's yes. A compat release goes live when its entry in `compat-releases.json` is merged.
- Every change to `live-servers.json` needs a yes to that exact change.
- **A test server's mods** are listed in `live-servers.json`. Update the server first, check that it runs and can be joined, then change the list.

**Traps**

- **Don't edit `compat-db.json` by hand.** Edit the mod's file in `compat-records/`, then rebuild it as COMPAT-RECORDS shows.
- **Never rename a network message type.** Its name is its identity, so old and new versions would stop talking.
- **Never delete recursively under `overlay` or `client-launches`.** They link to real mod folders, and TAOM's files were once wiped, apparently that way. Remove the links first.
- **After a Coop update, check the logs** in `Documents\Mount and Blade II Bannerlord\Configs\ModLogs`. A changed Coop part turns a feature off with only a log line.
- **Never copy code from Bannerlord Coop or HexTool.** Their licences don't allow it.

**Keeping documents true.** A change people can see updates `docs/HOW-IT-WORKS.md` in the same pull request, because Part 1 of that document is the app's built-in help. Update `README.md` too if it describes what changed.

## Where to look next

| To learn about | Read |
|---|---|
| Every feature, and how it works underneath | [HOW-IT-WORKS](HOW-IT-WORKS.md) |
| Writing in-game tests | [WRITING-TEST-MODULES](WRITING-TEST-MODULES.md) |
| Where the app keeps its files (mostly `%LOCALAPPDATA%\ModderLords`) | [README, Where things live](../README.md#where-things-live) |
| Making a release | [RELEASING](RELEASING.md) |
| Changing a mod's compat record | [COMPAT-RECORDS](COMPAT-RECORDS.md) |
| Bugs that only happen on the server | [HEADLESS-MAP-ANSWERS](HEADLESS-MAP-ANSWERS.md) |
| Bellum Civile support | [BELLUM-COOP-COVERAGE](BELLUM-COOP-COVERAGE.md) |
| Test servers | [LIVE-SERVERS](LIVE-SERVERS.md) |
| The Foundry | [FOUNDRY](FOUNDRY.md) |
| Coop compat modules | [the rules](../coop-compat/README.md), [COMPAT-KIT-PLAN](COMPAT-KIT-PLAN.md) |
