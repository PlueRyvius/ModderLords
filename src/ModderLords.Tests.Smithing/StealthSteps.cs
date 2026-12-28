using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;
using ModderLords.Testing;
using ModularSmithing.Crafting;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace ModderLords.Tests.Smithing;

/// <summary>
/// Armor stealth (MS2 docs/armor-stealth-plan.md). Bannerlord v1.5.7 sums the stealth_factor of the head, body, leg,
/// glove and cape pieces in stealth missions, and lets only Stealth-flagged items into the Stealth outfit. Everything
/// here reads the game's own fields (ArmorComponent.StealthFactor, ItemObject.IsStealthItem,
/// EquipmentElement.GetModifiedStealthFactor) and MS2's stored record, so it needs no MS2 types newer than a release.
/// </summary>
public static class StealthSteps
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Register()
    {
        InGameTests.Register("smithing.stealth", StepSide.Any, Stealth);
        InGameTests.Register("smithing.stealthMakeOld", StepSide.Any, MakeOld);
    }

    /// <summary>
    /// The crafted item <c>item</c> has stealth_factor <c>factor</c> (the base, in the item) and the Stealth flag exactly
    /// when <c>flag</c> is true. Its stored XML has the same factor and at most one Flags element. With the party's copy
    /// at hand, the quality-modified factor the game uses is the base plus the modifier's armor bonus (0 stays 0).
    /// Reports <c>value</c>: "factor flag".
    /// </summary>
    private static IEnumerable<StepWait?> Stealth(StepContext ctx)
    {
        var id = ctx.Arg("item");
        ItemObject? item = null;
        yield return ctx.Until(() => (item = MBObjectManager.Instance.GetObject<ItemObject>(id)) is { IsReady: true }, $"item {id}", TimeSpan.FromSeconds(30));
        var ac = item!.ArmorComponent;
        ctx.Assert(ac != null, $"{id} is not armor");
        var problems = new List<string>();
        int factor = ac!.StealthFactor;
        bool flag = item.IsStealthItem;
        int want = ctx.ArgInt("factor", -1);
        if (want >= 0 && factor != want) problems.Add($"stealth_factor {factor}, expected {want}");
        bool wantFlag = ctx.Arg("flag", factor > 0 ? "true" : "false").Equals("true", StringComparison.OrdinalIgnoreCase);
        if (flag != wantFlag) problems.Add($"Stealth flag {flag}, expected {wantFlag}");
        if (factor > 0 != flag) problems.Add($"factor {factor} with Stealth flag {flag}: MS2 sets the flag exactly when the factor is above 0");

        var record = SmithingPersistenceBehavior.Current?.Records.FirstOrDefault(r => r.StringId == id);
        ctx.Assert(record != null, $"MS2 keeps no record for {id}");
        var doc = new XmlDocument();
        doc.LoadXml(record!.ItemXml);
        var armorEl = doc.DocumentElement!.SelectSingleNode("ItemComponent/Armor") as XmlElement;
        string stored = armorEl?.GetAttribute("stealth_factor") ?? "";
        if (stored != factor.ToString(Inv)) problems.Add($"record XML has stealth_factor '{stored}', the item {factor}");
        int flagsCount = doc.DocumentElement.SelectNodes("Flags")!.Count;
        if (flagsCount > 1) problems.Add($"record XML has {flagsCount} Flags elements");

        var element = MobileParty.MainParty?.ItemRoster.FirstOrDefault(e => e.EquipmentElement.Item == item).EquipmentElement;
        string quality = "not in the party";
        if (element is { } el && el.Item == item)
        {
            int modified = el.GetModifiedStealthFactor();
            int bonus = el.ItemModifier?.Armor ?? 0;
            int expectModified = factor <= 0 ? 0 : Math.Max(factor + bonus, 1);
            quality = $"{el.ItemModifier?.StringId ?? "no modifier"} -> {modified}";
            if (modified != expectModified) problems.Add($"the game's modified factor is {modified}, base {factor} with modifier armor {bonus} should be {expectModified}");
        }
        ctx.Log($"{id}: stealth_factor {factor}, Stealth flag {flag}, quality {quality}");
        ctx.Report("value", $"{factor} {flag}");
        ctx.Assert(problems.Count == 0, $"{id}: " + string.Join("; ", problems));
    }

    /// <summary>
    /// Turns the crafted item <c>item</c>'s stored record into one from before stealth: no stealth_factor, and the
    /// donor-style Stealth flag when <c>donorFlag</c> is true. Takes effect at the next load, where MS2 should heal it.
    /// </summary>
    private static IEnumerable<StepWait?> MakeOld(StepContext ctx)
    {
        var id = ctx.Arg("item");
        var record = SmithingPersistenceBehavior.Current?.Records.FirstOrDefault(r => r.StringId == id);
        ctx.Assert(record != null, $"MS2 keeps no record for {id}");
        var doc = new XmlDocument();
        doc.LoadXml(record!.ItemXml);
        var root = doc.DocumentElement!;
        (root.SelectSingleNode("ItemComponent/Armor") as XmlElement)?.RemoveAttribute("stealth_factor");
        foreach (var f in root.SelectNodes("Flags")!.Cast<XmlNode>().ToList()) root.RemoveChild(f);
        if (ctx.Arg("donorFlag", "false") == "true")
        {
            var flags = doc.CreateElement("Flags");
            flags.SetAttribute("Stealth", "true");
            root.AppendChild(flags);
        }
        record.ItemXml = root.OuterXml;
        ctx.Log($"{id} record now: {record.ItemXml}");
        ctx.Report("value", "old");
        yield break;
    }
}
