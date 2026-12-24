using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ModderLords.CompatSync;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;

namespace ModderLords.CompatSync.Coop;

/// <summary>
/// Server only: when a kingdom vote's round runs out, a player who did not vote is decided for by the AI, as if they
/// were a lord, instead of abstaining.
/// <para>
/// Coop gives every eligible player clan a timed voting round (KingdomDecisionVoteManager, 60 s). On the deadline its
/// ApplyMissingAbstentions removes the support of every clan that has not voted, so an absent or offline player counts
/// for nothing. The server had already given those clans AI support when the election was set up (on a dedicated
/// server "the player" is the placeholder hero, so vanilla treats real players' clans as lords); this puts that AI
/// decision back, recomputed at the deadline. A ruler who does not choose was already left to the AI by Coop.
/// </para>
/// <para>
/// Coop after 0.1.9 then keeps the status quo when a player rules and nobody voted (ChooseRoundOutcome), which would
/// throw that AI decision away. So where the AI decided for someone, the outcome comes from the votes as they stand, as
/// before. Calls to war are left to Coop: unanswered ones are refused in either version.
/// </para>
/// </summary>
public static class KingdomVoteTimeoutAi
{
    private static readonly Harmony Harmony = new Harmony("ModderLords.Compat.KingdomVoteTimeoutAi");
    private static bool _installTried;
    private static PropertyInfo? _eligible, _finalVotes, _decision, _election;
    private static MethodInfo? _tryGetClan, _chooseWithVotes;

    /// <summary>The rounds the AI decided for someone in, from the deadline until their outcome is chosen.</summary>
    private static readonly HashSet<object> Decided = new HashSet<object>();

    /// <summary>Patches Coop's deadline handling once, on the server. Safe to call every tick.</summary>
    public static void EnsureInstalled()
    {
        if (_installTried) return;
        _installTried = true;
        if (!IsServer()) return;
        try
        {
            var manager = AccessTools.TypeByName("GameInterface.Services.Kingdoms.KingdomDecisionVoteManager");
            var target = manager == null ? null : AccessTools.Method(manager, "ApplyMissingAbstentions");
            var state = target?.GetParameters() is { Length: 1 } p ? p[0].ParameterType : null;
            _eligible = state == null ? null : AccessTools.Property(state, "EligibleClanIds");
            _finalVotes = state == null ? null : AccessTools.Property(state, "FinalVotes");
            _decision = state == null ? null : AccessTools.Property(state, "Decision");
            _election = state == null ? null : AccessTools.Property(state, "Election");
            _tryGetClan = manager == null ? null : AccessTools.Method(manager, "TryGetClan");
            if (target == null || _eligible == null || _finalVotes == null || _decision == null || _election == null || _tryGetClan == null)
            {
                Log.Warn("kingdom vote timeout: Coop's vote manager has changed shape; players who do not vote still abstain");
                return;
            }
            // Only Coop after 0.1.9 has this. Patched first: without it the postfix alone would log decisions Coop then drops.
            if (AccessTools.Method(manager, "ChooseRoundOutcome") is { } choose)
            {
                _chooseWithVotes = AccessTools.Method(_election.PropertyType, "ChooseOutcomeWithCurrentVotes");
                if (_chooseWithVotes == null) Log.Warn("kingdom vote timeout: Coop's election has changed shape; an unanswered vote in a player's own kingdom keeps the status quo");
                else Harmony.Patch(choose, prefix: new HarmonyMethod(typeof(KingdomVoteTimeoutAi), nameof(ChoosePrefix)));
            }
            Harmony.Patch(target, postfix: new HarmonyMethod(typeof(KingdomVoteTimeoutAi), nameof(Postfix)));
            Log.Info("kingdom vote timeout: a player who does not vote before the deadline is decided for by the AI");
        }
        catch (Exception ex) { Log.Warn("kingdom vote timeout not installed: " + ex.GetBaseException().Message); }
    }

    private static void Postfix(object __instance, object state)
    {
        try
        {
            var decision = (KingdomDecision)_decision!.GetValue(state, null);
            var election = (KingdomElection)_election!.GetValue(state, null);
            var finalVotes = (IDictionary)_finalVotes!.GetValue(state, null);
            if (decision?.Kingdom == null || election == null) return;

            // A vote standing in for a Bellum treaty: with no answer from the ruler, Bellum's council decides instead.
            if (BellumTreatyVote.Installed && BellumTreatyVote.OnDeadline(decision, RulerVoted(__instance, decision, finalVotes))) return;
            if (StandaloneBellum.Present && StandaloneBellum.OnDeadline(decision, RulerVoted(__instance, decision, finalVotes))) return;

            var decided = new List<string>();
            foreach (var clanId in (IEnumerable<string>)_eligible!.GetValue(state, null))
            {
                if (finalVotes.Contains(clanId)) continue;
                var args = new object?[] { clanId, decision.Kingdom, null };
                if (!(bool)_tryGetClan!.Invoke(__instance, args) || args[2] is not Clan clan) continue;

                var supporter = new Supporter(clan);
                var outcome = decision.DetermineSupportOption(supporter, election.PossibleOutcomes, out var weight, calculateRelationshipEffect: true);
                if (outcome == null) continue;
                supporter.SupportWeight = weight;
                outcome.AddSupport(supporter);
                decided.Add(clan.StringId);
            }
            if (decided.Count == 0) return;
            election.DetermineOfficialSupport();
            if (_chooseWithVotes != null && !(decision is ProposeCallToWarAgreementDecision || decision is AcceptCallToWarAgreementDecision)) Decided.Add(state);
            Log.Info($"kingdom vote timeout: AI decided for {string.Join(", ", decided)} on {decision.GetType().Name} in {decision.Kingdom.StringId}");
        }
        catch (Exception ex) { Log.Warn("kingdom vote timeout: could not let the AI decide: " + ex.GetBaseException().Message); }
    }

    private static bool ChoosePrefix(object state, ref DecisionOutcome __result)
    {
        if (!Decided.Remove(state)) return true;
        try
        {
            if (_chooseWithVotes!.Invoke(_election!.GetValue(state, null), null) is not DecisionOutcome outcome) return true;
            __result = outcome;
            return false;
        }
        catch (Exception ex)
        {
            Log.Warn("kingdom vote timeout: could not use the AI's decision: " + ex.GetBaseException().Message);
            return true;
        }
    }

    private static bool RulerVoted(object manager, KingdomDecision decision, IDictionary finalVotes)
    {
        foreach (var clanId in finalVotes.Keys)
        {
            var args = new object?[] { clanId, decision.Kingdom, null };
            if ((bool)_tryGetClan!.Invoke(manager, args) && args[2] is Clan clan && clan == decision.Kingdom.RulingClan) return true;
        }
        return false;
    }

    // Not ModInformation.IsServer: the first ticks run before Coop sets it, and the install is only tried once.
    private static bool IsServer() => Operations.OperationProcessSide.IsServer;
}
