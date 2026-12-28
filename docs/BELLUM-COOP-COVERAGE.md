# Bellum Civile in Coop: what runs where, and what the compat module does about it

Survey of Bellum Civile 1.5.1 (game v1.5.7; for 1.5.9 see "Bellum 1.5.9") against the Bannerlord Coop nightly for 1.5.7, for the standalone compat
module `coop-compat/BellumCivileCoopCompat` and the `bellum` in-game test module. Written 2026-11-23 from a read of
the decompiles; nothing here has been run in a game yet unless a suite is named. Points still to check in game are in
"Open questions".

**Scope (Andy, 2026-11-23): the cheap fixes first, then player agency** (see "Player agency" below), so players can
use Bellum's systems in co-op rather than only live in a world Bellum runs. The "Decision" column below is the first
stage. Where it says X4 ("players are not AI"), the guard stays only for things done *to* a player without asking;
anything Bellum would ask the player becomes a prompt to that player in the agency stage.

## Where it stands

| Stage | What | Module | Suites |
|---|---|---|---|
| 0 | Peace parley off, voted peace, treaty vote, internal peace, no kingdoms on players' PCs, thread safety | 1.1.0 | `coop`, `treaty-vote`, `alliance-block`, `feud` |
| 1 | X1, X2, X3, X5, X6, X7; client kingdoms follow Coop's replays; Diplomacy's direct peace; title-name cache locked (`ServerDecides`, `PlayerActions`, `ServerScreens`); treaty draft gate (`TreatyDraftGate`) | 1.2.0 | `server-decides`, `treaty-lose` |
| 2 | X4 (Bellum's AI leaves players' clans alone on the server, `PlayersNotAi`); crown accession on a ruler's death | 1.3.0 | `players-not-ai`, `crown` |
| 3a | Player agency: the channel (`Agency`, `BellumCivile.CoopCompat.Net.dll`), acting as a player (`AsPlayer`, Coop's own scope), prompts (`Prompts`) with the first site, an ultimatum to a player's realm | 1.4.0 | `agency-channel`, `agency-ultimatum`, `agency-ultimatum-yes`, `agency-timeout` |
| 3b | Bellum's state on players' screens (`StateMirror`: factions, claim feuds, titles), and the Factions tab's buttons carried out by the server (`FactionActions`, A2) | 1.4.0 | `agency-state`, `agency-factions` |
| 3c | The rest of A1: a call to a civil-war side, treason solidarity, a succession opportunity (`Calls`); claim feud rulings, a player ruler's judgment, a feud's call for supporters, a demand to surrender a title (`Feuds`); list questions (pick one of several) in `Prompts` | 1.5.0 | `agency-calls`, `agency-calls-no`, `agency-calls-timeout`, `agency-treason`, `agency-feud-judge`, `agency-feud-judge-timeout`, `agency-feud-ruling` |
| 3d | Bellum's own actions carried out by the server (`RemoteCalls`): titles, lordships, feud petitions, succession law, elective vote, council dismissal; more state mirrored (claim fabrication, lordships, laws, elections, privy council, succession challenges) | 1.5.0 | `agency-law` |
| 3e | Bellum's standing questions from its tick, once per connected player as that player (`Pollers`: court business, succession challenge pledges, claim fabrication setbacks, lordship questions); a fabrication's news as a notice; the Factions tab's title petition and marriage reviews (`RemoteCalls`); an open question isn't sent twice | 1.5.0 | `agency-fabrication` |
| 3f | Crown actions and council motions (Bellum's private `PlayerMotion`, `RemoteCalls`); forming a title (the formation is rebuilt on the server with Bellum's own builder); A6, votes on Bellum's own decisions (`DecisionSync`, registered with Coop's `KingdomDecisionTypeRegistry` on both sides) | 1.5.0 | `agency-crown`, `agency-vote` |
| 4a | Bellum's dialogue lines, first part: they show on players' PCs for estates, retainers' indentures, returning an estate (`LordshipBehavior`) and releasing a client kingdom (`ClientKingdomBehavior`); the call that changes the campaign goes to the server (`RemoteCalls`, the conversation takes its success line at once); client kingdoms mirrored; Bellum's indexes rebuilt after mirrored state | 1.6.0 | `dialogue-lordship`, `dialogue-client-release` |
| 4b | Vote lobbying in conversation: persuading or bribing a lord's vote on a fief award, policy motion, expulsion, council appointment, election or court mandate (`FiefDeliberationBehavior`, `PolicyDeliberationBehavior`, `ExpulsionDeliberationBehavior`, `CouncilAppointmentDeliberationBehavior`, `ElectionLobbyingBehavior`, `CourtAgendaBehavior` lines shown); the pledge setters go to the server (`RemoteCalls`, policies sent by id); an accepted bribe's gold and fiefs are paid on the server (`Bribes`); the deliberation behaviours are mirrored | 1.7.0 | `dialogue-policy-bribe` |
| 4c | Appeasement in conversation (`AppeasementBehavior` lines shown): a rebel faction's leader buys a house into the faction, a ruler buys a rebel house out of its own; Bellum's `JoinFactionBarterable` and `LeaveFactionBarterable` are applied on the server as the player after it checks the deal (`Bribes`), skipped on the PC, and the player's gold and fiefs paid there | 1.8.0 | `dialogue-appease-join`, `dialogue-appease-leave` |
| 4d | Household ransom at a ransom broker (`HouseholdRansomBehavior` lines shown): the confirmed captive goes to the server, which builds Bellum's list of captives as the player and runs `HandleHouseholdRansomSelection` there (Bellum's checks, price, payment to the captor and release); a treaty hostage, refused by Bellum with no action, stays on the PC (`Ransoms`) | 1.9.0 | `dialogue-household-ransom` |
| 4d | Call to arms in conversation (`ArmySummonsConversationBehavior` lines shown): a lord who agrees to join the player's army, by Bellum's answer or vanilla's, goes to the server, which checks the call again (vanilla's conditions, Bellum's refusal unless the lord comes as the player's friend, the influence cost), takes the player's influence and adds his party to the army; vanilla's influence deduction when asking is skipped on the PC (`Summons`) | 1.10.0 | `dialogue-army-summons` |
| 4d | Treaty hostages (`HostagePactBehavior` lines shown, its pacts mirrored): a player ruler's early release or execution of a hostage in their keeping goes to the server, which queues Bellum's judgment as the player (the player rules the receiving house, the pact holds, an execution is allowed) and resolves it at once as the player: the release of both houses' hostages, or the execution, with Bellum's relations and honor; Bellum's map-screen check on resolving passes for that call, as a dedicated server has no map screen (`Hostages`) | 1.11.0 | `dialogue-hostage-pact` |
| 4d | Companion vassal houses (`CompanionSubinfeudationBehavior` lines shown): a player vassal's grant of a barony to a companion, named on the PC, goes to the server with the companion, the barony and the name; the server builds Bellum's grant again as the player (the player holds the barony and a title above it, the gold and influence) and runs Bellum's `TryCreateVassalClan` there: the new house, the barony and its title, the price; what Bellum refuses reaches the player as a notice (`Subinfeudation`) | 1.12.0 | `dialogue-companion-vassal` |
| 4d | Marriage proposals (`SpecificMarriageProposalBehavior` lines shown, vanilla's generic proposal hidden again as in single player): Coop concludes the marriage barter on its server with a MarriageBarterable of its own, which Bellum gave default terms; the PC now sends Bellum's terms when the barter opens (the couple, the house chosen), and the server binds them to Coop's MarriageBarterable for that player and couple, so Bellum's price, checks and household apply there; on the server every player's house keeps a household as the player's own does (`HouseholdMembership.Supports`), so a player's companion may marry. Known gap: Bellum's relations (`DynamicRelationBehavior`) are not mirrored, so the server's price can be higher than the PC's; Coop then refuses the offer and the player offers again (`Marriages`) | 1.13.0 | `dialogue-marriage` |
| fix | Players' clans are noble houses to Bellum everywhere (`PlayerHouses`), and a fief a player's realm takes is deliberated before its vote (`FiefVotes`) | 1.13.2 | `fief-king`, `dialogue-fief-support` |
| fix | Decisions Bellum took for players on the server: a side in a claim feud (`PlayerHouses.Always`), a vote for a sovereign and the crown it wins (`Elections`), terms that end a civil war (`PeaceOffers`), judgment on the defeated (`Tribunals`) | 1.13.2 | `feud-side`, `election`, `civil-war-terms`, `tribunal` |
| 1.5.9 | Bellum 1.5.9: its new ticks, votes, treaty check, dowries and calls, and the questions it now asks (`Restitution`, `Escalations`, `PlayerRulers`) | 1.15.0 | `restitution`, `escalation-conspiracy`, `escalation-feud`, `prisoner-exchange`, `exchange-vote` |
| audit | Kingdom screen buttons that did nothing (`RemoteCalls`), the court of a player's realm (`CourtRulers`), and judgments Bellum's AI gave for players (`Verdicts`) | 1.16.0 | `court-ruler`, `actions-council`, `actions-abdicate`, `actions-fief-back`, `actions-feud-end`, `actions-pacts`, `actions-secede`, `verdict-treason`, `verdict-hostage` |
| audit | News for players (`News`, `NewsGaps`), more state on their screens (`StateMirror`, `Relations`, `Names`), a player's own household (`Lordships`), terms in one's own civil war (`Terms`), marriages offered to players and a royal heiress's claim (`Weddings`), a child heir's regency (`Regencies`) | 1.17.0 | `news`, `lordships`, `terms`, `marriage-offer`, `regency` |
| later | The rest of Bellum's dialogue lines (survey in the side notes, S4-dialogue.md): 4d the ones needing their own server command (spymasters, exile asylum, mercenary bands); the peace parley UI (stage 0) | | |

Stage 3c notes (defaults, reversible): an unanswered civil-war call, treason appeal, feud support call or title
demand does nothing (the player stays where they are, pledges nothing, keeps the title for now); an unanswered feud
ruling is accepted; a feud a player ruler doesn't judge in time is judged by Bellum's AI and isn't put to them again; a
succession opportunity for an absent player is "not yet". A player in a faction whose ultimatum is refused is taken out
of it first and asked, as Bellum does for the player. X4 no longer keeps a player's clan out of claim feuds
(`IsValidFeudClan`): a lord may press a claim on a player's fief, and the ruling comes to the player. Not staged in a suite: the succession opportunity (it needs a
ruler's death with a strong player-led faction waiting) and the feud support call and title demand; their patches are
checked at install (the module logs "not found" otherwise, which `bellum.compat` fails on).

**A player's clan is a "minor faction".** The game marks every player's clan so, and Bellum leaves minor factions out
except `Clan.PlayerClan`, on the server a placeholder. Until 1.13.2 only claim feuds knew better (`IsValidFeudClan`), so no
player could be awarded a fief or vote on one, a player king included. The older adapter in ModderLords.CompatSync.Coop
had the fix for Bellum 1.3.1, from a list of methods, and does not run on 1.5.1. `PlayerHouses` reads Bellum's code at
install instead: it rewrites every player test close to an `IsMinorFaction` read, plus a short list where the two stand
apart (`Whole`), and reports a missing one of the tests fief votes stand on (`Required`). What Bellum's AI may not do to
a player is still `PlayersNotAi`'s. One test is left alone (`Kept`): `HouseholdMembership.Supports`, which `Marriages`
answers for players' houses. That answer also let `LordshipBehavior` run a player's household as a lord's: from 1.13.0 to
1.16.0 it could grant out their vacant villages and hire commanders with their gold (read from the code, not seen in a
game). Since 1.17.0 `PlayerHouses.Household` rewrites every player test in that upkeep. Grants already made stay; the
player can revoke them.

**Deliberation of a fief** opened only for `Clan.PlayerClan`'s kingdom, so a player's realm voted at once and the lobbying
lines of stage 4b never showed. `FiefVotes` opens it for any realm a player's clan is in, tells the players and sends
them the state at once.

**Decisions Bellum took for players.** Where Bellum tells the player apart by `Clan.PlayerClan` alone, the server took a
real player for a lord. `PlayerHouses.Always` rewrites whole the methods where that did harm, and three parts ask the player:

- *Claim feuds:* no player is put on a side unasked. The call for supporters (`Feuds`) is the only way in.
- *Elections:* each connected player votes, and the crown waits for them. Unanswered: the support they gave stands. A
  player who wins is crowned; before, `PlayersNotAi` made them "unavailable" and the crown went to an emergency vote.
- *Civil-war terms:* put to the player who rules the realm. Unanswered: the war goes on. While that ruler is away the
  envoy waits until the offer runs out.
- *Judgment on the defeated:* the winning player gets one house at a time. Unanswered: "Decide later", asked again the
  next day. Bellum's notice of the war's outcome is dropped on the server, where it would hold judgments back for ever.

**The court of a player's realm** (1.16.0). `PlayersNotAi` switched the whole court of such a realm off: no terms, faction
business or mandate elections, and a Royal Peace that was announced and never carried out. `CourtRulers` lets it run. While
Bellum's court ticks are at that realm the server acts as its ruler, so Bellum leaves the Crown's choices alone and its
questions go to them. An abdication, which Bellum finishes on a later tick, gets its player back the same way.

**Buttons that did nothing** (1.16.0). Their calls now go to the server (`RemoteCalls`). Bellum's "could not be completed"
messages are held back for a moment after a call is sent, since the answer comes later. A PC works out which realms are
neighbours by itself (`MaintainFrontierCache`, a few pairs a day), which the pact buttons wait for.

**Heroes made during the campaign** (`NewHeroes`, 1.16.0). On a player's PC such a hero is in the campaign's list of living
heroes but not among the characters `Hero.FindFirst` searches, so Bellum's lookups by id and the module's own (what the
server sends about a lord, a bribe, a summons) found nobody. Where the game's search finds no one, the module now asks the
campaign's lists.

**Judgments** (`Verdicts`, 1.16.0), each put to the player it concerns:

- *Treason, voted by the council:* submit or defy. Never an execution. Unanswered: they submit. Away: cast out by the
  game's own rule.
- *A hostage they hold when a pact breaks:* spare, keep or execute. Unanswered or away: the hostage stays, asked again daily.
- *A title another player demands:* yield or refuse. Unanswered or away: nothing happens and nothing is spent.
- *Treaty votes:* Bellum guesses each house's vote and charges its influence. Players are no longer charged.
- *An ultimatum to a ruler who is away:* it can't be issued until they are back. Bellum's AI could give up their crown.
- *A ruler whose realm's title is held by another house:* Bellum hands the realm to the title's holder. A player keeps their crown.
- *Pacts on a player's screen:* the server's state no longer clears the PC's own list of threatened borders, which left every pact
  "still being assessed".

**News** (`News`, `NewsGaps`, 1.17.0). Bellum writes its news to the log of the game it runs in, on a server read by nobody.
Each line is now offered to every connected player as that player, so Bellum's own rule (their realm, their house, their
notification setting) decides who hears it. The text is written on the server, so it is in the server's language.

**A player's screen** (1.17.0). More behaviours are mirrored; the reasons behind a lord's opinion are sent for the player's own
hero and house only (`Relations`), and other players' heroes show their titles (`Names`, on players' PCs only).

**Rebel, feud and successor realms** (`RealmIds`, 1.17.1). Bellum tells the realms it founds by their ids (`..._rebels_...`,
`bc_feud_...`, `..._indep_...`, `..._restored`), and Coop gives each an id of its own (`Created_9`). So a civil war's or
feud's temporary realm counted as an ordinary one: it could hold courts, sign pacts and treaties, gain titles and have
conspiracies of its own; a house that joined a rebellion lost its court bloc; and a realm that won independence did not
inherit its old realm's laws. The server now keeps the id Bellum asked for, and Bellum's tests read it. The list is saved
with the campaign and sent to players' PCs. Civil wars and feuds of an older save are recognised when it loads; realms
that had already won their independence are not.

The houses Bellum founds for heirs (`bc_partition_...`) are known the same way. Bellum also writes some ids down before it
makes the house or realm, and compares them later (a player's abdication to their child, a rebellion that breaks up its
realm, an estate that crosses houses); the id Coop gave takes the planned one's place in those records. Suites: `feud`,
`civil-war-terms`, `house-split`, `abdicate-heir`, and `saved-war` with `loaded-war`.

Not Coop's doing: Bellum 1.5.9 never finishes dividing two crowns between heirs. `CrownPartitionRouting` lists all of a
house's lands, and the game counts villages among them; Bellum's plan refuses any without a title of its own ("ambiguous
or stale physical ownership snapshot"). The code is the same in single player.

**A player's own challenge for the crown** (1.17.1). `PlayersNotAi` keeps players out of a realm's line of succession, so that
Bellum crowns none by itself. Bellum also asks that line whether a challenger is a lawful heir, each hour, so a player's
challenge was refused or dropped. For that question the line now has players in it (`HereditaryLoyaltyBehavior.GetLine`).
The challenger sends the demand before the ruler sees it, and a player ruler answers it themself (`Challenges`).
A ruler can also give an estate to another player's landless house (`CanGrantVassalEstate`), which was offered and always
refused. Suites: `players-challenge`, `players-estate`, `players-demand`.

**A player's household** (`Lordships`, 1.17.0). It is run by the player. Bellum's three questions (an indenture running
out, a new commander, companions without an estate) go to each player for their own. Unanswered: an indenture runs out, and
a party waits for its commander.

**Companions leading a party** (`PartyLeaders`, 1.17.2). A companion needs an estate or an indenture to lead a party. Bellum
checks it as the clan screen makes the party or changes its leader, but Coop's patch on the same methods answers first and
skips the rest, so the server made the party and Bellum disbanded it within the hour and left the companion a fugitive. The
check now runs on the player's PC ahead of Coop's, names the companion and says what they need. In Coop the leader list does
not grey such a companion out as Bellum means it to, so they can still be picked and are refused then. Suite: `companion-party`.

**Terms in one's own civil war** (`Terms`, 1.17.0). The kingdom screen's peace button opens Bellum's choice of terms, and the
server puts it to the player's council. A player whose house a saved feud holds on a side is told once per loaded campaign,
and can withdraw: a side Bellum chose can't be told from one the player chose, so nothing is undone for them.
Bellum counts a rebellion inside a realm that itself broke away as a foreign war, and turns peace votes in those into a
parley, which a server shows nobody; while the server acts for a player it leaves the vote alone.

**Marriages** (`Weddings`, 1.17.0). Lords' houses offer players marriages through Coop's own offer; the terms are made on the
server and sent to the PC. A royal heiress married into a player's house carries her claim there.

**A child heir** (`Regencies`, 1.17.0). When a player dies, Coop's list of heirs follows Bellum's law. If the lawful heir is a
child the player chooses a regent and plays on as them. When the ward comes of age the player is asked; yes makes them the
ward. Unanswered: the regency goes on and they are asked again.

## Bellum 1.5.9

The module is made for 1.5.9 since 1.15.0; older versions are not supported. Newer versions will come, so what it can it reads
from the Bellum it finds, and what only a later version has is looked for quietly:

- **Ticks** (`ServerDecides.PatchFound`): besides the list, every tick a Bellum behaviour listens to is turned off on
  players' PCs, except those that only draw or log (`Screens`). The log names the ones found this way (16 in 1.5.9).
- **Calls by reflection** (`Reflect.Args`): 1.5.9 added optional arguments to `ResolvePetition` and `ShouldRefuseCallToArms`,
  which broke a player's army summons and the AI's judgment of a feud a player ruler left unanswered. Compare the
  signatures too when Bellum updates: the module's log only shows that a method exists.
- **Realms that ended** (`EndedRealms`): players' PCs kept realms the server had ended, because Coop did not send that
  change. The server now sends the list when one ends and with each day's state.
- **Questions** (`Prompts`): their numbers are now unique to a server run, so an old window can't answer a new question.
- **Votes** (`DecisionSync.All`): every decision type Bellum has is registered with Coop. 1.5.9 added a client kingdom's
  motion and a prisoner exchange. A PC can't check those against its own old state, so there the server's word stands.
- **Treaty draft gate**: the test moved to `CouncilProspect`. **Marriages**: Bellum now agrees the dowry in the
  conversation, so the server is told the sum, checks it against Bellum's own, and prices the barter by it.
- **Fiefs demanded back after a civil war** (`Restitution`), **a conspiracy or feud that comes to a head**
  (`Escalations`), **an exchange of prisoners or a client kingdom's union** (`PlayerRulers`): Bellum asks "the player",
  and on the server its AI answered for real ones. Now each goes to the player it concerns. Unanswered or away: the
  matter waits and they are asked again. An unanswered exchange is refused.
- **Calls** (`RemoteCalls.Later`): seizing a title from the Hierarchy, and resigning a council office.

Not offered in co-op yet: betrothals of children (the lord asks to wait until both are of age), a marshal's campaigns,
orders to armies (`RoyalArmyOrdersMixin`), council tasks, offering one's realm as a client kingdom (`bc_submit_`), and
lobbying over a client kingdom or an exchange (`bc_client_lobby`). A player judged by "the king's fury" gets no warning first.

Stage 1 notes: Bellum's dialogue lines and buttons are off on players' PCs, not routed, until stage 3. Bellum's own
inquiries are not suppressed generically (its diplomacy action menu wraps vanilla's war and peace proposals), but the
ticks that raise them are off on players' PCs. Bellum's seven patches that took a player's vanilla policy, expulsion,
fief and diplomacy proposals into its own deliberations, and the one that hid vanilla's marriage line, answer "vanilla"
on players' PCs, so Coop sends those proposals to the server as in any co-op game.

Found while testing stage 1: **a treaty for a player's realm rarely reached their vote.** Before Bellum puts an
automatic treaty forward (`ForeignTreatyBehavior.CanSubmitAutomaticDraft`) it asks whether both councils would accept,
except the player's own realm, whose player decides. On a dedicated server a player's realm was judged as a lord's: its
"council" was the player's own hero, read by Bellum's AI ("reject by sole ruler assessment" in Bellum's log), which
refuses to lose a war or pay a tribute. `TreatyDraftGate` treats a realm a connected player rules as the player's in
that check, so the draft goes forward and TreatyVote puts it to the player. `treaty-lose` fails without it (Bellum's
log: "Automatic treaty deferred before submission ... loser=reject by sole ruler assessment").
Bellum also drops a white peace unless both realms are tired of the war, except when the player rules one of them; since
1.15.0 a realm a connected player rules counts there too. 1.5.9 made that matter: a player ruler counts as willing to
hear any draft, so a draft with no terms is now often the one it picks.

## How Coop treats a mod like Bellum

- **Every PC runs all of Bellum.** The server and each player's PC run every campaign behaviour, so each PC computes
  its own rebellions, treaties, councils and titles.
- **Bellum's own state is never synced live.** Coop syncs vanilla objects through its GameInterface services. A
  behaviour's `SyncData` reaches a player once, inside the server's save when they join, and then drifts. Bellum
  1.5.1 has 105 behaviours and about 400 `SyncData` keys.
- **A player's writes go one of three ways** (evidence: Coop nightly GameInterface, analysis only):
  1. **Refused on the PC, replayed from the server:** `DeclareWarAction`, `MakePeaceAction`, `ChangeRelationAction`,
     `GiveGoldAction`, `MarriageAction`, `KillCharacterAction`, `TakePrisonerAction`, `ChangeOwnerOfSettlementAction`,
     `DestroyClanAction`, `ChangeKingdomAction` (`Clan.SetKingdomInternal`), policies, `RemoveDecision`.
  2. **Applied on the PC, overwritten by the server's next write (AutoSync):** `Kingdom._rulingClan`, `Clan._leader`,
     `Clan._influence`, `Hero.Gold`, `Hero.Clan`, kingdom name and banner, mercenary flag, tributes, direct
     `SetHeroRelation`. Bellum code on a PC that writes these makes that player see a different king or leader for a
     while.
  3. **Forwarded to the server with little or no check:** `Kingdom.AddDecision` of a type Coop can send,
     `EndCaptivityAction` for any hero who isn't a player, `StartAlliance`, `Hero.SetName`, `Clan.ChangeClanName`.
     These are the dangerous ones: a PC's own Bellum can change the server's world.
- **Not blocked anywhere:** creating a kingdom, clan or hero on a PC. It exists only on that PC, with no Coop id.
- **Mod kingdom decisions:** Coop nightly has `KingdomDecisionTypeRegistry.Register<T>(write, read)`. A type that
  isn't registered is decided by the server's AI with no player vote. On a PC it is refused with "can't be proposed in
  Coop". Server and players must register the same types or the join is refused.
- **The player on the server.** On a dedicated server `Hero.MainHero` / `Clan.PlayerClan` is a placeholder nobody
  plays. Bellum asks `== Clan.PlayerClan` to tell "the player" from the AI, so **on the server every real player's
  clan and realm is run by Bellum's AI**, and every popup Bellum puts to "the player" goes nowhere. Most of those
  popups also need a `MapState`, which a dedicated server never has. The module's `Coop.IsPlayerHero` /
  `IsConnectedPlayer` (from Coop's `HeroExtensions.IsPlayerHero`) is the test to use instead.

So the general rule for the module: **Bellum decides on the server; players' PCs only show.** On a player's PC,
Bellum's state-changing ticks are off, and so are the player actions that would change only that PC. On the server,
Bellum keeps its AI away from realms and clans that real players lead.

## Already covered (module v1.1.0, suite `bellum/coop`)

| Area | What the module does |
|---|---|
| Council caches | Locked, so Coop's parallel party tick can read them. |
| Kingdom founding | Players' PCs found no kingdoms. `KingdomCreationSafetyHelper.CreateKingdom` is the only caller of `Kingdom.CreateKingdom` in 1.5.1 (9 callers), so the guard covers every path; a sweep removes any kingdom without an id. |
| Peace parley | Off on players' PCs; peace is the vanilla kingdom vote. |
| Voted peace | A vanilla peace vote in a player's realm passes Bellum's guard, except when an ally's call to arms forbids a separate peace (`AlliancePeaceRestriction`). |
| Treaty vote | A Bellum treaty for a realm a connected player rules becomes a vanilla peace vote there. |
| Internal peace | The server runs `InternalPeaceSettlementBehavior.OnTick` despite having no map screen; players' PCs skip it. |

## Per-system findings and proposed decisions

Columns: **Where it acts** (S = the server's copy matters, P = players' PCs act too); **Problem in Coop**; **Decision**
(proposed); **Cost** (L/M/H).

### Cross-cutting (fix these first; they cover most systems)

| # | Problem | Decision | Cost |
|---|---|---|---|
| X1 | Bellum's AI on **every PC** files vanilla-type decisions (policies, expulsions, fief claimants, alliances, trade agreements, king selection) through `IdeologyBehavior.AddDecisionAsModAction`, influence cost waived. Coop forwards each PC's copies to the server, which adds them again. So duplicate votes, and a fief can be voted away twice. Bellum's own decision types are refused on PCs with a "can't be proposed in Coop" message, possibly daily. | Players' PCs: refuse `AddDecisionAsModAction`, except a decision the PC's own clan proposes. | L |
| X2 | Bellum's daily/hourly/weekly ticks on PCs keep diverged copies of factions, feuds, titles, councils, pacts and hostages. Some of their writes leak to the server (X1, X3) or overwrite AutoSync fields locally. | Players' PCs: skip the state-changing ticks of the behaviours listed below (one prefix group, the same `Coop.OnPlayerPc` test as InternalPeace). The PC keeps the state it got at join for its UI. | L |
| X3 | Leaks from PCs to the server: `EndCaptivityAction` (treaty prisoner release, hostage release, household ransom) and `StartAlliance` (`ClientKingdomBehavior.EnsureProtectedAgreements`). A PC can free real prisoners for a treaty the server never signed. `HouseholdRansomBehavior` skips the gold on the PC but the release still reaches the server, so the ransom is free. | Players' PCs: skip `RetainedTreatyPrisonerBehavior.ReleaseByTreaty`, `HostagePactBehavior.Release`, `HouseholdRansomBehavior` selection, `ClientKingdomBehavior.EnsureProtectedAgreements`. | L |
| X4 | Server: Bellum's `== Clan.PlayerClan` checks see the placeholder, so real players are run as AI. Examples: an ultimatum accepted for a human ruler gives away their crown; a treason vote can execute a human clan's leader; humans' family married off, put under a regent, partitioned into cadet clans, given as hostages; their realm dragged into defensive pacts; their gold spent on espionage; their clan rallied into a rebellion or feud. | Server: where Bellum's AI acts for a clan or realm, skip clans that have a player hero (`Coop.IsPlayerClan`). Sites are listed per system below. | M |
| X5 | Player actions in Bellum's own screens, dialogs and inquiries run only on the PC (factions, ultimatums, feuds, law changes, titles, lordships, marriages, barters, council incidents). The player sees a result the server never got. | Players' PCs: hide or refuse them with one line: "In co-op, the server decides this." Where vanilla has a Coop-supported path, fall back to it (companion to lord, leave kingdom). | L |
| X6 | Popups and processors gated on `MapState` never run on a dedicated server. | Server: lift the gate where the processor itself is needed (ElectiveContest, landless realm recovery), as InternalPeace does. Leave popups dead. | L |
| X7 | Relations: `DynamicRelationPatch` overrides every relation read with Bellum's per-PC memory and writes it back. On PCs this fights Coop's synced relations. | Players' PCs: off. | L |

### Diplomacy

| System | Where it acts | Problem in Coop | Decision | Cost |
|---|---|---|---|---|
| Defensive pacts (`DefensivePact*`, `DefensivePactJoinDecision`) | S, P | Tick on every PC; the join decision is a Bellum type (AI-decided on the server, refused on PCs). A player's realm joins and is dragged into war with no vote. | X2 tick off on PCs; X4: AI pacts skip player-ruled realms. Later (M): register the join decision so players vote. | L / M |
| Hostage pacts, HostagePeace terms (`HostagePactBehavior`) | S, P | Hostages taken from a player's family; a held hostage can be executed when a pact breaks; judgment and disposition popups need MapState. | X2, X3, X4. | L |
| Retained treaty prisoners, household ransom | S, P | Release leaks from PCs (X3); free ransom. | X3; household ransom off on PCs. | L |
| Foreign treaties (`ForeignTreatyBehavior`) | S, P | On a PC every war without that player counts as AI-only, so the PC drafts and applies its own treaties (releases leak). | X2, X3. Server treaties for player realms: TreatyVote (done). | L |
| Voluntary pacts (`VoluntaryPact*`, `VoluntaryPactDecision`) | S, P | Same as defensive pacts; target choice needs MapState. | X2, X4. Later (M): register the decision. | L / M |
| Client (vassal) kingdoms (`ClientKingdomBehavior`) | S, P | Bellum vetoes `DeclareWarAction` / `MakePeaceAction` for client kingdoms, **including Coop's replays on PCs**, so a client kingdom at war with the server shows at peace on every PC. Also the `StartAlliance` leak. | Players' PCs: `ClientKingdomBehavior.Can*` answers yes (Coop's replay always wins). X3. | L |
| War score (`WarScoreBehavior`, `WarPeaceRevampBehavior`) | S | The PC's widget shows the PC's own score. Terminal war score ends feuds directly on the server (good). | X2 resolution off on PCs. Mirroring the score to PCs: later (M). | L |
| Espionage (`ProxyWarBehavior`) | S, P | Spymaster missions on a PC change only that PC; the server spends a player's gold. | Spymaster off on PCs (X5); X4. | L |
| Royal Peace decrees, Appeasement, ComradesInArms, MarriageAlliance, ConflictCallResponse | mixed | Appeasement barters only change the PC. ConflictCallResponse is letters about the player's own rebellion (not an allied call to arms), shown from the PC's own rolls. | Appeasement off on PCs; ConflictCallResponse off on PCs; decrees tick off on PCs; others as is. | L |

### Court and internal politics

| System | Where it acts | Problem in Coop | Decision | Cost |
|---|---|---|---|---|
| Court agenda, `MandateReformDecision`, realm laws | S, P | X1 duplicates; mandate ballots refused on PCs daily; AI picks court business (wars, protection) for player-ruled realms. | X1, X2; X4: no AI court business for player-ruled realms. Later (M): register the decision. | L / M |
| Policy, expulsion, fief deliberations | S, P | X1 duplicates (fiefs reassigned twice). Bellum intercepts the vanilla policy and expel buttons and queues them on the PC; they reach the server later, free. | X1, X2; let vanilla's buttons through on PCs so Coop sends them as normal. | L |
| Privy council (`PrivyCouncilAppointmentDecision`) | S, P | Players never vote on appointments; a PC's council differs from the server's. | X2. Later (M): register the decision; send the office holders to players. | L / M |
| Council incidents | P | Coop's `Incident.InvokeOption` prefix eats the click (Bellum's incident isn't a registered object), so the choice applies nowhere and the incident stays pending. | Off in Coop. | L |
| Treason and purges (`IdeologyBehavior`) | S | A treason vote against a human clan runs the AI rebel-or-execute path: `KillCharacterAction`, fief confiscation, forced civil war, no prompt. | X4: for a player clan, the outcome is a plain expulsion. | M |
| Lobbying, bribes, controversies, crown authority, ideology shocks | S, P | Barters never pledge on the server. | Lobby, bribe and indict dialogue lines off on PCs (X5); ticks X2. | L |
| Bellum's game models | S, P | Read local state, but the server computes the real values and Coop syncs them; on PCs only previews differ. | Leave as is. | – |

### Succession, titles, households, marriage

| System | Where it acts | Problem in Coop | Decision | Cost |
|---|---|---|---|---|
| Crown accession on a ruler's death (`CrownAccessionBehavior`, `HereditaryDeathAccessionPatch`) | S | Bellum patches `KillCharacterAction.ApplyInternal`, which Coop replaces, so Bellum's hook never runs: Coop picks a ruler and opens a king vote, then Bellum installs its heir an hour later. The crown changes twice. | Server: when Bellum owns the death (`OwnsDeath`), Coop's leader-death handler steps aside and Bellum's `AfterDeath` runs. **Confirm in game first.** | M |
| Succession law, challenges, elective succession and contests, partition, regency | S, P | Ticks on PCs; `ElectiveContestBehavior`'s driver needs MapState (dead on the server, live on PCs, where it can set a ruling clan locally). On the server an AI regent can take a dead player's clan, a player's clan can be partitioned, an AI answers a challenge for a player's realm. | X2; X6 for ElectiveContest; X4 for regency, partition, challenges. Player law change and abdication: X5 off. | L / M |
| Feudal titles, `Hero.Name` prefix | P | The prefix is a getter postfix (no write, no sync), so each PC shows titles from its own records. Its name cache is changed inside the getter, which races if Coop reads names off the main thread. | X2 title ticks off on PCs; title actions off (X5); name cache under the module's lock. Titles a player sees can lag the server; syncing them is later (H). | L |
| Title acquisition, usurpation, claim fabrication, de jure drift, feudal service | S, P | Same as titles. | X2; player actions X5. | L |
| Lordships (`LordshipBehavior`) | S, P | Dialogs and indentures only change the PC. | X2; dialogs off (X5). | L |
| Companion subinfeudation | P | Bellum's dialog leaves a ghost clan on the PC and does nothing on the server. | Off on PCs; vanilla "make companion a lord", which Coop supports. | L |
| Cadet households, mercenary bands (`DynamicMercenaryBandService.TryCreateBand`) | S, P | `Clan.CreateClan` on every PC: local ghost clans with the server's id. On the server, players' family members can be split off. | Refuse clan creation by Bellum on PCs; X4. | L |
| Marriage (strategic, specific proposals, player agreements) | S, P | `PursueDynasticMarriage` marries off players' family on the server; Bellum's player marriage agreements live only on the PC. | X4 (no direct marriage of a player clan's members); Bellum's player marriage dialog off on PCs (vanilla marriage barter stays). | L |

### Civil wars, rebellions, claim feuds

| System | Where it acts | Problem in Coop | Decision | Cost |
|---|---|---|---|---|
| Factions, ultimatums, rebellions (`FactionManagerBehavior`, `FactionObject`) | S, P | Server: a human ruler's ultimatum is accepted by AI (crown handed over), human clans are rallied into rebellions. PC: the Factions tab actions (create, join, ultimatum, disband, surrender) run locally, some calling `ResolveLiegeVictory` / `ResolveRebelVictory` directly. Refused kingdoms retry, so the ultimatum can show again. | X2, X4, X5. "Leave kingdom, keep fiefs" already reaches the server (Bellum adopts it as an independence war); keep it. | L / M |
| Called to a civil-war side (`CivilWarPlayerCallContext`) | P | The choice applies only on the PC. | X5 off; the server's X4 keeps a player clan out. | L |
| Civil war resolution, landless realms | S | `ProcessLandlessRealmRecovery` needs MapState, so landless realms never retire on the server. | X6. | L |
| Claim feuds (`ClaimFeudBehavior`, `ClaimFeudWarBehavior`) | S, P | Feuds end on the server by war score, the daily tick, surrender or royal peace (not screen-gated), plus council votes through InternalPeace (covered). Server presses claims and judges petitions for players. PC petitions and surrenders stay local. | X2, X4, X5. | L / M |
| `ConflictOutcomeBehavior` | S | MapState-gated; if the placeholder clan ever sits in a kingdom, its queue never empties and blocks post-war tribunals. | Check in game; X6 if needed. | L |
| First-year civil-war grace | S | Set at new game and reaches players in the save; date-based, so every PC agrees. | As is. | – |
| Diplomacy mod's direct peace | P | `DiplomacyDirectPeaceCompatibilityPatch` is missing from the module's peace targets. | Add it to `BellumPeaceTargets`. | L |

## Stage 2: Bellum's AI leaves players alone on the server

Until stage 3 asks players, Bellum's AI must not act *for* or *against* a real player's clan, hero or realm on the
server. Bellum tells the player apart with `== Clan.PlayerClan`, which on a dedicated server is the placeholder, so
every real player gets the AI treatment.

**Design.** One data-driven patcher (`PlayersNotAi`): a list of Bellum methods, each with the argument that names a
clan, hero or realm, and the answer to give when that is a player's (skip, false, null). On the server, a prefix
reads the argument and, for a player's, answers without running Bellum's AI. The list is chosen so each early answer
leaves no half-done state (no pending flag that would wait forever). Each entry is logged at install; one missing is a
"not found" line the `bellum.compat` step fails on. Single player and players' PCs are untouched.

**What it covers** (high harm first):

| Harm | Bellum path | Answer for a player's clan or realm |
|---|---|---|
| Crown given away | a court faction's ultimatum to a player-ruled realm, accepted by the AI | the faction issues no ultimatum there |
| Leader executed, fiefs confiscated | a treason or expulsion outcome against a player's clan | a plain expulsion only |
| Family married off | strategic and dynastic marriages | no marriage of a player clan's members without their offer |
| Clan split or ruled by a regent | partition, cadet households, regency, mercenary bands | none for a player's clan |
| Crown contested | succession challenges and disputed elections answered by the AI | not for a player's realm |
| Dragged into war | defensive and voluntary pacts, court business, protection | not for a player's realm |
| Hostages | taken from a player's family, or executed while a player holds them | none |
| Gold spent | espionage paid from a player's purse | none |
| Clan rallied | into a court faction, rebellion, civil-war side or feud | not a player's clan |

Found while testing: a new player's clan is a minor clan on the server, and Bellum refuses to charge a minor clan
with treason, so the treason entries rarely fire today; they stay for clans that grow out of it. Bellum's other AI
tests (factions, marriages, regency, partition, feuds, refuge) do take players' clans, and those entries fire.

Choices made here (Andy can reverse them): a player's clan is kept out of Bellum's hereditary crown line (a player can
still be elected or made ruler in vanilla ways), and a disputed election is skipped in any realm with a player in it.

**Crown accession.** Coop replaces `KillCharacterAction.ApplyInternal`, where Bellum hooks a ruler's death, so Coop
picks a new ruler and opens a king vote, and an hour later Bellum installs its own heir: the crown changes twice.
On the server, when Bellum owns that death, Coop's leader-death handling steps aside and Bellum's accession runs once.

**Tests** (module `bellum`):
- `players-not-ai`: on the server, Bellum's own cheats aim each path at the player's clan or realm (an ultimatum, a
  treason charge, a marriage, an heir challenge, a pact); the player's hero is alive, rules, keeps its fiefs and family,
  and is at peace, on both sides. Each check fails without the module's entry.
- `crown`: an AI realm's ruler dies on the server; the crown changes once, to Bellum's heir, and the same on the
  player's PC, with no king vote left open.

## Player agency (stage 3)

Without it, co-op players live in a world Bellum runs but can't play its politics. They can't found or join a faction,
issue an ultimatum, lead a rebellion, press a claim, sit on a council, change succession law, take titles or grant
lordships. Nothing is put to them, and a realm a player rules plays like a vanilla kingdom. Players would keep only
vanilla politics: votes (including Bellum treaties, through TreatyVote), proposals, and leaving a kingdom with fiefs.
That is most of what Bellum adds for a player, so the module lets players in.

Bellum's player paths are wired to `Clan.PlayerClan` / `Hero.MainHero`, but they reduce to four pieces, built once:

1. **Prompts to a player.** Where the server's Bellum would ask "the player", it asks the player concerned. The
   question (title, text, options) goes to that player's PC, the answer comes back, and the server applies it. If
   nobody answers in time, Bellum's AI answers as it would for a lord. (Pattern proven by ModderLords' 1.3.1 adapter:
   `BellumPrompts` / `BellumPromptSites`.)
2. **Actions from a player.** Bellum's own buttons and dialog lines on a player's PC (Factions tab, feud screens,
   Succession tab, title and lordship dialogs) don't apply locally. They send a request ("found a faction with these
   clans", "press this claim") and the server applies it.
3. **"As this player" on the server.** While the server applies an answer or a request, `Clan.PlayerClan`,
   `Hero.MainHero` and `MobileParty.MainParty` answer for that player (a main-thread, call-scoped override of the
   getters), so Bellum's own appliers run unchanged. Elsewhere, Bellum's `== Clan.PlayerClan` tests that keep the
   player out of AI loops read "is any player" (`PlayerComparisonRewriter`, which ModderLords already has, rebuilt
   inside the module). Bellum's UI and inquiry calls inside an applier are skipped on the server.
4. **Bellum's state on a player's PC.** When a player opens a Bellum screen (Factions, Hierarchy, Succession, feuds,
   council), the server sends the part of its Bellum state that screen reads, so the screen and title names match the
   server.

**Channel.** The module has no network messages today. The pieces use Coop's own message system (`ICommand` /
`IEvent` with handlers in Coop's `Coop.Core.Server.Services.*` / `Coop.Core.Client.Services.*` namespaces, which
ModderLords.CompatSync.Coop already uses). To keep the module loading in single player and against a changed Coop,
the network part is a second assembly in the module (`BellumCivileCoopCompat.Net.dll`) compiled against Coop's DLLs
and loaded only once Coop is found. The core stays reflection-only. Server and players must run the same module
version (they already must for Coop).

**Risks.** Bellum code run "as a player" may show UI or touch other systems that read `MainHero` (other mods, Coop
itself): the override must be short, on the main thread, with Bellum's UI paths skipped on the server. Coop may
already patch some of these getters; check before building piece 3. Each feature gets its own Coop suite.

**Built (1.4.0).**
- *Channel.* `BellumCivile.CoopCompat.Net.dll` is built against the Coop nightly and loaded by the module once Coop's
  `GameInterface` is loaded. Two generic messages (`BellumAgencyRequest`, `BellumAgencyMessage`) carry a kind and
  strings. Coop's handler discovery (namespaces `Coop.Core.Server.*` / `Coop.Core.Client.*`) builds the handlers when a
  session starts. The server takes the sender from Coop's player list, never from the message. A PC on another
  protocol is refused and told once.
- *Acting as a player.* `AsPlayer` opens Coop's own `MainHeroSubstitutionScope` by reflection for one call on the
  main thread. While it is open, stage 2's guards let Bellum treat that player as the player.
- *Prompts.* A site runs as its connected player; the question Bellum would show is caught, sent to that player and
  shown there; the answer runs Bellum's own yes or no as that player. Unanswered after `Prompts.AnswerSeconds` (600 s),
  the site's fallback answers. First site: a court faction's ultimatum to a realm a connected player rules (fallback:
  refuse; the player keeps the crown). A disconnected ruler is not asked, and stage 2 keeps the ultimatum from
  happening.

- *State.* The server runs a Bellum behaviour's own `SyncData` into a recording data store (as a save does) and sends
  it to players; their PC runs the same `SyncData` from it (as a load does), then drops Bellum's lookup caches. Game
  objects travel as ids (a player's hero and clan by name, since their ids differ between PCs), Bellum's records as
  the game's saveable fields, types without assembly versions. Mirrored: `FactionManagerBehavior`,
  `ClaimFeudBehavior`, `FeudalTitleBehavior`; sent each game day, on request (a player's PC asks once it has the
  server's campaign, so a joining player has it at once: `state-on-join`), and after a player's action.
- *Factions tab.* Join (or leave), Found, Ultimatum and Create send the selection; the server builds Bellum's own
  `FactionsWindowVM` as that player, selects the same faction and action from its state, and presses the same button
  (Bellum's checks and costs apply there). A confirmation comes to the player as a question, Bellum's lines to "the
  player" as notices, and the player then gets the server's state.

**Order** (what players feel most first; each is a small adapter on the four pieces plus a suite):

| Step | Features |
|---|---|
| A1 | Being asked: an ultimatum to your realm, a call to a civil-war side, treason solidarity, a succession opportunity, feud rulings for your realm. |
| A2 | Factions: found, join, issue an ultimatum, lead and surrender a rebellion. |
| A3 | Claim feuds: press, petition, surrender, withdraw. |
| A4 | Titles, lordships, succession law, abdication. |
| A5 | Council seats, appointments and incidents; Bellum marriages; hostage judgment; regency of your clan. |
| A6 | Players vote on Bellum's own decisions (`DefensivePactJoinDecision`, `VoluntaryPactDecision`, `MandateReformDecision`, `PrivyCouncilAppointmentDecision`) through Coop's `KingdomDecisionTypeRegistry`; the payload carries the Bellum state their text and `IsAllowed` read. |

As each step lands, its X5 "off on players' PCs" line becomes "routed to the server", and its X4 guard becomes a
prompt to the player.

## ModderLords' older Bellum adapter (1.3.1)

Two layers, both written for Bellum 1.3.1:

- **Layer A, the operation adapters** (`src/ModderLords.CompatSync.Coop/Operations/BellumCivile*Adapter.cs`,
  `BellumPrompts`, `BellumPromptSites`, `BellumPlayerClans`, `BellumClientProjection`, `BellumScreenRefresh`; docs
  `BELLUM-CIVILE-ADAPTER.md`, `BELLUM-VALIDATION-INSTRUCTIONS.md`). They install only with the validation token and a
  SHA-256 pin on the 1.3.1 DLL, so **on 1.5.1 they never install**. If forced, they'd do harm: several targets are
  gone (`DynasticHeirBehavior.OnHourlyTick`, `StrategicMarriageBehavior.OnDailyTickHero`, `OnDailyTick_Treason`, the
  fief redistribution builders, `_realmLaws`), and `OnRulingClanChanged`'s second parameter changed meaning.
- **Layer B, ModderLords' built-in copies of the module's patches** (`src/ModderLords.CompatSync.Coop/Bellum*.cs`).
  `Bridge.Tick` turns them off whenever `BellumCivileCoopCompat.Hooks` is loaded, and the launcher always loads the
  module next to Bellum, so they are dormant. As a fallback they are stale (no internal peace; 1.5.1 dropped the
  minimum-war check they rely on).
- `supported-mods.json` claims Bellum's prompts "open one at a time and never during a battle". That was Layer A's
  validation mode and isn't true today.
- ModderLords' own mod-decision sync (`ModKingdomDecisions.cs`) hooks `ServerKingdomHandler`, which Coop nightly no
  longer has, so it only logs "changed shape".

**Proposed: retire both layers** in their own PR. Keep `StandaloneBellum.cs` (the module's Hooks wiring),
`ClientKingdomDecisions`, `KingdomVoteTimeoutAi`, `SerializedState` and `PlayerComparisonRewriter`. Correct
`supported-mods.json`. Moving `ModKingdomDecisions` to `KingdomDecisionTypeRegistry` is a separate follow-up.

## Test plan (module `bellum`, Coop suites)

Each suite compares the server with `client:1` and has at least one check that fails without the module's fix (run
once with the fix turned off to prove it).

| Suite | Checks |
|---|---|
| `coop` (exists) | Module patches found; civil war ends on the server; a player's peace vote ends a war. |
| `treaty-vote` | A Bellum treaty drafted for the player's realm arrives as a peace vote with the tribute; voting yes signs Bellum's treaty on both sides; voting no keeps the war and isn't asked again. |
| `alliance-block` | With an ally's call to arms on the war, the player's peace vote is blocked on the server and the war stays on both sides. |
| `feud` | A claim feud started on the server ends on the server (war score or settlement) and the player sees it end. |
| `no-kingdoms` | Bellum on the player's PC tries to found a kingdom: no kingdom without an id appears, and the kingdom lists match. |
| `firewall` (X1, X3) | A run of game days with an idle player: the server gets no decisions, captivity ends or alliances from the player's PC; the player sees no "can't be proposed" message; vanilla decisions on the server aren't duplicated. |
| `players-not-ai` (X4) | Server: an ultimatum, treason vote, dynastic marriage, regency and pact against the player's clan or realm leave it unchanged. |
| `client-kingdom` | A client kingdom's war is at war on the player's PC too. |
| `crown` | The player's realm's ruler dies: the crown changes once, to the same heir on both sides. |
| `relations` | After server-side relation changes, the player's and the server's relations with a lord match. |
| `player-actions` (X5) | Bellum's player actions are refused on the PC with the co-op line; vanilla leave-kingdom still reaches the server. |
| `agency-*` (A1 to A6) | One suite per step: the server's prompt reaches the player and their answer applies on the server and both sides agree; with no answer the AI decides after the timeout; a player's request (found a faction, press a claim, take a title) applies on the server and the player's Bellum screen shows the server's state. |

## Open questions (check in game before writing the patch)

1. Harmony prefix order on `Kingdom.AddDecision` (Bellum has about 10 prefixes; Coop's returns false).
2. Whether Coop's join transfer carries Bellum's `SyncData` (expected: yes, once).
3. Whether an unanswered inquiry on the dedicated server leaves `InformationManager.IsAnyInquiryActive()` true, which
   would block every Bellum feature gated on it.
4. What `Clan.PlayerClan.Kingdom` is on the server (affects `ConflictOutcomeBehavior`).
5. Whether clans the server creates reach players renamed `Created_<n>`, which breaks Bellum's id checks.
6. Crown death: Coop's `HandleKingdomLeaderDeath` and Bellum's accession, observed on a ruler's death.

Raw survey notes (file:line citations into the decompiles) were kept outside the repo with the session notes.
