using System;
using System.Linq;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace BellumCivileCoopCompat
{
    // A player's PC: heroes made during the campaign are found.
    //
    // Hero.FindFirst looks through the game's characters. A hero the server makes in mid-campaign (a child come of age, a new
    // lord, a companion) reaches a player's PC as a living hero of their house, but not in that list, so Bellum's own lookups
    // and this module's found nobody: such a lord went missing from what the server sent. Where the game finds no one, the
    // campaign's own lists of heroes are asked.
    public static class NewHeroes
    {
        private static int _found;

        public static string Summary() => _found > 0 ? "; heroes found that the game's own search missed " + _found : "";

        public static void Install(Harmony harmony)
        {
            var find = AccessTools.Method(typeof(Hero), nameof(Hero.FindFirst));
            if (find == null)
            {
                SubModule.Log("New heroes: Hero.FindFirst not found.");
                return;
            }
            harmony.Patch(find, postfix: new HarmonyMethod(typeof(NewHeroes), nameof(FindPostfix)));
        }

        private static void FindPostfix(object[] __args, ref Hero __result)
        {
            if (__result != null || Campaign.Current == null || !Coop.OnPlayerPc || !(__args[0] is Func<Hero, bool> match)) return;
            __result = Hero.AllAliveHeroes?.FirstOrDefault(h => h != null && match(h)) ?? Hero.DeadOrDisabledHeroes?.FirstOrDefault(h => h != null && match(h));
            if (__result != null) _found++;
        }
    }
}
