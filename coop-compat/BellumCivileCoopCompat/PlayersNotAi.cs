using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace BellumCivileCoopCompat
{
    // Server: Bellum's AI leaves real players' clans, heroes and realms alone.
    //
    // Bellum tells "the player" apart with Clan.PlayerClan and Hero.MainHero. On a dedicated server those are a
    // placeholder nobody plays, so every real player's clan and realm took Bellum's AI path: an ultimatum accepted for a
    // player ruler (the crown handed over), a treason charge that executed a player's clan leader, a player's family
    // married off, split into cadet houses or put under a regent, a player's realm dragged into pacts and court wars,
    // a player's gold spent on espionage. None of it was ever put to the player.
    //
    // Each entry below is one of Bellum's AI decisions, the argument that names who it is about, and the answer given
    // when that is a player's: the AI decision does not happen. Entries are chosen so the early answer leaves nothing
    // half-done. Single player and players' PCs are untouched. Bellum's own player-facing versions of these come back,
    // carried out by the server, with player agency (docs/BELLUM-COOP-COVERAGE.md, stage 3).
    internal static class PlayersNotAi
    {
        /// <summary>What a guarded method answers for a player's clan, hero or realm.</summary>
        public enum Answer { Skip, False, True }

        /// <summary>Whose it is: a clan with a player in it, a player hero, or a realm a player rules (or is in).</summary>
        public enum Whose { Any, Ruled }

        public sealed class Target
        {
            public Target(string type, string method, string who, Answer answer, string harm, Whose whose = Whose.Any, int parameters = -1, bool asked = false)
            {
                Type = type; Method = method; Who = who; Answer = answer; Harm = harm; Whose = whose; Parameters = parameters; Asked = asked;
            }

            /// <summary>Player agency puts this decision to the player when they are connected: then it is not kept from them.</summary>
            public bool Asked { get; }
            /// <summary>When this holds for whoever it is about, the decision is Bellum carrying out something else, not its AI choosing for them.</summary>
            public Func<object, bool> Unless { get; set; }

            public string Type { get; }
            public string Method { get; }
            /// <summary>"name" (a parameter), "name.Prop.Prop" (a member path from it), or "this.Prop" for the instance.</summary>
            public string Who { get; }
            public Answer Answer { get; }
            public string Harm { get; }
            public Whose Whose { get; }
            /// <summary>Only overloads with this many parameters (-1: every overload with the parameter).</summary>
            public int Parameters { get; }
        }

        private const string B = "BellumCivile.Behaviors.";

        private const string F = "BellumCivile.";
        private const string Marriage = B + "BellumMarriageStrategyHelper";

        /// <summary>Bellum's AI decisions about a clan, hero or realm. Each is checked at install.</summary>
        public static readonly List<Target> Targets = new List<Target>
        {
            // Crown given away: a court faction's ultimatum to a player's realm, which Bellum's AI accepts or refuses for them.
            new Target(F + "FactionObject", "CanTriggerUltimatum", "this.ParentKingdom", Answer.False, "an ultimatum to a player's realm", Whose.Ruled, asked: true),
            new Target(B + "IdeologyBehavior", "TriggerGrandCoalition", "kingdom", Answer.False, "a grand coalition against a player's realm", Whose.Ruled),

            // Clan rallied into a court faction, rebellion, civil-war side, treason solidarity or a succession challenge.
            new Target(F + "CourtMembershipEligibility", "CanBelong", "clan", Answer.False, "a player's clan put in a court faction") { Unless = _ => _tellsReview && !_reviewing },
            new Target(B + "IdeologyBehavior", "OnDailyTickClan_Rebellion", "clan", Answer.Skip, "a player's clan joining or forming a rebellion"),
            new Target(F + "CivilWarSolidarityHelper", "IsEligibleCandidate", "candidate", Answer.False, "a player's clan rallied to a rebellion"),
            new Target(F + "CivilWarSolidarityHelper", "IsEligibleProjectionCandidate", "candidate", Answer.False, "a player's clan counted in a rebellion's strength"),
            new Target(B + "IdeologyBehavior", "IsEligibleTreasonSolidaritySupporter", "supporter", Answer.False, "a player's clan rallied to an accused house"),
            new Target(B + "IdeologyBehavior", "IsValidGrandCoalitionMember", "clan", Answer.False, "a player's clan put in a grand coalition"),
            new Target(B + "SuccessionChallengeBehavior", "NobleParticipant", "clan", Answer.False, "a player's clan pledged in a succession challenge") { Unless = InPlayersChallenge },

            // Leader executed, fiefs confiscated: treason and expulsion outcomes against a player's clan.
            new Target(B + "IdeologyBehavior", "ShouldExpelledLordRebel", "targetClan", Answer.False, "an expelled player's clan made to rebel"),
            new Target(B + "IdeologyBehavior", "CanScheduleTreasonDecree", "target", Answer.False, "a treason decree against a player's clan"),
            new Target(B + "IdeologyBehavior", "ExecuteTreasonPurge", "targetClan", Answer.Skip, "a treason purge of a player's clan (execution, confiscation)"),
            new Target(B + "IdeologyBehavior", "TryExpelledLordRebellion", "targetClan", Answer.False, "an expelled player's clan made to rebel"),

            // Family married off.
            new Target(Marriage, "IsStrategicMarriageClanAllowed", "clan", Answer.False, "a player's family in a strategic marriage"),
            new Target(Marriage, "MarriageProspectEligible", "hero.Clan", Answer.False, "a player's relative married off"),
            new Target(Marriage, "CourtMarriageParticipant", "hero.Clan", Answer.False, "a player's relative in a court marriage"),
            new Target(B + "StrategicMarriageBehavior", "OnDailyTickClan", "clan", Answer.Skip, "a player's clan seeking marriages by AI"),

            // Clan split, ruled by a regent, crown taken by Bellum law or contested.
            new Target(B + "RegencyBehavior", "CanUseRegency", "clan", Answer.False, "a regent over a player's clan"),
            new Target(B + "PartitionSuccessionBehavior", "CanPartitionClan", "clan", Answer.False, "a player's clan partitioned"),
            new Target(B + "CrownAccessionBehavior", "Capture", "victim.Clan", Answer.Skip, "a player ruler's crown passed by Bellum law"),
            new Target(F + "HereditaryRealmSuccession", "CanConsiderClan", "clan", Answer.False, "a player's clan drawn into a crown line") { Unless = who => _lawful || Elections.Crowning(who) },
            new Target(F + "SuccessionChallengeSchedule", "IsDue", "realmId", Answer.False, "a succession challenge against a player ruler", Whose.Ruled),
            new Target(B + "SuccessionChallengeBehavior", "Available", "hero.Clan", Answer.False, "a player's relative made a challenger") { Unless = InPlayersChallenge },
            // Bellum hands a realm back to whoever holds its title, and refuses to where the player rules it.
            new Target(B + "FactionManagerBehavior", "TryCorrectRulerFromTitleMantle", "kingdom", Answer.False, "a player ruler's crown handed to the title's holder", Whose.Ruled),
            new Target(B + "ElectiveContestBehavior", "Capture", "ballot.Realm", Answer.Skip, "a disputed election decided for players"),

            // Hostages, pacts, war calls.
            new Target(B + "HostagePactBehavior", "ExecutionAllowed", "record.ReceivingHouse", Answer.False, "a hostage a player holds executed"),
            new Target(B + "DefensivePactAiBehavior", "Evaluate", "member", Answer.Skip, "a player's realm put in a defensive pact", Whose.Ruled),
            new Target(B + "DefensivePactBehavior", "CanDefensiveMemberDeclare", "member", Answer.False, "a player's realm called to a pact war", Whose.Ruled),
            new Target(B + "VoluntaryPactAiBehavior", "Evaluate", "source", Answer.Skip, "a pact (and hostage) offered from a player's realm", Whose.Ruled),
            new Target(B + "VoluntaryPactProposalBehavior", "CanPropose", "target", Answer.False, "a pact proposed to a player's realm", Whose.Ruled),

            // A village given away, or a captain hired with a player's gold, to keep a companion in a post.
            new Target(B + "LordshipBehavior", "EnsureAppointmentGrant", "hero.Clan", Answer.False, "a player's village granted out"),
            new Target(B + "LordshipBehavior", "EnsureNpcCommandSupport", "hero.Clan", Answer.False, "a captain hired with a player's gold"),

            // Gold spent on espionage.
            new Target(B + "ProxyWarBehavior", "IsValidAiSubterfugeKingdom", "kingdom", Answer.False, "espionage paid from a player ruler's purse", Whose.Ruled),

            // Claims, feuds, revocations and titles on a player's behalf or against them.
            new Target(B + "FeudalPoliticalOptionsBehavior", "TryRunPoliticalOptionsForClan", "clan", Answer.False, "title and claim moves made for a player's clan"),
            new Target(B + "ClaimFeudBehavior", "TryRunAutonomousLandedAmbitionEvaluationForClan", "clan", Answer.False, "claims pressed for a player's clan"),
            // A player's clan may be in a claim feud since 1.5.0: Feuds puts the ruling, judgment, calls and title demands to
            // the player, so a feud over a player's fief is no longer decided for them.
            new Target(F + "FeudalTitlePlayerActionService", "TryExecuteRevocation", "title.DeFactoHolderClanId", Answer.False, "a player's title revoked by AI"),

            // Clan members split off into a mercenary band.
            new Target(B + "DynamicMercenaryBandBehavior", "EvaluateClan", "clan", Answer.Skip, "a player's family split into a mercenary band"),

            // Court business of a player's realm goes on, run as its ruler (CourtRulers); this is a call from elsewhere.
            new Target(B + "CourtAgendaBehavior", "AcceptProtection", "p.Protector", Answer.Skip, "a player's realm made to protect (and declare war)", Whose.Ruled),

            // A landless player's clan moved into a refuge realm.
            new Target(B + "ExiledClanRecoveryBehavior", "IsRecoverableExileCandidate", "clan", Answer.False, "a player's clan moved into a refuge realm"),
        };

        // Bellum asks "can this house belong to a court faction?" both when its AI sorts houses into factions and when a
        // player's own faction needs a leader or a member: only the first is kept from players.
        [ThreadStatic] private static bool _reviewing;
        private static bool _tellsReview;   // Bellum 1.5.1 has no such review of its own: there the answer stays no

        private static void ReviewPrefix() => _reviewing = true;

        private static Exception ReviewFinalizer(Exception __exception)
        {
            _reviewing = false;
            return __exception;
        }

        // A challenge for the crown that a player raised themself: their house, and the sovereign's, take part in it. Without
        // this Bellum found its own challenger unavailable, and dropped the challenge the next hour.
        private static bool InPlayersChallenge(object who)
        {
            var type = AccessTools.TypeByName(B + "SuccessionChallengeBehavior");
            var challenges = AccessTools.Property(type, "Instance")?.GetValue(null, null) ?? AccessTools.Field(type, "Instance")?.GetValue(null)
                ?? AccessTools.Method(typeof(Campaign), nameof(Campaign.GetCampaignBehavior)).MakeGenericMethod(type).Invoke(Campaign.Current, null);
            if (!(who is Clan clan) || !(AccessTools.Field(type, "_records")?.GetValue(challenges) is System.Collections.IEnumerable records)) return false;
            foreach (var record in records)
            {
                object Read(string name) => AccessTools.Property(record.GetType(), name)?.GetValue(record, null) ?? AccessTools.Field(record.GetType(), name)?.GetValue(record);
                if (!(Read("IsOpen") is true) || !(Read("Challenger") is Hero challenger) || !Coop.IsPlayerHero(challenger)) continue;
                if (challenger.Clan == clan || (Read("Realm") as Kingdom)?.RulingClan == clan) return true;
            }
            return false;
        }

        // Who may challenge a ruler for the crown: a lawful heir, and a player can be one by blood. The crown never passes to a
        // player by itself (CanConsiderClan above), but the line Bellum checks a challenger against must know them, when they
        // raise the challenge and every hour it stands.
        [ThreadStatic] private static bool _lawful;
        private static MethodInfo _realmLine;

        private static void LinePostfix(Kingdom __0, ref IReadOnlyList<Hero> __result)
        {
            if (!Coop.OnServer || _lawful || __0?.RulingClan == null || __result == null || __result.Count == 0 && __0.RulingClan.Leader == null) return;
            var known = __result;
            if (!__0.Clans.Any(c => c != __0.RulingClan && c.Leader is Hero head && Coop.IsPlayerHero(head) && !known.Contains(head))) return;
            _lawful = true;
            try { __result = (List<Hero>)_realmLine.Invoke(null, _realmLine.GetParameters().Select((p, i) => i == 0 ? __0 : p.DefaultValue).ToArray()); }
            finally { _lawful = false; }
        }

        // A player's request against a realm whose ruler, another player, is away: Bellum would answer for them.
        private static bool AbsentRuler(MethodBase method, object instance, object[] args, Target target)
        {
            if (!target.Asked) return false;
            var ruler = (Resolve(method, instance, args, target.Who) as Kingdom)?.RulingClan?.Leader;
            return ruler != null && !ReferenceEquals(ruler, AsPlayer.Current) && Coop.IsPlayerHero(ruler) && !Prompts.CanAsk(ruler);
        }

        private static readonly Dictionary<MethodBase, Target> ByMethod = new Dictionary<MethodBase, Target>();
        private static readonly Dictionary<string, int> Kept = new Dictionary<string, int>();

        /// <summary>How often each harm was kept from a player, by "Type.Method", for tests.</summary>
        public static IReadOnlyDictionary<string, int> KeptFromPlayers
        {
            get { lock (Kept) return new Dictionary<string, int>(Kept); }
        }

        public static string Summary()
        {
            lock (Kept)
                return Kept.Count == 0 ? "" : "; Bellum's AI kept from players " + Kept.Values.Sum();
        }

        public static void Install(Harmony harmony)
        {
            var missing = new List<string>();
            var count = 0;
            _realmLine = AccessTools.GetDeclaredMethods(AccessTools.TypeByName(F + "HereditaryRealmSuccession") ?? typeof(object)).FirstOrDefault(m => m.Name == "GetLine" && m.ReturnType == typeof(List<Hero>));
            var line = AccessTools.DeclaredMethod(AccessTools.TypeByName(B + "HereditaryLoyaltyBehavior") ?? typeof(object), "GetLine");
            if (_realmLine == null || line?.ReturnType != typeof(IReadOnlyList<Hero>)) missing.Add("HereditaryLoyaltyBehavior.GetLine");
            else harmony.Patch(line, postfix: new HarmonyMethod(typeof(PlayersNotAi), nameof(LinePostfix)));
            foreach (var target in Targets)
            {
                var type = AccessTools.TypeByName(target.Type);
                var methods = type == null ? new List<MethodInfo>()
                    : type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                        .Where(m => m.Name == target.Method && !m.IsAbstract && Fits(m, target))
                        .ToList();
                if (methods.Count == 0)
                {
                    missing.Add(Short(target));
                    continue;
                }
                foreach (var method in methods)
                {
                    try
                    {
                        ByMethod[method] = target;
                        harmony.Patch(method, prefix: new HarmonyMethod(typeof(PlayersNotAi), PrefixFor(method)) { priority = Priority.First });
                        count++;
                    }
                    catch (Exception ex) { missing.Add(Short(target) + " (" + ex.GetBaseException().Message + ")"); }
                }
            }
            var review = AccessTools.TypeByName(B + "IdeologyBehavior") is Type ideology ? AccessTools.GetDeclaredMethods(ideology).FirstOrDefault(m => m.Name == "ReviewCourtMembership") : null;
            _tellsReview = review != null;
            if (review != null) harmony.Patch(review, prefix: new HarmonyMethod(typeof(PlayersNotAi), nameof(ReviewPrefix)), finalizer: new HarmonyMethod(typeof(PlayersNotAi), nameof(ReviewFinalizer)));
            SubModule.Log("Players not AI: on the server Bellum's AI leaves players' clans and realms alone (" + count + " decisions).");
            if (missing.Count > 0)
                SubModule.Log("Players not AI: not found in this Bellum version: " + string.Join(", ", missing));
        }

        // The answer must fit the method: Skip only for void, False and True only for bool; the named argument must exist.
        private static bool Fits(MethodInfo method, Target target)
        {
            if (target.Parameters >= 0 && method.GetParameters().Length != target.Parameters)
                return false;
            if (target.Answer == Answer.Skip ? method.ReturnType != typeof(void) : method.ReturnType != typeof(bool))
                return false;
            var root = target.Who.Split('.')[0];
            return root == "this" ? !method.IsStatic : method.GetParameters().Any(p => p.Name == root);
        }

        private static string PrefixFor(MethodInfo method) => method.ReturnType == typeof(void) ? nameof(SkipPrefix) : nameof(BoolPrefix);

        private static string Short(Target target) => target.Type.Substring(target.Type.LastIndexOf('.') + 1) + "." + target.Method;

        private static bool SkipPrefix(MethodBase __originalMethod, object __instance, object[] __args) =>
            !IsPlayers(__originalMethod, __instance, __args);

        private static bool BoolPrefix(MethodBase __originalMethod, object __instance, object[] __args, ref bool __result)
        {
            if (!IsPlayers(__originalMethod, __instance, __args, out var target))
                return true;
            __result = target.Answer == Answer.True;
            return false;
        }

        private static bool IsPlayers(MethodBase method, object instance, object[] args) => IsPlayers(method, instance, args, out _);

        private static bool IsPlayers(MethodBase method, object instance, object[] args, out Target target)
        {
            target = null;
            if (!Coop.OnServer || !ByMethod.TryGetValue(method, out target))
                return false;
            if (AsPlayer.Current != null && !AbsentRuler(method, instance, args, target))
                return false;   // the server is acting for a player who chose this (player agency): Bellum treats them as the player
            object who;
            try { who = Resolve(method, instance, args, target.Who); }
            catch { return false; }
            if (!IsPlayers(who, target.Whose))
                return false;
            if (target.Asked && who is Kingdom realm && Prompts.CanAsk(realm.RulingClan?.Leader))
                return false;   // the connected player is asked instead (Prompts)
            if (target.Unless != null && target.Unless(who))
                return false;
            var key = Short(target);
            bool first;
            lock (Kept)
            {
                first = !Kept.ContainsKey(key);
                Kept[key] = first ? 1 : Kept[key] + 1;
            }
            if (first)
                SubModule.Log("Kept Bellum's AI from a player: " + target.Harm + " (" + key + ", " + Describe(who) + "; said once).");
            return true;
        }

        private static object Resolve(MethodBase method, object instance, object[] args, string path)
        {
            var parts = path.Split('.');
            object value;
            if (parts[0] == "this")
                value = instance;
            else
            {
                var index = Array.FindIndex(method.GetParameters(), p => p.Name == parts[0]);
                value = index >= 0 && index < args.Length ? args[index] : null;
            }
            for (var i = 1; i < parts.Length && value != null; i++)
            {
                var type = value.GetType();
                var property = AccessTools.Property(type, parts[i]);
                value = property != null ? property.GetValue(value, null) : AccessTools.Field(type, parts[i])?.GetValue(value);
            }
            return value;
        }

        /// <summary>A player's hero, a clan with a player in it, or a realm a player rules (Ruled) or is in (Any).</summary>
        public static bool IsPlayers(object who, Whose whose)
        {
            switch (who)
            {
                case Hero hero:
                    return Coop.IsPlayerHero(hero);
                case Clan clan:
                    return Coop.IsPlayerClan(clan);
                case Kingdom kingdom:
                    return whose == Whose.Ruled ? Coop.IsPlayerClan(kingdom.RulingClan) : kingdom.Clans.Any(Coop.IsPlayerClan);
                case string id when !string.IsNullOrEmpty(id):
                    var c = Clan.All.FirstOrDefault(x => x?.StringId == id);
                    if (c != null) return Coop.IsPlayerClan(c);
                    var k = Kingdom.All.FirstOrDefault(x => x?.StringId == id);
                    if (k != null) return IsPlayers(k, whose);
                    var h = Hero.FindFirst(x => x.StringId == id);
                    return h != null && Coop.IsPlayerHero(h);
                default:
                    return false;
            }
        }

        private static string Describe(object who) => who is TaleWorlds.ObjectSystem.MBObjectBase o ? o.StringId : who?.ToString() ?? "none";
    }
}
