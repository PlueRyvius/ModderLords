# Retinues 2.0 in Coop: feature coverage

Fork `coop-2.0` at 74a74db4 (v2.0.0.16-coop.6). Built 2026-12-13 from the fork's source folders, ModderLords'
`retinues/*` suites and the audit in the fork's `docs/COOP-PORT.md`.

- **Tested**: a harness suite checks it on the server and the player's game.
- **Audited**: the code was checked for Coop and fixed or judged harmless, but no suite runs it.
- **Untested**: nobody has checked it in Coop.
- **Off**: turned off in Coop on purpose.
- **Suspect**: reading the code suggests it is wrong in Coop.

## Troops and the editor

| Feature | Status | Evidence |
|---|---|---|
| Clan troops made on the first fief | Tested | editor, two-players |
| Kingdom troops (on founding or ruling a kingdom) | Untested | Same code path as clan troops, but no suite creates a kingdom |
| Rename, skills, equip and unequip, gender, equipment sets, upgrades added and removed | Tested | editor, stubs, stub-reuse, skill-burst |
| Formation class, traits, captain, culture and race changes | Untested | Relayed like every editor action, never run |
| Copy and paste of equipment | Tested | gold, editor (paste) |
| Mount requirements | Tested | mounts |
| Buying gear, stock | Tested | gold, two-players |
| Refused edits roll back | Tested | refused, gold |
| Tier caps (setting) | Audited | A7 |
| Universal (global) editor | Off | Forced off in a session |
| Culture troop edits made in single player, then hosted | Tested | hosted-edit, hosted-check, hosted-reload, takeover-* |
| AI clans' custom troops (House Guard, Champion, King's Guard) | Tested | npc-troops |
| Extra-root trees outside a faction roster | Untested | A2 says "not sent yet" |
| Barber (appearance) for troops | Untested | |

## Retinues

| Feature | Status | Evidence |
|---|---|---|
| Default retinue per player clan | Tested | feats, convert |
| Unlock progress, messages and New Retinue pop-up | Tested | notices |
| Converting troops into a retinue on the party screen | Tested | convert, feats, leadership-xp |
| Retinue rank-up charges the right player | Tested | gold |
| Max retinue ratio | Untested | The ratio check runs on the party screen |
| Moving retinues between parties (companion parties, new clan party) | Suspect | `RetinueTransferPatch` compares with `MobileParty.MainParty`. It probably works on the player's own game, but nobody has checked whether the server agrees |
| Retinue health and morale bonuses | Audited | Run in the battle, harmless |
| AI retinue auto-upgrade skipping players | Audited | A9 |
| Survival chance | Untested | |

## Experience and skill points

| Feature | Status | Evidence |
|---|---|---|
| Skill points from battle XP | Tested | battle-xp, earn |
| Shared skill pool per player clan | Tested | pool, earn |
| XP rules for a player's own party | Tested | #455 suite |
| Leadership after upgrades | Tested | leadership-xp |
| XP from auto-resolved battles (`BattleSimulationXpBehavior`) | Untested | |
| Hideout shared XP | Untested | |
| Upgrade XP cost (setting) | Untested | |
| Staged (timed) skill and item training | Untested | `Staged*ProgressBehavior` runs on the server only |

## Doctrines and feats

| Feature | Status | Evidence |
|---|---|---|
| Acquiring a doctrine for gold, per player clan | Tested | doctrines |
| Daily feats | Tested | doctrines (Public Safety) |
| Battle, upgrade and conversion feats | Tested | feats (Bounty Hunters, Forged in Battle, Raise the Vanguard) |
| Rescue Mission (prison break) | Tested | rescue |
| The other ~50 feats | Audited | Run through the same `CoopFeats` paths; only the few above were played |
| Doctrine effects in battle (Indomitable, Captains) | Audited | Use the troop's own clan |
| Doctrine effects on caravans, militia, villagers | Audited | `Doctrine.IsAcquiredBy` |
| Brawler and the five quest feats | Off | The arena runs only on the player's game, and Coop turns quests off |
| Retinues' own doctrine tests | Tested | owntests |

## Unlocks and items

| Feature | Status | Evidence |
|---|---|---|
| Campaign unlocks, discards | Tested | unlocks |
| Kills unlocks | Audited | Go through `UnlockProgress` like discards |
| Ruler capture vassal rewards | Tested | vassal-secrets |
| Workshop unlocks | Untested | |
| Unlocks at a new campaign's start | Suspect | `UnlocksBootstrapBehavior` uses `Hero.MainHero`, the server's own hero. A player of another culture may not get their culture's starting unlocks |
| Crafted items in the editor | Untested | |

## Recruiting and parties

| Feature | Status | Evidence |
|---|---|---|
| Clan troops as volunteers in the clan's town | Tested | recruit |
| Volunteer restore | Audited | A5 |
| Clan troops as militia, caravans, villagers, garrison | Audited | A3: server's rosters win |
| Tournament participants | Audited | A4 |

## Settings, presets, library

| Feature | Status | Evidence |
|---|---|---|
| Host settings reach players | Tested | host-settings |
| Host presets; a player's preset buttons refused | Tested | presets, presets-single |
| Library import with limits and costs | Tested | import |
| Export | Untested | Local only, writes this game's files |
| Purge | Off | |
| Uninstall cleanup | Untested | |

## Saves

| Feature | Status | Evidence |
|---|---|---|
| Server save and reload | Tested | hosted-reload, takeover-reload |
| Migrating a 1.x save | Suspect | `LegacyMigrationCoordinator` reads `Clan.PlayerClan`, so only the server's own clan would migrate |
| Migrating a 1.x Coop-fork save (per faction) | Untested | Contract test freezes the field, but no game run |

## Other mods

| Feature | Status | Evidence |
|---|---|---|
| Improved Garrisons | Suspect | `RecruitmentOffers` uses the game's own player |
| ATC recruitment | Suspect | `ATCRecruitment` uses the game's own player three times |
| Bandit Militias, Old Realms, Shokuho | Untested | |

## Screens (on the player's own game)

| Feature | Status | Evidence |
|---|---|---|
| Map bar troops button and hotkey, escape-menu button | Tested (used) | Every editor suite opens the editor |
| Encyclopedia pages | Untested | Harmless if broken: display only |
| Battle report | Audited | Harmless, local to the battle |
