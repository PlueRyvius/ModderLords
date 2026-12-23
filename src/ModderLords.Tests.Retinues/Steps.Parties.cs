using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Helpers;
using ModderLords.Testing;
using Retinues.Domain;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Factions;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Settings;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace ModderLords.Tests.Retinues;

/// <summary>
/// Retinues moved between parties on the party screen, the retinue cap, and a Retinues 1.x save migrated on a server.
/// </summary>
public static partial class Steps
{
    private static void RegisterParties()
    {
        InGameTests.Register("retinues.garrisonTroops", StepSide.Server, GarrisonTroops);
        InGameTests.Register("retinues.rosterCount", StepSide.Any, RosterCount);
        InGameTests.Register("retinues.transfer", StepSide.Client, Transfer);
        InGameTests.Register("retinues.convertToCap", StepSide.Client, ConvertToCap);
        InGameTests.Register("retinues.migrated", StepSide.Server, Migrated);
    }

    // ---- moving troops between parties ---------------------------------------------------------------------

    private static Settlement TownArg(StepContext ctx) =>
        Settlement.Find(ctx.Arg("town")) ?? throw new StepFailedException($"no settlement '{ctx.Arg("town")}'");

    /// <summary>The party the player moves troops to or from: a town's garrison (<c>town</c>) or a companion's party (<c>companion</c>).</summary>
    private static MobileParty? OtherParty(StepContext ctx)
    {
        if (ctx.HasArg("town")) return TownArg(ctx).Town?.GarrisonParty;
        var party = CompanionArg(ctx).PartyBelongedTo;
        return party?.LeaderHero?.StringId == ctx.Arg("companion") ? party : null;
    }

    private static Hero CompanionArg(StepContext ctx) =>
        Hero.FindFirst(h => h.StringId == ctx.Arg("companion")) ?? throw new StepFailedException($"no hero '{ctx.Arg("companion")}' here");

    /// <summary>Server: adds <c>count</c> of a troop (<c>troop</c>) to a town's (<c>town</c>) garrison, making the garrison if it has none.</summary>
    private static IEnumerable<StepWait?> GarrisonTroops(StepContext ctx)
    {
        var town = TownArg(ctx);
        if (town.Town.GarrisonParty == null) town.AddGarrisonParty();
        yield return ctx.Until(() => town.Town.GarrisonParty != null, $"{town.StringId} to have a garrison", Sync);
        var roster = town.Town.GarrisonParty!.MemberRoster;
        roster.AddToCounts(TroopArg(ctx).Base, ctx.ArgInt("count", 1));
        ctx.Report("value", CountIn(roster, TroopArg(ctx).Base));
    }

    /// <summary>
    /// Any: how many of a troop (<c>troop</c>) are in a garrison (<c>town</c>) or a companion's own party
    /// (<c>companion</c>). With <c>before</c> and <c>change</c>, or <c>expected</c>, it waits for that count.
    /// </summary>
    private static IEnumerable<StepWait?> RosterCount(StepContext ctx)
    {
        yield return ctx.Until(() => OtherParty(ctx) != null, "the garrison or the companion's own party", Sync);
        var party = OtherParty(ctx)!;
        var troop = TroopArg(ctx).Base;
        int Count() => CountIn(party.MemberRoster, troop);
        var what = $"{troop.StringId} in {party.StringId}";
        if (ctx.HasArg("expected") || ctx.HasArg("change"))
            yield return ctx.Settled(() => Count(), what, ctx.HasArg("expected") ? ctx.ArgInt("expected") : ctx.ArgInt("before") + ctx.ArgInt("change"), timeout: Sync);
        else
            yield return ctx.Settled(() => Count(), what);
        ctx.Report("value", Count());
    }

    /// <summary>
    /// Player: moves <c>count</c> of a troop (<c>troop</c>) on a party screen and presses Done. <c>screen</c> is
    /// "garrison" (the town menu's Manage garrison, with <c>town</c>), "party" (a companion's own party) or "newParty"
    /// (the clan screen's new party, led by <c>companion</c>). <c>from</c> is "main" (the default) or "other". With
    /// <c>blocked</c>, a retinue in the main party, it first checks that the screen refuses to move that one there: the
    /// screen's rows and its Transfer all button both ask the same question (IsTroopTransferable).
    /// </summary>
    private static IEnumerable<StepWait?> Transfer(StepContext ctx)
    {
        var troop = TroopArg(ctx).Base;
        var count = ctx.ArgInt("count", 1);
        var screen = ctx.Arg("screen");
        if (screen == "newParty")
        {
            var companion = CompanionArg(ctx);
            yield return ctx.Until(() => companion.PartyBelongedTo == MobileParty.MainParty, $"{companion.StringId} to be in the main party", Sync);
            PartyScreenHelper.OpenScreenAsCreateClanPartyForHero(companion);
        }
        else
        {
            yield return ctx.Until(() => OtherParty(ctx) != null, "the garrison or the companion's own party", Sync);
            PartyScreenHelper.OpenScreenAsManageTroops(OtherParty(ctx));
        }
        yield return ctx.Until(() => ActiveState is PartyState { PartyScreenLogic: not null }, "the party screen", Sync);
        var logic = ((PartyState)ActiveState!).PartyScreenLogic;
        const PartyScreenLogic.TroopType member = PartyScreenLogic.TroopType.Member;
        const PartyScreenLogic.PartyRosterSide main = PartyScreenLogic.PartyRosterSide.Right;
        var side = ctx.Arg("from", "main") == "other" ? PartyScreenLogic.PartyRosterSide.Left : main;
        string? failure = null;
        if (ctx.HasArg("blocked"))
        {
            var retinue = WCharacter.Get(ctx.Arg("blocked")) ?? throw new StepFailedException($"no troop '{ctx.Arg("blocked")}'");
            if (!retinue.IsRetinue) failure = $"{retinue.StringId} is not a retinue on this game";
            else if (CountIn(logic.MemberRosters[(int)main], retinue.Base) == 0) failure = $"no {retinue.StringId} in the main party to check";
            else if (logic.IsTroopTransferable(member, retinue.Base, (int)main)) failure = $"the {screen} screen lets the retinue {retinue.StringId} leave the main party";
        }
        if (failure == null && !logic.IsTroopTransferable(member, troop, (int)side))
            failure = $"the {screen} screen does not let {troop.StringId} move from the {ctx.Arg("from", "main")} party";
        var source = logic.MemberRosters[(int)side];
        var before = CountIn(source, troop);
        if (failure == null)
        {
            // The screen redraws the row the player picked, so pick it first, as a click does.
            Select(troop, side == main);
            var command = new PartyScreenLogic.PartyCommand();
            command.FillForTransferTroop(side, member, troop, count, 0, -1);
            logic.AddCommand(command);
            if (CountIn(source, troop) != before - count) failure = $"the screen moved {before - CountIn(source, troop)} of {count} {troop.StringId}";
        }
        PartyScreenHelper.CloseScreen(false, fromCancel: failure != null);
        yield return ctx.Until(() => ActiveState is not PartyState, "the party screen to close", Sync);
        if (failure != null) throw new StepFailedException(failure);
        ctx.Report("value", count);
    }

    /// <summary>Selects a troop's row on the open party screen.</summary>
    private static void Select(CharacterObject troop, bool mainParty)
    {
        var screen = TaleWorlds.ScreenSystem.ScreenManager.TopScreen ?? throw new StepFailedException("no screen is open");
        var vm = screen.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Select(f => f.GetValue(screen)).OfType<TaleWorlds.CampaignSystem.ViewModelCollection.Party.PartyVM>().FirstOrDefault()
            ?? throw new StepFailedException($"{screen.GetType().Name} has no party view");
        var row = (mainParty ? vm.MainPartyTroops : vm.OtherPartyTroops).FirstOrDefault(r => r.Character == troop)
            ?? throw new StepFailedException($"the party screen shows no {troop.StringId}");
        vm.SetSelectedCharacter(row);
    }

    /// <summary>
    /// Player: asks the party screen to upgrade <c>count</c> of a troop (<c>troop</c>) into a retinue (<c>target</c>),
    /// more than the retinue cap leaves room for, and presses Done. It must upgrade up to the cap: the party size limit
    /// times MaxRetinueRatio (a clan without the Vanguard doctrine). Reports how many were <c>converted</c>, and the
    /// retinues now in the party (<c>value</c>).
    /// </summary>
    private static IEnumerable<StepWait?> ConvertToCap(StepContext ctx)
    {
        var troop = TroopArg(ctx).Base;
        var targetId = ctx.Arg("target");
        var count = ctx.ArgInt("count");
        var party = MobileParty.MainParty;
        int Retinues() => party.MemberRoster.GetTroopRoster().Where(e => !e.Character.IsHero && WCharacter.Get(e.Character)?.IsRetinue == true).Sum(e => e.Number);
        yield return ctx.Until(() => CountIn(party.MemberRoster, troop) >= count, $"{count} {troop.StringId} in the main party", Sync);
        var ratio = (float)Configuration.MaxRetinueRatio;
        var cap = (int)Math.Floor(party.Party.PartySizeLimit * ratio);
        var held = Retinues();
        ctx.Log($"party size limit {party.Party.PartySizeLimit}, ratio {ratio}: cap {cap}, holds {held} retinue(s)");
        ctx.Assert(cap > held && cap - held < count, $"the suite needs room for some but not all of {count}: cap {cap}, {held} held");

        PartyScreenHelper.OpenScreenAsNormal();
        yield return ctx.Until(() => ActiveState is PartyState { PartyScreenLogic: not null }, "the party screen", Sync);
        yield return ctx.Until(() => troop.UpgradeTargets?.Any(t => t?.StringId == targetId) == true, $"the party screen to offer {targetId}", Sync);
        var logic = ((PartyState)ActiveState!).PartyScreenLogic;
        const PartyScreenLogic.PartyRosterSide side = PartyScreenLogic.PartyRosterSide.Right;
        var members = logic.MemberRosters[(int)side];
        var before = CountIn(members, troop);
        var targetIndex = Array.FindIndex(troop.UpgradeTargets, t => t?.StringId == targetId);
        var command = new PartyScreenLogic.PartyCommand();
        command.FillForUpgradeTroop(side, PartyScreenLogic.TroopType.Member, troop, count, targetIndex, members.FindIndexOfTroop(troop));
        var why = UpgradeConditions(logic, members, troop, troop.UpgradeTargets[targetIndex], targetIndex, command);
        logic.AddCommand(command);
        var converted = before - CountIn(members, troop);
        PartyScreenHelper.CloseScreen(false);
        yield return ctx.Until(() => ActiveState is not PartyState, "the party screen to close", Sync);
        ctx.Assert(converted == cap - held, $"asked for {count}, the screen upgraded {converted}; the cap of {cap} leaves room for {cap - held} ({why})");
        yield return ctx.Settled(() => Retinues(), "retinues in the main party", cap, timeout: Sync);
        ctx.Report("converted", converted);
        ctx.Report("value", cap);
    }

    // ---- a Retinues 1.x save --------------------------------------------------------------------------------

    /// <summary>
    /// Server: the world was loaded from a Retinues 1.x save, and its clan and kingdom troops arrived whole. The old
    /// save's own troop records stay in memory after loading (Retinues.Migration.Shims.FactionBehavior), so this compares
    /// with them: each faction has its old roots and retinues, each troop its name, level and upgrades, and no other clan
    /// or kingdom has any of them in its rosters (an AI clan given a retinue on a stub an old troop uses does). Reports
    /// how many troops it checked. A world saved again on 2.0 has no such records, and fails here.
    /// </summary>
    private static IEnumerable<StepWait?> Migrated(StepContext ctx)
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var shim = Campaign.Current.GetCampaignBehaviors<CampaignBehaviorBase>().FirstOrDefault(b => b.GetType().FullName == "Retinues.Migration.Shims.FactionBehavior")
            ?? throw new StepFailedException("Retinues has no 1.x faction shim");
        object? Get(object of, string field) =>
            (of.GetType().GetField(field, any) ?? throw new StepFailedException($"{of.GetType().Name} has no {field}")).GetValue(of);
        string? Id(object? record) => record == null ? null : Get(record, "StringId") as string;

        // Faction key -> its record. The Coop fork's records name their faction and win over the single slots.
        var records = new Dictionary<string, (IBaseFaction Faction, object Data)>(StringComparer.Ordinal);
        void Add(string kind, string? id, object? data)
        {
            if (data == null || string.IsNullOrEmpty(id)) return;
            IBaseFaction? faction = kind == "clan" ? WClan.Get(id) : WKingdom.Get(id);
            if (faction == null) ctx.Log($"{kind} {id} of the old save is not in this world");
            else records[kind + ":" + id] = (faction, data);
        }
        Add("clan", Clan.PlayerClan?.StringId, Get(shim, "ClanTroops"));
        Add("kingdom", Clan.PlayerClan?.Kingdom?.StringId, Get(shim, "KingdomTroops"));
        foreach (var (kind, field) in new[] { ("clan", "ClanTroopsByFaction"), ("kingdom", "KingdomTroopsByFaction") })
            foreach (var data in (Get(shim, field) as IEnumerable)?.Cast<object>() ?? Enumerable.Empty<object>())
                Add(kind, Get(data, "FactionId") as string, data);
        ctx.Assert(records.Count > 0, "this world holds no Retinues 1.x troops: it was not made by 1.x, or was saved again on 2.0");

        var problems = new List<string>();
        var owners = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Check(string key, object? record)
        {
            var id = record == null ? null : Id(record);
            if (string.IsNullOrEmpty(id)) return;
            var targets = (Get(record!, "UpgradeTargets") as IEnumerable)?.Cast<object>().ToList() ?? new List<object>();
            if (!owners.TryGetValue(id!, out var keys))
            {
                owners[id!] = keys = new HashSet<string>(StringComparer.Ordinal);
                var troop = WCharacter.Get(id);
                if (troop == null) problems.Add($"{id} is gone");
                else
                {
                    if (Get(record!, "Name") is string { Length: > 0 } name && troop.Name != name) problems.Add($"{id} is '{troop.Name}', was '{name}'");
                    if (!Equals(Get(record!, "Level"), troop.Level)) problems.Add($"{id} is level {troop.Level}, was {Get(record!, "Level")}");
                    // 2.0 drops a retinue left among a regular troop's upgrades (RetinuesBehavior.ScrubRetinueUpgradeTargets).
                    var was = string.Join(",", targets.Select(Id).Where(t => troop.IsRetinue || WCharacter.Get(t)?.IsRetinue != true).OrderBy(x => x, StringComparer.Ordinal));
                    var now = string.Join(",", troop.UpgradeTargets.Select(t => t.StringId).OrderBy(x => x, StringComparer.Ordinal));
                    if (was != now) problems.Add($"{id} upgrades into [{now}], was [{was}]");
                }
            }
            keys.Add(key);
            foreach (var target in targets) Check(key, target);
        }
        foreach (var (key, (faction, data)) in records.Select(r => (r.Key, r.Value)))
        {
            foreach (var slot in new[] { "RetinueElite", "RetinueBasic", "RootElite", "RootBasic", "MilitiaMelee", "MilitiaMeleeElite", "MilitiaRanged",
                "MilitiaRangedElite", "CaravanGuard", "VeteranCaravanGuard", "CaravanMaster", "Villager" })
                Check(key, Get(data, slot));
            void Slot(string slot, string? now)
            {
                var was = Id(Get(data, slot));
                if (!string.IsNullOrEmpty(was) && was != now) problems.Add($"{key} {slot} is {now ?? "none"}, was {was}");
            }
            Slot("RootBasic", faction.RootBasic?.StringId);
            Slot("RootElite", faction.RootElite?.StringId);
            var retinues = string.Join(",", faction.RosterRetinues.Select(r => r.StringId).OrderBy(x => x, StringComparer.Ordinal));
            var old = string.Join(",", new[] { Id(Get(data, "RetinueElite")), Id(Get(data, "RetinueBasic")) }.Where(x => !string.IsNullOrEmpty(x)).OrderBy(x => x, StringComparer.Ordinal));
            if (old != "" && old != retinues) problems.Add($"{key} has the retinues [{retinues}], had [{old}]");
            ctx.Log($"{key}: basic {faction.RootBasic?.StringId}, elite {faction.RootElite?.StringId}, retinues {retinues}");
        }

        foreach (var (key, faction) in WClan.All.Where(c => c?.Base != null).Select(c => ("clan:" + c.StringId, (IBaseFaction)c))
            .Concat(WKingdom.All.Where(k => k?.Base != null).Select(k => ("kingdom:" + k.StringId, (IBaseFaction)k))))
            foreach (var id in faction.Troops.Where(t => t != null && t.IsCustom).Select(t => t.StringId).Distinct().ToList())
                if (owners.TryGetValue(id, out var keys) && !keys.Contains(key))
                    problems.Add($"{key} ({faction.Name}) has {id} '{WCharacter.Get(id)?.Name}' of {string.Join(" and ", keys)}");

        ctx.Dump("migrated", problems.Count == 0 ? "no problems" : string.Join("\n", problems));
        ctx.Report("factions", string.Join(",", records.Keys));
        ctx.Report("value", owners.Count);
        ctx.Assert(owners.Count > 0, "the old save's records hold no troops");
        ctx.Assert(problems.Count == 0, $"{problems.Count} problem(s) in {owners.Count} migrated troops: {string.Join("; ", problems.Take(12))}");
        yield break;
    }
}
