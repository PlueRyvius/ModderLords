# Standalone Coop compat modules

Each folder here is a normal Bannerlord module that makes one mod work in Bannerlord Coop. The built module works
**without ModderLords**; ModderLords also ships it and adds it after its mod by itself.

| Mod | Module | Its Coop part |
| --- | --- | --- |
| Bellum Civile | `BellumCivileCoopCompat` | `BellumCivileCoopCompat.Net` |
| Living Economy | `BetterEconomyCoopCompat` | `BetterEconomyCoopCompat/Coop` |

## One mod, one module

**New Coop compat for a mod goes in a module of its own here**, from the first line. Don't add a mod's layer to
`src/ModderLords.CompatSync.Coop`.

- **Fourberie** is still a layer in there and moves out as its own piece of work. Fixes to it stay there until then.
- **TAOM** is too, and stays: its team ships its own compat, and ours is being retired. Fixes only.
- **A mod we forked**, such as Retinues, keeps its compat in the fork.
- **A compat record alone** (role, settings, recipes) needs no module. Make one when the mod needs code.
- What helps every mod, such as settings sync, belongs in ModderLords.Compat.

Code that several modules need is copied between them today. [docs/COMPAT-KIT-PLAN.md](../docs/COMPAT-KIT-PLAN.md) is the
plan for sharing it.

## Rules for a module

- **Its own `SubModule.xml` and entry point.** No dependency on ModderLords.Compat or any other loader.
- **The module's DLL references only the game and Harmony** (and libraries the game ships). It reads Coop by reflection.
  A missing Coop type logs once and turns that patch off. It must load in single player.
- **Prefer Coop's own sync.** Where the server can do the work and Coop carries the result, send nothing.
- **Its own network messages when Coop can't carry it**, such as a player's click or the mod's own records. Then:
  - They live in a second DLL, the Coop part, which references Coop. The module loads it by hand once Coop is there.
  - They are in the module's own namespace, and no other module has a message with the same full name. Coop numbers
    messages by that name and silently ignores the second of two.
  - Never rename or move one after a release. Every message carries a protocol version, and a side that gets another
    version ignores or refuses it.
  - The server takes the sender from the connection, never from the message.
- **Stays out of Coop's join check and connection flow.**
- **Source only.** `bin/` and `obj/` are never committed. `Build.cmd` builds the module and zips it into
  `artifacts/compat`.

When a module is loaded, ModderLords.Compat leaves its own copy of those patches off. It can plug launcher-only extras,
such as chat notices, into the module's public `Hooks` class.

## Adding a module

Besides the folder, name the module in each of these, or ModderLords won't ship, add or recognise it:

| Where | What for |
| --- | --- |
| `LaunchSession.CompanionModules` (`src/ModderLords.Coop/Launch`) | Adds it after its mod, on the server and for players |
| `CompatReleases.Modules` (`src/ModderLords.Core/Compat`) | Lets it be released without an app release |
| `PlayerReports.LauncherModules` (`src/ModderLords.Core/Reports`) | Reports know players don't update it by hand |
| `JoinRefusalNotice.OwnModules` (`src/ModderLords.CompatSync`) | Explains a refused join over its version |
| `FoundryStore.DefaultShipped` (`src/ModderLords.Foundry.Core`) | The Foundry's Maintenance tab |
| `$CompatModules` (`scripts/compat-modules.ps1`) | Builds and ships it, and checks its version went up with its code |
| A test module (`src/ModderLords.Core/Testing/Modules`) | Its in-game suite: [WRITING-TEST-MODULES](../docs/WRITING-TEST-MODULES.md) |

Then its compat record (`compat-records/`) and its entry in `src/ModderLords.Core/supported-mods.json`.

## Building and testing

The modules are not part of the ModderLords solution or CI: each builds against the local game install. Test every
change in a real Coop game, a dedicated server with a joined client, before calling it done.
