using System;
using System.Collections.Generic;
using System.Linq;
using ModderLords.Testing;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Editor;
using Retinues.Editor.MVC.Pages.Equipment.Controllers;
using Retinues.Editor.MVC.Shared.Controllers;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace ModderLords.Tests.Retinues;

/// <summary>
/// Steps for editor actions that depend on something only the player's game knows: a warning shown once, preview mode,
/// a cancelled pop-up, whose clan the editor shows.
/// </summary>
public static partial class Steps
{
    private static void RegisterLocalState()
    {
        InGameTests.Register("retinues.decreaseSkill", StepSide.Client, DecreaseSkill);
        InGameTests.Register("retinues.skillValue", StepSide.Any, SkillValue);
        InGameTests.Register("retinues.previewEdit", StepSide.Client, PreviewEdit);
        InGameTests.Register("retinues.gate", StepSide.Client, GateStep);
        InGameTests.Register("retinues.dropCivilianSets", StepSide.Server, DropCivilianSets);
        InGameTests.Register("retinues.createFirstCivilian", StepSide.Client, CreateFirstCivilian);
    }

    private static IEnumerable<StepWait?> Hold(int seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until) yield return null;
    }

    /// <summary>
    /// Player, with training taking time: lowers a troop's highest skill in one open editor. The first click asks
    /// "Decrease Skill" and is answered with Cancel, which must change nothing; the warning shows once, so the second
    /// click lowers the skill by a point without asking. Reports the <c>skill</c> and its new <c>value</c>.
    /// </summary>
    private static IEnumerable<StepWait?> DecreaseSkill(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var action = Action("SkillDecrease");
        var skill = troop.Skills.ToList().Where(s => !troop.Skills.IsStaged(s.Item1))
            .OrderByDescending(s => s.Item2).ThenBy(s => s.Item1.StringId, StringComparer.Ordinal).First().Item1;
        var before = troop.Skills.Get(skill);
        var popups = new PopupWatch();
        var selection = Select(troop);
        try
        {
            ctx.Assert(action.Execute(skill), $"the editor refuses to lower {skill.StringId} ({before}): {action.Reason(skill)}");
            yield return ctx.Until(() => popups.Any, "the Decrease Skill warning", TimeSpan.FromSeconds(10));
            var popup = popups.Take();
            foreach (var wait in UntilShown(ctx, popup)) yield return wait;
            Answer(popup, "n");
            foreach (var wait in Hold(3)) yield return wait;
            ctx.Assert(troop.Skills.Get(skill) == before, $"cancelling the warning changed {skill.StringId} from {before} to {troop.Skills.Get(skill)}");

            ctx.Assert(action.Execute(skill), $"the second click did not run: {action.Reason(skill)}");
            foreach (var wait in Hold(1)) yield return wait;
            ctx.Assert(!popups.Any, "the warning was shown again in the same editor");
            foreach (var wait in Hold(6)) yield return wait;
            ctx.Assert(troop.Skills.Get(skill) == before - 1, $"{skill.StringId} is {troop.Skills.Get(skill)} after one click past the warning, expected {before - 1}");
        }
        finally
        {
            popups.Dispose();
            selection.Dispose();
        }
        ctx.Report("skill", skill.StringId);
        ctx.Report("before", before);
        ctx.Report("value", before - 1);
    }

    /// <summary>Any: one skill (<c>skill</c>) of a troop, timed training included; with <c>expected</c> it waits for that.</summary>
    private static IEnumerable<StepWait?> SkillValue(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var skill = SkillArg(ctx);
        if (ctx.HasArg("expected"))
        {
            var expected = ctx.ArgInt("expected");
            yield return ctx.Until(() => troop.Skills.Get(skill) == expected, $"{troop.StringId}'s {skill.StringId} to be {expected} (now {troop.Skills.Get(skill)})", Sync);
        }
        ctx.Report("value", troop.Skills.Get(skill));
    }

    /// <summary>
    /// Player: in preview mode, empties a slot (<c>slot</c>, which must hold an item) and puts another item in it. Only
    /// the preview may change: the troop must read the same during it and 6 seconds after.
    /// </summary>
    private static IEnumerable<StepWait?> PreviewEdit(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var slot = SlotArg(ctx);
        yield return ctx.Settled(() => Canonical(troop.SerializeAll()), $"{troop.StringId}'s saved attributes");
        var before = Canonical(troop.SerializeAll());
        var selection = Select(troop, slot);
        try
        {
            ctx.Assert(Action("SetPreviewMode").Execute(true) && PreviewController.Enabled, "preview mode did not turn on");
            var worn = PreviewController.GetItem(slot);
            ctx.Assert(worn != null, $"{troop.StringId}'s {slot} is empty; equip it first");
            ctx.Assert(Action("UnequipItem").Execute(slot), $"unequipping {worn!.StringId} in the preview did not run");
            ctx.Assert(PreviewController.GetItem(slot) == null, $"the preview still shows {PreviewController.GetItem(slot)?.StringId}");
            var equip = Action("EquipItem");
            var item = MBObjectManager.Instance.GetObjectTypeList<ItemObject>()
                .Where(i => i.Value > 0 && i.StringId != worn.StringId && Equipment.IsItemFitsToSlot(slot, i))
                .OrderBy(i => i.Value).ThenBy(i => i.StringId, StringComparer.Ordinal)
                .Select(i => global::Retinues.Domain.Equipments.Wrappers.WItem.Get(i))
                .FirstOrDefault(w => w != null && equip.Reason(w) == null) ?? throw new StepFailedException($"no other item to preview in {slot}");
            ctx.Assert(equip.Execute(item), $"previewing {item.StringId} did not run");
            ctx.Assert(PreviewController.GetItem(slot)?.StringId == item.StringId, $"the preview does not show {item.StringId}");
            ctx.Log($"previewed {item.StringId} over {worn.StringId} in {slot}");
            foreach (var wait in Hold(6)) yield return wait;
        }
        finally
        {
            PreviewController.DisablePreview();
            selection.Dispose();
        }
        ctx.Assert(Canonical(troop.SerializeAll()) == before, $"previewing changed {troop.StringId} itself");
        ctx.Report("value", "unchanged");
    }

    /// <summary>
    /// Player, in Coop: with the editor on a clan someone else leads, each of <c>open</c> (actions that change only this
    /// game's view, comma-separated) must stay available and each of <c>closed</c> (edits) must be greyed out.
    /// </summary>
    private static IEnumerable<StepWait?> GateStep(StepContext ctx)
    {
        var gate = ControllerActions.Gate ?? throw new StepFailedException("no co-op gate on this game");
        var troop = TroopArg(ctx);
        var other = WClan.All.FirstOrDefault(c => c?.Base != null && !c.Base.IsEliminated && c.Base.Leader != null
            && c.Base.Leader != TaleWorlds.CampaignSystem.Hero.MainHero) ?? throw new StepFailedException("no other clan");
        EditorState.Reset(EditorLaunchArgs.Player(other, troop));
        try
        {
            ctx.Assert(EditorState.Instance.Faction?.StringId == other.StringId, $"the editor shows {EditorState.Instance.Faction?.StringId}, not {other.StringId}");
            string? Blocked(string name) => gate(new ControllerAction<bool>(name))?.ToString();
            var wrong = new List<string>();
            foreach (var name in ctx.Arg("open").Split(','))
                if (Blocked(name.Trim()) is { } why) wrong.Add($"{name.Trim()} is greyed out ({why})");
            foreach (var name in ctx.Arg("closed").Split(','))
                if (Blocked(name.Trim()) == null) wrong.Add($"{name.Trim()} is not greyed out");
            ctx.Assert(wrong.Count == 0, string.Join("; ", wrong));
        }
        finally
        {
            EditorState.ClearInstance();
        }
        ctx.Report("value", "ok");
        yield break;
    }

    /// <summary>Server: takes every civilian set from a troop, so the editor offers to create its first one.</summary>
    private static IEnumerable<StepWait?> DropCivilianSets(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        foreach (var set in troop.Equipments.Where(e => e != null && e.IsCivilian).ToList())
            troop.EquipmentRoster.Remove(set);
        ctx.Assert(CivilianSets(troop) == 0, $"{troop.StringId} still has {CivilianSets(troop)} civilian set(s)");
        if (Coop.InSession && WClan.Get(HeroArg(ctx).Clan) is { } clan)
            global::Retinues.Compatibility.Coop.CoopSnapshots.MarkChanged(clan);
        ctx.Report("value", CivilianSets(troop));
        yield break;
    }

    /// <summary>
    /// Player: switches a troop with no civilian set to its civilian sets, as the editor's Battle/Civilian button does,
    /// and accepts the offer to create one. It must still be there 6 seconds later.
    /// </summary>
    private static IEnumerable<StepWait?> CreateFirstCivilian(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        yield return ctx.Until(() => CivilianSets(troop) == 0, $"{troop.StringId} to have no civilian set here", Sync);
        var popups = new PopupWatch();
        var selection = Select(troop);
        try
        {
            EquipmentController.SelectFirstOrPromptCreate(true, e => EditorState.Instance.Equipment = e, true);
            yield return ctx.Until(() => popups.Any, "the No Civilian Equipments pop-up", TimeSpan.FromSeconds(10));
            var popup = popups.Take();
            foreach (var wait in UntilShown(ctx, popup)) yield return wait;
            Answer(popup, "y");
            foreach (var wait in Hold(6)) yield return wait;
        }
        finally
        {
            popups.Dispose();
            selection.Dispose();
        }
        ctx.Assert(CivilianSets(troop) == 1, $"{troop.StringId} has {CivilianSets(troop)} civilian sets, expected 1");
        ctx.Report("value", 1);
    }

    private static int CivilianSets(WCharacter troop) => troop.Equipments.Count(e => e != null && e.IsCivilian);
}
