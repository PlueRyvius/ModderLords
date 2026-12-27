using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;

namespace BellumCivileCoopCompat
{
    // A realm that ended on the server stayed on players' PCs. Coop sends Kingdom._isEliminated from the methods that set
    // it, but the change made while DestroyKingdomAction runs did not arrive (the setter, DeactivateKingdom, is one line,
    // which the runtime can fold into its caller). Bellum ends realms often: a civil war's, a union's, a landless one's.
    // The server sends every connected player the ids of its ended realms when one ends, and with each day's state.
    internal static class EndedRealms
    {
        private static readonly FieldInfo Eliminated = AccessTools.Field(typeof(Kingdom), "_isEliminated");

        public static void Install(Harmony harmony)
        {
            var destroy = AccessTools.Method(typeof(DestroyKingdomAction), "ApplyInternal");
            if (Eliminated == null || destroy == null)
            {
                SubModule.Log("Ended realms: the game's DestroyKingdomAction has changed shape; players may see realms that are gone.");
                return;
            }
            harmony.Patch(destroy, postfix: new HarmonyMethod(typeof(EndedRealms), nameof(Destroyed)));
            Agency.Listen("ended", OnEnded);
            SubModule.Log("Ended realms: the server tells players' PCs which realms are gone.");
        }

        private static void Destroyed(Kingdom __0)
        {
            if (!Coop.OnServer || Agency.Channel == null || __0 == null || !__0.IsEliminated || Campaign.Current == null) return;
            foreach (var hero in Hero.AllAliveHeroes.Where(Coop.IsConnectedPlayer).ToList())
                SendTo(hero);
        }

        public static void SendTo(Hero hero)
        {
            if (Eliminated == null) return;
            Agency.ToPlayer(hero, "ended", Kingdom.All.Where(k => k != null && k.IsEliminated && !string.IsNullOrEmpty(k.StringId)).Select(k => k.StringId).ToArray());
        }

        // The list is every ended realm the server has, so one it brought back (not listed) stands again here too.
        private static void OnEnded(string[] ids)
        {
            if (!Coop.OnPlayerPc || Campaign.Current == null) return;
            var ended = new HashSet<string>(ids);
            foreach (var kingdom in Kingdom.All.ToList())
            {
                if (kingdom == null || string.IsNullOrEmpty(kingdom.StringId) || kingdom.IsEliminated == ended.Contains(kingdom.StringId)) continue;
                Eliminated.SetValue(kingdom, !kingdom.IsEliminated);
                SubModule.Log("Ended realms: " + kingdom.StringId + (kingdom.IsEliminated ? " is gone" : " stands again") + ", as on the server.");
            }
        }
    }
}
