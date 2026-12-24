using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Inventory;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace ModderLords.Testing;

/// <summary>
/// The steps ModderLords itself provides. Vanilla game calls only, no Coop: what Coop does with them is what is tested.
/// Steps that change the world run on the server (a change made on a player's game is overwritten by Coop's sync).
/// </summary>
internal static class BuiltInSteps
{
    private static readonly TimeSpan Sync = TimeSpan.FromSeconds(30);

    internal static void Register()
    {
        InGameTests.Register("game.onMap", StepSide.Any, OnMap);
        InGameTests.Register("console.run", StepSide.Any, ConsoleRun);
        InGameTests.Register("game.pause", StepSide.Server, Pause);
        InGameTests.Register("game.tidy", StepSide.Any, Tidy);
        InGameTests.Register("game.whoAmI", StepSide.Client, WhoAmI);
        InGameTests.Register("game.coopLog", StepSide.Any, CoopLog);
        InGameTests.Register("game.joined", StepSide.Client, Joined);
        InGameTests.Register("game.trace", StepSide.Any, Trace);
        InGameTests.Register("party.toTownGate", StepSide.Server, PartyToTownGate);
        InGameTests.Register("settlement.enter", StepSide.Client, SettlementEnter);
        InGameTests.Register("settlement.leave", StepSide.Client, SettlementLeave);
        InGameTests.Register("party.settlement", StepSide.Any, PartySettlement);
        InGameTests.Register("hero.addGold", StepSide.Server, AddGold);
        InGameTests.Register("hero.gold", StepSide.Any, Gold);
        InGameTests.Register("hero.adminLevel", StepSide.Server, HeroAdminLevel);
        InGameTests.Register("hero.level", StepSide.Any, HeroLevel);
        InGameTests.Register("hero.addPerk", StepSide.Server, AddPerk);
        InGameTests.Register("hero.hasPerk", StepSide.Any, HasPerk);
        InGameTests.Register("hero.maxHitPoints", StepSide.Any, MaxHitPoints);
        InGameTests.Register("hero.age", StepSide.Any, HeroAge);
        InGameTests.Register("hero.addCompanion", StepSide.Server, AddCompanion);
        InGameTests.Register("hero.marry", StepSide.Server, Marry);
        InGameTests.Register("hero.linkSpouse", StepSide.Server, LinkSpouse);
        InGameTests.Register("hero.leadParty", StepSide.Server, LeadParty);
        InGameTests.Register("hero.govern", StepSide.Server, Govern);
        InGameTests.Register("hero.kill", StepSide.Server, Kill);
        InGameTests.Register("rules.set", StepSide.Server, RuleSet);
        InGameTests.Register("game.console", StepSide.Any, ConsoleStep);
        InGameTests.Register("game.sawLog", StepSide.Any, SawLog);
        InGameTests.Register("hero.pick", StepSide.Server, PickLord);
        InGameTests.Register("clan.giveTown", StepSide.Server, GiveTown);
        InGameTests.Register("clan.joinKingdom", StepSide.Server, JoinKingdom);
        InGameTests.Register("faction.declareWar", StepSide.Server, DeclareWar);
        InGameTests.Register("faction.makePeace", StepSide.Server, MakePeace);
        InGameTests.Register("game.screenshot", StepSide.Client, Screenshot);
        InGameTests.Register("party.addItem", StepSide.Server, AddItem);
        InGameTests.Register("party.names", StepSide.Any, PartyNames);
        InGameTests.Register("party.spawnVillagers", StepSide.Server, SpawnVillagers);
        InGameTests.Register("party.itemCount", StepSide.Any, PartyItemCount);
        InGameTests.Register("party.addTroops", StepSide.Server, AddTroops);
        InGameTests.Register("party.troopCount", StepSide.Any, PartyTroopCount);
        InGameTests.Register("party.upgradeOnScreen", StepSide.Client, UpgradeOnScreen);
        InGameTests.Register("stash.count", StepSide.Any, StashCount);
        InGameTests.Register("stash.deposit", StepSide.Client, StashDeposit);
        InGameTests.Register("stash.reopen", StepSide.Client, StashReopen);
        ParitySteps.Register();
        WorldSteps.Register();
        ErrorSteps.Register();
        SessionSteps.Register();
        BattleSteps.Register();
        LiveSteps.Register();
        TakeoverSteps.Register();
        VideoSteps.Register();
        CreationSteps.Register();
    }

    // ---- game ------------------------------------------------------------------------------------------------

    private static IEnumerable<StepWait?> OnMap(StepContext ctx)
    {
        yield return ctx.Until(() => Campaign.Current != null && (ctx.IsServer || GameStateManager.Current?.ActiveState is MapState),
            "the campaign map", TimeSpan.FromSeconds(ctx.ArgInt("seconds", 300)));
    }

    /// <summary>Stops campaign time, so AI trade, quests and wages do not move the numbers a test reads.</summary>
    private static IEnumerable<StepWait?> Pause(StepContext ctx)
    {
        Campaign.Current.TimeControlMode = CampaignTimeControlMode.Stop;
        yield return ctx.Settled(() => Campaign.Current.TimeControlMode, "campaign time to stop", CampaignTimeControlMode.Stop);
        ctx.Report("time", CampaignTime.Now.ToString());
    }

    /// <summary>
    /// Between two suites on one world: puts back what the last one changed (StepContext.OnSuiteEnd) and checks this
    /// player's game is on the map. Left in a battle, a meeting or a screen, it fails here, and the launcher runs the
    /// suite alone in a fresh world instead.
    /// </summary>
    private static IEnumerable<StepWait?> Tidy(StepContext ctx)
    {
        var done = ctx.RunSuiteEnd();
        ctx.Log(done.Count == 0 ? "nothing to put back" : "put back " + string.Join(", ", done));
        if (!ctx.IsServer)
            yield return ctx.Until(() => Campaign.Current != null && GameStateManager.Current?.ActiveState is MapState,
                "the last suite to leave the game on the map", TimeSpan.FromSeconds(20));
        ctx.Report("value", done.Count);
    }

    private static IEnumerable<StepWait?> WhoAmI(StepContext ctx)
    {
        yield return ctx.Until(() => Hero.MainHero != null && MobileParty.MainParty != null, "this player's hero");
        ctx.Report("hero", Hero.MainHero.StringId);
        ctx.Report("party", MobileParty.MainParty.StringId);
        // The hero's StringId is local ("main_hero" on every player's game), so other sides find it by name: its stored
        // name, which mods that add titles to Hero.Name leave alone (HeroNames).
        ctx.Report("heroName", HeroNames.Plain(Hero.MainHero));
        // A suite can check it is still the same hero, e.g. after a save and reload.
        if (ctx.HasArg("heroName"))
            ctx.Assert(HeroNames.Is(Hero.MainHero, ctx.Arg("heroName")), $"this player's hero is {Hero.MainHero.Name}, expected {ctx.Arg("heroName")}");
        // Two players' games: each must play a hero of its own, not the other player's.
        if (ctx.HasArg("notHeroName"))
            ctx.Assert(!HeroNames.Is(Hero.MainHero, ctx.Arg("notHeroName")), $"this player's hero is {Hero.MainHero.Name}, the other player's hero");
    }

    /// <summary>
    /// Writes a line through Coop's own logger and checks it reaches Coop's log file, so a run never again goes without
    /// Coop's errors unnoticed. Reflection only (this module references no Coop): Common.Logging.LogManager's logger,
    /// its sinks, and the file Coop's SizeLimitedFileSink writes to.
    /// </summary>
    private static IEnumerable<StepWait?> CoopLog(StepContext ctx)
    {
        var commons = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetType("Common.Logging.LogManager", false) != null).ToList();
        ctx.Log("Coop Common assemblies: " + string.Join("; ", commons.Select(SafeLocation)));
        // Who built Coop's logger first, as CoopWatch saw it from this module's constructor.
        ctx.Log("Coop's logger at ModderLords' construction: " + CoopWatch.LoggerAtConstruction);
        ctx.Report("loggerAtConstruction", CoopWatch.LoggerAtConstruction);
        if (CoopWatch.LoggerFirstBuiltBy != null)
        {
            ctx.Dump("logger-first-built-by", CoopWatch.LoggerFirstBuiltBy);
            ctx.Log("first built by: " + FirstForeignFrame(CoopWatch.LoggerFirstBuiltBy));
        }
        ctx.Assert(commons.Count > 0, "Coop's Common.Logging.LogManager is not loaded");
        ctx.Assert(commons.Count == 1, $"{commons.Count} copies of Coop's Common are loaded; Coop sets up logging in one of them only");
        var manager = commons[0].GetType("Common.Logging.LogManager", true);
        var lazy = manager.GetField("_logger", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
        ctx.Assert(lazy != null, "LogManager has no _logger field");
        var logger = lazy!.GetType().GetProperty("Value")!.GetValue(lazy, null);
        var sinks = new List<object>();
        CollectSinks(logger, sinks, 0);
        var names = string.Join(", ", sinks.Select(s => s.GetType().Name));
        ctx.Report("sinks", names);
        string SinkPath(object s) => Path.GetFullPath((string)s.GetType().GetField("filePath", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(s));
        var fileSinks = sinks.Where(s => s.GetType().Name == "SizeLimitedFileSink").ToList();
        // The run folder's copy (CoopWatch) is ours; only a sink to any other file is Coop's own log.
        var rescue = CoopWatch.RescueLog == null ? null : Path.GetFullPath(CoopWatch.RescueLog);
        ctx.Report("runFolderCopy", rescue != null && fileSinks.Any(s => SinkPath(s) == rescue) ? rescue : "none: " + (CoopWatch.RescueFailed ?? "not attached"));
        var fileSink = fileSinks.FirstOrDefault(s => SinkPath(s) != rescue);
        ctx.Assert(fileSink != null, $"Coop's logger has no file sink of its own (sinks: {names}): it was built before Coop set up its log, so Coop's log file stays empty"
            + (rescue != null ? $"; this run's copy of Coop's log is {Path.GetFileName(rescue)} in the run folder" : ""));
        var path = SinkPath(fileSink!);
        ctx.Report("file", path);
        var probe = "ModderLords test probe " + Guid.NewGuid().ToString("N");
        logger!.GetType().GetMethod("Information", new[] { typeof(string) })!.Invoke(logger, new object[] { probe });
        yield return ctx.Until(() => FileContains(path, probe), "the probe line in " + path, TimeSpan.FromSeconds(10));
        ctx.Report("value", "ok");
    }

    /// <summary>The first stack frame outside CoopWatch, Lazy and Coop's LogManager: the code that asked for the logger.</summary>
    private static string FirstForeignFrame(string stack) =>
        stack.Split('\n').Select(l => l.Trim())
            .FirstOrDefault(l => l.StartsWith("at ") && !l.Contains("CoopWatch") && !l.Contains("System.Lazy") && !l.Contains("System.Environment")
                                 && !l.Contains("Common.Logging.LogManager") && !l.Contains("LazyHelper"))
        ?? "(not found; see logger-first-built-by.txt)";

    /// <summary>
    /// Waits for Coop's client to announce the join finished (ClientCampaignReady: join data applied, time caught up,
    /// loading screen hidden), so steps never race the join. Without the signal (a Coop update renamed it), waits the
    /// old 15 s after the map and reports the fallback.
    /// </summary>
    private static IEnumerable<StepWait?> Joined(StepContext ctx)
    {
        if (CoopWatch.JoinUnavailable != null)
        {
            ctx.Log("Coop's join signal is unavailable (" + CoopWatch.JoinUnavailable + "); waiting 15 s instead");
            yield return ctx.Delay(TimeSpan.FromSeconds(15));
            ctx.Report("value", "fallback: " + CoopWatch.JoinUnavailable);
            yield break;
        }
        yield return ctx.Until(() => CoopWatch.JoinReadyAt != null, "Coop's ClientCampaignReady (the join finished)", TimeSpan.FromMinutes(3));
        ctx.Report("value", "signal");
        ctx.Report("readyAt", CoopWatch.JoinReadyAt!.Value.ToString("o"));
    }

    /// <summary>
    /// From here on, logs Coop's trade and item-roster messages as they pass through its broker (CoopWatch.TracedMessages)
    /// to this game's ModderLords log. After game.pause, so the AI's trading does not fill the trace first.
    /// </summary>
    private static IEnumerable<StepWait?> Trace(StepContext ctx)
    {
        CoopWatch.ArmTrace(line => ModderLords.CompatSync.Log.Info(line));
        ctx.Assert(CoopWatch.TraceMissing != null && !CoopWatch.TraceMissing.StartsWith("arming failed") && !CoopWatch.TraceMissing.StartsWith("Coop's MessageBroker"),
            "could not trace Coop's messages: " + CoopWatch.TraceMissing);
        if (CoopWatch.TraceMissing!.Length > 0) ctx.Log("not traced (not in this Coop): " + CoopWatch.TraceMissing);
        ctx.Report("value", CoopWatch.TraceMissing.Length == 0 ? "all" : "some missing");
        yield break;
    }

    /// <summary>The leaf sinks under a Serilog logger: walks fields holding sinks, loggers, or lists of them.</summary>
    private static void CollectSinks(object? node, List<object> found, int depth)
    {
        if (node == null || depth > 6) return;
        var name = node.GetType().Name;
        if (depth > 0 && IsSink(node) && !name.Contains("Aggregate") && !name.Contains("Logger")) found.Add(node);
        foreach (var field in node.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance))
        {
            if (field.FieldType.IsPrimitive || field.FieldType == typeof(string)) continue;
            var value = field.GetValue(node);
            if (value is System.Collections.IEnumerable list)
            {
                foreach (var item in list)
                    if (item != null && IsSinkOrLogger(item)) CollectSinks(item, found, depth + 1);
            }
            else if (value != null && IsSinkOrLogger(value)) CollectSinks(value, found, depth + 1);
        }
    }

    private static bool IsSink(object value) => value.GetType().GetInterfaces().Any(i => i.FullName == "Serilog.Core.ILogEventSink");

    private static bool IsSinkOrLogger(object value) => IsSink(value) || value.GetType().FullName == "Serilog.Core.Logger";

    private static bool FileContains(string path, string text)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Contains(text);
        }
        catch (IOException) { return false; }
    }

    private static string SafeLocation(Assembly assembly)
    {
        try { return assembly.Location; }
        catch { return assembly.FullName; }
    }

    // ---- settlements -----------------------------------------------------------------------------------------

    /// <summary>
    /// Enters <c>town</c> the way arriving at it does: EncounterManager.StartSettlementEncounter for this player's party
    /// (Coop's own coop.debug.settlements.enter_random_castle does the same), then waits until the game has it there.
    /// </summary>
    private static IEnumerable<StepWait?> SettlementEnter(StepContext ctx)
    {
        var settlement = SettlementArg(ctx);
        // Coop's server refuses an entry from further than the game's encounter distance (party.toTownGate first).
        var distance = MobileParty.MainParty.Position.Distance(settlement.GatePosition);
        ctx.Log($"distance to {settlement.StringId}'s gate: {distance:F2}");
        ctx.Report("gateDistance", distance.ToString("F2"));
        if (MobileParty.MainParty.CurrentSettlement != settlement)
        {
            ctx.Assert(MobileParty.MainParty.CurrentSettlement == null, $"the party is in {MobileParty.MainParty.CurrentSettlement?.StringId}, not on the map");
            EncounterManager.StartSettlementEncounter(MobileParty.MainParty, settlement);
        }
        // Shorter than the step's own 60 s, so a refusal reads as this wait, with the distance logged above.
        yield return ctx.Until(() => MobileParty.MainParty.CurrentSettlement == settlement && Settlement.CurrentSettlement == settlement,
            $"the party to be in {settlement.StringId} (Coop's server approves an entry only near the gate; {distance:F2} away)", TimeSpan.FromSeconds(45));
        ctx.Report("menu", Campaign.Current.CurrentMenuContext?.GameMenu?.StringId ?? "none");
        ctx.Report("value", settlement.StringId);
    }

    /// <summary>
    /// Takes this player's party out of the settlement it is in, the way the settlement menu's Leave option does, and
    /// waits until it is on the map. Nothing to do when it is on the map already. On v1.5.7 a new character starts
    /// inside a town, so a suite that needs the party on the map runs this first. Reports <c>value</c>: the settlement
    /// it left, or "none".
    /// </summary>
    private static IEnumerable<StepWait?> SettlementLeave(StepContext ctx)
    {
        yield return ctx.Until(() => Campaign.Current != null && MobileParty.MainParty != null, "the campaign");
        var from = MobileParty.MainParty.CurrentSettlement;
        ctx.Report("value", from?.StringId ?? "none");
        if (from == null) yield break;
        // The menu's own Leave option first: it runs the consequences a player's click runs, and Coop syncs those.
        var menu = Campaign.Current.CurrentMenuContext;
        var leave = LeaveOption(menu?.GameMenu);
        if (leave >= 0)
        {
            ctx.Log($"in {from.StringId}: menu {menu!.GameMenu.StringId}, option {menu.GameMenu.MenuOptions.ElementAt(leave).IdString}");
            Campaign.Current.GameMenuManager.RunConsequencesOfMenuOption(menu, leave);
        }
        else
        {
            // No settlement menu yet (a new character can start inside a town before one opens): leave as the menu would.
            ctx.Log($"in {from.StringId}, menu {menu?.GameMenu?.StringId ?? "none"} has no Leave option: leaving through the encounter");
            if (TaleWorlds.CampaignSystem.Encounters.PlayerEncounter.Current != null)
            {
                TaleWorlds.CampaignSystem.Encounters.PlayerEncounter.LeaveSettlement();
                TaleWorlds.CampaignSystem.Encounters.PlayerEncounter.Finish(true);
            }
            else LeaveSettlementAction.ApplyForParty(MobileParty.MainParty);
        }
        yield return ctx.Until(() => MobileParty.MainParty.CurrentSettlement == null, $"the party to leave {from.StringId}", TimeSpan.FromSeconds(45));
    }

    /// <summary>The index of a settlement menu's Leave option ("town_leave", "castle_leave", "leave", ...), or -1.</summary>
    private static int LeaveOption(TaleWorlds.CampaignSystem.GameMenus.GameMenu? menu)
    {
        if (menu == null) return -1;
        int i = 0;
        foreach (var option in menu.MenuOptions)
        {
            if (option.IdString.EndsWith("leave", StringComparison.OrdinalIgnoreCase)) return i;
            i++;
        }
        return -1;
    }

    /// <summary>
    /// Server: puts a hero's party at a town's gate with Coop's own console command
    /// (coop.debug.mobile_party.move_to_settlement PARTY TOWN true), so Coop syncs the move its own way; then checks the
    /// party is there. Coop's output is logged, not parsed: the position is what counts.
    /// </summary>
    private static IEnumerable<StepWait?> PartyToTownGate(StepContext ctx)
    {
        var party = HeroArg(ctx).PartyBelongedTo ?? throw new StepFailedException("the hero has no party");
        var settlement = SettlementArg(ctx);
        RunConsole(ctx, "coop.debug.mobile_party.move_to_settlement", party.StringId, settlement.StringId, "true");
        yield return ctx.Settled(() => party.Position.Distance(settlement.GatePosition) < 1f, $"{party.StringId} at {settlement.StringId}'s gate", true, timeout: Sync);
        ctx.Report("value", party.Position.Distance(settlement.GatePosition).ToString("F2"));
    }

    /// <summary>Where a hero's party is (a settlement id, or "none"), settled; with <c>expected</c>, it must be that.</summary>
    private static IEnumerable<StepWait?> PartySettlement(StepContext ctx)
    {
        var party = HeroArg(ctx).PartyBelongedTo ?? throw new StepFailedException("the hero has no party");
        object? expected = ctx.HasArg("expected") ? ctx.Arg("expected") : null;
        yield return ctx.Settled(() => party.CurrentSettlement?.StringId ?? "none", $"{party.StringId}'s settlement", expected, timeout: Sync);
        ctx.Report("value", party.CurrentSettlement?.StringId ?? "none");
    }

    // ---- heroes ----------------------------------------------------------------------------------------------

    private static IEnumerable<StepWait?> AddGold(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        GiveGoldAction.ApplyBetweenCharacters(null, hero, ctx.ArgInt("amount"), true);
        ctx.Report("gold", hero.Gold);
        ctx.Report("value", hero.Gold);
        yield break;
    }

    /// <summary>
    /// Server: sets a hero's level through ModderLords' own admin command (modderlords.edit REQ hero:ID level=N), the
    /// path the App's character editor takes, so a suite checks that edit reaches the players. <c>level</c> sets it;
    /// <c>by</c> raises it from where it is, for a suite that runs on a world another suite may have changed.
    /// </summary>
    private static IEnumerable<StepWait?> HeroAdminLevel(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var level = ctx.HasArg("by") ? hero.Level + ctx.ArgInt("by") : ctx.ArgInt("level");
        ctx.Assert(hero.Level != level, $"{hero.StringId} is already level {level}; pick another so the edit changes something");
        var reply = RunConsole(ctx, "modderlords.edit", "test", "hero:" + hero.StringId, "level=" + level);
        ctx.Assert(reply.Contains("\"ok\":true"), "modderlords.edit refused: " + reply);
        yield return ctx.Settled(() => hero.Level, $"{hero.StringId}'s level", level, timeout: Sync);
        ctx.Report("value", hero.Level);
    }

    /// <summary>A hero's level, settled; with <c>expected</c>, it must be that.</summary>
    private static IEnumerable<StepWait?> HeroLevel(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        object? expected = ctx.HasArg("expected") ? ctx.ArgInt("expected") : (object?)null;
        yield return ctx.Settled(() => hero.Level, $"{hero.StringId}'s level", expected, timeout: Sync);
        ctx.Report("value", hero.Level);
    }

    /// <summary>
    /// Server: opens a perk for a hero with HeroDeveloper.AddPerk, the call Coop's character-screen handler makes on the
    /// server when a player confirms a perk. Reports the hero's max hit points after it.
    /// A player can only pick a perk they have the skill for, and the game drops any other perk when it loads a save
    /// (Hero.AfterLoad), as a rejoining player's game does. So a hero below the perk's skill first gets that skill
    /// raised to it, with HeroDeveloper.ChangeSkillLevel, which Coop sends to every player. Reports the levels added as
    /// <c>skillRaised</c>.
    /// </summary>
    private static IEnumerable<StepWait?> AddPerk(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var perk = PerkArg(ctx);
        ctx.Assert(!hero.GetPerkValue(perk), $"{hero.StringId} already has {perk.StringId}; pick another so the step changes something");
        var raise = (int)Math.Ceiling(perk.RequiredSkillValue) - hero.GetSkillValue(perk.Skill);
        if (raise > 0)
        {
            hero.HeroDeveloper.ChangeSkillLevel(perk.Skill, raise, false);
            var needed = (int)Math.Ceiling(perk.RequiredSkillValue);
            yield return ctx.Settled(() => hero.GetSkillValue(perk.Skill) >= needed ? "true" : "false", $"{hero.StringId}'s {perk.Skill.StringId} to reach {needed}", "true", timeout: Sync);
        }
        ctx.Report("skillRaised", Math.Max(0, raise));
        hero.HeroDeveloper.AddPerk(perk);
        yield return ctx.Settled(() => hero.GetPerkValue(perk) ? "true" : "false", $"{hero.StringId} to have {perk.StringId}", "true", timeout: Sync);
        ctx.Report("maxHitPoints", hero.MaxHitPoints);
        ctx.Report("value", "true");
    }

    /// <summary>Whether a hero has a perk ("true"/"false"), settled; with <c>expected</c>, it must be that.</summary>
    private static IEnumerable<StepWait?> HasPerk(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var perk = PerkArg(ctx);
        object? expected = ctx.HasArg("expected") ? ctx.Arg("expected").ToLowerInvariant() : null;
        yield return ctx.Settled(() => hero.GetPerkValue(perk) ? "true" : "false", $"whether {hero.StringId} has {perk.StringId}", expected, timeout: Sync);
        ctx.Report("value", hero.GetPerkValue(perk) ? "true" : "false");
    }

    /// <summary>A hero's maximum hit points as this game calculates them (perks included), settled; with <c>expected</c>, it must be that.</summary>
    private static IEnumerable<StepWait?> MaxHitPoints(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        object? expected = ctx.HasArg("expected") ? ctx.ArgInt("expected") : (object?)null;
        yield return ctx.Settled(() => hero.MaxHitPoints, $"{hero.StringId}'s max hit points", expected, timeout: Sync);
        ctx.Report("hitPoints", hero.HitPoints);
        ctx.Report("value", hero.MaxHitPoints);
    }

    /// <summary>
    /// Any side: a hero's age in game days (<c>value</c>; <c>years</c> too). With <c>expected</c> (days) waits until the
    /// age is within <c>toleranceDays</c> (default 1.5) of it; with <c>atLeast</c> (days, plus <c>plusDays</c>), until it is at least that.
    /// Days, not years: a Bannerlord year is 84 days, so a few days' aging hides in a rounded year.
    /// </summary>
    private static IEnumerable<StepWait?> HeroAge(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        double Days() => (CampaignTime.Now - hero.BirthDay).ToDays;
        double Num(string arg) => double.Parse(ctx.Arg(arg), System.Globalization.NumberStyles.Float, inv);
        if (ctx.HasArg("expected"))
        {
            var want = Num("expected");
            var tolerance = ctx.HasArg("toleranceDays") ? Num("toleranceDays") : 1.5;
            yield return ctx.Until(() => Math.Abs(Days() - want) <= tolerance,
                $"{hero.StringId}'s age to be {want.ToString("F1", inv)} days (+/- {tolerance.ToString(inv)}); it is {Days().ToString("F1", inv)}", Sync);
        }
        if (ctx.HasArg("atLeast"))
        {
            var min = Num("atLeast") + (ctx.HasArg("plusDays") ? Num("plusDays") : 0);
            yield return ctx.Until(() => Days() >= min, $"{hero.StringId}'s age to reach {min.ToString("F1", inv)} days; it is {Days().ToString("F1", inv)}", Sync);
        }
        ctx.Report("years", hero.Age.ToString("F2", inv));
        ctx.Report("value", Days().ToString("F2", inv));
    }

    /// <summary>
    /// Server: hires a free wanderer as a companion of the hero's clan and puts them in the hero's party, as the tavern's
    /// hire does (AddCompanionAction, AddHeroToPartyAction). Reports the companion's id (<c>hero</c>, for later steps'
    /// <c>hero</c> argument) and name.
    /// </summary>
    private static IEnumerable<StepWait?> AddCompanion(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var party = hero.PartyBelongedTo ?? throw new StepFailedException($"{hero.StringId} is in no party");
        ctx.Assert(hero.Clan != null, $"{hero.StringId} has no clan");
        var wanderer = Hero.AllAliveHeroes.Where(h => h.IsWanderer && h.CompanionOf == null && h.PartyBelongedTo == null && !h.IsPrisoner)
            .OrderBy(h => h.StringId, StringComparer.Ordinal).FirstOrDefault() ?? throw new StepFailedException("no free wanderer");
        if (!wanderer.IsActive) wanderer.ChangeState(Hero.CharacterStates.Active);
        AddCompanionAction.Apply(hero.Clan!, wanderer);
        AddHeroToPartyAction.Apply(wanderer, party);
        ctx.Assert(wanderer.Clan == hero.Clan && wanderer.PartyBelongedTo == party, $"{wanderer.StringId} did not join {hero.StringId}'s clan and party");
        ctx.Log($"{wanderer.StringId} '{HeroNames.Plain(wanderer)}' joined {hero.StringId}'s clan and party");
        ctx.Report("hero", wanderer.StringId);
        ctx.Report("target", "hero:" + wanderer.StringId);
        ctx.Report("value", HeroNames.Plain(wanderer) ?? wanderer.StringId);
        yield break;
    }

    /// <summary>
    /// Server: marries the hero to an unmarried adult of the other sex who leads no clan and no party, with the game's
    /// own MarriageAction, which moves the spouse into the hero's clan. A hero already married to someone of their own
    /// clan (a player's hero keeps its world between runs) keeps that spouse. Reports the spouse's id (<c>hero</c>) and
    /// name.
    /// </summary>
    private static IEnumerable<StepWait?> Marry(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        if (hero.Spouse is { } married)
        {
            ctx.Assert(married.IsAlive && married.Clan == hero.Clan, $"{hero.StringId} is already married to {married.StringId}, of another clan");
            ctx.Log($"{hero.StringId} is already married to {married.StringId} '{HeroNames.Plain(married)}' of their clan; keeping them");
            ctx.Report("hero", married.StringId);
            ctx.Report("clan", married.Clan?.StringId ?? "");
            ctx.Report("value", HeroNames.Plain(married) ?? married.StringId);
            yield break;
        }
        var spouse = Hero.AllAliveHeroes.Where(h => h.IsLord && h != hero && h.IsFemale != hero.IsFemale && h.Spouse == null
                && !h.IsChild && h.Age < 40 && h.Clan != null && h.Clan != hero.Clan && h.Clan.Leader != h
                && h.PartyBelongedTo == null && !h.IsPrisoner && h.IsActive)
            .OrderBy(h => h.StringId, StringComparer.Ordinal).FirstOrDefault() ?? throw new StepFailedException("no one free to marry");
        MarriageAction.Apply(hero, spouse, false);
        ctx.Assert(hero.Spouse == spouse, $"{hero.StringId} did not marry {spouse.StringId}");
        ctx.Log($"{hero.StringId} married {spouse.StringId} '{HeroNames.Plain(spouse)}', now of clan {spouse.Clan?.StringId}");
        ctx.Report("hero", spouse.StringId);
        ctx.Report("clan", spouse.Clan?.StringId ?? "");
        ctx.Report("value", HeroNames.Plain(spouse) ?? spouse.StringId);
        yield break;
    }

    /// <summary>
    /// Server: kills the hero with the game's own KillCharacterAction (murder, no killer, no notification), which Coop
    /// sends to every player. Never a player's own hero. Reports the hero's name.
    /// </summary>
    private static IEnumerable<StepWait?> Kill(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        ctx.Assert(hero.IsAlive, $"{hero.StringId} is already dead");
        ctx.Assert(!hero.IsHumanPlayerCharacter && hero.Clan?.Leader != hero, $"{hero.StringId} is a player's hero or leads a clan; not killing them");
        KillCharacterAction.ApplyByMurder(hero, null, false);
        ctx.Assert(!hero.IsAlive, $"{hero.StringId} did not die");
        ctx.Log($"{hero.StringId} '{HeroNames.Plain(hero)}' died");
        ctx.Report("value", HeroNames.Plain(hero) ?? hero.StringId);
        yield break;
    }

    /// <summary>
    /// Server: sets one of ModderLords' gameplay rules (<c>rule</c>: a ModderLordsSettings property, e.g. BothPerks;
    /// <c>value</c>: true/false, or a choice's name for a choice rule such as OfflineAging), as the App's Apply does.
    /// Reflection: this assembly has no Coop reference.
    /// </summary>
    private static IEnumerable<StepWait?> RuleSet(StepContext ctx)
    {
        var name = ctx.Arg("rule");
        var settings = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("ModderLords.CompatSync.Coop.ModderLordsSettings", false))
            .FirstOrDefault(t => t != null) ?? throw new StepFailedException("ModderLordsSettings is not loaded in this game (ModderLords.CompatSync.Coop)");
        var property = settings.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
        ctx.Assert(property != null && (property.PropertyType == typeof(bool) || property.PropertyType.IsEnum), $"ModderLordsSettings has no rule '{name}'");
        var type = property!.PropertyType;
        string Text(object? v) => v is bool b ? (b ? "true" : "false") : v?.ToString() ?? "";
        object value;
        if (type == typeof(bool)) value = string.Equals(ctx.Arg("value"), "true", StringComparison.OrdinalIgnoreCase);
        else
        {
            var names = Enum.GetNames(type);
            var match = names.FirstOrDefault(n => string.Equals(n, ctx.Arg("value"), StringComparison.OrdinalIgnoreCase));
            ctx.Assert(match != null, $"'{ctx.Arg("value")}' is not one of {name}'s choices: {string.Join(", ", names)}");
            value = Enum.Parse(type, match!);
        }
        // What it was, so a suite on a shared world can put it back for the suites after it.
        ctx.Report("before", Text(property.GetValue(null)));
        property.SetValue(null, value);
        ctx.Report("value", Text(value));
        yield break;
    }

    /// <summary>
    /// Runs a console command in this game: <c>command</c> (e.g. modderlords.give) with arguments <c>a1</c> to <c>a8</c>,
    /// each split on spaces as the console does (an argument can be a $ref, which only stands as a whole value). With
    /// <c>expect</c>, the output must contain it; an admin command's reply must not say "ok":false. Reports the output.
    /// </summary>
    private static IEnumerable<StepWait?> ConsoleStep(StepContext ctx)
    {
        var args = Enumerable.Range(1, 8).Where(i => ctx.HasArg("a" + i))
            .SelectMany(i => ctx.Arg("a" + i).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)).ToArray();
        var output = RunConsole(ctx, ctx.Arg("command"), args);
        ctx.Assert(output.IndexOf("\"ok\":false", StringComparison.Ordinal) < 0, "the command failed: " + output);
        if (ctx.HasArg("expect"))
            ctx.Assert(output.IndexOf(ctx.Arg("expect"), StringComparison.OrdinalIgnoreCase) >= 0, $"the output does not contain '{ctx.Arg("expect")}': {output}");
        ctx.Report("value", output);
        yield break;
    }

    /// <summary>
    /// Waits for a line containing <c>text</c> in this game's ModderLords.Compat log (the last 2000 lines). With
    /// <c>log: game</c> it reads the game's own log instead (<c>rgl_log_&lt;pid&gt;.txt</c>, where mods' Debug.Print lines
    /// go, the standalone co-op compat modules' included), and waits until at least <c>atLeast</c> lines (default 1)
    /// contain the text (or more than <c>moreThan</c>, an earlier step's <c>count</c>); it reports how many as <c>count</c>.
    /// </summary>
    private static IEnumerable<StepWait?> SawLog(StepContext ctx)
    {
        var text = ctx.Arg("text");
        var timeout = TimeSpan.FromSeconds(ctx.ArgInt("timeoutSeconds", 30));
        if (ctx.Arg("log", "compat") == "game")
        {
            var atLeast = ctx.HasArg("moreThan") ? ctx.ArgInt("moreThan", 0) + 1 : ctx.ArgInt("atLeast", 1);
            var count = 0;
            string? last = null;
            yield return ctx.Until(() =>
            {
                var lines = (ErrorSteps.Read(ErrorSteps.GameLogPath, ctx) ?? "").Split('\n').Where(l => l.IndexOf(text, StringComparison.Ordinal) >= 0).ToList();
                count = lines.Count;
                last = lines.LastOrDefault()?.TrimEnd('\r');
                return count >= atLeast;
            }, $"{atLeast} line(s) containing '{text}' in the game's log", timeout);
            ctx.Report("count", count);
            ctx.Report("value", last);
            yield break;
        }
        string? found = null;
        yield return ctx.Until(() => (found = ModderLords.CompatSync.Log.FindRecent(text)) != null,
            $"a ModderLords.Compat log line containing '{text}'", timeout);
        ctx.Report("value", found);
    }

    /// <summary>
    /// Server: an adult, living lord of the sex in <c>sex</c> (male or female) who leads no clan or party, is no
    /// prisoner, and is not <c>notHero</c>. Reports their id (<c>hero</c>), the admin commands' <c>target</c> (hero:id) and name.
    /// </summary>
    private static IEnumerable<StepWait?> PickLord(StepContext ctx)
    {
        var female = string.Equals(ctx.Arg("sex", "male"), "female", StringComparison.OrdinalIgnoreCase);
        var not = ctx.Arg("notHero", "");
        var hero = Hero.AllAliveHeroes.Where(h => h.IsLord && h.IsFemale == female && !h.IsChild && h.IsActive && h.StringId != not
                && h.Clan != null && h.Clan.Leader != h && h.PartyBelongedTo == null && !h.IsPrisoner && !h.IsHumanPlayerCharacter)
            .OrderBy(h => h.StringId, StringComparer.Ordinal).FirstOrDefault() ?? throw new StepFailedException("no such lord");
        ctx.Report("hero", hero.StringId);
        ctx.Report("target", "hero:" + hero.StringId);
        ctx.Report("value", HeroNames.Plain(hero) ?? hero.StringId);
        yield break;
    }

    /// <summary>
    /// Any side: runs a console command (<c>command</c>, with <c>args</c> split on spaces) and reports its output as
    /// <c>value</c>. With <c>field</c>, <c>value</c> is that key read from JSON output (<c>a.b</c> reads key <c>b</c>
    /// inside <c>a</c>, the first match). <c>expect</c> must appear in the output, <c>notExpect</c> must not;
    /// <c>expected</c> is the exact <c>value</c>. With <c>untilSeconds</c> it runs the command again each frame until
    /// the checks pass, for up to that long. A mod's own commands become test steps this way, with no step DLL.
    /// </summary>
    private static IEnumerable<StepWait?> ConsoleRun(StepContext ctx)
    {
        var command = ctx.Arg("command");
        var args = ctx.HasArg("args") ? ctx.Arg("args").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();
        ctx.Assert(TaleWorlds.Library.CommandLineFunctionality.HasFunctionForCommand(command), $"the console command {command} is not registered in this game");
        string output = "", value = "";
        string? Check()
        {
            output = TaleWorlds.Library.CommandLineFunctionality.CallFunction(command, args.ToList(), out _) ?? "";
            value = output.Trim();
            if (ctx.HasArg("field"))
            {
                var found = JsonField(output, ctx.Arg("field"));
                if (found == null) return $"{command}'s output has no field {ctx.Arg("field")}: {output}";
                value = found;
            }
            if (ctx.HasArg("expect") && output.IndexOf(ctx.Arg("expect"), StringComparison.Ordinal) < 0)
                return $"{command} said \"{output}\", expected it to contain \"{ctx.Arg("expect")}\"";
            if (ctx.HasArg("notExpect") && output.IndexOf(ctx.Arg("notExpect"), StringComparison.Ordinal) >= 0)
                return $"{command} said \"{output}\", expected no \"{ctx.Arg("notExpect")}\"";
            if (ctx.HasArg("expected") && value != ctx.Arg("expected"))
                return $"{command}: {ctx.Arg("field", "output")} is {value}, expected {ctx.Arg("expected")}";
            return null;
        }
        // untilSeconds: run the command again each frame until its checks pass (a mission loading, a menu opening).
        if (ctx.HasArg("untilSeconds"))
        {
            string? last = null;
            yield return ctx.Until(() => (last = Check()) == null, $"{command} {string.Join(" ", args)} to pass ({last})",
                TimeSpan.FromSeconds(ctx.ArgInt("untilSeconds")));
        }
        var problem = Check();
        ctx.Log($"{command} {string.Join(" ", args)} -> {output}");
        ctx.Assert(problem == null, problem ?? "");
        ctx.Report("output", output);
        ctx.Report("value", value);
    }

    /// <summary>A key's value in flat JSON text (strings unquoted), the path's segments matched in order; null when absent.</summary>
    internal static string? JsonField(string json, string path)
    {
        var at = 0;
        string? last = null;
        foreach (var key in path.Split('.'))
        {
            var m = System.Text.RegularExpressions.Regex.Match(json.Substring(at),
                "\"" + System.Text.RegularExpressions.Regex.Escape(key) + "\"\\s*:\\s*(\"(?<s>(?:[^\"\\\\]|\\\\.)*)\"|(?<v>[^,}\\]\\s]+))");
            if (!m.Success) return null;
            last = m.Groups["s"].Success ? m.Groups["s"].Value : m.Groups["v"].Value;
            at += m.Index + m.Length - (m.Groups["v"].Success ? m.Groups["v"].Length : m.Groups["s"].Length + 2);
        }
        return last;
    }

    /// <summary>Runs a console command in this game (Coop's and ModderLords' commands register there) and logs its output.</summary>
    private static string RunConsole(StepContext ctx, string command, params string[] args)
    {
        ctx.Assert(TaleWorlds.Library.CommandLineFunctionality.HasFunctionForCommand(command), $"the console command {command} is not registered in this game");
        var output = TaleWorlds.Library.CommandLineFunctionality.CallFunction(command, args.ToList(), out var found);
        ctx.Log($"{command} {string.Join(" ", args)} -> {output}");
        ctx.Assert(found, $"the console command {command} was not found when called");
        return output ?? "";
    }

    /// <summary>
    /// Creates a villager party at each village bound to the town named <c>near</c> (e.g. Danustica), as the game's
    /// VillagerCampaignBehavior does (VillagerPartyComponent.CreateVillagerParty, then entering the village), and
    /// reports their ids (<c>ids</c>, comma-separated). A brand-new party is what Coop has to register and send.
    /// </summary>
    private static IEnumerable<StepWait?> SpawnVillagers(StepContext ctx)
    {
        var nearName = ctx.Arg("near");
        var town = Settlement.All.FirstOrDefault(s => s.Name?.ToString() == nearName)
            ?? throw new StepFailedException($"no settlement named {nearName}");
        var ids = new List<string>();
        foreach (var village in Village.All.Where(v => v.Bound == town).ToList())
        {
            var template = village.Settlement.Culture.VillagerPartyTemplate;
            var party = TaleWorlds.CampaignSystem.Party.PartyComponents.VillagerPartyComponent
                .CreateVillagerParty(template.StringId + "_1", village);
            EnterSettlementAction.ApplyForParty(party, village.Settlement);
            ids.Add(party.StringId);
            ctx.Log($"spawned {party.StringId} at {village.Name}: name='{party.Name}' troops={party.MemberRoster.TotalManCount}");
        }
        if (ids.Count == 0)
            throw new StepFailedException($"no villages bound to {nearName}");
        ctx.Report("ids", string.Join(",", ids));
        yield break;
    }

    /// <summary>
    /// Lists every active party whose name is the game's fallback ("unnamedMobileParty"), with its component, kind and
    /// home settlement, and the villager parties near <c>near</c> (a settlement name, e.g. Danustica). Fails when more
    /// than <c>max</c> (0 by default) parties are unnamed. A player report: almost every villager party read
    /// "unnamed MobileParty" on the map in a Retinues 2.0 Coop game.
    /// </summary>
    private static IEnumerable<StepWait?> PartyNames(StepContext ctx)
    {
        // days: run the clock first (the game's own control; time.passDays goes through Coop's command when Coop is
        // loaded, which does nothing in single player).
        var days = ctx.ArgInt("days", 0);
        if (days > 0)
        {
            var end = CampaignTime.Now + CampaignTime.Days(days);
            ctx.Log($"time: now={CampaignTime.Now} lock={Campaign.Current.TimeControlModeLock} mode={Campaign.Current.TimeControlMode} state={GameStateManager.Current?.ActiveState?.GetType().Name}");
            Campaign.Current.SetTimeControlModeLock(false);
            Campaign.Current.TimeControlMode = CampaignTimeControlMode.UnstoppableFastForward;
            ctx.Log($"time set: mode={Campaign.Current.TimeControlMode}");
            try
            {
                yield return ctx.Until(() =>
                {
                    if (Campaign.Current.TimeControlMode == CampaignTimeControlMode.Stop)
                        Campaign.Current.TimeControlMode = CampaignTimeControlMode.UnstoppableFastForward;
                    return CampaignTime.Now >= end;
                }, $"{days} game days to pass", TimeSpan.FromSeconds(ctx.ArgInt("realSeconds", 300)));
            }
            finally
            {
                ctx.Log($"time end: now={CampaignTime.Now} mode={Campaign.Current.TimeControlMode} state={GameStateManager.Current?.ActiveState?.GetType().Name}");
                Campaign.Current.TimeControlMode = CampaignTimeControlMode.Stop;
            }
        }
        var unnamed = new List<string>();
        int villagers = 0;
        foreach (var p in MobileParty.All.ToList())
        {
            if (p == null || !p.IsActive)
                continue;
            if (p.IsVillager)
                villagers++;
            var name = p.Name?.ToString() ?? "(null)";
            if (name.IndexOf("unnamed", StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            unnamed.Add($"{p.StringId} component={p.PartyComponent?.GetType().Name ?? "null"} villager={p.IsVillager} "
                + $"home={p.HomeSettlement?.Name} custom={p.Party?.CustomName}");
        }
        var nearName = ctx.Arg("near", "");
        if (nearName.Length > 0)
        {
            var town = Settlement.All.FirstOrDefault(s => s.Name?.ToString() == nearName)
                ?? throw new StepFailedException($"no settlement named {nearName}");
            foreach (var p in MobileParty.All.Where(p => p.IsActive && p.IsVillager
                && p.HomeSettlement?.Village?.Bound == town).ToList())
                ctx.Log($"near {nearName}: {p.StringId} name='{p.Name}' component={p.PartyComponent?.GetType().Name ?? "null"}");
        }
        foreach (var line in unnamed.Take(40))
            ctx.Log("unnamed: " + line);
        ctx.Report("villagers", villagers);
        ctx.Report("unnamed", unnamed.Count);
        if (unnamed.Count > ctx.ArgInt("max", 0))
            throw new StepFailedException($"{unnamed.Count} unnamed parties (of {villagers} villager parties); first: {unnamed.FirstOrDefault()}");
        yield break;
    }

    /// <summary>
    /// A hero's gold (<c>heroName</c>; with <c>own</c> "true", this game's own main hero, which on the Coop server is
    /// no player's), settled. With <c>expected</c> it must be that; with <c>below</c> it waits for it to drop under that
    /// first (a charge the server makes and Coop brings to the player's game).
    /// </summary>
    private static IEnumerable<StepWait?> Gold(StepContext ctx)
    {
        var hero = ctx.Arg("own", "false") == "true" ? Hero.MainHero ?? throw new StepFailedException("this game has no main hero") : HeroArg(ctx);
        if (ctx.HasArg("below"))
        {
            var below = ctx.ArgInt("below");
            yield return ctx.Until(() => hero.Gold < below, $"{hero.StringId}'s gold to drop below {below} (now {hero.Gold})", Sync);
        }
        object? expected = ctx.HasArg("expected") ? ctx.ArgInt("expected") : (object?)null;
        yield return ctx.Settled(() => hero.Gold, $"{hero.StringId}'s gold", expected, timeout: Sync);
        ctx.Report("value", hero.Gold);
    }

    // ---- items -----------------------------------------------------------------------------------------------

    private static IEnumerable<StepWait?> AddItem(StepContext ctx)
    {
        var party = HeroArg(ctx).PartyBelongedTo ?? throw new StepFailedException("the hero has no party");
        var item = ItemArg(ctx);
        party.ItemRoster.AddToCounts(item, ctx.ArgInt("count"));
        ctx.Report("value", party.ItemRoster.GetItemNumber(item));
        yield break;
    }

    private static IEnumerable<StepWait?> PartyItemCount(StepContext ctx)
    {
        var party = HeroArg(ctx).PartyBelongedTo ?? throw new StepFailedException("the hero has no party");
        var item = ItemArg(ctx);
        object? expected = ctx.HasArg("expected") ? ctx.ArgInt("expected") : (object?)null;
        yield return ctx.Settled(() => party.ItemRoster.GetItemNumber(item), $"{party.StringId}'s {item.StringId}", expected, timeout: Sync);
        ctx.Dump("party-roster", Describe(party.ItemRoster));
        ctx.Report("value", party.ItemRoster.GetItemNumber(item));
    }

    // ---- troops ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Server: adds <c>count</c> of <c>troop</c> (a StringId) to the hero's party. With <c>upgradeable</c> true they
    /// also get the XP for <c>count</c> upgrades to the troop's first upgrade target.
    /// </summary>
    private static IEnumerable<StepWait?> AddTroops(StepContext ctx)
    {
        var party = HeroArg(ctx).PartyBelongedTo ?? throw new StepFailedException("the hero has no party");
        var troop = TroopArg(ctx);
        var count = ctx.ArgInt("count");
        var xp = 0;
        if (ctx.HasArg("upgradeable") && ctx.Arg("upgradeable") == "true")
        {
            ctx.Assert(troop.UpgradeTargets?.Length > 0, $"{troop.StringId} has no upgrade target");
            xp = troop.GetUpgradeXpCost(party.Party, 0) * count;
        }
        party.MemberRoster.AddToCounts(troop, count, xpChange: xp);
        ctx.Report("value", party.MemberRoster.GetTroopRoster().Where(e => e.Character == troop).Sum(e => e.Number));
        ctx.Report("xp", xp);
        yield break;
    }

    /// <summary>
    /// Any: how many of <c>troop</c> the hero's party holds; with <c>expected</c> it waits for that number, and with
    /// <c>before</c> and <c>change</c> for <c>before + change</c>.
    /// </summary>
    private static IEnumerable<StepWait?> PartyTroopCount(StepContext ctx)
    {
        var party = HeroArg(ctx).PartyBelongedTo ?? throw new StepFailedException("the hero has no party");
        var troop = TroopArg(ctx);
        int Count() => party.MemberRoster.GetTroopRoster().Where(e => e.Character == troop).Sum(e => e.Number);
        object? expected = ctx.HasArg("expected") ? ctx.ArgInt("expected")
            : ctx.HasArg("before") ? ctx.ArgInt("before") + ctx.ArgInt("change") : (object?)null;
        yield return ctx.Settled(() => Count(), $"{party.StringId}'s {troop.StringId}", expected, timeout: Sync);
        ctx.Report("value", Count());
    }

    /// <summary>
    /// Player: opens the party screen as the party button does (PartyScreenHelper.OpenScreenAsNormal), upgrades
    /// <c>count</c> of <c>troop</c> to its first upgrade target as the upgrade button does (an UpgradeTroop command), and
    /// presses Done (CloseScreen(false), which runs DoneLogic once). Vanilla writes the upgrade straight into the party's
    /// roster, so Coop logs "Client attempted to AddToCountsAtIndex on a managed TroopRoster" for it, and sends the
    /// screen's upgrades to the server on Done (report tp1g-x47q-b3qz-d1zq).
    /// </summary>
    private static IEnumerable<StepWait?> UpgradeOnScreen(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var count = ctx.ArgInt("count");
        ctx.Assert(troop.UpgradeTargets?.Length > 0, $"{troop.StringId} has no upgrade target");
        PartyScreenHelper.OpenScreenAsNormal();
        yield return ctx.Until(() => PartyScreenHelper.GetActivePartyState()?.PartyScreenLogic != null, "the party screen to open", TimeSpan.FromSeconds(20));
        var logic = PartyScreenHelper.GetActivePartyState().PartyScreenLogic;
        var side = PartyScreenLogic.PartyRosterSide.Right;
        var roster = logic.MemberRosters[(int)side];
        var index = roster.FindIndexOfTroop(troop);
        ctx.Assert(index >= 0, $"the party screen shows no {troop.StringId}");
        var command = new PartyScreenLogic.PartyCommand();
        command.FillForUpgradeTroop(side, PartyScreenLogic.TroopType.Member, troop, count, 0, index);
        ctx.Assert(logic.ValidateCommand(command), $"the party screen refuses to upgrade {count} {troop.StringId}");
        logic.AddCommand(command);
        ctx.Log($"on the screen after the upgrade: {troop.StringId} {roster.GetTroopRoster().Where(e => e.Character == troop).Sum(e => e.Number)}, {troop.UpgradeTargets[0].StringId} {roster.GetTroopRoster().Where(e => e.Character == troop.UpgradeTargets[0]).Sum(e => e.Number)}");
        ctx.Report("target", troop.UpgradeTargets[0].StringId);
        PartyScreenHelper.CloseScreen(false);
        yield return ctx.Until(() => !(GameStateManager.Current?.ActiveState is PartyState), "the party screen to close", TimeSpan.FromSeconds(20));
    }

    private static CharacterObject TroopArg(StepContext ctx)
    {
        var id = ctx.Arg("troop");
        return MBObjectManager.Instance.GetObject<CharacterObject>(id) ?? throw new StepFailedException($"no troop '{id}' in this world");
    }

    private static IEnumerable<StepWait?> StashCount(StepContext ctx)
    {
        var stash = StashArg(ctx);
        var item = ItemArg(ctx);
        object? expected = ctx.HasArg("expected") ? ctx.ArgInt("expected") : (object?)null;
        yield return ctx.Settled(() => stash.GetItemNumber(item), $"the stash's {item.StringId}", expected, timeout: Sync);
        ctx.Dump("stash", Describe(stash));
        // Coop's id for this stash: without one on a player's game, a deposit reaches the server with no source roster
        // and only the party is written (run 6 lost the grain that way).
        ctx.Report("coopId", CoopWatch.CoopId(stash));
        ctx.Report("value", stash.GetItemNumber(item));
    }

    /// <summary>
    /// Opens the town's stash the way the town menu does (InventoryScreenHelper.OpenScreenAsStash on
    /// Settlement.CurrentSettlement.Stash, so settlement.enter goes first), moves
    /// <c>count</c> of <c>item</c> from the party into it, and presses Done, which is where Coop takes over.
    /// </summary>
    private static IEnumerable<StepWait?> StashDeposit(StepContext ctx)
    {
        var stash = MenuStashArg(ctx);
        var item = ItemArg(ctx);
        var count = ctx.ArgInt("count");
        var party = MobileParty.MainParty.ItemRoster;
        var stashBefore = stash.GetItemNumber(item);
        var partyBefore = party.GetItemNumber(item);
        ctx.Assert(count > 0, $"count must be at least 1, not {count}");
        // One stack is moved, as one drag in the screen does: an item can sit in several stacks (one per modifier), and
        // the party's total across them is not what a single transfer can move.
        var stack = party.Where(e => e.EquipmentElement.Item == item).OrderByDescending(e => e.Amount).FirstOrDefault();
        ctx.Assert(stack.Amount >= count, $"the party's largest stack of {item.StringId} holds {stack.Amount} (of {partyBefore} in all), fewer than the {count} to deposit");
        var stashId = CoopWatch.CoopId(stash);
        ctx.Log($"Coop's id for the stash: {stashId}; for the party's roster: {CoopWatch.CoopId(party)}");
        ctx.Report("stashCoopId", stashId);

        foreach (var wait in OpenStash(ctx, stash)) yield return wait;
        var logic = InventoryScreenHelper.GetActiveInventoryState().InventoryLogic;
        logic.AddTransferCommand(TransferCommand.Transfer(count, InventoryLogic.InventorySide.PlayerInventory, InventoryLogic.InventorySide.OtherInventory,
            stack, EquipmentIndex.None, EquipmentIndex.None, Hero.MainHero.CharacterObject));
        // What Coop's Done will send: the screen's rosters after the move, before Coop takes over.
        ctx.Log($"after the move, before Done: stash {stash.GetItemNumber(item)}, party {party.GetItemNumber(item)} {item.StringId}"
            + $"; the screen's left roster is the stash: {ReferenceEquals(logic.GetElementsInRoster(InventoryLogic.InventorySide.OtherInventory), stash)}");
        foreach (var wait in DoneAndClose(ctx)) yield return wait;

        // Wait for both to stop changing, then say what each holds: a timeout alone would hide which side moved.
        yield return ctx.Settled(() => stash.GetItemNumber(item) * 100000 + party.GetItemNumber(item), "the stash and the party's items", timeout: Sync);
        ctx.Dump("stash", Describe(stash));
        ctx.Dump("party-roster", Describe(party));
        ctx.Assert(stash.GetItemNumber(item) == stashBefore + count && party.GetItemNumber(item) == partyBefore - count,
            $"after Done the stash holds {stash.GetItemNumber(item)} {item.StringId} (was {stashBefore}, expected {stashBefore + count}) and the party {party.GetItemNumber(item)} (was {partyBefore}, expected {partyBefore - count})");
        ctx.Report("value", stash.GetItemNumber(item));
        ctx.Report("party", party.GetItemNumber(item));
    }

    /// <summary>Opens the stash and presses Done with no change, <c>times</c> times; the stash must read <c>expected</c> after each.</summary>
    private static IEnumerable<StepWait?> StashReopen(StepContext ctx)
    {
        var stash = MenuStashArg(ctx);
        var item = ItemArg(ctx);
        var times = ctx.ArgInt("times", 3);
        var expected = ctx.ArgInt("expected");
        var partyBefore = MobileParty.MainParty.ItemRoster.GetItemNumber(item);
        var seen = new List<int>();
        for (int i = 1; i <= times; i++)
        {
            foreach (var wait in OpenStash(ctx, stash)) yield return wait;
            foreach (var wait in DoneAndClose(ctx)) yield return wait;
            yield return ctx.Settled(() => stash.GetItemNumber(item), $"the stash after reopening {i}", timeout: Sync);
            seen.Add(stash.GetItemNumber(item));
            ctx.Log($"reopen {i}: stash {seen[seen.Count - 1]}, party {MobileParty.MainParty.ItemRoster.GetItemNumber(item)}");
            if (seen[seen.Count - 1] != expected) ctx.Dump($"stash-after-reopen-{i}", Describe(stash));
            ctx.Assert(seen[seen.Count - 1] == expected, $"after reopening {i} time(s) the stash holds {seen[seen.Count - 1]} {item.StringId}, expected {expected}");
        }
        var partyAfter = MobileParty.MainParty.ItemRoster.GetItemNumber(item);
        ctx.Assert(partyAfter == partyBefore, $"reopening changed the party's {item.StringId} from {partyBefore} to {partyAfter}");
        ctx.Report("value", stash.GetItemNumber(item));
    }

    private static IEnumerable<StepWait?> OpenStash(StepContext ctx, ItemRoster stash)
    {
        InventoryScreenHelper.OpenScreenAsStash(stash);
        yield return ctx.Until(() => InventoryScreenHelper.GetActiveInventoryState()?.InventoryLogic != null, "the stash screen to open", TimeSpan.FromSeconds(20));
    }

    private static IEnumerable<StepWait?> DoneAndClose(StepContext ctx)
    {
        // Exactly what the screen's Done button does (SPInventoryVM.HandleDone): CloseScreen(false), which runs the
        // logic's DoneLogic once and pops the screen. Calling DoneLogic first as well pressed Done twice: Coop sent a
        // second, stale trade (stash empty, party as it started) that took the deposit back out of the stash (run 9).
        InventoryScreenHelper.CloseScreen(false);
        yield return ctx.Until(() => !(GameStateManager.Current?.ActiveState is InventoryState), "the stash screen to close", TimeSpan.FromSeconds(20));
    }

    // ---- arguments -------------------------------------------------------------------------------------------

    /// <summary>
    /// The <c>heroName</c> argument (a name, as game.whoAmI reports it), or <c>hero</c> (a StringId), or on a player's
    /// game, this player's hero. A player's hero is found by name: its StringId differs between the server and the game.
    /// </summary>
    internal static Hero HeroArg(StepContext ctx)
    {
        if (ctx.HasArg("heroName"))
        {
            var name = ctx.Arg("heroName");
            // Hero.FindAll searches Campaign.Characters, which on a player's game lacks Coop's local copy of that
            // player's own hero (run 5), so this player's hero is matched by name too. On the server, a player hero
            // can be missing from it as well (both-perks run 1), so the campaign's own hero lists are searched too.
            return HeroNames.Single(name);
        }
        if (!ctx.HasArg("hero"))
            return !ctx.IsServer && Hero.MainHero != null ? Hero.MainHero : throw new StepFailedException("the plan gives no argument 'hero'");
        var id = ctx.Arg("hero");
        return Hero.FindFirst(h => h.StringId == id) ?? throw new StepFailedException($"no hero '{id}' in this world");
    }

    private static PerkObject PerkArg(StepContext ctx)
    {
        var id = ctx.Arg("perk");
        return MBObjectManager.Instance.GetObject<PerkObject>(id) ?? throw new StepFailedException($"no perk '{id}'");
    }

    private static ItemObject ItemArg(StepContext ctx)
    {
        var id = ctx.Arg("item");
        return MBObjectManager.Instance.GetObject<ItemObject>(id) ?? throw new StepFailedException($"no item '{id}'");
    }

    private static Settlement SettlementArg(StepContext ctx)
    {
        var id = ctx.Arg("town");
        return Settlement.Find(id) ?? throw new StepFailedException($"no settlement '{id}'");
    }

    private static ItemRoster StashArg(StepContext ctx)
    {
        var settlement = SettlementArg(ctx);
        return settlement.Stash ?? throw new StepFailedException($"{settlement.StringId} has no stash");
    }

    /// <summary>The stash as the town menu reaches it (Settlement.CurrentSettlement.Stash), so the party must be in the town.</summary>
    private static ItemRoster MenuStashArg(StepContext ctx)
    {
        var settlement = SettlementArg(ctx);
        if (Settlement.CurrentSettlement != settlement)
            throw new StepFailedException($"the party is in {Settlement.CurrentSettlement?.StringId ?? "no settlement"}, not {settlement.StringId}: a player opens the stash from the town menu, so run settlement.enter first");
        return Settlement.CurrentSettlement.Stash;
    }

    private static string Describe(ItemRoster roster)
    {
        var sb = new StringBuilder();
        foreach (var element in roster.OrderBy(e => e.EquipmentElement.Item?.StringId))
            sb.AppendLine($"{element.EquipmentElement.Item?.StringId}\t{element.Amount}");
        return sb.ToString();
    }

    /// <summary>The <c>heroName</c> / <c>hero</c> argument's hero, for steps in other files (<see cref="ParitySteps"/>).</summary>
    internal static Hero FindHero(StepContext ctx) => HeroArg(ctx);

    // ---- heroes at work, and two players married (offline aging's suites) ----------------------------------------

    /// <summary>
    /// Server: makes the hero and <c>spouse</c> (a hero's name) each other's spouse and changes nothing else. The game's
    /// MarriageAction would also move one of them into the other's clan, which leaves a player's own clan with no leader.
    /// </summary>
    private static IEnumerable<StepWait?> LinkSpouse(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var spouse = HeroNames.Single(ctx.Arg("spouse"));
        ctx.Assert(hero != spouse, $"{hero.StringId} cannot marry themself");
        hero.Spouse = spouse;
        if (spouse.Spouse != hero) spouse.Spouse = hero;
        ctx.Assert(hero.Spouse == spouse && spouse.Spouse == hero, $"{hero.StringId} and {spouse.StringId} are not each other's spouse");
        ctx.Report("value", spouse.StringId);
        yield break;
    }

    /// <summary>Server: the hero leaves the party they are in and leads a new party of their clan, as the clan screen's Create New Party does.</summary>
    private static IEnumerable<StepWait?> LeadParty(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        ctx.Assert(hero.Clan != null, $"{hero.StringId} has no clan");
        var party = Helpers.MobilePartyHelper.CreateNewClanMobileParty(hero, hero.Clan);
        ctx.Assert(party != null && hero.PartyBelongedTo == party && party.LeaderHero == hero, $"{hero.StringId} does not lead a new party");
        ctx.Log($"{hero.StringId} leads {party!.StringId}");
        ctx.Report("party", party.StringId);
        ctx.Report("value", party.StringId);
        yield break;
    }

    /// <summary>Server: makes the hero governor of <c>town</c> (a settlement's id), a fief of their clan.</summary>
    private static IEnumerable<StepWait?> Govern(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var settlement = SettlementArg(ctx);
        ctx.Assert(settlement.Town != null && settlement.OwnerClan == hero.Clan, $"{settlement.StringId} is not a town or castle of {hero.StringId}'s clan");
        // The game appoints a hero at once only when they are in the town; any other sets out for it and arrives days later.
        if (hero.CurrentSettlement != settlement) TeleportHeroAction.ApplyImmediateTeleportToSettlement(hero, settlement);
        ChangeGovernorAction.Apply(settlement.Town, hero);
        ctx.Assert(hero.GovernorOf == settlement.Town, $"{hero.StringId} does not govern {settlement.StringId}");
        ctx.Report("value", settlement.StringId);
        yield break;
    }

    // ---- world events for a hero's clan (the away summary's suites) ---------------------------------------------

    /// <summary>
    /// Server: gives the hero's clan a town that no player's clan holds, with the game's own ChangeOwnerOfSettlementAction.
    /// Reports the town's id (<c>settlement</c>) and name.
    /// </summary>
    private static IEnumerable<StepWait?> GiveTown(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        ctx.Assert(hero.Clan != null, $"{hero.StringId} has no clan");
        var town = Settlement.All.Where(t => t.IsTown && t.OwnerClan != null && t.OwnerClan != hero.Clan
                && !t.OwnerClan.Heroes.Any(h => h.IsHumanPlayerCharacter) && t.SiegeEvent == null)
            .OrderBy(t => t.StringId, StringComparer.Ordinal).FirstOrDefault() ?? throw new StepFailedException("no town to give");
        var from = town.OwnerClan;
        ChangeOwnerOfSettlementAction.ApplyByDefault(hero, town);
        ctx.Assert(town.OwnerClan == hero.Clan, $"{town.StringId} did not go to {hero.Clan!.StringId}");
        ctx.Log($"{town.StringId} '{town.Name}' went from {from?.StringId} to {hero.Clan!.StringId}");
        ctx.Report("settlement", town.StringId);
        ctx.Report("value", town.Name?.ToString() ?? town.StringId);
        yield break;
    }

    /// <summary>
    /// Server: the hero's clan joins a kingdom (<c>kingdom</c>: its id; default the first one by id), with the game's own
    /// ChangeKingdomAction. Reports the kingdom's id (<c>kingdom</c>) and name.
    /// </summary>
    private static IEnumerable<StepWait?> JoinKingdom(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var clan = hero.Clan ?? throw new StepFailedException($"{hero.StringId} has no clan");
        var kingdom = (ctx.HasArg("kingdom")
            ? Kingdom.All.FirstOrDefault(k => k.StringId == ctx.Arg("kingdom"))
            : Kingdom.All.Where(k => !k.IsEliminated && k != clan.Kingdom).OrderBy(k => k.StringId, StringComparer.Ordinal).FirstOrDefault())
            ?? throw new StepFailedException("no kingdom to join");
        if (clan.Kingdom != kingdom) ChangeKingdomAction.ApplyByJoinToKingdom(clan, kingdom);
        ctx.Assert(clan.Kingdom == kingdom, $"{clan.StringId} did not join {kingdom.StringId}");
        ctx.Log($"{clan.StringId} joined {kingdom.StringId}");
        ctx.Report("kingdom", kingdom.StringId);
        ctx.Report("value", kingdom.Name?.ToString() ?? kingdom.StringId);
        yield break;
    }

    /// <summary>The hero's side: their kingdom, else their clan.</summary>
    private static IFaction SideOf(Hero hero) =>
        (IFaction?)hero.Clan?.Kingdom ?? hero.Clan ?? throw new StepFailedException($"{hero.StringId} has no clan");

    /// <summary>
    /// Server: a kingdom at peace with the hero's side declares war on it (<c>enemy</c>: a kingdom id; default the first
    /// one by id), with the game's own DeclareWarAction. Reports the enemy's id (<c>enemy</c>) and name.
    /// </summary>
    private static IEnumerable<StepWait?> DeclareWar(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var side = SideOf(hero);
        var enemy = (ctx.HasArg("enemy")
            ? Kingdom.All.FirstOrDefault(k => k.StringId == ctx.Arg("enemy"))
            : Kingdom.All.Where(k => !k.IsEliminated && k != side && !k.IsAtWarWith(side)).OrderBy(k => k.StringId, StringComparer.Ordinal).FirstOrDefault())
            ?? throw new StepFailedException("no kingdom at peace with " + side.StringId);
        if (!enemy.IsAtWarWith(side)) DeclareWarAction.ApplyByDefault(enemy, side);
        ctx.Assert(enemy.IsAtWarWith(side), $"{enemy.StringId} is not at war with {side.StringId}");
        ctx.Log($"{enemy.StringId} declared war on {side.StringId}");
        ctx.Report("enemy", enemy.StringId);
        ctx.Report("value", enemy.Name?.ToString() ?? enemy.StringId);
        yield break;
    }

    /// <summary>Server: the hero's side makes peace with <c>enemy</c> (a kingdom id), with the game's own MakePeaceAction.</summary>
    private static IEnumerable<StepWait?> MakePeace(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var side = SideOf(hero);
        var id = ctx.Arg("enemy");
        var enemy = Kingdom.All.FirstOrDefault(k => k.StringId == id) ?? throw new StepFailedException($"no kingdom '{id}'");
        if (enemy.IsAtWarWith(side)) MakePeaceAction.Apply(side, enemy);
        ctx.Assert(!enemy.IsAtWarWith(side), $"{enemy.StringId} is still at war with {side.StringId}");
        ctx.Log($"{side.StringId} made peace with {enemy.StringId}");
        ctx.Report("value", enemy.Name?.ToString() ?? enemy.StringId);
        yield break;
    }

    /// <summary>
    /// A player's game: after <c>delaySeconds</c> (default 3, for a pop-up to finish opening), saves a screenshot of the
    /// game as <c>evidence/shots/&lt;name&gt;.bmp</c> in the run folder. Reports its path.
    /// </summary>
    private static IEnumerable<StepWait?> Screenshot(StepContext ctx)
    {
        var name = ctx.Arg("name");
        ctx.Assert(name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0, $"'{name}' is not a file name");
        var wait = DateTime.UtcNow.AddSeconds(ctx.ArgInt("delaySeconds", 3));
        yield return ctx.Until(() => DateTime.UtcNow >= wait, "the delay before the screenshot", TimeSpan.FromSeconds(120));
        var folder = Path.Combine(string.IsNullOrEmpty(ctx.RunFolder) ? Path.GetTempPath() : ctx.RunFolder, "evidence", "shots");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name + ".bmp");
        if (File.Exists(path)) File.Delete(path);
        TaleWorlds.Engine.Utilities.TakeScreenshot(path);
        yield return ctx.Until(() => File.Exists(path) && new FileInfo(path).Length > 0, "the screenshot file", TimeSpan.FromSeconds(20));
        ctx.Log("screenshot: " + path);
        ctx.Report("value", path);
    }
}
