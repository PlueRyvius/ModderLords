using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using ModderLords.Testing;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace ModderLords.Tests.Fourberie;

/// <summary>
/// Steps for Fourberie in Coop with ModderLords' layer for it. A step on a player's game does what Fourberie's own menus
/// and screens do there (change its statics, run a menu option); a step on the server reads the player's book, Coop's
/// ratings and the world, so a suite sees whether the change arrived, once.
/// </summary>
public static class Steps
{
    private static readonly TimeSpan Sync = TimeSpan.FromSeconds(30);
    /// <summary>Long enough for two rounds of book reports (every 2 s each way), so a change applied twice shows.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(6);

    public static void Register()
    {
        InGameTests.Register("Fourberie.health", StepSide.Any, Health);
        InGameTests.Register("fourb.components", StepSide.Any, Components);
        InGameTests.Register("fourb.noTrouble", StepSide.Any, NoTrouble);
        InGameTests.Register("fourb.counter", StepSide.Any, Counter);
        InGameTests.Register("fourb.book", StepSide.Any, Book);
        InGameTests.Register("fourb.setBook", StepSide.Client, SetBook);
        InGameTests.Register("fourb.ledger", StepSide.Any, Ledger);
        InGameTests.Register("fourb.ledgerAdd", StepSide.Client, LedgerAdd);
        InGameTests.Register("fourb.passDays", StepSide.Server, PassDays);
        InGameTests.Register("fourb.number", StepSide.Any, Number);
        InGameTests.Register("fourb.pickTown", StepSide.Server, PickTown);
        InGameTests.Register("fourb.menuOption", StepSide.Client, MenuOption);
        InGameTests.Register("fourb.serverCrime", StepSide.Server, ServerCrime);
        InGameTests.Register("fourb.dailyCrime", StepSide.Server, DailyCrime);
        InGameTests.Register("fourb.pvp", StepSide.Server, Pvp);
        InGameTests.Register("fourb.pickBandit", StepSide.Server, PickBandit);
        InGameTests.Register("fourb.follow", StepSide.Client, Follow);
        InGameTests.Register("fourb.partySpeed", StepSide.Server, PartySpeed);
        InGameTests.Register("fourb.gameSpeed", StepSide.Server, GameSpeed);
        InGameTests.Register("fourb.hordeHour", StepSide.Server, HordeHour);
        InGameTests.Register("fourb.selfTest", StepSide.Server, SelfTest);
    }

    // ---- the layer itself --------------------------------------------------------------------------------------------

    /// <summary>Fourberie's version on this side; mods.health compares the sides.</summary>
    private static IEnumerable<StepWait?> Health(StepContext ctx)
    {
        ctx.Report("value", Layer.Mod.GetName().Version + " " + Layer.Mod.ManifestModule.ModuleVersionId);
        yield break;
    }

    /// <summary>
    /// The layer's start-up lines on this side: every component in <c>on</c> (ids separated by |) is on, none failed, and
    /// every text in <c>expect</c> (separated by |) is in some line.
    /// </summary>
    private static IEnumerable<StepWait?> Components(StepContext ctx)
    {
        var lines = Layer.CompatLog().Where(l => l.Contains(Layer.Tag)).ToList();
        ctx.Dump("fourberie-layer-" + ctx.Side.Replace(':', '-'), string.Join(Environment.NewLine, lines));
        foreach (var id in ctx.Arg("on").Split('|'))
        {
            var line = lines.FirstOrDefault(l => Regex.IsMatch(l, Regex.Escape(Layer.Tag + id) + " (on|off|failed)"));
            ctx.Assert(line != null, $"the layer never said anything about its component '{id}'");
            ctx.Log(line!);
            ctx.Assert(line!.Contains(Layer.Tag + id + " on:"), "not on: " + line);
        }
        foreach (var text in ctx.Arg("expect", "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
            ctx.Assert(lines.Any(l => l.Contains(text)), $"no line of the layer says '{text}'");
        var bad = lines.Where(l => l.Contains("WARNING") && Regex.IsMatch(l, "not found|failed|not guarded|moved|not carried")).ToList();
        ctx.Assert(bad.Count == 0, "the layer reports: " + string.Join(" / ", bad));
        ctx.Report("value", lines.Count);
        yield break;
    }

    /// <summary>
    /// No warning from the layer in this side's log, and no exception with Fourberie's or the layer's code in its stack in
    /// the game's log, since this process started. <c>allow</c>: texts separated by | whose lines are expected.
    /// </summary>
    private static IEnumerable<StepWait?> NoTrouble(StepContext ctx)
    {
        var allow = ctx.Arg("allow", "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
        var compat = Layer.CompatLog();
        ctx.Assert(compat.Count > 0, "this side's ModderLords.Compat log could not be read");
        var found = compat.Where(l => l.Contains("WARNING") && l.IndexOf("fourb", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        found.AddRange(Layer.GameLog().Where(l => Regex.IsMatch(l, @"\bat (\(wrapper [^)]*\) )?(ModderLords\.CompatSync\.Coop\.)?Fourberie\.")));
        found.RemoveAll(l => allow.Any(l.Contains));
        ctx.Log(Layer.Summary());
        foreach (var line in found.Take(40)) ctx.Log(line);
        ctx.Assert(found.Count == 0, $"{found.Count} line(s) of trouble, first: {found.FirstOrDefault()}");
        ctx.Report("value", 0);
        yield break;
    }

    /// <summary>
    /// The number after <c>text</c> in the layer's status line on this side (0 when the text is not there yet). Waits
    /// until it is more than <c>moreThan</c>, or checks it still is <c>expected</c>.
    /// </summary>
    private static IEnumerable<StepWait?> Counter(StepContext ctx)
    {
        var pattern = new Regex(Regex.Escape(ctx.Arg("text")) + @"\s*(\d+)");
        // after: look only behind this text, for a word that is in the line more than once.
        long Read() => pattern.Match(Layer.Summary() is var line && ctx.HasArg("after") ? line.Substring(Math.Max(0, line.IndexOf(ctx.Arg("after"), StringComparison.Ordinal))) : line) is { Success: true } m ? long.Parse(m.Groups[1].Value) : 0;
        ctx.Log(Layer.Summary());
        if (ctx.HasArg("moreThan"))
        {
            long floor = ctx.ArgInt("moreThan");
            yield return ctx.Until(() => Read() > floor, $"'{ctx.Arg("text")}' to pass {floor}", Sync);
        }
        if (ctx.HasArg("expected"))
            yield return ctx.Settled(() => Read(), $"'{ctx.Arg("text")}'", ctx.Arg("expected"), Quiet, Sync);
        ctx.Report("value", Read());
    }

    /// <summary>
    /// Server: runs the layer's own self-test (FbSelfTest) in <c>mode</c> run or check, as its environment variable does,
    /// and fails with its failed lines.
    /// </summary>
    private static IEnumerable<StepWait?> SelfTest(StepContext ctx)
    {
        var mode = ctx.Arg("mode");
        Environment.SetEnvironmentVariable("MODDERLORDS_FOURBERIE_SELFTEST_SAVE", "mltest-fourberie-selftest");
        Environment.SetEnvironmentVariable("MODDERLORDS_FOURBERIE_SELFTEST", mode);
        List<string> Lines() => Layer.CompatLog().Where(l => l.Contains("self-test: ")).ToList();
        yield return ctx.Until(() => Lines().Any(l => l.Contains("self-test: DONE " + mode)), "the self-test to finish", TimeSpan.FromSeconds(150));
        Environment.SetEnvironmentVariable("MODDERLORDS_FOURBERIE_SELFTEST", null);
        var lines = Lines();
        ctx.Dump("self-test-" + mode, string.Join(Environment.NewLine, lines));
        var failed = lines.Where(l => l.Contains("self-test: FAIL")).ToList();
        foreach (var line in failed) ctx.Log(line);
        var done = lines.Last(l => l.Contains("self-test: DONE"));
        ctx.Log(done);
        ctx.Assert(failed.Count == 0, $"{failed.Count} self-test check(s) failed: " + string.Join(" / ", failed.Select(l => l.Substring(l.IndexOf("FAIL", StringComparison.Ordinal)))));
        ctx.Assert(!done.Contains(": 0 passed"), "the self-test checked nothing: " + done);
        ctx.Report("value", done.Substring(done.IndexOf("DONE", StringComparison.Ordinal)));
    }

    // ---- a player's book ---------------------------------------------------------------------------------------------

    /// <summary>
    /// A field of the player's book on this side (<c>field</c>; server: <c>heroName</c>'s stored book): the value under
    /// <c>key</c> in a dictionary, how often <c>key</c> is in a list, or the count. "none" when absent. With
    /// <c>expected</c> (plus <c>plus</c>, a number), waits until it is that and stays that.
    /// </summary>
    private static IEnumerable<StepWait?> Book(StepContext ctx)
    {
        var field = ctx.Arg("field");
        var key = ctx.HasArg("key") ? ctx.Arg("key") : null;
        string Read() => Layer.Describe(Layer.Book(ctx, field), key);
        if (ctx.HasArg("expected"))
        {
            var expected = ctx.Arg("expected");
            if (ctx.HasArg("plus")) expected = ((expected == "none" ? 0 : int.Parse(expected)) + ctx.ArgInt("plus")).ToString();
            yield return ctx.Settled(Read, $"{field}{(key == null ? "" : "[" + key + "]")} in the book on {ctx.Side}", expected, Quiet, Sync);
        }
        ctx.Report("value", Read());
    }

    /// <summary>
    /// A player's game: changes this player's book the way Fourberie's screens do, in its statics: puts <c>value</c> under
    /// <c>key</c> in the dictionary <c>field</c> (without a value: removes it), or with <c>list: add|remove</c> adds or
    /// removes <c>key</c> in the list. Put back when the suite ends. Reports what was there <c>before</c>.
    /// </summary>
    private static IEnumerable<StepWait?> SetBook(StepContext ctx)
    {
        var field = ctx.Arg("field");
        var key = ctx.Arg("key");
        var target = Layer.Live(field);
        ctx.Report("before", Layer.Describe(target, key));
        if (target is IDictionary rows)
        {
            var k = Layer.KeyFor(rows, key);
            var had = rows.Contains(k);
            var was = had ? rows[k] : null;
            ctx.OnSuiteEnd($"{field}[{key}]", () =>
            {
                if (Layer.Live(field) is not IDictionary now) return;
                if (had) now[k] = was; else now.Remove(k);
            });
            if (ctx.HasArg("value")) rows[k] = Convert.ChangeType(ctx.Arg("value"), rows.GetType().GetGenericArguments()[1], CultureInfo.InvariantCulture);
            else rows.Remove(k);
        }
        else if (target is IList list)
        {
            var had = list.Contains(key);
            ctx.OnSuiteEnd($"{field} {key}", () =>
            {
                if (Layer.Live(field) is not IList now) return;
                if (had && !now.Contains(key)) now.Add(key);
                if (!had) while (now.Contains(key)) now.Remove(key);
            });
            if (ctx.Arg("list", "add") == "add") { if (!had) list.Add(key); }
            else list.Remove(key);
        }
        else throw new StepFailedException($"{field} is {(target == null ? "null" : target.GetType().Name)}, neither a dictionary nor a list");
        ctx.Report("value", Layer.Describe(Layer.Live(field), key));
        yield break;
    }

    // ---- ledger parties ----------------------------------------------------------------------------------------------

    private static MobileParty? LedgerOf(StepContext ctx, string role)
    {
        var hero = ctx.IsServer ? HeroNames.Single(ctx.Arg("heroName")) : Hero.MainHero;
        return Layer.Call("FbLedgers", "Of", hero.StringId, role) as MobileParty;
    }

    /// <summary>
    /// A player's ledger party for <c>role</c> on this side: exists, has no AI, and on the server belongs to the player's
    /// clan. Reports its id as <c>value</c> (the same on both sides) and its men as <c>men</c>; with <c>men</c>, waits
    /// until it holds that many and stays there.
    /// </summary>
    private static IEnumerable<StepWait?> Ledger(StepContext ctx)
    {
        var role = ctx.Arg("role");
        yield return ctx.Until(() => LedgerOf(ctx, role) != null, $"the player's ledger party '{role}' on {ctx.Side}", Sync);
        var party = LedgerOf(ctx, role)!;
        if (ctx.IsServer)
        {
            var clan = HeroNames.Single(ctx.Arg("heroName")).Clan;
            ctx.Assert(party.ActualClan == clan, $"{party.StringId} belongs to {party.ActualClan?.StringId ?? "no clan"}, not the player's {clan?.StringId}");
            ctx.Assert(party.Ai.IsDisabled, $"{party.StringId} has an AI");
        }
        else ctx.Assert(!party.IsVisible, $"{party.StringId} shows on the player's map");
        if (ctx.HasArg("men"))
            yield return ctx.Settled(() => party.MemberRoster.TotalManCount, $"the men in {role} on {ctx.Side}", ctx.ArgInt("men") + ctx.ArgInt("plus", 0), Quiet, Sync);
        ctx.Report("men", party.MemberRoster.TotalManCount);
        ctx.Report("value", party.StringId);
    }

    /// <summary>A player's game: puts <c>count</c> men in the ledger party for <c>role</c>, as Fourberie's party screen does. Put back when the suite ends.</summary>
    private static IEnumerable<StepWait?> LedgerAdd(StepContext ctx)
    {
        var role = ctx.Arg("role");
        var party = LedgerOf(ctx, role) ?? throw new StepFailedException($"no ledger party '{role}' here");
        var troop = Hero.MainHero.Culture.BasicTroop;
        var count = ctx.ArgInt("count");
        var before = party.MemberRoster.GetTroopCount(troop);
        ctx.OnSuiteEnd("ledger " + role, () =>
        {
            var extra = party.MemberRoster.GetTroopCount(troop) - before;
            if (party.IsActive && extra > 0) party.MemberRoster.AddToCounts(troop, -extra);
        });
        ctx.Report("before", party.MemberRoster.TotalManCount);
        party.MemberRoster.AddToCounts(troop, count);
        ctx.Report("value", party.MemberRoster.TotalManCount);
        yield break;
    }

    // ---- time --------------------------------------------------------------------------------------------------------

    private static void SetTime(StepContext ctx, bool play) =>
        ctx.Log(CommandLineFunctionality.CallFunction("coop.debug.set_time_mode", new List<string> { play ? "Play_2x" : "Pause" }, out _));

    /// <summary>
    /// Server: lets time run until the campaign's daily tick has fired <c>days</c> times, and two hours more so every
    /// handler of it ran, then pauses. Nobody attacks <c>heroName</c>'s party meanwhile. Reports the daily ticks as
    /// <c>value</c> and <c>minus</c> (negative), and the hourly ones as <c>hours</c>. The game keeps a party's base speed
    /// until its men or cargo change; <c>respeed</c> names a party to mark as changed every hour, so the game asks for its
    /// speed again while parties move.
    /// </summary>
    private static IEnumerable<StepWait?> PassDays(StepContext ctx)
    {
        var want = ctx.ArgInt("days", 1);
        int days = 0, hours = 0;
        CampaignTime last = CampaignTime.Now;
        var owner = new object();
        HeroNames.Single(ctx.Arg("heroName")).PartyBelongedTo?.IgnoreByOtherPartiesTill(CampaignTime.DaysFromNow(want + 2));
        CampaignEvents.DailyTickEvent.AddNonSerializedListener(owner, () => { days++; last = CampaignTime.Now; });
        var respeed = ctx.HasArg("respeed") ? PartyOf(ctx.Arg("respeed")) : null;
        CampaignEvents.HourlyTickEvent.AddNonSerializedListener(owner, () => { hours++; if (respeed is { IsActive: true }) respeed.UpdateVersionNo(); });
        SetTime(ctx, true);
        try
        {
            yield return ctx.Until(() => days >= want && last.ElapsedHoursUntilNow >= 2f, $"{want} daily tick(s)", TimeSpan.FromSeconds(ctx.ArgInt("realSeconds", 400)));
        }
        finally
        {
            SetTime(ctx, false);
            CampaignEvents.DailyTickEvent.ClearListeners(owner);
            CampaignEvents.HourlyTickEvent.ClearListeners(owner);
        }
        ctx.Report("value", days);
        ctx.Report("minus", -days);
        ctx.Report("hours", hours);
    }

    // ---- numbers in the world ------------------------------------------------------------------------------------------

    private static IFaction FactionOf(string id) =>
        (IFaction?)Kingdom.All.FirstOrDefault(k => k.StringId == id) ?? Clan.All.FirstOrDefault(c => c.StringId == id) ?? throw new StepFailedException("no faction " + id);

    /// <summary>Coop's own rating for that player: on the server it answers for whoever stands in as the player, on a player's game for them.</summary>
    private static float Crime(StepContext ctx, IFaction faction)
    {
        if (!ctx.IsServer) return faction.MainHeroCrimeRating;
        using (Layer.StandIn(HeroNames.Single(ctx.Arg("heroName")))) return faction.MainHeroCrimeRating;
    }

    private static float Value(StepContext ctx) => ctx.Arg("what") switch
    {
        "gold" => HeroNames.Single(ctx.Arg("heroName")).Gold,
        "crime" => Crime(ctx, FactionOf(ctx.Arg("faction"))),
        "loyalty" => Settlement.Find(ctx.Arg("town")).Town.Loyalty,
        "security" => Settlement.Find(ctx.Arg("town")).Town.Security,
        "influence" => Settlement.Find(ctx.Arg("town")).OwnerClan.Influence,
        var other => throw new StepFailedException("unknown number " + other),
    };

    private static float Float(StepContext ctx, string arg) => float.Parse(ctx.Arg(arg), CultureInfo.InvariantCulture);

    /// <summary>
    /// A number on this side: <c>what</c> gold or crime of <c>heroName</c> (crime with <c>faction</c>), or loyalty,
    /// security or the owner's influence of <c>town</c>. With <c>from</c>, waits until it is <c>from</c> plus
    /// <c>change</c> (default 0, within <c>within</c>, default 0.02) and stays there for six seconds, so a change that
    /// lands twice fails.
    /// </summary>
    private static IEnumerable<StepWait?> Number(StepContext ctx)
    {
        if (ctx.HasArg("from"))
        {
            var target = Float(ctx, "from") + (ctx.HasArg("change") ? Float(ctx, "change") : 0f);
            var within = ctx.HasArg("within") ? Float(ctx, "within") : 0.02f;
            var since = DateTime.MaxValue;
            var until = DateTime.UtcNow + Sync;
            while (true)
            {
                var now = Value(ctx);
                if (Math.Abs(now - target) > within) since = DateTime.MaxValue;
                else if (since == DateTime.MaxValue) since = DateTime.UtcNow;
                else if (DateTime.UtcNow - since > Quiet) break;
                if (DateTime.UtcNow > until)
                    throw new StepFailedException($"{ctx.Arg("what")} on {ctx.Side} is {now}, expected {target} ({ctx.Arg("from")} changed by {ctx.Arg("change", "0")})");
                yield return null;
            }
        }
        ctx.Report("value", Value(ctx));
    }

    /// <summary>
    /// Server: a town for a test, by id order: a kingdom's, not under siege, held by no player's clan, loyalty 45 or more, and
    /// the player's crime there under 15, skipping <c>not</c> (ids separated by spaces). With <c>town</c>, that one. Fills
    /// its purse so a payout is never cut short. Reports its id (<c>value</c>) and <c>faction</c>, and what Fourberie's menus
    /// take or pay there: <c>robFine</c> and its negative, <c>scandalGold</c>.
    /// </summary>
    private static IEnumerable<StepWait?> PickTown(StepContext ctx)
    {
        var not = ctx.Arg("not", "").Split(' ');
        var town = ctx.HasArg("town") ? Settlement.Find(ctx.Arg("town"))
            : Settlement.All.Where(s => s.IsTown && s.SiegeEvent == null && s.MapFaction is Kingdom && s.Town.Loyalty >= 45f && !not.Contains(s.StringId)
                    && s.OwnerClan != null && !s.OwnerClan.IsRebelClan && !s.OwnerClan.Heroes.Any(h => h.IsHumanPlayerCharacter) && Crime(ctx, s.MapFaction) < 15f)
                .OrderBy(s => s.StringId, StringComparer.Ordinal).FirstOrDefault();
        ctx.Assert(town != null, "no town fits");
        if (town!.Town.Loyalty < 45f) town.Town.Loyalty = 60f;
        if (town.Town.Gold < 20000) town.Town.ChangeGold(20000 - town.Town.Gold);
        var prosperity = (int)town.Town.Prosperity;
        ctx.Log($"{town.StringId} {town.Name}: prosperity {prosperity}, loyalty {town.Town.Loyalty}, owner {town.OwnerClan.StringId}");
        ctx.Report("faction", town.MapFaction.StringId);
        ctx.Report("robFine", -(prosperity / 10));
        ctx.Report("scandalGold", prosperity / 2);
        ctx.Report("value", town.StringId);
        yield return ctx.Delay(TimeSpan.FromSeconds(1));
    }

    // ---- Fourberie's menus -------------------------------------------------------------------------------------------

    /// <summary>
    /// A player's game, inside a settlement: opens Fourberie's game menu <c>menu</c> and picks its option <c>option</c>, as
    /// a click does (the option's own consequence).
    /// </summary>
    private static IEnumerable<StepWait?> MenuOption(StepContext ctx)
    {
        var menu = ctx.Arg("menu");
        var option = ctx.Arg("option");
        ctx.Assert(Settlement.CurrentSettlement != null, "the party is not in a settlement");
        yield return ctx.Until(() => Campaign.Current.CurrentMenuContext?.GameMenu != null, "a settlement menu", Sync);
        GameMenu.SwitchToMenu(menu);
        yield return ctx.Until(() => Campaign.Current.CurrentMenuContext?.GameMenu?.StringId == menu, $"the menu {menu}", Sync);
        var context = Campaign.Current.CurrentMenuContext!;
        var options = context.GameMenu.MenuOptions.ToList();
        var index = options.FindIndex(o => o.IdString == option);
        ctx.Assert(index >= 0, $"{menu} has no option {option} ({string.Join(", ", options.Select(o => o.IdString))})");
        Campaign.Current.GameMenuManager.RunConsequencesOfMenuOption(context, index);
        ctx.Report("value", option);
    }

    // ---- crime --------------------------------------------------------------------------------------------------------

    private static float Effective(Hero hero, IFaction faction, float change)
    {
        var model = Campaign.Current.Models.CrimeModel;
        // It answers the new rating, and is not in the game version this is built against.
        var ask = typeof(CrimeModel).GetMethod("GetEffectiveCrimeChange");
        if (ask == null) return change;
        using (Layer.StandIn(hero)) return ((ExplainedNumber)ask.Invoke(model, new object[] { faction, change })).ResultNumber - faction.MainHeroCrimeRating;
    }

    /// <summary>
    /// Server: what Fourberie's server-run code does when it raises a crime for a player: inside that player's run
    /// (FbBooks.Enter), ChangeCrimeRatingAction with <c>faction</c> by <c>amount</c>. With <c>only: expect</c> it changes
    /// nothing. Reports the change the game's crime model makes of that amount as <c>value</c>.
    /// </summary>
    private static IEnumerable<StepWait?> ServerCrime(StepContext ctx)
    {
        var hero = HeroNames.Single(ctx.Arg("heroName"));
        var faction = FactionOf(ctx.Arg("faction"));
        var amount = Float(ctx, "amount");
        ctx.Report("value", Effective(hero, faction, amount));
        if (ctx.Arg("only", "") != "expect")
            using (Layer.EnterBook(hero)) ChangeCrimeRatingAction.Apply(faction, amount, false);
        yield break;
    }

    /// <summary>
    /// Server: what the next daily tick will do to the player's rating with <c>faction</c>, asked as Coop asks it (the
    /// player standing in). <c>line</c> must be in its explanation exactly <c>times</c> times (default 1).
    /// </summary>
    private static IEnumerable<StepWait?> DailyCrime(StepContext ctx)
    {
        var hero = HeroNames.Single(ctx.Arg("heroName"));
        var faction = FactionOf(ctx.Arg("faction"));
        float change;
        List<string> lines;
        using (Layer.StandIn(hero))
        {
            change = Campaign.Current.Models.CrimeModel.GetDailyCrimeRatingChange(faction, false).ResultNumber;
            lines = Campaign.Current.Models.CrimeModel.GetDailyCrimeRatingChange(faction, true).GetLines().Select(l => l.name + " " + l.number).ToList();
        }
        ctx.Log(string.Join(" | ", lines));
        if (ctx.HasArg("line"))
            ctx.Assert(lines.Count(l => l.Contains(ctx.Arg("line"))) == ctx.ArgInt("times", 1), $"'{ctx.Arg("line")}' expected {ctx.ArgInt("times", 1)} time(s) in: {string.Join(" | ", lines)}");
        ctx.Report("raw", change);
        ctx.Report("value", change == 0f ? 0f : Effective(hero, faction, change));
        yield break;
    }

    // ---- player against player -----------------------------------------------------------------------------------------

    /// <summary>
    /// Server: the host's FourberieCoopSettings.PlayersMayActAgainstEachOther. With <c>expected</c> it must be that; with
    /// <c>set</c> it is changed, and put back when the suite ends.
    /// </summary>
    private static IEnumerable<StepWait?> Pvp(StepContext ctx)
    {
        var setting = Layer.Of("FourberieCoopSettings").GetProperty("PlayersMayActAgainstEachOther", Layer.Any)
            ?? throw new StepFailedException("FourberieCoopSettings has no PlayersMayActAgainstEachOther");
        var now = (bool)setting.GetValue(null);
        if (ctx.HasArg("expected")) ctx.Assert(now == bool.Parse(ctx.Arg("expected")), $"PlayersMayActAgainstEachOther is {now} on the server");
        if (ctx.HasArg("set"))
        {
            ctx.OnSuiteEnd("players against players", () => setting.SetValue(null, now));
            setting.SetValue(null, bool.Parse(ctx.Arg("set")));
        }
        ctx.Report("value", (bool)setting.GetValue(null));
        yield break;
    }

    // ---- bandit followers ----------------------------------------------------------------------------------------------

    private static MobileParty PartyOf(string id) => MobileParty.All.FirstOrDefault(p => p.StringId == id) ?? throw new StepFailedException("no party " + id);

    /// <summary>Server: the bandit party on the map, on land and in no fight, nearest to <c>heroName</c>'s. Nobody attacks it for five days. Reports its id.</summary>
    private static IEnumerable<StepWait?> PickBandit(StepContext ctx)
    {
        var mine = HeroNames.Single(ctx.Arg("heroName")).PartyBelongedTo ?? throw new StepFailedException("the hero has no party");
        var party = MobileParty.AllBanditParties.Where(p => p.IsActive && p.CurrentSettlement == null && p.MapEvent == null && !p.IsCurrentlyAtSea && p.MemberRoster.TotalManCount > 0)
            .OrderBy(p => p.Position.Distance(mine.Position)).FirstOrDefault() ?? throw new StepFailedException("no bandit party on the map");
        party.IgnoreByOtherPartiesTill(CampaignTime.DaysFromNow(5));
        ctx.Log($"{party.StringId} {party.Name}: {party.MemberRoster.TotalManCount} men, daily wage {party.TotalWage}");
        ctx.Report("value", party.StringId);
        yield break;
    }

    /// <summary>A player's game: bandit party <c>party</c> starts following this player, as Fourberie's menu does (its _banditsFollowers list). Undone when the suite ends.</summary>
    private static IEnumerable<StepWait?> Follow(StepContext ctx)
    {
        var id = ctx.Arg("party");
        yield return ctx.Until(() => MobileParty.All.Any(p => p.StringId == id), $"{id} on this game", Sync);
        var party = PartyOf(id);
        ctx.OnSuiteEnd("follower " + id, () => (Layer.Live("_banditsFollowers") as IList)?.Remove(party));
        var list = Layer.Live("_banditsFollowers") as IList ?? throw new StepFailedException("_banditsFollowers is not a list");
        if (!list.Contains(party)) list.Add(party);
        ctx.Report("value", list.Count);
    }

    /// <summary>
    /// Server: <c>party</c>'s base speed from the game's speed model. <c>line</c> must come into (or, with <c>gone</c>, be
    /// out of) its explanation within seconds (the layer's follower list is refreshed once a second), worth <c>bonus</c>,
    /// and be part of the total. The rest of the speed moves with the party's men and cargo, so it is not compared.
    /// </summary>
    private static IEnumerable<StepWait?> PartySpeed(StepContext ctx)
    {
        var party = PartyOf(ctx.Arg("party"));
        ExplainedNumber Ask() => Campaign.Current.Models.PartySpeedCalculatingModel.CalculateBaseSpeed(party, true, 0, 0);
        int Lines() => Ask().GetLines().Count(l => l.name.Contains(ctx.Arg("line")));
        if (ctx.Arg("gone", "false") == "true") ctx.Assert(Lines() == 0, $"'{ctx.Arg("line")}' is already in {party.StringId}'s speed");
        else
        {
            yield return ctx.Until(() => Lines() > 0, $"'{ctx.Arg("line")}' in {party.StringId}'s speed", Sync);
            var (name, number) = Ask().GetLines().Where(l => l.name.Contains(ctx.Arg("line"))).Select(l => (l.name, l.number)).Single();
            ctx.Assert(Math.Abs(number - Float(ctx, "bonus")) < 0.001f, $"{name} is worth {number}");
            var answer = Ask();
            ctx.Assert(Math.Abs(answer.GetLines().Sum(l => l.number) - answer.ResultNumber) < 0.05f, $"the total {answer.ResultNumber} is not the sum of its lines");
        }
        ctx.Log(string.Join(" | ", Ask().GetLines().Select(l => l.name + " " + l.number)));
        ctx.Report("value", Ask().ResultNumber);
    }

    /// <summary>
    /// Server: the base speed the game itself last worked out for <c>party</c> while it moved is what the speed model
    /// answers now, <c>line</c> included: the bonus is in the speed the party really moves at.
    /// </summary>
    private static IEnumerable<StepWait?> GameSpeed(StepContext ctx)
    {
        var party = PartyOf(ctx.Arg("party"));
        var answer = Campaign.Current.Models.PartySpeedCalculatingModel.CalculateBaseSpeed(party, true, 0, 0);
        var text = string.Join(" | ", answer.GetLines().Select(l => l.name + " " + l.number));
        ctx.Log($"the game's own: {party.LastCalculatedBaseSpeed}; asked now: {answer.ResultNumber} ({text}); speed {party.Speed}");
        ctx.Assert(text.Contains(ctx.Arg("line")), $"'{ctx.Arg("line")}' is not in {text}");
        ctx.Assert(Math.Abs(party.LastCalculatedBaseSpeed - answer.ResultNumber) < 0.5f, $"the game moved {party.StringId} at a base speed of {party.LastCalculatedBaseSpeed}, not {answer.ResultNumber}");
        ctx.Report("value", party.LastCalculatedBaseSpeed);
        yield break;
    }

    /// <summary>
    /// Server: fires Fourberie's own hourly bandit handler (FourbBanditBehavior.BanditHourlyTick) through the layer, as the
    /// campaign's hourly event does: it raises a crime for the player whose book lists followers. Reports the faction it
    /// names (the nearest kingdom settlement's) and the change it should make (the followers' wages / 3000), worked out
    /// first; <c>only: expect</c> stops there.
    /// </summary>
    private static IEnumerable<StepWait?> HordeHour(StepContext ctx)
    {
        var hero = HeroNames.Single(ctx.Arg("heroName"));
        var party = hero.PartyBelongedTo ?? throw new StepFailedException("the hero has no party");
        var nearest = Settlement.All.Where(s => s.MapFaction is { IsKingdomFaction: true }).OrderBy(s => s.Position.Distance(party.Position)).First();
        var followers = (Layer.Call("FbBooks", "Peek", hero.StringId, "_banditsFollowers") as IEnumerable)?.OfType<MobileParty>().ToList() ?? new List<MobileParty>();
        ctx.Assert(followers.Count > 0, "the player's book on the server lists no followers");
        var wage = followers.Sum(f => f.TotalWage);
        ctx.Assert(wage > 0, "the followers cost nothing, so there is no crime to see");
        ctx.Log($"{followers.Count} follower(s), wage {wage}, nearest {nearest.StringId}");
        ctx.Report("faction", nearest.MapFaction.StringId);
        ctx.Report("value", Effective(hero, nearest.MapFaction, wage / 3000f));
        if (ctx.Arg("only", "") == "expect") yield break;
        var method = Layer.Mod.GetType("Fourberie.FourbBanditBehavior", true).GetMethod("BanditHourlyTick", Layer.Any) ?? throw new StepFailedException("Fourberie has no BanditHourlyTick");
        for (var i = 0; i < ctx.ArgInt("times", 1); i++) method.Invoke(null, null);
    }
}
