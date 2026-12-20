using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ModderLords.CompatSync;
using TaleWorlds.CampaignSystem;

namespace ModderLords.Testing;

/// <summary>
/// Whether a mod's declared new-player step reaches a player who makes a character on a running Coop server, once and
/// as them (NewPlayerSetup in the Coop adapter), and whether listeners that declared nothing are left alone.
/// <para>
/// In a test run the server stands in for a mod two ways, both from ModderLords.Compat's module folder, so both count as
/// a mod's: <see cref="CoopPlayerSetup"/> declares a step, and a listener on the game's OnCharacterCreationIsOver event,
/// added at the campaign's load, declares nothing. Each records who "the player" (<c>Hero.MainHero</c>) and their clan
/// were when it ran. <c>setup.calls</c> reads those records for one player's hero. The event is reached by reflection:
/// it takes a phase number on v1.5 and none on v1.4.8, which this assembly is built against.
/// </para>
/// </summary>
internal static class CreationSteps
{
    private sealed class Owner { }

    private static readonly Owner Listener = new Owner();
    private static readonly List<string> Seen = new List<string>();
    private static Campaign? _wired;

    /// <summary>True in a server test run, where <see cref="CoopPlayerSetup"/> records its calls.</summary>
    internal static bool Recording { get; private set; }

    internal static void Register()
    {
        InGameTests.Register("setup.calls", StepSide.Server, Calls);
    }

    /// <summary>From TestHost's tick on the server: adds the listener once per campaign, as a mod's behaviour does at load.</summary>
    internal static void Probe()
    {
        Recording = true;
        var campaign = Campaign.Current;
        if (campaign is null || ReferenceEquals(campaign, _wired)) return;
        _wired = campaign;
        try
        {
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var events = typeof(Campaign).GetProperty("CampaignEvents", any)?.GetValue(campaign, null);
            var ev = events?.GetType().GetField("_onCharacterCreationIsOverEvent", any)?.GetValue(events);
            var add = ev?.GetType().GetMethod("AddNonSerializedListener");
            var actionType = add?.GetParameters().ElementAtOrDefault(1)?.ParameterType;
            if (add is null || actionType is null) { Log.Info("TEST MODE: creation probe: the game's OnCharacterCreationIsOver event was not found"); return; }
            Delegate handler = actionType == typeof(Action<int>) ? new Action<int>(_ => Record("creationEvent", null)) : new Action(() => Record("creationEvent", null));
            add.Invoke(ev, new object[] { Listener, handler });
            Log.Info("TEST MODE: creation probe listening to OnCharacterCreationIsOver");
        }
        catch (Exception ex) { Log.Info("TEST MODE: creation probe not installed: " + ex.GetBaseException().Message); }
    }

    /// <summary>Records a call as "kind|the player's name|heroId|the player's clan".</summary>
    internal static void Record(string kind, string? heroId)
    {
        string who, clan;
        try { who = Hero.MainHero?.Name?.ToString() ?? "(none)"; } catch (Exception ex) { who = "(error: " + ex.GetBaseException().Message + ")"; }
        try { clan = Clan.PlayerClan?.StringId ?? "(none)"; } catch (Exception ex) { clan = "(error: " + ex.GetBaseException().Message + ")"; }
        lock (Seen) Seen.Add(kind + "|" + who + "|" + (heroId ?? "") + "|" + clan);
    }

    /// <summary>
    /// Server: how often each probe ran with <c>heroName</c> as "the player": <c>step</c> (the declared new-player step)
    /// and <c>creationEvent</c> (the listener that declared nothing), and how often the step ran for anyone else
    /// (<c>others</c>: another hero's or clan's setup). Each <c>expectStep</c>, <c>expectCreationEvent</c>,
    /// <c>expectOthers</c> waits (<c>timeoutSeconds</c>, default 60) until that count is exactly the number given; the
    /// counts must then hold still for 2 s. Reports each count, and the clan the step saw as the player's (<c>clan</c>).
    /// </summary>
    private static IEnumerable<StepWait?> Calls(StepContext ctx)
    {
        var name = ctx.Arg("heroName");
        var timeout = TimeSpan.FromSeconds(ctx.ArgInt("timeoutSeconds", 60));
        var expect = new Dictionary<string, int>();
        foreach (var kind in new[] { "step", "creationEvent", "others" })
        {
            var arg = "expect" + char.ToUpperInvariant(kind[0]) + kind.Substring(1);
            if (ctx.HasArg(arg)) expect[kind] = ctx.ArgInt(arg);
        }
        int Read(string kind) => kind == "others" ? Others(name) : Count(kind, name);
        string Counts() => $"step {Read("step")}, creationEvent {Read("creationEvent")}, others {Read("others")}";
        bool Met() => expect.All(e => Read(e.Key) == e.Value);
        yield return ctx.Until(Met, $"the setup calls for {name} to be {string.Join(", ", expect.Select(e => $"{e.Key} {e.Value}"))} (now {Counts()})", timeout);
        // A count that is right now could still grow (a step run twice); it must hold still.
        yield return ctx.Settled(Counts, "the setup calls for " + name);
        ctx.Assert(Met(), $"the setup calls for {name} changed to {Counts()}");
        List<string> seen;
        lock (Seen) seen = Seen.ToList();
        ctx.Dump("setup-calls", string.Join(Environment.NewLine, seen));
        foreach (var kind in new[] { "step", "creationEvent", "others" }) ctx.Report(kind, Read(kind));
        var mine = seen.FirstOrDefault(e => e.StartsWith("step|" + name + "|", StringComparison.Ordinal));
        ctx.Report("clan", mine?.Split('|').ElementAtOrDefault(3) ?? "");
        ctx.Report("value", Counts());
    }

    /// <summary>Step runs whose "player" was not <paramref name="heroName"/>.</summary>
    private static int Others(string heroName)
    {
        lock (Seen) return Seen.Count(e => e.StartsWith("step|", StringComparison.Ordinal) && !e.StartsWith("step|" + heroName + "|", StringComparison.Ordinal));
    }

    private static int Count(string kind, string heroName)
    {
        var prefix = kind + "|" + heroName + "|";
        lock (Seen) return Seen.Count(e => e.StartsWith(prefix, StringComparison.Ordinal));
    }
}

/// <summary>
/// The test run's stand-in for a mod that declares a new-player step through ModderLords' CoopPlayerSetup contract
/// (found by its name). It declares its step in a server test run only, so anywhere else it declares nothing. The step's
/// name is new in each server process: test worlds are fresh copies of one save, so a fixed name would find the last
/// run's ledger entry for the same campaign and hero id.
/// </summary>
public static class CoopPlayerSetup
{
    private static readonly string Step = "probe-" + Guid.NewGuid().ToString("N").Substring(0, 8);

    public static string[] Steps => CreationSteps.Recording ? new[] { Step } : new string[0];

    public static string Run(string step, string heroId)
    {
        CreationSteps.Record("step", heroId);
        return "test probe recorded " + step;
    }
}
