using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.Library;

namespace BellumCivileCoopCompat
{
    // Terms to end one's own civil war or claim feud, and the feuds players were drafted into (audit row 27).
    //
    // In Bellum the kingdom screen's peace button opens a choice of terms when the war is an internal one: white peace, to
    // concede, or to demand submission. PeaceInCoop let the game's own peace vote run there instead, which says nothing of
    // terms. Now Bellum's choice opens on the player's PC; what they pick goes to the server (RemoteCalls: Propose), which
    // puts it to their council. The council's vote doesn't name the terms on the players' PCs, so the server tells the
    // realm what is voted on, and what came of it.
    //
    // Feuds: until 1.13.2 Bellum's AI could put a player's house on a side of a claim feud unasked. A save keeps that. It
    // can't be told from a side the player chose, so nothing is undone: they are told, and can withdraw.
    internal static class Terms
    {
        private const string Feuds = "BellumCivile.Behaviors.ClaimFeudBehavior";

        private static MethodInfo _termsFor, _resultFor, _isSupporter;
        private static FieldInfo _decisions, _feuds;
        private static int _proposed;
        private static WeakReference<Campaign> _seen = new WeakReference<Campaign>(null);
        /// <summary>The feuds this campaign was loaded with, and whom they were already told to.</summary>
        private static readonly Dictionary<object, HashSet<Clan>> Loaded = new Dictionary<object, HashSet<Clan>>();

        public static string Summary() => _proposed > 0 ? "; terms put to players' councils " + _proposed : "";

        public static void Install(Harmony harmony)
        {
            var missing = new List<string>();
            var type = AccessTools.TypeByName(InternalPeace.Behavior);
            MethodInfo Find(string name, int count)
            {
                var method = type == null ? null : AccessTools.GetDeclaredMethods(type).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count);
                if (method == null) missing.Add("InternalPeaceSettlementBehavior." + name);
                return method;
            }
            _termsFor = Find("TermsFor", 1);
            _resultFor = Find("ResultFor", 1);
            _decisions = type == null ? null : AccessTools.Field(type, "_offerDecisions");
            if (_decisions == null) missing.Add("InternalPeaceSettlementBehavior._offerDecisions");
            if (Find("Propose", 4) is MethodInfo propose && _termsFor != null && _decisions != null)
                harmony.Patch(propose, prefix: new HarmonyMethod(typeof(Terms), nameof(ProposePrefix)), postfix: new HarmonyMethod(typeof(Terms), nameof(ProposePostfix)));
            if (Find("CompleteVote", 2) is MethodInfo complete && _resultFor != null)
                harmony.Patch(complete, prefix: new HarmonyMethod(typeof(Terms), nameof(CompletePrefix)), postfix: new HarmonyMethod(typeof(Terms), nameof(CompletePostfix)));

            // Bellum turns a peace vote in a foreign war into a parley with "the player", and counts a rebellion inside a
            // realm that itself broke away as one. While the server acts for a player that removed the vote they had just
            // put to their council, for a parley nobody is shown.
            var redirect = AccessTools.DeclaredMethod(AccessTools.TypeByName("BellumCivile.Patches.PeaceParleyDecisionRedirector"), "TryQueueAndRetire");
            if (redirect == null) missing.Add("PeaceParleyDecisionRedirector.TryQueueAndRetire");
            else harmony.Patch(redirect, prefix: new HarmonyMethod(typeof(Terms), nameof(KeepVotePrefix)));

            var feuds = AccessTools.TypeByName(Feuds);
            _feuds = feuds == null ? null : AccessTools.Field(feuds, "_feuds");
            _isSupporter = feuds == null ? null : AccessTools.DeclaredMethod(feuds, "IsPlayerFeudSupporter");
            if (_feuds == null || _isSupporter == null) missing.Add("ClaimFeudBehavior.IsPlayerFeudSupporter");
            SubModule.Log("Terms: players can offer or demand terms in their own civil war or feud.");
            if (missing.Count > 0) SubModule.Log("Terms: not found in this Bellum version: " + string.Join(", ", missing));
        }

        // ---- the council's vote on terms ----

        private static List<object> Offers(object behavior) => ((IDictionary)_decisions.GetValue(behavior)).Values.Cast<object>().Where(o => o != null).ToList();

        private static void ProposePrefix(object __instance, out List<object> __state) => __state = Coop.OnServer ? Offers(__instance) : null;

        private static void ProposePostfix(object __instance, Kingdom __0, Kingdom __1, List<object> __state)
        {
            if (__state == null || !(Offers(__instance).FirstOrDefault(o => !__state.Contains(o)) is MakePeaceKingdomDecision decision)) return;
            _proposed++;
            News.Send(News.In(__0), "Your council votes on terms with " + __1.Name + ": " + _termsFor.Invoke(__instance, new object[] { decision }), Colors.Yellow);
        }

        private static bool KeepVotePrefix(ref bool __result)
        {
            if (!Coop.OnServer || AsPlayer.Current == null) return true;
            __result = false;
            return false;
        }

        private static void CompletePrefix(object __instance, MakePeaceKingdomDecision __0, out bool __state) =>
            __state = Coop.OnServer && __0 != null && _resultFor.Invoke(__instance, new object[] { __0 }) == null;

        private static void CompletePostfix(object __instance, MakePeaceKingdomDecision __0, bool __state)
        {
            if (__state && _resultFor.Invoke(__instance, new object[] { __0 }) is object result) News.Send(News.In(__0.Kingdom), result.ToString(), Colors.Yellow);
        }

        // ---- feuds from before players were asked ----

        /// <summary>Server, every few seconds.</summary>
        public static void Tick()
        {
            if (_feuds == null || _isSupporter == null || Campaign.Current == null) return;
            var behavior = RemoteCalls.Behaviour(Feuds);
            if (behavior == null) return;
            if (!_seen.TryGetTarget(out var known) || !ReferenceEquals(known, Campaign.Current))
            {
                _seen = new WeakReference<Campaign>(Campaign.Current);
                Loaded.Clear();
                foreach (var feud in ((IEnumerable)_feuds.GetValue(behavior)).Cast<object>().Where(f => f != null)) Loaded[feud] = new HashSet<Clan>();
            }
            if (Loaded.Count == 0) return;
            var current = ((IEnumerable)_feuds.GetValue(behavior)).Cast<object>().ToList();
            foreach (var hero in News.Everyone().Where(h => h.Clan?.Leader == h).ToList())
                foreach (var feud in Loaded.Where(f => current.Contains(f.Key) && f.Value.Add(hero.Clan)).Select(f => f.Key).ToList())
                {
                    var stands = false;
                    AsPlayer.Run(hero, () => stands = _isSupporter.Invoke(behavior, new[] { feud }) is true);
                    if (!stands) continue;
                    string House(string side) => Clan.All.FirstOrDefault(c => c?.StringId == News.Get(feud, side) as string)?.Name?.ToString() ?? "another house";
                    var claimant = (News.Get(feud, "ClaimantSupporterIds") as string ?? "").Split(',').Contains(hero.Clan.StringId);
                    News.Send(new[] { hero }, "Your house is pledged to " + House(claimant ? "ClaimantClanId" : "HolderClanId") + " in its feud with " + House(claimant ? "HolderClanId" : "ClaimantClanId")
                        + ". You can withdraw from it in the kingdom screen's Factions window.", Colors.Yellow);
                    SubModule.Log("Terms: " + hero.StringId + " was told of the feud their house is pledged to.");
                }
        }
    }
}
