# What our mods use from Bannerlord Coop

This document is for the Bannerlord Coop team. It lists every part of Coop that our mods depend on today, grouped by
what we need it for, so a public API can cover those needs. Section 13 lists the things we had to work around because
Coop has no hook for them. Those are the most useful requests.

This was gathered from source on 2026-11-25. Most code is built against Coop 0.1.7 (Workshop 3770450698). The Bellum
Civile adapter is built against 0.1.8, and MS2 against pinned 0.1.4 references.

## Our mods

| Key | Mod | Notes |
|---|---|---|
| ML | ModderLords compat layer (`ModderLords.CompatSync.Coop`) | Shared transport, admin tools, settings sync, kingdom decisions, join barrier. Also hosts our built-in layers for Fourberie, Living Economy and Bellum Civile. |
| TAOM | ModderLords' TAOM layer | **Being retired**: the TAOM team now ships its own Coop compat. Fourberie, Living Economy and the Bellum prompts still use its message transport. |
| BCC | Bellum Civile Coop Compat | Standalone. Reaches Coop only through reflection plus a small adapter DLL. |
| BE | Better Economy (Living Economy) Coop Compat | Standalone. Reaches Coop only through reflection plus a small adapter DLL. |
| RET | Retinues Coop fork | Custom troops per clan and kingdom. The server owns every troop. |
| CW | Modular Warehouses + (Coop) | Server-owned stashes in towns and castles. |
| MS2 | Modular Smithing 2 | Server-authoritative crafting and smelting of runtime items. |
| Host | ModderLords Host mode | Runs Coop's dedicated server with a chosen mod list. |
| Test | ModderLords in-game test harness | Scripted checks in real Coop sessions. |

## How we touch Coop

| Tag | Meaning | How fragile |
|---|---|---|
| **Call** | Compile-time reference: we call it, implement it or construct it | Breaks the build or load if it is renamed |
| **Reflect** | Looked up by name at runtime, often private | Breaks silently if renamed |
| **Patch** | Harmony patch on a Coop method | Breaks on any signature or logic change |
| **Order** | Our patch on a game method, ordered to run before or after Coop's patch | Breaks if Coop's patch priority or behaviour changes |
| **Assume** | We rely on Coop internals or behaviour, such as an id format or timing | Breaks without any error |

---

## 1. Detect Coop and load our adapter

Every mod keeps its Coop-referencing code in a separate DLL. It loads that DLL by hand once Coop is present, so the
mod still runs without Coop.

| Coop member | How | Used by | For |
|---|---|---|---|
| Assemblies `Common`, `Coop.Core`, `Coop`, `GameInterface`, `LiteNetLib`; type `Coop.CoopMod` | Reflect (AppDomain scan, polled per tick or retried at several lifecycle hooks) | ML, BCC, BE, RET, CW, MS2 | Know that Coop is loaded |
| `Common.Messaging.IMessageBroker`, `INetwork` (`Send`, `SendAll`), `IMessage`, `IHandler`, `MessagePayload<T>`, `ModInformation.IsServer`, `CampaignReady`, `LiteNetLib.NetPeer` | Reflect (shape probe before loading the adapter) | ML | Refuse to load if Coop's API has changed shape |
| `Common.ModInformation::BuildVersion` / `Version` | Reflect | MS2 | Report Coop's version and compare it with the last tested one |
| `ItemObjectRegistry::TryRegisterExistingItem` (absent means 0.1.6+), type `NetworkTradeCompleted` (present means 0.1.7+) | Reflect (feature probe) | MS2, ML | Detect the Coop version by feature |
| Coop's assemblies appear only after its `OnSubModuleLoad`, and Coop usually loads last | Assume | ML, CW, MS2 | Retry adapter load each tick |
| The adapter must be loaded before a session starts, because Coop scans assemblies for handlers and message types then | Assume | CW, MS2 | Load timing |
| Coop's serializer scan silently skips an assembly whose `GetTypes()` throws | Assume | MS2 | Force `GetTypes()` before Coop scans |
| `Common, GameInterface, Coop.Core, Autofac, LiteNetLib, protobuf-net(.Core), Serilog, Newtonsoft.Json` | Call (HintPath to Coop's bin folder) | ML, BCC, BE, RET, CW, MS2 | Compile the adapters |
| Module ids `Coop` and `CoopNightly` | Assume | Host, ML, TAOM | Treat both ids as the same module |

## 2. Session lifecycle and process role

| Coop member | How | Used by | For |
|---|---|---|---|
| `GameInterface.ContainerProvider::TryGetContainer(out ILifetimeScope)` | Call (every tick) | RET, BE | Notice a session starting, changing or ending |
| `ContainerProvider._active` (0.1.7+) / `_lifetimeScope` (0.1.6) | Reflect (private static) | RET, BCC, BE | Is a session running? |
| `Common.ModInformation::IsServer` / `IsClient` | Call / Reflect | ML, TAOM, BCC, BE, RET, Test | Server or client? |
| `ModInformation` flags are still false while Coop builds handlers and during the first ticks | Assume | ML, TAOM, CW, RET, BE | We check `DedicatedServerType` or a working folder ending in `Win64_Shipping_Server` first |
| `GameInterface.Services.GameState.Messages.CampaignReady` | Call (subscribe) | ML, TAOM, BE, RET, MS2 | The joined client's campaign is ready, so say hello or request state |
| `CampaignReady` may already have fired before our handler is armed | Assume | RET | If `Campaign.Current` exists, say hello straight away |
| `Coop.Core.Client.Messages.ClientCampaignReady` | Reflect (subscribe) | Test | The join is fully finished |
| `Coop.Core.Client.Messages.NetworkConnected` / `NetworkDisconnected` | Call (subscribe) | ML | The client's connection opened or closed |
| On the 0.1.7 dedicated server no initial screen is ever set | Assume | ML, BCC, BE, RET | Run setup on the first application tick |
| The dedicated server skips some lifecycle hooks, and MCM never registers there | Assume | MS2, RET | Load at `OnGameStart` too; read settings files by hand |

## 3. Register our own handlers and messages

| Coop member | How | Used by | For |
|---|---|---|---|
| `Common.Messaging.IHandler` (and `Dispose` at teardown) | Call (implement) | ML, TAOM, BCC, CW, MS2 | Session-scoped handlers that Coop builds |
| Handler discovery by namespace prefix `Coop.Core.Server.*` / `Coop.Core.Client.*` | Assume | ML, TAOM, BCC, CW, MS2, Test | **We put our classes in Coop's namespaces** so discovery finds them |
| Autofac constructor injection of `IMessageBroker`, `INetwork`, `IPlayerManager`, `IObjectManager` | Call (DI) | ML, TAOM, BCC, CW, MS2 | Get services into handlers |
| `ContainerProvider::TryResolve<T>` for `IMessageBroker`, `INetwork`, `IPlayerManager`, `IObjectManager`, `IKingdomInterface`, `IChatService`, `Missions.INetworkAgentRegistry`, `Coop.Core.Client.IClientLogic` | Call / Reflect | ML, TAOM, BCC, BE, RET, Test | Reach services from static code, console commands and handlers we build by hand |
| `Common.Messaging.ICommand` (client to server), `IEvent` (server to client) | Call (implement) | ML, TAOM, BCC, BE, RET, CW, MS2 | Our own message types (about 60 in total) |
| `[ProtoContract]` / `[ProtoMember]` (protobuf-net, as shipped by Coop) | Call | all | Wire format |
| `Common.Serialization.SerializableTypeMapper`: the wire id is a hash of the type's full name, and types are found by scanning loaded assemblies | Assume | all | **Our message type names are frozen as protocol** |

## 4. Send and receive

| Coop member | How | Used by | For |
|---|---|---|---|
| `IMessageBroker::Subscribe<T>` / `Unsubscribe<T>` | Call | all | Receive our messages and Coop's lifecycle messages |
| `Common.Messaging.MessageBroker::Instance`, `::Publish<T>(object, T)` | Call / Reflect | Fourberie (ML), Test | Publish Coop's own messages, such as `EndSettlementEncounterAttempted` and `RecruitmentAttempted` |
| `MessageBroker` keeps listeners as weak references | Assume | Test | We keep listener instances alive ourselves |
| `MessagePayload<T>::What`, `::Who` (cast to `LiteNetLib.NetPeer`), `.ctor(who, what)` | Call | all | Message body and sending peer; replay a held payload |
| `Common.Network.INetwork::SendAll(IMessage)` | Call | all | Client to server; server broadcast |
| `INetwork::Send(NetPeer, IMessage)` | Call | all | Server to one peer |
| `INetwork::SendImmediate(NetPeer, IMessage)` | Call | ML | Send during the join handshake, before Coop's pre-save queue |
| A message sent before Coop's join completes is lost; ordinary traffic to a peer still in its pre-save phase is dropped | Assume | RET, ML | Repeat the hello until acknowledged; use `SendImmediate` |
| `LiteNetLib.NetPeer` (`Id`, `Address`, `ConnectionState`, `Disconnect`) | Call | ML, RET | Per-peer state, kick and ban |
| The private `NetManager` field inside the `INetwork` implementation | Reflect | ML | Network traffic statistics |
| `Common.GameThread::RunSafe(Action, bool, string)` | Call | ML, TAOM, BE, RET, CW, MS2 | Move network callbacks onto the game thread |

## 5. Players and objects

| Coop member | How | Used by | For |
|---|---|---|---|
| `IPlayerManager::Players` | Call | ML, TAOM, Fourberie, Bellum, BE | List every registered player, online or not |
| `IPlayerManager::TryGetPlayer(NetPeer, out Player)` | Call | ML, TAOM, BCC, BE, RET, CW, MS2 | Who sent this request |
| `IPlayerManager::TryGetPlayer(string controllerId, …)` / `TryGetPlayer(Hero, …)` | Call | ML, BCC | Find a player by Steam id or by hero |
| `IPlayerManager::TryGetPeer(controllerId, out NetPeer)`, `::IsConnected(Player)` | Call | ML, TAOM, Fourberie, Bellum, BCC, BE | Reach one player; is the player online |
| `IPlayerManager::TryGetSenderHero(NetPeer, out Hero)` | Call | BCC | The sender's hero |
| `IPlayerManager::IsOwnerOfHeroDisconnected(Hero)` | Reflect | BCC | Is this player online |
| `Player::HeroId`, `::MobilePartyId`, `::ControllerId` | Call | all | Player to hero, party and connection |
| `Player.HeroId` is an object-manager id (`Hero_Player`), not `Hero.StringId`; Coop renames registered heroes (`CharacterObject_1632`) | Assume | ML, BE, Bellum, Fourberie, Test | Always resolve through `IObjectManager`, or find heroes by name |
| `ControllerId` is the Steam id; `"Server"` is the host placeholder; `"DefaultId"` is shared by every client without Steam | Assume | ML | Ban and kick; hide the placeholder from lists |
| `IObjectManager::TryGetObject<T>(id, out T)` (Hero, MobileParty, object) | Call / Reflect | all | Coop id to game object |
| `IObjectManager::TryGetId(object, out id)`, `::Contains(object)` | Call | TAOM, Fourberie, Test | Is this object shared, and what is its id |
| `IObjectManager::AddExisting(id, object)` | Call | TAOM, MS2 (before 0.1.6) | Register a runtime-created object (party component, crafted item) |
| Coop 0.1.6+ binds `ItemObject_<StringId>` itself, and registering first blocks it; a roster delta for an unknown item is silently dropped | Assume | MS2 | Register or broadcast before the roster add |
| Id formats `PartyComponent_<partyId>`, `<TypeName>_<id>`, `Kingdom_<StringId>`, `MobileParty_Player` | Assume | TAOM, ML, RET | Match Coop's ids |
| `HeroExtensions::IsPlayerHero(Hero)`, `MobilePartyExtensions::IsPlayerParty(MobileParty)` | Call / Reflect | ML, BCC, BE, RET, Test | Is this any player's hero or party? (`IsPlayerClan` is internal, so we derive it) |

## 6. Run code as a player on the server

Most of our mods run single-player code on the server for a specific player, so that `Hero.MainHero`,
`Clan.PlayerClan` and Coop's own patches resolve to that player.

| Coop member | How | Used by | For |
|---|---|---|---|
| `GameInterface.Services.Heroes.Patches.ResolvedMainHeroContext::ResolvedMainHero` (internal `[ThreadStatic]`) | Reflect (read, write, restore) | ML (all layers), BE | Our own `PlayerScope` |
| `GameInterface.Services.Heroes.Patches.MainHeroSubstitutionScope(Hero, MobileParty) : IDisposable` | Reflect | BCC | The same thing, using Coop's own scope |
| On a dedicated server, `Hero.MainHero` and `Clan.PlayerClan` are the idle host placeholder | Assume | ML, BE, TAOM | Rewrite `== Hero.MainHero` comparisons in mod IL to "any player" |

## 7. Coop's patch infrastructure

| Coop member | How | Used by | For |
|---|---|---|---|
| `GameInterface.Policies.CallOriginalPolicy::IsOriginalAllowed()` | Call / Reflect | ML | Is Coop itself applying a server change right now? |
| `CallOriginalPolicy::AllowOriginalsOnAllThreads()` (IDisposable) | Reflect | Host | Unsynced vanilla object creation during world generation |
| `Common.Util.AllowedThread` (`new`, `Suspend()`, `IsThisThreadAllowed()`) | Call / Reflect | ML, TAOM, Fourberie, MS2 | Write `StringId` and fields without Coop's thread guard refusing; tell Coop's applies apart from ours |
| `GameInterface.Utils.GenericPatchHelpers::FieldInterceptCache` (by `FieldInfo`) | Call | ML | Set `Hero.Level` so that Coop replicates it (0.1.7 dropped `HeroLevelChanged`) |
| Coop's prefix on `InventoryLogic.DoneLogic` (returns false on clients) | Order (our prefix at `Priority.First`) | ML, RET, CW | Raise `PlayerInventoryExchangeEvent`, count discards, turn a stash screen into one server request |
| Coop's prefixes on `GiveGoldAction`, `ChangeRelationAction`, `KillCharacterAction`, `TakePrisonerAction`, `DestroyPartyAction`, `DeclareWarAction`, `TeleportHeroAction`, `GainRenownAction`, `ChangeKingdomAction`, `Hero.AddSkillXp`, `Alley.SetOwner`, `SetHeroRelation`, `MainHeroCrimeRating` setters | Order (`Priority.First+300`) | Fourberie | Record a client's call before Coop refuses it, then replay it on the server |
| Coop's prefixes on `Hero.ChangeHeroGold`, `HeroDeveloper.AddSkillXp` | Order | ML | Freeze an offline player's gold and XP |
| Coop's patch on `Kingdom.AddDecision` | Order | ML | Stop decisions made by the client's own AI |
| Coop's postfixes on encounter menu conditions; its raid postfix throws a NullReferenceException | Order (`Priority.Last` plus a finalizer) | ML | Disable encounter options until the server's MapEvent arrives (upstream issue #3305) |
| Coop's roster apply handlers (`TroopRosterDeltaHandler`, `UpdateItemRosterHandler`, `ClearItemRosterHandler`) | Order | Fourberie | Skip Coop's echo of a client's own roster change |
| Coop skips the `MBCharacterSkills` constructor and body-property creation on clients | Assume | RET | Fill the null skills table; skip appearance steps on clients |
| Coop's `ParallelTickMovingParties` runs mod model code on several threads | Assume | ML, BCC | Lock mod caches |
| Changes made through game methods replicate (`ChangeHeroGold`, `SetName`, body properties, `AddRenown`, attributes, focus, perks, traits, `ChangeOwnerOfSettlementAction`, parents and spouse, `MakePeaceAction`, server-side `ItemRoster` and equipment) | Assume | ML, CW, MS2, RET | Host edits and server-owned mod state reach clients with no message of ours |

## 8. Join and admission

| Coop member | How | Used by | For |
|---|---|---|---|
| `Coop.Core.Server.Connections.Messages.PlayerConnected` (`PlayerPeer`) | Call (subscribe) | ML | Refuse a banned IP on connect |
| `Coop.Core.Server.Connections.Messages.NetworkClientValidate` (`PlayerId`) | Call (subscribe) | ML | Learn a joining player's Steam id |
| `Coop.Core.Server.Connections.States.ResolveCharacterState::Handle_ClientValidate(MessagePayload<NetworkClientValidate>)`, `ConnectionLogic::Peer` / `State` | **Patch** (prefix that holds the payload, then re-invokes the private method) | ML | Hold a joining player until our mod handshake agrees |
| `Coop.Core.Client.States.ReceivingSavedDataState::Handle_NetworkGameSaveDataReceived` | **Patch** (prefix that throws to refuse) | ML | Do not load the server's save until the handshake agrees |
| `GameInterface.Services.Modules.Validators.ModuleValidator::Validate` (`ref IEnumerable<ModuleInfo>`), `ModuleInfo::Id` | **Patch** | ML | Let players join with or without the host's client-optional mods |
| ModuleValidator matches id and version exactly in both directions; official modules are exempt; DLC is rejected; the `DedicatedServer.` prefix is exempt | Assume | Host, ML, CW | Build players' manifests; every mod we ship must be on both sides |
| Coop sends a player without a character into character creation and replaces the joiner's hero with the server's copy | Assume | TAOM, Test | Replay character-creation grants on `CampaignReady` |

## 9. Kingdom decisions and voting

| Coop member | How | Used by | For |
|---|---|---|---|
| `GameInterface.Services.Kingdoms.KingdomDecisionTypeRegistry::Register<T>(Func<T,byte[]>, Func<byte[],T>)` | Reflect | BCC | Sync a mod's decision types. **This is an API that works; more like it, please.** |
| `Coop.Core.Server.Services.Kingdoms.Handlers.ServerKingdomHandler::HandleLocalDecisionAdded`; private fields `kingdomDecisionDataConverter`, `KingdomDecisionDataConverter.supportedConversions` | **Patch** + Reflect | ML | Older path for mod decision types; we send our own message |
| `KingdomDecisionDataConverter::Convert` | **Patch** | TAOM | Send an unknown subclass as its nearest known base type |
| `IKingdomInterface::RunAddDecision(Kingdom, KingdomDecision, bool, float)` | Call | ML | Add a mod decision on a client at the same list index as the server |
| `KingdomDecisionVoteManager::ApplyMissingAbstentions(state)`; state `EligibleClanIds`, `FinalVotes`, `Decision`, `Election`; `TryGetClan` | **Patch** (postfix) + Reflect | ML | The AI votes for players who did not vote before the deadline |
| `KingdomDecisionVoteManager::ApplyResolved(kingdomId, decisionIndex, outcomeIndex)` | **Patch** (validation runs only) | ML | Trace decision resolution |
| Decisions are addressed by index in `UnresolvedDecisions`; a vote round lasts 60 s; it resolves on the spot when there is nobody to ask | Assume | ML, BCC | Keep lists aligned; time out treaty votes |
| `GameInterface.Services.Actions.Patches.KillCharacterActionPatches::HandleKingdomLeaderDeath(Hero)` | **Patch** (prefix) | BCC | Let Bellum's succession law handle a ruler's death |

## 10. Other game systems

| Coop member | How | Used by | For |
|---|---|---|---|
| `GameInterface.Services.TroopRosters.Interfaces.TroopRosterInterface::HandleOnRecruitmentDone` (parameter `mobilePartyId`), private `objectManager` field | **Patch** + Reflect | RET | After Coop hires on the server, convert the recruits |
| `GameInterface.Services.TroopRosters.Messages.RecruitmentAttempted(MobileParty, IEnumerable<(Hero, CharacterObject, int)>)` | Reflect + publish | Test | Recruit the way Coop's `RecruitmentVM.OnDone` does |
| `GameInterface.Services.MobileParties.Messages.Behavior.EndSettlementEncounterAttempted(MobileParty[, SettlementLeaveType])` | Call + Reflect (the constructor differs between 0.1.7 and the nightlies) | Fourberie | Leave a settlement from mod menus |
| `GameInterface.Services.MapEvents.FieldBattleMissionInitializer::Create(MapEvent, int)` | **Patch** (postfix) | ML | Replace battle scenes that ship without a terrain shader cache |
| `Missions.INetworkAgentRegistry::IsLocallyControlled(Agent)`, `TryGetAgentInfo` | Reflect | TAOM | Does another machine control this agent? |
| `GameInterface.Services.Chat.IChatService::IsTyping` | Call / Reflect | ML, BE | Hotkeys yield while the chat input is open |
| `GameInterface.Services.Inventory.Messages.TradeAttempted`, `CompleteTrade`, `NetworkTradeCompleted`; `ItemRosters.Messages.ItemRosterUpdated` | Reflect (subscribe) | Test, ML | Trace trades; detect 0.1.7 |
| `Common.Logging.LogManager::GetLogger(Type)` | Call | MS2 | Write to the dedicated server's log |

## 11. Host mode (dedicated server, non-code surface)

| Coop artifact | How | For |
|---|---|---|
| Workshop item 3770450698, `DedicatedServer\BannerlordCoopServer.exe`, package layout `engine\`, `engine\dotnet\dotnet.exe`, `engine\bin\Win64_Shipping_Server`, `server-data\`; nightly installer folder | Assume | Find and validate the server package |
| `dotnet TaleWorlds.Starter.DotNetCore.dll _MODULES_*…*_MODULES_ /dedicatedcustomserver PORT REGION 0` (copied from the official host) | Assume | **We start the engine ourselves** so we can pass our own module list and environment |
| `/coopsave`, `/cooppassword`, `/coopvisibility`, client `/autoconnect host:port` | Assume | Launch options; automatic joins in tests |
| Env vars `BANNERLORD_USER_DIR`, `COOP_DATA_DIR`; join port UDP 4200 | Assume | Data folders, port preflight |
| `CoopData\DedicatedServer\server-config.json` (keys `saveName`, `port`, `password`, `autosaveMinutes`, `logFile`, `steam`, `trace*`) | Read/write | Server settings |
| `CoopData\mod-config.json` and `mod-config.default.json` (`difficulty.*`, `modOptions.*`, `warSails`) | Read/write | Gameplay tab, difficulty presets |
| `Game Saves\<name>.sav` plus the session file `<name>.json` (`Players` array), `.backupN.sav` rotation, `default_new_game.sav`, `saveauto1` | Read/copy | Back up, import and restore worlds while keeping players' heroes |
| Server stdout: `SERVING`, `@DS@{"ev":"state"…}`, `@DS@{"ev":"players"…}` (states such as handshake, loading and on map), `pulse: time=…`, `Applying server time control…`, `PlayersConnectedPolicy` | Parse | Ready, player list, join progress, campaign time |
| Coop log line format `[(pid) HH:mm:ss LVL Source] msg`; client `Coop_client.log`; server `logs\coop-server-*.log`; known noise lines | Parse | Smoke tests, support bundle |
| stdin `stop`; console commands `coop.debug.set_time_mode`, `coop.debug.mobile_party.move_to_settlement` | Call | Shutdown, time control, test setup |
| Exit codes 2, 3, 4, 9, 10, 11 | Assume | Explain why the server exited |
| `Coop.Steam.SteamLobbyApi::SetLobbyData(ulong, string, string)`, lobby key `coop_owner_name` | **Patch** | Custom server name in the browser |
| `GameInterface.Services.GameState.Interfaces.GameStateInterface::LoadGame(string)` / `StartNewGame()` | **Patch** + Reflect | Create a new world on the server with its mods |
| `DedicatedServer.Core`: the obfuscated `SandBox.MapScene` subclass (`A.G` in 0.1.7, `A.g` in 0.1.8), `IDebugManager`, the hard-coded distance-cache path | **Patch** / wrap / overwrite | Headless map patches, non-blocking message boxes, map mods |
| IL scan of `GameInterface.dll` (`[HarmonyPatch]` targets, `AutoSyncRegistry.AddField/AddProperty`, `IsServer`/`IsClient` gates, `Publish`) | Static analysis | Our "what does Coop gate or sync" catalogue for mod compatibility checks |

## 12. Test harness

| Coop member | How | For |
|---|---|---|
| `Coop.CoopMod::Coop` (static), `::Running`, `::StartAsClient`, private `_autoStarted` and `autoConnectConfiguration` | Reflect | Rejoin a session in a test |
| `Coop.Core.CoopartiveMultiplayerExperience::StartAsClient(NetworkConfig)`, `Coop.Core.Common.Configuration.NetworkConfig` | Call | A fixture mod joins a local server |
| `Coop.Core.Client.IClientLogic::State` / `Player`, `CampaignState` and state names | Call | Join progress |
| `Common.Logging.LogManager::_logger` (private Lazy), `::Configuration`, `SizeLimitedFileSink` and its private `filePath` | Reflect (replace logger, add sink) | **Coop's own log file is empty in every run**, so we rescue a copy |

---

## 13. What we work around today (requested hooks)

These are what we would most like an API for, roughly in priority order. Each row says what we do instead today.

| # | Need | What we do today | Who |
|---|---|---|---|
| 1 | **Register mod handlers and messages** without using Coop's namespaces | Put classes in `Coop.Core.Server/Client.*`, or watch `ContainerProvider` every tick and build handlers by hand | all |
| 2 | **Session events and role**: started, ended, "am I server or client", reliable from the first tick | Reflect private `ContainerProvider` fields; check the folder name before `ModInformation` | all |
| 3 | **"Client fully joined" and reliable delivery** to a joining client | Repeat hellos until acknowledged; `SendImmediate`; re-request at `CampaignReady` | ML, RET, MS2, BE |
| 4 | **Run code as player X** on the server (a public `MainHeroSubstitutionScope`) | Reflect `ResolvedMainHeroContext`, swap `PlayerTroop`, `MainParty` and `PlayerDefaultFaction` | ML, BCC, BE, RET |
| 5 | **Public player queries**: is this hero, party or clan a player's; online or not; sender's hero | Reflect `IsPlayerHero`, `IsOwnerOfHeroDisconnected`; derive `IsPlayerClan`; rewrite mod IL | ML, BCC, BE, RET |
| 6 | **A join/admission hook**: hold or refuse a player before the save is sent, with a reason | Patch `ResolveCharacterState.Handle_ClientValidate` and `ReceivingSavedDataState` | ML |
| 7 | **Approve a connection, kick and ban** | Subscribe to `PlayerConnected` and `NetworkClientValidate`, then call `NetPeer.Disconnect` | ML |
| 8 | **Client-optional mods** in the module check | Patch `ModuleValidator.Validate` | ML, Host |
| 9 | **Mod version handshake** and server-to-client settings sync | Our own hello with a protocol version and a settings snapshot, per mod | ML, RET, BE, MS2, CW |
| 10 | **Sync mod-owned state** (behaviour data, custom troops, warehouse contents) | Our own snapshot and mirror protocols for each mod | all |
| 11 | **Register runtime-created objects** (items, party components, `CharacterObject`s) and **sync item content**, not just identity | `AddExisting` by hand, `AllowedThread` scopes, and our own item-XML and design messages | MS2, CW, RET, TAOM |
| 12 | **Mod `PartyComponent` subclasses** (Coop knows 8 vanilla types) | Register by hand and send the fields | TAOM |
| 13 | **Mod kingdom-decision types**: extend `KingdomDecisionTypeRegistry`, plus vote-deadline and outcome events | Patch `ApplyMissingAbstentions`; poll treaty votes | ML, BCC |
| 14 | **Override hooks for Coop's own game logic**, such as a ruler's death and recruitment done | Patch `HandleKingdomLeaderDeath` and `HandleOnRecruitmentDone` | BCC, RET |
| 15 | **Hooks on Coop's inventory and trade** (veto, or intercept a stash screen; a discard event) | `DoneLogic` prefix at `Priority.First` ahead of Coop's | CW, RET, ML |
| 16 | **Know when a client write was refused**, or ask the server to do it | Record ahead of Coop's prefixes and replay on the server (gold, relation, kill, prisoner, crime, roster, party creation) | Fourberie, TAOM, BCC |
| 17 | **Battle start and end on clients** (clients never get `MapEventEnded`) | Watch the party's MapEvent from the tick | TAOM |
| 18 | **Messages and notices from server-side mod code** reach the player in scope | Forward `InformationManager` calls to the player | TAOM, Living Economy |
| 19 | **Per-player values** Coop keeps as one number (crime rating, upstream issue #3234) | Per-player books written to backing fields | Fourberie |
| 20 | **Client-made parties and kingdoms** stay phantoms | Create on the server; sweep kingdoms with no id | Fourberie, TAOM, BCC |
| 21 | **Encounter race**: an option clicked before the MapEvent arrives is lost (#3305) | Disable options until it arrives | ML |
| 22 | **Thread safety** under `ParallelTickMovingParties` | Lock mod caches | ML, BCC |
| 23 | **Replicate a field change** with no game method (for example `Hero.Level`) | Invoke `FieldInterceptCache` inside `AllowedThread.Suspend` | ML |
| 24 | **Dedicated-server control API**: ready, player list, time control, save now, console request and reply | Parse stdout and `@DS@` lines; send console commands; repeat time commands held by `PlayersConnectedPolicy`; `save_as` never ran, so we use the shutdown save | Host, Test |
| 25 | **Server launch with a custom module list** and a **world-creation seam** | Skip `BannerlordCoopServer.exe`; patch `GameStateInterface.LoadGame` | Host |
| 26 | **Server display name** | Patch `SteamLobbyApi.SetLobbyData` | Host |
| 27 | **A stable public headless map scene type** and a server `GetMapPatchAtPosition` that returns real values | Find the obfuscated subclass by position; restore from `GetBattleSceneIndexMap` | Host |
| 28 | **Session-file and save contract** (documented `.json` beside `.sav`) | Copy it beside every save ourselves | Host |
| 29 | **Coop's log file**: it is empty because the logger is built before the file sink is added | Replace `LogManager._logger` and add our own sink | Test |
| 30 | **A declared load-order rule** for mods that patch Coop, and a stable module id across `Coop` and `CoopNightly` | Our own load-order check; write `{coopModuleId}` into mods' lists | Host, TAOM |
| 31 | **A versioned API with feature flags** | Name and shape probes everywhere; the adapter refuses to load on a mismatch | all |
| 32 | **Network statistics** | Reflect the private `NetManager` | ML |
