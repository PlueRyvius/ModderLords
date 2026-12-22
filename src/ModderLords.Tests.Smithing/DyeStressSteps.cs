using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Helpers;
using ModderLords.Testing;
using ModularSmithing.Core;
using ModularSmithing.Crafting;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace ModderLords.Tests.Smithing;

/// <summary>
/// The dye crash of MS2 Releases issue 1: many troops in dyed crafted armor shown while their dyes are still being
/// prepared, on screens that close again at once. MS2 up to PR #120 kept each such mesh and re-dyed it about 150 ms
/// later, after the screen could have destroyed it: a native access violation (0xC0000005). Passing means the game
/// is still running at the end; the crash itself ends the run.
/// </summary>
internal static class DyeStressSteps
{
    private static readonly string[] Slots = { "body", "head", "legs", "hands", "shoulders" };
    private static readonly Dictionary<string, EquipmentIndex> SlotIndex = new(StringComparer.Ordinal)
    {
        ["head"] = EquipmentIndex.Head, ["body"] = EquipmentIndex.Body, ["legs"] = EquipmentIndex.Leg,
        ["hands"] = EquipmentIndex.Gloves, ["shoulders"] = EquipmentIndex.Cape,
    };

    internal static void Register() => InGameTests.Register("smithing.dyeStress", StepSide.Client, DyeStress);

    /// <summary>
    /// Single player, in a town (settlement.enter first). Each of <c>rounds</c> (default 8): crafts one armor piece per
    /// slot with a new random palette (so its dye is not ready yet), dresses <c>troops</c> (default 20) troop types in
    /// them, puts those troops in the party and in the town's volunteer lists, then opens and at once closes the party
    /// screen and the recruit screen <c>opens</c> times (default 12) each, closing after 1 to 15 frames. Then waits for
    /// every palette to finish. Reports which MS2 build ran (its NativeUI file's version and write time).
    /// </summary>
    private static IEnumerable<StepWait?> DyeStress(StepContext ctx)
    {
        ctx.Assert(Settlement.CurrentSettlement?.IsTown == true, "the party is not in a town (run settlement.enter first)");
        ctx.Assert(ArmorDyeItems.RendererStatus.StartsWith("per-item region renderer ready", StringComparison.Ordinal),
            $"MS2's dye renderer is not running ({ArmorDyeItems.RendererStatus})");
        var nativeUi = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "ModularSmithing.NativeUI");
        var retry = nativeUi?.GetType("ModularSmithing.NativeUI.Patches.ArmorDyePatches")
            ?.GetMethod("RetryPending", BindingFlags.NonPublic | BindingFlags.Static) != null;
        string build = nativeUi == null ? "not loaded" : $"{nativeUi.GetName().Version}, {System.IO.File.GetLastWriteTime(nativeUi.Location):yyyy-MM-dd HH:mm}";
        ctx.Log($"MS2 NativeUI {build}; mesh retry {(retry ? "PRESENT (old code)" : "absent (fixed code)")}");
        ctx.Report("build", build);
        ctx.Report("meshRetry", retry);

        int rounds = ctx.ArgInt("rounds", 8), troopCount = ctx.ArgInt("troops", 20), opens = ctx.ArgInt("opens", 12);
        var rng = new Random(ctx.ArgInt("seed", 1));
        var cat = CraftingDesigner.SharedCatalog;
        var looks = RuntimeDonorRegistry.Get(cat).Entries
            .Where(e => SlotIndex.ContainsKey(e.Slot) && ArmorDyeCatalog.ForDonor(e.ItemId) is { } p && p.RegionsFor(e.ItemId).Count > 0)
            .GroupBy(e => e.Slot).ToDictionary(g => g.Key, g => g.Select(e => e.ItemId).Distinct().ToList());
        ctx.Assert(looks.Count > 0, "no dyeable armor look");

        var town = Settlement.CurrentSettlement!;
        var troops = CharacterObject.All.Where(c => !c.IsHero && c.IsSoldier && c.Tier >= 1 && c.Culture == town.Culture)
            .Concat(CharacterObject.All.Where(c => !c.IsHero && c.IsSoldier && c.Tier >= 1))
            .Distinct().Take(troopCount).ToList();
        ctx.Assert(troops.Count > 0, "no soldier troop types");
        foreach (var t in troops) MobileParty.MainParty.MemberRoster.AddToCounts(t, 3);
        var notables = town.Notables.Where(n => n.VolunteerTypes != null).ToList();

        var settings = MSmithConfig.Settings;
        var saved = (settings.RequireMaterials, settings.RequireStamina, settings.RequireUnlocks);
        settings.RequireMaterials = false; settings.RequireStamina = false; settings.RequireUnlocks = false;
        var palettes = new List<string>();
        int shown = 0, recruitShown = 0, caughtPreparing = 0;
        string recruitNote = "";
        try
        {
            for (int round = 1; round <= rounds; round++)
            {
                // New palettes, so every piece is still "Preparing" while the screens show it.
                var pieces = new Dictionary<EquipmentIndex, ItemObject>();
                foreach (var slot in Slots)
                {
                    if (!looks.TryGetValue(slot, out var ids)) continue;
                    var donor = ids[rng.Next(ids.Count)];
                    var profile = ArmorDyeCatalog.ForDonor(donor)!;
                    var colors = profile.RegionsFor(donor).ToDictionary(r => r.Id, _ => $"#{rng.Next(0x1000000):X6}", StringComparer.Ordinal);
                    var palette = new ArmorDyePalette(profile.Id, profile.Revision, colors).Canonical();
                    var recipe = new Recipe
                    {
                        Family = "armor", Slot = slot, Inner = "gambeson_quilted", Middle = "leather_middle", Outer = "leather_outer",
                        Extra = Recipe.None, SizePct = 100, AmmoKind = "none",
                    };
                    var outcome = CraftingExecutors.Current.Execute(cat, recipe, $"{{=}}ML dye stress {round} {slot}", Hero.MainHero, CraftDiagnostics.SafeCraftingSkill(Hero.MainHero),
                        default(DonorVisual), new NativeSmithingStaminaModel(), 0, new AppearanceIntent { DonorItemId = donor, DyePalette = palette });
                    ctx.Assert(outcome?.Item != null && outcome.Success, $"round {round}: crafting {slot} ({donor}) failed: {outcome?.Message ?? "no outcome"}");
                    pieces[SlotIndex[slot]] = outcome!.Item!;
                    palettes.Add(palette);
                    if (!ArmorDyePreparation.Ready(palette, out _)) caughtPreparing++;
                }
                foreach (var t in troops)
                    foreach (var eq in t.BattleEquipments)
                        foreach (var p in pieces) eq[p.Key] = new EquipmentElement(p.Value);
                foreach (var n in notables)
                    for (int i = 0; i < n.VolunteerTypes.Length; i++) n.VolunteerTypes[i] = troops[(i + round) % troops.Count];

                for (int k = 0; k < opens; k++)
                {
                    PartyScreenHelper.OpenScreenAsNormal();
                    yield return ctx.Until(() => GameStateManager.Current.ActiveState is PartyState, "the party screen", TimeSpan.FromSeconds(20));
                    for (int f = rng.Next(1, 16); f > 0; f--) yield return null;
                    PartyScreenHelper.CloseScreen(true, true);
                    yield return ctx.Until(() => GameStateManager.Current.ActiveState is not PartyState, "the party screen to close", TimeSpan.FromSeconds(20));
                    shown++;
                    yield return null;

                    if (recruitNote.Length == 0 || recruitNote == "ok")
                    {
                        string? note = null;
                        foreach (var w in Recruit(ctx, rng, s => note = s)) yield return w;
                        recruitNote = note ?? "ok";
                        if (recruitNote == "ok") recruitShown++;
                        else ctx.Log("recruit screen skipped: " + recruitNote);
                    }
                }
                ctx.Log($"round {round}/{rounds}: {pieces.Count} new pieces, party screen shown {shown} times, recruit {recruitShown}");
            }
            // Let any retry the old code queued come due (it runs 150 ms after a mesh was put aside), on the map.
            // Not "every palette ready": MS2 keeps only the last 8 prepared dye sets, so 40 are never ready at once.
            var settle = DateTime.UtcNow.AddSeconds(10);
            yield return ctx.Until(() => DateTime.UtcNow >= settle, "ten seconds on the map");
            for (int f = 0; f < 60; f++) yield return null;
        }
        finally { (settings.RequireMaterials, settings.RequireStamina, settings.RequireUnlocks) = saved; }

        ctx.Report("shown", shown);
        ctx.Report("recruitShown", recruitShown);
        ctx.Report("caughtPreparing", caughtPreparing);
        ctx.Report("value", $"no crash: {palettes.Count} palettes ({caughtPreparing} not ready when shown), party screen {shown}x, recruit screen {recruitShown}x");
        ctx.Assert(caughtPreparing > 0, "every palette was ready at once, so no mesh waited on a dye: the test proved nothing");
    }

    /// <summary>The town menu's recruit option, closed after a few frames through its view-model's own close.</summary>
    private static IEnumerable<StepWait?> Recruit(StepContext ctx, Random rng, Action<string> note)
    {
        var context = Campaign.Current.CurrentMenuContext;
        int option = -1, i = 0;
        foreach (var o in context?.GameMenu?.MenuOptions ?? Enumerable.Empty<GameMenuOption>())
        {
            if (o.IdString == "recruit_volunteers") { option = i; break; }
            i++;
        }
        if (option < 0) { note($"menu {context?.GameMenu?.StringId ?? "none"} has no recruit_volunteers"); yield break; }
        Campaign.Current.GameMenuManager.RunConsequencesOfMenuOption(context!, option);
        object? vm = null;
        var until = DateTime.UtcNow.AddSeconds(10);
        while (vm == null && DateTime.UtcNow < until) { vm = FindRecruitVm(); if (vm == null) yield return null; }
        if (vm == null) { note("no recruit view-model appeared"); yield break; }
        for (int f = rng.Next(1, 16); f > 0; f--) yield return null;
        var close = new[] { "ExecuteForceQuit", "ExecuteCancel", "ExecuteDone" }
            .Select(n => vm.GetType().GetMethod(n, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null))
            .FirstOrDefault(m => m != null);
        if (close == null) { note($"{vm.GetType().Name} has no close method"); yield break; }
        close.Invoke(vm, null);
        until = DateTime.UtcNow.AddSeconds(10);
        while (FindRecruitVm() != null && DateTime.UtcNow < until) yield return null;
        if (FindRecruitVm() != null) note("the recruit screen did not close");
    }

    /// <summary>The open recruit screen's view-model: a field of type *RecruitVolunteerVM on the top screen or its views.</summary>
    private static object? FindRecruitVm()
    {
        var sm = Type.GetType("TaleWorlds.ScreenSystem.ScreenManager, TaleWorlds.ScreenSystem");
        var top = sm?.GetProperty("TopScreen", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        if (top == null) return null;
        var seen = new HashSet<object>(RefEq.Instance);
        return Search(top, 0, seen);
    }

    private static object? Search(object o, int depth, HashSet<object> seen)
    {
        if (depth > 2 || !seen.Add(o)) return null;
        for (var t = o.GetType(); t != null && t != typeof(object); t = t.BaseType)
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (f.FieldType.IsValueType || f.FieldType == typeof(string)) continue;
                object? v;
                try { v = f.GetValue(o); } catch { continue; }
                if (v == null) continue;
                if (v.GetType().Name.Contains("RecruitVolunteerVM")) return IsOpen(v) ? v : null;
                if (v is IEnumerable list && v is not string)
                {
                    if (!v.GetType().Name.Contains("List")) continue;
                    foreach (var item in list)
                        if (item != null && Search(item, depth + 1, seen) is { } found) return found;
                }
                else if (v.GetType().Namespace?.Contains("View") == true && Search(v, depth + 1, seen) is { } found) return found;
            }
        return null;
    }

    private sealed class RefEq : IEqualityComparer<object>
    {
        public static readonly RefEq Instance = new();
        bool IEqualityComparer<object>.Equals(object x, object y) => ReferenceEquals(x, y);
        public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
    }

    private static bool IsOpen(object vm) => vm.GetType().GetProperty("IsActive")?.GetValue(vm) is not false;
}
