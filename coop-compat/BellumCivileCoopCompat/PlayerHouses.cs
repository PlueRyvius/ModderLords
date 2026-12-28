using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace BellumCivileCoopCompat
{
    // Both sides: every player's clan is one of Bellum's noble houses, as the player's is in single player.
    //
    // The game marks the player's clan as a minor faction (SandBox spclans.xml) and never changes that. Bellum therefore
    // leaves minor factions out "except the player's clan" (clan.IsMinorFaction && clan != Clan.PlayerClan), and its
    // AI-only filters leave out "the player's clan" (clan != Clan.PlayerClan && !clan.IsMinorFaction). On a dedicated
    // server Clan.PlayerClan is a placeholder nobody plays, so every real player's clan was a minor faction to Bellum:
    // never a candidate or a voter when a fief was awarded, not even as the realm's ruler.
    //
    // Which methods hold such a test changes with every Bellum version, so they are found by reading Bellum's code when the
    // module installs, instead of being listed here: every method where a comparison with Clan.PlayerClan stands within a
    // few instructions of an IsMinorFaction read. Only those comparisons become "is this any player's clan?"; the other
    // "the player at this game" tests in the same methods (who sees a message, a menu) stay as Bellum wrote them.
    // Bellum's AI still makes no decision for a player's clan: PlayersNotAi guards those.
    public static class PlayerHouses
    {
        /// <summary>
        /// How near (instructions, either side) the IsMinorFaction read must be. The filters are within 10; unrelated player
        /// tests in the same methods were 16 or more away when Bellum 1.3.1 was read.
        /// </summary>
        public const int NearWindow = 10;

        /// <summary>
        /// Methods the fief votes and noble-house tests stand on. One missing, or without its player test, is reported (and
        /// fails the bellum.compat test step): the scan alone would silently find less in a Bellum that changed shape.
        /// </summary>
        public static readonly string[] Required =
        {
            "BellumCivile.FiefNominationHelper::IsValidCandidate",
            "BellumCivile.FiefNominationHelper::IsValidVoter",
            "BellumCivile.NobleClanEligibilityHelper::IsNonPlayerMinorClan",
            "BellumCivile.Behaviors.FiefDeliberationBehavior::GetNobleClanIdsFromSide",
            "BellumCivile.Behaviors.FiefDeliberationBehavior::IsValidProposer",
            "BellumCivile.Behaviors.ClaimFeudBehavior::IsValidFeudClan",
        };

        /// <summary>
        /// Methods with no IsMinorFaction read whose every player test must still mean "any player": Bellum decides there
        /// whether to leave something to the player, so on the server its AI decided it for them. All are required.
        /// </summary>
        public static readonly HashSet<string> Always = new HashSet<string>
        {
            // Who takes a side in a claim feud by itself. A player's house is asked instead (Feuds); since IsValidFeudClan
            // knows players, it was also counted in, and drafted, without an answer or after refusing.
            "BellumCivile.Behaviors.ClaimFeudBehavior::BuildFeudSide",
            "BellumCivile.Behaviors.ClaimFeudBehavior::ResolveFeudCallsToArms",
            // Whose vote for a sovereign is their own, and kept (Elections).
            "BellumCivile.Behaviors.ElectiveSuccessionBehavior::Refresh",
            // Whose answer an offered peace in a civil war or feud waits for (PeaceOffers).
            "BellumCivile.Behaviors.WarScoreBehavior::IsPlayerConflictLeader",
            "BellumCivile.Behaviors.WarScoreBehavior::QueuePlayerInternalWhitePeace",
            "BellumCivile.Behaviors.InternalPeaceSettlementBehavior::QueueSettlementWithReason",
            "BellumCivile.Behaviors.InternalPeaceSettlementBehavior::CanAcceptTerms",
            "BellumCivile.Behaviors.InternalPeaceSettlementBehavior::CompleteVote",
            // Whose judgment the defeated await (Tribunals).
            "BellumCivile.Behaviors.CivilWarResolutionBehavior::ResolveLiegeVictoryInternal",
            "BellumCivile.Behaviors.CivilWarResolutionBehavior::ResolveRebelVictory",
            "BellumCivile.Behaviors.CivilWarResolutionBehavior::ApplyDecisiveCollapsedCivilWarDemand",
            // Who is asked to lead a court faction rather than made its leader (Prompts).
            "BellumCivile.Behaviors.IdeologyBehavior::BeginCourtTerm",
            // Whose forging setback waits for their answer (Pollers puts the letter to them).
            "BellumCivile.Behaviors.FeudalClaimFabricationBehavior::OnDailyTick",
            // Whose members are heirs only by marrying one (Weddings).
            "BellumCivile.Behaviors.DynasticHeirBehavior::CalculateBestDynasticHeirForKingdom",
            "BellumCivile.Behaviors.DynasticHeirBehavior::ResolveDynasticSuccessionCandidate",
            // Whose regency Bellum keeps up as a player's, not as a lord's (Regencies).
            "BellumCivile.Behaviors.RegencyBehavior::ValidateRegencies",
            // Whose heir takes over only when their player says so: a lord's does the moment they are grown.
            "BellumCivile.Behaviors.RegencyBehavior::OnHeroComesOfAge",
            // Whose councillors keep the work their ruler set.
            "BellumCivile.Behaviors.PrivyCouncilBehavior::TryReviewAiAssignment",
        };

        /// <summary>
        /// Methods where the player test stands further from the IsMinorFaction read but belongs to it (an early "if this is
        /// the player's clan"): every player test in them is rewritten. Bellum's AI-only tests of that shape stay as they
        /// are, as a player's clan is refused there either way (and PlayersNotAi guards them).
        /// </summary>
        public static readonly HashSet<string> Whole = new HashSet<string>
        {
            // Who may bring a vote: a fief a player took lost its deliberation, its proposer being a "minor faction".
            "BellumCivile.Behaviors.FiefDeliberationBehavior::IsValidProposer",
            "BellumCivile.Behaviors.PolicyDeliberationBehavior::IsValidProposer",
            "BellumCivile.Behaviors.ExpulsionDeliberationBehavior::IsValidProposer",
            // The game's daily "should this clan leave its kingdom?", which it never asks about the player's own clan.
            "BellumCivile.Patches.BlockVanillaClanLeaveKingdomPatch::Prefix",
            // Whose opinions Bellum's court life moves.
            "BellumCivile.Behaviors.DynamicRelationBehavior::IsEligibleHero",
            // Feudal service reviewed by AI: its first test keeps out a player liege, who sets their own vassals' terms.
            // Rewriting only the two tests near IsMinorFaction would let the AI set them.
            "BellumCivile.Behaviors.FeudalServiceBehavior::IsValidAiServiceRelationship",
            // Whom a ruler may give an estate: any player's house, as Estates then limits to landless ones between players.
            "BellumCivile.Behaviors.LordshipBehavior::CanGrantVassalEstate",
        };

        /// <summary>The same as <see cref="Always"/> in later Bellum versions only, so not reported when absent.</summary>
        public static readonly HashSet<string> Later = new HashSet<string>
        {
            // Bellum 1.5.9 moved the "who takes a side by itself" test out of ResolveFeudCallsToArms.
            "BellumCivile.Behaviors.ClaimFeudBehavior::CanAnswerNpcFeudCall",
            // 1.5.9 asks a player before their feud or conspiracy comes to a head (Escalations), and a player ruler before
            // fiefs taken in another realm's civil war are given back or fought over (Restitution).
            "BellumCivile.Behaviors.ClaimFeudBehavior::ProcessFullFeudPressure",
            "BellumCivile.FactionObject::get_AwaitingPlayerEscalation",
            "BellumCivile.Behaviors.CivilWarResolutionBehavior::IsPlayerRestitutionRuler",
        };

        /// <summary>
        /// Bellum's upkeep of a household (Lordships): who holds the villages, commands the parties and governs. A lord's is
        /// run for them, a player's is theirs. Every player test in these is rewritten, also those in their lambdas and local
        /// functions. All are required: with one missing, a player's villages are granted out or their gold spent on hires.
        /// </summary>
        public static readonly HashSet<string> Household = new HashSet<string>
        {
            Lordship + "OnLoaded", Lordship + "CheckAppointment", Lordship + "OnClanDay", Lordship + "Maintain",
            Lordship + "MaintainCommandTransfers", Lordship + "MaintainIndentures", Lordship + "CanHireNpcCommander",
            "BellumCivile.LordshipEligibility::Permitted",
            "BellumCivile.Patches.LordshipAppointmentPatches::BeforeSpawn",
            "BellumCivile.Patches.LordshipAppointmentPatches::BeforeGovernor",
            "BellumCivile.Patches.LordshipAppointmentPatches::BetterCommander",
        };

        private const string Lordship = "BellumCivile.Behaviors.LordshipBehavior::";

        /// <summary>
        /// Tests left as Bellum wrote them. Whether a clan's household follows Bellum's lordship rules: Marriages answers yes
        /// for every player's house on the server, and Household keeps its upkeep in the player's own hands.
        /// </summary>
        public static readonly HashSet<string> Kept = new HashSet<string>
        {
            "BellumCivile.HouseholdMembership::Supports",
        };

        /// <summary>"Type::Method", with a lambda or local function under the method it was written in.</summary>
        private static string Written(MethodBase method)
        {
            var type = method.DeclaringType;
            var name = method.Name;
            var end = name.StartsWith("<", StringComparison.Ordinal) ? name.IndexOf('>') : -1;
            if (end > 1) name = name.Substring(1, end - 1);
            while (type?.DeclaringType != null && type.Name.StartsWith("<", StringComparison.Ordinal)) type = type.DeclaringType;
            return type?.FullName + "::" + name;
        }

        private static bool Asked(string name) => Always.Contains(name) || Later.Contains(name);

        /// <summary>Methods left as Bellum wrote them: its cheat commands, and debug or test code nobody runs in a game.</summary>
        private static bool Skipped(MethodBase method)
        {
            var type = method.DeclaringType?.FullName ?? "";
            return type.StartsWith("BellumCivile.CheatCommands", StringComparison.Ordinal) || method.Name.IndexOf("Debug", StringComparison.Ordinal) >= 0;
        }

        /// <summary>The methods rewritten, "Type::Method", with how many tests in each.</summary>
        public static readonly SortedDictionary<string, int> Rewritten = new SortedDictionary<string, int>(StringComparer.Ordinal);

        private static readonly MethodInfo PlayerClan = AccessTools.PropertyGetter(typeof(Clan), nameof(Clan.PlayerClan));
        private static readonly MethodInfo Minor = AccessTools.PropertyGetter(typeof(Clan), nameof(Clan.IsMinorFaction));
        private static int _count;

        public static void Install(Harmony harmony)
        {
            var bellum = AccessTools.TypeByName(BellumPeaceTargets.Treaty)?.Assembly;
            if (bellum == null)
                return;
            var trouble = new List<string>();
            foreach (var method in Candidates(bellum))
            {
                var name = method.DeclaringType.FullName + "::" + method.Name;
                if (Household.Contains(Written(method))) name = Written(method);
                if (Kept.Contains(name)) continue;
                try
                {
                    _count = 0;
                    harmony.Patch(method, transpiler: new HarmonyMethod(typeof(PlayerHouses), nameof(Transpiler)));
                    if (_count > 0) Rewritten[name] = (Rewritten.TryGetValue(name, out var n) ? n : 0) + _count;
                }
                catch (Exception ex) { trouble.Add(name + " could not be patched (" + ex.GetBaseException().Message + ")"); }
            }
            trouble.AddRange(Required.Concat(Always).Concat(Household).Where(r => !Rewritten.ContainsKey(r)).Select(r => r.Substring(r.LastIndexOf('.') + 1) + " not found"));
            SubModule.Log("Player houses: players' clans are noble houses to Bellum (" + Rewritten.Count + " methods, " + Rewritten.Values.Sum() + " tests).");
            if (trouble.Count > 0)
                SubModule.Log("Player houses: " + string.Join("; ", trouble) + ".");
        }

        /// <summary>
        /// Bellum's methods that read both Clan.PlayerClan and IsMinorFaction. Read from the raw method bodies, so
        /// Harmony only takes apart the few dozen that matter, not all of Bellum.
        /// </summary>
        private static IEnumerable<MethodBase> Candidates(Assembly bellum)
        {
            Type[] types;
            try { types = bellum.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            var calls = new Dictionary<int, MethodInfo>();
            foreach (var type in types)
            {
                if (type.ContainsGenericParameters) continue;
                foreach (var method in type.GetMethods(all))
                {
                    if (method.ContainsGenericParameters || Skipped(method)) continue;
                    byte[] il;
                    try { il = method.GetMethodBody()?.GetILAsByteArray(); }
                    catch { continue; }
                    if (il != null && (Asked(type.FullName + "::" + method.Name) || Household.Contains(Written(method)) || Calls(bellum.ManifestModule, il, calls)))
                        yield return method;
                }
            }
        }

        // A call or callvirt byte followed by a method token. A byte pair that only looks like one does no harm: the
        // transpiler then finds nothing to rewrite.
        private static bool Calls(Module module, byte[] il, Dictionary<int, MethodInfo> known)
        {
            bool player = false, minor = false;
            for (var i = 0; i + 4 < il.Length && !(player && minor); i++)
            {
                if (il[i] != 0x28 && il[i] != 0x6F) continue;
                var token = BitConverter.ToInt32(il, i + 1);
                if (token >> 24 != 0x0A) continue;   // a method of another assembly (the game's)
                if (!known.TryGetValue(token, out var called))
                {
                    try { called = module.ResolveMethod(token) as MethodInfo; }
                    catch { called = null; }
                    known[token] = called;
                }
                if (called == null) continue;
                player |= called == PlayerClan;
                minor |= called == Minor;
            }
            return player && minor;
        }

        // x == Clan.PlayerClan  ->  IsHouse(x), where IsMinorFaction is read close by. Harmony runs this again whenever
        // another part of the module patches the same method, so what to rewrite comes from the method alone.
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var name = __originalMethod.DeclaringType.FullName + "::" + __originalMethod.Name;
            var whole = Whole.Contains(name) || Asked(name) || Household.Contains(Written(__originalMethod));
            var list = instructions.ToList();
            for (var i = 0; i + 1 < list.Count; i++)
            {
                if (!Is(list[i], PlayerClan) || !(whole || Near(list, i))) continue;
                if (Ask(list, i, AccessTools.Method(typeof(PlayerHouses), nameof(IsHouse)))) _count++;
            }
            return list;
        }

        /// <summary>
        /// "x == [the player read at i]" becomes "test(x)", whichever way the comparison was compiled. False (nothing
        /// changed) when what follows is not such a comparison, as in "Clan.PlayerClan != null".
        /// </summary>
        internal static bool Ask(List<CodeInstruction> list, int i, MethodInfo test)
        {
            var compare = list[i + 1];
            var op = compare.opcode;
            var named = (compare.operand as MethodInfo)?.Name;
            var ask = new CodeInstruction(OpCodes.Call, test);
            CodeInstruction then;
            if (op == OpCodes.Ceq || named == "op_Equality") then = new CodeInstruction(OpCodes.Nop);
            else if (named == "op_Inequality") then = new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(PlayerHouses), nameof(Not)));
            else if (op == OpCodes.Beq || op == OpCodes.Beq_S) then = new CodeInstruction(OpCodes.Brtrue, compare.operand);
            else if (op == OpCodes.Bne_Un || op == OpCodes.Bne_Un_S) then = new CodeInstruction(OpCodes.Brfalse, compare.operand);
            else return false;
            ask.labels.AddRange(list[i].labels);
            ask.blocks.AddRange(list[i].blocks);
            then.labels.AddRange(compare.labels);
            then.blocks.AddRange(compare.blocks);
            list[i] = ask;
            list[i + 1] = then;
            return true;
        }

        private static bool Is(CodeInstruction code, MethodInfo method) => code.operand is MethodInfo called && called == method;

        private static bool Near(List<CodeInstruction> list, int at)
        {
            for (var i = Math.Max(0, at - NearWindow); i <= Math.Min(list.Count - 1, at + NearWindow); i++)
                if (Is(list[i], Minor)) return true;
            return false;
        }

        public static bool Not(bool value) => !value;

        /// <summary>
        /// The game's own player clan (as Bellum asks), or in co-op any clan a player leads. These tests sit in loops over
        /// every clan, on Coop's parallel ticks too, so each clan's answer is kept for a few seconds.
        /// </summary>
        public static bool IsHouse(Clan clan)
        {
            if (ReferenceEquals(clan, Clan.PlayerClan)) return true;
            if (clan == null || !Coop.InSession) return false;
            var now = Environment.TickCount;
            if (Known.TryGetValue(clan, out var known) && unchecked(now - known.At) < KeepMs && ReferenceEquals(known.Leader, clan.Leader))
                return known.Player;
            var player = Coop.IsPlayerHero(clan.Leader);
            if (Known.Count > 2000) Known.Clear();   // another campaign's clans
            Known[clan] = (now, clan.Leader, player);
            return player;
        }

        private const int KeepMs = 3000;
        private static readonly ConcurrentDictionary<Clan, (int At, Hero Leader, bool Player)> Known = new ConcurrentDictionary<Clan, (int, Hero, bool)>();
    }
}
