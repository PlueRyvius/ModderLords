using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ModderLords.CompatSync;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace ModderLords.CompatSync.Coop.Fourberie;

/// <summary>The server's players and books, as FbTicks sees them.</summary>
internal sealed class FbBooksFanOutHost : IFbFanOutHost
{
    public IReadOnlyList<FbPlayerRun> Players(FbFields.Reach reach) =>
        (reach == FbFields.Reach.Everyone ? FbBooks.Everyone() : FbBooks.Connected())
            .Select(p => new FbPlayerRun(p.Hero.StringId, p.Hero.Name?.ToString() ?? p.Hero.StringId, () => Enter(p.Hero, p.Party)))
            .ToList();

    private static System.IDisposable? Enter(Hero hero, MobileParty? party) => FbBooks.Enter(hero, party);

    public bool IsSuspended(string key) => FbBooks.IsSuspended(key);

    public void Warn(string line) => Log.Warn(FourberieLayer.Tag + line);
}

internal sealed class FbTicksComponent : IFbComponent
{
    private const string Owner = "ModderLords.Fourberie.Ticks";
    private readonly List<(MethodInfo, FbFields.Reach)> _found = new List<(MethodInfo, FbFields.Reach)>();

    public string Id => "ticks";

    public string? SkipReason(FbContext context)
    {
        if (context.Fields == null) return "no books: " + context.FieldsProblem;
        // Without books the server has nothing to run or send for this player, so their game keeps its own ticks.
        if (!context.IsServer && FbGameRefs.Problem is { } p) return "no books: " + p;
        _found.Clear();
        var missing = new List<string>();
        foreach (var (type, method, count, reach) in FbFields.Handlers)
        {
            if (!context.IsServer && !FbFields.IsTimed(method)) continue;
            var m = context.Method(type, method, count);
            if (m == null) missing.Add(type.Substring(type.LastIndexOf('.') + 1) + "." + method);
            else _found.Add((m, reach));
        }
        if (_found.Count == 0) return "Fourberie changed; none of its handlers were found";
        if (missing.Count > 0) Log.Warn(FourberieLayer.Tag + "ticks: not found (Fourberie changed?), " + (context.IsServer ? "these run once for nobody: " : "these also run on this player's game: ") + FourberieLayer.Some(missing));
        return null;
    }

    public string Install(FbContext context)
    {
        if (!context.IsServer)
        {
            FbTicks.IsCoopClient = () => FourberieLayer.IsCoopClient;
            var skip = new HarmonyMethod(typeof(FbTicks), nameof(FbTicks.SkipOnCoopClient)) { priority = Priority.First };
            var client = new Harmony(Owner);
            foreach (var (m, _) in _found) client.Patch(m, prefix: skip);
            return $"{_found.Count} timed handler(s) run only on the server during co-op";
        }
        FbTicks.Bind(_found);
        FbTicks.Host = new FbBooksFanOutHost();
        var h = new Harmony(Owner);
        var prefix = new HarmonyMethod(typeof(FbTicks), nameof(FbTicks.Prefix)) { priority = Priority.First };
        foreach (var (m, _) in _found) h.Patch(m, prefix: prefix);
        return $"{_found.Count} handler(s) run once per player ({_found.Count(f => f.Item2 == FbFields.Reach.Everyone)} reach offline players' books too)";
    }
}
