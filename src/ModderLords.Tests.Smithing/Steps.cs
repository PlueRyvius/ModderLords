using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml;
using ModderLords.Testing;
using ModularSmithing.Core;
using ModularSmithing.Crafting;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ModuleManager;
using TaleWorlds.ObjectSystem;

namespace ModderLords.Tests.Smithing;

/// <summary>
/// Steps for Modular Smithing 2 (test module <c>smithing</c>, docs/INGAME-TEST-HARNESS.md decisions 26–30).
///
/// Crafting goes through MS2's own executor, the one the designer's Craft button reaches, with the materials the craft
/// charges added first. Every check compares the engine's item with what MS2's own calculator says for that recipe and
/// the quality it rolled ("check against the engine"), and suites add property checks on top (a helmet under 4 kg,
/// cloth boots with no ingots).
///
/// What only newer MS2 builds have (damage types, per-slot coverage settings) is reached by reflection, so this DLL also
/// loads into a released MS2 when a suite keeps an upgrade world on it.
/// </summary>
public static class Steps
{
    private const string ModId = "ModularSmithing2";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly List<InquiryData> Inquiries = new();
    private static bool _watching;

    public static void Register()
    {
        InGameTests.Register("ModularSmithing2.health", StepSide.Any, Health);
        InGameTests.Register("smithing.prepare", StepSide.Client, Prepare);
        InGameTests.Register("smithing.craft", StepSide.Client, Craft);
        InGameTests.Register("smithing.itemSame", StepSide.Any, ItemSame);
        InGameTests.Register("smithing.records", StepSide.Any, Records);
        InGameTests.Register("smithing.oldItemsKeepStats", StepSide.Any, OldItemsKeepStats);
        InGameTests.Register("smithing.coverageChoice", StepSide.Any, CoverageChoice);
        InGameTests.Register("smithing.noHelperDonors", StepSide.Any, NoHelperDonors);
        InGameTests.Register("smithing.setSetting", StepSide.Any, SetSetting);
        InGameTests.Register("smithing.damageProfile", StepSide.Any, DamageProfile);
        InGameTests.Register("smithing.configSnapshot", StepSide.Any, ConfigSnapshot);
        InGameTests.Register("smithing.configRestore", StepSide.Any, ConfigRestore);
        InGameTests.Register("smithing.watchNotice", StepSide.Client, WatchNotice);
        InGameTests.Register("smithing.answerNotice", StepSide.Client, AnswerNotice);
        InGameTests.Register("smithing.designer", StepSide.Client, Designer);
        InGameTests.Register("smithing.designerScreen", StepSide.Client, DesignerScreen);
        InGameTests.Register("smithing.designerDonor", StepSide.Client, DesignerDonor);
        InGameTests.Register("smithing.diagnose", StepSide.Any, Diagnose);
        InGameTests.Register("smithing.smelt", StepSide.Client, Smelt);
        InGameTests.Register("smithing.prepareFor", StepSide.Server, PrepareFor);
        InGameTests.Register("smithing.coopCraft", StepSide.Client, CoopCraft);
        InGameTests.Register("smithing.itemStats", StepSide.Any, ItemStats);
        InGameTests.Register("smithing.pax", StepSide.Any, Pax);
        BallistaSteps.Register();
        LookSteps.Register();
        DyeStressSteps.Register();
        StealthSteps.Register();
        QuietNotice();
    }

    /// <summary>
    /// Marks MS2's one-time damage types notice as already shown, in memory only. It would otherwise open on the first
    /// map tick of every world the run makes or loads and wait for an answer nobody gives. The notice suite turns it
    /// back on for its own check. MS2 builds without the notice have no such setting, and this does nothing.
    /// </summary>
    private static void QuietNotice() =>
        typeof(MSmithSettings).GetField("DamageTypesNoticeShown")?.SetValue(MSmithConfig.Settings, true);

    // ---- health ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// MS2's load status (decision 26): its version, its part catalog's size and hash. A catalog that fails to load
    /// (the v0.9.49 hand install that left out changed data) fails here with MS2's own reason. So does an adapter that
    /// loaded with a patch it could not hook: MS2 says "UNHOOKED: SpawnAgent" or "FAILED" in its loader status and
    /// carries on, which left spawned soldiers undyed on game v1.5.7 while every check passed.
    /// Reports MS2's settings that differ from its defaults, so a config that changes what the checks see (crafts made
    /// free by material_cost_pct 0) shows in every run.
    /// </summary>
    private static IEnumerable<StepWait?> Health(StepContext ctx)
    {
        Catalog cat;
        try { cat = CraftingDesigner.SharedCatalog; }
        catch (Exception ex) { throw new StepFailedException("MS2's part catalog did not load: " + ex.GetBaseException().Message); }
        ctx.Assert(cat != null && cat.Components.Count > 0, "MS2's part catalog is empty");
        var version = ModuleHelper.GetModules().FirstOrDefault(m => m.Id == ModId)?.Version.ToString() ?? "?";
        ctx.Report("version", version);
        ctx.Report("parts", cat!.Components.Count);
        ctx.Report("catalogHash", cat.Hash);

        var broken = new List<string>();
        foreach (var (name, status) in LoaderStatuses())
        {
            ctx.Report("status." + name, status);
            ctx.Log($"{name}: {status}");
            if (status.IndexOf("UNHOOKED", StringComparison.Ordinal) >= 0 || status.IndexOf("FAILED", StringComparison.Ordinal) >= 0)
                broken.Add($"{name}: {status}");
        }
        var changed = NonDefaultSettings();
        ctx.Report("settings", changed.Count == 0 ? "all defaults" : string.Join("; ", changed));
        ctx.Log("settings not at their defaults: " + (changed.Count == 0 ? "none" : string.Join("; ", changed)));

        // value is compared across sides in Coop: the catalog only, not this PC's settings or adapters.
        ctx.Report("value", $"{version} parts={cat.Components.Count} catalog={cat.Hash.Substring(0, 12)}");
        ctx.Assert(broken.Count == 0, "MS2 loaded with a patch it could not apply: " + string.Join(" | ", broken));
        yield break;
    }

    /// <summary>
    /// Every public static string named "...Status" on MS2's SubModule (NativeUiLoaderStatus, and its siblings for
    /// the other adapters), by reflection: which ones exist depends on the MS2 build.
    /// </summary>
    private static IEnumerable<(string Name, string Status)> LoaderStatuses()
    {
        var type = typeof(CraftingDesigner).Assembly.GetType("ModularSmithing.Crafting.SubModule");
        if (type == null) yield break;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
        foreach (var p in type.GetProperties(flags).Where(p => p.PropertyType == typeof(string) && p.Name.EndsWith("Status", StringComparison.Ordinal) && p.GetIndexParameters().Length == 0))
            if (p.GetValue(null) is string s && s.Length > 0) yield return (p.Name, s);
        foreach (var f in type.GetFields(flags).Where(f => f.FieldType == typeof(string) && f.Name.EndsWith("Status", StringComparison.Ordinal)))
            if (f.GetValue(null) is string s && s.Length > 0) yield return (f.Name, s);
    }

    /// <summary>MS2's settings whose value differs from a fresh MSmithSettings, as "Field=value (default x)".</summary>
    private static List<string> NonDefaultSettings()
    {
        var changed = new List<string>();
        object? defaults;
        try { defaults = Activator.CreateInstance(typeof(MSmithSettings)); }
        catch (MissingMethodException) { return changed; }
        foreach (var f in typeof(MSmithSettings).GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            var now = f.GetValue(MSmithConfig.Settings);
            var then = f.GetValue(defaults);
            if (!Equals(now, then)) changed.Add($"{f.Name}={Show(now)} (default {Show(then)})");
        }
        return changed;
    }

    private static string Show(object? v) => v switch
    {
        null => "null",
        string s => "\"" + s + "\"",
        System.Collections.IEnumerable e => "[" + string.Join(", ", e.Cast<object?>().Select(Show)) + "]",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };

    // ---- crafting -------------------------------------------------------------------------------------------------

    /// <summary>
    /// The player's hero gets Smithing <c>skill</c> (default 330: every part unlocked) and full stamina. Crafts charge
    /// materials at 100% at least, in memory only: a player's config may make them free (require_materials off, or
    /// material_cost_pct 0), and the checks on what a craft charges would then have nothing to read.
    /// </summary>
    private static IEnumerable<StepWait?> Prepare(StepContext ctx)
    {
        ctx.Assert(Hero.MainHero != null, "there is no player hero");
        var skill = ctx.ArgInt("skill", 330);
        Hero.MainHero!.SetSkillValue(DefaultSkills.Crafting, skill);
        TopUpStamina();
        var settings = MSmithConfig.Settings;
        if (!settings.RequireMaterials || settings.MaterialCostPct <= 0)
        {
            ctx.Log($"this config makes crafts free (require_materials {settings.RequireMaterials}, material_cost_pct {settings.MaterialCostPct}); charging 100% for the run, in memory only");
            settings.RequireMaterials = true;
            settings.MaterialCostPct = 100;
        }
        ctx.Report("value", CraftDiagnostics.SafeCraftingSkill(Hero.MainHero));
        yield break;
    }

    private static void TopUpStamina()
    {
        var b = Campaign.Current.GetCampaignBehavior<ICraftingCampaignBehavior>();
        if (b != null) b.SetHeroCraftingStamina(Hero.MainHero, b.GetMaxHeroCraftingStamina(Hero.MainHero));
    }

    /// <summary>
    /// Crafts one recipe as the designer's Craft button does (MS2's crafting executor), after adding the materials it
    /// charges. Checks the item against MS2's calculator for the quality it rolled: protection (or the weapon's numbers),
    /// weight, the materials taken from the party exactly, the item in the inventory, and for armor the tier the designer
    /// predicted against the engine's <c>ItemObject.Tier</c>.
    /// Optional property checks: <c>maxKg</c>, <c>minKg</c>, <c>noIngots</c>, <c>ingotGrades</c>, <c>missileSpeed</c>.
    /// Reports <c>value</c> (the item id), <c>weight</c>, <c>armor</c>, <c>tier</c>, <c>cost</c>.
    /// </summary>
    private static IEnumerable<StepWait?> Craft(StepContext ctx)
    {
        var cat = CraftingDesigner.SharedCatalog;
        string family = ctx.Arg("family", "armor");
        string slot = ctx.Arg("slot");
        var recipe = new Recipe
        {
            Family = family,
            Slot = slot,
            Inner = ctx.Arg("inner", Recipe.None),
            Middle = ctx.Arg("middle", Recipe.None),
            Outer = ctx.Arg("outer", Recipe.None),
            Extra = ctx.Arg("extra", Recipe.None),
            SizePct = ctx.ArgInt("size", 100),
            AmmoKind = family == "ammo" ? slot : "none",
            Coverage = ctx.HasArg("coverage") ? ctx.Arg("coverage") : null,
        };
        int batch = ctx.ArgInt("batch", 0);
        var hero = Hero.MainHero;
        int skill = CraftDiagnostics.SafeCraftingSkill(hero);
        TopUpStamina();

        // Enough of every material the dearest quality could charge, so the craft never fails for want of them.
        var roster = MobileParty.MainParty.ItemRoster;
        var worst = CraftCalculator.Compute(cat, recipe, skill, cat.QualityTiers.Values.OrderByDescending(q => q.MaterialFactorFP).First(), null, batch).MaterialCost;
        foreach (var kv in worst)
        {
            var mat = NativeSmithingMaterialModel.MaterialItem(kv.Key);
            ctx.Assert(mat != null, $"the game has no item for MS2's material {kv.Key}");
            roster.AddToCounts(mat, kv.Value * 2 + 5);
        }
        var before = worst.Keys.ToDictionary(k => k, k => roster.GetItemNumber(NativeSmithingMaterialModel.MaterialItem(k)), StringComparer.Ordinal);

        var preview = CraftPreview.Compute(cat, recipe, skill, false, false, 0f, batch, PaxOn);
        var outcome = CraftingExecutors.Current.Execute(cat, recipe, "{=}ML test " + slot, hero, skill,
            default(DonorVisual), new NativeSmithingStaminaModel(), batch);
        ctx.Assert(outcome != null && outcome.Success, "MS2 did not craft it: " + (outcome?.Message ?? "no outcome"));
        var item = outcome!.Item;
        ctx.Assert(item != null, "the craft reported success but made no item");
        yield return null;
        ctx.Assert(roster.GetItemNumber(item) > 0, $"{item!.StringId} is not in the party's inventory");

        var record = SmithingPersistenceBehavior.Current?.Records.FirstOrDefault(r => r.StringId == item.StringId);
        ctx.Assert(record != null, $"MS2 keeps no record for {item.StringId}, so it would not survive a save");
        // The calculator with the Pax Vanilla setting the craft ran under, as MS2's designer and craft use it.
        var expected = SurvivalCheck.Expected(cat, record!.RecipeCanonical, record.SmithingEffect, record.TierId, batch, PaxOn);
        var problems = new List<string>();
        var detail = new StringBuilder();
        detail.AppendLine($"recipe {recipe.Canonical()}");
        detail.AppendLine($"item {item.StringId} '{item.Name}' quality {record.TierId}, skill {record.SmithingEffect}");

        // Weight: the calculator's grams, scaled by MS2's weight_pct as the item XML is.
        double expectedKg = MSmithSettings.ScalePct(expected.MassGrams, MSmithConfig.Settings.WeightPct) / 1000.0;
        if (Math.Abs(item.Weight - expectedKg) > 0.011) problems.Add($"weighs {item.Weight:0.###} kg, MS2's calculator says {expectedKg:0.###} kg");
        detail.AppendLine($"weight {item.Weight:0.###} kg (calculator {expectedKg:0.###})");

        // Value: MS2's own pricing (CraftedValue, MS2 newer than v0.9.53: armor priced like vanilla armor of the same
        // protection, never below value_pct of its materials). Found by name, so older MS2 builds skip it.
        var pricing = typeof(MSmithSettings).Assembly.GetType("ModularSmithing.Core.CraftedValue")?.GetMethod("For");
        if (pricing != null)
        {
            long wantValue = (long)pricing.Invoke(null, new object?[] { family, slot, expected.Armor, expected.BaseValueDenars, MSmithConfig.Settings.ValuePct })!;
            if (item.Value != wantValue) problems.Add($"is worth {item.Value}, MS2's pricing says {wantValue}");
            detail.AppendLine($"value {item.Value} (pricing {wantValue})");
        }

        string armorText = "";
        if (family == "armor")
        {
            var ac = item.ArmorComponent;
            ctx.Assert(ac != null, $"{item.StringId} has no armor component");
            var live = new Dictionary<string, int>
            {
                ["head"] = ac!.HeadArmor, ["body"] = ac.BodyArmor, ["arm"] = ac.ArmArmor, ["leg"] = ac.LegArmor,
            };
            // Horse armor's protection is MS2's mount_body; the game keeps it in BodyArmor.
            bool horse = slot == "horse_armor";
            foreach (var kv in live)
            {
                string zone = horse && kv.Key == "body" ? "mount_body" : kv.Key;
                int want = expected.Armor != null && expected.Armor.TryGetValue(zone, out var w) ? w : 0;
                if (kv.Value != want) problems.Add($"{kv.Key} armor {kv.Value}, calculator {want}");
            }
            armorText = $"{live["head"]}/{live["body"]}/{live["arm"]}/{live["leg"]}";
            detail.AppendLine($"armor head/body/arm/leg {armorText}");

            if (ctx.Arg("checkTier", "true") == "true")
            {
                long mass = MSmithSettings.ScalePct(preview.MassGrams, MSmithConfig.Settings.WeightPct);
                int predicted = NativeItemTier.Tier(NativeItemTier.Tierf(family, slot, preview.Stats, mass));
                // ItemObject.Tier is ItemTiers, where Tier1 is 0: one below the tier the game and the designer show.
                int engine = (int)item.Tier + 1;
                detail.AppendLine($"tier: designer {predicted}, engine {engine}");
                ctx.Report("tier", engine);
                ctx.Report("predictedTier", predicted);
                if (predicted != engine) problems.Add($"the designer predicted tier {predicted}, the engine gave {engine}");
            }
        }
        if (ctx.HasArg("missileSpeed"))
        {
            var weapon = item.WeaponComponent?.PrimaryWeapon;
            ctx.Assert(weapon != null, $"{item.StringId} has no weapon component");
            if (weapon!.MissileSpeed != ctx.ArgInt("missileSpeed")) problems.Add($"missile speed {weapon.MissileSpeed}, expected {ctx.ArgInt("missileSpeed")}");
            detail.AppendLine($"missile speed {weapon.MissileSpeed}, stack {weapon.MaxDataValue}");
        }

        // Materials: what left the party is exactly what MS2 charges for this recipe at the rolled quality.
        var charged = expected.MaterialCost.ToDictionary(kv => kv.Key, kv => MSmithSettings.ScalePct(kv.Value, MSmithConfig.Settings.MaterialCostPct), StringComparer.Ordinal);
        var taken = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var k in before.Keys)
        {
            int used = before[k] - roster.GetItemNumber(NativeSmithingMaterialModel.MaterialItem(k));
            if (used != 0) taken[k] = used;
        }
        if (MSmithConfig.Settings.RequireMaterials)
            foreach (var k in charged.Keys.Union(taken.Keys))
            {
                charged.TryGetValue(k, out int want);
                taken.TryGetValue(k, out int got);
                if (want != got) problems.Add($"took {got} {k}, MS2 charges {want}");
            }
        string costText = string.Join(", ", taken.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} {kv.Value}"));
        detail.AppendLine("materials taken: " + costText);

        // The designer's preview, what the player saw before pressing Craft. It shows common quality; the rolled quality
        // scales the weight by its mass factor (an inferior piece is heavier), so the preview's weight times that factor
        // is the item's. Its cost is compared when the craft rolled common.
        double previewKg = MSmithSettings.ScalePct(preview.MassGrams, MSmithConfig.Settings.WeightPct) / 1000.0;
        var tiers = cat.QualityTiers;
        double factor = tiers.TryGetValue(record.TierId ?? "common", out var rolled) && tiers.TryGetValue("common", out var common) && common.MassFactorFP != 0
            ? (double)rolled.MassFactorFP / common.MassFactorFP : 1.0;
        double previewAtQuality = previewKg * factor;
        detail.AppendLine($"preview: {previewKg:0.###} kg at common, {previewAtQuality:0.###} kg at {record.TierId} (mass x{factor:0.###}); cost {string.Join(", ", (preview.MaterialCost ?? new Dictionary<string, int>()).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} {kv.Value}"))}");
        // Horse armor's weight is not the layered slots' weight times the quality's mass factor (MS2 adds its metal and
        // soft goods apart), so the preview cannot be scaled to another quality; the calculator check above covers it.
        if (slot == "horse_armor" && record.TierId != "common")
            detail.AppendLine("preview weight not compared: horse armor at " + record.TierId);
        else if (Math.Abs(item.Weight - previewAtQuality) > 0.011 + 0.002 * previewAtQuality)
            problems.Add($"the designer previewed {previewKg:0.###} kg ({previewAtQuality:0.###} kg at {record.TierId}), the item weighs {item.Weight:0.###} kg");
        if (record.TierId == "common" && MSmithConfig.Settings.RequireMaterials && preview.MaterialCost != null)
            foreach (var k in preview.MaterialCost.Keys.Union(taken.Keys))
            {
                int shown = preview.MaterialCost.TryGetValue(k, out var p) ? MSmithSettings.ScalePct(p, MSmithConfig.Settings.MaterialCostPct) : 0;
                taken.TryGetValue(k, out int got);
                if (shown != got) problems.Add($"the designer showed {shown} {k}, the craft took {got}");
            }
        else detail.AppendLine($"preview cost not compared: this craft rolled {record.TierId}");

        // Property checks a suite asks for.
        if (ctx.HasArg("maxKg") && item.Weight > double.Parse(ctx.Arg("maxKg"), Inv)) problems.Add($"weighs {item.Weight:0.###} kg, more than {ctx.Arg("maxKg")}");
        if (ctx.HasArg("minKg") && item.Weight < double.Parse(ctx.Arg("minKg"), Inv)) problems.Add($"weighs {item.Weight:0.###} kg, less than {ctx.Arg("minKg")}");
        var grades = taken.Keys.Where(k => k.StartsWith("ironIngot", StringComparison.Ordinal)).ToList();
        if (ctx.Arg("noIngots", "false") == "true" && (grades.Count > 0 || taken.ContainsKey("charcoal")))
            problems.Add("charged ingots or charcoal for a piece with no metal layer: " + costText);
        if (ctx.HasArg("ingotGrades") && grades.Count != ctx.ArgInt("ingotGrades"))
            problems.Add($"charged {grades.Count} ingot grade(s) ({string.Join(", ", grades)}), expected {ctx.ArgInt("ingotGrades")}");

        ctx.Dump("craft", detail.ToString());
        ctx.Report("weight", item.Weight.ToString("0.###", Inv));
        ctx.Report("armor", armorText);
        ctx.Report("cost", costText);
        ctx.Report("worth", item.Value.ToString(Inv));
        ctx.Report("value", item.StringId);
        ctx.Assert(problems.Count == 0, $"{item.StringId}: " + string.Join("; ", problems));
    }

    /// <summary>
    /// MS2's designer view-model, found by name: MS2 moved it from ModularSmithing.Crafting into the client-only
    /// ModularSmithing.UI (so Coop dedicated servers can load Crafting), and this module runs against either layout.
    /// </summary>
    private sealed class DesignerVmHandle
    {
        private readonly object _vm;
        public DesignerVmHandle(object vm) => _vm = vm;
        public T Get<T>(string property) => (T)_vm.GetType().GetProperty(property)!.GetValue(_vm)!;
        public void Call(string method) => _vm.GetType().GetMethod(method, Type.EmptyTypes)!.Invoke(_vm, null);
    }

    private sealed class DesignerVm
    {
        private readonly object _vm;
        private DesignerVm(object vm) => _vm = vm;

        public static DesignerVm Create(Catalog cat, DonorRegistry? registry)
        {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => a.GetName().Name is "ModularSmithing.UI" or "ModularSmithing.Crafting")
                .Select(a => a.GetType("ModularSmithing.UI.CraftingDesignerVM") ?? a.GetType("ModularSmithing.Crafting.CraftingDesignerVM"))
                .FirstOrDefault(t => t != null)
                ?? throw new InvalidOperationException("MS2's CraftingDesignerVM is not loaded");
            var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
            var args = ctor.GetParameters().Select((p, i) => i switch
            {
                0 => cat,
                1 => (object)(Action)(() => { }),
                3 => registry,
                _ => p.HasDefaultValue ? p.DefaultValue : null,   // the craft callback stays null: nothing crafts here
            }).ToArray();
            return new DesignerVm(ctor.Invoke(args));
        }

        public T Get<T>(string property) => (T)_vm.GetType().GetProperty(property)!.GetValue(_vm)!;

        public bool Has(string property) => _vm.GetType().GetProperty(property) != null;

        public void Call(string method) => _vm.GetType().GetMethod(method, Type.EmptyTypes)!.Invoke(_vm, null);
    }

    /// <summary>
    /// MS2's designer screen as the town menu opens it (<c>CraftingDesigner.Open()</c>): its Gauntlet layer goes up, the
    /// prefab's item preview resolves to MS2's own tableau widget (a widget type Gauntlet cannot find leaves a plain
    /// widget instead), and the designer closes again. Arg <c>shot</c> (default true) saves a screenshot of the open
    /// designer under evidence\designer-screen.
    /// </summary>
    private static IEnumerable<StepWait?> DesignerScreen(StepContext ctx)
    {
        var facade = typeof(CraftingDesigner);
        bool IsOpen() => (bool)facade.GetProperty("IsOpen", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        ctx.Assert(!IsOpen(), "the designer is closed before the step");
        facade.GetMethod("Open", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null)!.Invoke(null, null);
        yield return ctx.Until(IsOpen, "the designer to open", TimeSpan.FromSeconds(10));
        var settle = DateTime.UtcNow.AddSeconds(2);
        yield return ctx.Until(() => DateTime.UtcNow >= settle, "the designer to draw");

        // The open designer's state: DesignerScreen (MS2 with ModularSmithing.UI) or the static CraftingDesigner (before).
        var screenType = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "ModularSmithing.UI")
            .Select(a => a.GetType("ModularSmithing.UI.DesignerScreen")).FirstOrDefault(t => t != null);
        object? owner = screenType?.GetField("Instance", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
        var ownerType = screenType ?? facade;
        const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var layer = ownerType.GetField("_layer", any)?.GetValue(owner);
        ctx.Report("designer", ownerType.FullName);
        ctx.Assert(layer != null, "the designer's Gauntlet layer is up");

        var widgets = new List<string>();
        void Walk(object? widget, int depth)
        {
            if (widget == null || depth > 60) return;
            widgets.Add(widget.GetType().FullName ?? "?");
            if (widget.GetType().GetProperty("Children")?.GetValue(widget) is System.Collections.IEnumerable children)
                foreach (var child in children) Walk(child, depth + 1);
        }
        var context = layer!.GetType().GetProperty("UIContext")?.GetValue(layer);
        Walk(context?.GetType().GetProperty("Root")?.GetValue(context), 0);
        var tableau = widgets.Where(w => w.EndsWith(".MSmithStaticItemTableauWidget", StringComparison.Ordinal)).ToList();
        ctx.Report("widgets", widgets.Count);
        ctx.Report("tableau widget", tableau.FirstOrDefault() ?? "none");

        // Arg bowLimbs: show the bow tab with those limbs (e.g. "Ballista") before the screenshot.
        var bowLimbs = ctx.Arg("bowLimbs", "");
        if (bowLimbs.Length > 0 && ownerType.GetField("_vm", any)?.GetValue(owner) is object vmObj)
        {
            var dvm = new DesignerVmHandle(vmObj);
            dvm.Call("ExecuteCycleFamily");
            for (int i = 0; i < 20 && dvm.Get<string>("Layer0ValueText") != bowLimbs; i++) dvm.Call("ExecuteCycleLayer0");
            ctx.Report("preview", dvm.Get<string>("DonorText"));
            // msmith.why (MS2 v0.9.55+) on the open designer.
            var why = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "ModularSmithing.UI")
                .Select(a => a.GetType("ModularSmithing.UI.MSmithWhyCommand")).FirstOrDefault(t => t != null);
            if (why != null)
            {
                var text = (string)why.GetMethod("Text")!.Invoke(null, null)!;
                ctx.Dump("why", text);
                ctx.Assert(!text.Contains("PROBLEM") && text.Contains("look: "), "msmith.why: " + text.Replace('\n', ' '));
            }
            var drawn = DateTime.UtcNow.AddSeconds(3);
            yield return ctx.Until(() => DateTime.UtcNow >= drawn, "the bow to draw");
        }

        if (ctx.Arg("shot", "true") == "true")
        {
            var folder = Path.Combine(string.IsNullOrEmpty(ctx.RunFolder) ? Path.GetTempPath() : ctx.RunFolder, "evidence", "designer-screen");
            Directory.CreateDirectory(folder);
            var bmp = Path.Combine(folder, "designer.bmp");
            try { TaleWorlds.Engine.Utilities.TakeScreenshot(bmp); ctx.Report("screenshot", bmp); }
            catch (Exception ex) { ctx.Log("screenshot failed: " + ex.GetBaseException().Message); }
            var shot = DateTime.UtcNow.AddSeconds(1);
            yield return ctx.Until(() => DateTime.UtcNow >= shot, "the screenshot");
        }

        ownerType.GetMethod("Close", any, null, Type.EmptyTypes, null)!.Invoke(owner, null);
        yield return ctx.Until(() => !IsOpen(), "the designer to close", TimeSpan.FromSeconds(10));
        ctx.Assert(tableau.Count > 0,
            $"the designer's item preview is MS2's tableau widget (found {widgets.Count} widgets, none MSmithStaticItemTableauWidget)");
    }

    // ---- the designer -----------------------------------------------------------------------------------------------

    /// <summary>
    /// MS2's designer as the player opens it, built without its screen, then driven through its own tab and button
    /// commands: armor thins down to 50% and bows to 75% (<c>SizeMinPct</c>); gloves and boots have no coverage
    /// choice; body coverage reads "Torso", "Torso and arms", "Torso, arms and legs"; the damage-types row shows for
    /// armor and can be toggled only with the combat patch in.
    /// </summary>
    private static IEnumerable<StepWait?> Designer(StepContext ctx)
    {
        var cat = CraftingDesigner.SharedCatalog;
        var vm = DesignerVm.Create(cat, RuntimeDonorRegistry.Get(cat));
        var problems = new List<string>();
        var seen = new StringBuilder();
        void Expect<T>(string what, T got, T want)
        {
            seen.AppendLine($"{what}: {got}");
            if (!EqualityComparer<T>.Default.Equals(got, want)) problems.Add($"{what} is {got}, expected {want}");
        }
        try
        {
            vm.Call("ExecuteSelectSlot0");   // head
            Expect("armor SizeMinPct", vm.Get<int>("SizeMinPct"), 50);
            Expect("armor ShowDamageTypes", vm.Get<bool>("ShowDamageTypes"), true);
            var patch = typeof(CraftingDesigner).Assembly.GetType("ModularSmithing.Crafting.DamageTypeProfiles")?.GetField("PatchActive")?.GetValue(null) as bool?;
            Expect("CanToggleDamageTypes (combat patch " + (patch == true ? "in" : "out") + ")", vm.Get<bool>("CanToggleDamageTypes"), patch == true);
            // Gloves and boots have no coverage choice but keep the Style button (MS2 v0.9.53 hid both).
            // HasStyleControls is newer than v0.9.53: older builds skip the style check.
            vm.Call("ExecuteSelectSlot3");   // hands
            Expect("hands HasCoverageControls", vm.Get<bool>("HasCoverageControls"), false);
            if (vm.Has("HasStyleControls")) Expect("hands HasStyleControls", vm.Get<bool>("HasStyleControls"), true);
            vm.Call("ExecuteSelectSlot2");   // legs
            Expect("legs HasCoverageControls", vm.Get<bool>("HasCoverageControls"), false);
            if (vm.Has("HasStyleControls")) Expect("legs HasStyleControls", vm.Get<bool>("HasStyleControls"), true);
            vm.Call("ExecuteSelectSlot1");   // body: standard coverage first, then cycled through extended and minimal
            Expect("body HasCoverageControls", vm.Get<bool>("HasCoverageControls"), true);
            var labels = new List<string>();
            for (int i = 0; i < 3; i++) { labels.Add(vm.Get<string>("CoverageText")); vm.Call("ExecuteCycleCoverage"); }
            Expect("body coverage labels", string.Join(" | ", labels), "Torso and arms | Torso, arms and legs | Torso");
            vm.Call("ExecuteCycleFamily");   // weapons: the first tab is the bow
            Expect("bow SizeMinPct", vm.Get<int>("SizeMinPct"), 75);
            Expect("bow ShowDamageTypes", vm.Get<bool>("ShowDamageTypes"), false);
        }
        finally { vm.Call("OnFinalize"); }
        ctx.Dump("designer", seen.ToString());
        ctx.Report("value", problems.Count == 0 ? "as designed" : problems.Count + " difference(s)");
        ctx.Assert(problems.Count == 0, string.Join("; ", problems));
        yield break;
    }

    /// <summary>
    /// The designer's preview for a bow with the limbs <c>limbs</c> (default "Ballista", which needs ballista_bows on):
    /// the designer is built as in smithing.designer, switched to weapons (the bow tab) and the limbs cycled until they
    /// read <c>limbs</c>. The preview must find its model item; "donor missing: id" means the game has no such item.
    /// Reports <c>value</c>: the preview's label.
    /// </summary>
    private static IEnumerable<StepWait?> DesignerDonor(StepContext ctx)
    {
        var cat = CraftingDesigner.SharedCatalog;
        var vm = DesignerVm.Create(cat, RuntimeDonorRegistry.Get(cat));
        var want = ctx.Arg("limbs", "Ballista");
        string label, limbs, seen = "";
        bool hasDonor;
        try
        {
            vm.Call("ExecuteCycleFamily");   // weapons: the first tab is the bow
            for (int i = 0; i < 20 && vm.Get<string>("Layer0ValueText") != want; i++)
            {
                seen += vm.Get<string>("Layer0ValueText") + " | ";
                vm.Call("ExecuteCycleLayer0");
            }
            limbs = vm.Get<string>("Layer0ValueText");
            label = vm.Get<string>("DonorText");
            hasDonor = vm.Get<bool>("HasDonor");
        }
        finally { vm.Call("OnFinalize"); }
        ctx.Dump("designer", $"limbs seen: {seen}\nlimbs: {limbs}\npreview: {label}\nHasDonor: {hasDonor}");
        ctx.Report("value", label);
        ctx.Assert(limbs == want, $"the bow's limbs never read {want} (saw {seen.TrimEnd(' ', '|')})");
        ctx.Assert(hasDonor, $"the designer has no model for {want} limbs: {label}");
        yield break;
    }

    /// <summary>
    /// MS2's console command msmith.diagnose (MS2 v0.9.55 and later): which copy loaded, other copies, the yumi's
    /// item, model package and shader files. Fails on any problem it reports. Reports <c>value</c>: its last line.
    /// </summary>
    private static IEnumerable<StepWait?> Diagnose(StepContext ctx)
    {
        var type = typeof(CraftingDesigner).Assembly.GetType("ModularSmithing.Crafting.MSmithDiagnoseCommand");
        ctx.Assert(type != null, "this MS2 has no msmith.diagnose (added in v0.9.55)");
        var text = (string)type!.GetMethod("Diagnose")!.Invoke(null, new object?[] { new List<string>() })!;
        ctx.Dump("diagnose", text);
        foreach (var line in text.Split('\n')) ctx.Log(line.TrimEnd());
        var last = text.TrimEnd().Split('\n').Last().Trim();
        ctx.Report("value", last);
        ctx.Assert(text.Contains("no problems found"), last);

        // msmith.report (same MS2): the file it writes holds the diagnose report.
        var report = type.Assembly.GetType("ModularSmithing.Crafting.MSmithReportCommand");
        if (report != null)
        {
            var said = (string)report.GetMethod("Report")!.Invoke(null, new object?[] { new List<string>() })!;
            var file = report.GetProperty("LastFile")?.GetValue(null) as string;
            ctx.Log(said.TrimEnd());
            ctx.Assert(file != null && File.Exists(file), "msmith.report wrote no file: " + said);
            var body = File.ReadAllText(file!);
            ctx.Dump("report", body);
            File.Delete(file!);
            ctx.Assert(body.Contains("== msmith.diagnose") && body.Contains("no problems found"), "msmith.report's file lacks the diagnose report");
        }
        yield break;
    }

    // ---- smelting ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// Smelts one armor piece the way the smithy's smelting tab does (the game's CraftingCampaignBehavior.DoSmelting,
    /// which MS2 patches), and checks the party gained exactly what MS2's cost model says it smelts into
    /// (ArmorSmelting.Return), and lost the piece. <c>item</c>: an item id, or <c>old</c> for the first armor piece
    /// MS2 has a record of that is in the party (in an upgrade world: one made by the earlier release).
    /// </summary>
    private static IEnumerable<StepWait?> Smelt(StepContext ctx)
    {
        var hero = Hero.MainHero;
        var roster = MobileParty.MainParty.ItemRoster;
        ItemObject? item;
        if (ctx.Arg("item") == "old")
        {
            var records = SmithingPersistenceBehavior.Current?.Records;
            ctx.Assert(records != null, "MS2's persistence behaviour is not running");
            item = records!.Select(r => MBObjectManager.Instance.GetObject<ItemObject>(r.StringId))
                .FirstOrDefault(i => i?.ArmorComponent != null && roster.GetItemNumber(i) > 0);
            ctx.Assert(item != null, "no crafted armor piece MS2 has a record of is in the party");
        }
        else item = MBObjectManager.Instance.GetObject<ItemObject>(ctx.Arg("item"));
        ctx.Assert(item != null && roster.GetItemNumber(item) > 0, $"{ctx.Arg("item")} is not in the party");
        ctx.Assert(ArmorSmelting.Enabled, "armor smelting is off in MS2's settings (smelt_armor)");

        var expected = ArmorSmelting.Return(item!);
        ctx.Assert(expected.Count > 0, $"MS2 says {item!.StringId} smelts into nothing");
        var materials = expected.Keys.ToDictionary(k => k, k => NativeSmithingMaterialModel.MaterialItem(k), StringComparer.Ordinal);
        var before = materials.ToDictionary(kv => kv.Key, kv => kv.Value == null ? 0 : roster.GetItemNumber(kv.Value), StringComparer.Ordinal);
        int piecesBefore = roster.GetItemNumber(item);
        TopUpStamina();

        var behavior = Campaign.Current.GetCampaignBehavior<CraftingCampaignBehavior>();
        ctx.Assert(behavior != null, "the game's crafting behaviour is not running");
        var doSmelting = typeof(CraftingCampaignBehavior).GetMethod("DoSmelting", new[] { typeof(Hero), typeof(EquipmentElement) });
        ctx.Assert(doSmelting != null, "CraftingCampaignBehavior.DoSmelting(Hero, EquipmentElement) is not in this game");
        // The party's own entry, quality modifier included, as the smelting list hands it over: a crafted piece is
        // "inferior" or "fine", and the bare item is not in the roster.
        var element = roster.First(e => e.EquipmentElement.Item == item).EquipmentElement;
        doSmelting!.Invoke(behavior, new object[] { hero, element });
        yield return null;

        var problems = new List<string>();
        var detail = new StringBuilder($"smelted {item.StringId} '{item.Name}' (smelt_armor permille {MSmithConfig.Settings.SmeltArmorPermille})\n");
        foreach (var kv in expected)
        {
            int got = materials[kv.Key] == null ? 0 : roster.GetItemNumber(materials[kv.Key]) - before[kv.Key];
            detail.AppendLine($"{kv.Key}: got {got}, MS2 says {kv.Value}");
            if (materials[kv.Key] == null) problems.Add($"the game has no item for MS2's material {kv.Key}");
            else if (got != kv.Value) problems.Add($"got {got} {kv.Key}, MS2's cost model says {kv.Value}");
        }
        if (roster.GetItemNumber(item) != piecesBefore - 1) problems.Add($"the party still has {roster.GetItemNumber(item)} of it (had {piecesBefore})");
        ctx.Dump("smelt", detail.ToString());
        ctx.Report("value", string.Join(", ", expected.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} {kv.Value}")));
        ctx.Assert(problems.Count == 0, $"{item.StringId}: " + string.Join("; ", problems));
    }

    // ---- Coop: a player's craft made by the server -------------------------------------------------------------

    /// <summary>The recipe a craft step's arguments name (<c>family</c>, <c>slot</c>, <c>inner</c>... as smithing.craft).</summary>
    private static Recipe RecipeArg(StepContext ctx)
    {
        string family = ctx.Arg("family", "armor");
        string slot = ctx.Arg("slot");
        return new Recipe
        {
            Family = family,
            Slot = slot,
            Inner = ctx.Arg("inner", Recipe.None),
            Middle = ctx.Arg("middle", Recipe.None),
            Outer = ctx.Arg("outer", Recipe.None),
            Extra = ctx.Arg("extra", Recipe.None),
            SizePct = ctx.ArgInt("size", 100),
            AmmoKind = family == "ammo" ? slot : "none",
            Coverage = ctx.HasArg("coverage") ? ctx.Arg("coverage") : null,
        };
    }

    /// <summary>
    /// Server, Coop: the player's hero (<c>heroName</c>) gets Smithing <c>skill</c> (default 330) and full stamina, and
    /// their party gets twice the materials the recipe's dearest quality charges. In Coop the server crafts a player's
    /// request (MS2's ServerCraftingHandler) and charges that party, so the materials have to be there. As
    /// smithing.prepare does in single player, materials are charged at 100% at least. Reports the skill.
    /// </summary>
    private static IEnumerable<StepWait?> PrepareFor(StepContext ctx)
    {
        var name = ctx.Arg("heroName");
        var found = Hero.AllAliveHeroes.Where(h => HeroNames.Is(h, name)).ToList();
        ctx.Assert(found.Count == 1, found.Count == 0 ? $"no hero named '{name}' on the server" : $"{found.Count} heroes are named '{name}'");
        var hero = found[0];
        var party = hero.PartyBelongedTo;
        ctx.Assert(party != null, $"{name} has no party on the server");
        hero.SetSkillValue(DefaultSkills.Crafting, ctx.ArgInt("skill", 330));
        var behavior = Campaign.Current.GetCampaignBehavior<ICraftingCampaignBehavior>();
        if (behavior != null) behavior.SetHeroCraftingStamina(hero, behavior.GetMaxHeroCraftingStamina(hero));
        var settings = MSmithConfig.Settings;
        if (!settings.RequireMaterials || settings.MaterialCostPct <= 0)
        {
            ctx.Log($"the server's config makes crafts free (require_materials {settings.RequireMaterials}, material_cost_pct {settings.MaterialCostPct}); charging 100% for the run, in memory only");
            settings.RequireMaterials = true;
            settings.MaterialCostPct = 100;
        }
        var cat = CraftingDesigner.SharedCatalog;
        int skill = CraftDiagnostics.SafeCraftingSkill(hero);
        var worst = CraftCalculator.Compute(cat, RecipeArg(ctx), skill, cat.QualityTiers.Values.OrderByDescending(q => q.MaterialFactorFP).First(), null, 0).MaterialCost;
        foreach (var kv in worst)
        {
            var mat = NativeSmithingMaterialModel.MaterialItem(kv.Key);
            ctx.Assert(mat != null, $"the game has no item for MS2's material {kv.Key}");
            party!.ItemRoster.AddToCounts(mat, kv.Value * 2 + 5);
        }
        ctx.Log($"{name}: smithing {skill}, materials {string.Join(", ", worst.Select(kv => $"{kv.Key} {kv.Value * 2 + 5}"))}");
        ctx.Report("value", skill);
        yield break;
    }

    /// <summary>
    /// Player's game, Coop: crafts the recipe as the designer's Craft button does. MS2's executor there sends the request
    /// to the server, and the item arrives with the server's answer. Waits up to <c>seconds</c> (default 60) for a
    /// crafted record that was not there before, with its item in the party's inventory. A denial shown by MS2 fails the
    /// step at once. Reports <c>value</c> (the item id), <c>weight</c>, <c>armor</c>, <c>tier</c>, and <c>stats</c>
    /// (as smithing.itemStats). With <c>expectDenied</c>, the server must refuse the craft instead, with a reason that
    /// contains that text, and no new item may arrive; reports the reason as <c>value</c>.
    /// </summary>
    private static IEnumerable<StepWait?> CoopCraft(StepContext ctx)
    {
        var executor = CraftingExecutors.Current;
        ctx.Assert(executor != null && executor.GetType().Name == "RemoteCraftingExecutor",
            $"MS2's crafting executor here is {executor?.GetType().FullName ?? "none"}, not the Coop one that asks the server");
        var persistence = SmithingPersistenceBehavior.Current;
        ctx.Assert(persistence != null, "MS2's persistence behaviour is not running");
        var known = new HashSet<string>(persistence!.Records.Select(r => r.StringId), StringComparer.Ordinal);
        var denials = new List<string>();
        Action<InformationMessage> watch = m =>
        {
            var text = m?.Information ?? "";
            if (text.IndexOf("denied craft", StringComparison.OrdinalIgnoreCase) >= 0)
                denials.Add(text);
        };
        InformationManager.DisplayMessageInternal += watch;
        CraftedItemRecord? made = null;
        try
        {
            var outcome = executor!.Execute(CraftingDesigner.SharedCatalog, RecipeArg(ctx), "{=}ML coop test " + ctx.Arg("slot"), Hero.MainHero,
                CraftDiagnostics.SafeCraftingSkill(Hero.MainHero), default(DonorVisual), new NativeSmithingStaminaModel(), 0);
            ctx.Log("request: " + (outcome?.Message ?? "no outcome"));
            var roster = MobileParty.MainParty.ItemRoster;
            yield return ctx.Until(() =>
            {
                if (denials.Count > 0) return true;
                made = persistence.Records.FirstOrDefault(r => !known.Contains(r.StringId));
                var item = made == null ? null : MBObjectManager.Instance.GetObject<ItemObject>(made.StringId);
                return item != null && item.IsReady && roster.GetItemNumber(item) > 0;
            }, "the server's crafted item in this party", TimeSpan.FromSeconds(ctx.ArgInt("seconds", 60)));
        }
        finally { InformationManager.DisplayMessageInternal -= watch; }
        if (ctx.HasArg("expectDenied"))
        {
            var want = ctx.Arg("expectDenied");
            ctx.Assert(denials.Count > 0, $"the server crafted {made?.StringId}; it should have refused ({want})");
            var reason = string.Join(" | ", denials);
            ctx.Assert(reason.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0, $"the server refused, but not for {want}: {reason}");
            ctx.Assert(!persistence.Records.Any(r => !known.Contains(r.StringId)), "the server refused, yet a new crafted item arrived");
            ctx.Report("value", reason);
            yield break;
        }
        ctx.Assert(denials.Count == 0, "MS2 refused the craft: " + string.Join(" | ", denials));
        var crafted = MBObjectManager.Instance.GetObject<ItemObject>(made!.StringId);
        ctx.Log($"crafted {made.StringId} '{crafted.Name}' quality {made.TierId}, skill {made.SmithingEffect}");
        ctx.Report("value", made.StringId);
        ctx.Report("weight", crafted.Weight.ToString("0.###", Inv));
        var ac = crafted.ArmorComponent;
        ctx.Report("armor", ac == null ? "" : $"{ac.HeadArmor}/{ac.BodyArmor}/{ac.ArmArmor}/{ac.LegArmor}");
        ctx.Report("tier", made.TierId);
        ctx.Report("stats", Stats(crafted, made));
    }

    /// <summary>
    /// The item <c>item</c> as this game has it: weight, protection, value, name, and MS2's record of it (quality,
    /// recipe). Reported as <c>value</c>, so a compare across the server and the players' games finds any difference.
    /// </summary>
    private static IEnumerable<StepWait?> ItemStats(StepContext ctx)
    {
        var id = ctx.Arg("item");
        ItemObject? item = null;
        yield return ctx.Until(() => (item = MBObjectManager.Instance.GetObject<ItemObject>(id)) is { IsReady: true }, $"item {id}", TimeSpan.FromSeconds(30));
        var record = SmithingPersistenceBehavior.Current?.Records.FirstOrDefault(r => r.StringId == id);
        ctx.Assert(record != null, $"MS2 keeps no record for {id} here");
        var stats = Stats(item!, record!);
        ctx.Dump("item", stats);
        ctx.Report("value", stats);
    }

    private static string Stats(ItemObject item, CraftedItemRecord record)
    {
        var ac = item.ArmorComponent;
        var armor = ac == null ? "-" : $"{ac.HeadArmor}/{ac.BodyArmor}/{ac.ArmArmor}/{ac.LegArmor}";
        var stealth = ac == null ? "" : $", stealth {ac.StealthFactor}{(item.IsStealthItem ? " flagged" : "")}";
        return $"{item.Weight.ToString("0.###", Inv)} kg, armor {armor}{stealth}, value {item.Value}, '{item.Name}', quality {record.TierId}, recipe {record.RecipeCanonical}";
    }

    /// <summary>After a reload: the item <c>item</c> still exists with the <c>weight</c> and <c>armor</c> reported before.</summary>
    private static IEnumerable<StepWait?> ItemSame(StepContext ctx)
    {
        var id = ctx.Arg("item");
        var item = MBObjectManager.Instance.GetObject<ItemObject>(id);
        ctx.Assert(item != null && item.IsReady, $"{id} did not come back after the reload");
        var weight = item!.Weight.ToString("0.###", Inv);
        var ac = item.ArmorComponent;
        var armor = ac == null ? "" : $"{ac.HeadArmor}/{ac.BodyArmor}/{ac.ArmArmor}/{ac.LegArmor}";
        ctx.Assert(weight == ctx.Arg("weight") && armor == ctx.Arg("armor", ""),
            $"{id} came back as {weight} kg, armor {armor}; before the save it was {ctx.Arg("weight")} kg, armor {ctx.Arg("armor", "")}");
        ctx.Report("value", weight + " " + armor);
        yield break;
    }

    // ---- Pax Vanilla ------------------------------------------------------------------------------------------------

    /// <summary>
    /// What the Pax Vanilla setting does to the crafted item <c>item</c>'s recipe, from MS2's calculator at the quality
    /// it rolled, with the setting on and off (smithing.craft has already checked the item against the setting it was
    /// crafted under). <c>expect</c>:
    /// <list type="bullet">
    /// <item><c>unchanged</c>: weapons, ammo, shields and horse armor come out the same either way.</item>
    /// <item><c>vanilla</c>: the setting replaces the armor and weight. At common quality, <c>armor</c>
    /// (head/body/arm/leg) and <c>maxKg</c> compare with vanilla's best piece for the slot. A piece thinner or thicker
    /// than 100% weighs its thickness times the 100% piece and has armor half as far from it (50% = 75% armor).</item>
    /// </list>
    /// Reports <c>value</c>: the common-quality armor and weight with the setting on, then off.
    /// </summary>
    private static IEnumerable<StepWait?> Pax(StepContext ctx)
    {
        var cat = CraftingDesigner.SharedCatalog;
        var id = ctx.Arg("item");
        var record = SmithingPersistenceBehavior.Current?.Records.FirstOrDefault(r => r.StringId == id);
        ctx.Assert(record != null, $"MS2 keeps no record for {id}");
        int batch = ctx.ArgInt("batch", 0);
        var recipe = Recipe.FromCanonical(record!.RecipeCanonical);
        var rolled = cat.QualityTiers[record.TierId ?? "common"];
        var common = cat.QualityTiers["common"];
        CraftResult Calc(Recipe r, QualityTier tier, bool pax) => CraftCalculator.Compute(cat, r, record.SmithingEffect, tier, null, batch, pax);
        double Kg(CraftResult r) => MSmithSettings.ScalePct(r.MassGrams, MSmithConfig.Settings.WeightPct) / 1000.0;
        int Zone(CraftResult r, string z) => r.Armor != null && r.Armor.TryGetValue(z, out var v) ? v : 0;
        string ArmorText(CraftResult r) => $"{Zone(r, "head")}/{Zone(r, "body")}/{Zone(r, "arm")}/{Zone(r, "leg")}" + (Zone(r, "mount_body") != 0 ? $" mount {Zone(r, "mount_body")}" : "");
        string Map(Dictionary<string, int>? d) => d == null ? "-" : string.Join(",", d.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));
        string Everything(CraftResult r) => $"armor {Map(r.Armor)}; weapon {Map(r.Weapon)}; ammo {Map(r.Ammo)}; shield {Map(r.Shield)}; {r.MassGrams} g";

        var problems = new List<string>();
        var detail = new StringBuilder($"{id} recipe {record.RecipeCanonical}, quality {record.TierId}, skill {record.SmithingEffect}\n");
        var onRolled = Calc(recipe, rolled, true);
        var offRolled = Calc(recipe, rolled, false);
        var on = Calc(recipe, common, true);
        var off = Calc(recipe, common, false);
        detail.AppendLine($"at {record.TierId}: on  {Everything(onRolled)}");
        detail.AppendLine($"at {record.TierId}: off {Everything(offRolled)}");
        string expect = ctx.Arg("expect");
        if (expect == "unchanged")
        {
            if (Everything(onRolled) != Everything(offRolled)) problems.Add($"Pax Vanilla changes it: on {Everything(onRolled)}, off {Everything(offRolled)}");
        }
        else if (expect == "vanilla")
        {
            ctx.Assert(recipe.Family == "armor", $"{id} is not armor");
            detail.AppendLine($"common: on {ArmorText(on)} {Kg(on):0.###} kg, off {ArmorText(off)} {Kg(off):0.###} kg");
            if (Everything(on) == Everything(off)) problems.Add("Pax Vanilla changes nothing for this piece");
            if (ctx.HasArg("armor") && ArmorText(on) != ctx.Arg("armor"))
                problems.Add($"armor {ArmorText(on)} at common quality, vanilla's best piece is {ctx.Arg("armor")}");
            if (ctx.HasArg("maxKg") && Kg(on) > double.Parse(ctx.Arg("maxKg"), Inv) + 0.0005)
                problems.Add($"weighs {Kg(on):0.###} kg at common quality, more than {ctx.Arg("maxKg")}");
            if (recipe.SizePct != 100)
            {
                var full = Recipe.FromCanonical(record.RecipeCanonical);
                full.SizePct = 100;
                var at100 = Calc(full, common, true);
                double size = recipe.SizePct / 100.0;
                detail.AppendLine($"at 100%: {ArmorText(at100)} {Kg(at100):0.###} kg");
                if (Math.Abs(on.MassGrams - at100.MassGrams * size) > 1 + 0.002 * on.MassGrams)
                    problems.Add($"{recipe.SizePct}% weighs {on.MassGrams} g, {recipe.SizePct}% of the 100% piece is {at100.MassGrams * size:0} g");
                foreach (var z in new[] { "head", "body", "arm", "leg" })
                {
                    double want = Zone(at100, z) * (0.5 + size / 2);
                    if (Math.Abs(Zone(on, z) - want) > 1) problems.Add($"{recipe.SizePct}% has {z} armor {Zone(on, z)}, half as far from the 100% piece's {Zone(at100, z)} is {want:0.#}");
                }
            }
        }
        else throw new StepFailedException($"expect is unchanged or vanilla, not {expect}");
        ctx.Dump("pax", detail.ToString());
        ctx.Report("value", $"on {ArmorText(on)} {Kg(on):0.###} kg | off {ArmorText(off)} {Kg(off):0.###} kg");
        ctx.Assert(problems.Count == 0, $"{id}: " + string.Join("; ", problems));
        yield break;
    }

    // ---- saves ----------------------------------------------------------------------------------------------------

    /// <summary>Every item MS2 keeps a record of exists in the game (no record lost its item on load).</summary>
    private static IEnumerable<StepWait?> Records(StepContext ctx)
    {
        var records = SmithingPersistenceBehavior.Current?.Records;
        ctx.Assert(records != null, "MS2's persistence behaviour is not running");
        var missing = records!.Where(r => MBObjectManager.Instance.GetObject<ItemObject>(r.StringId) is not { IsReady: true }).Select(r => r.StringId).ToList();
        ctx.Log($"{records.Count} crafted item record(s)");
        ctx.Assert(records.Count >= ctx.ArgInt("atLeast", 0), $"{records.Count} crafted item record(s), expected at least {ctx.ArgInt("atLeast", 0)}");
        ctx.Assert(missing.Count == 0, $"{missing.Count} record(s) have no item after loading: {string.Join(", ", missing.Take(10))}");
        ctx.Report("value", records.Count);
        yield break;
    }

    /// <summary>
    /// On a save made with an older MS2: every crafted armor piece keeps the weight and protection it was made with
    /// (MS2 never rebuilds old items to new formulas). Reports how many differ from today's formula, for the log.
    /// </summary>
    private static IEnumerable<StepWait?> OldItemsKeepStats(StepContext ctx)
    {
        var records = SmithingPersistenceBehavior.Current?.Records;
        ctx.Assert(records != null, "MS2's persistence behaviour is not running");
        var cat = CraftingDesigner.SharedCatalog;
        int checkedCount = 0, stale = 0;
        var problems = new List<string>();
        foreach (var r in records!)
        {
            var item = MBObjectManager.Instance.GetObject<ItemObject>(r.StringId);
            if (item?.ArmorComponent == null || string.IsNullOrEmpty(r.ItemXml)) continue;
            var doc = new XmlDocument();
            doc.LoadXml(r.ItemXml);
            var root = doc.DocumentElement!;
            checkedCount++;
            if (float.TryParse(root.GetAttribute("weight"), NumberStyles.Float, Inv, out var savedKg) && Math.Abs(savedKg - item.Weight) > 0.001)
                problems.Add($"{r.StringId} weighs {item.Weight:0.###} kg, saved as {savedKg:0.###}");
            var armorEl = root.SelectSingleNode(".//Armor") as XmlElement;
            if (armorEl != null)
                foreach (var (attr, live) in new[] { ("head_armor", item.ArmorComponent.HeadArmor), ("body_armor", item.ArmorComponent.BodyArmor), ("arm_armor", item.ArmorComponent.ArmArmor), ("leg_armor", item.ArmorComponent.LegArmor) })
                    if (int.TryParse(armorEl.GetAttribute(attr), NumberStyles.Integer, Inv, out var saved) && saved != live)
                        problems.Add($"{r.StringId} {attr} {live}, saved as {saved}");
            try
            {
                var now = SurvivalCheck.Expected(cat, r.RecipeCanonical, r.SmithingEffect, r.TierId ?? "common");
                double nowKg = MSmithSettings.ScalePct(now.MassGrams, MSmithConfig.Settings.WeightPct) / 1000.0;
                if (Math.Abs(nowKg - item.Weight) > 0.011) stale++;
            }
            catch (Exception ex) { ctx.Log($"{r.StringId}: today's formula cannot compute its recipe: {ex.GetBaseException().Message}"); }
        }
        ctx.Log($"{checkedCount} old armor piece(s) checked; {stale} predate today's formulas (kept as made, by design)");
        ctx.Assert(checkedCount >= ctx.ArgInt("atLeast", 0), $"{checkedCount} crafted armor piece(s) in this save, expected at least {ctx.ArgInt("atLeast", 0)}");
        ctx.Assert(problems.Count == 0, string.Join("; ", problems.Take(10)));
        ctx.Report("stale", stale);
        ctx.Report("value", checkedCount);
        yield break;
    }

    // ---- data properties ------------------------------------------------------------------------------------------

    /// <summary>Whether the designer offers a coverage choice for <c>slot</c>; fails unless it equals <c>expected</c>.</summary>
    private static IEnumerable<StepWait?> CoverageChoice(StepContext ctx)
    {
        var cat = CraftingDesigner.SharedCatalog;
        var slotFor = cat.GetType().GetMethod("CoverageSlotFor");
        ctx.Assert(slotFor != null, "this MS2 has no per-slot coverage settings (Catalog.CoverageSlotFor)");
        var info = slotFor!.Invoke(cat, new object[] { ctx.Arg("slot") });
        var choice = (bool)info!.GetType().GetField("CoverageChoice")!.GetValue(info)!;
        ctx.Report("value", choice);
        ctx.Assert(choice.ToString().Equals(ctx.Arg("expected"), StringComparison.OrdinalIgnoreCase),
            $"{ctx.Arg("slot")}: coverage choice {choice}, expected {ctx.Arg("expected")}");
        yield break;
    }

    /// <summary>
    /// No armor the designer can pick a look from is a weightless, armorless helper piece (Dismemberment (Plus)'s
    /// left/right halves made crafted boots render as one boot).
    /// </summary>
    private static IEnumerable<StepWait?> NoHelperDonors(StepContext ctx)
    {
        var registry = RuntimeDonorRegistry.Get(CraftingDesigner.SharedCatalog);
        var helpers = new List<string>();
        int count = 0;
        foreach (var e in registry.Entries)
        {
            var item = MBObjectManager.Instance.GetObject<ItemObject>(e.ItemId);
            var ac = item?.ArmorComponent;
            if (ac == null) continue;
            count++;
            if (item!.Weight <= 0f && ac.HeadArmor <= 0 && ac.BodyArmor <= 0 && ac.ArmArmor <= 0 && ac.LegArmor <= 0)
                helpers.Add($"{e.ItemId} ({e.Slot})");
        }
        ctx.Log($"{count} armor look(s) checked");
        ctx.Assert(helpers.Count == 0, $"{helpers.Count} helper piece(s) can be a crafted look: {string.Join(", ", helpers.Take(10))}");
        ctx.Report("value", count);
        yield break;
    }

    // ---- settings and damage types -------------------------------------------------------------------------------

    private static readonly Dictionary<string, string> SettingFields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["damage_types"] = "DamageTypes",
        ["damage_types_notice_shown"] = "DamageTypesNoticeShown",
        ["ballista_bows"] = "BallistaBows",
        ["pax_vanilla"] = "PaxVanilla",
    };

    /// <summary>MS2's Pax Vanilla setting as it is now; false on builds without it.</summary>
    private static bool PaxOn => typeof(MSmithSettings).GetField("PaxVanilla")?.GetValue(MSmithConfig.Settings) is true;

    private static FieldInfo SettingField(StepContext ctx, string name)
    {
        ctx.Assert(SettingFields.TryGetValue(name, out var field), $"unknown setting {name} (this step knows {string.Join(", ", SettingFields.Keys)})");
        var f = typeof(MSmithSettings).GetField(field!);
        ctx.Assert(f != null, $"this MS2 has no setting {name}");
        return f!;
    }

    /// <summary>Sets an MS2 setting in memory only (the config file is untouched); reports <c>before</c> to put it back.</summary>
    private static IEnumerable<StepWait?> SetSetting(StepContext ctx)
    {
        var f = SettingField(ctx, ctx.Arg("name"));
        var before = f.GetValue(MSmithConfig.Settings);
        f.SetValue(MSmithConfig.Settings, ctx.Arg("value").Equals("true", StringComparison.OrdinalIgnoreCase));
        ctx.Report("before", before);
        ctx.Report("value", f.GetValue(MSmithConfig.Settings));
        yield break;
    }

    /// <summary>
    /// The damage-type multiplier the combat patch would apply for item <c>item</c> in <c>zone</c> against <c>kind</c>
    /// (cut, pierce, blunt), permille. <c>expect</c>: plain (1000), below or above. Needs the combat patch installed
    /// (MS2's NativeUI adapter, with Harmony).
    /// </summary>
    private static IEnumerable<StepWait?> DamageProfile(StepContext ctx)
    {
        var profiles = typeof(CraftingDesigner).Assembly.GetType("ModularSmithing.Crafting.DamageTypeProfiles");
        var kindType = typeof(Catalog).Assembly.GetType("ModularSmithing.Core.DamageKind");
        ctx.Assert(profiles != null && kindType != null, "this MS2 has no damage types");
        var active = (bool)profiles!.GetField("PatchActive")!.GetValue(null)!;
        ctx.Assert(active, "the damage-type combat patch is not installed (MS2's NativeUI adapter needs UIExtenderEx and Harmony)");
        var item = MBObjectManager.Instance.GetObject<ItemObject>(ctx.Arg("item"));
        ctx.Assert(item != null, $"there is no item {ctx.Arg("item")}");
        var kind = Enum.Parse(kindType!, ctx.Arg("kind"), ignoreCase: true);
        int pm = (int)profiles.GetMethod("MultiplierPm")!.Invoke(null, new object[] { item!, ctx.Arg("zone"), kind })!;
        var enabled = (bool)profiles.GetProperty("Enabled")!.GetValue(null)!;
        ctx.Report("value", pm);
        ctx.Report("enabled", enabled);
        var expect = ctx.Arg("expect");
        bool ok = expect switch { "plain" => pm == 1000, "below" => pm < 1000, "above" => pm > 1000, _ => throw new StepFailedException($"expect is plain, below or above, not {expect}") };
        ctx.Assert(ok, $"{ctx.Arg("item")} {ctx.Arg("zone")} against {ctx.Arg("kind")}: {pm} permille, expected {expect}");
        yield break;
    }

    // ---- the damage types notice -----------------------------------------------------------------------------------

    /// <summary>Keeps MS2's config file as it is now, for <c>smithing.configRestore</c>: answering the notice saves it.</summary>
    private static IEnumerable<StepWait?> ConfigSnapshot(StepContext ctx)
    {
        var path = MSmithConfig.FilePath;
        ctx.State["smithing.config"] = File.Exists(path) ? File.ReadAllText(path) : null;
        ctx.Report("value", path);
        yield break;
    }

    /// <summary>Puts MS2's config file back as <c>smithing.configSnapshot</c> found it, and reloads it.</summary>
    private static IEnumerable<StepWait?> ConfigRestore(StepContext ctx)
    {
        ctx.Assert(ctx.State.ContainsKey("smithing.config"), "no smithing.configSnapshot ran before this");
        var path = MSmithConfig.FilePath;
        if (ctx.State["smithing.config"] is string text) File.WriteAllText(path, text);
        else if (File.Exists(path)) File.Delete(path);
        ctx.Report("value", MSmithConfig.Reload());
        // The reload brought the file's "not shown yet" back; the rest of the run must not see the notice.
        QuietNotice();
        yield break;
    }

    /// <summary>From now on, keeps every pop-up the game shows, for <c>smithing.answerNotice</c>.</summary>
    private static IEnumerable<StepWait?> WatchNotice(StepContext ctx)
    {
        lock (Inquiries) Inquiries.Clear();
        if (!_watching)
        {
            InformationManager.OnShowInquiry += (data, _, _) => { lock (Inquiries) Inquiries.Add(data); };
            _watching = true;
        }
        yield break;
    }

    /// <summary>
    /// Waits for MS2's one-time damage types notice and answers it as the player would (<c>answer</c>: on or off), then
    /// checks the settings it set. Campaign time runs while waiting: the notice comes on a map tick.
    /// </summary>
    private static IEnumerable<StepWait?> AnswerNotice(StepContext ctx)
    {
        InquiryData? Notice() { lock (Inquiries) return Inquiries.FirstOrDefault(i => i.TitleText?.IndexOf("damage types", StringComparison.OrdinalIgnoreCase) >= 0); }
        Campaign.Current.TimeControlMode = CampaignTimeControlMode.StoppablePlay;
        yield return ctx.Until(() => Notice() != null, "MS2's damage types notice", TimeSpan.FromSeconds(60));
        Campaign.Current.TimeControlMode = CampaignTimeControlMode.Stop;
        var notice = Notice()!;
        bool on = ctx.Arg("answer", "off") == "on";
        (on ? notice.AffirmativeAction : notice.NegativeAction)?.Invoke();
        InformationManager.HideInquiry();
        var shown = (bool)SettingField(ctx, "damage_types_notice_shown").GetValue(MSmithConfig.Settings)!;
        var types = (bool)SettingField(ctx, "damage_types").GetValue(MSmithConfig.Settings)!;
        ctx.Report("title", notice.TitleText);
        ctx.Report("value", types);
        ctx.Assert(shown, "answering the notice did not record it as shown, so it would come back");
        ctx.Assert(types == on, $"after answering \"{(on ? "Turn on" : "Keep off")}\" damage types are {(types ? "on" : "off")}");
    }
}
