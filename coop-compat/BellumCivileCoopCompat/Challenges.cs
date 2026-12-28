using System;
using System.Collections;
using System.Linq;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace BellumCivileCoopCompat
{
    // Server: a player's own challenge for the crown (SuccessionChallengeBehavior), step by step.
    //
    // Bellum has one player, who is the challenger or the ruler. It asks the challenger whether to send the demand, then the
    // ruler for an answer, and lets its AI answer for any other ruler at the next day. With players on both sides:
    // - the ruler isn't asked, and no AI answers, while the challenger hasn't sent the demand (asking the ruler first also
    //   threw the challenger's question away);
    // - a player ruler answers for themself. Unanswered, they are asked again the next day; away, the demand waits.
    internal static class Challenges
    {
        private const string Behavior = "BellumCivile.Behaviors.SuccessionChallengeBehavior";
        private static CampaignTime _again = CampaignTime.Zero;

        public static void Install(Harmony harmony)
        {
            var type = AccessTools.TypeByName(Behavior);
            var respond = type == null ? null : AccessTools.DeclaredMethod(type, "RecordNpcResponse");
            if (respond == null || respond.ReturnType != typeof(bool) || AccessTools.Field(type, "_records") == null || AccessTools.Field(type, "_inquiry") == null)
            {
                SubModule.Log("Challenges: not found in this Bellum version: SuccessionChallengeBehavior.RecordNpcResponse, _records, _inquiry");
                return;
            }
            harmony.Patch(respond, prefix: new HarmonyMethod(typeof(Challenges), nameof(RespondPrefix)));
            SubModule.Log("Challenges: a player who challenges for the crown, and a player ruler who is challenged, answer for themselves.");
        }

        private static bool Unsent(object record) => News.Get(record, "ReportPending") is true && News.Get(record, "Phase")?.ToString() == "AwaitingResponse"
            && News.Get(record, "Challenger") is Hero challenger && Coop.IsPlayerHero(challenger);

        private static bool RespondPrefix(object __0, ref bool __result)
        {
            if (!Coop.OnServer || AsPlayer.Current != null || __0 == null) return true;
            if (!Unsent(__0) && !Coop.IsPlayerHero((News.Get(__0, "Realm") as Kingdom)?.RulingClan?.Leader)) return true;
            __result = false;
            return false;
        }

        /// <summary>Whether Bellum's questions about challenges can be put to this player now (Pollers): null for not.</summary>
        public static IDisposable Asking(object behavior, Hero hero, Prompts.Site site)
        {
            if (Prompts.IsAsked(hero, site)) return null;
            var realm = hero.Clan?.Kingdom;
            if (realm?.RulingClan == hero.Clan && realm != null && AccessTools.Field(behavior.GetType(), "_records")?.GetValue(behavior) is IEnumerable records
                && (CampaignTime.Now < _again && _again <= CampaignTime.DaysFromNow(1f) || records.Cast<object>().Any(r => r != null && ReferenceEquals(News.Get(r, "Realm"), realm) && Unsent(r)))) return null;
            return new Now();
        }

        /// <summary>The ruler's list of answers went unanswered: Bellum's "a question is open" mark is released.</summary>
        public static void Unanswered()
        {
            var behavior = RemoteCalls.Behaviour(Behavior);
            if (behavior != null) AccessTools.Field(behavior.GetType(), "_inquiry")?.SetValue(behavior, null);
            _again = CampaignTime.DaysFromNow(1f);
        }

        private sealed class Now : IDisposable { public void Dispose() { } }
    }
}
