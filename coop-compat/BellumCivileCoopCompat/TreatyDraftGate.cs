using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace BellumCivileCoopCompat
{
    // Server: Bellum's pre-check of an automatic treaty leaves a player's realm to its player, as in single player.
    //
    // Before Bellum puts a treaty forward (ForeignTreatyBehavior.CanSubmitAutomaticDraft), it asks whether each realm's
    // council would accept it, except the player's own realm, which only needs a draft within the war score's budget:
    // the player decides in the parley. On a dedicated server "the player's realm" is the placeholder's, so a realm a
    // player rules was judged as a lord's: its "council" was the player's own hero, assessed by Bellum's AI. A treaty
    // that hero would refuse (a losing war it would rather fight on, a tribute that would burden the house) never reached
    // the player, and TreatyVote never put it to their vote.
    //
    // Bellum 1.5.9 moved the test into CouncilProspect(realm, ...), which reads Clan.PlayerClan once: the realm is ready when
    // the player rules it, and may go forward when the player's own vote could still carry it.
    //
    // Here, in that one check, a realm a connected player rules counts as the player's. The draft then goes forward, and
    // TreatyVote puts it to the realm as a kingdom vote: the player decides, as in single player.
    //
    // Bellum also drops a white peace unless both realms are tired of the war, except when the player rules one of them
    // (TryValidateCouncilControlledWhitePeace): that player decides. 1.5.9 drafts one more often, as a player ruler counts
    // as willing to hear any draft. On the server a realm a connected player rules counts as the player's there too.
    internal static class TreatyDraftGate
    {
        public const string WhitePeace = "TryValidateCouncilControlledWhitePeace";

        public const string Check = "CanSubmitAutomaticDraft";

        private static readonly MethodInfo PlayerClanGetter = AccessTools.PropertyGetter(typeof(Clan), nameof(Clan.PlayerClan));
        private static readonly MethodInfo RulingClanGetter = AccessTools.PropertyGetter(typeof(Kingdom), nameof(Kingdom.RulingClan));
        public const string Prospect = "CouncilProspect";

        private static int _replaced, _asked;

        public static int Asked => _asked;

        public static void Install(Harmony harmony)
        {
            var treaty = AccessTools.TypeByName(BellumPeaceTargets.Treaty);
            // The check's own body and the local function the compiler made for its per-realm test.
            var methods = treaty == null ? new List<MethodInfo>()
                : new[] { treaty }.Concat(treaty.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
                    .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    .Where(m => m.Name.Contains(Check) && !m.ContainsGenericParameters && m.GetMethodBody() != null)
                    .ToList();
            var total = 0;
            foreach (var method in methods)
            {
                _replaced = 0;
                harmony.Patch(method, transpiler: new HarmonyMethod(typeof(TreatyDraftGate), nameof(Transpiler)));
                total += _replaced;
            }
            foreach (var method in treaty == null ? new List<MethodInfo>() : AccessTools.GetDeclaredMethods(treaty)
                         .Where(m => m.Name == Prospect && m.GetParameters().FirstOrDefault()?.ParameterType == typeof(Kingdom)).ToList())
            {
                _replaced = 0;
                harmony.Patch(method, transpiler: new HarmonyMethod(typeof(TreatyDraftGate), nameof(ProspectTranspiler)));
                total += _replaced;
            }
            var white = treaty == null ? null : AccessTools.DeclaredMethod(treaty, WhitePeace);
            if (white == null || white.GetParameters().ElementAtOrDefault(1)?.Name != "proposal" || white.GetParameters().ElementAtOrDefault(2)?.Name != "report")
                SubModule.Log("Treaty draft gate: Bellum's white peace check not found; one offered to a realm a player rules may never reach that player.");
            else
                harmony.Patch(white, postfix: new HarmonyMethod(typeof(TreatyDraftGate), nameof(WhitePeacePostfix)));
            if (total == 0)
                SubModule.Log("Treaty draft gate: Bellum's pre-check of a treaty has changed shape (" + methods.Count + " methods, no player test found); a treaty a player's hero would refuse may never reach their vote.");
            else
                SubModule.Log("Treaty draft gate: on the server, a treaty for a realm a connected player rules goes forward to that player (" + total + " checks).");
        }

        // realm.RulingClan != Clan.PlayerClan  ->  realm.RulingClan != PlayerClanFor(realm.RulingClan)
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            CodeInstruction previous = null;
            foreach (var code in instructions)
            {
                if (code.operand is MethodInfo called && called == PlayerClanGetter
                    && previous?.operand is MethodInfo before && before == RulingClanGetter)
                {
                    _replaced++;
                    var dup = new CodeInstruction(OpCodes.Dup);
                    dup.labels.AddRange(code.labels);
                    dup.blocks.AddRange(code.blocks);
                    yield return dup;
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(TreatyDraftGate), nameof(PlayerClanFor)));
                    previous = null;
                    continue;
                }
                previous = code;
                yield return code;
            }
        }

        // Clan.PlayerClan  ->  PlayerIn(realm)
        private static IEnumerable<CodeInstruction> ProspectTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            foreach (var code in instructions)
            {
                if (!(code.operand is MethodInfo called && called == PlayerClanGetter)) { yield return code; continue; }
                _replaced++;
                var realm = new CodeInstruction(__originalMethod.IsStatic ? OpCodes.Ldarg_0 : OpCodes.Ldarg_1);
                realm.labels.AddRange(code.labels);
                realm.blocks.AddRange(code.blocks);
                yield return realm;
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(TreatyDraftGate), nameof(PlayerIn)));
            }
        }

        private static void WhitePeacePostfix(object proposal, ref string report, ref bool __result)
        {
            if (__result || !PlayerRules(proposal)) return;
            __result = true;
            report = string.Empty;
        }

        /// <summary>Server: whether a connected player rules one of the two realms of a treaty.</summary>
        public static bool PlayerRules(object proposal)
        {
            if (!Coop.OnServer || proposal == null) return false;
            var ids = new[] { "WinnerKingdomId", "LoserKingdomId" }.Select(n => AccessTools.Property(proposal.GetType(), n)?.GetValue(proposal, null) as string).ToList();
            return Kingdom.All.Any(k => k != null && !k.IsEliminated && ids.Contains(k.StringId) && Coop.IsConnectedPlayer(k.RulingClan?.Leader));
        }

        /// <summary>The connected player whose word counts in that realm: its ruler, else the one with the most influence there.</summary>
        private static Clan PlayerIn(Kingdom realm)
        {
            if (!Coop.OnServer || realm == null) return Clan.PlayerClan;
            var ruling = PlayerClanFor(realm.RulingClan);
            if (ruling != null && ReferenceEquals(ruling, realm.RulingClan)) return ruling;
            return realm.Clans.Where(c => Coop.IsConnectedPlayer(c.Leader) && !c.IsUnderMercenaryService).OrderByDescending(c => c.Influence).FirstOrDefault() ?? Clan.PlayerClan;
        }

        /// <summary>The ruling clan itself when a connected player leads it (on the server), else the game's player clan.</summary>
        private static Clan PlayerClanFor(Clan ruling)
        {
            if (Coop.OnServer && ruling != null && Coop.IsConnectedPlayer(ruling.Leader))
            {
                _asked++;
                return ruling;
            }
            return Clan.PlayerClan;
        }
    }
}
