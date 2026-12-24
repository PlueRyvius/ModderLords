using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Helpers;
using ModderLords.Testing;
using Retinues.Behaviors.Doctrines;
using Retinues.Behaviors.Doctrines.Definitions;
using Retinues.Behaviors.Experience;
using Retinues.Behaviors.Presets;
using Retinues.Behaviors.Retinues;
using Retinues.Domain;
using Retinues.Domain.Characters.Helpers;
using Retinues.Domain.Characters.Services.Skills;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Equipments.Services.Random;
using Retinues.Domain.Equipments.Wrappers;
using Retinues.Domain.Factions;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Editor;
using Retinues.Editor.MVC.Pages.Library.Controllers;
using Retinues.Editor.MVC.Pages.Library.Services;
using Retinues.Editor.MVC.Shared.Controllers;
using Retinues.Exports;
using Retinues.Settings;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Inventory;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace ModderLords.Tests.Retinues;

/// <summary>
/// Steps for Retinues 2.0 (bolaft's rewrite, upstream branch <c>unstable</c>) and its Coop port (fork branch
/// <c>coop-2.0</c>). In 2.0 a clan's and a kingdom's troops are attributes of <see cref="WClan"/> and
/// <see cref="WKingdom"/>, and every editor edit is a named <see cref="ControllerAction{TArg}"/>. A step makes an edit
/// the way the co-op server runs a player's: it selects the faction and troop in a Player-mode
/// <see cref="EditorState"/>, runs <c>ControllerActions.Find(name).Execute(arg)</c>, and answers the pop-ups the action
/// opens as the player would. On a co-op player's game that is the player's own path: Retinues' relay records the
/// answers and sends the action to the server, which runs it as that player and sends the troops back.
///
/// Troops are passed by StringId: the server and the player's game use the same troop ids (stubs the server
/// allocates). The Coop parts of Retinues (only the fork has them) are reached by reflection, so this DLL also loads
/// against upstream 2.0.
/// </summary>
public static partial class Steps
{
    private static readonly TimeSpan Sync = TimeSpan.FromSeconds(30);

    public static void Register()
    {
        InGameTests.Register("Retinues.health", StepSide.Any, Health);
        InGameTests.Register("retinues.ready", StepSide.Client, Ready);
        InGameTests.Register("retinues.preset", StepSide.Any, Preset);
        InGameTests.Register("retinues.setOption", StepSide.Any, SetOption);
        InGameTests.Register("retinues.option", StepSide.Any, OptionStep);
        InGameTests.Register("retinues.presetSelected", StepSide.Any, PresetSelected);
        InGameTests.Register("retinues.applyPreset", StepSide.Client, ApplyPreset);
        InGameTests.Register("retinues.giveFief", StepSide.Server, GiveFief);
        InGameTests.Register("retinues.ensureTroops", StepSide.Client, EnsureTroops);
        InGameTests.Register("retinues.troop", StepSide.Any, Troop);
        InGameTests.Register("retinues.troopBase", StepSide.Any, TroopBase);
        InGameTests.Register("retinues.clanRetinues", StepSide.Any, ClanRetinues);
        InGameTests.Register("retinues.editorScreen", StepSide.Client, EditorScreen);
        InGameTests.Register("retinues.action", StepSide.Client, ActionStep);
        InGameTests.Register("retinues.rename", StepSide.Client, Rename);
        InGameTests.Register("retinues.giveSkillPoints", StepSide.Server, GiveSkillPoints);
        InGameTests.Register("retinues.maxSkills", StepSide.Server, MaxSkills);
        InGameTests.Register("retinues.skillUp", StepSide.Client, SkillUp);
        InGameTests.Register("retinues.skillBurst", StepSide.Client, SkillBurst);
        InGameTests.Register("retinues.sharedPool", StepSide.Any, SharedPool);
        InGameTests.Register("retinues.earnSkillPoint", StepSide.Server, EarnSkillPoint);
        InGameTests.Register("retinues.equip", StepSide.Client, Equip);
        InGameTests.Register("retinues.unequip", StepSide.Client, Unequip);
        InGameTests.Register("retinues.toggleGender", StepSide.Client, ToggleGender);
        InGameTests.Register("retinues.createSet", StepSide.Client, CreateSet);
        InGameTests.Register("retinues.deleteSet", StepSide.Client, DeleteSet);
        InGameTests.Register("retinues.addUpgrade", StepSide.Client, AddUpgrade);
        InGameTests.Register("retinues.remove", StepSide.Client, Remove);
        InGameTests.Register("retinues.lockedItem", StepSide.Server, LockedItem);
        InGameTests.Register("retinues.unlock", StepSide.Server, Unlock);
        InGameTests.Register("retinues.isUnlocked", StepSide.Any, IsUnlocked);
        InGameTests.Register("retinues.starterItems", StepSide.Any, StarterItems);
        InGameTests.Register("retinues.stock", StepSide.Any, StockStep);
        InGameTests.Register("retinues.discard", StepSide.Client, Discard);
        InGameTests.Register("retinues.toTown", StepSide.Server, ToTown);
        InGameTests.Register("retinues.openRecruit", StepSide.Client, OpenRecruit);
        InGameTests.Register("retinues.volunteers", StepSide.Any, Volunteers);
        InGameTests.Register("retinues.recruit", StepSide.Client, Recruit);
        InGameTests.Register("retinues.troopKind", StepSide.Any, TroopKind);
        InGameTests.Register("retinues.cultureTroop", StepSide.Any, CultureTroop);
        InGameTests.Register("retinues.upgradeNamed", StepSide.Any, UpgradeNamed);
        InGameTests.Register("retinues.serialize", StepSide.Any, Serialize);
        InGameTests.Register("retinues.clanTroops", StepSide.Any, ClanTroops);
        InGameTests.Register("retinues.isActiveStub", StepSide.Any, IsActiveStub);
        InGameTests.Register("retinues.mountRequirements", StepSide.Any, MountRequirements);
        InGameTests.Register("retinues.snapshotCost", StepSide.Any, SnapshotCost);
        InGameTests.Register("retinues.holdSnapshots", StepSide.Server, HoldSnapshots);
        InGameTests.Register("retinues.watchBroadcasts", StepSide.Server, WatchBroadcasts);
        InGameTests.Register("retinues.applyCost", StepSide.Client, ApplyCost);
        InGameTests.Register("retinues.removeOnServer", StepSide.Server, RemoveOnServer);
        InGameTests.Register("retinues.aiClanRetinues", StepSide.Server, AIClanRetinues);
        InGameTests.Register("retinues.renameOnServer", StepSide.Server, RenameOnServer);
        InGameTests.Register("retinues.allCustomTroops", StepSide.Any, AllCustomTroops);
        InGameTests.Register("retinues.joinKingdom", StepSide.Server, JoinKingdom);
        InGameTests.Register("retinues.prisonBreakEnd", StepSide.Client, PrisonBreakEnd);
        InGameTests.Register("retinues.lockVassalRewards", StepSide.Server, LockVassalRewards);
        InGameTests.Register("retinues.revealVassalSecrets", StepSide.Client, RevealVassalSecrets);
        InGameTests.Register("retinues.doctrine", StepSide.Any, DoctrineStep);
        InGameTests.Register("retinues.acquireDoctrine", StepSide.Client, AcquireDoctrine);
        InGameTests.Register("retinues.feat", StepSide.Any, FeatStep);
        InGameTests.Register("retinues.dailyTick", StepSide.Server, DailyTick);
        InGameTests.Register("retinues.ownTests", StepSide.Any, OwnTests);
        InGameTests.Register("retinues.importTroop", StepSide.Client, ImportTroop);
        InGameTests.Register("retinues.noErrors", StepSide.Any, NoErrors);
        InGameTests.Register("retinues.addProgress", StepSide.Server, AddProgress);
        InGameTests.Register("retinues.popup", StepSide.Client, Popup);
        InGameTests.Register("retinues.conversion", StepSide.Any, Conversion);
        InGameTests.Register("retinues.addTroops", StepSide.Server, AddTroops);
        InGameTests.Register("retinues.partyCount", StepSide.Any, PartyCount);
        InGameTests.Register("retinues.convert", StepSide.Client, ConvertTroops);
        InGameTests.Register("retinues.heroLeadership", StepSide.Any, HeroLeadership);
        InGameTests.Register("retinues.partyXp", StepSide.Any, PartyXp);
        InGameTests.Register("retinues.skillPointXp", StepSide.Any, SkillPointXp);
        InGameTests.Register("retinues.dailyTickParty", StepSide.Server, DailyTickParty);
        InGameTests.Register("retinues.canGainXp", StepSide.Any, CanGainXp);
        InGameTests.Register("retinues.sharedState", StepSide.Any, SharedState);
        InGameTests.Register("retinues.playerParty", StepSide.Any, PlayerPartyStep);
        InGameTests.Register("retinues.makeCaptain", StepSide.Client, MakeCaptain);
        InGameTests.Register("retinues.captain", StepSide.Any, Captain);
        InGameTests.Register("retinues.edit", StepSide.Client, Edit);
        InGameTests.Register("retinues.staysLocal", StepSide.Client, StaysLocal);
        InGameTests.Register("retinues.staged", StepSide.Any, Staged);
        RegisterLocalState();
        RegisterBattle();
        RegisterItems();
        RegisterParties();
        RegisterKingdom();
        RegisterCompat();
    }

    // ---- health, session and settings ----------------------------------------------------------------------

    /// <summary>
    /// Retinues' own health, compared across sides by the core suite's mods.health: its version. Also notes where its
    /// log ends, so retinues.noErrors reads only what this run wrote.
    /// </summary>
    private static IEnumerable<StepWait?> Health(StepContext ctx)
    {
        var assembly = typeof(Player).Assembly;
        ctx.State["retinues.logStart"] = File.Exists(LogFile) ? new FileInfo(LogFile).Length : 0L;
        ctx.Log($"co-op support: {Coop.HasSupport}, session: {Coop.InSession}, player's game: {Coop.IsClient}, log: {LogFile}");
        ctx.Report("value", assembly.GetName().Version?.ToString());
        yield break;
    }

    /// <summary>Player: in Coop, waits until the server has accepted this game's Retinues (its hello); in single player, passes.</summary>
    private static IEnumerable<StepWait?> Ready(StepContext ctx)
    {
        if (!Coop.InSession)
        {
            ctx.Log("no co-op session");
            yield break;
        }
        ctx.Assert(Coop.HasSupport, "this Retinues has no Coop support (global::Retinues.Compatibility.Coop.CoopBridge is missing)");
        yield return ctx.Until(() => Coop.Ready, "the server to accept this game's Retinues", Sync);
    }

    /// <summary>
    /// Picks a settings preset for the campaign (<c>preset</c>: Default, Freeform or Realistic; Default if left out),
    /// as the "Welcome to Retinues" prompt does on a new game. Retinues makes no troops until a preset is picked. With
    /// the prompt on screen, the step answers it as the player's button does; without one (a co-op server or a co-op
    /// player's game, which show none), it applies the preset the same way and says so in <c>how</c>. On a co-op server whose Retinues has host
    /// presets (fork PR #32) it picks nothing: that server keeps the host's settings itself, and the step waits for it
    /// (<c>how</c> "kept").
    /// </summary>
    private static IEnumerable<StepWait?> Preset(StepContext ctx)
    {
        yield return ctx.Until(() => Campaign.Current != null, "the campaign");
        // A co-op server whose Retinues has host presets (fork PR #32) answers the welcome prompt itself, keeping the
        // host's settings: the step leaves that to it and only waits for it, so every suite runs as a host's server does.
        if (Coop.InSession && !Coop.IsClient && typeof(Configuration).Assembly.GetType("Retinues.Settings.HostPresets", false) != null)
        {
            yield return ctx.Until(() => PresetSelectionBehavior.IsPresetSelected, "the co-op server to keep the host's settings by itself (no preset picked)", TimeSpan.FromSeconds(30));
            ctx.Log("the co-op server picked its settings itself (host presets): the step applies nothing");
            ctx.Report("how", "kept");
            ctx.Report("value", "kept");
            yield break;
        }
        var name = ctx.Arg("preset", "Default");
        var preset = (SettingsPreset)Enum.Parse(typeof(SettingsPreset), name);
        // A new game shows the prompt once on the world map; give it a moment to show.
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(Coop.InSession ? 1 : 10);
        while (!PresetPrompt.IsOpen && !PresetSelectionBehavior.IsPresetSelected && DateTime.UtcNow < until) yield return null;
        var shown = PresetPrompt.IsOpen;
        var behavior = Campaign.Current.GetCampaignBehavior<PresetSelectionBehavior>()
            ?? throw new StepFailedException("Retinues' PresetSelectionBehavior is not in this campaign");
        var apply = typeof(PresetSelectionBehavior).GetMethod("Apply", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(SettingsPreset) }, null)
            ?? throw new StepFailedException("this Retinues has no PresetSelectionBehavior.Apply(SettingsPreset)");
        // The prompt's button runs this choice's callback, then closes the prompt.
        apply.Invoke(behavior, new object[] { preset });
        if (shown) PresetPrompt.Close();
        ctx.Assert(PresetSelectionBehavior.IsPresetSelected, $"no preset is selected after applying {preset}");
        // Applying a preset unlocks the troops it allows at once (the option change runs Retinues' troop unlocker).
        yield return ctx.Delay(TimeSpan.FromSeconds(1));
        ctx.Log(shown ? $"answered the welcome prompt with {preset}" : $"no welcome prompt on this game: applied {preset} directly");
        ctx.Report("how", shown ? "prompt" : "direct");
        ctx.Report("value", preset.ToString());
    }

    /// <summary>
    /// Sets one of Retinues' options (<c>option</c>, its field name in Retinues.Settings.Configuration) to
    /// <c>value</c> on this game, as its Settings page does. A co-op player's game still keeps its own options
    /// (COOP-PORT.md, known gap 4), so set it on both sides.
    /// </summary>
    private static IEnumerable<StepWait?> SetOption(StepContext ctx)
    {
        var name = ctx.Arg("option");
        var option = typeof(Configuration).GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? throw new StepFailedException($"Retinues has no option '{name}'");
        var valueProperty = option.GetType().GetProperty("Value") ?? throw new StepFailedException($"{name} has no Value");
        var type = valueProperty.PropertyType;
        var text = ctx.Arg("value");
        var value = type.IsEnum ? Enum.Parse(type, text) : Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
        var before = valueProperty.GetValue(option);
        // A co-op player's game reads the server's settings, which the server puts back.
        if (!Coop.IsClient) ctx.OnSuiteEnd($"option {name}", () => valueProperty.SetValue(option, before));
        valueProperty.SetValue(option, value);
        // A co-op player's game uses the server's settings once the port sends them (COOP-PORT.md gap 4): the value
        // set here is stored but the server's wins, so wait for the server's, which the suite sets first.
        if (Coop.IsClient && !Equals(valueProperty.GetValue(option), value))
            yield return ctx.Until(() => Equals(valueProperty.GetValue(option), value),
                $"{name} to read {value} from the server's settings", TimeSpan.FromSeconds(15));
        var now = valueProperty.GetValue(option);
        ctx.Assert(Equals(now, value), $"{name} reads {now} after setting it to {value}");
        ctx.Report("before", before?.ToString());
        ctx.Report("value", now?.ToString());
        yield break;
    }

    /// <summary>One of Retinues' options (its field name in Retinues.Settings.Configuration) and the property holding its value.</summary>
    private static (object Option, PropertyInfo Value) OptionArg(StepContext ctx)
    {
        var name = ctx.Arg("option");
        var option = typeof(Configuration).GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? throw new StepFailedException($"Retinues has no option '{name}'");
        return (option, option.GetType().GetProperty("Value") ?? throw new StepFailedException($"{name} has no Value"));
    }

    private static string OptionText(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

    /// <summary>
    /// Any: one of Retinues' options (<c>option</c>) as this game holds it. With <c>expected</c> it waits for that value
    /// (in Coop a player's game gets the server's settings through the settings sync, a few seconds later).
    /// </summary>
    private static IEnumerable<StepWait?> OptionStep(StepContext ctx)
    {
        var (option, value) = OptionArg(ctx);
        string Read() => OptionText(value.GetValue(option));
        if (ctx.HasArg("expected"))
        {
            var expected = ctx.Arg("expected");
            yield return ctx.Until(() => string.Equals(Read(), expected, StringComparison.OrdinalIgnoreCase),
                $"{ctx.Arg("option")} to read {expected} (reads {Read()})", TimeSpan.FromSeconds(30));
        }
        ctx.Report("value", Read());
    }

    /// <summary>
    /// Any: whether this campaign has its settings preset picked (Retinues' PresetSelectionBehavior.IsPresetSelected),
    /// without picking one. Retinues makes no troops and runs its bootstrap unlocks only once it is. With
    /// <c>expected</c> ("true" by default) it waits for that.
    /// </summary>
    private static IEnumerable<StepWait?> PresetSelected(StepContext ctx)
    {
        yield return ctx.Until(() => Campaign.Current != null, "the campaign");
        var expected = ctx.Arg("expected", "true") == "true";
        yield return ctx.Until(() => PresetSelectionBehavior.IsPresetSelected == expected,
            $"the campaign's preset to be {(expected ? "picked" : "unpicked")}", TimeSpan.FromSeconds(ctx.ArgInt("seconds", 30)));
        ctx.Report("value", PresetSelectionBehavior.IsPresetSelected ? "true" : "false");
    }

    /// <summary>
    /// Player: presses a preset button on the editor's Settings page (<c>preset</c>: Default, Freeform or Realistic),
    /// with a troop of the player's selected (<c>troop</c>), and confirms. <c>expect</c> "applied" (the default) waits
    /// for <c>option</c> to change from what it was; "refused" (a Coop player's game, where presets are the host's)
    /// checks the button did not run or asked nothing, and that <c>option</c> stays as it was.
    /// </summary>
    private static IEnumerable<StepWait?> ApplyPreset(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var name = "Apply" + ctx.Arg("preset") + "Preset";
        var action = Action(name);
        var (option, value) = OptionArg(ctx);
        var before = OptionText(value.GetValue(option));
        var refused = ctx.Arg("expect", "applied") == "refused";
        var popups = new PopupWatch();
        var selection = Select(troop);
        try
        {
            var ran = action.Execute(null);
            ctx.Log($"{name}: ran {ran}; {ctx.Arg("option")} was {before}");
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(refused ? 5 : 10);
            while (!popups.Any && DateTime.UtcNow < until) yield return null;
            object? question = null;
            while (popups.Any)
            {
                var popup = popups.Take();
                if (IsNotice(popup)) { ctx.Log($"notice '{Title(popup)}': left to the run"); continue; }
                question = popup;
                break;
            }
            if (refused)
            {
                ctx.Assert(question == null, $"{name} asked '{(question == null ? "" : Title(question))}' on a game whose presets are the host's");
                yield return ctx.Delay(TimeSpan.FromSeconds(3));
                var now = OptionText(value.GetValue(option));
                ctx.Assert(now == before, $"{ctx.Arg("option")} went from {before} to {now} although {name} was refused");
                ctx.Report("ran", ran ? "true" : "false");
                ctx.Report("value", now);
                yield break;
            }
            ctx.Assert(question != null, $"{name} asked for no confirmation (ran: {ran})");
            foreach (var wait in UntilShown(ctx, question!)) yield return wait;
            ctx.Log($"pop-up '{Title(question!)}': y");
            Answer(question!, "y");
        }
        finally
        {
            popups.Dispose();
            selection.Dispose();
        }
        yield return ctx.Until(() => OptionText(value.GetValue(option)) != before, $"{ctx.Arg("option")} to change from {before}", TimeSpan.FromSeconds(10));
        ctx.Report("value", OptionText(value.GetValue(option)));
    }

    // ---- troops --------------------------------------------------------------------------------------------

    /// <summary>
    /// Server: gives a hero's clan a town (<c>town</c>) through the game's own action. With the Default preset Retinues
    /// makes a clan's troops on its first fief. In single player it then shows "{clan} Troops" with Go to editor and
    /// OK; the step answers OK (left open, the pop-up pauses the game). The co-op server shows none.
    /// </summary>
    private static IEnumerable<StepWait?> GiveFief(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var town = Settlement.Find(ctx.Arg("town")) ?? throw new StepFailedException($"no settlement '{ctx.Arg("town")}'");
        InquiryData? asked = null;
        void Capture(InquiryData data, bool pause, bool priority) => asked = data;
        InformationManager.OnShowInquiry += Capture;
        try
        {
            if (town.OwnerClan != hero.Clan) ChangeOwnerOfSettlementAction.ApplyByDefault(hero, town);
            yield return ctx.Until(() => town.OwnerClan == hero.Clan, $"{hero.Clan?.Name} to own {town.StringId}", Sync);
            var until = DateTime.UtcNow + (Coop.InSession ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(10));
            while (asked == null && DateTime.UtcNow < until) yield return null;
        }
        finally
        {
            InformationManager.OnShowInquiry -= Capture;
        }
        if (asked != null)
        {
            foreach (var wait in UntilShown(ctx, asked)) yield return wait;
            ctx.Log($"answered '{asked.TitleText}' with '{asked.NegativeText}'");
            InformationManager.HideInquiry();
            asked.NegativeAction?.Invoke();
        }
        ctx.Report("asked", asked?.TitleText ?? "");
        ctx.Report("value", town.StringId);
    }

    /// <summary>
    /// Player: waits until the player's clan (or with <c>faction</c> "kingdom", their kingdom) has its own troop trees
    /// here (in Coop they arrive in the server's snapshot). Reports the roots as <c>basicRoot</c> and
    /// <c>eliteRoot</c>, and the basic root's first upgrade (when it has one) as <c>basicTier2</c>.
    /// </summary>
    private static IEnumerable<StepWait?> EnsureTroops(StepContext ctx)
    {
        IBaseFaction? Faction() => ctx.Arg("faction", "clan") == "kingdom" ? Player.Kingdom : Player.Clan;
        yield return ctx.Until(() => Faction()?.RootBasic != null && Faction()!.RootElite != null,
            $"the player's {ctx.Arg("faction", "clan")} to have its own troops (was a preset picked, and does the clan hold a fief?)", Sync);
        var faction = Faction()!;
        // In Coop the new-troops pop-up comes to this game (in single player retinues.giveFief answers it). It may have
        // been answered already, so its absence is no failure.
        if (Coop.InSession)
        {
            var until = DateTime.UtcNow.AddSeconds(8);
            yield return ctx.Until(() => AnswerNewTroops(ctx) || DateTime.UtcNow >= until, "the new-troops pop-up", TimeSpan.FromSeconds(20));
        }
        ctx.Log($"{faction.StringId}: {faction.Troops.Count()} troop(s): {string.Join(", ", faction.Troops.Select(t => t.StringId))}");
        ctx.Report("faction", faction.StringId);
        ctx.Report("basicRoot", faction.RootBasic.StringId);
        ctx.Report("eliteRoot", faction.RootElite.StringId);
        ctx.Report("basicTier2", faction.RootBasic.UpgradeTargets.FirstOrDefault()?.StringId ?? faction.RootBasic.StringId);
        ctx.Report("value", faction.RootBasic.StringId);
    }

    /// <summary>
    /// A troop as this game holds it (name, gender, culture, skills and skill points, every equipment set, upgrade
    /// targets), settled. For compares: both sides must hold the same troop. With <c>expectedName</c>, its name must
    /// be that. With <c>expectedSkillTotal</c>, it first waits for the troop's skills to add up to that (a change the
    /// server made outside an edit reaches a player's game with a later snapshot).
    /// </summary>
    private static IEnumerable<StepWait?> Troop(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        if (ctx.HasArg("expectedSkillTotal"))
        {
            var total = ctx.ArgInt("expectedSkillTotal");
            yield return ctx.Until(() => troop.SkillTotalUsed == total, $"{troop.StringId}'s skills to add up to {total} (now {troop.SkillTotalUsed})", Sync);
        }
        if (ctx.HasArg("expectedName"))
            yield return ctx.Settled(() => troop.Name, $"{troop.StringId}'s name", ctx.Arg("expectedName"), timeout: Sync);
        if (ctx.HasArg("expectedItem"))
        {
            var item = ctx.Arg("expectedItem");
            yield return ctx.Until(() => Describe(troop).Contains(item), $"{troop.StringId} to wear {item}", Sync);
        }
        yield return ctx.Settled(() => Describe(troop), $"{troop.StringId}");
        var text = Describe(troop);
        ctx.Dump("troop", text);
        ctx.Report("name", troop.Name);
        ctx.Report("value", text);
    }

    /// <summary>
    /// Any: a troop as the game itself holds it, below Retinues' attributes: the CharacterObject's name, level, tier,
    /// default formation, gender, culture, encyclopedia visibility, the item category its upgrade needs, its upgrade
    /// targets, every equipment set, every skill's value and the other characters (if any) whose skill container it
    /// shares. Settled, saved as evidence. A compare shows whether a reused stub kept anything on one side only
    /// (COOP-PORT.md gap 6). <c>absent</c> (comma-separated) lists text the description must not contain, such as a
    /// removed troop's name or horse; <c>notShared</c> "true" fails a shared skill container; <c>sameGenderAs</c> (a
    /// troop) wants that troop's gender; <c>skillTotalBelow</c> wants a lower sum of skills; <c>notFormation</c> fails
    /// that default formation, unless it is Infantry, every troop's default. Reports <c>female</c>, <c>formation</c>,
    /// <c>skillTotal</c>, <c>sharedWith</c> and the whole description as <c>value</c>.
    /// </summary>
    private static IEnumerable<StepWait?> TroopBase(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        yield return ctx.Settled(() => DescribeBase(troop.Base), $"{troop.StringId}'s game object");
        var text = DescribeBase(troop.Base);
        ctx.Dump("troop-base", text);
        var c = troop.Base;
        var skillTotal = AllSkills().Sum(s => c.GetSkillValue(s));
        var shared = SharedSkillsWith(c);
        ctx.Report("female", c.IsFemale ? "true" : "false");
        ctx.Report("formation", c.DefaultFormationClass.ToString());
        ctx.Report("skillTotal", skillTotal);
        ctx.Report("sharedWith", string.Join(",", shared));
        ctx.Report("value", text);
        if (ctx.HasArg("absent"))
            foreach (var marker in ctx.Arg("absent").Split(',').Select(m => m.Trim()).Where(m => m.Length > 0))
                ctx.Assert(!text.Contains(marker), $"{troop.StringId} still has '{marker}' (the removed troop's): {text}");
        if (ctx.HasArg("absentItem"))
            ctx.Assert(!text.Contains(ctx.Arg("absentItem")), $"{troop.StringId} still has '{ctx.Arg("absentItem")}' (the removed troop's): {text}");
        if (ctx.Arg("notShared", "false") == "true")
            ctx.Assert(shared.Count == 0, $"{troop.StringId}'s skill container is shared with {string.Join(", ", shared)}");
        if (ctx.HasArg("sameGenderAs"))
        {
            var other = WCharacter.Get(ctx.Arg("sameGenderAs")) ?? throw new StepFailedException($"no troop '{ctx.Arg("sameGenderAs")}'");
            ctx.Assert(c.IsFemale == other.Base.IsFemale, $"{troop.StringId} is {(c.IsFemale ? "female" : "male")}, unlike its source {other.StringId}");
        }
        if (ctx.HasArg("skillTotalBelow"))
            ctx.Assert(skillTotal < ctx.ArgInt("skillTotalBelow"), $"{troop.StringId}'s skills add up to {skillTotal}, not below {ctx.Arg("skillTotalBelow")}");
        if (ctx.HasArg("notFormation") && ctx.Arg("notFormation") != nameof(FormationClass.Infantry))
            ctx.Assert(c.DefaultFormationClass.ToString() != ctx.Arg("notFormation"), $"{troop.StringId} kept the removed troop's formation {ctx.Arg("notFormation")}");
    }

    /// <summary>
    /// Any: a culture troop (<c>troop</c>) as this game holds it, against the edits expected of it: <c>expectedName</c>;
    /// <c>expectedItem</c> in <c>slot</c> (Head by default) of its first battle set; <c>expectedSkill</c> as
    /// "OneHanded:21"; <c>expectedGender</c> "female" or "male". Names every difference at once. Reports the troop's
    /// game object as <c>value</c>, without the shared-skills list, which two games need not agree on.
    /// </summary>
    private static IEnumerable<StepWait?> CultureTroop(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var c = troop.Base;
        yield return ctx.Settled(() => DescribeBase(c), $"{troop.StringId}'s game object");
        var text = DescribeBase(c);
        ctx.Dump("culture-troop", text);
        var wrong = new List<string>();
        if (ctx.HasArg("expectedName") && c.Name?.ToString() != ctx.Arg("expectedName"))
            wrong.Add($"name '{c.Name}', not '{ctx.Arg("expectedName")}'");
        if (ctx.HasArg("expectedItem"))
        {
            var slot = ctx.HasArg("slot") ? SlotArg(ctx) : EquipmentIndex.Head;
            var set = c.BattleEquipments.FirstOrDefault();
            var worn = set == null ? "no battle set" : set[slot].Item?.StringId ?? "nothing";
            if (worn != ctx.Arg("expectedItem")) wrong.Add($"{slot} holds {worn}, not {ctx.Arg("expectedItem")}");
        }
        if (ctx.HasArg("expectedSkill"))
        {
            var parts = ctx.Arg("expectedSkill").Split(':');
            var skill = AllSkills().First(s => s.StringId == parts[0]);
            var value = c.GetSkillValue(skill);
            if (value != int.Parse(parts[1], CultureInfo.InvariantCulture)) wrong.Add($"{skill.StringId} is {value}, not {parts[1]}");
        }
        if (ctx.HasArg("expectedGender") && (c.IsFemale ? "female" : "male") != ctx.Arg("expectedGender"))
            wrong.Add($"{(c.IsFemale ? "female" : "male")}, not {ctx.Arg("expectedGender")}");
        ctx.Report("value", text.Substring(0, text.IndexOf(" sharedSkills:", StringComparison.Ordinal)));
        ctx.Assert(wrong.Count == 0, $"{troop.StringId}: {string.Join("; ", wrong)}. It is: {text}");
    }

    /// <summary>Any: the id of a troop's (<c>troop</c>) upgrade with a name (<c>name</c>), waiting for it.</summary>
    private static IEnumerable<StepWait?> UpgradeNamed(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var name = ctx.Arg("name");
        CharacterObject? Find() => (troop.Base.UpgradeTargets ?? Array.Empty<CharacterObject>()).FirstOrDefault(t => t.Name?.ToString() == name);
        yield return ctx.Until(() => Find() != null,
            $"{troop.StringId} to have an upgrade named '{name}' (it has: {string.Join(", ", (troop.Base.UpgradeTargets ?? Array.Empty<CharacterObject>()).Select(t => $"{t.StringId} '{t.Name}'"))})", Sync);
        ctx.Report("value", Find()!.StringId);
    }

    private static IEnumerable<SkillObject> AllSkills() =>
        MBObjectManager.Instance.GetObjectTypeList<SkillObject>().OrderBy(s => s.StringId, StringComparer.Ordinal);

    private static readonly FieldInfo? SkillsField =
        typeof(BasicCharacterObject).GetField("DefaultCharacterSkills", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    /// <summary>Every other character whose skill container is this one's (one object for both), by id.</summary>
    private static List<string> SharedSkillsWith(CharacterObject c)
    {
        var mine = SkillsField?.GetValue(c);
        if (mine == null) return new List<string>();
        return MBObjectManager.Instance.GetObjectTypeList<CharacterObject>()
            .Where(o => !ReferenceEquals(o, c) && ReferenceEquals(SkillsField!.GetValue(o), mine))
            .Select(o => o.StringId).OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    private static string DescribeBase(CharacterObject c)
    {
        var sb = new StringBuilder();
        sb.Append(c.StringId).Append(" name:'").Append(c.Name).Append("'");
        sb.Append(" level:").Append(c.Level).Append(" tier:").Append(c.Tier);
        sb.Append(" formation:").Append(c.DefaultFormationClass);
        sb.Append(c.IsFemale ? " female" : " male").Append(" culture:").Append(c.Culture?.StringId);
        sb.Append(" hidden:").Append(c.HiddenInEncyclopedia ? "yes" : "no");
        sb.Append(" upgradeNeeds:").Append(c.UpgradeRequiresItemFromCategory?.StringId ?? "-");
        sb.Append(" upgrades:").Append(string.Join(",", (c.UpgradeTargets ?? Array.Empty<CharacterObject>()).Select(t => t.StringId).OrderBy(x => x, StringComparer.Ordinal)));
        sb.Append(" skills:").Append(string.Join(",", AllSkills().Select(s => $"{s.StringId}={c.GetSkillValue(s)}")));
        var sets = c.BattleEquipments.Concat(c.CivilianEquipments).ToList();
        for (int i = 0; i < sets.Count; i++)
            sb.Append(" set").Append(i).Append(sets[i].IsCivilian ? "(civilian)" : "(battle)").Append(':')
                .Append(string.Join(",", Enumerable.Range(0, (int)EquipmentIndex.NumEquipmentSetSlots).Select(s => sets[i][(EquipmentIndex)s].Item?.StringId ?? "-")));
        var shared = SharedSkillsWith(c);
        sb.Append(" sharedSkills:").Append(shared.Count > 0 ? string.Join(",", shared) : "-");
        return sb.ToString();
    }

    /// <summary>
    /// Any: everything Retinues saves for a troop (<c>troop</c>; its SerializeAll, the XML a co-op snapshot carries),
    /// settled, and saved as evidence. A compare shows whether both sides hold the same troop attribute by attribute,
    /// for example a stub the server reused after another troop was removed.
    /// </summary>
    private static IEnumerable<StepWait?> Serialize(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        yield return ctx.Settled(() => Canonical(troop.SerializeAll()), $"{troop.StringId}'s saved attributes");
        var raw = troop.SerializeAll();
        var text = Canonical(raw);
        ctx.Dump("serialized", raw);
        ctx.Dump("canonical", text);
        ctx.Report("name", troop.Name);
        ctx.Report("value", text);
    }

    /// <summary>
    /// Any: everything Retinues saves for every active custom troop of a hero's clan (<c>heroName</c>), by troop id,
    /// in the canonical form retinues.serialize compares. A compare shows whether both sides hold the same troops.
    /// <c>ignore</c> (attribute names, comma-separated) leaves out attributes known to differ for a reason outside the
    /// test, such as an upstream bug.
    /// </summary>
    private static IEnumerable<StepWait?> ClanTroops(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var clan = WClan.Get(hero.Clan) ?? throw new StepFailedException($"{hero.Name} has no clan");
        var ignore = ctx.Arg("ignore", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(a => "/" + a.Trim() + "[").ToArray();
        string Kept(string canonical) => string.Join("\n", canonical.Split('\n')
            .Where(line => !ignore.Any(a => line.StartsWith(a, StringComparison.Ordinal))));
        string Read() => string.Join("\n", clan.Troops
            .Where(t => t != null && !t.IsHero && t.IsCustom)
            .GroupBy(t => t.StringId).Select(g => g.First())
            .OrderBy(t => t.StringId, StringComparer.Ordinal)
            .Select(t => "## " + t.StringId + "\n" + Kept(Canonical(t.SerializeAll()))));
        yield return ctx.Settled(() => Read(), $"{clan.Name}'s troops");
        var text = Read();
        ctx.Dump("troops", text);
        ctx.Report("count", clan.Troops.Count(t => t != null && !t.IsHero && t.IsCustom));
        ctx.Report("value", text);
    }

    /// <summary>
    /// Any: each troop's mount requirement (the item category its sources need to upgrade into it) against what
    /// Retinues computes from its equipment and its sources now. With <c>troop</c>, that troop only; otherwise every
    /// custom troop of the hero's clan (<c>heroName</c>). Fails on any troop whose requirement is stale. With
    /// <c>expected</c> "mounted", the troop must also need a mount.
    /// </summary>
    private static IEnumerable<StepWait?> MountRequirements(StepContext ctx)
    {
        List<WCharacter> Troops()
        {
            if (ctx.HasArg("troop")) return new List<WCharacter> { TroopArg(ctx) };
            var hero = HeroArg(ctx);
            var clan = WClan.Get(hero.Clan) ?? throw new StepFailedException($"{hero.Name} has no clan");
            return clan.Troops.Where(t => t != null && !t.IsHero && t.IsCustom)
                .GroupBy(t => t.StringId).Select(g => g.First())
                .OrderBy(t => t.StringId, StringComparer.Ordinal).ToList();
        }
        string Line(WCharacter t)
        {
            var held = t.Base.UpgradeRequiresItemFromCategory?.StringId ?? "-";
            var key = UpgradeRequirementHelper.ComputeRequiredKeyFromSources(t, UpgradeRequirementHelper.GetItemRequirementSources(t));
            var computed = UpgradeRequirementHelper.ResolveUpgradeItemCategory(key)?.StringId ?? "-";
            var stored = typeof(WCharacter).GetProperty("UpgradeRequiresItemFromCategoryKey", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(t)?.ToString() ?? "?";
            return $"{t.StringId} held={held} computed={computed} stored={stored}";
        }
        string Read() => string.Join("\n", Troops().Select(Line));
        yield return ctx.Settled(() => Read(), "the troops' mount requirements");
        var lines = Read().Split('\n').Where(l => l.Length > 0).ToList();
        ctx.Dump("requirements", string.Join("\n", lines));
        var stale = lines.Where(l => { var p = l.Split(' '); return p[1].Substring(5) != p[2].Substring(9); }).ToList();
        var mounted = lines.Where(l => !l.Contains(" computed=- ")).ToList();
        ctx.Report("troops", lines.Count);
        ctx.Report("mounted", string.Join("; ", mounted));
        ctx.Report("stale", string.Join("; ", stale));
        ctx.Assert(stale.Count == 0, $"{stale.Count} troop(s) hold a stale mount requirement: {string.Join("; ", stale)}");
        if (ctx.Arg("expected", "") == "mounted")
            ctx.Assert(mounted.Count > 0, $"no troop needs a mount: {string.Join("; ", lines)}");
        ctx.Report("value", mounted.Count);
    }

    /// <summary>
    /// Any: whether a troop (<c>troop</c>) is an active stub, one of a faction's troops. With <c>expected</c> it waits
    /// for that: a removed troop's stub goes back to the pool, inactive.
    /// </summary>
    private static IEnumerable<StepWait?> IsActiveStub(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        if (ctx.HasArg("expected"))
            yield return ctx.Settled(() => troop.IsActiveStub, $"whether {troop.StringId} is an active stub", ctx.Arg("expected") == "true", timeout: Sync);
        else
            yield return ctx.Settled(() => troop.IsActiveStub, $"whether {troop.StringId} is an active stub");
        ctx.Report("value", troop.IsActiveStub);
    }

    /// <summary>
    /// Saved XML in a form two games can compare: one line per value, as path=value, sorted, with doubles rounded to
    /// 15 significant digits and formation classes by number (the server's .NET and the game's .NET Framework print some
    /// values differently).
    /// </summary>
    private static string Canonical(string xml)
    {
        var lines = new List<string>();
        void Walk(System.Xml.Linq.XElement e, string path)
        {
            var counts = new Dictionary<string, int>();
            foreach (var child in e.Elements())
            {
                var tag = child.Name.LocalName;
                counts[tag] = (counts.TryGetValue(tag, out var c) ? c : 0) + 1;
                var key = $"{path}/{tag}[{counts[tag]}]";
                if (child.HasElements) { Walk(child, key); continue; }
                var value = child.Value;
                if ((string?)child.Attribute("t") == "double" && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                    value = d.ToString("G15", CultureInfo.InvariantCulture);
                // FormationClass.Unset and NumberOfAllFormations are both 10, and the two runtimes print 10 under
                // different names, so a formation class compares by number.
                else if ((string?)child.Attribute("t") == "enum" && tag.Contains("FormationClass") && Enum.TryParse<FormationClass>(value, out var formation))
                    value = ((int)formation).ToString(CultureInfo.InvariantCulture);
                lines.Add($"{key}={value}");
            }
        }
        try { Walk(System.Xml.Linq.XElement.Parse(xml), ""); }
        catch (Exception) { return xml; }
        lines.Sort(StringComparer.Ordinal);
        return string.Join("\n", lines);
    }

    /// <summary>
    /// Any: the retinues of a hero's clan (<c>heroName</c>), by name. With <c>expected</c> "some" it waits for at least
    /// one: Retinues gives a player's clan a default retinue (in Coop, when the player joins).
    /// </summary>
    private static IEnumerable<StepWait?> ClanRetinues(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var clan = WClan.Get(hero.Clan) ?? throw new StepFailedException($"{hero.Name} has no clan");
        string Names() => string.Join(",", clan.RosterRetinues.Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal));
        if (ctx.Arg("expected", "") == "some")
            yield return ctx.Until(() => clan.RosterRetinues.Any(), $"{clan.Name} to have a retinue", Sync);
        yield return ctx.Settled(() => Names(), $"{clan.Name}'s retinues");
        ctx.Report("value", Names());
        ctx.Report("troop", clan.RosterRetinues.FirstOrDefault()?.StringId ?? "");
    }

    // ---- the editor ------------------------------------------------------------------------------------------

    /// <summary>
    /// Player: opens the troop editor on a troop, as the map bar's Troops button does (in Player mode), waits for its
    /// screen, and leaves it again. The editor builds every page's view of the troop, so a troop this game cannot
    /// show fails here through retinues.noErrors.
    /// </summary>
    private static IEnumerable<StepWait?> EditorScreen(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        EditorLauncher.Launch(EditorLaunchArgs.Player(troop.AssignedMapFaction ?? Player.Clan, troop));
        yield return ctx.Until(() => ActiveState is EditorGameState, "the troop editor to open", TimeSpan.FromSeconds(20));
        yield return ctx.Delay(TimeSpan.FromSeconds(2));
        var manager = TaleWorlds.Core.Game.Current?.GameStateManager;
        if (manager?.ActiveState is EditorGameState) manager.PopState();
        yield return ctx.Until(() => !(ActiveState is EditorGameState), "the troop editor to close", TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// Player: runs any editor action by name (<c>action</c>) on a troop (<c>troop</c>), with its argument
    /// (<c>arg</c>: "troop" for the troop itself, the default; "none"; or text that is decoded for the action's
    /// argument type) and the answers to the pop-ups it opens (<c>answers</c>, see <see cref="Answer"/>). For edits
    /// no dedicated step covers yet.
    /// </summary>
    private static IEnumerable<StepWait?> ActionStep(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var name = ctx.Arg("action");
        var action = Action(name);
        var arg = ctx.Arg("arg", "troop") switch
        {
            "troop" => troop,
            "none" => null,
            var text => Decode(action.ArgType, text),
        };
        foreach (var wait in RunAction(ctx, troop, name, arg, Answers(ctx.Arg("answers", "")))) yield return wait;
        ctx.Report("value", name);
    }

    /// <summary>
    /// Player: switches the editor to a troop's captain (<c>troop</c>), which makes one, and waits until the editor
    /// shows the captain the troop has once the server's snapshot is in. With <c>otherStub</c> "true" (Coop) this game
    /// is first made to pick another stub than the server does, as happens when their free stubs differ; the editor
    /// must then move to the server's captain. Reports the captain's id as <c>value</c>.
    /// </summary>
    private static IEnumerable<StepWait?> MakeCaptain(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        ctx.Assert(!troop.HasCaptain, $"{troop.StringId} already has a captain, {troop.Captain?.StringId}");
        var taken = ctx.Arg("otherStub", "false") == "true" ? WCharacter.GetFreeStub() : null;
        var selection = Select(troop);
        try
        {
            var action = Action("ToggleCaptainMode");
            var reason = action.Reason(true);
            ctx.Assert(reason == null, $"the editor refuses captain mode on {troop.StringId}: {reason}");
            ctx.Assert(action.Execute(true), $"captain mode did not run on {troop.StringId}");
            var local = EditorState.Instance.Character?.StringId;
            ctx.Log($"captain made here: {local}" + (taken == null ? "" : $" ({taken.StringId} was taken first)"));
            if (taken != null)
                yield return ctx.Until(() => troop.Captain != null && troop.Captain.StringId != local, $"the server's captain of {troop.StringId} (here {local})", Sync);
            yield return ctx.Settled(() => troop.Captain?.StringId, $"{troop.StringId}'s captain");
            var shown = EditorState.Instance.Character?.StringId;
            ctx.Assert(troop.Captain != null && shown == troop.Captain.StringId,
                $"the editor shows {shown}, but {troop.StringId}'s captain is {troop.Captain?.StringId ?? "none"}");
            ctx.Report("value", shown);
        }
        finally
        {
            selection.Dispose();
            if (taken != null) taken.IsActiveStub = false;
        }
    }

    /// <summary>
    /// Any: a troop's captain (<c>troop</c> is the base troop): its id, name and whether it is enabled. With
    /// <c>expectedEnabled</c> it first waits for that.
    /// </summary>
    private static IEnumerable<StepWait?> Captain(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        if (ctx.HasArg("expectedEnabled"))
        {
            var enabled = ctx.Arg("expectedEnabled") == "true";
            yield return ctx.Until(() => troop.Captain != null && troop.Captain.IsCaptainEnabled == enabled,
                $"{troop.StringId}'s captain to be {(enabled ? "enabled" : "disabled")}", Sync);
        }
        string Read() => troop.Captain is { } c ? $"{c.StringId} '{c.Name}' enabled={c.IsCaptainEnabled}" : "none";
        yield return ctx.Settled(() => Read(), $"{troop.StringId}'s captain");
        ctx.Report("value", Read());
    }

    /// <summary>
    /// Player: runs an editor action as retinues.action does, and requires the edit to hold. The player's game makes an
    /// edit at once and undoes it when the server refuses, after which both sides agree again, so a compare alone
    /// passes for a refused edit. The troop must change, and still hold the change <c>holdSeconds</c> (6) later.
    /// </summary>
    private static IEnumerable<StepWait?> Edit(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        yield return ctx.Settled(() => Canonical(troop.SerializeAll()), $"{troop.StringId}'s saved attributes");
        var before = Canonical(troop.SerializeAll());
        foreach (var wait in ActionStep(ctx)) yield return wait;
        yield return ctx.Until(() => Canonical(troop.SerializeAll()) != before, $"{ctx.Arg("action")} to change {troop.StringId}", TimeSpan.FromSeconds(10));
        var until = DateTime.UtcNow.AddSeconds(ctx.HasArg("holdSeconds") ? ctx.ArgInt("holdSeconds") : 6);
        while (DateTime.UtcNow < until) yield return null;
        ctx.Assert(Canonical(troop.SerializeAll()) != before, $"{ctx.Arg("action")} on {troop.StringId} was undone: the server refused it");
    }

    /// <summary>
    /// Player, in Coop: actions (<c>actions</c>, comma-separated) that only change what this game shows must not be sent
    /// to the server, which has no such action.
    /// </summary>
    private static IEnumerable<StepWait?> StaysLocal(StepContext ctx)
    {
        var relay = ControllerActions.Relay ?? throw new StepFailedException("no co-op relay on this game");
        var sent = new List<string>();
        using (Select(TroopArg(ctx)))
            foreach (var name in ctx.Arg("actions").Split(','))
            {
                var allowed = relay.TryBegin(new ControllerAction<bool>(name.Trim()), true, out var scope);
                if (!allowed || scope != null) sent.Add(name.Trim());
                scope?.Dispose();
            }
        ctx.Assert(sent.Count == 0, $"sent to the server: {string.Join(", ", sent)}");
        ctx.Report("value", "local");
        yield break;
    }

    /// <summary>
    /// Any: whether a troop has timed work left (<c>what</c>: "items" being equipped or "skills" being trained). With
    /// <c>expected</c> "some" or "none" it first waits for that.
    /// </summary>
    private static IEnumerable<StepWait?> Staged(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var items = ctx.Arg("what") == "items";
        string Read() => (items ? troop.Equipments.Any(e => e != null && e.HasAnyStagedItems()) : troop.HasAnyStagedSkillPoints()) ? "some" : "none";
        if (ctx.HasArg("expected"))
            yield return ctx.Until(() => Read() == ctx.Arg("expected"), $"{troop.StringId} to have {ctx.Arg("expected")} timed {ctx.Arg("what")} left", Sync);
        ctx.Report("value", Read());
    }

    /// <summary>Player: renames a troop with the editor's Rename button, answering its name box, and waits for the name to hold.</summary>
    private static IEnumerable<StepWait?> Rename(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var name = ctx.Arg("name");
        foreach (var wait in RunAction(ctx, troop, "Rename", troop, new[] { "t:" + name })) yield return wait;
        yield return ctx.Settled(() => troop.Name, $"{troop.StringId}'s name", name, timeout: Sync);
        ctx.Report("value", troop.Name);
    }

    /// <summary>
    /// Server: gives a troop skill points (<c>amount</c>), as XP from battles and training does. With the Default
    /// preset a skill point is needed for every skill raise.
    /// </summary>
    private static IEnumerable<StepWait?> GiveSkillPoints(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        troop.SkillPoints += ctx.ArgInt("amount");
        ctx.Report("value", troop.SkillPoints);
        yield break;
    }

    /// <summary>
    /// Server: raises a troop's skills (<c>troop</c>), each up to its cap, until they use the whole skill total its tier
    /// allows, as training a troop to its limit does. A retinue ranks up only then. In Coop, <c>heroName</c> (the
    /// troop's owner) sends the change in the next snapshot. Reports the total used.
    /// </summary>
    private static IEnumerable<StepWait?> MaxSkills(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var cap = troop.SkillCap;
        foreach (var (skill, value) in troop.Skills.ToList())
        {
            var room = troop.SkillTotal - troop.SkillTotalUsed;
            if (room <= 0) break;
            if (value < cap) troop.Skills.Set(skill, value + Math.Min(cap - value, room));
        }
        ctx.Assert(troop.SkillTotalUsed >= troop.SkillTotal, $"{troop.StringId} uses {troop.SkillTotalUsed} of {troop.SkillTotal} skill points with every skill at its cap {cap}");
        // A change made here, outside an edit, goes out in the next snapshot only when its faction is marked changed.
        if (Coop.InSession && ctx.HasArg("heroName") && WClan.Get(HeroArg(ctx).Clan) is { } clan)
            global::Retinues.Compatibility.Coop.CoopSnapshots.MarkChanged(clan);
        ctx.Report("total", troop.SkillTotal);
        ctx.Report("value", troop.SkillTotalUsed);
        yield break;
    }

    /// <summary>
    /// Player: raises one skill (<c>skill</c>, OneHanded by default) by a point, as the skill's arrow does. Waits for
    /// the editor to allow it first (in Coop the skill points come with the server's snapshot), then for the point to
    /// land.
    /// </summary>
    private static IEnumerable<StepWait?> SkillUp(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var skill = SkillArg(ctx);
        var action = Action("SkillIncrease");
        string? reason = null;
        yield return ctx.Until(() => (reason = ReasonFor(action, troop, skill, Universal(ctx))) == null,
            $"the editor to allow raising {troop.StringId}'s {skill.StringId} (refused: {reason}; skill points {troop.SkillPoints})", Sync);
        var before = troop.Skills.Get(skill);
        var points = troop.SkillPoints;
        foreach (var wait in RunAction(ctx, troop, "SkillIncrease", skill, Array.Empty<string>())) yield return wait;
        yield return ctx.Settled(() => troop.Skills.Get(skill), $"{troop.StringId}'s {skill.StringId}", before + 1, timeout: Sync);
        ctx.Report("before", before);
        ctx.Report("pointsBefore", points);
        ctx.Report("points", troop.SkillPoints);
        ctx.Report("value", troop.Skills.Get(skill));
    }

    /// <summary>
    /// Player: raises one skill (<c>skill</c>) <c>times</c> times (8 by default), one click every <c>everyMs</c>
    /// milliseconds (100 by default), as a player clicking the skill's arrow quickly does, stopping early if the editor
    /// stops allowing it (the troop's cap). It watches the skill every frame while clicking and until it settles: in
    /// Coop each click runs here at once and the server answers later, and the skill must never drop back on the way
    /// (a server snapshot from an earlier click undoing later ones). Reports <c>clicks</c>, <c>drops</c> (times the
    /// skill went down) and <c>value</c>; fails on any drop, or if it ends anywhere but its start plus the clicks.
    /// </summary>
    private static IEnumerable<StepWait?> SkillBurst(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var skill = SkillArg(ctx);
        var action = Action("SkillIncrease");
        var times = ctx.ArgInt("times", 8);
        var every = TimeSpan.FromMilliseconds(ctx.ArgInt("everyMs", 100));
        string? reason = null;
        yield return ctx.Until(() => (reason = ReasonFor(action, troop, skill, Universal(ctx))) == null,
            $"the editor to allow raising {troop.StringId}'s {skill.StringId} (refused: {reason}; skill points {troop.SkillPoints})", Sync);
        var start = troop.Skills.Get(skill);
        var last = start;
        var drops = 0;
        void Watch()
        {
            var now = troop.Skills.Get(skill);
            if (now < last)
            {
                drops++;
                ctx.Log($"{skill.StringId} dropped {last} -> {now}");
            }
            last = now;
        }
        var clicks = 0;
        for (var i = 0; i < times; i++)
        {
            if (ReasonFor(action, troop, skill, Universal(ctx)) is { } why)
            {
                ctx.Log($"stopped after {clicks} click(s): {why}");
                break;
            }
            using (Select(troop, EquipmentIndex.Weapon0, -1, Universal(ctx)))
                ctx.Assert(action.Execute(skill), $"SkillIncrease did not run on {troop.StringId}");
            clicks++;
            Watch();
            var next = DateTime.UtcNow + every;
            while (DateTime.UtcNow < next) { Watch(); yield return null; }
        }
        ctx.Assert(clicks > 0, $"the editor allowed no click on {troop.StringId}'s {skill.StringId}");
        // The server's answers and snapshots come in over the next seconds: keep watching until they stop.
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(ctx.ArgInt("watchSeconds", 6));
        while (DateTime.UtcNow < until) { Watch(); yield return null; }
        ctx.Report("clicks", clicks);
        ctx.Report("drops", drops);
        ctx.Report("value", last);
        ctx.Assert(drops == 0, $"{troop.StringId}'s {skill.StringId} dropped back {drops} time(s) while clicking {clicks} times");
        ctx.Assert(last == start + clicks, $"{troop.StringId}'s {skill.StringId} ended at {last}, expected {start} + {clicks} clicks");
    }

    /// <summary>
    /// Any: the shared skill points pool (Retinues' SharedSkillPoolBehavior), which every custom troop earns into and
    /// spends from while the Shared Skill Points Pool option is on. With <c>heroName</c> it is that player clan's pool
    /// (read as that player, as Retinues reads it for them); without, this game's own clan's. With <c>set</c> it first
    /// sets the pool on this game (the server's in Coop, as XP earned there would). With <c>expected</c> it waits for
    /// that value: in Coop the pool is the server's, and a player's game reads its clan's pool from the server.
    /// </summary>
    private static IEnumerable<StepWait?> SharedPool(StepContext ctx)
    {
        var hero = ctx.HasArg("heroName") ? HeroArg(ctx) : null;
        int Read()
        {
            using (hero != null ? Player.ActAs(hero) : null)
                return SharedSkillPoolBehavior.SharedSkillPoints;
        }
        var before = Read();
        if (ctx.HasArg("set"))
            using (hero != null ? Player.ActAs(hero) : null)
                SharedSkillPoolBehavior.SharedSkillPoints = ctx.ArgInt("set");
        var what = hero != null ? $"{hero.Clan?.Name}'s skill points pool" : "this game's own skill points pool";
        if (ctx.HasArg("expected"))
            yield return ctx.Settled(() => Read(), what, ctx.ArgInt("expected"), timeout: Sync);
        else
            yield return ctx.Settled(() => Read(), what);
        ctx.Report("before", before);
        ctx.Report("value", Read());
    }

    /// <summary>
    /// Server: a player's troop earns XP for exactly one skill point, as a battle the player fought does: Retinues'
    /// SkillPointExperienceGain.ApplyXpToSkillPointProgress for <c>troop</c> in the party of <c>heroName</c>, with the
    /// XP that troop needs for a point there. With the Shared Skill Points Pool option on the point goes to that
    /// player clan's pool; with it off, to the troop. <c>expected</c> ("pool" or "troop") checks which one gained it.
    /// </summary>
    private static IEnumerable<StepWait?> EarnSkillPoint(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var troop = TroopArg(ctx);
        var party = hero.PartyBelongedTo?.Party ?? throw new StepFailedException($"{hero.Name} is in no party");
        const BindingFlags Any = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var type = typeof(SharedSkillPoolBehavior).Assembly.GetType("Retinues.Behaviors.Experience.SkillPointExperienceGain")
            ?? throw new StepFailedException("Retinues has no SkillPointExperienceGain");
        var required = type.GetMethod("GetXpRequiredForSkillPoint", Any)
            ?? throw new StepFailedException("SkillPointExperienceGain has no GetXpRequiredForSkillPoint");
        var apply = type.GetMethod("ApplyXpToSkillPointProgress", Any)
            ?? throw new StepFailedException("SkillPointExperienceGain has no ApplyXpToSkillPointProgress");
        var source = Enum.Parse(typeof(SkillXpSource), ctx.Arg("source", "ManualBattle"));
        var xp = (int)required.Invoke(null, new object[] { troop.Base, party })!;
        int Pool()
        {
            using (Player.ActAs(hero))
                return SharedSkillPoolBehavior.SharedSkillPoints;
        }
        var poolBefore = Pool();
        var ownBefore = SharedSkillPoolBehavior.SharedSkillPoints;
        var pointsBefore = troop.SkillPoints;
        apply.Invoke(null, new object[] { troop, party, xp, source });
        var pool = Pool();
        var points = troop.SkillPoints;
        ctx.Report("xp", xp);
        ctx.Report("name", troop.Name);
        ctx.Report("troopMessage", $"{troop.Name} earned a skill point");
        ctx.Report("poolBefore", poolBefore);
        ctx.Report("pool", pool);
        ctx.Report("pointsBefore", pointsBefore);
        ctx.Report("points", points);
        ctx.Report("ownPool", SharedSkillPoolBehavior.SharedSkillPoints);
        switch (ctx.Arg("expected", ""))
        {
            case "pool":
                ctx.Assert(pool == poolBefore + 1, $"{hero.Clan?.Name}'s pool went from {poolBefore} to {pool}, not up by one ({xp} XP)");
                ctx.Assert(points == pointsBefore, $"{troop.StringId}'s skill points went from {pointsBefore} to {points}");
                break;
            case "troop":
                ctx.Assert(points == pointsBefore + 1, $"{troop.StringId}'s skill points went from {pointsBefore} to {points}, not up by one ({xp} XP)");
                ctx.Assert(pool == poolBefore, $"{hero.Clan?.Name}'s pool went from {poolBefore} to {pool}");
                break;
        }
        if (hero.Clan != Hero.MainHero?.Clan)
            ctx.Assert(SharedSkillPoolBehavior.SharedSkillPoints == ownBefore,
                $"this game's own pool went from {ownBefore} to {SharedSkillPoolBehavior.SharedSkillPoints}");
        ctx.Report("value", ctx.Arg("expected", "") == "troop" ? points : pool);
        yield break;
    }

    /// <summary>
    /// Player: equips an item in a slot of the troop's first battle set (<c>slot</c>, an EquipmentIndex name, Head by
    /// default), as picking it in the equipment list does, and answers the purchase pop-up with Confirm. <c>item</c> is
    /// optional: without it, the cheapest item the editor allows there, other than the current one. Reports the
    /// item and the gold it cost (<c>cost</c>). With <c>unowned</c> "true" the pick also skips items the clan has in
    /// stock or wears already, so the edit is one the editor charges for.
    /// </summary>
    private static IEnumerable<StepWait?> Equip(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var slot = SlotArg(ctx);
        var action = Action("EquipItem");
        var current = troop.FirstBattleEquipment?.Get(slot)?.StringId;
        // With unowned "true", skip items the editor would not charge for: any the clan holds in stock or already
        // wears in some troop's set. A world earlier suites ran in may hold the cheapest item already.
        var owned = new HashSet<string>(StringComparer.Ordinal);
        if (ctx.Arg("unowned", "false") == "true")
        {
            var clan = WClan.Get(Hero.MainHero?.Clan) ?? throw new StepFailedException("this game's main hero has no clan");
            foreach (var t in clan.Troops.Where(t => t != null && !t.IsHero))
                foreach (var set in t.Equipments)
                    foreach (var worn in set.Items)
                        if (worn != null) owned.Add(worn.StringId);
        }
        WItem? item;
        using (Select(troop, slot, universal: Universal(ctx)))
        {
            item = ctx.HasArg("item")
                ? WItem.Get(ctx.Arg("item"))
                : MBObjectManager.Instance.GetObjectTypeList<ItemObject>()
                    .Where(i => i.Value > 0 && Equipment.IsItemFitsToSlot(slot, i) && i.StringId != current)
                    .OrderBy(i => i.Value).ThenBy(i => i.StringId)
                    .Select(i => WItem.Get(i))
                    .FirstOrDefault(w => w != null && action.Reason(w) == null && (owned.Count == 0 || (w.Stock == 0 && !owned.Contains(w.StringId))));
        }
        ctx.Assert(item != null, $"the editor allows no item in {troop.StringId}'s {slot}");
        var goldBefore = Player.Gold;
        ctx.Log($"equipping {item!.StringId} ({item.Value} value, stock {item.Stock}) in {slot}; gold {goldBefore}");
        foreach (var wait in RunAction(ctx, troop, "EquipItem", item, new[] { "y?" }, slot)) yield return wait;
        yield return ctx.Settled(() => troop.FirstBattleEquipment?.Get(slot)?.StringId, $"{troop.StringId}'s {slot}", item.StringId, timeout: Sync);
        yield return ctx.Settled(() => Player.Gold, "the player's gold");
        ctx.Report("item", item.StringId);
        ctx.Report("cost", goldBefore - Player.Gold);
        ctx.Report("value", Player.Gold);
    }

    /// <summary>Player: empties a slot of the troop's first battle set (<c>slot</c>), as the slot's unequip button does.</summary>
    private static IEnumerable<StepWait?> Unequip(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var slot = SlotArg(ctx);
        var item = troop.FirstBattleEquipment?.Get(slot)?.StringId;
        ctx.Assert(item != null, $"{troop.StringId}'s {slot} is empty already");
        foreach (var wait in RunAction(ctx, troop, "UnequipItem", slot, new[] { "y?" }, slot)) yield return wait;
        yield return ctx.Settled(() => troop.FirstBattleEquipment?.Get(slot)?.StringId ?? "", $"{troop.StringId}'s {slot}", "", timeout: Sync);
        ctx.Report("item", item);
        ctx.Report("value", item);
    }

    /// <summary>Player: switches a troop's gender with the editor's gender button and waits for it to hold.</summary>
    private static IEnumerable<StepWait?> ToggleGender(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var before = troop.Base.IsFemale;
        foreach (var wait in RunAction(ctx, troop, "ToggleGender", troop, Array.Empty<string>())) yield return wait;
        yield return ctx.Settled(() => troop.Base.IsFemale, $"{troop.StringId}'s gender", !before, timeout: Sync);
        ctx.Report("value", troop.Base.IsFemale ? "female" : "male");
    }

    /// <summary>
    /// Player: gives a troop a new battle set with the equipment page's add button, answering Copy or Empty
    /// (<c>answer</c>: "copy", the default, or "empty"). Reports the new set's index.
    /// </summary>
    private static IEnumerable<StepWait?> CreateSet(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var before = troop.Equipments.Count;
        var answer = ctx.Arg("answer", "copy") == "copy" ? "1" : "2";
        foreach (var wait in RunAction(ctx, troop, "CreateSet", false, new[] { answer })) yield return wait;
        yield return ctx.Settled(() => troop.Equipments.Count, $"{troop.StringId}'s equipment sets", before + 1, timeout: Sync);
        ctx.Report("value", troop.Equipments.Count - 1);
    }

    /// <summary>Player: deletes a troop's set (<c>set</c>, its index) with the equipment page's delete button, answering Confirm.</summary>
    private static IEnumerable<StepWait?> DeleteSet(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var before = troop.Equipments.Count;
        var set = ctx.ArgInt("set");
        ctx.Assert(set >= 0 && set < before, $"{troop.StringId} has {before} set(s), no set {set}");
        foreach (var wait in RunAction(ctx, troop, "DeleteSet", troop.Equipments[set].IsCivilian, new[] { "y" }, set: set)) yield return wait;
        yield return ctx.Settled(() => troop.Equipments.Count, $"{troop.StringId}'s equipment sets", before - 1, timeout: Sync);
        ctx.Report("value", troop.Equipments.Count);
    }

    /// <summary>
    /// Player: adds an upgrade target, as the editor's add-upgrade button does, to the first troop of <c>troop</c>'s
    /// tree that can take one, answering the name box (<c>name</c>) and the equipment choice with No Equipment.
    /// Reports the new troop's id as <c>value</c> and the troop it upgrades from as <c>parent</c>. With
    /// <c>expectedId</c>, the new troop must be that troop (a stub just freed).
    /// </summary>
    private static IEnumerable<StepWait?> AddUpgrade(StepContext ctx)
    {
        var root = TroopArg(ctx);
        var name = ctx.Arg("name");
        var action = Action("AddUpgradeTarget");
        var universal = Universal(ctx);
        var troop = root.Tree.FirstOrDefault(t => ReasonFor(action, t, t, universal) == null);
        ctx.Assert(troop != null, $"no troop in {root.StringId}'s tree can take an upgrade: {ReasonFor(action, root, root, universal)}");
        ctx.Report("parent", troop!.StringId);
        foreach (var wait in RunAction(ctx, troop, "AddUpgradeTarget", troop, universal ? new[] { "t:" + name } : new[] { "t:" + name, "2" })) yield return wait;
        WCharacter? added = null;
        yield return ctx.Until(() => (added = troop.UpgradeTargets.FirstOrDefault(t => t.Name == name)) != null, $"{troop.StringId} to have an upgrade named '{name}'", Sync);
        ctx.Report("value", added!.StringId);
        // A troop added right after a remove takes the stub that remove freed (COOP-PORT.md gap 6).
        if (ctx.HasArg("expectedId"))
            ctx.Assert(added.StringId == ctx.Arg("expectedId"), $"the new troop is {added.StringId}, not the freed stub {ctx.Arg("expectedId")}");
    }

    /// <summary>
    /// Player: removes a troop with the editor's delete button, answering Confirm, then waits until it is gone from its
    /// parent's upgrades (<c>parent</c>).
    /// </summary>
    private static IEnumerable<StepWait?> Remove(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var parent = WCharacter.Get(ctx.Arg("parent")) ?? throw new StepFailedException($"no troop '{ctx.Arg("parent")}'");
        var id = troop.StringId;
        foreach (var wait in RunAction(ctx, troop, "RemoveCharacter", troop, new[] { "y" })) yield return wait;
        yield return ctx.Until(() => parent.UpgradeTargets.All(t => t.StringId != id), $"{id} to be gone from {parent.StringId}'s upgrades", Sync);
        ctx.Report("value", string.Join(",", parent.UpgradeTargets.Select(t => t.StringId)));
    }

    // ---- unlocks ---------------------------------------------------------------------------------------------

    /// <summary>Server: an item of a slot (<c>slot</c>, Head by default) that is not unlocked yet, cheapest first.</summary>
    private static IEnumerable<StepWait?> LockedItem(StepContext ctx)
    {
        var slot = SlotArg(ctx);
        var item = MBObjectManager.Instance.GetObjectTypeList<ItemObject>()
            .Where(i => i.Value > 0 && Equipment.IsItemFitsToSlot(slot, i) && WItem.Get(i) is { IsUnlocked: false, UnlockProgress: 0 })
            .OrderBy(i => i.Value).ThenBy(i => i.StringId)
            .FirstOrDefault();
        ctx.Assert(item != null, $"every {slot} item is already unlocked");
        ctx.Report("value", item!.StringId);
        yield break;
    }

    /// <summary>
    /// Any: an item's stock (Retinues' WItem.Stock, the campaign's, which the server sends to players' games). With
    /// <c>add</c> (on the server) it first picks the item if none is given (<c>slot</c>, Body by default: the cheapest
    /// item for it), unlocks it and adds that many to its stock, so equipping it takes one from stock instead of gold.
    /// With <c>expected</c> it waits for that stock. Reports <c>item</c>.
    /// </summary>
    private static IEnumerable<StepWait?> StockStep(StepContext ctx)
    {
        WItem item;
        if (ctx.HasArg("item")) item = ItemArg(ctx);
        else
        {
            var slot = ctx.HasArg("slot") ? SlotArg(ctx) : EquipmentIndex.Body;
            var found = MBObjectManager.Instance.GetObjectTypeList<ItemObject>()
                .Where(i => i.Value > 0 && Equipment.IsItemFitsToSlot(slot, i))
                .OrderBy(i => i.Value).ThenBy(i => i.StringId)
                .Select(i => WItem.Get(i)).FirstOrDefault(w => w != null);
            item = found ?? throw new StepFailedException($"no item fits {slot}");
        }
        if (ctx.HasArg("add"))
        {
            if (!item.IsUnlocked) item.Unlock();
            item.IncreaseStock(ctx.ArgInt("add"));
        }
        if (ctx.HasArg("expected"))
            yield return ctx.Settled(() => item.Stock, $"{item.StringId}'s stock", ctx.ArgInt("expected"), timeout: Sync);
        else
            yield return ctx.Settled(() => item.Stock, $"{item.StringId}'s stock");
        ctx.Report("item", item.StringId);
        ctx.Report("value", item.Stock);
    }

    /// <summary>Server: unlocks an item for the campaign, as reaching its kill, workshop or discard count does.</summary>
    private static IEnumerable<StepWait?> Unlock(StepContext ctx)
    {
        var item = ItemArg(ctx);
        item.Unlock();
        ctx.Report("value", item.IsUnlocked);
        yield break;
    }

    /// <summary>
    /// Any: the starter items Retinues unlocks for a hero's clan culture (<c>heroName</c>). For each starter slot it
    /// counts the unlocked items of that culture (and, where the culture has too few, of no culture), as that hero (so the hero's own pool under Unlock
    /// Sharing), and fails when a slot has fewer than Retinues' DefaultUnlockedAmountPerSlot while an item Retinues could
    /// have given is still locked. Some pools are smaller than that amount: a Battanian highborn youth (Riding 5) can use
    /// one Battanian horse and no neutral one. Such a slot must have all of its pool, and is logged. Reports <c>culture</c>, <c>serverCulture</c> (the main hero's) and
    /// <c>lowest</c>. With <c>otherCulture</c> true (run it on the server), it fails when the hero's culture is the main
    /// hero's, where the check proves nothing for a joining player of another culture.
    /// </summary>
    private static IEnumerable<StepWait?> StarterItems(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var culture = hero.Clan?.Culture ?? throw new StepFailedException($"{hero.Name} has no clan culture");
        if (ctx.Arg("otherCulture", "false") == "true" && culture == Hero.MainHero?.Clan?.Culture)
            throw new StepFailedException($"{hero.Name}'s clan is {culture.StringId}, the same culture as the main hero's, so this proves nothing about other cultures");
        var target = Configuration.DefaultUnlockedAmountPerSlot.Value;
        var slots = new[]
        {
            EquipmentIndex.Head, EquipmentIndex.Cape, EquipmentIndex.Body, EquipmentIndex.Gloves, EquipmentIndex.Leg,
            EquipmentIndex.Horse, EquipmentIndex.HorseHarness, EquipmentIndex.Weapon0,
        };
        bool Own(WItem it) => it.Culture?.Base == culture;
        bool Mine(WItem it) => it.Culture?.Base == null || Own(it);
        // What Retinues may give for a slot: its rule written out here, not its picker called, so a picker that finds
        // nothing cannot pass as an empty pool.
        var troop = WCharacter.Get(culture.EliteBasicTroop ?? culture.BasicTroop)
            ?? throw new StepFailedException($"{culture.StringId} has no basic troop to pick starter items for");
        var maxTier = Math.Max(0, Math.Min(6, Configuration.DefaultUnlockedItemMaxTier.Value));
        var pools = slots.ToDictionary(sl => sl, sl => WItem.GetEquipmentsForSlot(sl)
            .Where(it => Mine(it) && it.Tier <= maxTier && it.IsEquippableByCharacter(troop)
                && (troop.IsFemale || !ItemRandomizer.InvalidTokensForMale.Any(t => it.StringId.ToLowerInvariant().Contains(t))))
            .ToList());
        if (pools.Values.All(pool => pool.Count == 0))
            throw new StepFailedException($"no starter items exist for {culture.StringId}, so this proves nothing");
        string Short()
        {
            using (Player.ActAs(hero))
                return string.Join(", ", slots
                    .Where(sl => (WItem.GetUnlockedItems(sl).Count(Own) < target && pools[sl].Any(it => Own(it) && !it.IsUnlocked))
                        || (WItem.GetUnlockedItems(sl).Count(Mine) < target && pools[sl].Any(it => !it.IsUnlocked)))
                    .Select(sl => $"{sl}={WItem.GetUnlockedItems(sl).Count(Own)} own, {WItem.GetUnlockedItems(sl).Count(Mine)} with neutral (still locked: {pools[sl].Count(it => !it.IsUnlocked)} of {pools[sl].Count})"));
        }
        if (ctx.Arg("expected", "true") == "true")
        {
            // Waits up to 25 s, then fails naming the short slots (a timeout alone would not say which).
            var until = DateTime.UtcNow.AddSeconds(25);
            yield return ctx.Until(() => Short().Length == 0 || DateTime.UtcNow > until, $"{culture.Name} starter items for {hero.Name}", Sync);
            if (Short() is { Length: > 0 } shortSlots)
                throw new StepFailedException($"{hero.Name} is short of {culture.StringId} starter items ({target} a slot): {shortSlots}");
        }
        var lowest = int.MaxValue;
        using (Player.ActAs(hero))
            foreach (var sl in slots)
            {
                var n = WItem.GetUnlockedItems(sl).Count(Mine);
                ctx.Log($"{sl}: {WItem.GetUnlockedItems(sl).Count(Own)} own, {n} unlocked {culture.StringId}/neutral item(s), {pools[sl].Count(it => it.IsUnlocked)} of the {pools[sl].Count} a starter troop may get");
                lowest = Math.Min(lowest, n);
            }
        ctx.Report("culture", culture.StringId);
        ctx.Report("serverCulture", Hero.MainHero?.Clan?.Culture?.StringId ?? "");
        ctx.Report("lowest", lowest);
        ctx.Report("value", Short().Length == 0);
    }

    /// <summary>
    /// Whether an item (<c>item</c>) is unlocked here, settled; with <c>expected</c>, it must be that. Unlocks are the
    /// campaign's, shared by every player, so in Coop a compare checks the server's unlock reached the player.
    /// </summary>
    private static IEnumerable<StepWait?> IsUnlocked(StepContext ctx)
    {
        var item = ItemArg(ctx);
        if (ctx.HasArg("expected"))
            yield return ctx.Settled(() => item.IsUnlocked, $"whether {item.StringId} is unlocked", ctx.Arg("expected") == "true", timeout: Sync);
        else
            yield return ctx.Settled(() => item.IsUnlocked, $"whether {item.StringId} is unlocked");
        ctx.Report("progress", item.UnlockProgress);
        ctx.Report("value", item.IsUnlocked);
    }

    /// <summary>
    /// Player: discards <c>count</c> of an item (<c>item</c>; "auto" = Retinues' RequiredDiscardsToUnlock) from the
    /// party's inventory, as dragging it to the discard side and pressing Done does. With UnlockItemsThroughDiscards on,
    /// Retinues counts discards toward unlocks.
    /// </summary>
    private static IEnumerable<StepWait?> Discard(StepContext ctx)
    {
        var item = ItemArg(ctx).Base;
        var count = ctx.Arg("count", "auto") == "auto" ? (int)Configuration.RequiredDiscardsToUnlock : ctx.ArgInt("count");
        var party = MobileParty.MainParty.ItemRoster;
        yield return ctx.Until(() => party.GetItemNumber(item) >= count, $"the party to hold {count} {item.StringId} (holds {party.GetItemNumber(item)})", Sync);
        var before = party.GetItemNumber(item);
        var stack = party.Where(e => e.EquipmentElement.Item == item).OrderByDescending(e => e.Amount).First();

        InventoryScreenHelper.OpenScreenAsInventory();
        yield return ctx.Until(() => InventoryScreenHelper.GetActiveInventoryState() != null, "the inventory screen to open", TimeSpan.FromSeconds(20));
        var logic = InventoryScreenHelper.GetActiveInventoryState().InventoryLogic;
        logic.AddTransferCommand(TransferCommand.Transfer(count, InventoryLogic.InventorySide.PlayerInventory, InventoryLogic.InventorySide.OtherInventory,
            stack, EquipmentIndex.None, EquipmentIndex.None, Hero.MainHero.CharacterObject));
        // Exactly what the screen's Done does (docs/WRITING-TEST-MODULES.md: the stash's Done).
        InventoryScreenHelper.CloseScreen(false);
        yield return ctx.Until(() => !(ActiveState is InventoryState), "the inventory screen to close", TimeSpan.FromSeconds(20));
        yield return ctx.Settled(() => party.GetItemNumber(item), $"the party's {item.StringId}", before - count, timeout: Sync);
        ctx.Report("value", count);
    }

    // ---- volunteers and recruits ---------------------------------------------------------------------------------

    /// <summary>
    /// Server (single player): puts the player's party at a town's gate, so the player can enter it. In Coop use
    /// party.toTownGate, which moves it through Coop.
    /// </summary>
    private static IEnumerable<StepWait?> ToTown(StepContext ctx)
    {
        var party = HeroArg(ctx).PartyBelongedTo ?? throw new StepFailedException("the hero has no party");
        var town = Settlement.Find(ctx.Arg("town")) ?? throw new StepFailedException($"no settlement '{ctx.Arg("town")}'");
        party.GetType().GetProperty("Position")!.SetValue(party, town.GatePosition);
        yield return ctx.Until(() => party.Position.Distance(town.GatePosition) < 1f, $"the party at {town.StringId}'s gate", Sync);
        ctx.Report("value", town.StringId);
    }

    /// <summary>
    /// Player: picks the town menu's Recruit Volunteers option, as its button does, and waits for the screen to change.
    /// Retinues 2.0 swaps the volunteers for the player's own troops in that option's consequence (and puts them back
    /// when the town menu opens again). The party must be in the town (settlement.enter).
    /// </summary>
    private static IEnumerable<StepWait?> OpenRecruit(StepContext ctx)
    {
        var menu = Campaign.Current.CurrentMenuContext ?? throw new StepFailedException("no game menu is open (enter the town first)");
        var option = menu.GameMenu.MenuOptions.FirstOrDefault(o => o.IdString.IndexOf("recruit_volunteers", StringComparison.OrdinalIgnoreCase) >= 0)
            ?? throw new StepFailedException($"menu {menu.GameMenu.StringId} has no recruit option: " + string.Join(", ", menu.GameMenu.MenuOptions.Select(o => o.IdString)));
        ctx.Log($"menu {menu.GameMenu.StringId}: {option.IdString}");
        Campaign.Current.GameMenuManager.RunConsequencesOfMenuOption(menu, menu.GameMenu.MenuOptions.ToList().IndexOf(option));
        yield return ctx.Delay(TimeSpan.FromSeconds(2));
        ctx.Report("value", option.IdString);
    }

    /// <summary>
    /// The volunteers on offer in a town (<c>town</c>): how many are custom troops. Retinues 2.0 swaps the volunteers
    /// for the player's own troops while the player is in the town's menu, so enter it first (settlement.enter). With
    /// <c>expected</c> "custom", at least one must be.
    /// </summary>
    private static IEnumerable<StepWait?> Volunteers(StepContext ctx)
    {
        var town = Settlement.Find(ctx.Arg("town")) ?? throw new StepFailedException($"no settlement '{ctx.Arg("town")}'");
        IEnumerable<CharacterObject> All() => town.Notables.SelectMany(n => n.VolunteerTypes ?? Array.Empty<CharacterObject>()).Where(c => c != null);
        int Custom() => All().Count(c => WCharacter.Get(c)?.IsCustom == true);
        if (ctx.Arg("expected", "") == "custom")
            yield return ctx.Until(() => Custom() > 0, $"a custom volunteer in {town.StringId} ({string.Join(",", All().Select(c => c.StringId))})", Sync);
        yield return ctx.Settled(() => string.Join(",", All().Select(c => c.StringId)), $"{town.StringId}'s volunteers");
        ctx.Report("custom", Custom());
        ctx.Report("value", string.Join(",", All().Select(c => c.StringId)));
    }

    /// <summary>
    /// Player, Coop: recruits one volunteer of the settlement the party is in, as the recruit screen's Done does on a
    /// Coop player's game (Coop replaces RecruitmentVM.OnDone with its own message carrying the cart), then waits for
    /// the hire to land and reports the troop that joined (<c>value</c>) and the troop that was in the slot
    /// (<c>offered</c>).
    /// </summary>
    private static IEnumerable<StepWait?> Recruit(StepContext ctx)
    {
        var settlement = Settlement.CurrentSettlement ?? throw new StepFailedException("the party is in no settlement: run settlement.enter first");
        var slot = settlement.Notables
            .SelectMany(n => (n.VolunteerTypes ?? Array.Empty<CharacterObject>()).Select((c, i) => (Hero: n, Troop: c, Index: i)))
            .Where(s => s.Troop != null)
            .OrderByDescending(s => WCharacter.Get(s.Troop)?.IsCustom == true)
            .FirstOrDefault();
        ctx.Assert(slot.Troop != null, $"no notable in {settlement.StringId} has a volunteer");
        var roster = MobileParty.MainParty.MemberRoster;
        var before = Counts(roster);

        var messageType = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("GameInterface.Services.TroopRosters.Messages.RecruitmentAttempted", false)).FirstOrDefault(x => x != null)
            ?? throw new StepFailedException("Coop's RecruitmentAttempted is not loaded (run this in Coop)");
        var brokerType = messageType.Assembly.GetType("Common.Messaging.MessageBroker", false)
            ?? AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Common.Messaging.MessageBroker", false)).First(x => x != null);
        var cart = new[] { (slot.Hero, slot.Troop, slot.Index) };
        var message = Activator.CreateInstance(messageType, MobileParty.MainParty, (IEnumerable<(Hero, CharacterObject, int)>)cart);
        var broker = brokerType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)!.GetValue(null);
        brokerType.GetMethod("Publish")!.MakeGenericMethod(messageType).Invoke(broker, new[] { (object)typeof(Steps), message });
        ctx.Log($"recruiting {slot.Troop.StringId} from {slot.Hero.Name} (slot {slot.Index}) in {settlement.StringId}");

        CharacterObject? Joined() => Counts(roster).FirstOrDefault(kv => kv.Value > (before.TryGetValue(kv.Key, out var b) ? b : 0)).Key;
        yield return ctx.Until(() => Joined() != null, "a recruit to join the party", Sync);
        yield return ctx.Settled(() => string.Join(",", Counts(roster).OrderBy(kv => kv.Key.StringId).Select(kv => kv.Key.StringId + "=" + kv.Value)), "the party's troops");
        ctx.Report("offered", slot.Troop.StringId);
        ctx.Report("value", Joined()?.StringId);
    }

    /// <summary>Whether a troop (<c>troop</c>) is a custom troop ("custom") or not ("culture"); with <c>expected</c>, it must be that.</summary>
    private static IEnumerable<StepWait?> TroopKind(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var kind = troop.IsCustom ? "custom" : "culture";
        ctx.Log($"{troop.StringId} '{troop.Name}' is a {kind} troop");
        if (ctx.HasArg("expected"))
            ctx.Assert(kind == ctx.Arg("expected"), $"{troop.StringId} '{troop.Name}' is a {kind} troop, expected {ctx.Arg("expected")}");
        ctx.Report("value", kind);
        yield break;
    }

    // ---- errors ----------------------------------------------------------------------------------------------

    // ---- doctrines -----------------------------------------------------------------------------------------

    /// <summary>
    /// Any: a doctrine's state (<c>doctrine</c>, its id). With <c>heroName</c> it is that player clan's state, read as
    /// that player, as Retinues reads it for them; without, this game's own clan's. With <c>setProgress</c> it first
    /// sets the progress (as Retinues' loader does), and with <c>setAcquired</c> whether it is acquired; with <c>expectedAcquired</c> ("true" or "false") and
    /// <c>expectedProgress</c> it waits for those (in Coop a player's game reads its clan's doctrines from the server).
    /// Reports the state as one line, for comparing sides.
    /// </summary>
    private static IEnumerable<StepWait?> DoctrineStep(StepContext ctx)
    {
        var doctrine = DoctrineArg(ctx);
        var hero = ctx.HasArg("heroName") ? HeroArg(ctx) : null;
        bool Acquired() { using (hero != null ? Player.ActAs(hero) : null) return doctrine.IsAcquired; }
        int Progress() { using (hero != null ? Player.ActAs(hero) : null) return doctrine.Progress; }
        string Read()
        {
            using (hero != null ? Player.ActAs(hero) : null)
                return $"{doctrine.Id} acquired={doctrine.IsAcquired} progress={doctrine.Progress} state={doctrine.GetState()}";
        }
        if (ctx.HasArg("setProgress"))
            using (hero != null ? Player.ActAs(hero) : null)
                doctrine.ForceSet(ctx.ArgInt("setProgress"));
        if (ctx.HasArg("setAcquired"))
            using (hero != null ? Player.ActAs(hero) : null)
                doctrine.IsAcquired = ctx.Arg("setAcquired") == "true";
        var whose = hero != null ? $"{hero.Clan?.Name}'s" : "this game's own clan's";
        if (ctx.HasArg("expectedAcquired"))
        {
            var want = ctx.Arg("expectedAcquired") == "true";
            yield return ctx.Until(() => Acquired() == want, $"{whose} {doctrine.Id} to be {(want ? "" : "not ")}acquired ({Read()})", Sync);
        }
        if (ctx.HasArg("expectedProgress"))
            yield return ctx.Settled(() => Progress(), $"{whose} {doctrine.Id} progress", ctx.ArgInt("expectedProgress"), timeout: Sync);
        yield return ctx.Settled(() => Read(), $"{whose} {doctrine.Id}");
        ctx.Report("acquired", Acquired());
        ctx.Report("progress", Progress());
        ctx.Report("value", Read());
    }

    /// <summary>
    /// Player: acquires a doctrine (<c>doctrine</c>) with the doctrines page's Acquire button, answering its confirm
    /// pop-up (<c>answers</c>, "y" by default). Waits for the editor to allow it (in Coop the progress comes from the
    /// server), then for the doctrine to be acquired and the player's gold to drop by its money cost. <c>troop</c> is
    /// any of the clan's troops, for the editor's selection.
    /// </summary>
    private static IEnumerable<StepWait?> AcquireDoctrine(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var doctrine = DoctrineArg(ctx);
        var action = Action("Acquire");
        string? reason = null;
        yield return ctx.Until(() => (reason = ReasonFor(action, troop, doctrine)) == null,
            $"the editor to allow acquiring {doctrine.Id} (refused: {reason}; progress {doctrine.Progress})", Sync);
        var gold = Player.Gold;
        var cost = doctrine.MoneyCost;
        foreach (var wait in RunAction(ctx, troop, "Acquire", doctrine, Answers(ctx.Arg("answers", "y")))) yield return wait;
        yield return ctx.Until(() => doctrine.IsAcquired, $"{doctrine.Id} to be acquired", Sync);
        yield return ctx.Settled(() => Player.Gold, "the player's gold", gold - cost, timeout: Sync);
        ctx.Report("cost", cost);
        ctx.Report("influenceCost", doctrine.InfluenceCost);
        ctx.Report("goldBefore", gold);
        ctx.Report("gold", Player.Gold);
        ctx.Report("value", doctrine.IsAcquired);
    }

    /// <summary>
    /// Any: a feat's progress (<c>feat</c>, its id), for <c>heroName</c>'s clan or this game's own, as
    /// <see cref="DoctrineStep"/> reads. <c>set</c> sets it first; <c>expected</c> waits for a number, or "some" for
    /// any progress at all.
    /// </summary>
    private static IEnumerable<StepWait?> FeatStep(StepContext ctx)
    {
        var id = ctx.Arg("feat");
        var feat = DoctrinesRegistry.GetFeat(id) ?? throw new StepFailedException($"Retinues has no feat '{id}'");
        var hero = ctx.HasArg("heroName") ? HeroArg(ctx) : null;
        int Read() { using (hero != null ? Player.ActAs(hero) : null) return feat.Progress; }
        if (ctx.HasArg("set"))
            using (hero != null ? Player.ActAs(hero) : null)
                feat.ForceSet(ctx.ArgInt("set"));
        var what = $"{(hero != null ? $"{hero.Clan?.Name}'s" : "this game's own clan's")} {id} progress";
        var expected = ctx.Arg("expected", "");
        if (expected == "some")
            yield return ctx.Until(() => Read() > 0, $"{what} above 0", Sync);
        else if (expected.Length > 0)
            yield return ctx.Settled(() => Read(), what, ctx.ArgInt("expected"), timeout: Sync);
        else
            yield return ctx.Settled(() => Read(), what);
        ctx.Report("target", feat.Target);
        ctx.Report("value", Read());
    }

    /// <summary>
    /// Server: fires the campaign's daily tick event once (CampaignEvents.DailyTickEvent), as a new day does, so
    /// behaviors' daily handlers run: Retinues' daily feats among them, once per player in Coop.
    /// </summary>
    private static IEnumerable<StepWait?> DailyTick(StepContext ctx)
    {
        var tick = CampaignEvents.DailyTickEvent;
        var invoke = tick.GetType().GetMethod("Invoke", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null)
            ?? throw new StepFailedException($"{tick.GetType().Name} has no Invoke()");
        invoke.Invoke(tick, null);
        ctx.Report("value", "fired");
        yield break;
    }

    /// <summary>
    /// Any: runs Retinues' own in-game tests (its Tests.RunAllTests; compiled into its Debug builds only) for a group
    /// (<c>group</c>) and passes when every one of them did. Dumps the runner's summary.
    /// </summary>
    private static IEnumerable<StepWait?> OwnTests(StepContext ctx)
    {
        const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var type = typeof(Player).Assembly.GetType("Retinues.Tests.Tests")
            ?? throw new StepFailedException("this Retinues has no in-game tests (they are in its Debug builds only)");
        var run = type.GetMethod("RunAllTests", Any) ?? throw new StepFailedException("Retinues' Tests has no RunAllTests");
        var group = ctx.Arg("group", "");
        var summary = (string?)run.Invoke(null, new object?[] { group.Length == 0 ? null : group, null, false }) ?? "";
        ctx.Dump("summary", summary);
        var last = type.GetProperty("LastRun", Any)?.GetValue(null) ?? throw new StepFailedException("Retinues' Tests kept no LastRun");
        int Count(string name) => (int)(last.GetType().GetProperty(name)?.GetValue(last) ?? -1);
        var passed = Count("Passed");
        var failed = Count("Failed");
        ctx.Report("passed", passed);
        ctx.Report("failed", failed);
        ctx.Report("skipped", Count("Skipped"));
        ctx.Assert(passed > 0, $"no test of group '{group}' passed: {summary}");
        ctx.Assert(failed == 0, $"{failed} of Retinues' own tests failed: {summary}");
        ctx.Report("value", passed);
        yield break;
    }

    private static Doctrine DoctrineArg(StepContext ctx)
    {
        var id = ctx.Arg("doctrine");
        return Doctrine.Get(id) ?? throw new StepFailedException($"Retinues has no doctrine '{id}'");
    }

    // ---- library import ------------------------------------------------------------------------------------

    /// <summary>
    /// Player: imports a troop from the editor's library, as its Import button does. Builds an export of <c>troop</c>
    /// (Retinues' CharacterExporter), changes it, writes it to this game's library folder, then runs
    /// ImportLibraryItem on it and answers its pop-ups: the troop to replace (<c>target</c>, <c>troop</c> by
    /// default), then the confirm. The change: <c>skill</c> set to <c>value</c> ("+N" from the troop's own, "cap+N"
    /// above the target's skill cap, or a number), and/or <c>item</c> put in <c>slot</c> of the first battle set.
    /// <c>expected</c> is "applied" (the target then holds the change) or "refused" (the target then holds what it
    /// held before; in Coop the server refuses it and the player's game takes the server's troop back). Reports the
    /// messages a refusal shows, for game.sawMessage.
    /// </summary>
    private static IEnumerable<StepWait?> ImportTroop(StepContext ctx)
    {
        var source = TroopArg(ctx);
        var target = ctx.HasArg("target") ? WCharacter.Get(ctx.Arg("target")) ?? throw new StepFailedException($"no troop '{ctx.Arg("target")}'") : source;
        if (!CharacterExporter.TryBuildExport(source, out var doc, out var error))
            throw new StepFailedException($"Retinues cannot export {source.StringId}: {error}");

        SkillObject? skill = null;
        int? wanted = null;
        var cap = SkillRules.GetSkillCap(target);
        if (ctx.HasArg("skill"))
        {
            skill = SkillArg(ctx);
            var element = doc.Descendants("Skill_" + skill.StringId).FirstOrDefault()
                ?? throw new StepFailedException($"the export of {source.StringId} has no Skill_{skill.StringId}");
            var own = source.Skills.Get(skill);
            var text = ctx.Arg("value");
            wanted = text.StartsWith("cap", StringComparison.Ordinal) ? cap + int.Parse(text.Substring(3).TrimStart('+'), CultureInfo.InvariantCulture)
                : text.StartsWith("+", StringComparison.Ordinal) ? own + int.Parse(text.Substring(1), CultureInfo.InvariantCulture)
                : int.Parse(text, CultureInfo.InvariantCulture);
            element.Value = wanted.Value.ToString(CultureInfo.InvariantCulture);
            ctx.Report("skillBefore", target.Skills.Get(skill));
        }
        string? itemName = null;
        if (ctx.HasArg("item"))
        {
            var item = ItemArg(ctx);
            itemName = item.Name;
            var slot = (int)SlotArg(ctx);
            var code = doc.Descendants("MEquipment")
                .FirstOrDefault(e => (string?)e.Element("IsCivilianAttribute") != "true")?.Element("CodeAttribute")
                ?? throw new StepFailedException($"the export of {source.StringId} has no battle set");
            var marker = $"+{slot}-";
            var at = code.Value.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0) throw new StepFailedException($"the export's battle set has no slot {slot}: {code.Value}");
            var start = at + marker.Length;
            var end = code.Value.IndexOf('-', start);
            code.Value = code.Value.Substring(0, start) + item.StringId + code.Value.Substring(end);
        }

        var folder = ExportLibrary.ExportDirectory;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"mltest-import-{Guid.NewGuid():N}.xml");
        doc.Save(path);
        try
        {
            var read = typeof(ExportLibrary).GetMethod("TryRead", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new StepFailedException("Retinues' ExportLibrary has no TryRead");
            var args = new object?[] { path, null };
            if (!(bool)read.Invoke(null, args)! || args[1] is not ExportLibrary.Entry entry)
                throw new StepFailedException($"Retinues cannot read the export it wrote: {path}");

            int index;
            using (Select(target))
            {
                var targets = typeof(LibraryController).GetMethod("GetTroopImportTargets", BindingFlags.Static | BindingFlags.NonPublic)
                    ?? throw new StepFailedException("Retinues' LibraryController has no GetTroopImportTargets");
                var list = ((System.Collections.IEnumerable)targets.Invoke(null, new object?[] { EditorState.Instance.Faction })!).Cast<WCharacter>().ToList();
                index = list.FindIndex(t => t.StringId == target.StringId);
                ctx.Assert(index >= 0, $"{target.StringId} is not among the import's targets ({string.Join(", ", list.Select(t => t.StringId))})");
            }

            var before = Describe(target);
            ctx.Dump("before", before);
            var answers = ctx.Arg("answers", $"s:{index}|y|y?|y?");
            foreach (var wait in RunAction(ctx, target, "ImportLibraryItem", entry, Answers(answers))) yield return wait;
            // A successful import opens the editor on the imported troop.
            yield return ctx.Delay(TimeSpan.FromSeconds(1));
            var manager = TaleWorlds.Core.Game.Current?.GameStateManager;
            if (manager?.ActiveState is EditorGameState)
            {
                manager.PopState();
                yield return ctx.Until(() => !(ActiveState is EditorGameState), "the troop editor to close", TimeSpan.FromSeconds(10));
            }

            switch (ctx.Arg("expected", "applied"))
            {
                case "applied":
                    if (skill != null)
                        yield return ctx.Settled(() => target.Skills.Get(skill), $"{target.StringId}'s {skill.StringId}", wanted!.Value, timeout: Sync);
                    else
                        yield return ctx.Until(() => Describe(target) != before, $"{target.StringId} to change", Sync);
                    break;
                case "refused":
                    yield return ctx.Settled(() => Describe(target), $"{target.StringId}", before, timeout: Sync);
                    break;
                default:
                    throw new StepFailedException($"expected must be applied or refused, not '{ctx.Arg("expected")}'");
            }
            ctx.Dump("after", Describe(target));
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }

        ctx.Report("cap", cap);
        if (skill != null)
        {
            ctx.Report("wanted", wanted!.Value);
            ctx.Report("skill", target.Skills.Get(skill));
            ctx.Report("capMessage", $"{skill.Name} {wanted.Value} is over the cap of {cap}");
        }
        if (itemName != null)
            ctx.Report("itemMessage", $"{source.Name}: {itemName} (");
        ctx.Report("value", Describe(target));
    }

    /// <summary>
    /// Errors and exceptions Retinues wrote to its own log since retinues.health ran, or since this
    /// game started: the log carries over from earlier runs. <c>ignore</c>:
    /// text that marks an error this suite expects (written to the evidence, not failed on).
    /// </summary>
    private static IEnumerable<StepWait?> NoErrors(StepContext ctx)
    {
        var ignore = ctx.Arg("ignore", "");
        bool Ignored(string line) => ignore.Length > 0 && line.IndexOf(ignore, StringComparison.OrdinalIgnoreCase) >= 0;
        var start = ctx.State.TryGetValue("retinues.logStart", out var s) && s is long l ? l : 0L;
        var gameStart = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        bool BeforeThisGame(string line) =>
            line.Length > 20 && line[20] == ']' && string.CompareOrdinal(line.Substring(1, 19), gameStart) < 0;
        var errors = new List<string>();
        var evidence = new List<string>(); // each error with the stack lines that follow it
        if (File.Exists(LogFile))
        {
            using var stream = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (start <= stream.Length) stream.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(stream);
            string? line;
            var inError = false;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.StartsWith("[", StringComparison.Ordinal)) inError = false;
                if ((line.Contains("] [Error] ") || line.Contains("] [Critical] ")) && !BeforeThisGame(line) && !Ignored(line))
                {
                    errors.Add(line);
                    evidence.Add(line);
                    inError = true;
                }
                else if (inError && evidence.Count < 2000) evidence.Add(line);
            }
        }
        if (errors.Count > 0) ctx.Dump("retinues-errors", string.Join(Environment.NewLine, evidence));
        ctx.Assert(errors.Count == 0, $"Retinues logged {errors.Count} error(s) this run; first: {errors.FirstOrDefault()}");
        ctx.Report("value", errors.Count);
        yield break;
    }

    // ---- running editor actions ---------------------------------------------------------------------------------

    /// <summary>
    /// Runs a named editor action on a troop of the player's, as the editor's button does: selects the troop's
    /// faction, the troop, its set (<paramref name="set"/>, else its first battle set) and slot in a Player-mode editor
    /// state, checks the action allows the argument, runs it, and answers its pop-ups in order.
    /// </summary>
    /// <remarks>
    /// Answers use Retinues' own recording format: "y"/"n" (Confirm/Cancel), "1"/"2" (the first or second of two
    /// choices), "t:text" (a name box), "s:index" (a list). An answer ending in "?" is for a pop-up that may not come
    /// (a purchase pop-up shows only when the item costs gold); a notice in its place is left to the run, which closes
    /// notices itself.
    /// </remarks>
    private static IEnumerable<StepWait?> RunAction(StepContext ctx, WCharacter troop, string name, object? arg, IReadOnlyList<string> answers,
        EquipmentIndex slot = EquipmentIndex.Weapon0, int set = -1)
    {
        var action = Action(name);
        var popups = new PopupWatch();
        // The pop-ups' callbacks read the editor's selection (the troop, its set), so it stays until they are answered.
        var selection = Select(troop, slot, set, Universal(ctx));
        try
        {
            var reason = action.Reason(arg);
            ctx.Assert(reason == null, $"the editor refuses {name} on {troop.StringId}: {reason}");
            ctx.Log($"{name}({Show(arg)}) on {troop.StringId}");
            ctx.Assert(action.Execute(arg), $"{name} did not run on {troop.StringId}");
            foreach (var answer in answers)
            {
                var optional = answer.EndsWith("?", StringComparison.Ordinal);
                var text = optional ? answer.Substring(0, answer.Length - 1) : answer;
                if (optional)
                {
                    var until = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                    while (!popups.Any && DateTime.UtcNow < until) yield return null;
                    if (!popups.Any)
                    {
                        ctx.Log($"no pop-up for the optional answer '{text}'");
                        continue;
                    }
                }
                else
                {
                    yield return ctx.Until(() => popups.Any, $"{name}'s pop-up for the answer '{text}'", TimeSpan.FromSeconds(10));
                }
                var popup = popups.Take();
                // A notice (one button, such as Retinues' "Import Refused") is closed by the run itself, as the player
                // would; answering it here races that and can wait for a pop-up already gone.
                if (optional && IsNotice(popup))
                {
                    ctx.Log($"notice '{Title(popup)}': left to the run");
                    continue;
                }
                foreach (var wait in UntilShown(ctx, popup)) yield return wait;
                ctx.Log($"pop-up '{Title(popup)}': {text}");
                Answer(popup, text);
                yield return null;
            }
            // An unexpected question left open pauses the game and leaves the edit unsent.
            var grace = DateTime.UtcNow + TimeSpan.FromSeconds(1);
            while (DateTime.UtcNow < grace) yield return null;
            while (popups.Any)
            {
                var extra = popups.Take();
                if (IsNotice(extra))
                {
                    ctx.Log($"notice '{Title(extra)}': left to the run");
                    continue;
                }
                throw new StepFailedException($"{name} asked '{Title(extra)}' with no answer given for it");
            }
        }
        finally
        {
            popups.Dispose();
            selection.Dispose();
        }
    }

    /// <summary>Whether a step edits in the Universal Editor (<c>universal</c> "true"), as for a culture's troop.</summary>
    private static bool Universal(StepContext ctx) => ctx.Arg("universal", "false") == "true";

    /// <summary>
    /// Selects a troop in an editor state for the length of the scope, as the editor shows it: Player mode on the
    /// troop's clan or kingdom, or with <paramref name="universal"/> the Universal Editor on its culture.
    /// </summary>
    private static IDisposable Select(WCharacter troop, EquipmentIndex slot = EquipmentIndex.Weapon0, int set = -1, bool universal = false)
    {
        if (universal)
            EditorState.Reset(EditorLaunchArgs.Universal(troop.Culture, troop));
        else
            EditorState.Reset(EditorLaunchArgs.Player(troop.AssignedMapFaction ?? Player.Clan, troop));
        var state = EditorState.Instance;
        var sets = troop.Equipments;
        state.Equipment = set >= 0 && set < sets.Count ? sets[set] : troop.FirstBattleEquipment;
        state.Slot = slot;
        // The editor keeps its state while it is open; a step leaves nothing behind for the next one to trip on.
        return new Scope(() => EditorState.ClearInstance());
    }

    private static IControllerAction Action(string name) =>
        ControllerActions.Find(name) ?? throw new StepFailedException($"this Retinues has no editor action '{name}'");

    /// <summary>Why the editor refuses an action on a troop (as its button's tooltip says), or null.</summary>
    private static string? ReasonFor(IControllerAction action, WCharacter troop, object? arg, bool universal = false)
    {
        using (Select(troop, universal: universal)) return action.Reason(arg)?.ToString();
    }

    private static IReadOnlyList<string> Answers(string text) =>
        text.Length == 0 ? Array.Empty<string>() : text.Split('|');

    private static object? Decode(Type type, string text)
    {
        if (type == typeof(bool)) return text == "true" || text == "1";
        if (type == typeof(int)) return int.Parse(text, CultureInfo.InvariantCulture);
        if (type == typeof(string)) return text;
        if (type.IsEnum) return Enum.Parse(type, text);
        if (type == typeof(WCharacter)) return WCharacter.Get(text) ?? throw new StepFailedException($"no troop '{text}'");
        if (type == typeof(WItem)) return WItem.Get(text) ?? throw new StepFailedException($"no item '{text}'");
        if (type == typeof(Doctrine)) return Doctrine.Get(text) ?? throw new StepFailedException($"no doctrine '{text}'");
        if (type == typeof(SkillObject)) return MBObjectManager.Instance.GetObject<SkillObject>(text) ?? throw new StepFailedException($"no skill '{text}'");
        throw new StepFailedException($"retinues.action cannot pass a {type.Name}");
    }

    private static string Show(object? arg) => arg switch
    {
        null => "",
        WCharacter c => c.StringId,
        WItem i => i.StringId,
        MBObjectBase o => o.StringId,
        _ => arg.ToString(),
    };

    // ---- pop-ups -------------------------------------------------------------------------------------------------

    /// <summary>The pop-ups the game shows while it is alive (yes/no, name boxes, lists), in order.</summary>
    private sealed class PopupWatch : IDisposable
    {
        private readonly Queue<object> _shown = new();

        public PopupWatch()
        {
            InformationManager.OnShowInquiry += OnInquiry;
            InformationManager.OnShowTextInquiry += OnText;
            MBInformationManager.OnShowMultiSelectionInquiry += OnMulti;
        }

        public bool Any => _shown.Count > 0;
        public object Take() => _shown.Dequeue();

        private void OnInquiry(InquiryData data, bool pause, bool priority) => _shown.Enqueue(data);
        private void OnText(TextInquiryData data, bool pause, bool priority) => _shown.Enqueue(data);
        private void OnMulti(MultiSelectionInquiryData data, bool pause, bool priority) => _shown.Enqueue(data);

        public void Dispose()
        {
            InformationManager.OnShowInquiry -= OnInquiry;
            InformationManager.OnShowTextInquiry -= OnText;
            MBInformationManager.OnShowMultiSelectionInquiry -= OnMulti;
        }
    }

    /// <summary>One button and nothing to choose: the run closes these as the player would (game.noErrors' notices).</summary>
    private static bool IsNotice(object popup) => popup is InquiryData d && d.IsNegativeOptionShown != d.IsAffirmativeOptionShown;

    private static string Title(object popup) => popup switch
    {
        InquiryData d => d.TitleText,
        TextInquiryData t => t.TitleText,
        MultiSelectionInquiryData m => m.TitleText,
        _ => popup.GetType().Name,
    };

    /// <summary>Answers a pop-up as its button does (see <see cref="RunAction"/> for the answers).</summary>
    private static void Answer(object popup, string answer)
    {
        InformationManager.HideInquiry();
        switch (popup)
        {
            case InquiryData d when answer is "y" or "1":
                d.AffirmativeAction?.Invoke();
                return;
            case InquiryData d when answer is "n" or "2":
                d.NegativeAction?.Invoke();
                return;
            case TextInquiryData t when answer.StartsWith("t:", StringComparison.Ordinal):
                t.AffirmativeAction?.Invoke(answer.Substring(2));
                return;
            case TextInquiryData t when answer == "n":
                t.NegativeAction?.Invoke();
                return;
            case MultiSelectionInquiryData m when answer.StartsWith("s:", StringComparison.Ordinal):
                var index = int.Parse(answer.Substring(2), CultureInfo.InvariantCulture);
                m.AffirmativeAction?.Invoke(new List<InquiryElement> { m.InquiryElements[index] });
                return;
            case MultiSelectionInquiryData m when answer == "n":
                m.NegativeAction?.Invoke(new List<InquiryElement>());
                return;
            default:
                throw new StepFailedException($"cannot answer '{Title(popup)}' ({popup.GetType().Name}) with '{answer}'");
        }
    }

    /// <summary>
    /// Waits until a pop-up is the one on screen (the game shows one at a time and queues the rest), so HideInquiry
    /// closes it and not one in front of it. Where the active pop-up cannot be read (no Gauntlet UI), goes on at once.
    /// </summary>
    private static IEnumerable<StepWait?> UntilShown(StepContext ctx, object data)
    {
        var field = ActiveQuery.Value;
        if (field == null) yield break;
        yield return ctx.Until(() => ReferenceEquals(field.GetValue(null), data) || (AnswerNewTroops(ctx) && false), $"the pop-up '{Title(data)}' to be on screen", TimeSpan.FromSeconds(60));
    }

    /// <summary>
    /// A Coop player's game: answers "&lt;clan or kingdom&gt; Troops" with OK when it is the pop-up on screen. The server
    /// sends it when a first fief gives a faction its troops, and until it is answered every later pop-up waits behind it.
    /// </summary>
    private static bool AnswerNewTroops(StepContext ctx)
    {
        if (ActiveQuery.Value?.GetValue(null) is not InquiryData { IsAffirmativeOptionShown: true, IsNegativeOptionShown: true } d
            || d.TitleText?.EndsWith(" Troops", StringComparison.Ordinal) != true) return false;
        Answer(d, "n");
        ctx.Log($"answered '{d.TitleText}' with '{d.NegativeText}'");
        return true;
    }

    private static readonly Lazy<FieldInfo?> ActiveQuery = new(() => AppDomain.CurrentDomain.GetAssemblies()
        .Where(a => a.GetName().Name == "TaleWorlds.MountAndBlade.GauntletUI")
        .Select(a => a.GetType("TaleWorlds.MountAndBlade.GauntletUI.GauntletQueryManager", false))
        .FirstOrDefault(t => t != null)
        ?.GetField("_activeQueryData", BindingFlags.Static | BindingFlags.NonPublic));

    /// <summary>Retinues' "Welcome to Retinues" prompt, its own Gauntlet layer (internal types, by reflection).</summary>
    private static class PresetPrompt
    {
        private static Type? Layer => typeof(Player).Assembly.GetType("Retinues.Interface.Services.Popups.MultiChoicePopupLayer", false);

        public static bool IsOpen => Layer?.GetField("_layer", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) != null;

        public static void Close() => Layer?.GetMethod("Close", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(null, null);
    }

    // ---- retinue unlocks --------------------------------------------------------------------------------------

    /// <summary>
    /// Server: adds retinue unlock progress (<c>amount</c>, of RetinuesBehavior.UnlockProgressTarget) for a culture
    /// (<c>culture</c>; "other" = the first main culture other than the clan's whose retinue the hero's clan has not
    /// unlocked) to a hero's clan (<c>heroName</c>), as winning a tournament does, with its progress message. Reaching
    /// the target unlocks the culture's retinue and raises the New Retinue pop-up. In Coop the server has no screen, so
    /// the message and pop-up go to that player's game. Reports the culture (<c>culture</c>) and its progress.
    /// </summary>
    private static IEnumerable<StepWait?> AddProgress(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var behavior = RetinuesBehavior.Instance ?? throw new StepFailedException("Retinues' RetinuesBehavior is not running");
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var type = typeof(RetinuesBehavior);
        var add = type.GetMethod("AddProgress", Any) ?? throw new StepFailedException("RetinuesBehavior has no AddProgress");
        var isUnlocked = type.GetMethod("IsUnlocked", Any, null, new[] { typeof(string) }, null)
            ?? throw new StepFailedException("RetinuesBehavior has no IsUnlocked(string)");
        var getProgress = type.GetMethod("GetProgress", Any, null, new[] { typeof(string) }, null)
            ?? throw new StepFailedException("RetinuesBehavior has no GetProgress(string)");
        var sourceType = type.GetNestedType("RetinueProgressSource", Any)
            ?? throw new StepFailedException("RetinuesBehavior has no RetinueProgressSource");
        var source = Enum.Parse(sourceType, "TournamentWon");
        using (Player.ActAs(hero))
        {
            var id = ctx.Arg("culture", "other");
            if (id == "other")
                id = MBObjectManager.Instance.GetObjectTypeList<CultureObject>()
                    .Where(c => c.IsMainCulture && c != hero.Clan?.Culture && !(bool)isUnlocked.Invoke(behavior, new object[] { c.StringId })!)
                    .Select(c => c.StringId).OrderBy(c => c, StringComparer.Ordinal).FirstOrDefault()
                    ?? throw new StepFailedException($"{hero.Clan?.Name} has every main culture's retinue unlocked");
            var culture = WCulture.Get(id) ?? throw new StepFailedException($"no culture '{id}'");
            var before = (int)getProgress.Invoke(behavior, new object[] { id })!;
            add.Invoke(behavior, new object[] { culture, ctx.ArgInt("amount"), source, true });
            var after = (int)getProgress.Invoke(behavior, new object[] { id })!;
            ctx.Assert(after > before, $"{id}'s retinue progress went from {before} to {after}");
            ctx.Report("culture", id);
            ctx.Report("before", before);
            ctx.Report("unlocked", (bool)isUnlocked.Invoke(behavior, new object[] { id })!);
            ctx.Report("value", after);
        }
        yield break;
    }

    /// <summary>
    /// Player: waits for a pop-up whose title contains <c>title</c> to be on screen and answers it (<c>answer</c>, "y"
    /// by default: the first button, as Retinues' OK is). Reads the pop-up on screen, so it finds one raised before the
    /// step began.
    /// </summary>
    private static IEnumerable<StepWait?> Popup(StepContext ctx)
    {
        var title = ctx.Arg("title");
        var field = ActiveQuery.Value ?? throw new StepFailedException("this game cannot show pop-ups (no Gauntlet UI)");
        InquiryData? shown = null;
        yield return ctx.Until(() =>
        {
            shown = field.GetValue(null) as InquiryData;
            return shown?.TitleText?.IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0;
        }, $"a pop-up titled '{title}'", TimeSpan.FromSeconds(ctx.ArgInt("timeoutSeconds", 30)));
        var answer = ctx.Arg("answer", "y");
        ctx.Report("text", shown!.Text);
        Answer(shown, answer);
        ctx.Log($"answered '{shown.TitleText}' with '{answer}'");
        yield return ctx.Until(() => !ReferenceEquals(field.GetValue(null), shown), $"the pop-up '{title}' to close", Sync);
        ctx.Report("value", shown.TitleText);
    }

    // ---- converting into retinues --------------------------------------------------------------------------

    /// <summary>
    /// Any: a retinue of a hero's clan (<c>heroName</c>) and a troop that converts into it (its first conversion
    /// source), as the party screen offers them. Reports <c>retinue</c> and <c>source</c>.
    /// </summary>
    private static IEnumerable<StepWait?> Conversion(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var clan = WClan.Get(hero.Clan) ?? throw new StepFailedException($"{hero.Name} has no clan");
        // endOfTree: a source with no upgrades of its own (it can only go on by converting into the retinue).
        var endOfTree = ctx.HasArg("endOfTree") && ctx.Arg("endOfTree") == "true";
        bool Fits(WCharacter t) => !endOfTree || (t.Base.UpgradeTargets?.Length ?? 0) == 0;
        WCharacter? retinue = null;
        yield return ctx.Until(() => (retinue = clan.RosterRetinues.FirstOrDefault(r => r.ConversionSources?.Any(Fits) == true)) != null,
            $"{clan.Name} to have a retinue that {(endOfTree ? "an end-of-tree troop" : "troops")} convert into", Sync);
        var source = retinue!.ConversionSources.Where(Fits).OrderBy(t => t.StringId, StringComparer.Ordinal).First();
        ctx.Report("retinue", retinue.StringId);
        ctx.Report("source", source.StringId);
        ctx.Report("value", $"{source.StringId} -> {retinue.StringId}");
    }

    /// <summary>
    /// Server: adds <c>count</c> of a troop (<c>troop</c>) to a hero's party (<c>heroName</c>), each with <c>xp</c>
    /// experience, as recruiting and battles do. With <c>makeRoom</c> "true" the party's other troops (not heroes) leave
    /// first, so the added ones fit its size limit.
    /// </summary>
    private static IEnumerable<StepWait?> AddTroops(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var party = hero.PartyBelongedTo ?? throw new StepFailedException($"{hero.Name} has no party");
        var troop = TroopArg(ctx).Base;
        var count = ctx.ArgInt("count", 1);
        // makeRoom: troops desert from a party over its size limit on the daily tick, so a suite that counts troops
        // across one first drops what earlier suites in the same world left in the party.
        if (ctx.HasArg("makeRoom") && ctx.Arg("makeRoom") == "true")
        {
            foreach (var e in party.MemberRoster.GetTroopRoster().Where(e => !e.Character.IsHero).ToList())
                party.MemberRoster.AddToCounts(e.Character, -e.Number, woundedCount: -e.WoundedNumber);
            ctx.Assert(party.MemberRoster.TotalManCount + count <= party.Party.PartySizeLimit, $"{party.Name} holds {party.Party.PartySizeLimit}, too few for {count} more");
        }
        party.MemberRoster.AddToCounts(troop, count);
        var xp = ctx.ArgInt("xp", 0);
        if (xp > 0) party.MemberRoster.AddXpToTroop(troop, xp * count);
        // An upgrade into a mounted troop takes a horse from the party's inventory: with upgradeTo, add what that
        // troop's upgrade needs, one per troop.
        if (ctx.HasArg("upgradeTo"))
        {
            var target = WCharacter.Get(ctx.Arg("upgradeTo")) ?? throw new StepFailedException($"no troop '{ctx.Arg("upgradeTo")}'");
            var category = target.Base.UpgradeRequiresItemFromCategory;
            if (category != null)
            {
                var item = MBObjectManager.Instance.GetObjectTypeList<ItemObject>()
                    .Where(i => i.ItemCategory == category && !i.NotMerchandise)
                    .OrderBy(i => i.Value).ThenBy(i => i.StringId, StringComparer.Ordinal).FirstOrDefault()
                    ?? throw new StepFailedException($"no item of category {category.StringId} to add");
                party.ItemRoster.AddToCounts(item, count);
                ctx.Report("item", item.StringId);
            }
        }
        ctx.Report("value", CountIn(party.MemberRoster, troop));
        yield break;
    }

    /// <summary>
    /// Any: how many of a troop (<c>troop</c>) are in a hero's party (<c>heroName</c>). With <c>expected</c> it waits
    /// for that count.
    /// </summary>
    private static IEnumerable<StepWait?> PartyCount(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var party = hero.PartyBelongedTo ?? throw new StepFailedException($"{hero.Name} has no party");
        var troop = TroopArg(ctx).Base;
        if (ctx.HasArg("expected"))
            yield return ctx.Settled(() => CountIn(party.MemberRoster, troop), $"{troop.StringId} in {party.Name}", ctx.ArgInt("expected"), timeout: Sync);
        else
            yield return ctx.Settled(() => CountIn(party.MemberRoster, troop), $"{troop.StringId} in {party.Name}");
        ctx.Report("value", CountIn(party.MemberRoster, troop));
    }

    /// <summary>
    /// Player: upgrades <c>count</c> (1 by default) of a troop (<c>troop</c>) in the main party into <c>target</c> on
    /// the party screen, as its upgrade button does, then presses Done. The target is a retinue (Retinues offers it as
    /// an extra upgrade target there) or "first", the troop's own first upgrade target. In Coop the party screen runs on the player's game, and Coop sends the
    /// roster's changes to the server.
    /// </summary>
    private static IEnumerable<StepWait?> ConvertTroops(StepContext ctx)
    {
        var troop = TroopArg(ctx).Base;
        var targetId = ctx.Arg("target");
        // "first": the troop's own first upgrade target (a plain upgrade, not into a retinue).
        if (targetId == "first")
            targetId = troop.UpgradeTargets?.FirstOrDefault(t => t != null)?.StringId
                ?? throw new StepFailedException($"{troop.StringId} has no upgrade target");
        ctx.Report("target", targetId);
        var count = ctx.ArgInt("count", 1);
        var roster = MobileParty.MainParty.MemberRoster;
        yield return ctx.Until(() => CountIn(roster, troop) >= count, $"{count} {troop.StringId} in the main party", Sync);

        var campaign = typeof(PartyScreenLogic).Assembly;
        var helper = campaign.GetTypes().FirstOrDefault(t => (t.Name == "PartyScreenHelper" || t.Name == "PartyScreenManager")
            && t.GetMethod("OpenScreenAsNormal", BindingFlags.Static | BindingFlags.Public) != null)
            ?? throw new StepFailedException("no OpenScreenAsNormal on PartyScreenHelper or PartyScreenManager");
        var open = helper.GetMethod("OpenScreenAsNormal", BindingFlags.Static | BindingFlags.Public)!;
        open.Invoke(null, open.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray());
        yield return ctx.Until(() => ActiveState is PartyState, "the party screen", Sync);
        var state = (PartyState)ActiveState!;
        // Retinues adds the retinue to the troop's upgrade targets when the screen's view of the troop is made.
        yield return ctx.Until(() => troop.UpgradeTargets?.Any(t => t?.StringId == targetId) == true,
            $"the party screen to offer {targetId} as an upgrade of {troop.StringId}", Sync);
        ctx.Report("offers", string.Join(",", troop.UpgradeTargets.Select(t => t?.StringId)));
        var logic = state.PartyScreenLogic;
        var side = PartyScreenLogic.PartyRosterSide.Right;
        var members = logic.MemberRosters[(int)side];
        var index = members.FindIndexOfTroop(troop);
        var targetIndex = Array.FindIndex(troop.UpgradeTargets, t => t?.StringId == targetId);
        var target = troop.UpgradeTargets[targetIndex];
        var beforeSource = CountIn(members, troop);
        var beforeTarget = CountIn(roster, target);
        var command = new PartyScreenLogic.PartyCommand();
        command.FillForUpgradeTroop(side, PartyScreenLogic.TroopType.Member, troop, count, targetIndex, index);
        var why = UpgradeConditions(logic, members, troop, target, targetIndex, command);
        ctx.Report("conditions", why);
        logic.AddCommand(command);
        var screenTarget = CountIn(members, target);
        ctx.Report("screenTarget", screenTarget);
        ctx.Assert(CountIn(members, troop) == beforeSource - count,
            $"the party screen upgraded {count} {troop.StringId}: it went from {beforeSource} to {CountIn(members, troop)}, {targetId} is {screenTarget} ({why})");
        var done = typeof(PartyScreenLogic).GetMethod("DoneLogic", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new StepFailedException("PartyScreenLogic has no DoneLogic");
        done.Invoke(logic, done.GetParameters().Select(p => p.ParameterType == typeof(bool) ? (object)false : null).ToArray());
        var close = helper.GetMethod("ClosePartyPresentation", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (ActiveState is PartyState && DateTime.UtcNow < until) yield return null;
        if (ActiveState is PartyState && close != null)
            close.Invoke(null, close.GetParameters().Select(p => p.ParameterType == typeof(bool) ? (object)false : null).ToArray());
        yield return ctx.Until(() => ActiveState is not PartyState, "the party screen to close", Sync);
        yield return ctx.Settled(() => CountIn(roster, target), $"{targetId} in the main party", beforeTarget + count, timeout: Sync);
        ctx.Report("source", CountIn(roster, troop));
        ctx.Report("sourceBefore", beforeSource);
        ctx.Report("value", CountIn(roster, target));
    }

    /// <summary>
    /// Any: the experience a troop (<c>troop</c>) holds in a hero's (<c>heroName</c>) party, as <c>value</c>. With
    /// <c>min</c> it waits for at least that much and fails without it.
    /// </summary>
    private static IEnumerable<StepWait?> PartyXp(StepContext ctx)
    {
        var party = HeroArg(ctx).PartyBelongedTo ?? throw new StepFailedException("the hero has no party");
        var troop = TroopArg(ctx).Base;
        int Xp() { var i = party.MemberRoster.FindIndexOfTroop(troop); return i < 0 ? -1 : party.MemberRoster.GetElementXp(i); }
        if (ctx.HasArg("min"))
        {
            var min = ctx.ArgInt("min");
            var until = DateTime.UtcNow + Sync;
            while (Xp() < min && DateTime.UtcNow < until) yield return null;
            ctx.Assert(Xp() >= min, $"{troop.StringId} in {party.Name} holds {Xp()} XP, expected at least {min}");
        }
        ctx.Report("count", CountIn(party.MemberRoster, troop));
        ctx.Report("value", Xp());
    }

    /// <summary>
    /// Server: fires the daily party tick for a hero's (<c>heroName</c>) party <c>times</c> times (1 by default), as a
    /// day passing does: daily troop training runs on it, and so does desertion from a party over its size limit. Reports
    /// the party's <c>limit</c>, <c>sizeBefore</c> and <c>sizeAfter</c>, and logs its troops before and after.
    /// </summary>
    private static IEnumerable<StepWait?> DailyTickParty(StepContext ctx)
    {
        var party = HeroArg(ctx).PartyBelongedTo ?? throw new StepFailedException("the hero has no party");
        var tick = CampaignEvents.DailyTickPartyEvent;
        var invoke = tick.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(m => m.Name == "Invoke" && m.GetParameters().Length == 1)
            ?? throw new StepFailedException($"{tick.GetType().Name} has no Invoke(party)");
        var times = ctx.ArgInt("times", 1);
        string Roster() => string.Join(", ", party.MemberRoster.GetTroopRoster().Select(e => $"{e.Character.StringId}={e.Number}"));
        ctx.Report("limit", party.Party.PartySizeLimit);
        ctx.Report("sizeBefore", party.MemberRoster.TotalManCount);
        ctx.Log($"before: {party.MemberRoster.TotalManCount} of {party.Party.PartySizeLimit}, morale {party.Morale:0}: {Roster()}");
        for (var i = 0; i < times; i++) invoke.Invoke(tick, new object[] { party });
        ctx.Report("sizeAfter", party.MemberRoster.TotalManCount);
        ctx.Log($"after: {party.MemberRoster.TotalManCount} of {party.Party.PartySizeLimit}, morale {party.Morale:0}: {Roster()}");
        ctx.Report("value", times);
        yield break;
    }

    /// <summary>
    /// Any: custom troops that share their equipment roster or skill container with another character (by identity),
    /// as <c>value</c> (a count) and <c>shared</c> (which troop shares what with whom). Cloning hands a copy its
    /// source's roster and container by reference, and Retinues detaches them where it clones; a copy that still holds
    /// its vanilla source's gets that troop's gear or skills written over whenever its own are applied (report
    /// tp1g-x47q-b3qz-d1zq: a hosted save's vanilla Vlandian tree broke). With <c>heroName</c> it also reports that
    /// hero's culture's basic troop as <c>cultureRoot</c>. With <c>expectNone</c> "true" it fails when any is shared.
    /// </summary>
    private static IEnumerable<StepWait?> SharedState(StepContext ctx)
    {
        if (ctx.HasArg("heroName"))
            ctx.Report("cultureRoot", HeroArg(ctx).Culture?.BasicTroop?.StringId);
        var rosterField = typeof(BasicCharacterObject).GetField("_equipmentRoster", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new StepFailedException("BasicCharacterObject has no _equipmentRoster");
        var skillsField = typeof(BasicCharacterObject).GetField("DefaultCharacterSkills", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new StepFailedException("BasicCharacterObject has no DefaultCharacterSkills");
        var characters = MBObjectManager.Instance.GetObjectTypeList<CharacterObject>().ToList();
        var shared = new List<string>();
        foreach (var (what, field) in new[] { ("equipment", rosterField), ("skills", skillsField) })
        {
            var holders = new Dictionary<object, List<string>>(new IdentityComparer());
            foreach (var c in characters)
            {
                var held = field.GetValue(c);
                if (held == null) continue;
                if (!holders.TryGetValue(held, out var list)) holders[held] = list = new List<string>();
                list.Add(c.StringId);
            }
            foreach (var c in characters)
            {
                var wc = WCharacter.Get(c);
                if (wc == null || wc.IsHero || !wc.IsCustom) continue;
                var held = field.GetValue(c);
                if (held == null || holders[held].Count < 2) continue;
                shared.Add($"{c.StringId} {what} with {string.Join(",", holders[held].Where(id => id != c.StringId).Take(5))}");
            }
        }
        shared.Sort(StringComparer.Ordinal);
        ctx.Log(shared.Count == 0 ? "no custom troop shares its equipment roster or skill container" : string.Join("; ", shared));
        ctx.Report("shared", string.Join("; ", shared));
        ctx.Report("value", shared.Count);
        if (ctx.Arg("expectNone", "false") == "true")
            ctx.Assert(shared.Count == 0, $"{shared.Count} shared: {string.Join("; ", shared.Take(10))}");
        yield break;
    }

    /// <summary>
    /// Any: how Retinues sees a hero's (<c>heroName</c>) party: whether a multiplayer integration names the players,
    /// whether the hero is a player, whether the party is a player's own party and the game's main party, and whether
    /// it is a lord party. <c>value</c> is whether Retinues counts it as a player's party; with <c>expected</c> it
    /// fails on a different answer.
    /// </summary>
    private static IEnumerable<StepWait?> PlayerPartyStep(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var party = hero.PartyBelongedTo ?? throw new StepFailedException($"{hero.Name} has no party");
        var isPlayerParty = TroopOwners.IsPlayerParty(party);
        ctx.Report("multiplayer", TroopOwners.IsMultiplayer);
        ctx.Report("playerHero", TroopOwners.IsPlayerHero(hero));
        ctx.Report("mainParty", party.IsMainParty);
        ctx.Report("lordParty", party.IsLordParty);
        ctx.Report("leaderMatches", party.LeaderHero == hero && hero.PartyBelongedTo == party);
        ctx.Log($"{party.Name}: multiplayer {TroopOwners.IsMultiplayer}, player hero {TroopOwners.IsPlayerHero(hero)}, main {party.IsMainParty}, lord {party.IsLordParty}, leader {party.LeaderHero?.Name}, player party {isPlayerParty}");
        ctx.Report("value", isPlayerParty);
        if (ctx.HasArg("expected"))
            ctx.Assert(isPlayerParty.ToString().ToLowerInvariant() == ctx.Arg("expected"), $"{party.Name}: IsPlayerParty is {isPlayerParty}, expected {ctx.Arg("expected")}");
        yield break;
    }

    private sealed class IdentityComparer : IEqualityComparer<object>
    {
        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);
        public int GetHashCode(object obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>
    /// Any: whether a troop (<c>troop</c>) in a hero's (<c>heroName</c>) party may still gain combat experience, as
    /// <c>value</c> (with the most it may gain as <c>max</c>). With <c>expected</c> it fails on a different answer.
    /// </summary>
    private static IEnumerable<StepWait?> CanGainXp(StepContext ctx)
    {
        var party = HeroArg(ctx).PartyBelongedTo ?? throw new StepFailedException("the hero has no party");
        var troop = TroopArg(ctx).Base;
        var can = MobilePartyHelper.CanTroopGainXp(party.Party, troop, out var max);
        ctx.Report("max", max);
        if (ctx.HasArg("expected"))
            ctx.Assert(can.ToString().ToLowerInvariant() == ctx.Arg("expected"), $"{troop.StringId} in {party.Name}: CanTroopGainXp is {can} (max {max}), expected {ctx.Arg("expected")}");
        ctx.Report("value", can);
        yield break;
    }

    /// <summary>
    /// Any: a troop's (<c>troop</c>) skill points and its progress toward the next, as <c>points</c> and <c>value</c>.
    /// With <c>abovePoints</c> (and <c>aboveXp</c>) it fails unless the troop has earned past that reading.
    /// </summary>
    private static IEnumerable<StepWait?> SkillPointXp(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        if (ctx.HasArg("min"))
        {
            var min = ctx.ArgInt("min");
            ctx.Assert(troop.SkillPointsExperience >= min,
                $"the troop holds {troop.SkillPointsExperience} skill-point XP, expected at least {min}");
        }
        if (ctx.HasArg("abovePoints"))
        {
            // Progress past an earlier reading (points, then XP toward the next point): XP that made a point resets to less.
            int points = ctx.ArgInt("abovePoints"), xp = ctx.ArgInt("aboveXp", 0);
            ctx.Assert(troop.SkillPoints > points || (troop.SkillPoints == points && troop.SkillPointsExperience > xp),
                $"the troop holds {troop.SkillPoints} skill points and {troop.SkillPointsExperience} XP, no more than the {points} and {xp} before");
        }
        ctx.Report("points", troop.SkillPoints);
        ctx.Report("value", troop.SkillPointsExperience);
        yield break;
    }

    /// <summary>
    /// Any: a hero's (<c>heroName</c>) Leadership level and its skill experience, as <c>value</c> (level) and
    /// <c>xp</c>. With <c>maxLevel</c> it fails when Leadership is above it (an upgrade must not jump the skill).
    /// </summary>
    private static IEnumerable<StepWait?> HeroLeadership(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var level = hero.GetSkillValue(DefaultSkills.Leadership);
        var xp = hero.HeroDeveloper?.GetSkillXpProgress(DefaultSkills.Leadership) ?? -1;
        ctx.Report("xp", xp);
        ctx.Report("heroXp", hero.HeroDeveloper?.TotalXp ?? -1);
        ctx.Report("level", hero.Level);
        if (ctx.HasArg("maxLevel"))
            ctx.Assert(level <= ctx.ArgInt("maxLevel"), $"{hero.Name}'s Leadership is {level} (above {ctx.Arg("maxLevel")}), skill xp {xp}, hero xp {hero.HeroDeveloper?.TotalXp}");
        ctx.Report("value", level);
        yield break;
    }

    /// <summary>What the party screen checks before an upgrade: experience, gold, a required item, its own validation.</summary>
    private static string UpgradeConditions(PartyScreenLogic logic, TroopRoster members, CharacterObject troop, CharacterObject target,
        int targetIndex, PartyScreenLogic.PartyCommand command)
    {
        var parts = new List<string>();
        void Try(string name, Func<object?> read)
        {
            try { parts.Add($"{name}={read()}"); }
            catch (Exception e) { parts.Add($"{name}=!{e.GetType().Name}: {e.Message}"); }
        }
        var party = MobileParty.MainParty.Party;
        Try("xp", () => members.GetElementXp(members.FindIndexOfTroop(troop)));
        Try("xpCost", () => troop.GetUpgradeXpCost(party, targetIndex));
        Try("goldCost", () => Campaign.Current.Models.PartyTroopUpgradeModel.GetGoldCostForUpgrade(party, troop, target));
        Try("gold", () => Hero.MainHero.Gold);
        Try("needsItem", () => target.UpgradeRequiresItemFromCategory?.StringId ?? "-");
        Try("targets", () => string.Join(",", troop.UpgradeTargets.Select(t => t?.StringId)));
        foreach (var name in new[] { "ValidateCommand", "IsUpgradeTroopValid", "CanUpgradeTroop" })
        {
            var m = typeof(PartyScreenLogic).GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (m == null) continue;
            var ps = m.GetParameters();
            if (ps.Length == 1 && ps[0].ParameterType == typeof(PartyScreenLogic.PartyCommand))
                Try(name, () => m.Invoke(logic, new object[] { command }));
            else
                parts.Add($"{name}({string.Join(",", ps.Select(x => x.ParameterType.Name))})");
        }
        return string.Join("; ", parts);
    }

    private static int CountIn(TroopRoster roster, CharacterObject troop) =>
        roster.GetTroopRoster().Where(e => e.Character == troop).Sum(e => e.Number);

    // ---- co-op snapshot cost --------------------------------------------------------------------------------

    /// <summary>
    /// Any: what the port's co-op snapshots cost, for a hero's clan (<c>heroName</c>) and the kingdom it is in, if any
    /// (COOP-PORT.md gap 8). Calls Retinues.Compatibility.Coop's internals by reflection and times them with a
    /// Stopwatch; reports medians in milliseconds. On the server: Capture of each faction (20 runs), its payload in UTF-8
    /// bytes and its troop count; one CoopSnapshots.Tick with nothing changed and its 5 s timer forced past (10 runs);
    /// CoopItems' capture and tick, and the settings payload and its tick, the same way. On a player's game: Apply of
    /// each faction's payload (5 runs), captured here (the server sends the same troops). Reports everything as one
    /// line in <c>value</c>.
    /// </summary>
    private static IEnumerable<StepWait?> SnapshotCost(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var asm = typeof(Player).Assembly;
        const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        Type Need(string name) => asm.GetType("Retinues.Compatibility.Coop." + name, false) ?? throw new StepFailedException($"Retinues has no {name}");
        var snapshots = Need("CoopSnapshots");
        var items = Need("CoopItems");
        var bridge = Need("CoopBridge");
        MethodInfo Method(Type t, string name, int args) => t.GetMethods(S).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == args)
            ?? throw new StepFailedException($"{t.Name} has no {name}({args})");
        FieldInfo Field(Type t, string name) => t.GetField(name, S) ?? throw new StepFailedException($"{t.Name} has no {name}");

        var factions = new List<object>();
        var clan = WClan.Get(hero.Clan) ?? throw new StepFailedException($"{hero.Name} has no clan");
        factions.Add(clan);
        if (hero.Clan?.Kingdom != null && WKingdom.Get(hero.Clan.Kingdom) is { } kingdom) factions.Add(kingdom);
        var capture = Method(snapshots, "Capture", 1);
        var troopsOf = Method(snapshots, "TroopsOf", 1);
        var keyOf = Method(snapshots, "KeyOf", 1);
        // A port that sends only changes captures to an object and builds the whole payload (what a joining player
        // gets) with Whole; an earlier one captures straight to the payload.
        var whole = snapshots.GetMethods(S).FirstOrDefault(m => m.Name == "Whole" && m.GetParameters().Length == 1);
        string Payload(object faction)
        {
            var captured = capture.Invoke(null, new[] { faction });
            return captured as string ?? (string)(whole ?? throw new StepFailedException("CoopSnapshots.Capture returns no payload and there is no Whole"))
                .Invoke(null, new[] { captured })!;
        }

        var parts = new List<string>();
        void Part(string name, object value)
        {
            parts.Add($"{name}={value}");
            ctx.Report(name, value?.ToString());
        }
        static double Median(int runs, Action action)
        {
            var times = new List<double>();
            var watch = new System.Diagnostics.Stopwatch();
            for (int i = 0; i < runs; i++)
            {
                watch.Restart();
                action();
                watch.Stop();
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            var mid = times.Count / 2;
            return Math.Round(times.Count % 2 == 1 ? times[mid] : (times[mid - 1] + times[mid]) / 2, 3);
        }
        static int Bytes(string? text) => text == null ? 0 : Encoding.UTF8.GetByteCount(text);

        foreach (var faction in factions)
        {
            var key = (string)keyOf.Invoke(null, new[] { faction })!;
            var name = key.StartsWith("kingdom:", StringComparison.Ordinal) ? "kingdom" : "clan";
            var payload = Payload(faction);
            var troops = ((System.Collections.IEnumerable)troopsOf.Invoke(null, new[] { faction })!).Cast<object>().Count();
            Part($"{name}Troops", troops);
            Part($"{name}Bytes", Bytes(payload));
            if (Coop.IsClient)
            {
                var apply = Method(snapshots, "Apply", 2);
                void Apply(string p) => apply.Invoke(null, new object[] { key, p });
                // A port that skips unchanged troops keeps what it last applied; clearing that makes an apply full.
                var applied = snapshots.GetField("Applied", S)?.GetValue(null) as System.Collections.IDictionary;
                var changed = WithOneTroopRenamed(payload);
                Apply(payload);
                Part($"{name}ApplyFullMs", Median(5, () => { applied?.Clear(); Apply(payload); }));
                Apply(payload);
                Part($"{name}ApplyUnchangedMs", Median(5, () => Apply(payload)));
                if (changed != null)
                {
                    var flip = false;
                    Part($"{name}ApplyOneChangedMs", Median(6, () => { flip = !flip; Apply(flip ? changed : payload); }));
                }
                Apply(payload);
            }
            else
                Part($"{name}CaptureMs", Median(20, () => Payload(faction)));
        }

        if (!Coop.IsClient)
        {
            // One full tick with nothing changed: the 5 s timer forced past, so it captures every owner faction to
            // compare with what it last sent. A first tick sends anything not sent yet.
            var lastCheck = Field(snapshots, "_lastCheck");
            var tick = Method(snapshots, "Tick", 0);
            lastCheck.SetValue(null, DateTime.MinValue);
            tick.Invoke(null, null);
            Part("snapshotTickMs", Median(10, () => { lastCheck.SetValue(null, DateTime.MinValue); tick.Invoke(null, null); }));

            var itemsCapture = Method(items, "Capture", 0);
            Part("itemsBytes", Bytes((string?)itemsCapture.Invoke(null, null)));
            Part("itemsCaptureMs", Median(20, () => itemsCapture.Invoke(null, null)));
            var itemsCheck = Field(items, "_lastCheck");
            var itemsTick = Method(items, "Tick", 0);
            itemsCheck.SetValue(null, DateTime.MinValue);
            itemsTick.Invoke(null, null);
            Part("itemsTickMs", Median(10, () => { itemsCheck.SetValue(null, DateTime.MinValue); itemsTick.Invoke(null, null); }));

            var settings = Method(bridge, "SettingsForJoin", 0);
            string Settings() => string.Join("\n", (IEnumerable<string>)settings.Invoke(null, null)!);
            Part("settingsBytes", Bytes(Settings()));
            Part("settingsCaptureMs", Median(20, () => Settings()));
            var settingsCheck = Field(bridge, "_settingsChecked");
            var settingsTick = Method(bridge, "SettingsTick", 0);
            settingsCheck.SetValue(null, DateTime.MinValue);
            settingsTick.Invoke(null, null);
            Part("settingsTickMs", Median(10, () => { settingsCheck.SetValue(null, DateTime.MinValue); settingsTick.Invoke(null, null); }));
        }

        ctx.Report("value", string.Join(" ", parts));
        yield break;
    }

    /// <summary>A snapshot payload with its first troop's name changed, or null if it holds no named troop.</summary>
    private static string? WithOneTroopRenamed(string payload)
    {
        var root = System.Xml.Linq.XElement.Parse(payload);
        foreach (var el in root.Elements("Troop"))
        {
            var troop = System.Xml.Linq.XElement.Parse(el.Value);
            var name = troop.Element("NameAttribute");
            if (name == null) continue;
            name.Value += " (changed)";
            el.ReplaceNodes(new System.Xml.Linq.XCData(troop.ToString(System.Xml.Linq.SaveOptions.DisableFormatting)));
            return root.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
        }
        return null;
    }

    private static Action<string, string>? _watchedBroadcast;
    private static readonly List<(string Key, string Payload)> Watched = new();

    /// <summary>
    /// Server: records what the port broadcasts (<c>action</c> "start"), or stops and reports it ("stop"): how many
    /// faction snapshots went out (<c>count</c>), their UTF-8 bytes (<c>bytes</c>), and the largest one's key and
    /// payload (<c>key</c>, <c>payload</c>), for a player's game to time applying it (retinues.applyCost). With
    /// <c>wait</c> (seconds), stop waits that long for a first faction snapshot.
    /// </summary>
    private static IEnumerable<StepWait?> WatchBroadcasts(StepContext ctx)
    {
        static bool IsFaction(string key) => key.StartsWith("clan:", StringComparison.Ordinal) || key.StartsWith("kingdom:", StringComparison.Ordinal);
        if (ctx.Arg("action", "start") == "start")
        {
            var inner = _watchedBroadcast ?? global::Retinues.Compatibility.Coop.CoopBridge.Broadcast
                ?? throw new StepFailedException("the port has no broadcast (no co-op session?)");
            _watchedBroadcast = inner;
            lock (Watched) Watched.Clear();
            global::Retinues.Compatibility.Coop.CoopBridge.Broadcast = (key, payload) =>
            {
                lock (Watched) Watched.Add((key, payload));
                inner(key, payload);
            };
            ctx.Report("value", "watching");
            yield break;
        }
        var wait = ctx.ArgInt("wait", 0);
        if (wait > 0)
            yield return ctx.Until(() => { lock (Watched) return Watched.Any(w => IsFaction(w.Key)); },
                "a faction snapshot to go out", TimeSpan.FromSeconds(wait));
        if (_watchedBroadcast != null)
        {
            global::Retinues.Compatibility.Coop.CoopBridge.Broadcast = _watchedBroadcast;
            _watchedBroadcast = null;
        }
        List<(string Key, string Payload)> sent;
        lock (Watched) sent = Watched.Where(w => IsFaction(w.Key)).ToList();
        var largest = sent.OrderByDescending(w => w.Payload?.Length ?? 0).FirstOrDefault();
        ctx.Report("count", sent.Count);
        ctx.Report("bytes", sent.Sum(w => Encoding.UTF8.GetByteCount(w.Payload ?? "")));
        ctx.Report("sizes", string.Join(",", sent.Select(w => $"{w.Key}:{Encoding.UTF8.GetByteCount(w.Payload ?? "")}")));
        ctx.Report("key", largest.Key ?? "");
        ctx.Report("payload", largest.Payload ?? "");
        ctx.Report("value", $"count={sent.Count} bytes={sent.Sum(w => Encoding.UTF8.GetByteCount(w.Payload ?? ""))}");
    }

    /// <summary>
    /// Player: times applying a snapshot payload the server sent (<c>key</c>, <c>payload</c>, as retinues.watchBroadcasts
    /// reports them): again unchanged (median of 5), and alternately with one troop's name changed and back (median of
    /// 6), so each apply holds one changed troop. Ends with the payload as sent.
    /// </summary>
    private static IEnumerable<StepWait?> ApplyCost(StepContext ctx)
    {
        var key = ctx.Arg("key");
        var payload = ctx.Arg("payload");
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(payload))
            throw new StepFailedException("no payload to apply (did the server send a snapshot?)");
        var apply = typeof(global::Retinues.Compatibility.Coop.CoopSnapshots).GetMethod("Apply", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new StepFailedException("CoopSnapshots has no Apply");
        void Apply(string p) => apply.Invoke(null, new object[] { key, p });
        static double Median(int runs, Action action)
        {
            var times = new List<double>();
            var watch = new System.Diagnostics.Stopwatch();
            for (int i = 0; i < runs; i++) { watch.Restart(); action(); watch.Stop(); times.Add(watch.Elapsed.TotalMilliseconds); }
            times.Sort();
            var mid = times.Count / 2;
            return Math.Round(times.Count % 2 == 1 ? times[mid] : (times[mid - 1] + times[mid]) / 2, 3);
        }
        var parts = new List<string> { $"bytes={Encoding.UTF8.GetByteCount(payload)}", $"delta={payload.Contains("delta=\"1\"")}" };
        parts.Add($"applyUnchangedMs={Median(5, () => Apply(payload))}");
        var changed = WithOneTroopRenamed(payload);
        if (changed != null)
        {
            var flip = false;
            parts.Add($"applyOneChangedMs={Median(6, () => { flip = !flip; Apply(flip ? changed : payload); })}");
        }
        Apply(payload);
        foreach (var part in parts) { var cut = part.IndexOf('='); ctx.Report(part.Substring(0, cut), part.Substring(cut + 1)); }
        ctx.Report("value", string.Join(" ", parts));
        yield break;
    }

    private static Action<string, string>? _heldBroadcast;

    /// <summary>
    /// Server: holds the port's snapshots (<c>hold</c> true) by taking away the broadcast they go out through, or lets
    /// them go again (false), marking the faction of a hero (<c>heroName</c>) changed so its snapshot goes out at once.
    /// While held, players' games keep what they have, so an edit they make is checked against the server's state.
    /// </summary>
    private static IEnumerable<StepWait?> HoldSnapshots(StepContext ctx)
    {
        if (ctx.Arg("hold", "true") == "true")
        {
            if (_heldBroadcast == null)
            {
                _heldBroadcast = global::Retinues.Compatibility.Coop.CoopBridge.Broadcast
                    ?? throw new StepFailedException("the port has no broadcast (no co-op session?)");
                global::Retinues.Compatibility.Coop.CoopBridge.Broadcast = null;
            }
            ctx.Report("value", "held");
            yield break;
        }
        if (_heldBroadcast != null)
        {
            global::Retinues.Compatibility.Coop.CoopBridge.Broadcast = _heldBroadcast;
            _heldBroadcast = null;
        }
        if (ctx.HasArg("heroName") && WClan.Get(HeroArg(ctx).Clan) is { } clan)
            global::Retinues.Compatibility.Coop.CoopSnapshots.MarkChanged(clan);
        ctx.Report("value", "released");
    }

    /// <summary>
    /// Server: removes a troop (<c>troop</c>) from its tree, as the editor's Delete Unit does, without a player asking.
    /// <c>parent</c> is the troop it upgrades from.
    /// </summary>
    private static IEnumerable<StepWait?> RemoveOnServer(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var parent = WCharacter.Get(ctx.Arg("parent")) ?? throw new StepFailedException($"no troop '{ctx.Arg("parent")}'");
        var id = troop.StringId;
        troop.Remove();
        yield return ctx.Until(() => parent.UpgradeTargets.All(t => t.StringId != id), $"{id} to be gone from {parent.StringId}'s upgrades", Sync);
        ctx.Report("value", string.Join(",", parent.UpgradeTargets.Select(t => t.StringId)));
    }

    /// <summary>
    /// Server: an AI clan (not a player's) of tier 4 or higher that has Retinues' AI clan retinues, so it holds a House
    /// Champion. Makes them for the first such clan when none has any yet, as the behaviour does on campaign start.
    /// Reports the clan (<c>clan</c>) and one of its retinues (<c>value</c>), preferring the House Champion.
    /// </summary>
    private static IEnumerable<StepWait?> AIClanRetinues(StepContext ctx)
    {
        var candidates = WClan.All
            .Where(c => c?.Base != null && !TroopOwners.IsOwnerClan(c.Base) && !c.IsEliminated && !c.IsBanditFaction && c.Base.Tier >= 4)
            .OrderBy(c => c.StringId, StringComparer.Ordinal)
            .ToList();
        var clan = candidates.FirstOrDefault(c => c.RosterRetinues.Any());
        if (clan == null)
        {
            var behavior = Campaign.Current?.GetCampaignBehavior<AIClanRetinuesBehavior>()
                ?? throw new StepFailedException("Retinues' AI clan retinue behaviour is not running");
            clan = candidates.FirstOrDefault() ?? throw new StepFailedException("no AI clan of tier 4 or higher");
            var ensure = typeof(AIClanRetinuesBehavior).GetMethod("EnsureRetinuesForAIClan", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new StepFailedException("AIClanRetinuesBehavior.EnsureRetinuesForAIClan not found");
            ensure.Invoke(behavior, new object[] { clan });
        }
        var c = clan;
        yield return ctx.Until(() => c.RosterRetinues.Any(), $"{c.Name} to have retinues", Sync);
        var pick = c.RosterRetinues.FirstOrDefault(r => r.Tier >= 4) ?? c.RosterRetinues.First();
        ctx.Report("clan", c.StringId);
        ctx.Report("names", string.Join(",", c.RosterRetinues.Select(r => r.Name)));
        ctx.Report("value", pick.StringId);
    }

    /// <summary>Server: renames a troop (<c>troop</c>, <c>name</c>) without the editor, as the server's own logic changes troops.</summary>
    private static IEnumerable<StepWait?> RenameOnServer(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        troop.Name = ctx.Arg("name");
        yield return null;
        ctx.Report("value", troop.Name);
    }

    /// <summary>
    /// Any: every custom troop this game holds in any clan, kingdom or culture (not only players' clans), by id, in
    /// the canonical form retinues.serialize compares. A compare shows whether a player's game holds the same custom
    /// troops as the server, including AI clans' retinues. <c>value</c> is a count and digest (the full list is in the
    /// step's dump); <c>ignore</c> works as in retinues.clanTroops.
    /// </summary>
    private static IEnumerable<StepWait?> AllCustomTroops(StepContext ctx)
    {
        var ignore = ctx.Arg("ignore", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(a => "/" + a.Trim() + "[").ToArray();
        string Kept(string canonical) => string.Join("\n", canonical.Split('\n')
            .Where(line => !ignore.Any(a => line.StartsWith(a, StringComparison.Ordinal))));
        IEnumerable<IBaseFaction> Factions() => WClan.All.Cast<IBaseFaction>().Concat(WKingdom.All).Concat(WCulture.All).Where(f => f != null);
        Dictionary<string, string> Read()
        {
            var troops = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var f in Factions())
                foreach (var t in f.Troops)
                    if (t != null && !t.IsHero && t.IsCustom && !troops.ContainsKey(t.StringId))
                        troops[t.StringId] = Kept(Canonical(t.SerializeAll()));
            return new Dictionary<string, string>(troops, StringComparer.Ordinal);
        }
        string Text(Dictionary<string, string> troops) => string.Join("\n\n", troops.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => "# " + kv.Key + "\n" + kv.Value));
        string Digest(string text)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
            return string.Concat(hash.Take(6).Select(b => b.ToString("x2")));
        }
        yield return ctx.Settled(() => Digest(Text(Read())), "every custom troop's saved attributes");
        var all = Read();
        var text = Text(all);
        ctx.Dump("troops", text);
        ctx.Report("count", all.Count.ToString(CultureInfo.InvariantCulture));
        ctx.Report("ids", string.Join(",", all.Keys.OrderBy(k => k, StringComparer.Ordinal)));
        ctx.Report("value", $"{all.Count} troops, {Digest(text)}");
    }

    /// <summary>
    /// Server: puts a hero's clan (<c>heroName</c>) in a kingdom (<c>kingdom</c>, else the first one not eliminated) and
    /// reports a lord of another clan of that kingdom (<c>value</c>): an allied lord, as Rescue Mission counts one.
    /// </summary>
    private static IEnumerable<StepWait?> JoinKingdom(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var clan = hero.Clan ?? throw new StepFailedException($"{hero.Name} has no clan");
        var kingdom = ctx.HasArg("kingdom")
            ? Kingdom.All.FirstOrDefault(k => k.StringId == ctx.Arg("kingdom")) ?? throw new StepFailedException($"no kingdom '{ctx.Arg("kingdom")}'")
            : Kingdom.All.Where(k => !k.IsEliminated).OrderBy(k => k.StringId, StringComparer.Ordinal).First();
        if (clan.Kingdom != kingdom)
            ChangeKingdomAction.ApplyByJoinToKingdom(clan, kingdom, showNotification: false);
        yield return ctx.Until(() => clan.Kingdom == kingdom, $"{clan.Name} to join {kingdom.Name}", Sync);
        var lord = kingdom.Clans.Where(c => c != clan && !c.IsEliminated)
            .SelectMany(c => c.Heroes).Where(h => h.IsLord && h.IsAlive)
            .OrderBy(h => h.StringId, StringComparer.Ordinal).FirstOrDefault()
            ?? throw new StepFailedException($"{kingdom.Name} has no lord outside {clan.Name}");
        ctx.Report("kingdom", kingdom.StringId);
        ctx.Report("value", lord.StringId);
    }

    /// <summary>
    /// Player: ends a prison break of a hero (<c>hero</c>, by id) as succeeded, as the game does when the player frees a
    /// prisoner from a town's dungeon (SkillLevelingManager.OnPrisonBreakEnd, which Retinues' Rescue Mission patches).
    /// </summary>
    private static IEnumerable<StepWait?> PrisonBreakEnd(StepContext ctx)
    {
        var id = ctx.Arg("hero");
        var prisoner = Hero.FindFirst(h => h.StringId == id) ?? throw new StepFailedException($"no hero '{id}' in this game");
        TaleWorlds.CampaignSystem.CharacterDevelopment.SkillLevelingManager.OnPrisonBreakEnd(prisoner, true);
        yield return null;
        ctx.Report("value", prisoner.Name.ToString());
    }

    /// <summary>
    /// Server: locks every vassal reward item of the first culture that has any (progress 0), so a ruler capture can
    /// unlock them. Reports the culture (<c>culture</c>) and one of its items (<c>value</c>).
    /// </summary>
    private static IEnumerable<StepWait?> LockVassalRewards(StepContext ctx)
    {
        var culture = MBObjectManager.Instance.GetObjectTypeList<CultureObject>()
            .Where(c => c.VassalRewardItems != null && c.VassalRewardItems.Count > 0)
            .OrderBy(c => c.StringId, StringComparer.Ordinal)
            .FirstOrDefault(c => c.VassalRewardItems.Any(i => i != null && new WItem(i).IsVassalReward))
            ?? throw new StepFailedException("no culture has vassal reward items");
        var items = culture.VassalRewardItems.Where(i => i != null).Select(i => new WItem(i)).Where(w => w.IsVassalReward).ToList();
        foreach (var w in items)
            w.UnlockProgress = 0;
        yield return ctx.Until(() => items.All(w => !w.IsUnlocked), $"{culture.Name}'s vassal rewards to be locked", Sync);
        ctx.Report("culture", culture.StringId);
        ctx.Report("value", items[0].StringId);
    }

    /// <summary>
    /// Player: unlocks a culture's vassal reward items (<c>culture</c>) as a captured ruler's "reveal the secrets" answer
    /// does (VassalRewardSecretsPatch.UnlockVassalRewards), on this game; in Coop it also asks the server.
    /// </summary>
    private static IEnumerable<StepWait?> RevealVassalSecrets(StepContext ctx)
    {
        var id = ctx.Arg("culture");
        var culture = MBObjectManager.Instance.GetObject<CultureObject>(id) ?? throw new StepFailedException($"no culture '{id}'");
        var patch = typeof(WItem).Assembly.GetType("Retinues.Behaviors.Unlocks.Patches.VassalRewardSecretsPatch") ?? throw new StepFailedException("VassalRewardSecretsPatch not found");
        var unlock = patch.GetMethod("UnlockVassalRewards", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        int count;
        if (unlock != null)
            count = ((System.Collections.ICollection)unlock.Invoke(null, new object[] { culture })).Count;
        else
        {
            // Retinues before coop.6: the answer unlocked the items on this game only.
            count = 0;
            foreach (var w in culture.VassalRewardItems.Where(i => i != null).Select(i => new WItem(i)).Where(w => w.IsVassalReward && !w.IsUnlocked))
            {
                w.Unlock();
                count++;
            }
        }
        yield return null;
        ctx.Report("value", count);
    }

    // ---- arguments and helpers -----------------------------------------------------------------------------

    /// <summary>The <c>heroName</c> argument's hero (as game.whoAmI reports it): a player's hero has another StringId on each side.</summary>
    private static Hero HeroArg(StepContext ctx) => HeroNames.Single(ctx.Arg("heroName"));

    private static WCharacter TroopArg(StepContext ctx)
    {
        var id = ctx.Arg("troop");
        return WCharacter.Get(id) ?? throw new StepFailedException($"no troop '{id}' in this game");
    }

    private static WItem ItemArg(StepContext ctx)
    {
        var id = ctx.Arg("item");
        return WItem.Get(id) ?? throw new StepFailedException($"no item '{id}'");
    }

    private static SkillObject SkillArg(StepContext ctx)
    {
        var id = ctx.Arg("skill", "OneHanded");
        return MBObjectManager.Instance.GetObject<SkillObject>(id) ?? throw new StepFailedException($"no skill '{id}'");
    }

    private static EquipmentIndex SlotArg(StepContext ctx)
    {
        var name = ctx.Arg("slot", nameof(EquipmentIndex.Head));
        return Enum.TryParse<EquipmentIndex>(name, out var slot) ? slot : throw new StepFailedException($"no equipment slot '{name}'");
    }

    private static TaleWorlds.Core.GameState? ActiveState => TaleWorlds.Core.Game.Current?.GameStateManager?.ActiveState;

    private static Dictionary<CharacterObject, int> Counts(TroopRoster roster)
    {
        var counts = new Dictionary<CharacterObject, int>();
        for (int i = 0; i < roster.Count; i++)
        {
            var e = roster.GetElementCopyAtIndex(i);
            if (e.Character != null && !e.Character.IsHero)
                counts[e.Character] = (counts.TryGetValue(e.Character, out var c) ? c : 0) + e.Number;
        }
        return counts;
    }

    private static string Describe(WCharacter troop)
    {
        var sb = new StringBuilder();
        sb.Append(troop.StringId).Append(" '").Append(troop.Name).Append('\'');
        sb.Append(troop.Base.IsFemale ? " female" : " male").Append(" culture:").Append(troop.Culture?.StringId);
        sb.Append(" skills:").Append(string.Join(",", troop.Skills.OrderBy(s => s.Skill.StringId).Select(s => $"{s.Skill.StringId}={s.Value}")));
        sb.Append(" points:").Append(troop.SkillPoints);
        var sets = troop.Equipments;
        for (int i = 0; i < sets.Count; i++)
        {
            var set = sets[i];
            sb.Append(" set").Append(i).Append(set.IsCivilian ? "(civilian" : "(battle")
                .Append(set.FieldBattleSet ? ",field" : "").Append(set.SiegeBattleSet ? ",siege" : "").Append("):");
            sb.Append(string.Join(",", Enumerable.Range(0, (int)EquipmentIndex.NumEquipmentSetSlots)
                .Select(s => set.Get((EquipmentIndex)s)?.StringId ?? "-")));
        }
        sb.Append(" upgrades:").Append(string.Join(",", troop.UpgradeTargets.Select(t => t.StringId).OrderBy(x => x)));
        return sb.ToString();
    }

    private static string LogFile =>
        typeof(Player).Assembly.GetType("Retinues.Utilities.Log", false)
            ?.GetProperty("FilePath", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null) as string
        ?? "";

    private sealed class Scope : IDisposable
    {
        private Action? _dispose;
        public Scope(Action dispose) => _dispose = dispose;
        public void Dispose()
        {
            _dispose?.Invoke();
            _dispose = null;
        }
    }

    /// <summary>The Coop parts of Retinues (fork branch coop-2.0), by reflection.</summary>
    private static class Coop
    {
        private static Type? Bridge => typeof(Player).Assembly.GetType("Retinues.Compatibility.Coop.CoopBridge", false);
        private static Type? State => typeof(Player).Assembly.GetType("Retinues.Compatibility.Coop.CoopState", false);

        public static bool HasSupport => Bridge != null;
        public static bool InSession => Read(State, "InSession");
        public static bool IsClient => Read(State, "IsClient");
        public static bool Ready => Read(Bridge, "Ready");

        private static bool Read(Type? type, string property) =>
            type?.GetProperty(property, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is true;
    }
}
