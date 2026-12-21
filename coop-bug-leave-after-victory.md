# Leaving the encounter throws IndexOutOfRangeException if the player stays on the battlefield after winning

**Coop:** v0.1.9 (Workshop), dedicated server, one player. **Bannerlord:** 1.5.7. **Other mods:** none (only a test harness that drives the menus).

## Steps

1. On a player's game, attack a bandit party and win the field battle.
2. Stay on the battlefield for 15 seconds or more after the victory.
3. Leave the battle (Tab / End mission), then pick **Leave** in the encounter menu.

## Expected

The encounter closes and the player is back on the map.

## Actual

Leave throws, every time (4 of 4 runs with a 15 s wait; 2 of 2 with no other mods loaded):

```
IndexOutOfRangeException: Index was outside the bounds of the array.
   at Helpers.MenuHelper.EncounterLeaveConsequence_Patch2()
   at TaleWorlds.CampaignSystem.CampaignBehaviors.EncounterGameMenuBehavior.game_menu_encounter_leave_on_consequence_Patch1(EncounterGameMenuBehavior this, MenuCallbackArgs args)
   at TaleWorlds.CampaignSystem.GameMenus.GameMenuOption.RunConsequence_Patch1(GameMenuOption this, MenuContext menuContext)
   at TaleWorlds.CampaignSystem.GameMenus.GameMenu.RunMenuOptionConsequence(MenuContext menuContext, Int32 menuItemNumber)
```

Retrying Leave a few seconds later throws the same.

## Timeline from the client log

```
20:51:52 [BattleMissionLifecycle] Mission result ready ... result="AttackerVictory"
20:51:54 [PvPEncounterClose] Closing local encounter; partyIds=[PartyBase_Player] ... mapEventId=MapEvent_Created_1
20:51:54 [PvPEncounterClose] Leaving active mission open until the local player exits
20:52:30 [Relay] Announced MissionLeft for battle instance MapEvent_Created_1
         -> encounter menu shows; Leave throws
```

The server concludes the battle and closes the player's encounter about 2 s after the result. A player who leaves the
battle within those 2 s gets a working menu; one who leaves after it gets the encounter menu of an encounter that is
already closed, and Leave throws. In 15 runs where the player left within a second, it never happened.
