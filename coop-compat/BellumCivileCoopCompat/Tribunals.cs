using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace BellumCivileCoopCompat
{
    // Player agency, judgment after a civil war (docs/BELLUM-COOP-COVERAGE.md, stage 3): a player who won judges the
    // defeated houses themself.
    //
    // Bellum asks "the player", when they won, to pardon, punish or execute each defeated lord; for a lord who won, its AI
    // rolls the verdicts. On the server a winning player was never "the player", so its AI executed lords and took
    // their fiefs in the player's name. Now, on the server:
    // - Bellum's "did the player win?" means any player (PlayerHouses.Always, and JudgePrefix), so the houses wait for judgment.
    // - Each connected judge gets Bellum's question for one house at a time (Prompts). Unanswered: Bellum's "Decide later",
    //   and it asks again on the next game day. A judge who is not connected is asked when they are back.
    // - Bellum works through one list and stops at the first house whose judge has not answered. Here every judge has
    //   their own place in it, so one player never holds up another's, and lords' own verdicts go first.
    // - Bellum also waits until "the player" has read a war's outcome notice. Nobody reads one on the server, so none
    //   may hold up the judgments there.
    public static class Tribunals
    {
        private const string Behavior = "BellumCivile.Behaviors.CivilWarResolutionBehavior";
        private const string Outcomes = "BellumCivile.Behaviors.ConflictOutcomeBehavior";

        private static readonly Prompts.Site Verdict = new Prompts.Site("", "", null, Prompts.Fallback.No, "judgment on a defeated house");

        private static MethodInfo _process;
        private static FieldInfo _order, _active, _victors, _realms;
        private static PropertyInfo _outcomes;
        private static bool _running;

        /// <summary>The house each judge is deciding on (its place in Bellum's list), and since when.</summary>
        private static readonly Dictionary<Hero, KeyValuePair<string, DateTime>> Open = new Dictionary<Hero, KeyValuePair<string, DateTime>>();

        public static void Install(Harmony harmony)
        {
            var type = AccessTools.TypeByName(Behavior);
            _process = type == null ? null : AccessTools.Method(type, "ProcessPendingTribunals", Type.EmptyTypes);
            _order = type == null ? null : AccessTools.Field(type, "_pendingTribunalOrder");
            _active = type == null ? null : AccessTools.Field(type, "_activeTribunalItemKey");
            _victors = type == null ? null : AccessTools.Field(type, "_tribunalVictorClanIds");
            _realms = type == null ? null : AccessTools.Field(type, "_tribunalRewardKingdomIds");
            var judge = type == null ? null : AccessTools.Method(type, "CanPlayerJudgeTribunal", new[] { typeof(Kingdom), typeof(Clan) });
            var show = type == null ? null : AccessTools.Method(type, "ShowTribunalInquiry", new[] { typeof(string), typeof(Clan) });
            var selected = type == null ? null : AccessTools.Method(type, "OnTribunalVerdictSelected");
            var deferred = type == null ? null : AccessTools.Method(type, "OnTribunalVerdictDeferred");
            if (new object[] { _process, _order, _active, _victors, _realms, judge, show, selected, deferred }.Any(m => m == null))
            {
                SubModule.Log("Tribunals: not found in this Bellum version: the judgment list (CivilWarResolutionBehavior.ProcessPendingTribunals, CanPlayerJudgeTribunal, ShowTribunalInquiry).");
                _process = null;
                return;
            }
            var outcomes = AccessTools.TypeByName(Outcomes);
            _outcomes = outcomes == null ? null : AccessTools.Property(outcomes, "Current");

            harmony.Patch(judge, prefix: new HarmonyMethod(typeof(Tribunals), nameof(JudgePrefix)));
            harmony.Patch(show, prefix: new HarmonyMethod(typeof(Tribunals), nameof(ShowPrefix)));
            harmony.Patch(_process, prefix: new HarmonyMethod(typeof(Tribunals), nameof(ProcessPrefix)) { priority = Priority.First });
            harmony.Patch(selected, prefix: new HarmonyMethod(typeof(Tribunals), nameof(AnswerPrefix)));
            harmony.Patch(deferred, prefix: new HarmonyMethod(typeof(Tribunals), nameof(AnswerPrefix)));
            SubModule.Log("Tribunals: on the server, a player who wins a civil war judges the defeated houses.");
        }

        private static bool CanJudge(Kingdom realm, Clan victor) =>
            realm != null && !realm.IsEliminated && victor != null && victor.Kingdom == realm && Coop.IsPlayerHero(victor.Leader);

        private static bool JudgePrefix(Kingdom __0, Clan __1, ref bool __result)
        {
            if (!Coop.OnServer)
                return true;
            __result = CanJudge(__0, __1);
            return false;
        }

        // Bellum has reached a player's item: shown only while the server acts as that player.
        private static bool ShowPrefix(object __instance, string __0) =>
            !Coop.OnServer || (AsPlayer.Current != null && ReferenceEquals(JudgeOf(__instance, __0), AsPlayer.Current));

        /// <summary>The player who judges this item of Bellum's list ("group|clan"), or null when Bellum decides it.</summary>
        private static Hero JudgeOf(object behavior, string item)
        {
            var bar = item?.IndexOf('|') ?? -1;
            if (bar <= 0) return null;
            var group = item.Substring(0, bar);
            var victorId = ((IDictionary)_victors.GetValue(behavior))?[group] as string;
            var realmId = ((IDictionary)_realms.GetValue(behavior))?[group] as string;
            var victor = string.IsNullOrEmpty(victorId) ? null : Clan.All.FirstOrDefault(c => c?.StringId == victorId);
            var realm = string.IsNullOrEmpty(realmId) ? null : Kingdom.All.FirstOrDefault(k => k?.StringId == realmId);
            return CanJudge(realm, victor) ? victor.Leader : null;
        }

        private static bool ProcessPrefix(object __instance)
        {
            if (!Coop.OnServer || _running)
                return true;
            if (AsPlayer.Current != null)
            {
                // Bellum goes on to the next house right after a verdict, still as the player who gave it.
                Prompts.Later(() => _process.Invoke(__instance, null));
                return false;
            }
            _running = true;
            try { Run(__instance); }
            catch (Exception ex) { SubModule.Log("Tribunals: Bellum could not go through the judgments: " + ex.GetBaseException().Message); }
            finally { _running = false; }
            return false;
        }

        private static void Run(object behavior)
        {
            var order = _order.GetValue(behavior) as List<string>;
            if (order == null || order.Count == 0)
                return;
            ClearNotices();
            _active.SetValue(behavior, string.Empty);

            // Lords' verdicts first, by Bellum as always. It stops at the first player's item, which ShowPrefix leaves alone.
            var players = order.Where(i => JudgeOf(behavior, i) != null).ToList();
            order.RemoveAll(players.Contains);
            order.AddRange(players);
            _process.Invoke(behavior, null);

            foreach (var judge in order.Select(i => JudgeOf(behavior, i)).Where(h => h != null).Distinct().ToList())
            {
                if (!Prompts.CanAsk(judge)) continue;
                if (Open.TryGetValue(judge, out var open) && order.Contains(open.Key) && (DateTime.UtcNow - open.Value).TotalSeconds < 2 * Prompts.AnswerSeconds + 60)
                    continue;
                var item = order.FirstOrDefault(i => ReferenceEquals(JudgeOf(behavior, i), judge));
                if (item == null) continue;
                order.Remove(item);
                order.Insert(0, item);
                Prompts.InFrame(judge, Verdict, () => _process.Invoke(behavior, null));
                if (_active.GetValue(behavior) is string asked && asked.Length > 0)
                    Open[judge] = new KeyValuePair<string, DateTime>(asked, DateTime.UtcNow);
                _active.SetValue(behavior, string.Empty);
            }
        }

        // The judge's answer: Bellum reads which house it is about from its one "being decided" mark.
        private static void AnswerPrefix(object __instance)
        {
            var judge = AsPlayer.Current;
            if (!Coop.OnServer || judge == null || !Open.TryGetValue(judge, out var open))
                return;
            Open.Remove(judge);
            _active.SetValue(__instance, open.Key);
        }

        internal static void ClearNotices()
        {
            var current = _outcomes?.GetValue(null, null);
            var pending = current == null ? null : AccessTools.Field(current.GetType(), "_pending")?.GetValue(current);
            if (pending is ICollection waiting && waiting.Count > 0)
                AccessTools.Method(pending.GetType(), "Clear")?.Invoke(pending, null);
        }
    }
}
