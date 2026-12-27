using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.Settlements;

namespace BellumCivileCoopCompat
{
    // Server: a fief taken by a realm with players is deliberated before its vote, as in single player.
    //
    // Bellum gives the player's own realm a deliberation of some days before the vote on a new fief: that is when its lords
    // can be asked, persuaded or bribed in conversation. It opens one only for Clan.PlayerClan's kingdom; every other realm
    // votes at once. On a dedicated server that clan is a placeholder without a kingdom, so a real player's realm voted at
    // once and there was nothing to lobby for.
    //
    // Here the two places that ask for the player's kingdom get the realm in question when a player's clan is in it. Bellum
    // does the rest itself: its daily tick calls the vote of any realm's deliberation when it is due. The players of the
    // realm are told and get the state at once, so the conversation lines are there without waiting for the next day.
    public static class FiefVotes
    {
        private const string Behavior = "BellumCivile.Behaviors.FiefDeliberationBehavior";
        private const string Block = "BellumCivile.Patches.BlockVanillaFiefVotePatch";

        private static readonly MethodInfo PlayerClan = AccessTools.PropertyGetter(typeof(Clan), nameof(Clan.PlayerClan));
        private static readonly MethodInfo KingdomOf = AccessTools.PropertyGetter(typeof(Clan), nameof(Clan.Kingdom));
        // Per method: Harmony runs the transpiler again whenever another part of the module patches the same method.
        private static readonly Dictionary<MethodBase, CodeInstruction[]> Realms = new Dictionary<MethodBase, CodeInstruction[]>();
        private static int _count, _opened;

        public static string Summary() => _opened > 0 ? "; fief deliberations opened for players' realms " + _opened : "";

        public static void Install(Harmony harmony)
        {
            var missing = new List<string>();
            var behavior = AccessTools.TypeByName(Behavior);
            var block = AccessTools.TypeByName(Block);

            var owner = behavior == null ? null : AccessTools.Method(behavior, "OnSettlementOwnerChanged");
            var newOwner = owner?.GetParameters().FirstOrDefault(p => p.Name == "newOwner" && p.ParameterType == typeof(Hero));
            Rewrite(harmony, newOwner == null ? null : owner, "FiefDeliberationBehavior.OnSettlementOwnerChanged", missing,
                new CodeInstruction(OpCodes.Ldarg_S, (byte)((newOwner?.Position ?? 0) + 1)), nameof(RealmOfOwner));

            var prefix = block == null ? null : AccessTools.Method(block, "Prefix");
            var decision = prefix?.GetParameters().FirstOrDefault(p => p.ParameterType == typeof(KingdomDecision));
            Rewrite(harmony, decision == null ? null : prefix, "BlockVanillaFiefVotePatch.Prefix", missing,
                new CodeInstruction(OpCodes.Ldarg_S, (byte)(decision?.Position ?? 0)), nameof(RealmOfDecision));

            var queue = behavior == null ? null : AccessTools.Method(behavior, "QueueFiefVote");
            if (queue == null || queue.GetParameters().All(p => p.Name != "kingdom") || queue.GetParameters().All(p => p.Name != "settlement"))
                missing.Add("FiefDeliberationBehavior.QueueFiefVote");
            else
                harmony.Patch(queue, postfix: new HarmonyMethod(typeof(FiefVotes), nameof(QueuedPostfix)));

            SubModule.Log("Fief votes: on the server, a fief taken by a realm with players is deliberated before its vote.");
            if (missing.Count > 0)
                SubModule.Log("Fief votes: not found in this Bellum version: " + string.Join(", ", missing));
        }

        private static void Rewrite(Harmony harmony, MethodInfo method, string name, List<string> missing, CodeInstruction argument, string helper)
        {
            if (method == null) { missing.Add(name); return; }
            _count = 0;
            Realms[method] = new[] { argument, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FiefVotes), helper)) };
            harmony.Patch(method, transpiler: new HarmonyMethod(typeof(FiefVotes), nameof(Transpiler)));
            if (_count != 1) missing.Add("the player's kingdom in " + name + " (found " + _count + ")");
        }

        // Clan.PlayerClan.Kingdom  ->  the realm in question, when a player's clan is in it
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var realm = Realms[__originalMethod];
            var list = instructions.ToList();
            for (var i = 0; i < list.Count; i++)
            {
                if (i + 1 < list.Count && list[i].operand is MethodInfo clan && clan == PlayerClan
                    && list[i + 1].operand is MethodInfo kingdom && kingdom == KingdomOf && list[i + 1].labels.Count == 0)
                {
                    _count++;
                    var argument = new CodeInstruction(realm[0]);
                    argument.labels.AddRange(list[i].labels);
                    argument.blocks.AddRange(list[i].blocks);
                    yield return argument;
                    yield return new CodeInstruction(realm[1]);
                    i++;
                    continue;
                }
                yield return list[i];
            }
        }

        private static Kingdom RealmOfOwner(Hero newOwner) => PlayerRealm(newOwner?.Clan?.Kingdom);

        private static Kingdom RealmOfDecision(KingdomDecision decision) => PlayerRealm(decision?.Kingdom);

        /// <summary>The realm itself when a player's clan is in it (on the server), else the game's player's kingdom, as Bellum asks.</summary>
        private static Kingdom PlayerRealm(Kingdom realm) => Coop.OnServer && Players(realm).Any() ? realm : Clan.PlayerClan?.Kingdom;

        private static IEnumerable<Hero> Players(Kingdom realm) =>
            realm == null ? Enumerable.Empty<Hero>() : realm.Clans.Select(c => c?.Leader).Where(Coop.IsPlayerHero);

        // Server: a deliberation was opened; the players of that realm hear of it and can lobby at once.
        private static void QueuedPostfix(Kingdom kingdom, Settlement settlement, bool __result)
        {
            if (!__result || !Coop.OnServer || settlement == null)
                return;
            var players = Players(kingdom).ToList();
            if (players.Count == 0)
                return;
            _opened++;
            SubModule.Log("Fief votes: " + settlement.StringId + " is deliberated in " + kingdom.StringId + ", a realm with " + players.Count + " player(s).");
            Prompts.Later(() =>
            {
                foreach (var hero in players.Where(Coop.IsConnectedPlayer))
                {
                    Agency.ToPlayer(hero, "notice", "The lords of " + kingdom.Name + " will vote on who receives " + settlement.Name + ". Speak with them before then to win their support.");
                    StateMirror.SendTo(hero);
                }
            });
        }
    }
}
