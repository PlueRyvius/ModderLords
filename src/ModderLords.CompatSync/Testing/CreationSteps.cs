using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ModderLords.CompatSync;
using TaleWorlds.CampaignSystem;

namespace ModderLords.Testing;

/// <summary>
/// Whether the setup a mod does when a character is made reaches a player who makes one on a running Coop server.
/// <para>
/// In a test run the server listens to the game's OnCharacterCreationIsOver event as a mod would: from the campaign's
/// load, on the same event list, recording who "the player" (<c>Hero.MainHero</c>) was each time it ran. The listener
/// lives in ModderLords.Compat's folder, so it counts as a mod's listener. <c>creation.ranFor</c> then checks it ran for
/// a given player's hero. Reached by reflection: the event takes a phase number on v1.5 and none on v1.4.8, which this
/// assembly is built against.
/// </para>
/// </summary>
internal static class CreationSteps
{
    private sealed class Owner { }

    private static readonly Owner Listener = new Owner();
    private static readonly List<string> Seen = new List<string>();
    private static Campaign? _wired;

    internal static void Register()
    {
        InGameTests.Register("creation.ranFor", StepSide.Server, RanFor);
    }

    /// <summary>From TestHost's tick on the server: adds the listener once per campaign, as a mod's behaviour does at load.</summary>
    internal static void Probe()
    {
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
            Delegate handler = actionType == typeof(Action<int>) ? new Action<int>(OnCreation) : new Action(() => OnCreation(-1));
            add.Invoke(ev, new object[] { Listener, handler });
            Log.Info("TEST MODE: creation probe listening to OnCharacterCreationIsOver");
        }
        catch (Exception ex) { Log.Info("TEST MODE: creation probe not installed: " + ex.GetBaseException().Message); }
    }

    private static void OnCreation(int phase)
    {
        string who;
        try { who = Hero.MainHero?.Name?.ToString() ?? "(none)"; } catch (Exception ex) { who = "(error: " + ex.GetBaseException().Message + ")"; }
        lock (Seen) Seen.Add(who + "|" + phase);
    }

    /// <summary>
    /// Server: waits (<c>timeoutSeconds</c>, default 60) until the probe ran with <c>heroName</c> as "the player", every
    /// phase the event has. Reports how many times it ran for them (<c>value</c>) and for anyone (<c>total</c>). With
    /// <c>expected</c>, the count for them must be exactly that (a rejoin must not run it again).
    /// </summary>
    private static IEnumerable<StepWait?> RanFor(StepContext ctx)
    {
        var name = ctx.Arg("heroName");
        var timeout = TimeSpan.FromSeconds(int.TryParse(ctx.Arg("timeoutSeconds", "60"), out var s) ? s : 60);
        yield return ctx.Until(() => Count(name) > 0, $"the server to run character-creation setup as {name}", timeout);
        // Every phase runs within one call; let it finish before counting.
        yield return ctx.Settled(() => Count(name), "the calls for " + name);
        List<string> seen;
        lock (Seen) seen = Seen.ToList();
        ctx.Dump("creation-calls", string.Join(Environment.NewLine, seen));
        ctx.Report("value", Count(name));
        ctx.Report("total", seen.Count);
        if (ctx.HasArg("expected"))
            ctx.Assert(Count(name).ToString() == ctx.Arg("expected"),
                $"character-creation setup ran {Count(name)} time(s) as {name}, expected {ctx.Arg("expected")}");
    }

    private static int Count(string heroName)
    {
        lock (Seen) return Seen.Count(e => e.StartsWith(heroName + "|", StringComparison.Ordinal));
    }
}
