using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace BellumCivileCoopCompat
{
    // News told in the middle of a loop over many houses or realms, each time only for "the player's" (see News for the
    // rest). There the hearer changes with every turn of the loop, so the module notices what happened and says it itself.
    internal static class NewsGaps
    {
        private const string B = "BellumCivile.Behaviors.";
        private static readonly List<string> Missing = new List<string>();
        [ThreadStatic] private static Clan _served;
        private static FieldInfo _factions, _outcomes;

        public static void Install(Harmony harmony)
        {
            var realms = AccessTools.TypeByName(B + "FactionManagerBehavior");
            var pacts = AccessTools.TypeByName(B + "VoluntaryPactProposalBehavior");
            _factions = realms == null ? null : AccessTools.Field(realms, "_activeFactions");
            _outcomes = pacts == null ? null : AccessTools.Field(pacts, "_outcomes");
            if (_factions == null) Missing.Add("FactionManagerBehavior._activeFactions");
            if (_outcomes == null) Missing.Add("VoluntaryPactProposalBehavior._outcomes");
            Patch(harmony, realms, "DisbandPacifiedConspiracies", 0, nameof(DisbandPrefix), nameof(DisbandPostfix));
            Patch(harmony, pacts, "ReportOutcomes", 0, nameof(PactPrefix), null);
            Patch(harmony, realms, "ServiceFor", 3, nameof(ServicePrefix), null);
            Patch(harmony, AccessTools.TypeByName(B + "FuryService") ?? AccessTools.TypeByName("BellumCivile.FuryService"), "Review", 6, null, nameof(ReviewPostfix));
            Patch(harmony, AccessTools.TypeByName(B + "FiefDeliberationBehavior"), "ShowRightOfConquestAnnouncement", 1, null, nameof(ConquestPostfix));
            Patch(harmony, AccessTools.TypeByName(B + "PolicyDeliberationBehavior"), "QueuePlayerProposedVote", 4, null, nameof(PolicyPostfix));
            if (Missing.Count > 0) SubModule.Log("News: not found in this Bellum version: " + string.Join(", ", Missing));
        }

        private static void Patch(Harmony harmony, Type type, string name, int count, string prefix, string postfix)
        {
            var method = type == null ? null : AccessTools.GetDeclaredMethods(type).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count);
            if (method == null) { Missing.Add((type?.Name ?? "?") + "." + name); return; }
            harmony.Patch(method, prefix == null ? null : new HarmonyMethod(typeof(NewsGaps), prefix), postfix == null ? null : new HarmonyMethod(typeof(NewsGaps), postfix));
        }

        // Told on the main thread; a daily tick may run on another.
        private static void Tell(IEnumerable<Hero> to, string text, Color color)
        {
            var heroes = to.Distinct().ToList();
            if (heroes.Count == 0) return;
            if (News.OnMain) News.Send(heroes, text, color);
            else Prompts.Later(() => News.Send(heroes, text, color));
        }

        // ---- court factions that disband once a civil war is over ----

        private static List<object> Factions(object behavior) => ((IEnumerable)_factions.GetValue(behavior)).Cast<object>().Where(f => f != null).ToList();

        private static void DisbandPrefix(object __instance, out List<KeyValuePair<object, List<Hero>>> __state)
        {
            __state = null;
            if (!Coop.OnServer || _factions == null || !News.Everyone().Any()) return;
            __state = Factions(__instance).Select(f => new KeyValuePair<object, List<Hero>>(f, News.Everyone().Where(h => h.Clan != null
                && (News.Get(f, "Leader") == h.Clan || News.Get(f, "Members") is IEnumerable<Clan> members && members.Contains(h.Clan))).ToList())).Where(f => f.Value.Count > 0).ToList();
        }

        private static void DisbandPostfix(object __instance, List<KeyValuePair<object, List<Hero>>> __state)
        {
            if (__state == null || __state.Count == 0) return;
            var left = Factions(__instance);
            foreach (var gone in __state.Where(f => !left.Contains(f.Key)))
                Tell(gone.Value, "There is peace in " + (News.Get(gone.Key, "ParentKingdom") as Kingdom)?.Name + ", and your court faction has disbanded. For a while no house may rise against the Crown.", Colors.Yellow);
        }

        // ---- pacts between realms, agreed or refused ----

        private static void PactPrefix(object __instance)
        {
            if (!Coop.OnServer || !(_outcomes?.GetValue(__instance) is IEnumerable queue)) return;
            foreach (var pact in queue.Cast<object>().Take(4))
            {
                if (pact == null || News.Get(pact, "OutcomeReported") is true || !(News.Get(pact, "SourceBallotFiled") is true)) continue;
                var source = News.Get(pact, "Source") as Kingdom;
                var target = News.Get(pact, "Target") as Kingdom;
                if (source == null || target == null) continue;
                var pair = source.Name + " and " + target.Name;
                var why = Convert.ToInt32(News.Get(pact, "CloseReason"));
                Tell(News.In(source, target), News.Get(pact, "Phase")?.ToString() == "Completed" ? pair + " have made a pact of peace for " + News.Get(pact, "DurationDays") + " days, with hostages on both sides."
                    : why == 1 ? "The council of " + source.Name + " voted down its pact with " + target.Name + "."
                    : why == 2 ? "The council of " + target.Name + " voted down the pact with " + source.Name + "."
                    : why == 3 ? "The ruler of " + target.Name + " refused the pact with " + source.Name + "."
                    : "The pact between " + pair + " came to nothing.", Colors.Yellow);
            }
        }

        // ---- a house that stays away from its ruler's civil war ----

        private static void ServicePrefix(Clan __0) => _served = __0;

        private static void ReviewPostfix(object __instance, bool __5)
        {
            var house = _served;
            _served = null;
            if (!__5 || !Coop.OnServer || house == null) return;
            var ruler = house.Kingdom?.RulingClan?.Leader;
            Tell(News.Of(house), (ruler?.Name?.ToString() ?? "Your ruler") + " has noticed that your house stays away from the war against the rebels.", Colors.Red);
        }

        // ---- what one player does that their whole realm should hear ----

        private static IEnumerable<Hero> Others(Kingdom realm) => News.In(realm).Where(h => h != AsPlayer.Current);

        private static void ConquestPostfix(Settlement __0)
        {
            var player = Coop.OnServer ? AsPlayer.Current : null;
            if (player?.Clan?.Kingdom == null || __0 == null) return;
            Tell(Others(player.Clan.Kingdom), player.Name + " of " + player.Clan.Name + " took " + __0.Name + " and keeps it by right of conquest.", Colors.Yellow);
        }

        private static void PolicyPostfix(Kingdom __0, PolicyObject __1, bool __2, bool __result)
        {
            var player = Coop.OnServer ? AsPlayer.Current : null;
            if (!__result || player == null || __0 == null || __1 == null) return;
            Tell(Others(__0), player.Name + " has moved to " + (__2 ? "repeal " : "enact ") + __1.Name + ". The court will vote on it.", Colors.Yellow);
        }
    }
}
