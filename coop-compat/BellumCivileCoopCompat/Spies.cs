using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace BellumCivileCoopCompat
{
    // A covert mission in co-op (docs/BELLUM-COOP-COVERAGE.md, stage 4d): a player ruler sends a member of their house on a
    // mission of subterfuge against a foreign realm, chosen in conversation from Bellum's lists (ProxyWarBehavior).
    //
    // The conversation and the two lists (the target realm, then the action) run on the player's PC. Bellum's choice
    // (OnActionSelected) pays for the mission, sends the agent away and records the mission for its daily tick, which
    // ten days later carries it out, may expose it, and brings the agent back to "the player": none of which a PC may do,
    // and on the server that tick paid and returned agents to Coop's placeholder.
    //  - Player's PC: the agent, the target and the action go to the server.
    //  - Server: after checking what Bellum's lists allow, Bellum's own choice runs as the player. Bellum's daily tick
    //    resolves each player's due missions as that player (the agent's house leader), one player at a time: the
    //    outcome, the refund, the agent's return to that player's party, and Bellum's notices to them.
    public static class Spies
    {
        private const string BehaviourType = "BellumCivile.Behaviors.ProxyWarBehavior";
        [ThreadStatic] private static bool _inside, _quiet;
        private static int _sent, _started, _resolved;

        public static string Summary() =>
            (_started > 0 ? "; covert missions started for players " + _started : _sent > 0 ? "; covert missions sent " + _sent : "")
            + (_resolved > 0 ? "; covert missions resolved for players " + _resolved : "");

        public static void Install(Harmony harmony)
        {
            var type = AccessTools.TypeByName(BehaviourType);
            var missing = B.Missing().ToList();
            if (type == null || missing.Count > 0)
            {
                SubModule.Log("Spies: Bellum's covert missions not found (" + string.Join(", ", missing) + "); they stay off for players.");
                return;
            }
            harmony.Patch(B.Selected, prefix: new HarmonyMethod(typeof(Spies), nameof(SelectedPrefix)));
            harmony.Patch(AccessTools.Method(type, "OnDailyTick"), prefix: new HarmonyMethod(typeof(Spies), nameof(DailyPrefix)));
            harmony.Patch(B.Prune, prefix: new HarmonyMethod(typeof(Spies), nameof(QuietPrefix)));
            harmony.Patch(B.AiEspionage, prefix: new HarmonyMethod(typeof(Spies), nameof(QuietPrefix)));
            Agency.Handle("spy", OnMission);
            SubModule.Log("Spies: a player ruler's covert mission is started and resolved on the server as that player.");
        }

        // ---- player's PC ----

        private static bool SelectedPrefix(object __instance, List<InquiryElement> elements)
        {
            if (!Coop.OnPlayerPc)
                return true;
            var action = elements?.FirstOrDefault()?.Identifier is int i ? i : -1;
            var agent = B.Agent.GetValue(__instance) as Hero;
            var target = B.Target.GetValue(__instance) as Kingdom;
            if (action != -1 && agent != null && target != null && Agency.ToServer("spy", agent.StringId, target.StringId, action.ToString()))
            {
                _sent++;
                SubModule.Log("Spies: " + agent.StringId + "'s mission " + action + " against " + target.StringId + " sent to the server.");
            }
            return false;
        }

        // ---- server ----

        private static void OnMission(Hero sender, string[] args)
        {
            if (args.Length < 3 || sender == null)
                return;
            var behaviour = RemoteCalls.Behaviour(BehaviourType);
            var agent = Hero.FindFirst(h => h.StringId == args[0]);
            var target = Kingdom.All.FirstOrDefault(k => k.StringId == args[1]);
            var outcome = "not carried out";
            if (behaviour == null || agent == null || target == null || !int.TryParse(args[2], out var action))
                outcome = behaviour == null ? "Bellum's covert missions are not running on the server" : "no such agent, realm or action";
            else
                Prompts.RunAsking(sender, "Bellum's covert mission", () => outcome = Start(behaviour, sender, agent, target, action));
            if (outcome.StartsWith("done")) _started++;
            else Agency.ToPlayer(sender, "notice", "The covert mission could not be started: " + outcome + ".");
            SubModule.Log("Spies: " + sender.StringId + "'s mission " + args[2] + " for " + args[0] + " against " + args[1] + ": " + outcome + ".");
        }

        // As the player: what Bellum's conversation and lists allow, then Bellum's own choice.
        private static string Start(object behaviour, Hero ruler, Hero agent, Kingdom target, int action)
        {
            var mine = ruler.Clan?.Kingdom;
            if (mine == null || mine.RulingClan != ruler.Clan)
                return "the player rules no realm";
            if (agent.Clan != ruler.Clan || agent == ruler)
                return agent.StringId + " is not of the player's house";
            if (B.Missions(behaviour).Contains(agent.StringId))
                return agent.StringId + " is already on a mission";
            if (target == mine || target.IsEliminated || target.IsMinorFaction || B.Allied.Invoke(null, new object[] { mine, target }) is true)
                return target.StringId + " cannot be a target";
            var rebellion = B.RebellionOf(target);
            var cost = B.Cost.Invoke(behaviour, new object[] { action }) is int c ? c : int.MaxValue;
            bool allowed;
            if (rebellion != null)
                allowed = action >= 5 && action <= 9 && Get(rebellion, "ParentKingdom") is Kingdom parent && target.IsAtWarWith(parent);
            else
                allowed = action >= 0 && action <= 4 && (action != 2 || B.Valid.Invoke(behaviour, new object[] { action, target, null }) is true);
            if (!allowed)
                return "action " + action + " is not offered against " + target.StringId;
            if (ruler.Gold < cost)
                return "the player has " + ruler.Gold + " of the " + cost + " denars";
            B.Agent.SetValue(behaviour, agent);
            B.Target.SetValue(behaviour, target);
            B.Selected.Invoke(behaviour, new object[] { new List<InquiryElement> { new InquiryElement(action, "", null) } });
            return B.Missions(behaviour).Contains(agent.StringId) ? "done, " + agent.StringId + " away until " + B.ReturnDate(behaviour, agent.StringId) : "Bellum did not start it";
        }

        // Bellum's daily tick: each player's due missions are resolved as that player, then the rest of the tick runs once.
        private static bool DailyPrefix(object __instance, MethodBase __originalMethod)
        {
            if (!Coop.OnServer || _inside)
                return true;
            var dates = B.Dates.GetValue(__instance) as IDictionary;
            var targets = B.Targets.GetValue(__instance) as IDictionary;
            var actions = B.Actions.GetValue(__instance) as IDictionary;
            if (dates == null || targets == null || actions == null || dates.Count == 0)
                return true;
            var all = dates.Keys.Cast<string>().ToList();
            var due = all.Where(id => dates[id] is CampaignTime t && t.IsPast).ToList();
            var byOwner = due.Select(id => (id, owner: Hero.FindFirst(h => h.StringId == id)?.Clan?.Leader ?? (Hero.DeadOrDisabledHeroes.FirstOrDefault(h => h.StringId == id)?.Clan?.Leader)))
                .Where(m => m.owner != null && Coop.IsPlayerHero(m.owner)).GroupBy(m => m.owner).ToList();
            if (byOwner.Count == 0)
                return true;
            var saved = all.ToDictionary(id => id, id => (dates[id], targets[id], actions[id]));
            foreach (var group in byOwner)
            {
                var mine = group.Select(m => m.id).ToList();
                Fill(dates, targets, actions, saved, mine);
                _inside = true;
                _quiet = true;
                try { AsPlayer.Run(group.Key, () => __originalMethod.Invoke(__instance, null)); }
                catch (Exception ex) { SubModule.Log("Spies: resolving " + group.Key.StringId + "'s missions threw: " + ex.GetBaseException().Message); }
                finally { _inside = false; _quiet = false; }
                var done = mine.Where(id => !dates.Contains(id)).ToList();
                _resolved += done.Count;
                foreach (var id in done) saved.Remove(id);
                SubModule.Log("Spies: " + group.Key.StringId + "'s missions resolved: " + string.Join(", ", done) + ".");
            }
            // The rest (missions not yet due, or a player's that could not be resolved) go back, for Bellum's own tick.
            Fill(dates, targets, actions, saved, saved.Keys.ToList());
            return true;
        }

        private static void Fill(IDictionary dates, IDictionary targets, IDictionary actions, Dictionary<string, (object, object, object)> saved, List<string> ids)
        {
            dates.Clear(); targets.Clear(); actions.Clear();
            foreach (var id in ids)
            {
                var (d, t, a) = saved[id];
                dates[id] = d; targets[id] = t; actions[id] = a;
            }
        }

        // While one player's missions are resolved, Bellum's housekeeping and AI espionage wait for the tick's own run.
        private static bool QuietPrefix() => !_quiet;

        private static object Get(object o, string name) => o == null ? null : AccessTools.Field(o.GetType(), name)?.GetValue(o) ?? AccessTools.Property(o.GetType(), name)?.GetValue(o, null);

        // Bellum's members, looked up once.
        private static class B
        {
            private static readonly Type Behaviour = AccessTools.TypeByName(BehaviourType);
            public static readonly FieldInfo Agent = F("_activeCompanion"), Target = F("_selectedTarget"), Dates = F("_playerMissionReturnDates"),
                Targets = F("_playerMissionTargets"), Actions = F("_playerMissionActions");
            public static readonly MethodInfo Selected = M("OnActionSelected"), Prune = M("PruneSavedState"), AiEspionage = M("RunDueAiEspionageEvaluations"),
                Cost = M("GetCostForAction"), Valid = M("IsActionValid"), Allied = M("IsAlliedSafe");

            public static IEnumerable<string> Missing() => new (string, object)[]
            {
                ("_activeCompanion", Agent), ("_selectedTarget", Target), ("_playerMissionReturnDates", Dates), ("_playerMissionTargets", Targets),
                ("_playerMissionActions", Actions), ("OnActionSelected", Selected), ("PruneSavedState", Prune), ("RunDueAiEspionageEvaluations", AiEspionage),
                ("GetCostForAction", Cost), ("IsActionValid", Valid), ("IsAlliedSafe", Allied), ("OnDailyTick", M("OnDailyTick")),
            }.Where(m => m.Item2 == null).Select(m => m.Item1);

            public static ICollection<string> Missions(object behaviour) => (Dates.GetValue(behaviour) as IDictionary)?.Keys.Cast<string>().ToList() ?? new List<string>();

            public static string ReturnDate(object behaviour, string id) =>
                (Dates.GetValue(behaviour) as IDictionary)?[id] is CampaignTime t ? "day " + t.ToDays.ToString("0.0") : "?";

            public static object RebellionOf(Kingdom kingdom)
            {
                var manager = RemoteCalls.Behaviour("BellumCivile.Behaviors.FactionManagerBehavior");
                return manager == null ? null : AccessTools.Method(manager.GetType(), "GetFactionByRebelKingdom")?.Invoke(manager, new object[] { kingdom });
            }

            private static FieldInfo F(string name) => Behaviour == null ? null : AccessTools.Field(Behaviour, name);

            private static MethodInfo M(string name) => Behaviour == null ? null : AccessTools.Method(Behaviour, name);
        }
    }
}
