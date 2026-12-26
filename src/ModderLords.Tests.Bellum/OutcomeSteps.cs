using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using ModderLords.Testing;
using TaleWorlds.CampaignSystem;
using static ModderLords.Tests.Bellum.Steps;

namespace ModderLords.Tests.Bellum;

/// <summary>
/// Steps for what Bellum used to settle over a player's head on the server: a side in a claim feud, a vote for a
/// sovereign (and the crown it wins), terms that end a civil war, and judgment on the defeated (the module's
/// PlayerHouses.Always, Elections, PeaceOffers and Tribunals). Read by reflection like <see cref="Steps"/>.
/// </summary>
public static class OutcomeSteps
{
    private const string B = "BellumCivile.Behaviors.";

    public static void Register()
    {
        InGameTests.Register("bellum.feudSide", StepSide.Server, FeudSide);
        InGameTests.Register("bellum.electiveRealm", StepSide.Server, ElectiveRealm);
        InGameTests.Register("bellum.election", StepSide.Server, Election);
        InGameTests.Register("bellum.offerTerms", StepSide.Server, OfferTerms);
        InGameTests.Register("bellum.tribunal", StepSide.Server, Tribunal);
        InGameTests.Register("bellum.judged", StepSide.Server, Judged);
    }

    private static object Behavior(string name)
    {
        var type = FindType(B + name) ?? throw new StepFailedException($"Bellum has no {name}");
        return typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))!.MakeGenericMethod(type).Invoke(Campaign.Current, null)
               ?? throw new StepFailedException($"Bellum's {name} is not running");
    }

    // Bellum's method by name; arguments left out at the end take their defaults.
    private static object? Call(object on, string method, params object?[] given)
    {
        var m = on.GetType().GetMethods(Any).FirstOrDefault(x => x.Name == method && x.GetParameters().Length >= given.Length
                    && x.GetParameters().Skip(given.Length).All(p => p.HasDefaultValue))
                ?? throw new StepFailedException($"Bellum has no {on.GetType().Name}.{method} taking {given.Length} arguments");
        var args = m.GetParameters().Select((p, i) => i < given.Length ? given[i] : p.DefaultValue).ToArray();
        for (var i = 0; i < args.Length; i++)
            if (args[i] is int n && m.GetParameters()[i].ParameterType.IsEnum) args[i] = Enum.ToObject(m.GetParameters()[i].ParameterType, n);
        return m.Invoke(m.IsStatic ? null : on, args);
    }

    private static object? Get(object o, string member) => o.GetType().GetField(member, Any)?.GetValue(o) ?? o.GetType().GetProperty(member, Any)?.GetValue(o);

    private static void Set(object o, string member, object? value) =>
        (o.GetType().GetField(member, Any) ?? throw new StepFailedException($"{o.GetType().Name} has no {member}")).SetValue(o, value);

    private static Kingdom Realm(StepContext ctx, string arg = "kingdom") => KingdomById(ctx.Arg(arg)) ?? throw new StepFailedException($"no kingdom '{ctx.Arg(arg)}'");

    // ---- a side in a claim feud ------------------------------------------------------------------------------------

    /// <summary>
    /// Server: the side Bellum would raise by itself for the feud leader <c>leader</c> (a clan id) against another lord of the
    /// realm, when player <c>heroName</c>'s house is that leader's friend (set the relation first). Fails when the player's
    /// house is not one Bellum would raise (the test would prove nothing), or is raised unasked. Reports the side.
    /// </summary>
    private static IEnumerable<StepWait?> FeudSide(StepContext ctx)
    {
        var mine = HeroNames.Single(ctx.Arg("heroName")).Clan;
        var leader = Clan.All.FirstOrDefault(c => c.StringId == ctx.Arg("leader")) ?? throw new StepFailedException($"no clan '{ctx.Arg("leader")}'");
        var realm = leader.Kingdom ?? throw new StepFailedException($"{leader.StringId} is in no realm");
        ctx.Assert(mine.Kingdom == realm, $"{mine.StringId} is not in {realm.StringId}");
        var opponent = realm.Clans.Where(c => c != leader && c != mine && c != realm.RulingClan && !c.IsMinorFaction && !c.IsEliminated && c.Leader != null)
            .OrderBy(c => mine.Leader.GetRelation(c.Leader)).FirstOrDefault() ?? throw new StepFailedException($"no lord of {realm.StringId} to feud with");
        var feuds = Behavior("ClaimFeudBehavior");
        var titles = Behavior("FeudalTitleBehavior");
        ctx.Assert(Call(feuds, "IsValidFeudClan", mine, null) is true, $"{mine.StringId} is no feud clan to Bellum");
        ctx.Assert(Call(feuds, "WouldSupportFeudSide", titles, mine, leader, opponent) is true, $"{mine.StringId} has no tie to {leader.StringId}; the test would prove nothing");
        var side = ((IEnumerable)Call(feuds, "BuildFeudSide", titles, leader, opponent, realm)!).Cast<Clan>().ToList();
        ctx.Log($"{leader.StringId}'s side against {opponent.StringId}: {string.Join(", ", side.Select(c => c.StringId))}");
        ctx.Assert(side.Contains(leader), "Bellum built no side");
        ctx.Assert(!side.Contains(mine), $"{mine.StringId} was put on {leader.StringId}'s side without being asked");
        ctx.Report("value", string.Join(",", side.Select(c => c.StringId)));
        yield break;
    }

    // ---- an election -----------------------------------------------------------------------------------------------

    /// <summary>Server: a lords' realm whose law elects its sovereign, with no succession under way. Reports it and its ruling clan.</summary>
    private static IEnumerable<StepWait?> ElectiveRealm(StepContext ctx)
    {
        var elections = Behavior("ElectiveSuccessionBehavior");
        var crowns = Behavior("CrownAccessionBehavior");
        var realm = Kingdom.All.Where(k => k != null && !k.IsEliminated && !HasPlayers(k) && k.Leader?.IsAlive == true
                && Call(elections, "UsesElection", k) is true && Call(crowns, "IsPending", k) is not true)
            .OrderByDescending(k => k.Clans.Count).FirstOrDefault() ?? throw new StepFailedException("no realm elects its sovereign");
        ctx.Report("value", realm.StringId);
        ctx.Report("ruler", realm.RulingClan.StringId);
        yield break;
    }

    /// <summary>
    /// Server: realm <c>kingdom</c> elects its sovereign now, as when a mandate runs out (CrownAccessionBehavior.BeginMandateElection).
    /// Its lords have promised their votes to player <c>heroName</c>, a vassal there, so the player wins once the vote is counted.
    /// </summary>
    private static IEnumerable<StepWait?> Election(StepContext ctx)
    {
        var realm = Realm(ctx);
        var hero = HeroNames.Single(ctx.Arg("heroName"));
        var elections = Behavior("ElectiveSuccessionBehavior");
        Call(elections, "Maintain", realm);
        var record = Call(elections, "Get", realm) ?? throw new StepFailedException($"{realm.StringId} keeps no election");
        var votes = ((IEnumerable)Get(record, "Votes")!).Cast<object>().ToList();
        var mine = votes.FirstOrDefault(v => Get(v, "Clan") == hero.Clan) ?? throw new StepFailedException($"{hero.Clan.StringId} has no vote in {realm.StringId}");
        ctx.Assert(Get(mine, "Source") as string == "player", $"Bellum votes for the player's house ({Get(mine, "Source")})");
        ctx.Assert(((IEnumerable)Get(mine, "Preferences")!).Cast<object>().Any(p => Get(p, "Candidate") == hero), $"{hero.StringId} cannot stand in {realm.StringId}");
        foreach (var vote in votes.Where(v => v != mine))
        {
            Set(vote, "Nominee", hero);
            Set(vote, "Source", "persuaded");
            Set(vote, "Until", CampaignTime.Now + CampaignTime.Days(60));
        }
        FindType("BellumCivile.ElectiveSuccessionRules")!.GetMethod("Tally", Any)!.Invoke(null, new[] { record });
        ctx.Assert(Get(record, "Winner") == hero, $"the count names {(Get(record, "Winner") as Hero)?.StringId}, not the player");
        ctx.Assert(Call(Behavior("CrownAccessionBehavior"), "BeginMandateElection", realm) is true, "Bellum would not hold the election");
        ctx.Log($"{realm.StringId} elects its sovereign; {votes.Count} houses vote");
        ctx.Report("value", votes.Count);
        yield break;
    }

    // ---- terms in a civil war --------------------------------------------------------------------------------------

    private static int Waiting() => (FindType("BellumCivileCoopCompat.Prompts")?.GetProperty("Waiting", Any)?.GetValue(null) as ICollection)?.Count
                                    ?? throw new StepFailedException("the compat module has no prompts");

    /// <summary>
    /// Server: the rebels <c>a</c> offer realm <c>b</c>, which a player rules, a white peace their council voted for, and time runs
    /// until the module puts it to that ruler. Bellum itself must take the player for the one to answer.
    /// </summary>
    private static IEnumerable<StepWait?> OfferTerms(StepContext ctx)
    {
        var rebels = Realm(ctx, "a");
        var realm = Realm(ctx, "b");
        ctx.Assert(rebels.IsAtWarWith(realm), $"{rebels.StringId} and {realm.StringId} are not at war");
        var before = Waiting();
        var queued = Call(Behavior("InternalPeaceSettlementBehavior"), "QueueSettlementWithReason", rebels, realm, null, true, false, null);
        ctx.Assert(queued is true, "Bellum would not send terms to a player ruler");
        SetTime(ctx, play: true);
        try { yield return ctx.Until(() => Waiting() > before, "the terms to be put to the ruler", TimeSpan.FromSeconds(ctx.ArgInt("timeoutSeconds", 60))); }
        finally { SetTime(ctx, play: false); }
        ctx.Assert(rebels.IsAtWarWith(realm), "the war ended before the ruler answered");
        ctx.Report("value", "asked");
    }

    // ---- judgment --------------------------------------------------------------------------------------------------

    /// <summary>
    /// Server: player <c>heroName</c>, who rules a realm, has won a civil war in it, and one of its vassals was on the losing side:
    /// Bellum queues that house for the victor's judgment and goes through its list, as it does each day. Reports the
    /// house (value) and its leader.
    /// </summary>
    private static IEnumerable<StepWait?> Tribunal(StepContext ctx)
    {
        var victor = HeroNames.Single(ctx.Arg("heroName")).Clan;
        var realm = victor.Kingdom ?? throw new StepFailedException("the player is in no realm");
        ctx.Assert(realm.RulingClan == victor, "the player does not rule their realm");
        var loser = realm.Clans.Where(c => c != victor && !c.IsMinorFaction && !c.IsEliminated && !c.IsUnderMercenaryService && c.Leader?.IsAlive == true)
            .OrderBy(c => c.StringId).FirstOrDefault() ?? throw new StepFailedException("no vassal to judge");
        var war = Behavior("CivilWarResolutionBehavior");
        ctx.Assert(Call(war, "CanPlayerJudgeTribunal", realm, victor) is true, "Bellum would judge for the player");
        Call(war, "QueuePlayerTribunal", realm, realm, new List<Clan> { loser }, null, victor);
        ctx.Assert(Pending(war, loser), "Bellum queued no judgment");
        Call(war, "ProcessPendingTribunals");
        ctx.Assert(Pending(war, loser), "the house was judged without the player");
        ctx.Log($"{loser.StringId} awaits {victor.StringId}'s judgment");
        ctx.Report("value", loser.StringId);
        ctx.Report("leader", loser.Leader.StringId);
        yield break;
    }

    private static bool Pending(object war, Clan clan) => ((IEnumerable<string>)Get(war, "_pendingTribunalOrder")!).Any(i => i.EndsWith("|" + clan.StringId));

    /// <summary>Server: waits until house <c>clan</c> has been judged, and fails unless its leader is alive (<c>expect</c> alive) or dead.</summary>
    private static IEnumerable<StepWait?> Judged(StepContext ctx)
    {
        var clan = Clan.All.FirstOrDefault(c => c.StringId == ctx.Arg("clan")) ?? throw new StepFailedException($"no clan '{ctx.Arg("clan")}'");
        var leader = Hero.FindFirst(h => h.StringId == ctx.Arg("leader")) ?? throw new StepFailedException($"no hero '{ctx.Arg("leader")}'");
        var war = Behavior("CivilWarResolutionBehavior");
        yield return ctx.Until(() => !Pending(war, clan), $"{clan.StringId} to be judged", TimeSpan.FromSeconds(ctx.ArgInt("timeoutSeconds", 30)));
        var state = leader.IsAlive ? "alive" : "dead";
        ctx.Assert(state == ctx.Arg("expect", "alive"), $"{leader.StringId} is {state}");
        ctx.Report("value", state);
    }
}
