using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace BellumCivileCoopCompat
{
    // Server: a player decides when their own feud or conspiracy comes to a head (Bellum 1.5.9 and later).
    //
    // Since 1.5.9 Bellum asks "the player" first: petition the ruler over a feud at full pressure or set it aside, issue a
    // conspiracy's ultimatum (which may start a civil war) or abandon it. On the server the player was never "the player",
    // so their petition was filed and their ultimatum issued for them. PlayerHouses makes those tests mean any player's
    // house; here the question goes to that player. Bellum keeps the matter pending and asks again each day, so a player
    // who is away, or doesn't answer, is asked again later and nothing is done meanwhile.
    public static class Escalations
    {
        private const string Inquiry = "BellumCivile.Behaviors.PlayerEscalationInquiry";

        /// <summary>Each question: its method, and whose it is (the argument's leader).</summary>
        private static readonly (string Type, string Method, Func<object[], Clan> Whose, string What)[] Questions =
        {
            ("BellumCivile.Behaviors.FactionManagerBehavior", "TryShowPlayerUltimatumChoice",
                a => AccessTools.Property(a[0].GetType(), "Leader")?.GetValue(a[0], null) as Clan, "their conspiracy's ultimatum"),
            ("BellumCivile.Behaviors.ClaimFeudBehavior", "TryShowPlayerFeudEscalation", a => a.OfType<Clan>().FirstOrDefault(), "their feud at full pressure"),
        };

        private static readonly Dictionary<MethodBase, (Func<object[], Clan> Whose, Prompts.Site Site)> ByMethod = new Dictionary<MethodBase, (Func<object[], Clan>, Prompts.Site)>();

        public static void Install(Harmony harmony)
        {
            var inquiry = AccessTools.TypeByName(Inquiry);
            if (inquiry == null)
            {
                SubModule.Log("Escalations: this Bellum doesn't ask before a feud or conspiracy comes to a head.");
                return;
            }
            var missing = new List<string>();
            var can = AccessTools.DeclaredMethod(inquiry, "CanShow", Type.EmptyTypes);
            if (can == null || can.ReturnType != typeof(bool)) missing.Add("PlayerEscalationInquiry.CanShow");
            else harmony.Patch(can, postfix: new HarmonyMethod(typeof(Escalations), nameof(CanShowPostfix)));
            foreach (var (typeName, name, whose, what) in Questions)
            {
                var type = AccessTools.TypeByName(typeName);
                var method = type == null ? null : AccessTools.DeclaredMethod(type, name);
                if (method == null || method.ReturnType != typeof(void)) { missing.Add(name); continue; }
                ByMethod[method] = (whose, new Prompts.Site("", "", null, Prompts.Fallback.Nothing, what));
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(Escalations), nameof(AskPrefix)));
            }
            SubModule.Log("Escalations: on the server, a player decides when their feud or conspiracy comes to a head (" + ByMethod.Count + " questions).");
            if (missing.Count > 0)
                SubModule.Log("Escalations: not found in this Bellum version: " + string.Join(", ", missing));
        }

        // Bellum asks only with the map open and nothing else asked, which is never so on the server.
        private static void CanShowPostfix(ref bool __result)
        {
            if (!__result && Coop.OnServer && AsPlayer.Current != null)
                __result = true;
        }

        private static bool AskPrefix(MethodBase __originalMethod, object __instance, object[] __args)
        {
            if (!Coop.OnServer || !ByMethod.TryGetValue(__originalMethod, out var question))
                return true;
            var hero = question.Whose(__args)?.Leader;
            if (hero == null || !Coop.IsPlayerHero(hero) || ReferenceEquals(AsPlayer.Current, hero))
                return true;
            if (Prompts.CanAsk(hero))
                Prompts.InFrame(hero, question.Site, () => __originalMethod.Invoke(__instance, __args));
            return false;
        }
    }
}
