using System;
using System.Collections.Generic;
using System.Linq;
using ModderLords.Testing;
using Retinues.Domain.Characters.Helpers;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Editor.MVC.Shared.Services.Appearance;

namespace ModderLords.Tests.Retinues;

/// <summary>Steps for the parts of Retinues that need other content: species mods and War Sails.</summary>
public static partial class Steps
{
    private static void RegisterCompat()
    {
        InGameTests.Register("retinues.canRender", StepSide.Any, CanRender);
        InGameTests.Register("retinues.pickSpeciesCulture", StepSide.Client, PickSpeciesCulture);
        InGameTests.Register("retinues.pickSpecies", StepSide.Client, PickSpecies);
        InGameTests.Register("retinues.isMariner", StepSide.Any, IsMariner);
    }

    /// <summary>
    /// Any: asks Retinues' appearance check about every culture, gender and species that has a troop to model it on.
    /// All must pass: on the co-op server a "no" refuses the player's gender, culture and species edits. Reports how
    /// many species the game has (<c>species</c>) and how many looks were checked (<c>value</c>).
    /// </summary>
    private static IEnumerable<StepWait?> CanRender(StepContext ctx)
    {
        var looks = WCulture.All.Where(c => c != null)
            .SelectMany(c => c.Troops.Where(t => t != null && !t.IsHero).Select(t => (Culture: c, t.IsFemale, t.Race)))
            .Distinct().ToList();
        var refused = looks.Where(l => !AppearanceGuard.CanRender(l.Culture, l.IsFemale, l.Race))
            .Select(l => $"{l.Culture.StringId}/{(l.IsFemale ? "female" : "male")}/{RaceHelper.GetRaceName(l.Race)}").ToList();
        ctx.Report("species", RaceHelper.GetRaceCount());
        ctx.Report("value", looks.Count);
        ctx.Assert(looks.Count > 0, "no culture has a troop to check");
        ctx.Assert(refused.Count == 0, $"{refused.Count} of {looks.Count} looks refused: {string.Join(", ", refused.Take(20))}");
        yield break;
    }

    /// <summary>
    /// Player: finds a culture, other than the troop's own, whose troops of the troop's gender have several species.
    /// Reports the answer that picks it in the editor's culture list as <c>value</c> ("s:index").
    /// </summary>
    private static IEnumerable<StepWait?> PickSpeciesCulture(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        // The culture list leaves out cultures with no banner or name, so its indexes are counted the same way.
        var listed = WCulture.All.Where(c => c?.ImageIdentifier != null && c.Name != null).ToList();
        var index = listed.FindIndex(c => c != troop.Culture && Species(c, troop.IsFemale).Count > 1);
        ctx.Assert(index >= 0, $"no culture has several species among its {(troop.IsFemale ? "female" : "male")} troops: "
            + string.Join("; ", listed.Select(c => $"{c.StringId}={Species(c, troop.IsFemale).Count}")));
        ctx.Log($"culture {listed[index].StringId}: {string.Join(", ", Species(listed[index], troop.IsFemale).Select(RaceHelper.GetRaceName))}");
        ctx.Report("culture", listed[index].StringId);
        ctx.Report("value", "s:" + index);
        yield break;
    }

    /// <summary>
    /// Player: another species the editor offers for the troop's culture and gender. Reports the answer that picks it
    /// in the species list as <c>value</c> ("s:index").
    /// </summary>
    private static IEnumerable<StepWait?> PickSpecies(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var other = Species(troop.Culture, troop.IsFemale).Where(r => r != troop.Race).ToList();
        ctx.Assert(other.Count > 0, $"no other species for {troop.StringId} ({troop.Culture?.StringId}, {RaceHelper.GetRaceName(troop.Race)})");
        ctx.Log($"{RaceHelper.GetRaceName(troop.Race)} -> {RaceHelper.GetRaceName(other[0])}");
        // The species list shows every species in order, so a species' number is its index.
        ctx.Report("value", "s:" + other[0]);
        yield break;
    }

    private static List<int> Species(WCulture culture, bool female) =>
        RaceHelper.GetValidRacesFor(culture, female)
            .Where(r => RaceHelper.IsRaceModelValid(r) && RaceHelper.HasTemplateForRace(culture, female, r)
                && AppearanceGuard.CanRender(culture, female, r)).ToList();

    /// <summary>
    /// Any: whether the game itself (not only Retinues' own record) has a troop as a mariner, waiting for
    /// <c>expected</c> ("true" or "false").
    /// </summary>
    private static IEnumerable<StepWait?> IsMariner(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var expected = ctx.Arg("expected") == "true";
        yield return ctx.Until(() => troop.Base.IsMariner == expected, $"{troop.StringId} to be {(expected ? "" : "no ")}mariner in the game", Sync);
        ctx.Report("value", troop.Base.IsMariner ? "true" : "false");
    }
}
