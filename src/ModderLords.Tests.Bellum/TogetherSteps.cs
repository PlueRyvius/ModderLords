using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using ModderLords.Testing;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;
using static ModderLords.Tests.Bellum.Steps;

namespace ModderLords.Tests.Bellum;

/// <summary>
/// Steps for what happens between two players (a title demanded, a crown challenged, an estate given), and for what a
/// player's PC learns from the server or a save: titles in names, reasons for a relation, an oath, a feud pledged to.
/// </summary>
public static class TogetherSteps
{
    private const string B = "BellumCivile.Behaviors.";
    private const string Module = "BellumCivileCoopCompat.";

    public static void Register()
    {
        InGameTests.Register("bellum.demandable", StepSide.Server, Demandable);
        InGameTests.Register("bellum.titleHolder", StepSide.Any, TitleHolder);
        InGameTests.Register("bellum.feudBetween", StepSide.Server, FeudBetween);
        InGameTests.Register("bellum.lawfulHeir", StepSide.Server, LawfulHeir);
        InGameTests.Register("bellum.challenge", StepSide.Client, Challenge);
        InGameTests.Register("bellum.shownName", StepSide.Any, ShownName);
        InGameTests.Register("bellum.treatyCharge", StepSide.Server, TreatyCharge);
        InGameTests.Register("bellum.joinLandless", StepSide.Server, JoinLandless);
        InGameTests.Register("bellum.swear", StepSide.Client, Swear);
        InGameTests.Register("bellum.giveEstate", StepSide.Client, GiveEstate);
        InGameTests.Register("bellum.wrong", StepSide.Server, Wrong);
        InGameTests.Register("bellum.reasons", StepSide.Any, Reasons);
        InGameTests.Register("bellum.pledge", StepSide.Server, Pledge);
        InGameTests.Register("bellum.forgetRealmIds", StepSide.Server, ForgetRealmIds);
    }

    private static object Behavior(string name) =>
        typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))!.MakeGenericMethod(FindType(B + name) ?? throw new StepFailedException("Bellum has no " + name)).Invoke(Campaign.Current, null)
        ?? throw new StepFailedException(name + " is not running");

    private static object? Get(object? o, string name) =>
        o?.GetType().GetProperty(name, Any)?.GetValue(o) ?? o?.GetType().GetField(name, Any)?.GetValue(o);

    private static object? Call(object o, string name, int parameters, object?[] args) =>
        (o.GetType().GetMethods(Any).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == parameters) ?? throw new StepFailedException($"Bellum has no {o.GetType().Name}.{name}")).Invoke(o, args);

    private static Hero HeroOf(string id) => Hero.FindFirst(h => h.StringId == id) ?? throw new StepFailedException($"no hero '{id}'");

    private static object TitleOf(Settlement fief) =>
        FindType("BellumCivile.CheatCommands")!.GetMethod("ResolveFeudalTitleForDebug", Any)!.Invoke(null, new object?[] { Behavior("FeudalTitleBehavior"), fief.StringId })
        ?? throw new StepFailedException($"{fief.StringId} has no feudal title");

    private static void Refresh(object titles)
    {
        foreach (var m in titles.GetType().GetMethods(Any).Where(m => m.Name.StartsWith("Invalidate") && m.Name.EndsWith("Cache") && m.GetParameters().Length == 0)) m.Invoke(titles, null);
    }

    // ---- a title one player demands from another ---------------------------------------------------------------------

    /// <summary>
    /// Server: player <c>holder</c> gets a castle of their realm whose title is under one player <c>claimant</c> holds, and
    /// which is <c>claimant</c>'s by right. Not the castle <c>notFief</c>. Reports the castle (value).
    /// </summary>
    private static IEnumerable<StepWait?> Demandable(StepContext ctx)
    {
        var claimant = HeroNames.Single(ctx.Arg("claimant")).Clan;
        var holder = HeroNames.Single(ctx.Arg("holder")).Clan;
        ctx.Assert(claimant.Kingdom != null && claimant.Kingdom == holder.Kingdom, "the two players are not in one realm");
        var titles = Behavior("FeudalTitleBehavior");
        var mode = Enum.Parse(FindType("BellumCivile.FeudalHierarchyMode")!, "DeFacto");
        foreach (var fief in Settlement.All.Where(s => s.IsCastle && s.SiegeEvent == null && s.StringId != ctx.Arg("notFief", "") && s.OwnerClan is { } o && o.Kingdom == claimant.Kingdom
                     && (o == holder || o != claimant && o != claimant.Kingdom!.RulingClan && o.Settlements.Count(x => x.IsTown || x.IsCastle) > 1)).OrderBy(s => s.OwnerClan == holder ? 0 : 1).ThenBy(s => s.StringId).ToList())
        {
            var title = TitleOf(fief);
            var parent = Call(titles, "GetParentTitle", 2, new[] { title, mode });
            if (parent == null || Get(parent, "TitleType")?.ToString() is "Kingdom" or "Empire") continue;
            if (fief.OwnerClan != holder)
            {
                ChangeOwnerOfSettlementAction.ApplyByGift(fief, holder.Leader);
                yield return ctx.Until(() => fief.OwnerClan == holder, $"{fief.StringId} to be the holder's", TimeSpan.FromSeconds(30));
            }
            void Hold(object t, string right, Clan c) => t.GetType().GetMethod(right, Any)!.Invoke(t, new object[] { c.StringId });
            Hold(parent, "SetDeJureHolder", claimant); Hold(parent, "SetDeFactoHolder", claimant);
            Hold(title, "SetDeJureHolder", claimant); Hold(title, "SetDeFactoHolder", holder);
            Refresh(titles);
            var preview = FindType("BellumCivile.FeudalTitlePlayerActionService")!.GetMethod("GetRevocationPreview", Any)!.Invoke(null, new[] { claimant, title });
            ctx.Log($"{claimant.StringId} holds {Get(parent, "TitleId")} above {fief.StringId}, held by {holder.StringId}: may demand it {Get(preview, "CanRevoke")} {Get(preview, "Reason")}");
            ctx.Assert(Get(preview, "CanRevoke") is true, $"Bellum allows no demand: {Get(preview, "Reason")}");
            ctx.Report("value", fief.StringId);
            yield break;
        }
        throw new StepFailedException($"no castle in {claimant.Kingdom!.StringId} will do");
    }

    /// <summary>The house holding castle <c>fief</c>'s title is player <c>heroName</c>'s; the holder is reported as value.</summary>
    private static IEnumerable<StepWait?> TitleHolder(StepContext ctx)
    {
        var fief = Settlement.Find(ctx.Arg("fief")) ?? throw new StepFailedException($"no settlement '{ctx.Arg("fief")}'");
        var expect = HeroNames.Single(ctx.Arg("heroName")).Clan.StringId;
        string? Holder() => Get(TitleOf(fief), "DeFactoHolderClanId") as string;
        yield return ctx.Until(() => Holder() == expect, $"{fief.StringId}'s title to be {expect}'s", TimeSpan.FromSeconds(ctx.ArgInt("timeoutSeconds", 60)));
        ctx.Log($"{fief.StringId}: title {Holder()}, castle {fief.OwnerClan?.StringId}");
        ctx.Report("value", Holder() ?? "");
    }

    /// <summary>Server: a claim feud stands between the houses of players <c>claimant</c> and <c>holder</c>.</summary>
    private static IEnumerable<StepWait?> FeudBetween(StepContext ctx)
    {
        var a = HeroNames.Single(ctx.Arg("claimant")).Clan.StringId;
        var b = HeroNames.Single(ctx.Arg("holder")).Clan.StringId;
        object? record = null;
        yield return ctx.Until(() => (record = ((IEnumerable)Call(Behavior("ClaimFeudBehavior"), "GetActiveFeuds", 0, new object?[0])!).Cast<object>()
            .FirstOrDefault(r => Get(r, "ClaimantClanId") as string == a && Get(r, "HolderClanId") as string == b)) != null, "the refused demand to become a feud", TimeSpan.FromSeconds(30));
        ctx.Log($"feud {Get(record, "RecordId")}: {Get(record, "State")}");
        ctx.Report("value", Get(record, "RecordId") as string ?? "");
    }

    // ---- a crown one player challenges another for -------------------------------------------------------------------

    /// <summary>
    /// Server: player <c>heroName</c> is a lawful heir to realm <c>kingdom</c>'s hereditary crown (as its ruler's brother or
    /// sister), and its lords love them and not the ruler.
    /// </summary>
    private static IEnumerable<StepWait?> LawfulHeir(StepContext ctx)
    {
        var hero = HeroNames.Single(ctx.Arg("heroName"));
        var realm = KingdomById(ctx.Arg("kingdom")) ?? throw new StepFailedException($"no kingdom '{ctx.Arg("kingdom")}'");
        var ruler = realm.Leader;
        var parent = ruler.Father ?? hero.Father ?? Hero.DeadOrDisabledHeroes.First(h => !h.IsFemale && h.IsDead && h.Age > 50);
        ruler.Father = parent;
        hero.Father = parent;
        foreach (var lord in realm.Clans.Where(c => c != hero.Clan && c != ruler.Clan && c.Leader != null).Select(c => c.Leader))
        {
            lord.SetPersonalRelation(hero, 100);
            lord.SetPersonalRelation(ruler, -100);
        }
        // Put on the throne by a test, the ruler may lack the crown's title, which a challenge is for.
        var titles = Behavior("FeudalTitleBehavior");
        if (Call(titles, "GetRealmSovereignTitle", 1, new object?[] { realm }) == null)
            Call(titles, "TrySetKingdomTitleRuler", 4, new object?[] { realm, realm.RulingClan, true, "harness test" });
        ctx.Assert(Call(titles, "GetRealmSovereignTitle", 1, new object?[] { realm }) != null, $"{realm.StringId} has no crown");
        var grace = Get(Behavior("FactionManagerBehavior"), "_initialCivilWarGrace") as IDictionary;
        if (grace?.Contains(realm) == true) grace.Remove(realm);
        yield return ctx.Delay(TimeSpan.FromSeconds(3));
        var loyalty = Behavior("HereditaryLoyaltyBehavior");
        var line = ((IEnumerable)Call(loyalty, "GetLine", 1, new object?[] { realm })!).Cast<Hero>().ToList();
        ctx.Log($"{realm.StringId} under {ruler.StringId}; heirs: {string.Join(", ", line.Take(6).Select(h => h.StringId))}");
        ctx.Assert(line.Contains(hero), $"{hero.StringId} is no lawful heir of {realm.StringId}");
        ctx.Report("value", ruler.StringId);
    }

    /// <summary>Player: challenges their realm's ruler for the crown, as the button on the crown's title does.</summary>
    private static IEnumerable<StepWait?> Challenge(StepContext ctx)
    {
        var realm = Clan.PlayerClan?.Kingdom ?? throw new StepFailedException("the player has no realm");
        var title = Call(Behavior("FeudalTitleBehavior"), "GetRealmSovereignTitle", 1, new object?[] { realm }) ?? throw new StepFailedException($"{realm.StringId} has no crown");
        var said = Call(Behavior("SuccessionChallengeBehavior"), "StartPlayerChallenge", 1, new[] { title });
        ctx.Log($"challenge for {Get(title, "TitleId")}: {said} here");
        ctx.Report("value", Get(title, "TitleId") as string ?? "");
        yield break;
    }

    // ---- names -------------------------------------------------------------------------------------------------------

    /// <summary>How hero <c>heroId</c>'s name shows here: with a title before it (<c>titled</c> "yes") or without ("no").</summary>
    private static IEnumerable<StepWait?> ShownName(StepContext ctx)
    {
        var hero = HeroOf(ctx.Arg("heroId"));
        string Plain() => (string)FindType(Module + "Names")!.GetMethod("Plain", Any)!.Invoke(null, new object[] { hero })!;
        bool Titled() => hero.Name.ToString() != Plain();
        yield return ctx.Until(() => Titled() == (ctx.Arg("titled") == "yes"), $"'{hero.Name}' to show {(ctx.Arg("titled") == "yes" ? "a" : "no")} title", TimeSpan.FromSeconds(45));
        ctx.Log($"'{Plain()}' shows as '{hero.Name}'");
        ctx.Report("value", hero.Name.ToString());
    }

    // ---- treaty votes ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Server: Bellum charges a council's votes on a treaty, one by player <c>heroName</c>'s house and one by a lord's of
    /// their realm: the lord's house pays, and the player's, who cast no vote, doesn't.
    /// </summary>
    private static IEnumerable<StepWait?> TreatyCharge(StepContext ctx)
    {
        var mine = HeroNames.Single(ctx.Arg("heroName")).Clan;
        var lord = mine.Kingdom?.Clans.Where(c => c != mine && c != mine.Kingdom.RulingClan && !c.IsMinorFaction && !c.IsUnderMercenaryService && !FeudSteps.IsPlayerClan(c)).OrderByDescending(c => c.Influence).FirstOrDefault()
            ?? throw new StepFailedException("no lord beside the player");
        ChangeClanInfluenceAction.Apply(mine, 1000f);
        ChangeClanInfluenceAction.Apply(lord, 1000f);
        yield return null;
        var member = FindType("BellumCivile.TreatyCouncilMemberEvaluation")!;
        var made = member.GetConstructors(Any).First(c => c.GetParameters().Length == 7);
        var nay = Enum.Parse(made.GetParameters()[4].ParameterType, "Yay");
        var members = Array.CreateInstance(member, 2);
        for (var i = 0; i < 2; i++) members.SetValue(made.Invoke(new object?[] { i == 0 ? mine : lord, 1f, 1000f, 1f, nay, 50, null }), i);
        var council = FindType("BellumCivile.TreatyCouncilEvaluation")!;
        var of = council.GetConstructors(Any).First();
        var evaluation = of.Invoke(of.GetParameters().Select((p, i) => i == 5 ? members : i < 5 ? 10 : p.DefaultValue).ToArray());
        var councils = Array.CreateInstance(council, 1);
        councils.SetValue(evaluation, 0);
        var proposal = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(FindType("BellumCivile.TreatyProposalRecord")!);
        float before = mine.Influence, theirs = lord.Influence;
        FindType(B + "ForeignTreatyBehavior")!.GetMethod("SpendCouncilCommitments", Any)!.Invoke(null, new[] { proposal, councils });
        ctx.Log($"{mine.StringId}: {before:0} to {mine.Influence:0}; {lord.StringId}: {theirs:0} to {lord.Influence:0}");
        ctx.Assert(lord.Influence < theirs, "Bellum charged nobody: the test proves nothing");
        ctx.Assert(mine.Influence >= before, $"the player's house was charged {before - mine.Influence:0} influence for a vote they did not cast");
        ctx.Report("value", lord.StringId);
    }

    // ---- oaths and estates -------------------------------------------------------------------------------------------

    /// <summary>
    /// Server: player <c>heroName</c>'s house joins realm <c>kingdom</c>, or a lords' realm whose ruler has a village to give,
    /// as a vassal without land. Reports the realm (value) and its ruler.
    /// </summary>
    private static IEnumerable<StepWait?> JoinLandless(StepContext ctx)
    {
        var clan = HeroNames.Single(ctx.Arg("heroName")).Clan;
        var realm = RealmFor(ctx, clan);
        if (clan.Kingdom != realm) ChangeKingdomAction.ApplyByJoinToKingdom(clan, realm, default, false);
        yield return ctx.Until(() => clan.Kingdom == realm, $"{clan.StringId} to join {realm.StringId}", TimeSpan.FromSeconds(30));
        ctx.Assert(!clan.Settlements.Any(s => s.IsTown || s.IsCastle), $"{clan.StringId} has land");
        ctx.Report("value", realm.StringId);
        ctx.Report("ruler", realm.Leader.StringId);
    }

    private static Kingdom RealmFor(StepContext ctx, Clan clan) => ctx.HasArg("kingdom") ? KingdomById(ctx.Arg("kingdom")) ?? throw new StepFailedException($"no kingdom '{ctx.Arg("kingdom")}'")
        : Kingdom.All.Where(k => !k.IsEliminated && k.Leader != null && !k.Clans.Any(FeudSteps.IsPlayerClan)).OrderByDescending(k => k.RulingClan.Villages.Count).ThenBy(k => k.StringId).First();

    /// <summary>Player: finishes the oath to the realm lords' realm <c>bellum.joinLandless</c> picks, as the conversation does. Reports the realm (value).</summary>
    private static IEnumerable<StepWait?> Swear(StepContext ctx)
    {
        var realm = RealmFor(ctx, Clan.PlayerClan);
        var lordships = Behavior("LordshipBehavior");
        var complete = lordships.GetType().GetMethods(Any).First(m => m.Name == "CompleteVassalOath");
        var oath = Activator.CreateInstance(complete.GetParameters()[0].ParameterType, true)!;
        foreach (var (name, value) in new (string, object)[] { ("Recipient", Hero.MainHero), ("Ruler", realm.Leader), ("Realm", realm) }) oath.GetType().GetField(name, Any)!.SetValue(oath, value);
        complete.Invoke(lordships, new object?[] { oath, null });
        ctx.Report("value", realm.StringId);
        yield break;
    }

    /// <summary>Player: a ruler grants a village of theirs to hero <c>heroId</c>, another house's head, as the conversation does. Reports the village (value).</summary>
    private static IEnumerable<StepWait?> GiveEstate(StepContext ctx)
    {
        var hero = HeroOf(ctx.Arg("heroId"));
        var lordships = Behavior("LordshipBehavior");
        var offered = ((IEnumerable)Call(lordships, "LandlessVassalRecipients", 1, new object?[] { Clan.PlayerClan })!).Cast<Hero>().ToList();
        ctx.Assert(offered.Contains(hero), $"Bellum does not offer {hero.StringId}; it offers {string.Join(", ", offered.Select(h => h.StringId))}");
        foreach (var village in Clan.PlayerClan.Settlements.Where(s => s.IsVillage).OrderBy(s => s.StringId))
        {
            var may = new object?[] { village, hero, null };
            if (Call(lordships, "CanGrantFromPlayerHouse", 3, may) is not true) { ctx.Log($"{village.StringId}: {may[2]}"); continue; }
            Call(lordships, "TryGrantFromPlayerHouse", 3, new object?[] { village, hero, null });
            ctx.Report("value", village.StringId);
            yield break;
        }
        throw new StepFailedException("the player has no village to give");
    }

    // ---- reasons for a relation --------------------------------------------------------------------------------------

    /// <summary>Server: a lord of a realm thinks less of player <c>heroName</c>, with Bellum's own reason for it. Reports the lord (value).</summary>
    private static IEnumerable<StepWait?> Wrong(StepContext ctx)
    {
        var hero = HeroNames.Single(ctx.Arg("heroName"));
        var lord = Clan.All.Where(c => !c.IsEliminated && !c.IsMinorFaction && c.Kingdom != null && c.Leader != null && !FeudSteps.IsPlayerClan(c)).OrderBy(c => c.StringId).First().Leader;
        var apply = FindType("BellumCivile.RelationMemoryService")!.GetMethods(Any).First(m => m.Name == "ApplyChange" && m.GetParameters().Length == 8);
        apply.Invoke(null, new object?[] { lord, hero, -7, false, "harness_test_reason", 2f, apply.GetParameters()[6].DefaultValue is { } scope ? Enum.ToObject(apply.GetParameters()[6].ParameterType, scope) : null, null });
        ctx.Report("value", lord.StringId);
        yield break;
    }

    /// <summary>
    /// Bellum's record that lord <c>lord</c> has a reason (<c>source</c>) to think as they do of player <c>heroId</c> is here,
    /// as "value until day".
    /// </summary>
    private static IEnumerable<StepWait?> Reasons(StepContext ctx)
    {
        string? Read()
        {
            var record = ((IEnumerable)Get(Behavior("DynamicRelationBehavior"), "_relationMemories")!).Cast<object>().FirstOrDefault(r => Get(r, "SourceId") as string == "harness_test_reason"
                && new[] { Get(r, "FirstId"), Get(r, "SecondId") }.Contains(ctx.Arg("lord")) && new[] { Get(r, "FirstId"), Get(r, "SecondId") }.Contains(ctx.Arg("heroId")));
            return record == null ? null : $"{Get(record, "Value")} until {Get(record, "ExpiryDay"):0}";
        }
        yield return ctx.Until(() => Read() != null, "Bellum's reason to be here", TimeSpan.FromSeconds(45));
        ctx.Report("value", Read()!);
    }

    // ---- what a save brings back -------------------------------------------------------------------------------------

    /// <summary>
    /// Server: two lords of player <c>heroName</c>'s realm feud, and the player's house is on the claimant's side without
    /// having been asked, as in saves from before players were. Reports the feud (value).
    /// </summary>
    private static IEnumerable<StepWait?> Pledge(StepContext ctx)
    {
        var mine = HeroNames.Single(ctx.Arg("heroName")).Clan;
        var record = ((IEnumerable)Call(Behavior("ClaimFeudBehavior"), "GetActiveFeuds", 0, new object?[0])!).Cast<object>().FirstOrDefault(r => Get(r, "RecordId") as string == ctx.Arg("feud"))
            ?? throw new StepFailedException($"no feud '{ctx.Arg("feud")}'");
        record.GetType().GetField("_claimantSupporterIds", Any)!.SetValue(record, mine.StringId);
        ctx.Log($"{mine.StringId} is on {Get(record, "ClaimantClanId")}'s side against {Get(record, "HolderClanId")}: {Get(record, "State")}");
        ctx.Report("value", ctx.Arg("feud"));
        yield break;
    }

    /// <summary>Server: forgets which ids Bellum gave its realms, as a save from before the module kept them has none.</summary>
    private static IEnumerable<StepWait?> ForgetRealmIds(StepContext ctx)
    {
        var asked = FindType(Module + "RealmIds")!.GetField("Asked", Any)!.GetValue(null) as IDictionary ?? throw new StepFailedException("the module keeps no realm ids");
        ctx.Log($"{asked.Count} forgotten");
        ctx.Assert(asked.Count > 0, "there was none to forget: the test proves nothing");
        asked.Clear();
        ctx.Report("value", "0");
        yield break;
    }
}
