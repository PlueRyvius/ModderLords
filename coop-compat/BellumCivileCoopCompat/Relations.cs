using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;

namespace BellumCivileCoopCompat
{
    // Relations in co-op are the server's (docs/BELLUM-COOP-COVERAGE.md).
    //
    // Bellum works a relation out when it is read (DynamicRelationBehavior.GetRelationForRead): a baseline from the two
    // heroes' houses, kin and politics, and its memories of what passed between them, written back into the game's
    // relation. Each side did that from its own state, and a PC's is not the server's (the memories and baselines are
    // not mirrored), so a player's PC and the server disagreed: the PC priced a marriage, or guessed whether a relative
    // would obey, from one relation and the server carried it out from another.
    //  - Player's PC: Bellum reads the game's relation as it is. That is the server's: Coop sends the server's relation
    //    changes to the PCs, Bellum's included.
    //  - Server: when a player opens a conversation, Bellum's relations between the player's house and the other hero's
    //    house are worked out there, so they reach the PC before the conversation prices or rolls on them.
    public static class Relations
    {
        private const int MaxPairs = 600;
        private static int _asked, _read;

        public static string Summary() => _read > 0 ? "; relations worked out for players' conversations " + _read : _asked > 0 ? "; conversation relations asked " + _asked : "";

        public static void Install(Harmony harmony)
        {
            var behaviour = AccessTools.TypeByName("BellumCivile.Behaviors.DynamicRelationBehavior");
            var read = behaviour == null ? null : AccessTools.Method(behaviour, "GetRelationForRead");
            var begin = AccessTools.Method(typeof(ConversationManager), nameof(ConversationManager.BeginConversation));
            if (read == null || begin == null)
            {
                SubModule.Log("Relations: Bellum's relation reads not found; players' PCs work relations out themselves.");
                return;
            }
            harmony.Patch(read, prefix: new HarmonyMethod(typeof(Relations), nameof(ReadPrefix)));
            harmony.Patch(begin, postfix: new HarmonyMethod(typeof(Relations), nameof(BeginPostfix)));
            Agency.Handle("relations", OnConversation);
            SubModule.Log("Relations: on players' PCs Bellum reads the server's relations; a player's conversation has them worked out on the server.");
        }

        // Player's PC: the game's relation, as the server last sent it.
        private static bool ReadPrefix(int vanillaStoredValue, ref int __result)
        {
            if (!Coop.OnPlayerPc)
                return true;
            __result = vanillaStoredValue;
            return false;
        }

        // Player's PC: a conversation opens; the server works out the relations it may turn on.
        private static void BeginPostfix()
        {
            if (!Coop.OnPlayerPc)
                return;
            var hero = Hero.OneToOneConversationHero;
            if (hero != null && Agency.ToServer("relations", hero.StringId))
                _asked++;
        }

        // Server: Bellum's relations between the player's house (and the player) and the other hero's house.
        private static void OnConversation(Hero sender, string[] args)
        {
            var other = args.Length > 0 ? Hero.FindFirst(h => h.StringId == args[0]) : null;
            if (sender == null || other == null)
                return;
            var mine = Members(sender.Clan).Append(sender).Distinct().ToList();
            var theirs = Members(other.Clan).Append(other).Distinct().ToList();
            var pairs = 0;
            try
            {
                foreach (var a in mine)
                    foreach (var b in theirs)
                    {
                        if (a == b || pairs >= MaxPairs) continue;
                        a.GetRelation(b);
                        pairs++;
                    }
                // The two heads of house, whose relation counts as the houses' own.
                if (sender.Clan?.Leader is Hero l1 && other.Clan?.Leader is Hero l2 && l1 != l2)
                    l1.GetRelation(l2);
            }
            catch (Exception ex)
            {
                SubModule.Log("Relations: working out " + sender.StringId + "'s relations with " + other.StringId + " threw: " + ex.GetBaseException().Message);
            }
            _read += pairs;
        }

        private static IEnumerable<Hero> Members(Clan clan) =>
            clan == null ? Enumerable.Empty<Hero>() : clan.Heroes.Concat(clan.Companions).Where(h => h != null && h.IsAlive);
    }
}
