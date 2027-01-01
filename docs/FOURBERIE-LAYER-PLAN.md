# Fourberie co-op layer: investigation and plan

Fourberie (module id `Fourberie`, Workshop 2875710877, Nexus 2969) under Bannerlord Coop. Reviewed at **v1.4.8.2**
(`Fourberie.dll` SHA-256 `6c73723c6129933a170e63e6d7aaabe4e37bb4ca847206b1878041197e7cce89`, built 2026-09-29),
against ModderLords `ba821db` (1.2.1), Coop source `97420dc` (2026-10-01) and the installed Coop **0.1.5** Workshop
build. Status: **phases 0–5, 6a and 6b done; the server side passes a live self-test on the real dedicated server (no client yet); 6c (fights) and 7 to do.**

The per-line analysis (entry-point matrices with line numbers, `_crimeValue` key legend, mutation catalogue) is kept
outside the repository, because it is derived from a decompile: `D:\Work\Claude\Tech Support\_fourberie-analysis\`
(A1 core behaviour, A2 sub-features, A3 bandits/safe house/pit fights, A4 models/missions/UI, A5 Coop internals).

## What Fourberie is

A single-player "criminal empire" mod. The player builds a crime base (a town or a hideout safe house) with a "lads"
party, then runs scams, protection, extortion, robbery, larceny, insurance scams, sabotage, incited riots, caravan
ambushes, notable extortion and greedy-militia jobs. There is also:

- a Scheme Room for bribing, blackmailing, poisoning, kidnapping or murdering two tracked victim heroes;
- gang rivalry, domination and partnership, and alley and workshop territory;
- bandit diplomacy (support bandit cultures, escort parties, "War Dog" contracts);
- pit fights;
- prison breaks and stealth missions in lords' halls and prisons;
- AI kingdom leaders offering contracts;
- clans scheming back against the player.

Shape of the code:

| | |
|---|---|
| Behaviours | 9 campaign behaviours (`AddOnHS` only with Homesteads Reloaded). Only `FourberieBehavior` saves anything. |
| Saved state | 36 **`public static`** fields on `FourberieBehavior`, written by its one `SyncData`: dictionaries keyed by settlement/clan/role strings, `Dictionary<int,int> _crimeValue` used as ~60 flags/counters, live `Hero`/`MobileParty`/`Settlement` references, one `List<TroopRosterElement>`. The other behaviours' statics are transient scratch. |
| Models | 14 game-model wrappers (clan finance, crime, loyalty, security, food, access, diplomacy, military power, speed, prices, death, damage, donation, party transition). |
| Harmony | **None.** |
| UI | Three Gauntlet screens (`CriminalVM`, ~90 bound commands), opened by a hotkey polled in `Main.OnApplicationTick` only while `MapScreen` is on top. Map notifications (`MapNotifGrudgeData`, saveable). |
| Missions | Mission logics added in `OnMissionBehaviorInitialize`, all gated on `Mission.Current`/`Agent.Main`. Safe house and pit fight inject a `Location` into the settlement's private `_locations` by reflection, then call `SandBoxMissions.OpenVillageMission`. |
| Settings | `FourberieConfig.xml` via `XmlSerializer` into `Settings.Instance`: 14 key bindings + 4 gameplay switches (`MinorFactionRecruitment`, `HealButtonInTown`, `HealButtonInHideout`, `GoodFortuneButton`). |
| Manifest | One submodule tagged `DedicatedServerType=none`; depends on `StoryMode`. |

**The defining fact: Fourberie is all about "the player".** Almost every tick, event handler and command ends up acting
on `Hero.MainHero` / `Clan.PlayerClan` / `MobileParty.MainParty`, or on the single `_crimeBase`. The core file has no
genuinely player-independent simulation. Even the "clans scheme against you" loop iterates every clan only so that it
can hit the one player. The only world-wide logic is in `FourbBanditBehavior.FOnDailyTickParty` /
`FOnDailyTickSettlement`, which walk every bandit party and hideout, and `FourbContractBehavior`'s offers from AI rulers.

## How it behaves under Coop today

ModderLords' **Run** role already strips the `DedicatedServerType=none` tag, so the server loads `Fourberie.dll`
(seen in the 2026-09-25 launch logs). The server ships the Gauntlet/SandBox.View assemblies in Coop's server bin, so
type loading is fine. Every UI and mission path is gated behind a map screen or `Mission.Current`, so the DLL is
headless-safe as long as nothing calls into those paths. Release 1.0.7 already added the missing
`Dictionary<int, CampaignTime>` save container that Fourberie needs (`SaveableTypeCompatDefiner`).

What actually happens, using Coop facts verified in source (A5, file and line references there):

1. **Clients get only the general ticks.** Coop skips `CampaignPeriodicEventManager.TickPeriodicEvents` on clients, so
   no per-party, per-settlement, per-hero or per-clan tick handler of *any* mod runs there. The general hourly, daily
   and weekly events come from `OnTick` instead and **do fire on clients** (corrected for Coop 0.1.9; this said they
   did not). Left alone, those Fourberie handlers run on the server and again on the player's game, so the layer skips
   every timed handler on a player's game (`FbTicks.SkipOnCoopClient`).
2. **On the server, "the player" is an idle placeholder.** Coop substitutes the main hero only while it processes a
   specific player's request. So on the server Fourberie runs one criminal empire for nobody: the placeholder has no
   base, and its revenge loop targets the placeholder's companions.
3. **Each client holds its own copy of the statics.** Each client gets them from the server's save at join (the
   placeholder's empty book). It then mutates them locally from menus, dialogs, the Gauntlet screen and missions, and
   loses them at the next join.
4. **World changes from client code are mostly lost:**
   - **Blocked on the client:** `GiveGoldAction`, `ChangeRelationAction`, `KillCharacterAction`,
     `TakePrisonerAction`, `DestroyPartyAction` and `Alley.SetOwner` do nothing there.
   - **Silent drift:** direct writes to `Town.Security/Loyalty/Prosperity/FoodStocks`, militia and `Hero.Gold` change
     the local copy only, are never sent, and drift apart between machines.
   - **No sync at all:** `ChangeCrimeRatingAction` has no Coop patch (upstream #3234, open).
5. **Client-created heroes, clans and parties are phantoms.** Coop intercepts every registered type's constructor,
   so `MobileParty.CreateParty` or `BanditPartyComponent.CreateLooterParty` on a client builds a party that only that
   client ever sees. Coop also syncs only its eight vanilla party-component types.
6. **Missions are mixed.** Vanilla settlement scenes opened through `SandBoxMissions.Open*Mission` go through Coop's
   location sync. Fourberie's injected safe-house and pit locations also go through `OpenVillageMission`; how Coop
   handles an unregistered location there is **unverified**. Conversations with unregistered NPCs start unmediated.
7. **Time stops.** Fourberie sets `TimeControlMode = Stop`; Coop swallows that and turns it into a time-speed
   request.

Net result: menus and screens open, but nothing a player does persists, nothing pays out, and the server runs a
phantom empire. That matches the community's "it loads but doesn't really work".

## Design

**The server runs each player's Fourberie, in that player's own copy of Fourberie's statics. Clients are views and
interaction front-ends.** This is the TAOM/Living Economy layer pattern (`src/ModderLords.CompatSync.Coop/<Mod>/`,
components that check the members they need and switch themselves off with a log line). It is not the Operations
framework, which is too strict and has never run live for this kind of mod (see `TAOM-LAYER-PLAN.md`).

The new idea, and the reusable part, is the **player book**. All of Fourberie's state is static, so the server can keep
one set of field values per player and swap them in around any Fourberie call. A swap only reassigns about 50
references, so it is cheap. Values are read back on exit, so both in-place edits and reassignments land in the right
book. Together with `ServerRelay.PlayerScope` (which already swaps `MainParty`, `PlayerClan`, `PlayerTroop` and Coop's
resolved main hero), this lets Fourberie's own unmodified code run correctly "as" each player. It also removes the
scratch-field races, because the server game thread is serial and each client is its own process.

It is built generically (`PlayerBooks`: a list of static fields plus a codec) so the next single-player mod that keeps
"the player's" state in statics can reuse it.

### Components

| Id | Side | What it does |
|---|---|---|
| `fourb-book` | server | `PlayerBooks` store keyed by player hero id. It covers every static field on the Fourberie types except UI (`GauntletLayer`, movies, VMs) and constant `Location` definitions. `FourbScope(hero)` = `PlayerScope(hero)` + swap-in/read-back; outside a scope the placeholder's (empty) book is active. Books are **persisted in the server save** by a new ModderLords campaign behaviour (`SyncData` of `Dictionary<string,string>`, hero id to book JSON). The **explicit codec** stores `Hero`/`MobileParty`/`Settlement`/`Village` by `StringId`, `CampaignTime` as ticks, and `TroopRosterElement` as (character id, count, wounded, xp). It is bounded, and malformed books are rejected whole. |
| `fourb-ticks` | server | Prefix on every per-player handler: `FourberieBehavior` Hourly/Daily/Weekly/DailyTickSet/DailyTickHero; bandit Hourly/Daily/Weekly; safe house Hourly/Daily; pit Weekly/DailyTickHero; contract HourlyTick/DailyTickClan. Instead of one placeholder run, the original runs **once per player book** inside `FourbScope`. World-wide handlers (`FOnDailyTickParty`, `FOnDailyTickSettlement`) are reviewed one by one: run once, or once per player where they read the player's bandit standing. World events (`HeroKilled`, `ClanDestroyed`, `KingdomDestroyed`, `HideoutDeactivated`, `CompanionRemoved`, `HeroPrisonerTaken`, `MobilePartyDestroyed`, `MapEventEnded`) are fanned out to every book. Where a single player is responsible (the destroyer's or prisoner's owner), only that player's book receives it. This is where insurance-scam and bounty resolution start working, because `MapEventEnded` exists only on the server. |
| `fourb-mirror` | both | Each player's book is kept in step **in both directions**, row by row (`FbBookSync`, `LeMirrorDelta` deltas + gzip, sequence-numbered with a full resync on a gap). The server sends the rows its ticks changed, and the player's game reports the rows its own menus, screens and missions changed. Each side's rows overwrite only those rows, so a player's local progress is kept on the server before any per-command relay exists. On the player's game the statics *are* that player's book. Sent per player through `TaomActions.Push`; reports go back on the shared action channel. |
| `fourb-commands` | both | Each Fourberie command is put in one of three tiers, listed in a reviewed table (below). |
| `fourb-prompts` | server | Inside `FourbScope`, Fourberie's `InformationManager.ShowInquiry` / `MBInformationManager.ShowMultiSelectionInquiry` are sent to **that player** as a remote prompt, with the callbacks held server-side under a request id. The answer runs the chosen callback in scope; on timeout or when the player is offline, the negative/default option runs. Map notices (`MapNotifGrudgeData`) and `DisplayMessage` lines are forwarded the same way (`LeNotices`/`TaomNotices`). This **must** replace ModderLords' bundled headless guard, which answers every inquiry affirmatively: inside Fourberie that would auto-accept blackmail demands and war declarations on the player's behalf. Built generically so TAOM and Living Economy can use it too. |
| `fourb-models` | server | Owner-scoped model calls. `FModelClanFinance` (its expense helper also mutates `_crimeValue`!) runs in scope when the clan belongs to a player. `FModelPower`/`FModelMobileFood`/`FModelMapSpeed`/`FModelPartyTransition` run in scope when the party is a player's main party. `FModelDeath` runs in scope for a player hero, and `FModelDiplo` gets its faction-leader checks the same way. Clients compute models from their own mirrored book (correct for themselves). Other players' numbers on screen are an accepted display-only gap, as in TAOM. |
| `fourb-phantom-guard` | client | During a co-op session, any hero, clan or party construction under a Fourberie frame is refused with a log line naming the call site, so a missed relay shows up as a clear log line rather than an invisible bug. |
| `fourb-locations` | client | Resolves how Coop's `PlayerLocationEntryPatches` treats the injected safe-house and pit locations. If it misbehaves, those two locations are marked local-only (the scenes are single-player scenes anyway). |
| `fourb-settings` | both | Host's four gameplay switches win; **key bindings stay per player** (the generic static-settings sync would push the host's keybinds onto everyone). This is done with a compat record (`IgnoreSettingsTypes: Fourberie.Settings`) plus a small explicit sync of the four bools. Client: no reload of `FourberieConfig.xml` over the host's values during co-op. |
| `fourb-leave` | client | Fourberie's own Leave options (29 call sites: hideout, safe house, robbery, extortion, sabotage...) call `PlayerEncounter.LeaveSettlement` and `Finish` themselves. Coop refuses the leave on a player's game and only replaces vanilla's Leave buttons, so the encounter ended locally while the server kept the party inside: the hideout menu came back and Leave did nothing (2026-10-19). While one of those methods runs on a player's game, `LeaveSettlement` sends Coop's own `EndSettlementEncounterAttempted` instead, and the `Finish` after it is skipped. |
| `fourb-pvp` | server | Host's choice, off by default: may players act against each other through Fourberie (`FourberieCoopSettings`, Mod settings tab). One check (`FbPvpRules.IsAnotherPlayers`: another player's hero, or anything of their clan's) is used at `FSchMain`, `GetVictimHero`, the replay of reported changes, each book report (schemes under way, contract target, followers) and Coop's handler for a player's request to free a prisoner. Loot goes into the robber's own party as an ordinary party change, so it is not refused; the town loses nothing by it. |
| `fourb-escape` | client | "Break free" in the captivity menu is **off in co-op**: shown greyed out with the reason, and its consequence refused. Fourberie frees the player with `PlayerCaptivity.EndCaptivity`, starts a new encounter with the town and opens the prison-break mission inside it. Coop's only release takes the party out of the dungeon and puts it on the map. Left alone, the server keeps the hero in the dungeon. Asking the server for the release as well (0.1.42) put the party on the map on the server while the player's game was in the mission; reported 2026-10-11 as a desync that broke surrender, crafting and smelting for that character afterwards. Carrying it needs the server to hold the release until the mission's outcome is known. |

### Command tiers

Every player-reachable entry point gets a row in a reviewed table in code (`FourbCommands.cs`): about 90 `CriminalVM`
commands, the menu consequences, the dialog consequences and the mission aftermaths.

- **T1, server-run.** These are state or world changes with no UI inside: Gauntlet buttons (upgrades, role
  assignment, scheme start, troop moves), most menu consequences, and **every method that creates a party**
  (`CreateVirtualParty`, insurance-scam caravan + bandits, extortion militia, caravan-ambush party, bandit escorts).
  - **Client:** a prefix sends (op, args by id) on the shared action channel under feature `fourberie` and skips the
    local body.
  - **Server:** re-resolves the args, checks the sender is where the action needs them (party at that settlement),
    runs the same Fourberie method in `FourbScope`, and answers with the mod's lines.
  - **Result:** the client receives the new book; any new parties arrive through Coop's normal replication.
- **T2, client-played, server-applied.** These are flows whose outcome comes from something only the client has: a
  mission fight, stealth, pickpocketing, a pit fight, or a dialog choice with a dice roll.
  - **Client:** the flow runs locally, so the scene, the roll and the UI all agree. A recorder captures what the flow
    did: book keys it changed, plus the world calls Coop blocks or lets drift (gold, relation, crime, renown,
    influence, skill XP, kill/imprison, settlement stat writes). It sends them as one bounded transaction.
  - **Server:** applies the transaction in `FourbScope` with plausibility bounds (gold limits, same settlement, victim
    still alive).
  - **Trust:** a trusted-friends model, the same one TAOM's special resources and careers use. It is not cheat-proof
    and is documented as such.
- **T3, not in co-op.** These are features that cannot be made coherent; each shows Fourberie-styled "not available
  in co-op" text instead of running. Candidates are decided only after the spike in phase 2: party-screen enslaving
  (`OnDoneEnslaved` is the only feed of the slave/mine economy), the leave-kingdom consequence chains, and contract
  offers that pop a conversation from a tick.

## Phase 0 results: installed Coop 0.1.5 (2026-09-30)

Every fact above holds in 0.1.5; detail with file and line references in `_fourberie-analysis\P0-coop015-verification.md`.

- **Party ids:** server-created parties get the **same StringId** on clients, so books can refer to parties by id.
- **Fourberie's own locations** (safe house, pit fight): not registered with Coop. Coop logs a warning, skips the
  location sync and plays the mission on that player's game only. Nothing throws.
- **`PlayerEncounter.StartBattleInternal`** asks the server and silently refuses a battle against a party the server
  does not know. Fourberie's ambushes need **server-created parties** (phase 4).
- **Crime:** in 0.1.5 one value per kingdom was shared by every player. Coop 0.1.9 keeps it per player (phase 6b).
- **Unguarded on clients:** `ChangeKingdomAction` and `GainRenownAction`/`Clan.Renown` are not blocked; they change the
  local game silently. Item and troop rosters made on a client are local only.
- **`TimeControlMode`:** sets outside Coop's own controls are refused everywhere, so Fourberie's time stops do nothing.

## Phases (one PR each, merged as they go green)

0. **Ground truth against the installed Coop 0.1.5.** Source `HEAD` is 1,047 commits past 0.1.5. Decompile the
   installed `Coop.Core.dll`/`GameInterface.dll`/`Missions.dll` and re-check the A5 facts the design leans on: client
   tick suppression, the Action blocks, constructor phantoms, location entry with a custom `Location`, conversation
   locks, `TimeControlMode`, and item roster deltas. Record the results in this doc. *No code.*
1. **Foundation**:
   - `FourberieLayer` with inert-unless-active, the component log lines and a version check.
   - `FourberieSurfaceTests`: Cecil checks every bound member against the installed DLL (`MODDERLORDS_FOURBERIE_DLL`).
   - Compat record: Run, Settings sync required, the settings ignore rule.
   - `FourberieLaunchPolicy`: refuse without Settings sync; warn if the experimental server-only logic is ticked for
     it; warn on a save made without Fourberie.
   - `fourb-settings`.
2. **Player books + ticks + two-way book sync** (`fourb-book`, `fourb-ticks`, `fourb-mirror`, the saved store, the codec,
   the launch policy). Built:
   - `StaticBook` swaps a player's book in and out around a call.
   - `FbBookCodec` writes a book as JSON by object id.
   - `FbBookSync` merges rows in both directions.
   - `FbBooks` stores books in FourberieBehavior's own save data under `modderlords_fourberie_books`.
   - `FbTicks` fans out 45 handlers: periodic ticks to connected players, world events to every book. This includes an
     event fired inside another player's run, while skipping books suspended further up the stack.
   - `FbMirrorClient` is the client side.

   Offline: under real Harmony against a stand-in mod, Cecil checks against the installed DLL (the saved-field set and
   every registered handler are accounted for), and negative runs proving the tests catch the bugs they guard against.
   **Not run live.**
3. **Prompts and notices** (`fourb-prompts`), because ticks in phase 2 start raising inquiries. Built (`FbPrompts`,
   `FbPromptWire`). A Cecil call-graph over the 45 server-run handlers found what they can raise:
   - **Yes/no inquiries:** 9 call sites.
   - **List inquiries:** 2, both inside blackmail/murder consequences.
   - **Map notices:** 2, informant reports.
   - **Map conversation:** 1, the contract offer, which needs the text variables its dialog lines read.
   - **Messages:** plain messages and quick information.

   Inside a player's run on the server, each of these goes to that player's game, after the book rows that run
   changed. Callbacks wait on the server and run as the player when the answer comes back. Offline, disconnected or
   10 minutes without an answer means the default: "no" where there is one, else the only option; for a must-pick
   list, the fewest allowed. Prompts never reach the headless guard's auto-yes (patched at a higher priority; Harmony
   2.4.2 checked to skip later prefixes). Messages use the TAOM layer's notice forwarder, now shared:
   `NoticeComponent.EnsureInstalled`, and Living Economy's copy stands aside whenever it is on. Prompts still waiting
   when the server stops are lost; they are not saved.
4. **Parties** (`FbLedgers`, `FbRelay`, `FbGaps`). With two-way book sync, a player's own menu and screen actions
   already keep Fourberie's state. What a player's game cannot do is make a party others can see. Fourberie's 11
   party-creation sites (a Cecil test fails if a new one appears unhandled) now go four ways:
   - **Server ticks** (bandit spawns, the revenge loop): already real, since they run on the server.
   - **Ledgers** (`CreateVirtualParty`: "Your lads", saboteurs): the server makes each player's once, as that player.
     `CreateVirtualParty` hands back the existing one, emptied, on either side. Its members, prisoners and warehouse
     items travel in the book (`ml_ledgers`, row per ledger, set semantics), so Fourberie's party-screen and stash
     callbacks reach the server.
     - **The book is the only way in on a player's game.** Coop also sends every game the server's roster changes, as
       additions and removals on top of what that game holds. Applied as well, a change the player's game made came
       back once the server applied the report, was reported again, and grew the party each round (2026-10-18: 15
       saboteurs in training became about 7,000). The player's game now ignores Coop's troop and item changes to its
       own ledgers.
     - **Repair:** the host's console command `modderlords.agents [player] [what number]` shows and sets a player's
       saboteurs, spies and assassins (ready, in training, and the saboteur party), in their book.
   - **Relayed (T1):** the insurance scam's `SpawnCaravan` and `SpawnBandits`. The player's game skips them and sends
     the arguments by id; the server runs them as the player.
   - **Not in co-op yet (T3, with an on-screen line):** fights against a party made on the spot (the safe-house raids,
     extortion's village militia, the grand caravan heist), sabotage's "send raiders", and spinning a bandit party off
     the gang. These need battle work (Coop refuses a battle with a party it does not know) or a phantom-to-real
     migration.

   A watch logs any party Fourberie code still makes on a player's game, with where it came from.
5. **Models** (`FbModels`, `FbOwners`). On the server, Fourberie's model answers now come from the right player's book:
   - **Run as their owner:** clan gold, income and expenses (the player who leads the clan); food and power (the
     player's own party); survival chance (a player's hero or party); the partner-faction stance (the player who rules
     either faction). Only on the game thread and never while parties move: the game moves them on several threads, and
     entering a book swaps statics all of them read. Such a call keeps the plain answer.
   - **From a copy of every connected player's follower list, entering no book:** a bandit follower's speed (+2 on land)
     and embarking or disembarking time (1 hour).
   - **As the player Coop is asking for:** a faction's daily crime change.
   - **Summed over connected players:** town loyalty and town security. Each is the
     plain answer plus every player's contribution, as one "(F) Fourberie" line.

   A Cecil test requires every model answer that reads "the player" to be either scoped or listed as players'-games-only
   (trade prices, menu access, item discards, mission damage). Live self-test: the second player's hideout gang draws
   "(F) Lads Wage −40" in their clan's daily gold and nobody else's, and a town near bandits they support gets
   "(F) Fourberie −0.5" security. Both still hold after save and reload.

   **In the real game:** Fourberie only counts hideouts the player has discovered, and on the server no hideout counts as
   discovered unless something marks it. The bandit loyalty and security effects therefore depend on how Coop records
   hideout discovery; to watch in the client session.
6. **T2 transactions.** Split in three.

   **6a, done (`FbEffects`, `FbRecordGate`, `FbEffectWire`).** What a player's own Fourberie changes in the world (menus,
   dialogs, the Gauntlet screen, missions) is recorded on their game and replayed on the server as that player.
   - **Calls replayed with their arguments:** gold, relations, kills, prisoners, party destruction (unless it is the
     player's own party destroying, which Coop already sends), war, teleports, renown, kingdom changes, skill XP,
     alley ownership, and Fourberie's trait helper. Renown and kingdom changes are not guarded by Coop on a player's
     game, so they are sent and skipped locally.
   - **Relations name the player.** Fourberie pays most relation rewards through `ApplyPlayerRelation`, which Coop
     rewrites to use a hero it only knows on the server. On a player's game that hero is null, so the recorded call
     is sent with this player as its first hero. A relation change that reaches the server naming nobody is refused
     and counted. Relations Fourberie sets outright (`CharacterRelationManager.SetHeroRelation`) are carried too.
   - **Deltas:** settlement security, loyalty, prosperity, food and militia; clan influence.
   - **The player's own party:** troops and items, netted per troop and item and sent only outside missions, so
     Fourberie's take-out-and-put-back around a fight sends nothing.
   - **What is not recorded:**
     - calls without a Fourberie frame on the stack (a Fourberie method the layer patches counts: its frame is taken
       back to the original method);
     - calls under a handler the server already runs (on a player's game those handlers carry a flag, tested before
       the stack);
     - calls nested in another recorded call, since the server's replay makes them.
   - **Server checks:** the server replays in the player's scope, with bounds (gold ≤ 10M per transfer, relation
     ≤ 100, XP, renown, stat deltas, troop and item counts never below zero). An absurd value is refused; the rest of
     the batch still applies.
   - **Tests:** the gate under real Harmony with a stand-in mod, plus the live self-test of the replay.

   **6b, done: each player's own crime rating, kept by Coop.** Coop 0.1.9 stores ratings per player, credits a change
   on the server to whoever stands in as the player, and applies the daily change once per player (offline ones too).
   - **Server runs:** a crime in a player's run reaches Coop as that player's; the layer no longer stores or swaps
     ratings, and no longer runs a daily change of its own.
   - **Daily change:** Fourberie's answer comes from the book of the player Coop is asking for. An offline player gets
     the plain answer, as their empire is frozen.
   - **Players' games** (`FbCrime`): Coop sends their crimes to the server, except those raised in a handler the server
     runs for that player too, which would count twice.
   - **Older saves:** a book's `ml_crime` section is ignored and dropped at the next save.
   **6c, to do:** revisit the fights against on-the-spot parties (`FbGaps`).
7. **T3 notices + docs**: `docs/FOURBERIE-LAYER.md` as the user-facing layer doc, the README mod list and a live test
   script.

## Verification with as little game time as possible

- **Offline, every PR:**
  - codec round-trips (Unicode, malformed, oversized, stale sequence);
  - book swap and read-back against a **stand-in mini-mod** with Fourberie's exact static shapes, run under real
    Harmony. This is the approach Living Economy used, and it found a real bug.
  - delta/resync;
  - Cecil surface parity with the installed `Fourberie.dll`;
  - full repo test suite;
  - for each new component, a test that fails with the component off.
- **Server-only live self-test, built and passing (phase 4).** `FbSelfTest`, off unless `MODDERLORDS_FOURBERIE_SELFTEST`
  is set, on a world generated with Fourberie in an isolated data folder:

  ```
  ModderLords.Cli launch --mods Fourberie:Run --settings-sync --create-world fbtest --data-dir <dir>
  MODDERLORDS_FOURBERIE_SELFTEST=run MODDERLORDS_FOURBERIE_SELFTEST_SAVE=fbcheck MODDERLORDS_FOURBERIE_SELFTEST_EXIT=1     ModderLords.Cli launch --mods Fourberie:Run --settings-sync --compat --save fbtest --data-dir <dir>
  MODDERLORDS_FOURBERIE_SELFTEST=check MODDERLORDS_FOURBERIE_SELFTEST_EXIT=1     ModderLords.Cli launch --mods Fourberie:Run --settings-sync --compat --save fbcheck --data-dir <dir>
  ```

  - **"run"** treats two AI lords from different clans as players. It makes their ledgers, gives one a crime base and
    troops, and runs every per-player tick handler through the real prefix. It then relays the insurance scam and
    raises a yes/no and a must-pick prompt for the (offline) player. Last, it saves.
  - **"check"** loads that save and verifies books, base, territory, ledger troops and the caravan, then ticks again.
  - **Result:** run 49/49 and check 13/13 on 2026-10-01, with the phase 5 model checks, the AI deciding unanswered prompts, an offline book hearing a death, the phase 6a replay and 6b crime included.
  - **Bugs it found:**
    - The engine's save loader hands back `MBList<T>` for `List<T>` fields, which the codec skipped, so territory and
      partnership lists were silently left out of the book. The codec now accepts collection subclasses, with a unit
      test.
    - Coop shows every active party on the server, so ledgers are hidden on players' games instead.
- **Server-only, run by Claude, no game client (still to add).** The scriptable dedicated-server host (stdin/stdout, as used for
  Bellum) plus new console commands:
  - `modderlords.fourb.adopt <hero>`: treat a hero as a player for testing;
  - `modderlords.fourb.run <op> <args>`: drive a T1 command through the same server handler the network uses;
  - `modderlords.fourb.dump <hero>`;
  - Coop's `coop.debug.*` and time controls to pass days.

  What this proves without a client: per-player ticks pay out into the right book, revenge schemes target the right
  player, party creation is real and registered, prompts route (logged as "sent to <hero>"), and save → restart →
  reload keeps every book byte-identical. Before every claim, the same script is run with the layer off to show the
  failure it fixes.
- **Client side, offline.** The client prefixes, mirror apply and T2 recorder are run against the stand-in mod and a
  fake action channel.
- **Your time: two batched sessions, each with a step-by-step script and the exact log lines to read back.**
  1. After phase 4: join, open the Fourberie screen, set up a base, pass days and watch income arrive, reconnect and
     see it kept, then have a second player confirm they cannot see or affect the first player's book.
  2. After phase 6: a scam, a robbery, a pit fight, a safe-house visit and a scheme, checking the payouts and that the
     crime rating shows.

  Anything that fails gets fixed from the logs and re-checked server-side before the next session.

## Decisions (maintainer, 2026-09-30)

1. **T2 outcomes are trusted.** Client-played, server-applied, as with TAOM special resources.
2. **Offline players freeze.** `fourb-ticks` runs periodic ticks and movement events only for connected players.
   World events (deaths, wars, clans and kingdoms ending) still reach every book, so a dead victim leaves an offline
   player's schemes. Where Fourberie pays out on such an event (a contract target dying), the offline player is paid
   as single player would.
3. **T3 is acceptable** for flows that phase 2 shows cannot be made coherent.
4. **Fourberie's author is not contacted.** Nothing of Fourberie's is copied or shipped; everything binds by reflection.
5. **Unanswered prompts: the AI decides** (2026-09-30, shared with the Bellum layer; replaced for Fourberie on
   2027-01-01, see below, and not yet rebuilt). A prompt that involves a player
   goes to that player, with a 10-minute timer. No answer means the AI decides, so the AI can still act (pay, declare,
   leave) for an away player. An offline player is no special case: their prompt waits, reaches them if they reconnect
   in time, and otherwise the AI decides at the same deadline.

   For every prompt a server-run handler can raise (a surface test pins the reviewed list), the AI's choice mirrors
   Fourberie's own NPCs:
   - the affirmative when it is available, else the negative;
   - the first options of a list;
   - so: blackmail is paid (NPC victims always pay), an arranged bribe is paid, influence is spent when there is enough,
     a clan leaving a kingdom keeps its holdings (as vanilla AI clans do), and notices are acknowledged.

## Decisions (maintainer, 2027-01-01)

For Coop 0.1.9 and Fourberie 1.5.7.8, on a dedicated server. "Built" names the PR; the rest is decided and not built.

1. **Players acting against each other is the host's choice.** One setting, off by default. Built (#655). Contracts on
   another player's clan follow it. A player who rules a kingdom gives no contracts for now.
2. **Lord's hall and prison infiltration get a private copy of the scene.** Coop shares those scenes, and the mod turns
   every guard hostile there and treats every other hero as a target, another player's included. If a private copy
   cannot be made to work under Coop, the infiltration is refused while another player is in the scene, with a line
   saying why.
3. **The safe-house raids, the extortion fight and the grand heist stay off**, greyed out before any payment is taken.
   Real battles on the server come later; a rolled outcome is not wanted.
4. **Two players may hold the same town as territory, and keep safe houses in the same hideout.**
5. **Bandit support is per player and does not stack across players. A bandit party follows one player at a time.**
6. **An unanswered prompt is a refusal.** This replaces decision 5 of 2026-09-30 for Fourberie: the AI no longer says yes
   and spends an away player's gold. A prompt for an offline player waits for them, and its 10 minutes start when they
   join.
7. **Crime ratings are Coop's own.** Built (#653).
8. **The F2 key in a stealth mission, a leftover test key that jumps to the lord's hall, is switched off in co-op.**
   Single player keeps it.

## Risks

- **Fourberie updates often** (the DLL is from 2026-09-29). Components switch off on a moved member; the surface
  tests name what moved. Books record the Fourberie version and refuse a book from a different major layout.
- **Coop 0.1.5 vs source.** Everything is re-checked in phase 0 against the installed DLLs, and the code binds to Coop
  only through seams ModderLords already uses live (`PlayerScope`, the action channel, `PlayerHeroes`).
- **Object ids across machines.** The mirror resolves heroes, parties and settlements by `StringId` on the client. That
  is proven for vanilla objects; parties the server creates mid-session need confirming in the first session (the
  `TaomPartyComponents` precedent shows Coop drops non-vanilla party components).
- **Settlement direct writes** made on the server in scope reach clients only if Coop auto-syncs those properties
  server→client. Phase 0 checks `Security/Loyalty/Prosperity/FoodStocks/Militia`.
- **Size.** About 7,900 lines of core behaviour plus 27,000 more. TAOM's layer took about 25 PRs. Expect 8–10 here,
  most of it tables plus the generic book, prompt and transaction machinery.
