using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ModderLords.CompatSync;
using TaleWorlds.CampaignSystem;

namespace ModderLords.Testing;

/// <summary>
/// Whether a mod can set up a player who makes a character, or joins, on a running Coop server (NewPlayerSetup in the
/// Coop adapter), and whether listeners that did not ask for it are left alone.
/// <para>
/// In a test run the server stands in for a mod two ways, both from ModderLords.Compat's module folder, so both count as
/// a mod's: it offers the <see cref="CoopPlayerSetup"/> contract, and it listens to the game's OnCharacterCreationIsOver
/// event from the campaign's load without offering anything for it. Each records who "the player"
/// (<c>Hero.MainHero</c>) was when it ran. <c>setup.calls</c> reads those records for one player's hero. The event is
/// reached by reflection: it takes a phase number on v1.5 and none on v1.4.8, which this assembly is built against.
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

    /// <summary>Records a call as "kind|the player's name|heroId".</summary>
    internal static void Record(string kind, string? heroId)
    {
        string who;
        try { who = Hero.MainHero?.Name?.ToString() ?? "(none)"; } catch (Exception ex) { who = "(error: " + ex.GetBaseException().Message + ")"; }
        lock (Seen) Seen.Add(kind + "|" + who + "|" + (heroId ?? ""));
    }

    /// <summary>
    /// Server: how often each probe ran with <c>heroName</c> as "the player": <c>newPlayer</c>, <c>joined</c> (the
    /// contract's two calls) and <c>creationEvent</c> (the listener that did not opt in). Each <c>expect…</c> argument
    /// waits (<c>timeoutSeconds</c>, default 60) until that count is exactly the number given, then holds still for 2 s.
    /// <c>expectJoinedMore</c> instead waits until joined is above that number (a rejoin). Reports each count.
    /// </summary>
    private static IEnumerable<StepWait?> Calls(StepContext ctx)
    {
        var name = ctx.Arg("heroName");
        var timeout = TimeSpan.FromSeconds(ctx.ArgInt("timeoutSeconds", 60));
        var expect = new Dictionary<string, int>();
        foreach (var kind in new[] { "newPlayer", "joined", "creationEvent" })
        {
            var arg = "expect" + char.ToUpperInvariant(kind[0]) + kind.Substring(1);
            if (ctx.HasArg(arg)) expect[kind] = ctx.ArgInt(arg);
        }
        var joinedMore = ctx.HasArg("expectJoinedMore") ? ctx.ArgInt("expectJoinedMore") : (int?)null;
        string Counts() => $"newPlayer {Count("newPlayer", name)}, joined {Count("joined", name)}, creationEvent {Count("creationEvent", name)}";
        bool Met() => expect.All(e => Count(e.Key, name) == e.Value) && (joinedMore is null || Count("joined", name) > joinedMore);
        yield return ctx.Until(Met, $"the setup calls for {name} to be " +
            string.Join(", ", expect.Select(e => $"{e.Key} {e.Value}").Concat(joinedMore is null ? new string[0] : new[] { $"joined above {joinedMore}" })) +
            $" (now {Counts()})", timeout);
        // A count that is right now could still grow (a listener run twice); it must hold still.
        yield return ctx.Settled(Counts, "the setup calls for " + name);
        ctx.Assert(Met(), $"the setup calls for {name} changed to {Counts()}");
        List<string> seen;
        lock (Seen) seen = Seen.ToList();
        ctx.Dump("setup-calls", string.Join(Environment.NewLine, seen));
        foreach (var kind in new[] { "newPlayer", "joined", "creationEvent" }) ctx.Report(kind, Count(kind, name));
        ctx.Report("value", Counts());
    }

    private static int Count(string kind, string heroName)
    {
        var prefix = kind + "|" + heroName + "|";
        lock (Seen) return Seen.Count(e => e.StartsWith(prefix, StringComparison.Ordinal));
    }
}

/// <summary>
/// The test run's stand-in for a mod that offers ModderLords' CoopPlayerSetup contract (found by its name). Records
/// its calls in a server test run only; anywhere else it does nothing.
/// </summary>
public static class CoopPlayerSetup
{
    /// <summary>Null outside a test run: the contract's "nothing to do here", left out of the log.</summary>
    public static string? NewPlayer(string heroId)
    {
        if (!CreationSteps.Recording) return null;
        CreationSteps.Record("newPlayer", heroId);
        return "test probe recorded";
    }

    public static string? PlayerJoined(string heroId)
    {
        if (!CreationSteps.Recording) return null;
        CreationSteps.Record("joined", heroId);
        return "test probe recorded";
    }
}
