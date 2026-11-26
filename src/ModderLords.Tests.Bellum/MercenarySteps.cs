using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ModderLords.Testing;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.Core;
using static ModderLords.Tests.Bellum.Steps;

namespace ModderLords.Tests.Bellum;

/// <summary>
/// Steps for Bellum's family mercenary departures (stage 4d, DynamicMercenaryBandBehavior): a relative of the player's
/// house who means to leave for a mercenary company, and whether they left.
/// </summary>
public static class MercenarySteps
{
    private const string Behaviour = "BellumCivile.Behaviors.DynamicMercenaryBandBehavior";

    public static void Register()
    {
        InGameTests.Register("bellum.addKin", StepSide.Server, AddKin);
        InGameTests.Register("bellum.mercenaryDeparture", StepSide.Server, MercenaryDeparture);
        InGameTests.Register("bellum.departurePending", StepSide.Any, DeparturePending);
        InGameTests.Register("bellum.leftHouse", StepSide.Any, LeftHouse);
    }

    private static object Bands() =>
        (FindType(Behaviour) is { } type ? typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))!.MakeGenericMethod(type).Invoke(Campaign.Current, null) : null)
        ?? throw new StepFailedException("Bellum's mercenary bands are not running");

    private static IEnumerable<object> Intents() =>
        (Bands().GetType().GetField("_playerDepartureIntents", Any)?.GetValue(Bands()) as IEnumerable)?.Cast<object>().Where(i => i != null) ?? Enumerable.Empty<object>();

    private static string HeroIdOf(object intent) => intent.GetType().GetProperty("HeroId", Any)?.GetValue(intent) as string ?? "";

    /// <summary>
    /// Server: a new adult lord of player <c>heroName</c>'s house and culture (from the culture's lord templates), riding in
    /// the player's party, as a grown child or sibling would. Reports value (their id) and name.
    /// </summary>
    private static IEnumerable<StepWait?> AddKin(StepContext ctx)
    {
        var player = HeroNames.Single(ctx.Arg("heroName"));
        var clan = player.Clan ?? throw new StepFailedException("the player has no house");
        var party = player.PartyBelongedTo ?? throw new StepFailedException("the player has no party");
        var culture = clan.Culture ?? player.Culture;
        var template = culture.LordTemplates?.FirstOrDefault()
            ?? CharacterObject.All.FirstOrDefault(c => c.Culture == culture && c.Occupation == Occupation.Lord && c.IsTemplate)
            ?? throw new StepFailedException($"{culture.StringId} has no lord template");
        var hero = HeroCreator.CreateSpecialHero(template, clan.HomeSettlement, clan, null, ctx.ArgInt("age", 28));
        hero.ChangeState(Hero.CharacterStates.Active);
        AddHeroToPartyAction.Apply(hero, party);
        yield return ctx.Until(() => hero.PartyBelongedTo == party && hero.Clan == clan, $"{hero.StringId} to ride with {party.StringId}", Sync);
        ctx.Log($"{hero.StringId} \"{hero.Name}\" ({hero.Age:0}, {hero.Occupation}) of {clan.StringId} in {party.StringId}");
        ctx.Report("value", hero.StringId);
        ctx.Report("name", hero.Name.ToString());
    }

    /// <summary>
    /// Server: hero <c>heroId</c> means to leave the player's house for a mercenary company, as Bellum queues it for the
    /// player (a DynamicMercenaryDepartureIntent), with obedience roll <c>roll</c> (0 to 1; under Bellum's chance, they obey
    /// when asked or told to stay).
    /// </summary>
    private static IEnumerable<StepWait?> MercenaryDeparture(StepContext ctx)
    {
        var id = ctx.Arg("heroId");
        var type = FindType("BellumCivile.DynamicMercenaryDepartureIntent") ?? throw new StepFailedException("Bellum has no DynamicMercenaryDepartureIntent");
        var roll = float.Parse(ctx.Arg("roll", "0.5"), CultureInfo.InvariantCulture);
        var intent = Activator.CreateInstance(type, id, CampaignTime.Now, roll);
        var list = Bands().GetType().GetField("_playerDepartureIntents", Any)?.GetValue(Bands()) as IList ?? throw new StepFailedException("Bellum has no departures list");
        list.Add(intent);
        ctx.Log($"{id} means to leave (roll {roll})");
        yield break;
    }

    /// <summary>Either side: whether a departure of hero <c>heroId</c> awaits the player ("yes" or "no"), waited for to be <c>expect</c>.</summary>
    private static IEnumerable<StepWait?> DeparturePending(StepContext ctx)
    {
        var id = ctx.Arg("heroId");
        string Read() => Intents().Any(i => HeroIdOf(i) == id) ? "yes" : "no";
        if (ctx.HasArg("expect"))
            yield return ctx.Until(() => Read() == ctx.Arg("expect"), $"{id}'s departure pending: {ctx.Arg("expect")}", Sync);
        ctx.Assert(!ctx.HasArg("expect") || Read() == ctx.Arg("expect"), $"{id}'s departure pending: {Read()}");
        ctx.Report("value", Read());
    }

    /// <summary>
    /// Either side: whether hero <c>heroId</c> has left player <c>heroName</c>'s house ("left" or "stayed"), waited for to be
    /// <c>expect</c>. Reports value and clan (the house they are of).
    /// </summary>
    private static IEnumerable<StepWait?> LeftHouse(StepContext ctx)
    {
        var player = HeroNames.Single(ctx.Arg("heroName"));
        var hero = Hero.FindFirst(h => h.StringId == ctx.Arg("heroId")) ?? throw new StepFailedException($"no hero '{ctx.Arg("heroId")}'");
        string Read() => hero.Clan == player.Clan ? "stayed" : "left";
        if (ctx.HasArg("expect"))
            yield return ctx.Until(() => Read() == ctx.Arg("expect"), $"{hero.StringId} {ctx.Arg("expect")}", Sync);
        ctx.Assert(!ctx.HasArg("expect") || Read() == ctx.Arg("expect"), $"{hero.StringId} is of {hero.Clan?.StringId} (mercenary {hero.Clan?.IsClanTypeMercenary})");
        ctx.Report("value", Read());
        ctx.Report("clan", hero.Clan?.StringId ?? "");
    }
}
