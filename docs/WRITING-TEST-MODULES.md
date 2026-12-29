# Writing test modules

A guide for an agent (or a person) adding tests to ModderLords' in-game test harness. The design and the reasons
behind it are in `docs/INGAME-TEST-HARNESS.md`; this file is how to do the work. To point someone else at all of
it, send them `docs/WRITING-TESTS-LINKS.md`: the same pages as full links, ready to paste into a chat.

**In one paragraph:** tests run *inside* the game, as part of ModderLords.Compat, so a test step can do anything the
game's own code can do, without a mouse. Steps are C# coroutines registered by id. Suites are JSON lists of steps.
A test module is a folder of suites for one area (`stash`, `combat`, `smithing`), and a run loads only the modules
it is asked for, plus `core`. Everything ships with ModderLords; no other mod carries test files.

## 1. Where things are

| What | Where |
|---|---|
| Test modules (suites + `module.json`) | `src/ModderLords.Core/Testing/Modules/<module>/` (embedded in the launcher) |
| General step code | `src/ModderLords.CompatSync/Testing/*.cs` (`BuiltInSteps`, `ParitySteps`, `WorldSteps`, `ErrorSteps`, `BattleSteps`, `SessionSteps`, `TakeoverSteps`, `LiveSteps`) |
| The step API | `src/ModderLords.CompatSync/Testing/InGameTests.cs` (`InGameTests.Register`, `StepContext`, `StepWait`) |
| A module's own step DLL (for steps that call a mod's code) | `src/ModderLords.Tests.<Module>/`, built into the launcher's `compat\` folder |
| Launcher side (suites, selection, sequencer, report) | `src/ModderLords.Core/Testing/` |
| The run (picking suites, launching, the reports) | `src/ModderLords.Coop/Testing/InGameTestRun.cs`, used by the CLI's `test` and the app's Tests tab |
| The Tests tab | `src/ModderLords.App/ViewModels/TestsViewModel.cs`, its `TabItem` in `MainWindow.xaml` |
| Unit tests | `tests/ModderLords.Core.Tests/InGameTestHarnessTests.cs`, `ModuleFingerprintTests.cs` |
| Run folders (results, evidence) | `%LOCALAPPDATA%\ModderLords\tests\<runId>\` |
| The results history (every suite's results, kept) | `%LOCALAPPDATA%\ModderLords\tests\history.jsonl`, or the folder `--history-dir` or `MODDERLORDS_TEST_HISTORY_DIR` names |

## 2. The loop

```powershell
# What exists, as JSON (modules, suites, the steps each names, needed mods, and whether this profile can run them)
ModderLords.Cli test --list --profile "My Mods"

# Fast: one area, single player, leave the game open when something fails
ModderLords.Cli test --profile "My Mods" --modules stash --single-player --keep-open-on-fail

# Then Coop, the same modules
ModderLords.Cli test --profile "My Host" --modules stash --world harness-vanilla

# One suite by name (module/suite, or the suite's own name when unique), or a suite file by path
ModderLords.Cli test --profile "My Host" --suite stash/stash
ModderLords.Cli test --profile "My Host" --suite C:\scratch\try-this.json

# Several suites, sharing worlds where they can: what to run after a fix
ModderLords.Cli test --profile "My Host" --suite retinues/recruit,retinues/captains
```

- **In the app:** the Tests tab lists the modules (with what each checks and needs), runs the ticked ones in single
  player or Coop, and shows a pass or fail per suite and per step. It is the same run as the CLI's; an agent uses the
  CLI.
- **Build first:** `dotnet build src\ModderLords.Cli\ModderLords.Cli.csproj` builds the in-game modules into the
  CLI's `compat\` folder, and the run installs the client copy of ModderLords.Compat itself. Run the CLI from
  `src\ModderLords.Cli\bin\Debug\net10.0\`.
- **Exit code** is 0 only when every step passed (or failed as marked known-failing). Loop on it.
- **Read the run folder,** not only the console:
  - `report.json`: every step's outcome, message, values and log lines (`report.txt` is the same for people).
  - `results-<side>.jsonl`: what each game answered, line by line.
  - `evidence\<seq>-<step>-<side>\`: the step's dumps (`ctx.Dump`), `screenshot.bmp` for a failed step on a
    player's game, `messages-<side>.txt` (every on-screen message), `game-errors-<side>.txt` and
    `game-log-tail-<side>.txt` (the game's own logs), `mods-fingerprint-<side>.txt`.
  - `coop-<side>.log`, `server-console.log` and the smoke report's log slices, in Coop.
  - Only the newest 50 runs are kept, and a crash dump only for 7 days; copy a run elsewhere to keep it.
- **Every suite's result is also kept** in `history.jsonl` beside the run folders: one line per suite and launch,
  with its module, the game and Coop versions and the version of each mod it requires. It is never pruned. Put it on
  a folder both PCs see with `--history-dir DIR` or `MODDERLORDS_TEST_HISTORY_DIR`. The format, and what a failed
  closing check means for a line, are in `docs/INGAME-TEST-HARNESS.md` ("Results history").
- **A one-off suite file** (`--suite <path>`) is the quickest way to try a step before giving it a home in a module.
- **Single player** takes about a minute (it creates a world by code each run). **Coop** takes a few minutes to start the game once,
  then about a minute per fresh world (the server restarts and the game rejoins; shared suites need none) and needs a Host profile, the dedicated server, and Coop's automatic join (no server password).
  A Coop profile whose world ModderLords generates (TAOM, or the Host tab's "generate the world" box) gets a test
  world of its own, `test-worlds\profile-<profile>.sav`, and every run starts from a fresh copy of it; the profile's
  own save is left alone. The first run generates it, as the Host tab does, which takes several minutes more; so does
  a run after the profile's mods change, or with `--new-world`.
- **The PC stays usable during a run:** the game opens in a 1280x720 window, is put back behind whatever window had
  the focus each time it takes it, and keeps running there (`--minimized` minimizes it instead). Its settings files
  are put back afterwards. A message box from the game that the harness does not know yet is left in front, since it
  waits for a person. The crash prompt is the exception: the run answers it No, ends, and keeps the crash logs (and in
  Coop the server's .NET dump) in the run folder's `crash\`. Close any running Bannerlord first: a run refuses to start beside one.
- **Before the game starts,** every DLL the launch loads, your step DLL included, is checked for calls into the game
  that the installed version no longer has. A break stops the run there, naming the call, instead of crashing the
  game. `test --profile NAME --api-check` runs only this check; `--skip-api-check` launches anyway.
- **Before a Coop server starts,** its module list is checked against the profile: a module the profile did not
  select (another tool's folder in the server's Modules folder, say) stops the run, naming it, instead of every join
  being refused.

## 3. What a step can reach

The agent runs on the game's main thread, every frame, inside the same process as the game and every mod. A step
is ordinary C# with the game's assemblies referenced, so the limit is the game's managed API, not the screen.
**Proven** below means a step in this repository already does it and has passed in a real game; **available** means
the API is there and the approach is sound, but no step does it yet: prove it with a one-off suite first.

### Game state and screens

- **Where the game is:** `GameStateManager.Current.ActiveState` is the screen's state: `InitialState` (main menu),
  `MapState` (campaign map), `CharacterCreationState`, `VideoPlaybackState`, `MissionState` (a battle or scene).
  `Campaign.Current` is null outside a campaign. *Proven* (`game.onMap`, `WorldSteps`).
- **Starting, loading, leaving a campaign:** `MBGameManager.StartNewGame(new SandBoxGameManager(...))`,
  `MBSaveLoad.LoadSaveGameData(name)`, `MBGameManager.EndGame()`, `Campaign.Current.SaveHandler.SaveAs(name)`.
  SandBox types are reached by reflection, since the agent references only the core assemblies. *Proven*
  (`game.createWorld`, `game.loadSave`, `game.toMainMenu`).
- **Any screen's buttons, without clicks:** a Gauntlet button is bound to a method on the screen's view-model (an
  `Execute...` method, or `OnNextStage`, `HandleDone`...). Find the view-model and call that method. It is the click,
  minus the mouse. *Proven*: character creation goes through every page by calling each page's own
  `CanAdvanceToNextStage()` / `OnNextStage()` (the view-model is reached from `CurrentStage.Listener`, the page's
  view; pages with no stage view-model, the face and banner editors, through the view's own `NextStage()`).
- **Game menus** (town, village, encounter menus): `Campaign.Current.CurrentMenuContext.GameMenu`,
  `GameMenu.SwitchToMenu(id)`, and a menu option's own consequence. *Proven* for entering a town and opening the stash
  as the town menu does (`settlement.enter`, `stash.deposit`).
- **Inventory and trade screens:** `InventoryScreenHelper.OpenScreenAsStash(...)`,
  `GetActiveInventoryState().InventoryLogic` to move items, `InventoryScreenHelper.CloseScreen(false)` for Done.
  *Proven* (`stash.deposit`, `stash.reopen`).
- **Pop-ups (inquiries):** `InformationManager.OnShowInquiry` reports each one; its `InquiryData` holds the
  affirmative and negative actions, so a step can answer it. Capturing is *proven* (`game.noErrors`); answering is
  *available*.
- **On-screen messages:** `InformationManager.DisplayMessageInternal` (every message), `DisplayMessage` (show one).
  *Proven* (`game.noErrors`, `game.showMessage`).

### Campaign data: read and change anything

- **Heroes:** `Hero.MainHero` (on a player's game, the player's own; it is *not* in `Campaign.Characters` there, so
  find a player's hero on another side by name), `Hero.AllAliveHeroes`, `Hero.DeadOrDisabledHeroes`, gold, level,
  `HeroDeveloper` (attributes, skills, focus, `AddPerk`), hit points and their maximum. *Proven* (`hero.*`).
- **Parties and rosters:** `MobileParty.MainParty`, `MobileParty.All`, `ItemRoster` (items), `MemberRoster` and
  `PrisonRoster` (troops), position, current settlement. *Proven* (`party.*`).
- **Items and objects:** `MBObjectManager.Instance.GetObject<ItemObject>("grain")`, likewise for `CharacterObject`,
  `Settlement`, `CultureObject`, any registered type. *Proven* (`party.addItem`).
- **Settlements, clans, kingdoms:** `Settlement.All`, `Town`, stashes, owners, `Clan.All`, `Kingdom.All`, relations,
  wars. Reading is *proven* (`stash.count`); changing them goes through the game's actions (next bullet).
- **The game's own actions,** for changes the game itself makes the same way: `GiveGoldAction`,
  `ChangeRelationAction`, `DeclareWarAction`, `MakePeaceAction`, `ChangeOwnerOfSettlementAction`,
  `AddHeroToPartyAction`, `KillCharacterAction` and the rest of `TaleWorlds.CampaignSystem.Actions`. Prefer an action
  to setting a field: actions fire the campaign events other mods and Coop listen to. *Available* (gold is *proven*).
- **Time:** `Campaign.Current.TimeControlMode` (stop it before reading numbers; `game.pause`), `CampaignTime.Now`.
  *Proven*. To let it **run** in Coop, set it on the server through Coop's own console command,
  `coop.debug.set_time_mode Play_1x` (or `Play_2x`, `Pause`): setting the mode on a player's game does not reach the
  server. *Proven* (`taom.setTime`).
- **Console commands, the game's and every mod's:** `CommandLineFunctionality.CallFunction(command, args, out found)`
  runs any `[CommandLineArgumentFunction]` command, as the developer console would: the game's `campaign.*` cheats,
  Coop's `coop.debug.*`, a mod's own. *Proven* (`party.toTownGate` runs `coop.debug.mobile_party.move_to_settlement`;
  `hero.adminLevel` runs ModderLords' `modderlords.edit`).
- **A mod's own console commands as steps:** `console.run` runs any command and checks its output (`expect`,
  `notExpect`), or one key of JSON output (`field`, `expected`). A mod built with test commands (a state dump as JSON,
  commands that set its state) needs no step DLL. *Proven* (`the-armor`, The Armor's `armor.*` commands).

### Creating things and starting fights

- **Parties and armies:** `MobileParty.CreateParty`, `CustomPartyComponent.CreateCustomPartyWithTroopRoster`,
  `BanditPartyComponent.CreateBanditParty` create a party anywhere, with any troops (`MemberRoster.AddToCounts`).
  *Proven* for villager parties (`party.spawnVillagers`); other kinds *available* (the calls exist and ModderLords'
  Fourberie code hooks them).
- **Heroes:** `HeroCreator` makes lords, companions and wanderers. *Available*.
- **Encounters and battles:** a field battle against a bandit party from the map, as a player starts one. The player's
  party moves to the bandits; `PlayerEncounter.RestartPlayerEncounter(enemy.Party, PartyBase.MainParty)`,
  `PlayerEncounter.SetMeetingDone()` and `GameMenu.ActivateGameMenu("encounter_meeting")` skip the bandits' opening
  conversation; the encounter menu's `attack` option opens the battle; a mission behaviour with `FinishDeployment()`
  is the Ready button. `PlayerEncounter` and `MapEvent` hold its state and result. *Proven* (`smithing.yumiBattle`,
  single player). Auto-resolve settles a battle without a scene. *Available*.
- **Inside a battle (mission):** `Mission.Current`, `Mission.MainAgent`, `Mission.AllAgents`. The player's agent can
  be handed to the AI: `Controller = AI`, alarmed, put in a formation with orders, and its AI unpaused (`IsPaused =
  false`; it comes paused). Count outcomes by polling: ammo left, enemies hurt or down. Check broad outcomes ("the
  archer landed hits"), never exact numbers: battles vary. *Proven* (`smithing.yumiBattle`). A `MissionBehavior` that
  sees every hit, and sped-up time, are *available*.
- **Screenshots of a thing in a battle:** `MissionScreen.CustomCamera` (the View assembly, by reflection through
  `ScreenManager.TopScreen`) takes a camera's lens, and its position only from an entity the camera sits on
  (`GameEntity.CreateEmpty`, `SetGlobalFrame`, `camera.Entity`). Put it above bush height; set it back to null after.
  *Proven* (`smithing.yumiBattle`'s side camera).
- **Video of a thing in a battle:** `video.record` films the game window to an MP4 with ffmpeg; `hero.equip`,
  `mission.immortal` and `camera.set` frame the shot. *Proven* (the `video` module's `film-gear`). See "Filming" below.
- **Custom battles** from the main menu (the CustomBattle module) test equipment and combat without a campaign.
  *Available*.

### Watching what happens

- **Campaign events,** without patching anything: `CampaignEvents.<Event>.AddNonSerializedListener(owner, handler)`
  for hero levelled up, item looted, map event ended, settlement entered, daily and hourly ticks... Remove the
  listener when the step ends. *Available*.
- **Harmony patches** to observe or count calls to any method: from a module's own DLL, which can reference
  Lib.Harmony at compile time (Bannerlord.Harmony, which nearly every modded profile loads, provides it at run
  time). The general agent itself reads Harmony by reflection only (`mods.started`). *Proven* for reading patches;
  patching from a test module is *available*.
- **Coop:** Coop's own join-finished signal (`game.joined`), its logger (`game.coopLog`), and its network messages
  (`game.trace` logs trade and item-roster messages on both sides; it found the double Done). All by reflection:
  nothing in the agent references Coop. *Proven*.
- **Files and logs:** the game's logs (`%ProgramData%\Mount and Blade II Bannerlord\logs\rgl_log_<pid>.txt`), a mod's
  own log files, the run folder (`ctx.RunFolder`, for files the launcher put there). *Proven*.

### What a step cannot reach

- **Anything outside the game process:** the TaleWorlds launcher, Windows dialogs, crash pop-ups, the Steam overlay.
  Those need screen control from outside (the computer-use tool), not a step.
- **Input itself:** a bug in keyboard focus, drag-and-drop, hotkeys or the mouse. Calling the method skips the input
  that is broken.
- **How things look:** layout, clipping, graphics. A step can take a screenshot (`TaleWorlds.Engine.Utilities
  .TakeScreenshot`; failed steps on a player's game get one automatically), but someone has to judge it.
- **The engine's native internals** beyond what the managed API exposes (rendering, physics internals).
- **The other side's memory:** a server step cannot read the player's game directly. Report values on each side and
  compare them (a compare step), or pass them forward with `$step.key`.

## 4. Rules that came from real failures

- **Do exactly what the player does,** by calling the method the button calls, and nothing more. The stash's Done is
  `InventoryScreenHelper.CloseScreen(false)` alone: it runs `DoneLogic()` itself, and a step that called both made Coop
  send a second, stale trade, which emptied the stash again. Read the view-model's bound method before guessing.
- **The server owns the world in Coop.** A change made on a player's game is overwritten by Coop's sync. Change the
  world on side `server` (or `game` in a both-ways suite), act as the player on `client:1` (`player`).
- **Wait for Coop's join, not the map.** A change sent while the server still sends the join data is lost; the run's
  setup waits on `game.joined` for you.
- **Coop's server refuses actions a real player could not do,** such as entering a town from too far away
  (`party.toTownGate` moves the party to the gate first).
- **Find a player's hero by name** across sides: its `StringId` is local (`main_hero` on every player's game).
- **Stop campaign time** before reading numbers (`game.pause`; the run's setup does it in Coop).
- **Let time run with an unstoppable mode** in single player (`CampaignTimeControlMode.UnstoppableFastForward`, as the
  game's own wait menus do): the stoppable modes stand still while the player's party holds still
  (`Campaign.TickMapTime` checks `IsMainPartyWaiting`), and a test party never moves. Retinues' `retinues.passDays`
  waited two minutes for a day that never came.
- **Answer a pop-up only once it is the one on screen.** The game shows one at a time and queues the rest, and
  `InformationManager.HideInquiry()` closes whichever is showing: a step that captured a queued pop-up and hid it closed
  the one in front, and its own then stayed open, pausing the game. The queue also outlives a world reload, so a pop-up
  one suite left open blocks every suite after it (Retinues' `retinues.giveFief` and `retinues.makeRuler` wait for
  theirs).
- **A compare passes on only `value`.** Later steps cannot read a compare's other reports (`$step.key`); run the step
  once on its own side for those, then compare.
- **Wait on conditions, never fixed times:** `ctx.Until(...)`, `ctx.Settled(...)` (a value that stopped changing).
  `ctx.Delay` passes on a fast PC only.
- **Never name a battle-only static field in a coroutine that starts outside a battle** (`MovementOrder.MovementOrderCharge`
  and the like). .NET Framework may run the type's static setup when the coroutine is compiled, on the map; it reads
  `Mission.Current`, throws, and leaves the type broken for the whole session, so the next battle crashes while adding
  its teams. Put such calls in a `[MethodImpl(NoInlining)]` method called inside the battle.
- **A crash the engine logs cannot explain needs a dump.** The run answers the crash prompt No, so the engine writes
  none. A dump of the frozen game (`MiniDumpWriteDump`, taken before the prompt is answered) read with ClrMD gave the
  managed exception and its stack at once (the `MovementOrder` crash above).
- **Make failure messages say what was seen and what was expected:** "after reopening 2 time(s) the stash holds 10
  grain, expected 5".
- **Trace instead of guessing** when a number is wrong: log the messages or events involved on both sides, then
  read them.

## 5. Writing a step

```csharp
using ModderLords.Testing;

InGameTests.Register("stash.count", StepSide.Any, StashCount);   // id: area.verb, unique across ModderLords

private static IEnumerable<StepWait?> StashCount(StepContext ctx)
{
    yield return ctx.Until(() => Campaign.Current != null, "the campaign");          // wait on a condition
    var town = Settlement.Find(ctx.Arg("town"));                                     // arguments arrive as text
    ctx.Assert(town != null, $"there is no settlement {ctx.Arg("town")}");           // fail with what was seen
    yield return ctx.Settled(() => Count(town!, ctx.Arg("item")), "the stash count"); // stopped changing for 2 s
    ctx.Report("value", Count(town!, ctx.Arg("item")));                              // read by compares and $refs
    ctx.Dump("stash", Describe(town!));                                              // evidence file
}
```

- **Sides:** `StepSide.Server` changes the world, `Client` acts as the player, `Any` reads state (what compares use).
  In single player (side `game`) every step runs.
- `yield return null` waits one frame. Any exception fails the step with its type and message.
- `ctx.Report(key, value)`: later steps read it as `"$stepName.key"`; a compare reads `value` from every side.
- `ctx.Log(line)` goes into the result and is printed under a failed step; `ctx.Dump(name, text)` writes
  `evidence\...\name.txt`; `ctx.State` is shared by one side's steps in a run; `ctx.RunFolder` is the run folder.
- **Register** general steps in `BuiltInSteps.Register()` (or a sibling class it calls). Registering costs a
  dictionary entry; nothing runs outside a test run.
- **Coop types:** never reference Coop from these files. Reach Coop by reflection, as `CoopWatch` and `game.trace` do.

## 6. Writing a suite

```jsonc
{
  "api": 2,
  "name": "deposit-and-reopen",
  "description": "Items put in a town stash with Done stay there through three reopenings.",
  "mode": "coop",                                  // singleplayer | coop | both
  "requires": [ { "id": "CoopWarehouses", "version": ">=1.2" } ],
  "errorPatterns": [ "\\[Warehouses\\].*failed" ],   // extra on-screen errors game.noErrors fails on
  "steps": [
    { "id": "game.whoAmI", "side": "client:1", "as": "me" },
    { "id": "party.addItem", "side": "server", "args": { "heroName": "$me.heroName", "item": "grain", "count": 5 } },
    // The stash is opened from the town menu, so the party must be in the town; the server moves it to the gate first.
    { "id": "party.toTownGate", "side": "server", "args": { "heroName": "$me.heroName", "town": "town_EN1" } },
    { "id": "settlement.enter", "side": "client:1", "args": { "town": "town_EN1" } },
    { "id": "stash.deposit", "side": "client:1", "as": "deposit", "timeoutSeconds": 120, "args": { "town": "town_EN1", "item": "grain", "count": 5 } },
    { "compare": "stash.count", "sides": ["server", "client:1"], "args": { "town": "town_EN1", "item": "grain" } }
  ]
}
```

- A **both-ways** suite (`"mode": "both"`) names sides `game` (changes the world) and `player`; in single player both
  are the game, in Coop the server and `client:1`. A step can carry `"mode": "coop"` or `"singleplayer"`. Compares are
  left out in single player.
- The run's setup puts the world in place: in single player it makes or loads the world and reloads it fresh before
  each suite that needs one; in Coop it waits for the join and stops time. Do not repeat those steps.
- **Coop suites share worlds unless they cannot.** Restarting the server and joining again takes about 2.7 minutes,
  longer than most suites' checks (measured 2026-12-22: 58 minutes of checks in a 187-minute run). So a Coop run puts up to 8
  suites of a module in one world, one after another. Write every suite for that:
  - Read "before" and check the change. Never assume starting gold, items, troops, relations or options.
  - Put back what later suites would trip on. In step code, call `ctx.OnSuiteEnd("option X", () => ...)` before the
    change; `game.tidy` runs it before the next suite.
  - End with the player on the map: leave the town, finish the battle, answer the pop-up.
  - Check that the thing under test happened in *this* suite. A value an earlier suite left can make a check pass.

  New players, two players, save and reload, `coop.rejoin`, and a suite with its own world keep one each without
  asking. Say `"world": "fresh"` for a suite that changes the world for good (a kingdom founded, a preset picked).
  Say `"world": "first"` when it only needs to come before others (it needs a lord with no feud, a realm with no
  faction): it starts a world, and suites that do not mind follow it, so it costs no rerun.
  A suite that fails in a shared world runs again alone in a fresh one, and that result counts. The run's last lines
  name it: find out why, since it is either a bug that shows only in a used world or a suite to mark or fix. A crash,
  a hang, or an error the closing check finds still fails the run.
- **Spend game time where it tells you something.** After a fix, run the suites it touches (`--suite a,b`), not the whole
  module. Run the module once before the PR. `--fresh-worlds` gives every suite its own world: use it before a
  release, or when a shared result looks odd.
- `"world": "shared"` runs the suite on core's world, after core and the other shared suites (no reset, and in Coop
  no launch of its own). Then it must not assume starting values: read "before" and check the change (`stash.deposit`
  adds to what the stash held; `hero.adminLevel` takes `by`), and put back settings later suites would see
  (`rules.set` reports `before`). Unlike the grouping above, it holds in single player too.
- `"world": "<name>"` starts the suite on `test-worlds\<name>.sav`, copied fresh, in both modes, also when the run is
  given another world with `--world`. A Coop suite can name a world a single-player `game.keepWorld` made: the server
  hosts it as an imported save, with no players in it (`retinues/hosted-edit`, then `retinues/hosted-check`, each run
  by name).
- **A new world and an ongoing one.** A mod that keeps data in saves needs both: a fresh world (the default: the
  first time the mod meets a campaign) and a save made on its last release (an *upgrade world*: what players load
  after updating). `"world": "upgrade"` (single player, `"mode": "singleplayer"`) runs the suite once on each kept
  `test-worlds\upgrade-<ModId>-<version>.sav` of a mod it requires, as `suite@version`; with none kept it is left out,
  saying so. A world saved on a newer game than the one installed is left out the same way (an older game crashes
  loading it), so keep upgrade worlds on the game version you test on. Make one with a `"manual": true` suite (it runs only by name) that sets the world up and ends with
  `game.keepWorld` (`upgradeOf: <ModId>`), run on the released build: the launcher keeps the save when the run ends.
- **Save and reload in Coop** takes two suites and two launches. The first ends with `coop.saveWorld` on `server`
  (`world`: a name), which names the world to keep. The kept save is the one the server writes as it shuts down at
  the end of the launch, with Coop's session file (which player plays which hero) beside it; the launcher keeps both
  under test-worlds. (Coop's `coop.debug.save.save_as` only queues a save on a dedicated server, and it never ran.) The second suite says
  `"after": "<first suite>"` (same module, `"mode": "coop"`, no `"world"`): it runs in the next launch, a new server
  started on that save and a new player's game joining it, and reads the first suite's values as
  `"$<suite>/<step>.key"`. Without the first suite in the run, or when it kept nothing, it is left out or skipped.
  `session/save` and `session/reload` are the example.
- **A new player in Coop:** a Coop run starts most fresh-world suites from its hero save, where the test player's hero
  already exists, so a suite's world is fresh but the player is not new to it. A suite that checks the join itself or
  a character just made says `"newPlayer": true` (core and the `session` suites do) and starts from the plain world.
  On the run's world (the profile's save, always a fresh copy, or `--world`) the test players are taken out of Coop's
  session file first, so the player makes a character even when the world was saved with them in it; a launch where
  none is made fails with `harness.newPlayer`. A suite's own `"world"` keeps its players, as `session/takeover-reload`
  needs.
  The character is made with a random culture; `"playerCulture": "<culture id>"` (such as `battania`) picks one, and
  such a suite starts its own launch. `retinues/join-setup` is the example.
- **Taking over a single-player hero:** a Coop suite with `"takeover": true` imports its world (one kept in single
  player) with the test player chosen to take over its character, as the Saves tab does. `session/takeover-setup`,
  `session/takeover-check` and `session/takeover-reload` are the example, run one after another with `--suite`.
- **Leaving and joining again in Coop:** `coop.rejoin` on `client:1` leaves to the main menu (Coop ends its session
  when the game ends) and joins the same server through Coop's automatic join, waiting for Coop's join-finished
  signal. It fails if the player comes back as a different hero (`session/rejoin`).
- **Another join port in Coop:** `"joinPort": 4277` starts the suite's server on that port instead of the profile's,
  with Steam off (ModderLords keeps a server hidden on Steam on UDP 4200). The suite gets a launch and a game of its own.
  The launcher checks the port is open once the server serves (`harness.joinPort` in the report), since a join alone
  does not show it (`session/join-port`).
- **More than one player:** a Coop suite that names `client:2` (or `client:3`...) starts that many players' games on
  this PC, all at once, each joining the server as a player of its own and making its own character (`players/two`).
  - Such a suite runs only when its module is picked (`--modules players`) or the suite is named, never in a plain
    run, and it starts a launch of its own (even with `"world": "shared"`). Its games close with that launch.
  - In a test run only, client:N (N of 2 or more) reports its own Coop player id: the account's id with `-N` added,
    set by ModderLords.CompatSync.Coop (`TestPlayerId`) after Coop sets its own. Without the test switch nothing
    changes. Two games on one Steam account would otherwise be the same player to the server.
  - Each game keeps its own logs in the run folder: `coop-client-N.log`, `results-client-N.jsonl` and
    `ModderLords.Compat-client-N.log`. Another mod's own log (Retinues' `debug.log`, say) is one file for every game
    on the PC.
  - `game.whoAmI` with `notHeroName` checks this player's hero is not another player's. To check that one player does
    not see another's change, read each side with an expected value: a compare asserts the sides agree.
  - Each game is a whole Bannerlord: a server and two games fit in 64 GB of RAM, but expect a slower PC to struggle.
- **A field battle in Coop:** `battle.placeEnemy` (server, `heroName`, optional `escort`: that many of the hero's
  culture's troops join the party first; optional `alone: true` moves other parties near the player out of reach, so
  no lord or patrol joins the battle) brings the nearest map bandit party beside the player; `battle.fight`
  (player, `enemy`, optional `men` to wait for the escort to sync, `battleSeconds`, default 180, and `lingerSeconds`
  to stay on the field after winning) gives the engage
  order a map click gives (with `attacked: true` it gives none and waits for the bandits to attack, for a test whose
  mod sends them at the player; with `mortal: true` the hero can fall, and a lost battle reports `lost` and leaves
  the defeat menus to later steps), picks Attack and Ready, hands the hero (invulnerable) and the troops to the AI, waits for the
  bandits to fall and leaves the encounter; compare `battle.party` on both sides after (`session/battle`). Give the
  player an escort: a new character alone can take more than eight minutes against a dozen looters. A test that reads
  what the player's troops earned needs `alone`: an allied lord's army that joins takes every kill.
- **Pop-ups during a run:** a pop-up with only an "Ok" button is closed as soon as it shows, and so are the known
  question pop-ups listed in `ErrorSteps.KnownPopups` (with their negative button). Every one stays in the messages
  `game.noErrors` reads. A mod pop-up that asks a question and pauses the game needs adding to that list.
- **Save and reload** in single player: `game.save` (`name`), `game.toMainMenu`, `game.loadSave` (`name`), then check
  what survived. Give the suite a fresh world (`continuity: true`), not a shared one.
- `continueOnFail` keeps going after a failure; otherwise a failure skips the rest of *this* suite only.
- `knownFailing: "<issue link>"` marks a step expected to fail until an upstream fix: it shows `[known]`, and a pass
  becomes `UnexpectedPass`, which fails the run so the mark gets removed.
- The full format, sides and file layout: `docs/INGAME-TEST-HARNESS.md` ("Writing a suite", "Files in the run folder").

### Filming a model or an effect

To judge how gear, a particle effect or an animation looks in motion, film it: `video/film-gear` is the pattern.

```jsonc
{ "id": "hero.equip", "side": "game", "args": { "items": "my_helmet my_cuirass my_boots" } },
{ "id": "mission.immortal", "side": "game" },
{ "id": "camera.set", "side": "game", "args": { "distance": 3.5, "angle": 30, "orbitSeconds": 16 } },
{ "id": "video.start", "side": "game", "args": { "name": "gear", "seconds": 16, "inMission": true, "afterSeconds": 5, "sheetEvery": 2 } },
{ "id": "battle.placeEnemy", "side": "game", "as": "enemy", "args": { "heroName": "$me.heroName", "escort": 6, "alone": true } },
{ "id": "battle.fight", "side": "game", "timeoutSeconds": 600, "args": { "enemy": "$enemy.value", "lingerSeconds": 25 } },
{ "id": "video.wait", "side": "game", "args": { "name": "gear" } },
{ "id": "camera.set", "side": "game", "args": { "off": true } }
```

- **`video.start`** records in the background and passes at once, so the battle (or any other steps) runs while it
  records; **`video.wait`** with the same `name` waits for the clip and fails if there is none. **`video.record`** is
  both in one step, when nothing else needs to happen meanwhile. Arguments: `name` (default `clip`), `seconds` (10),
  `fps` (30), `inMission` (wait for a mission with the player's agent before starting) and `afterSeconds` (how long
  after that, default 2), `sheetEvery` (seconds between the contact sheet's stills; off by default), `ffmpeg` (a path,
  when it is not found).
- **Output:** `evidence\video\<name>.mp4` in the run folder, `<name>-sheet.png` beside it (stills 320 px wide, four
  to a row: read it to check the clip without watching it), and ffmpeg's output in the `video.wait` step's evidence.
- **`camera.set` and `mission.immortal` are armed, not one-off:** they hold in every mission from then on, applied
  each frame, until `camera.set` `off: true` / `mission.immortal` `on: false`. Set them before the step that starts
  the battle. The camera follows the player's agent: `angle` degrees round from where it faced when the shot started
  (0 in front, 90 at its side, 180 behind), `distance` m out (4), looking at `height` m up its body (1.2, and 1.3 m more on a horse) from `rise` m
  above that (0.6), vertical `fov` in radians (0.9), and `orbitSeconds` for one full turn round it (0 holds still).
- **`hero.equip`** puts items on the battle gear of the main hero (or `heroName`), each in the slot its type takes;
  weapons, shields and ammo fill the weapon slots in order. `onFoot: true` empties the horse and harness slots, so
  the hero starts the battle on foot. Single player is proven; in Coop it runs on the server.
- **The PC:** ffmpeg must be on PATH or installed by winget (`winget install Gyan.FFmpeg`; the step also looks in
  `%LOCALAPPDATA%\Microsoft\WinGet\Links`). The capture is the desktop region under the game window's client area
  (gdigrab's capture of the window itself gave black frames), so for the clip's length console windows are minimized
  and the game window is shown above the others, without the focus, then put back (minimized again under
  `--minimized`). It needs the signed-in desktop: over SSH (EtherCat's scheduled-task launch is fine) or a minimized
  remote desktop, Windows refuses the capture ("Failed to capture image (error 5)"); the step retries for up to twice
  the clip's length, at least a minute. Do not film while someone is using the PC: the game covers their screen.
- **What it logs:** `ffmpeg-<name>.txt` in the `video.wait` step's evidence lists each attempt, the window restore,
  and any other program's window above the game over its area (what a black box in the clip would be). The same log is written beside the clip as `<name>-ffmpeg.txt`.
  While it records, the game window is put back on top four times a second, so a window that opens later (a
  Steam pop-up) is covered by the game again within a frame or so; it is still logged. The Steam overlay's own
  notices are drawn inside the game and do show.

## 7. Making a module

1. **Folder** `src/ModderLords.Core/Testing/Modules/<id>/` with a `module.json`:

   ```json
   {
     "id": "combat",
     "title": "Combat",
     "description": "A battle started by code ends, and its casualties and loot read the same on the server and the player's game.",
     "requires": [ ]
   }
   ```

   `description` is what the Tests tab and `test --list` show: say what the module checks. `requires` lists the mods
   every suite in it needs (with optional version ranges); without them in the profile the module is unavailable, not
   failed. A module for one mod can add `"package": { "atLeast": { "": 1200, "ModuleData/Dyes/masks": 1000 } }`: the
   fewest files a release zip of that mod must hold under each path, which `test --package` checks before publishing
   ([RELEASING-A-MOD.md](RELEASING-A-MOD.md)).
2. **Suites** beside it, one file per suite (`<name>.json`). They are embedded in the launcher by the folder, with no
   project change.
3. **Steps:** general steps go in `src/ModderLords.CompatSync/Testing/` (a new `<Area>Steps.cs`, registered from
   `BuiltInSteps.Register()`).
4. **Only when steps must call a particular mod's code** (MS2's catalog, MA2's armour builder), give the module its
   own DLL instead, so nothing breaks when that mod is not installed:
   - a project `src/ModderLords.Tests.<Module>/` targeting what `ModderLords.CompatSync` targets (net472), referencing
     `ModderLords.CompatSync` and the mod's own DLL **at compile time only** (`Private="false"`), and built into the
     launcher's `compat\` folder;
   - a public static class `ModderLords.Tests.<Module>.Steps` with `public static void Register()` that calls
     `InGameTests.Register(...)`;
   - `"steps": "ModderLords.Tests.<Module>.dll"` in `module.json`.

   The agent loads it only when the run picked the module and the mod is loaded on that side; a side without the mod
   skips it with a note, and a DLL that will not load, or registers nothing, stops the run before any step. The first
   such module (`retinues`) sets up the build wiring; copy it: a `<Mod>RefDir` / `Has<Mod>Assemblies` pair in
   `Directory.Build.props` (the project builds only where the mod is installed, so CI and other PCs skip it), a
   conditioned `ProjectReference` and a `Copy` into `compat\` in both `ModderLords.Cli.csproj` and
   `ModderLords.App.csproj`. Reach anything only some versions of the mod have (another fork's API, its screen
   types that need UIExtenderEx to compile) by reflection, so the DLL builds against any installed copy.
5. **A health step** for a mod's module: register `<ModId>.health` (side `Any`), reporting what the mod loaded as its
   `value` (a catalog's size and hash, say). The core suite's `mods.health` runs every one on every side and compares
   them, in every run that loads the module.
6. **Unit tests:** `The_built_in_suites_are_grouped_into_test_modules_with_core_first` lists the module ids: add yours.
   Test any pure logic (parsing, formatting, a rule) in `tests/ModderLords.Core.Tests/` by linking TaleWorlds-free
   files, as `ErrorPatterns.cs` is.

## 8. Before opening a PR

- `dotnet test` green.
- The module run in the game in every mode it supports (single player and Coop), with the run ids in the PR
  description, and a failure seen at least once where that is cheap (a `knownFailing` self-test, as for
  `game.noErrors`): a check that has never failed may not be checking.
- `docs/INGAME-TEST-HARNESS.md` updated where the module adds steps or changes a rule; this guide where it adds a
  way of reaching the game.
- Follow `AGENTS.md`: a branch from `origin/main`, one PR per change, merge only on the maintainer's word.
