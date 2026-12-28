using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using ModderLords.Testing;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using static ModderLords.Tests.Bellum.Steps;

namespace ModderLords.Tests.Bellum;

/// <summary>Steps for a dead ruler's lands divided among heirs: the houses Bellum founds, which Coop gives ids of its own.</summary>
public static class SplitSteps
{
    private const string B = "BellumCivile.Behaviors.";

    public static void Register()
    {
        InGameTests.Register("bellum.splitHouse", StepSide.Server, SplitHouse);
        InGameTests.Register("bellum.newHouse", StepSide.Any, NewHouse);
        InGameTests.Register("bellum.plannedHouses", StepSide.Server, PlannedHouses);
    }

    private static object Behavior(string name) =>
        typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))!.MakeGenericMethod(FindType(B + name) ?? throw new StepFailedException("Bellum has no " + name)).Invoke(Campaign.Current, null)
        ?? throw new StepFailedException(name + " is not running");

    private static object? Get(object? o, string name) =>
        o?.GetType().GetProperty(name, Any)?.GetValue(o) ?? o?.GetType().GetField(name, Any)?.GetValue(o);

    /// <summary>
    /// Server: a ruler of a lords' realm at peace, with two or more grown heirs and as many towns and castles, dies.
    /// Reports value (the realm) and clan.
    /// </summary>
    private static IEnumerable<StepWait?> SplitHouse(StepContext ctx)
    {
        var laws = FindType("BellumCivile.SuccessionLawHelper")!;
        var lineOf = laws.GetMethods(Any).First(m => m.Name == "GetLegalSuccessionLine" && m.GetParameters().Length == 1);
        var blood = laws.GetMethods(Any).First(m => m.Name == "IsBloodRelative" && m.GetParameters().Length == 2);
        List<Hero> Heirs(Kingdom k) => ((IEnumerable)lineOf.Invoke(null, new object[] { k.RulingClan })!).Cast<Hero>()
            .Where(h => h != k.Leader && h.Clan == k.RulingClan && !h.IsChild && blood.Invoke(null, new object[] { h, k.Leader }) is true).ToList();
        var why = new List<string>();
        foreach (var realm in Kingdom.All.Where(k => !k.IsEliminated && k.Leader != null && !k.Clans.Any(FeudSteps.IsPlayerClan)).OrderBy(k => k.StringId))
        {
            var ruler = realm.Leader;
            why.Add($"{realm.StringId}: {Heirs(realm).Count} heirs, {ruler.Clan.Fiefs.Count} fiefs");
            if (Heirs(realm).Count < 2 || ruler.Clan.Fiefs.Count < 2 || ruler.PartyBelongedTo?.MapEvent != null || ruler.PartyBelongedTo?.SiegeEvent != null) continue;
            var clan = ruler.Clan;
            KillCharacterAction.ApplyByOldAge(ruler, false);
            yield return ctx.Until(() => ruler.IsDead, "the ruler to die", TimeSpan.FromSeconds(10));
            ctx.Log($"{ruler.StringId} of {clan.StringId}, {realm.StringId}, died; pending: {Pending(clan.StringId) != null}");
            ctx.Report("value", realm.StringId);
            ctx.Report("clan", clan.StringId);
            yield break;
        }
        throw new StepFailedException("no realm will do: " + string.Join("; ", why));
    }

    private static object? Pending(string clan) =>
        (Get(Behavior("PartitionSuccessionBehavior"), "_pendingPartitions") as IEnumerable)?.Cast<object>().FirstOrDefault(p => Get(p, "ParentClanId") as string == clan);

    /// <summary>
    /// The house Bellum founded for an heir (not in the campaign's own data) is known here by the id Bellum gave it.
    /// Reports value (its id) and leader.
    /// </summary>
    private static IEnumerable<StepWait?> NewHouse(StepContext ctx)
    {
        var of = FindType("BellumCivileCoopCompat.RealmIds")!.GetMethod("Of", Any)!;
        Clan? house = null;
        string Asked(Clan c) => of.Invoke(null, new object[] { "house:" + c.StringId }) as string ?? "";
        yield return ctx.Until(() => (house = Clan.All.FirstOrDefault(c => !c.IsEliminated && Asked(c).StartsWith("bc_partition_") && (!ctx.HasArg("expect") || c.StringId == ctx.Arg("expect")))) != null,
            "a house Bellum founded for an heir", TimeSpan.FromSeconds(30));
        ctx.Log($"{house!.StringId} is Bellum's {Asked(house)}, led by {house.Leader?.StringId} in {house.Kingdom?.StringId}, {house.Fiefs.Count} fiefs");
        ctx.Assert(house.Leader?.IsAlive == true, "it has no head");
        ctx.Report("value", house.StringId);
        ctx.Report("leader", house.Leader!.StringId);
    }

    /// <summary>
    /// Server: every house Bellum planned under an id of its own and then founded is the one its records name. At least
    /// <c>min</c> of them. Reports how many (value).
    /// </summary>
    private static IEnumerable<StepWait?> PlannedHouses(StepContext ctx)
    {
        var count = 0;
        foreach (var record in (Get(Behavior("CrownAccessionBehavior"), "_accessions") as IEnumerable ?? new object[0]).Cast<object>())
        {
            if (Get(record, "Cadet") is not Clan cadet) continue;
            ctx.Log($"planned {Get(record, "CadetId")}, founded {cadet.StringId}");
            ctx.Assert(Get(record, "CadetId") as string == cadet.StringId, $"Bellum's record names {Get(record, "CadetId")}, the house is {cadet.StringId}");
            count++;
        }
        ctx.Assert(count >= ctx.ArgInt("min", 0), $"{count} planned houses were founded");
        ctx.Report("value", count);
        yield break;
    }
}
