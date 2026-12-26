using System;
using System.Collections.Generic;
using System.Linq;
using ModderLords.Testing;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.Settlements;
using static ModderLords.Tests.Bellum.Steps;

namespace ModderLords.Tests.Bellum;

/// <summary>
/// Steps for a fief a player's realm takes (the module's PlayerHouses and FiefVotes): Bellum deliberates it for some days,
/// its lords can be lobbied, and the players of the realm are on the ballot. Read by reflection like <see cref="Steps"/>.
/// </summary>
public static class FiefSteps
{
    private const string Deliberation = "BellumCivile.Behaviors.FiefDeliberationBehavior";

    public static void Register()
    {
        InGameTests.Register("bellum.captureFief", StepSide.Server, CaptureFief);
        InGameTests.Register("bellum.fiefDeliberation", StepSide.Any, FiefDeliberation);
        InGameTests.Register("bellum.fiefDue", StepSide.Server, FiefDue);
        InGameTests.Register("bellum.fiefPledge", StepSide.Any, FiefPledge);
        InGameTests.Register("bellum.fiefBallot", StepSide.Any, FiefBallot);
    }

    private static object Behavior()
    {
        var type = FindType(Deliberation) ?? throw new StepFailedException("Bellum is not loaded");
        return typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))!.MakeGenericMethod(type).Invoke(Campaign.Current, null)
               ?? throw new StepFailedException("Bellum's fief deliberation is not running");
    }

    private static Settlement Fief(StepContext ctx) => Settlement.Find(ctx.Arg("fief")) ?? throw new StepFailedException($"no settlement '{ctx.Arg("fief")}'");

    private static Kingdom Realm(StepContext ctx) => KingdomById(ctx.Arg("kingdom")) ?? throw new StepFailedException($"no kingdom '{ctx.Arg("kingdom")}'");

    private static bool Pending(Kingdom realm, Settlement fief)
    {
        var behavior = Behavior();
        var has = behavior.GetType().GetMethod("HasPendingFiefVoteForSettlement", Any) ?? throw new StepFailedException("Bellum has no HasPendingFiefVoteForSettlement");
        return has.Invoke(behavior, new object[] { realm, fief }) is true;
    }

    /// <summary>
    /// Server: player <c>heroName</c> takes a castle of another realm by siege, for the realm they are in, as the game does
    /// when a siege is won (the realm's ruler holds it until it is awarded). Reports the fief (value) and its name.
    /// </summary>
    private static IEnumerable<StepWait?> CaptureFief(StepContext ctx)
    {
        var hero = HeroNames.Single(ctx.Arg("heroName"));
        var realm = hero.Clan?.Kingdom ?? throw new StepFailedException("the player is in no realm");
        var fief = Settlement.All.Where(s => s.IsCastle && s.SiegeEvent == null && s.OwnerClan?.Kingdom is { } k && k != realm && !k.IsEliminated
                && !HasPlayers(k) && !k.StringId.Contains("_rebels") && k.Settlements.Count(o => o.IsTown || o.IsCastle) > 2)
            .OrderBy(s => s.StringId).FirstOrDefault() ?? throw new StepFailedException("no castle to take");
        ctx.Log($"{hero.StringId} takes {fief.StringId} from {fief.OwnerClan.StringId} for {realm.StringId}");
        ChangeOwnerOfSettlementAction.ApplyBySiege(realm.RulingClan.Leader, hero, fief);
        yield return ctx.Until(() => fief.OwnerClan?.Kingdom == realm, $"{fief.StringId} to be {realm.StringId}'s", Sync);
        ctx.Report("value", fief.StringId);
        ctx.Report("name", fief.Name.ToString());
    }

    /// <summary>Either side: waits until Bellum deliberates on who gets <c>fief</c> in <c>kingdom</c>; fails if a vote is open instead.</summary>
    private static IEnumerable<StepWait?> FiefDeliberation(StepContext ctx)
    {
        var realm = Realm(ctx);
        var fief = Fief(ctx);
        yield return ctx.Until(() => Pending(realm, fief), $"{realm.StringId} to deliberate on {fief.StringId}", TimeSpan.FromSeconds(ctx.ArgInt("timeoutSeconds", 60)));
        ctx.Assert(Open(realm, fief) == null, $"{fief.StringId} went to a vote at once, with no deliberation");
        ctx.Report("value", "deliberated");
    }

    /// <summary>Server: the deliberation on <c>fief</c> in <c>kingdom</c> is due now, so Bellum calls its vote on the next game day.</summary>
    private static IEnumerable<StepWait?> FiefDue(StepContext ctx)
    {
        var realm = Realm(ctx);
        var fief = Fief(ctx);
        ctx.Assert(Pending(realm, fief), $"{fief.StringId} is not being deliberated in {realm.StringId}");
        var behavior = Behavior();
        var dates = behavior.GetType().GetField("_pendingFiefDate", Any)?.GetValue(behavior) as IDictionary<string, CampaignTime>
            ?? throw new StepFailedException("Bellum has no _pendingFiefDate");
        dates[realm.StringId + "|" + fief.StringId] = CampaignTime.Now;
        yield break;
    }

    /// <summary>Either side: waits until lord <c>heroId</c>'s house has pledged its vote on <c>fief</c> to player <c>heroName</c>'s house.</summary>
    private static IEnumerable<StepWait?> FiefPledge(StepContext ctx)
    {
        var realm = Realm(ctx);
        var fief = Fief(ctx);
        var voter = Hero.FindFirst(h => h.StringId == ctx.Arg("heroId"))?.Clan ?? throw new StepFailedException($"no lord '{ctx.Arg("heroId")}' with a house");
        var mine = HeroNames.Single(ctx.Arg("heroName")).Clan;
        var behavior = Behavior();
        var get = behavior.GetType().GetMethod("GetBribedCandidateVote", Any) ?? throw new StepFailedException("Bellum has no GetBribedCandidateVote");
        string? Read() => get.Invoke(behavior, new object[] { realm, fief, voter }) as string;
        yield return ctx.Until(() => Read() == mine.StringId, $"{voter.StringId} to pledge its vote on {fief.StringId} to {mine.StringId}", Sync);
        ctx.Report("value", Read() ?? "none");
    }

    private static SettlementClaimantDecision? Open(Kingdom realm, Settlement fief) =>
        realm.UnresolvedDecisions.OfType<SettlementClaimantDecision>().FirstOrDefault(d => d.Settlement == fief);

    /// <summary>
    /// Either side: waits for the vote on <c>fief</c> in <c>kingdom</c>, and fails unless player <c>heroName</c>'s house is on its
    /// ballot (the three houses the game puts to the vote). Reports the ballot.
    /// </summary>
    private static IEnumerable<StepWait?> FiefBallot(StepContext ctx)
    {
        var realm = Realm(ctx);
        var fief = Fief(ctx);
        var mine = HeroNames.Single(ctx.Arg("heroName")).Clan;
        yield return ctx.Until(() => Open(realm, fief) != null, $"the vote on {fief.StringId}", TimeSpan.FromSeconds(ctx.ArgInt("timeoutSeconds", 60)));
        var decision = Open(realm, fief)!;
        var all = new TaleWorlds.Library.MBList<DecisionOutcome>();
        foreach (var outcome in decision.DetermineInitialCandidates()) all.Add(outcome);
        var ballot = decision.NarrowDownCandidates(all, 3).OfType<SettlementClaimantDecision.ClanAsDecisionOutcome>().Select(o => o.Clan).ToList();
        ctx.Log($"on the ballot for {fief.StringId}: {string.Join(", ", ballot.Select(c => c.StringId))} (of {all.Count})");
        ctx.Assert(ballot.Contains(mine), $"{mine.StringId} is not on the ballot for {fief.StringId}: {string.Join(", ", ballot.Select(c => c.StringId))}");
        ctx.Report("value", string.Join(",", ballot.Select(c => c.StringId)));
    }
}
