using System.Collections;
using System.Collections.Generic;
using System.Linq;
using ModderLords.Testing;
using TaleWorlds.CampaignSystem;
using static ModderLords.Tests.Bellum.Steps;

namespace ModderLords.Tests.Bellum;

/// <summary>
/// Steps for Bellum's covert missions (stage 4d, ProxyWarBehavior): a foreign realm to work against, whether a player's
/// agent is away on a mission, and what became of them.
/// </summary>
public static class SpySteps
{
    private const string Behaviour = "BellumCivile.Behaviors.ProxyWarBehavior";

    public static void Register()
    {
        InGameTests.Register("bellum.spyTarget", StepSide.Server, SpyTarget);
        InGameTests.Register("bellum.covertMission", StepSide.Any, CovertMission);
        InGameTests.Register("bellum.agentFate", StepSide.Any, AgentFate);
    }

    private static object Proxy() =>
        (FindType(Behaviour) is { } type ? typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))!.MakeGenericMethod(type).Invoke(Campaign.Current, null) : null)
        ?? throw new StepFailedException("Bellum's covert missions are not running");

    /// <summary>
    /// Server: a realm the realm player <c>heroName</c> rules may work against with Bellum's plain subterfuge (not
    /// itself, a minor faction, an ally or a rebel state). Reports value (its id) and name.
    /// </summary>
    private static IEnumerable<StepWait?> SpyTarget(StepContext ctx)
    {
        var player = HeroNames.Single(ctx.Arg("heroName"));
        var mine = player.Clan?.Kingdom is { } k && k.RulingClan == player.Clan ? k : throw new StepFailedException("the player rules no realm");
        var allied = FindType(Behaviour)?.GetMethod("IsAlliedSafe", Any) ?? throw new StepFailedException("Bellum has no IsAlliedSafe");
        var manager = FindType("BellumCivile.Behaviors.FactionManagerBehavior") is { } fm
            ? typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))!.MakeGenericMethod(fm).Invoke(Campaign.Current, null) : null;
        var rebel = manager?.GetType().GetMethod("GetFactionByRebelKingdom", Any);
        var target = Kingdom.All.Where(o => o != null && o != mine && !o.IsEliminated && !o.IsMinorFaction && !(allied.Invoke(null, new object[] { mine, o }) is true)
                && rebel?.Invoke(manager, new object[] { o }) == null)
            .OrderBy(o => o.StringId).FirstOrDefault() ?? throw new StepFailedException($"no realm for {mine.StringId} to work against");
        ctx.Report("value", target.StringId);
        ctx.Report("name", target.Name.ToString());
        yield break;
    }

    /// <summary>Either side: whether hero <c>heroId</c> is away on a player's covert mission ("yes" or "no"), waited for to be <c>expect</c>.</summary>
    private static IEnumerable<StepWait?> CovertMission(StepContext ctx)
    {
        var id = ctx.Arg("heroId");
        string Read() => Proxy().GetType().GetField("_playerMissionReturnDates", Any)?.GetValue(Proxy()) is IDictionary d && d.Contains(id) ? "yes" : "no";
        if (ctx.HasArg("expect"))
            yield return ctx.Until(() => Read() == ctx.Arg("expect"), $"{id} on a mission: {ctx.Arg("expect")}", Sync);
        ctx.Assert(!ctx.HasArg("expect") || Read() == ctx.Arg("expect"), $"{id} on a mission: {Read()}");
        ctx.Report("value", Read());
    }

    /// <summary>
    /// Either side: what became of agent <c>heroId</c> of player <c>heroName</c>: "back" (riding with the player again),
    /// "dead", or "away"; waited for to be one of <c>expect</c> ("back|dead"). Reports value.
    /// </summary>
    private static IEnumerable<StepWait?> AgentFate(StepContext ctx)
    {
        var player = HeroNames.Single(ctx.Arg("heroName"));
        var id = ctx.Arg("heroId");
        string Read()
        {
            var hero = Hero.FindFirst(h => h.StringId == id) ?? Hero.DeadOrDisabledHeroes.FirstOrDefault(h => h.StringId == id);
            if (hero == null || hero.IsDead) return "dead";
            return hero.PartyBelongedTo != null && hero.PartyBelongedTo == player.PartyBelongedTo ? "back" : "away";
        }
        var allowed = new HashSet<string>(ctx.Arg("expect", "").Split('|'));
        if (ctx.HasArg("expect"))
            yield return ctx.Until(() => allowed.Contains(Read()), $"{id}: {ctx.Arg("expect")}", Sync);
        ctx.Assert(!ctx.HasArg("expect") || allowed.Contains(Read()), $"{id} is {Read()}");
        ctx.Report("value", Read());
    }
}
