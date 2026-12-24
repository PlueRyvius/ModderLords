using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Helpers;
using ModderLords.Testing;
using Retinues.Behaviors.Missions;
using Retinues.Behaviors.Unlocks;
using Retinues.Domain;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Equipments.Wrappers;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Settings;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace ModderLords.Tests.Retinues;

/// <summary>
/// Where a player's items come from: workshops, smithing, kills, and gear returned to stock when a troop or a set goes.
/// In Coop the server holds each player's unlocks and stock (Unlock Sharing), so server steps read and change them as
/// that player.
/// </summary>
public static partial class Steps
{
    private static void RegisterItems()
    {
        InGameTests.Register("retinues.giveWorkshop", StepSide.Server, GiveWorkshop);
        InGameTests.Register("retinues.workshopDays", StepSide.Server, WorkshopDays);
        InGameTests.Register("retinues.workshopTarget", StepSide.Server, WorkshopTarget);
        InGameTests.Register("retinues.pool", StepSide.Server, PoolStep);
        InGameTests.Register("retinues.poolBelow", StepSide.Server, PoolBelow);
        InGameTests.Register("retinues.poolTotal", StepSide.Server, PoolTotal);
        InGameTests.Register("retinues.itemNotices", StepSide.Any, ItemNotices);
        InGameTests.Register("retinues.smithingSupplies", StepSide.Server, SmithingSupplies);
        InGameTests.Register("retinues.craft", StepSide.Client, Craft);
        InGameTests.Register("retinues.craftedItem", StepSide.Any, CraftedItem);
        InGameTests.Register("retinues.equipSet", StepSide.Client, EquipSet);
        InGameTests.Register("retinues.killReports", StepSide.Client, KillReports);
    }

    // ---- workshops -------------------------------------------------------------------------------------------

    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static UnlocksByWorkshopsBehavior WorkshopUnlocks() =>
        Campaign.Current.GetCampaignBehavior<UnlocksByWorkshopsBehavior>()
        ?? throw new StepFailedException("Retinues' UnlocksByWorkshopsBehavior is not running");

    private static FieldInfo WorkshopField(string name) =>
        typeof(UnlocksByWorkshopsBehavior).GetField(name, AnyInstance)
        ?? throw new StepFailedException($"UnlocksByWorkshopsBehavior has no {name}");

    /// <summary>
    /// Server: gives a hero (<c>heroName</c>) a workshop that can unlock equipment, free, from a notable. Takes the first
    /// by town and place no player owns. Reports the workshop as Retinues keys it, "town|index|type".
    /// </summary>
    private static IEnumerable<StepWait?> GiveWorkshop(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var workshop = Town.AllTowns.OrderBy(t => t.StringId, StringComparer.Ordinal)
            .SelectMany(t => t.Workshops)
            .FirstOrDefault(w => w?.Owner is { IsNotable: true } && WorkshopUnlockSelector.CanUnlock(w));
        ctx.Assert(workshop != null, "no notable owns a workshop that can unlock equipment");
        ChangeOwnerOfWorkshopAction.ApplyByDeath(workshop!, hero);
        yield return ctx.Until(() => hero.OwnedWorkshops.Contains(workshop!), $"{hero.Name} to own {workshop!.WorkshopType.StringId} in {workshop.Settlement.StringId}", Sync);
        ctx.Log($"{hero.Name} owns the {workshop!.Name} in {workshop.Settlement.Name}");
        ctx.Report("town", workshop.Settlement.StringId);
        ctx.Report("value", KeyOf(workshop));
    }

    private static string KeyOf(Workshop w) =>
        $"{w.Settlement.StringId}|{Array.IndexOf(w.Settlement.Town.Workshops, w)}|{w.WorkshopType.StringId}";

    /// <summary>
    /// Server: runs Retinues' workshop unlocks for <c>days</c> days at once (1 by default, 60 at most), by moving back the
    /// day it last ran and calling its daily handler, as a day's tick does.
    /// </summary>
    private static IEnumerable<StepWait?> WorkshopDays(StepContext ctx)
    {
        var behavior = WorkshopUnlocks();
        ctx.Assert(behavior.IsActive, "workshop unlocks are off (UnlockItemsThroughWorkshops)");
        var last = WorkshopField("_lastProcessedDay");
        var today = (int)CampaignTime.Now.ToDays;
        last.SetValue(behavior, today - ctx.ArgInt("days", 1));
        var tick = typeof(UnlocksByWorkshopsBehavior).GetMethod("OnDailyTick", AnyInstance)
            ?? throw new StepFailedException("UnlocksByWorkshopsBehavior has no OnDailyTick");
        tick.Invoke(behavior, null);
        ctx.Assert((int)last.GetValue(behavior)! == today, $"the workshops ran to day {last.GetValue(behavior)}, not {today}");
        ctx.Report("value", today);
        yield break;
    }

    /// <summary>
    /// Server: the item a hero's (<c>heroName</c>) first workshop is working on, and its progress in that hero's pool
    /// (<c>progress</c>). With <c>expected</c> it must be that item. Reports <c>lastDay</c>, the day the workshops last ran.
    /// </summary>
    private static IEnumerable<StepWait?> WorkshopTarget(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var behavior = WorkshopUnlocks();
        var targets = (Dictionary<string, string>)WorkshopField("_targetByWorkshopKey").GetValue(behavior)!;
        var workshop = hero.OwnedWorkshops.FirstOrDefault(w => targets.ContainsKey(KeyOf(w)));
        ctx.Assert(workshop != null, $"none of {hero.Name}'s {hero.OwnedWorkshops.Count} workshop(s) works on an item; targets: {string.Join(", ", targets.Keys)}");
        var id = targets[KeyOf(workshop!)];
        var item = WItem.Get(id) ?? throw new StepFailedException($"the target '{id}' is no item");
        using (Player.ActAs(hero)) ctx.Report("progress", item.UnlockProgress);
        ctx.Report("workshop", KeyOf(workshop!));
        ctx.Report("name", item.Name);
        ctx.Report("lastDay", WorkshopField("_lastProcessedDay").GetValue(behavior));
        if (ctx.HasArg("expected")) ctx.Assert(id == ctx.Arg("expected"), $"{KeyOf(workshop!)} works on {id}, not {ctx.Arg("expected")}");
        ctx.Report("value", id);
        yield break;
    }

    // ---- a player's pool --------------------------------------------------------------------------------------

    /// <summary>
    /// Server: an item's unlock progress and stock as a hero (<c>heroName</c>) has them, whoever shares them. Without
    /// <c>item</c> it picks the cheapest one for <c>slot</c> that no troop of the hero's clan wears. <c>add</c> unlocks it
    /// for the hero and adds that much stock. <c>stock</c> and <c>progress</c> ("none", "some" or "unlocked") are waited for.
    /// </summary>
    private static IEnumerable<StepWait?> PoolStep(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        WItem item;
        if (ctx.HasArg("item")) item = ItemArg(ctx);
        else
        {
            var clan = WClan.Get(hero.Clan) ?? throw new StepFailedException($"{hero.Name} has no clan");
            var worn = new HashSet<string>(clan.Troops.Where(t => t != null).SelectMany(t => t.Equipments).SelectMany(e => e.Items)
                .Where(i => i != null).Select(i => i.StringId), StringComparer.Ordinal);
            var slot = SlotArg(ctx);
            item = MBObjectManager.Instance.GetObjectTypeList<ItemObject>()
                .Where(i => i.Value > 0 && Equipment.IsItemFitsToSlot(slot, i) && !worn.Contains(i.StringId))
                .OrderBy(i => i.Value).ThenBy(i => i.StringId, StringComparer.Ordinal)
                .Select(i => WItem.Get(i)).FirstOrDefault(w => w is { IsValidEquipment: true, IsCrafted: false })
                ?? throw new StepFailedException($"no unworn item fits {slot}");
        }
        T As<T>(Func<T> read) { using (Player.ActAs(hero)) return read(); }
        string Progress() => As(() => item.IsUnlocked ? "unlocked" : item.UnlockProgress > 0 ? "some" : "none");
        if (ctx.HasArg("add"))
            using (Player.ActAs(hero))
            {
                item.Unlock();
                item.IncreaseStock(ctx.ArgInt("add"));
            }
        if (ctx.HasArg("stock"))
            yield return ctx.Settled(() => As(() => item.Stock), $"{hero.Name}'s stock of {item.StringId}", ctx.ArgInt("stock"), timeout: Sync);
        if (ctx.HasArg("progress"))
            yield return ctx.Settled(() => Progress(), $"{hero.Name}'s unlock of {item.StringId}", ctx.Arg("progress"), timeout: Sync);
        ctx.Report("progress", As(() => item.UnlockProgress));
        ctx.Report("stock", As(() => item.Stock));
        ctx.Report("value", item.StringId);
    }

    /// <summary>Server: waits until a hero's (<c>heroName</c>) stock of an item (<c>item</c>) is one less than <c>below</c>.</summary>
    private static IEnumerable<StepWait?> PoolBelow(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var item = ItemArg(ctx);
        int Stock() { using (Player.ActAs(hero)) return item.Stock; }
        yield return ctx.Settled(() => Stock(), $"{hero.Name}'s stock of {item.StringId}", ctx.ArgInt("below") - 1, timeout: Sync);
        ctx.Report("value", Stock());
    }

    /// <summary>
    /// Server: a hero's (<c>heroName</c>) unlock progress over every item, added up. <c>above</c> waits for more than that;
    /// <c>expected</c> for exactly that.
    /// </summary>
    private static IEnumerable<StepWait?> PoolTotal(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        int Total() { using (Player.ActAs(hero)) return WItem.Equipments.Sum(i => i.UnlockProgress); }
        if (ctx.HasArg("above"))
            yield return ctx.Until(() => Total() > ctx.ArgInt("above"), $"{hero.Name}'s unlock progress to rise above {ctx.Arg("above")}", Sync);
        yield return ctx.Settled(() => Total(), $"{hero.Name}'s unlock progress", ctx.HasArg("expected") ? ctx.ArgInt("expected") : (object?)null, timeout: Sync);
        ctx.Report("value", Total());
    }

    // ---- notices -----------------------------------------------------------------------------------------------

    private static List<string>? _itemNotices;

    /// <summary>
    /// Any: records this game's messages and pop-ups from <c>action</c> "start" on. "check" then waits for one holding
    /// every text of <c>contains</c> ("a|b"), and requires that none holds <c>absent</c>. Reports the one it found.
    /// </summary>
    private static IEnumerable<StepWait?> ItemNotices(StepContext ctx)
    {
        if (ctx.Arg("action", "check") == "start")
        {
            if (_itemNotices == null)
            {
                InformationManager.DisplayMessageInternal += m => { lock (Sees) _itemNotices!.Add(m?.Information ?? ""); };
                InformationManager.OnShowInquiry += (d, _, _) => { lock (Sees) _itemNotices!.Add($"{d.TitleText}: {d.Text}"); };
            }
            lock (Sees) _itemNotices = new List<string>();
            ctx.Report("value", "watching");
            yield break;
        }
        ctx.Assert(_itemNotices != null, "no notices were recorded (action start first)");
        List<string> Seen() { lock (Sees) return _itemNotices!.ToList(); }
        static bool Has(string text, string part) => text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
        string? found = null;
        if (ctx.HasArg("contains"))
        {
            var parts = ctx.Arg("contains").Split('|').ToList();
            if (ctx.HasArg("item")) parts.Add(ctx.Arg("item"));
            yield return ctx.Until(() => (found = Seen().FirstOrDefault(t => parts.All(p => Has(t, p)))) != null, $"a notice with '{string.Join("|", parts)}'", Sync);
        }
        var seen = Seen();
        ctx.Dump("notices", string.Join("\n---\n", seen));
        if (ctx.HasArg("absent"))
        {
            var wrong = seen.FirstOrDefault(t => Has(t, ctx.Arg("absent")));
            ctx.Assert(wrong == null, $"this game showed: {wrong}");
        }
        ctx.Report("value", found ?? "none");
    }

    private static readonly object Sees = new();

    // ---- smithing ----------------------------------------------------------------------------------------------

    /// <summary>Server: gives a hero's party (<c>heroName</c>) 50 of each smithing material and the hero full stamina.</summary>
    private static IEnumerable<StepWait?> SmithingSupplies(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var party = hero.PartyBelongedTo ?? throw new StepFailedException($"{hero.Name} has no party");
        var model = Campaign.Current.Models.SmithingModel;
        for (var m = CraftingMaterials.IronOre; m < CraftingMaterials.NumCraftingMats; m++)
            party.ItemRoster.AddToCounts(model.GetCraftingMaterialItem(m), 50);
        var smithing = Campaign.Current.GetCampaignBehavior<ICraftingCampaignBehavior>() ?? throw new StepFailedException("the game's crafting is not running");
        smithing.SetHeroCraftingStamina(hero, smithing.GetMaxHeroCraftingStamina(hero));
        ctx.Report("value", smithing.GetHeroCraftingStamina(hero));
        yield break;
    }

    /// <summary>
    /// Player, in a town: smiths a one-handed sword of the first parts, as the smithy's Forge button does, and waits for the
    /// finished weapon. In Coop the server makes it and sends it to every game under its own id. Reports the item's id.
    /// </summary>
    private static IEnumerable<StepWait?> Craft(StepContext ctx)
    {
        ctx.Assert(Settlement.CurrentSettlement?.IsTown == true, "the player is not in a town (settlement.enter first)");
        bool IsReal(ItemObject i) => i.StringId?.StartsWith("crafted_item_", StringComparison.Ordinal) == true;
        var known = new HashSet<string>(MBObjectManager.Instance.GetObjectTypeList<ItemObject>().Where(IsReal).Select(i => i.StringId), StringComparer.Ordinal);
        var template = CraftingTemplate.All.FirstOrDefault(t => t.StringId == "OneHandedSword") ?? throw new StepFailedException("no OneHandedSword template");
        CraftingHelper.OpenCrafting(template);
        yield return ctx.Until(() => ActiveState is CraftingState, "the smithy to open", TimeSpan.FromSeconds(20));
        yield return ctx.Delay(TimeSpan.FromSeconds(2));
        var state = (CraftingState)ActiveState!;
        var smithing = Campaign.Current.GetCampaignBehavior<ICraftingCampaignBehavior>() ?? throw new StepFailedException("the game's crafting is not running");
        smithing.CreateCraftedWeaponInFreeBuildMode(Hero.MainHero, state.CraftingLogic.CurrentWeaponDesign, null);
        ItemObject? made = null;
        yield return ctx.Until(() => (made = MBObjectManager.Instance.GetObjectTypeList<ItemObject>().FirstOrDefault(i => IsReal(i) && !known.Contains(i.StringId))) != null,
            "the finished weapon (does the party hold the materials, and the hero stamina?)", Sync);
        yield return ctx.Delay(TimeSpan.FromSeconds(1));
        if (ActiveState is CraftingState) TaleWorlds.Core.Game.Current.GameStateManager.PopState();
        yield return ctx.Until(() => !(ActiveState is CraftingState), "the smithy to close", TimeSpan.FromSeconds(10));
        ctx.Log($"made {made!.StringId} '{made.Name}'");
        ctx.Report("value", made.StringId);
    }

    /// <summary>
    /// Any: a smithed weapon (<c>item</c>) as this game holds it: Retinues must count it as crafted and offer it for a
    /// weapon slot, as the list behind Show Crafted reads it. Reports its name, design and stats, so a compare checks that
    /// two games hold the same weapon.
    /// </summary>
    private static IEnumerable<StepWait?> CraftedItem(StepContext ctx)
    {
        var id = ctx.Arg("item");
        yield return ctx.Until(() => MBObjectManager.Instance.GetObject<ItemObject>(id) is { IsReady: true }, $"this game to have {id}", Sync);
        var item = ItemArg(ctx);
        ctx.Assert(item.IsCrafted, $"Retinues does not count {id} as crafted");
        yield return ctx.Until(() => WItem.GetEquipmentsForSlot(EquipmentIndex.Weapon0).Any(i => i.StringId == id), $"{id} among Retinues' weapons", Sync);
        var weapon = item.Base.PrimaryWeapon;
        ctx.Assert(weapon != null, $"{id} has no weapon");
        ctx.Report("value", string.Format(CultureInfo.InvariantCulture, "{0} {1} length:{2} swing:{3} thrust:{4} weight:{5:0.###} value:{6}",
            id, item.DesignCode, weapon!.WeaponLength, weapon.SwingDamage, weapon.ThrustDamage, item.Base.Weight, item.Value));
    }

    // ---- sets ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Player: equips an item (<c>item</c>) in a slot (<c>slot</c>) of one of a troop's sets (<c>set</c>, its index), as
    /// picking it in the equipment list does, answering any purchase pop-up with Confirm.
    /// </summary>
    private static IEnumerable<StepWait?> EquipSet(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var slot = SlotArg(ctx);
        var set = ctx.ArgInt("set");
        var item = ItemArg(ctx);
        ctx.Assert(set >= 0 && set < troop.Equipments.Count, $"{troop.StringId} has {troop.Equipments.Count} set(s), no set {set}");
        foreach (var wait in RunAction(ctx, troop, "EquipItem", item, new[] { "y?" }, slot, set)) yield return wait;
        yield return ctx.Settled(() => troop.Equipments.ElementAtOrDefault(set)?.Get(slot)?.StringId, $"{troop.StringId}'s {slot} in set {set}", item.StringId, timeout: Sync);
        ctx.Report("value", item.StringId);
    }

    // ---- kills -------------------------------------------------------------------------------------------------

    private static Action<string, IList<string>>? _watchedSend;
    private static readonly List<IList<string>> KillsSent = new();

    /// <summary>
    /// Player, in Coop: counts the unlock progress reports this game sends for kills. "start" (<c>action</c>) before the
    /// battle; "check" after it reports how many went out and requires <c>expected</c> of them. Also reports the battle's
    /// kills as Retinues recorded them, by who made them: <c>hero</c>, <c>ownTroops</c>, <c>allies</c>. With
    /// <c>alone</c> true the player fought without allies: some kills must be their troops' and none an ally's.
    /// </summary>
    private static IEnumerable<StepWait?> KillReports(StepContext ctx)
    {
        if (ctx.Arg("action", "check") == "start")
        {
            if (!Coop.InSession)
            {
                ctx.Report("value", "single player: nothing is sent");
                yield break;
            }
            var inner = _watchedSend ?? global::Retinues.Compatibility.Coop.CoopBridge.SendAction
                ?? throw new StepFailedException("the server has not accepted this game's Retinues");
            _watchedSend = inner;
            lock (KillsSent) KillsSent.Clear();
            global::Retinues.Compatibility.Coop.CoopBridge.SendAction = (op, args) =>
            {
                if (op == "coop.unlockProgress" && args.FirstOrDefault() == "Kills") lock (KillsSent) KillsSent.Add(args.ToList());
                inner(op, args);
            };
            ctx.Report("value", "watching");
            yield break;
        }
        ctx.Assert(!Coop.InSession || _watchedSend != null, "no reports were counted (action start first)");
        int Count() { lock (KillsSent) return KillsSent.Count; }
        // Who made the kills comes first: a wrong answer there is why no report would go out.
        var kills = CombatBehavior.GetKills() ?? new List<CombatBehavior.Kill>();
        int hero = kills.Count(k => k.Killer.IsPlayer && k.Victim.IsEnemyTroop);
        int own = kills.Count(k => !k.Killer.IsPlayer && k.Killer.IsPlayerTroop && k.Victim.IsEnemyTroop);
        int allies = kills.Count(k => !k.Killer.IsPlayer && k.Killer.IsAllyTroop && k.Victim.IsEnemyTroop);
        ctx.Log($"kills by the hero {hero}, their troops {own}, allies {allies}");
        ctx.Report("hero", hero);
        ctx.Report("ownTroops", own);
        ctx.Report("allies", allies);
        if (ctx.Arg("alone", "false") == "true")
        {
            ctx.Assert(own > 0, $"none of the kills went to the player's own troops (hero {hero}, allies {allies})");
            ctx.Assert(allies == 0, $"{allies} kill(s) went to allies, but the player fought alone");
        }
        if (!Coop.InSession)
        {
            ctx.Report("value", hero + own);
            yield break;
        }
        yield return ctx.Settled(() => Count(), "the kill reports sent", ctx.HasArg("expected") ? ctx.ArgInt("expected") : (object?)null, timeout: Sync);
        if (global::Retinues.Compatibility.Coop.CoopBridge.SendAction != null)
            global::Retinues.Compatibility.Coop.CoopBridge.SendAction = _watchedSend;
        _watchedSend = null;
        int amount;
        lock (KillsSent) amount = KillsSent.Sum(a => a.Skip(1).Where((_, i) => i % 2 == 1).Sum(v => int.Parse(v, CultureInfo.InvariantCulture)));
        ctx.Report("amount", amount);
        ctx.Report("value", Count());
    }
}
