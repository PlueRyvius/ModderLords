# Compat kit: plan

Status: **plan only, nothing built. The four decisions below were made by the maintainer on 2027-01-01, as recommended.** Written 2027-01-01 against `origin/main` 90a4b7c, Coop 0.1.9 (installed) and the
unmerged branch `feat/coop-next-api` (c9bd57f).

Each mod's Coop compat is to be a module of its own. Every such module needs the same plumbing: is this a Coop session,
who are the players, act as one of them, send a message. Today each module has its own copy. The kit is one copy of that
plumbing, in source, compiled into every module that uses it.

## Decisions

Made 2027-01-01. Each went with the recommendation.

| # | Question | Decided | Why |
|---|---|---|---|
| 1 | Shared source, or a shared module that every compat module depends on? | **Shared source** | Each module stays one download that works without ModderLords. A shared module would have to match every compat module's version on every PC |
| 2 | Which module uses it first? | **Living Economy** | It is small, most of the kit's code is already in it, and it has an in-game suite. Fourberie comes second, as a move and not an experiment |
| 3 | Before or after `feat/coop-next-api`? | **Before**, with room left for it | That branch waits for an in-game test on a Coop nightly. It changes the same loaders and project files, so its module parts are redone on the kit, where they are written once |
| 4 | When the kit changes, must every module that uses it get a new version? | **Yes** | Its DLL did change, and two builds under one version number are what the release check exists to stop |

## What is duplicated today

| Piece | Copies | How they differ |
|---|---|---|
| Coop state: in a session, server or player's PC, is this hero a player | Bellum `SubModule.cs`, Living Economy `SubModule.cs` | Living Economy also recognises the server by its folder, for when Coop's `IsServer` is set late. **Bellum does not.** Bellum can tell a connected player from an offline one; Living Economy cannot |
| Act as one player | `ServerRelay.PlayerScope`, Living Economy `PlayerScope`, Bellum `AsPlayer` | The first two are the same hand-written swap. Bellum opens Coop's own `MainHeroSubstitutionScope`, which does the same job |
| Load the Coop part by hand | Bellum `Agency.TryLoadNet`, Living Economy `TryLoadAdapter` | Same idea, written twice, and edited twice on `feat/coop-next-api` |
| Messages to and from the server | `TaomActions` with `TaomHandlers`, Bellum `Agency` with `.Net`, Living Economy `Net` with `Coop\Handlers.cs` | See below |
| Row changes of a mirrored record | `LeMirrorDelta`, Living Economy `MirrorDelta` | Identical apart from names. Fourberie uses the first |
| Action arguments | `LeActionCodec`, Living Economy `ActionCodec` | Identical apart from names |
| "Is this the player?" rewritten to "any player?" | `PlayerComparisonRewriter`, twice | Nearly identical |
| Lines shown on the server, sent to the player they are for | `TaomNotices`, `LeNotices`, Living Economy `Notices` | Same idea |
| Project settings and `Build.cmd` | Every module, and every Coop part | Copied, with version numbers typed by hand |

The three message channels each have something the others lack:

| | TAOM channel | Bellum | Living Economy |
|---|---|---|---|
| One message type each way, any kind of content | No | **Yes** | No, seven types |
| Hello first, so a mismatched version changes nothing on that PC | No | No: refused one request at a time | **Yes** |
| Says hello again after a rejoin | No hello | No hello | **Yes** |
| Limit on requests per second | No | No | **Yes**, 10 |
| Built-in echo for tests | No | **Yes** | No |
| How it attaches to a session | Coop finds the handler by its namespace | Same | The module attaches it itself when a session starts |

The kit takes the bold ones.

## Rules the kit must follow

These are the ways shared source can go wrong here.

1. **The kit has no network message types. Each module declares its own.** Coop numbers a message by a hash of its full
   type name, and when two loaded modules have a message with the same full name, it keeps the first and ignores the
   second without a word (`SerializableTypeMapper.Register`, read in 0.1.9). The second module's messages would then
   arrive as the first one's type and be lost. Generic message types are out too: their full name holds the assembly
   version, so it changes with every build.
2. **Each kit file is compiled into one assembly of a module, never both.** A module is two DLLs: the module, and its
   Coop part. Kit files in both would mean two copies of every static, and a handler registered in one would not be seen
   by the other. The Coop part uses the module's copy through `InternalsVisibleTo`.
3. **Everything in the kit is `internal`.** Kit types have the same full name in every module, so finding one by name
   across all assemblies finds whichever module loaded first. Tests must look inside a named module's assembly.
4. **Statics are per module.** "Who is the server acting as" in one module is not seen by another, or by
   ModderLords.Compat. Within a module this is what we want. A module that leaves ModderLords.Compat must bring its own
   notice forwarding, since `TaomNotices` only sees ModderLords.Compat's scope.
5. **The main DLL never references Coop.** It must load in single player and next to a changed Coop. Only the Coop part
   does.
6. **Nothing goes in until two modules need it.** Code for one mod stays with that mod.
7. **No code from Bannerlord Coop is copied.** The kit calls Coop's own scope by reflection, as Bellum does.

## What is in it

```
coop-compat/Kit/
  Pure/     no game or Coop types; also compiled into the tests
  Game/     game and Harmony; compiled into the module's DLL with Pure/
  Net/      Coop; compiled into the module's Coop part only
  CompatModule.props    settings and references for a module's DLL
  CompatNet.props       the same for its Coop part
```

Namespace `CompatKit`. Files use `#nullable enable`, because Bellum's projects have nullable off.

| Part | Folder | Taken from | Does |
|---|---|---|---|
| `KitLog` | Game | Both | The module's prefix on every line, and the last 200 lines kept for tests |
| `CoopState` | Game | Both, joined | In session, server, player's PC, is a player, is connected. With the server-folder check and the connected check |
| `AsPlayer` | Game | Bellum | Opens Coop's own scope, for nested use. Accepts the extra optional parameter newer Coops have |
| `Players` | Game | Living Economy | Player by clan, offline players included; player-led kingdoms |
| `NetLoader` | Game | Both, and `feat/coop-next-api` | Finds and loads the Coop part that fits the installed Coop; says in the log when it is missing |
| `Channel` | Game | Bellum's shape, Living Economy's hello | Register a kind on each side, send, echo, run on the game thread |
| `Notices` | Game | Living Economy | Lines shown while acting for a player go to that player |
| `Endpoints` | Net | Living Economy's `Session` | Attaches to each session, hello, request limit, finds the sender from the connection and never from the message |
| `RowDelta`, `ArgCodec` | Pure | Identical copies | Row changes and arguments as text |
| `ComparisonRewriter` | Game | Near-identical copies | "Is this the player?" to "any player?" |
| `TickSteps` | Pure | ModderLords.Compat | One failing step does not stop the rest |

**Messages.** A module declares two, in its own namespace, and hands them to the kit:

```csharp
[ProtoContract(SkipConstructor = true)]
public sealed class FourberieRequest : ICommand, IEnvelope   // player's PC to server
{
    [ProtoMember(1)] public int Protocol { get; set; }
    [ProtoMember(2)] public string Kind { get; set; } = "";
    [ProtoMember(3)] public List<string>? Args { get; set; }
    [ProtoMember(4)] public int Sequence { get; set; }
}
// FourberieMessage : IEvent, IEnvelope has the same members, for server to player.
```

The kit never changes those four members. A new need is a new `Kind`.

**Later, not in the first version:** prompts. Fourberie, ModderLords.Compat's Bellum layer and the Bellum module each
have a way to ask a player a question on the server's behalf and let the AI decide on a timeout. They qualify under rule
6, but they differ more than the rest. Decide when Fourberie moves. Mirroring a mod's saved records also stays out:
Bellum and Living Economy do it in different ways, for good reasons.

**Not in the kit:** anything TAOM. Its team ships its own compat and ours is being retired.

## Steps

One PR each, none stacked. Each waits for the one before to be merged.

1. **The rule, in docs** (the PR that added this plan). `coop-compat/README.md` and `AGENTS.md`: new compat gets its own
   module. When the kit is built, the README gains it: a built zip still stands alone, but a source folder then needs
   `Kit/` beside it.
2. **The kit, with Living Economy on it.** No new features. Living Economy's seven messages become two, so its protocol
   goes to 2 and its version goes up. `coop-compat/Kit` joins each user's `Sources` in `scripts/compat-modules.ps1`, or
   the release check would miss kit changes.
3. **Fourberie's own module, on the kit.** Needs its own plan first: the Fourberie v1.5.7.x build to review, the changed
   `CreateVirtualParty`, players' saved books, which must still load, and the save definition it needs, which today is
   in ModderLords.Compat.
4. **Delete the in-tree Living Economy layer**, once its module has passed a real Coop game. Fourberie's use of
   `LeMirrorDelta` is gone by then.
5. **Bellum, when next changed for another reason.** It works and is the largest module. Start with `CoopState`, which
   gives it the server-folder check. Its message names stay as they are.
6. **The next Coop.** With the kit, a second build of each Coop part comes from `CompatNet.props` in one place. If Coop's
   addon API then replaces the `Net` folder, only that folder changes.

A new module also has to be named in seven places: `LaunchSession.CompanionModules`, `CompatReleases.Modules`,
`PlayerReports`, `JoinRefusalNotice`, `FoundryStore`, `compat-modules.ps1` and its test module. The README lists
them. Making that one list is worth doing, separately.

## How we know it works

| Check | Where | Proves |
|---|---|---|
| `Pure/` unit tests | CI | Row changes, arguments and tick steps. The Living Economy and comparison tests we have move over |
| `Pure/` and `Game/` compile | CI, against the reference assemblies `ModderLords.CompatSync` already uses | The kit builds without a game installed |
| No `ProtoContract` in `Kit/`, no public type, no Coop reference in `Pure/` or `Game/` | CI, by reading the source | Rules 1, 3 and 5 |
| No two of our modules share a message's full name | Package script, on the built DLLs | Rule 1 |
| `economy` suite | In game | Accepted on joining and on rejoining: all it covers today |
| New steps in that suite: echo, a click carried out by the server, a record reaching the player, a notice reaching the right player | In game | What the move could break. **Write these first and pass them on today's module**, so a later failure means the kit |
| Two kit modules loaded together, each echoing | In game, from step 3 | Rules 1 and 4, for real |

`Net/` needs Coop's DLLs, so CI cannot build it. The package script does.

**Tried while planning, outside the repository:** a stand-in module in two DLLs, with the kit's shape (internal kit types,
its own two messages, an endpoint generic over them), compiles against Coop 0.1.9. Living Economy's main DLL compiles
against the CI reference assemblies as it is. Nothing was run in a game.

## Costs and risks

- **A kit fix reaches a module only when that module is rebuilt and released.** That is the price of decision 1. The
  package script refuses a release whose version did not go up, so it cannot be forgotten silently.
- **More version bumps.** A kit change touches every module at the next release, and players must update them all.
  ModderLords does that for its users; people who install by hand will notice.
- **Living Economy is rewired with no new feature to show for it.** If that seems a poor trade, start with Fourberie. The
  kit is then tested for the first time together with a new module and a new Fourberie version, and a failure is harder
  to place.
- **Coop's own scope differs slightly from our hand-written one.** For a hero without a clan, Coop's leaves the
  player's clan alone and ours sets it to nothing. Check where Living Economy and Fourberie act for such a hero.
