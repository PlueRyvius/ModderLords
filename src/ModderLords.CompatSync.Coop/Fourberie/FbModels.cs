using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using ModderLords.CompatSync;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace ModderLords.CompatSync.Coop.Fourberie;

/// <summary>
/// fourb-models (docs/FOURBERIE-LAYER-PLAN.md, phase 5). Fourberie's 14 game models adjust what the server's simulation
/// computes: a clan's daily gold (its criminal income and gang wages, only "if clan == Clan.PlayerClan"), a town's
/// loyalty and security (the bandits a player supports nearby), the daily crime change, the horde's food, speed and
/// power. On the server "the player" is an idle stand-in with an empty book, so none of that applied to anyone.
///
/// Owned answers run as their owner: a clan's gold as the player who leads it, a player's party as that player, a stance
/// as the player who rules one side. The daily crime change names no
/// player, but Coop asks it once per player with that player standing in, so it is answered from that player's book.
/// World answers that every player's activity feeds (town loyalty and security) are the plain answer plus each
/// connected player's contribution, one line "(F) Fourberie". Only on the server; a player's game already answers with
/// its own book. Offline players' empires freeze here too: only connected players count.
///
/// Entering a book swaps statics every thread reads, and the game moves parties in parallel (RealTick), on worker threads
/// and the game thread together. So a book is entered only on the game thread and never while parties move; any other call
/// keeps the plain answer. Bandit followers' speed is asked for exactly there, so follower answers enter no book at all:
/// they come from a published copy of every connected player's follower list (FbOwners.IsFollower).
/// </summary>
internal static class FbModels
{
    internal static (string Type, string Method, int Params, FbModelTable.Kind Kind)[] Methods => FbModelTable.Methods;

    private static readonly Dictionary<MethodBase, FbModelTable.Kind> Kinds = new Dictionary<MethodBase, FbModelTable.Kind>();
    [ThreadStatic] private static MethodBase? _invoking;
    private static readonly HashSet<string> Warned = new HashSet<string>(StringComparer.Ordinal);
    private static long _owned, _summed, _errors, _followers, _plain;
    private static int _gameThread;
    private static volatile bool _partiesMoving;
    private static Func<MBGameModel<PartySpeedModel>, PartySpeedModel>? _speedBase;
    private static TextObject? _hordeCall;

    internal static void Bind(IEnumerable<(MethodInfo Method, FbModelTable.Kind Kind)> found)
    {
        foreach (var (m, k) in found) Kinds[m] = k;
        _gameThread = Thread.CurrentThread.ManagedThreadId;   // the layer installs on the game thread, via Bridge.Tick
    }

    /// <summary>What a follower's speed answer needs: the model under Fourberie's, and Fourberie's own label for the bonus.</summary>
    internal static void BindFollowerSpeed(MethodInfo baseModel, TextObject? label)
    {
        _speedBase = (Func<MBGameModel<PartySpeedModel>, PartySpeedModel>)Delegate.CreateDelegate(typeof(Func<MBGameModel<PartySpeedModel>, PartySpeedModel>), baseModel);
        _hordeCall = label;
    }

    /// <summary>True when a book may be entered: on the game thread, with no parallel party movement running.</summary>
    internal static bool MaySwap => !_partiesMoving && Thread.CurrentThread.ManagedThreadId == _gameThread;

    // ---- party movement (CampaignTickCacheDataStore.RealTick) -----------------------------------------------------

    internal static void MovingPrefix() => _partiesMoving = true;

    internal static void MovingFinalizer() => _partiesMoving = false;

    // ---- bandit followers: any thread, no book ---------------------------------------------------------------------

    internal static bool FollowerSpeedPrefix(PartySpeedModel __instance, MobileParty __0, bool __1, int __2, int __3, ref ExplainedNumber __result)
    {
        if (!FourberieLayer.IsServer || !FbOwners.IsFollower(__0)) return true;
        __result = _speedBase!(__instance).CalculateBaseSpeed(__0, __1, __2, __3);
        __result.Add(FbFollowerRules.SpeedBonus(__0.IsCurrentlyAtSea), _hordeCall);
        Interlocked.Increment(ref _followers);
        return false;
    }

    internal static bool FollowerTimePrefix(MobileParty __0, ref CampaignTime __result)
    {
        if (!FourberieLayer.IsServer || !FbOwners.IsFollower(__0)) return true;
        __result = CampaignTime.Hours(FbFollowerRules.TransitionHours);
        Interlocked.Increment(ref _followers);
        return false;
    }

    // ---- prefixes, one per return type --------------------------------------------------------------------------

    internal static bool ExplainedPrefix(object? __instance, object?[] __args, MethodBase __originalMethod, ref ExplainedNumber __result)
    {
        if (!Take(__instance, __args, __originalMethod, out var result)) return true;
        __result = (ExplainedNumber)result!;
        return false;
    }

    internal static bool FloatPrefix(object? __instance, object?[] __args, MethodBase __originalMethod, ref float __result)
    {
        if (!Take(__instance, __args, __originalMethod, out var result)) return true;
        __result = (float)result!;
        return false;
    }

    internal static bool BoolPrefix(object? __instance, object?[] __args, MethodBase __originalMethod, ref bool __result)
    {
        if (!Take(__instance, __args, __originalMethod, out var result)) return true;
        __result = (bool)result!;
        return false;
    }

    internal static bool StancePrefix(object? __instance, object?[] __args, MethodBase __originalMethod, ref DiplomacyModel.DiplomacyStance? __result)
    {
        if (!Take(__instance, __args, __originalMethod, out var result)) return true;
        __result = (DiplomacyModel.DiplomacyStance?)result;
        return false;
    }

    /// <summary>True (with the answer) when this call was answered as its owner or summed over players; false: run as written.</summary>
    private static bool Take(object? instance, object?[] args, MethodBase method, out object? result)
    {
        result = null;
        if (ReferenceEquals(_invoking, method))
        {
            _invoking = null;   // the call this class itself made: let it through
            return false;
        }
        if (!FourberieLayer.IsServer || !Kinds.TryGetValue(method, out var kind)) return false;
        try
        {
            if (!MaySwap)
            {
                if (kind == FbModelTable.Kind.Summed ? FbOwners.Players.Count > 0 : OwnerOf(kind, args) != null) Interlocked.Increment(ref _plain);
                return false;
            }
            if (kind == FbModelTable.Kind.Summed) return Sum(instance, args, method, out result);
            var owner = OwnerOf(kind, args);
            if (owner == null || FbBooks.Current == owner.StringId || FbBooks.IsSuspended(owner.StringId)) return false;
            using var scope = FbBooks.Enter(owner, FbOwners.PartyOf(owner));
            if (scope == null) return false;
            result = Call(instance, args, method);
            _owned++;
            return true;
        }
        catch (Exception ex)
        {
            _errors++;
            var name = method.DeclaringType?.Name + "." + method.Name;
            if (Warned.Add(name)) Log.Warn($"{FourberieLayer.Tag}models: {name} failed as its owner, answered as written: {ex.GetBaseException().Message}");
            return false;
        }
    }

    private static object? Call(object? instance, object?[] args, MethodBase method)
    {
        _invoking = method;
        try { return method.Invoke(instance, args); }
        finally { _invoking = null; }
    }

    /// <summary>The plain answer (the stand-in's empty book) plus what each connected player's book adds to it.</summary>
    private static bool Sum(object? instance, object?[] args, MethodBase method, out object? result)
    {
        result = null;
        if (FbBooks.Current != null) return false;   // inside one player's run: that player's answer
        var players = FbOwners.Players;
        if (players.Count == 0) return false;
        var plain = (ExplainedNumber)Call(instance, args, method)!;
        var added = 0f;
        foreach (var hero in players)
        {
            if (FbBooks.IsSuspended(hero.StringId)) continue;
            using var scope = FbBooks.Enter(hero, FbOwners.PartyOf(hero));
            if (scope == null) return false;
            added += ((ExplainedNumber)Call(instance, (object?[])args.Clone(), method)!).ResultNumber - plain.ResultNumber;
        }
        if (Math.Abs(added) > 0.0001f) plain.Add(added, new TextObject("{=!}(F) Fourberie"));
        result = plain;
        _summed++;
        return true;
    }

    private static Hero? OwnerOf(FbModelTable.Kind kind, object?[] args) => kind switch
    {
        FbModelTable.Kind.Clan => args[0] is Clan c ? FbOwners.ByClan(c) : null,
        FbModelTable.Kind.Party => args[0] is MobileParty p ? FbOwners.ByParty(p) : null,
        FbModelTable.Kind.PartyBase => args[0] is PartyBase pb && pb.MobileParty != null ? FbOwners.ByParty(pb.MobileParty) : null,
        FbModelTable.Kind.Survival => (args[1] as CharacterObject)?.HeroObject is { } h && FbOwners.IsPlayer(h) ? h
            : args[0] is PartyBase sp && sp.MobileParty != null ? FbOwners.ByParty(sp.MobileParty) : null,
        // Coop's daily crime round covers offline players too; theirs stays the plain answer (empires freeze offline).
        FbModelTable.Kind.Asked => ServerRelay.PlayerScope.StandIn is { } asked && FbOwners.IsPlayer(asked) ? asked : null,
        FbModelTable.Kind.Stance => FbOwners.RulerOf(args[0] as IFaction) ?? FbOwners.RulerOf(args[1] as IFaction),
        _ => null,
    };

    internal static string Summary() => $"model answers as their owner {_owned}, summed over players {_summed}, for followers {Interlocked.Read(ref _followers)}, left plain while parties move {Interlocked.Read(ref _plain)}" + (_errors > 0 ? $", failed {_errors}" : "");
}

/// <summary>
/// Server: who owns what, for FbModels. Rebuilt at most once a second (models are asked thousands of times a second), on
/// the game thread only, and published whole (FbSnapshot), because other threads read it while parties move.
/// Followers come from each player's book (_banditsFollowers).
/// </summary>
internal static class FbOwners
{
    /// <summary>Filled while it is built, never changed after.</summary>
    private sealed class Maps
    {
        public readonly List<Hero> Players = new List<Hero>();
        public readonly Dictionary<Hero, MobileParty?> Parties = new Dictionary<Hero, MobileParty?>();
        public readonly Dictionary<Clan, Hero> ByClan = new Dictionary<Clan, Hero>();
        public readonly Dictionary<MobileParty, Hero> ByParty = new Dictionary<MobileParty, Hero>();
        public HashSet<MobileParty> Followers = new HashSet<MobileParty>();
    }

    private static readonly FbSnapshot<Maps> Snapshot = new FbSnapshot<Maps>(new Maps(), Build);

    private static Maps Current { get { Refresh(); return Snapshot.Now; } }

    internal static IReadOnlyList<Hero> Players => Current.Players;

    internal static MobileParty? PartyOf(Hero hero) => Current.Parties.TryGetValue(hero, out var p) ? p : hero.PartyBelongedTo;
    internal static bool IsPlayer(Hero hero) => Current.Parties.ContainsKey(hero);
    internal static Hero? ByClan(Clan clan) => Current.ByClan.TryGetValue(clan, out var h) ? h : null;
    internal static Hero? ByParty(MobileParty party) => Current.ByParty.TryGetValue(party, out var h) ? h : null;

    /// <summary>True when this party is in some connected player's _banditsFollowers.</summary>
    internal static bool IsFollower(MobileParty? party) => party != null && Current.Followers.Contains(party);

    /// <summary>The connected player who rules this faction, if one does.</summary>
    internal static Hero? RulerOf(IFaction? faction) => faction?.Leader is { } leader && IsPlayer(leader) ? leader : null;

    /// <summary>Server, every frame: parties move in parallel, where nothing may rebuild, so keep the maps fresh from here.</summary>
    internal static void ServerTick()
    {
        if (FourberieLayer.IsServer && FbBooks.Bound && Campaign.Current != null) Refresh();
    }

    private static void Refresh()
    {
        if (FbModels.MaySwap) Snapshot.Refresh(DateTime.UtcNow, TimeSpan.FromSeconds(1));
    }

    private static Maps Build()
    {
        var maps = new Maps();
        foreach (var (hero, party) in FbBooks.Connected())
        {
            maps.Players.Add(hero);
            maps.Parties[hero] = party;
            if (hero.Clan != null && !maps.ByClan.ContainsKey(hero.Clan)) maps.ByClan[hero.Clan] = hero;
            if (party != null) maps.ByParty[party] = hero;
        }
        maps.Followers = FbFollowerRules.Copy<MobileParty>(maps.Players.Select(h => FbBooks.Peek(h.StringId, "_banditsFollowers")));
        return maps;
    }
}

internal sealed class FbModelsComponent : IFbComponent
{
    private const string Owner = "ModderLords.Fourberie.Models";
    private readonly List<(MethodInfo, FbModelTable.Kind)> _found = new List<(MethodInfo, FbModelTable.Kind)>();

    public string Id => "models";

    public string? SkipReason(FbContext context)
    {
        if (!context.IsServer) return "client (a player's game answers with its own book)";
        if (context.Fields == null) return "no books: " + context.FieldsProblem;
        _found.Clear();
        var missing = new List<string>();
        foreach (var (type, name, count, kind) in FbModels.Methods)
        {
            var m = context.Method(type, name, count);
            if (m == null) missing.Add(type.Substring(type.LastIndexOf('.') + 1) + "." + name);
            else _found.Add((m, kind));
        }
        if (_found.Count == 0) return "Fourberie changed; none of its model methods were found";
        if (missing.Count > 0) Log.Warn(FourberieLayer.Tag + "models: not found (Fourberie changed?), these answer for nobody: " + FourberieLayer.Some(missing));
        return null;
    }

    public string Install(FbContext context)
    {
        FbModels.Bind(_found);
        var h = new Harmony(Owner);
        // Without this the swap would race the party movement's worker threads, so it goes on before any model patch.
        var tick = AccessTools.Method(typeof(CampaignTickCacheDataStore), "RealTick") ?? throw new MissingMethodException("CampaignTickCacheDataStore.RealTick not found");
        h.Patch(tick, prefix: new HarmonyMethod(typeof(FbModels), nameof(FbModels.MovingPrefix)) { priority = Priority.First },
            finalizer: new HarmonyMethod(typeof(FbModels), nameof(FbModels.MovingFinalizer)));
        FbModels.BindFollowerSpeed(AccessTools.PropertyGetter(typeof(MBGameModel<PartySpeedModel>), "BaseModel"),
            context.Type("Fourberie.FModelHelperSpeed")?.GetField("_hordeCallStr", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as TextObject);
        foreach (var (m, kind) in _found)
        {
            var prefix = kind == FbModelTable.Kind.Follower
                    ? m.ReturnType == typeof(ExplainedNumber) ? nameof(FbModels.FollowerSpeedPrefix)
                    : m.ReturnType == typeof(CampaignTime) ? nameof(FbModels.FollowerTimePrefix) : null
                : m.ReturnType == typeof(ExplainedNumber) ? nameof(FbModels.ExplainedPrefix)
                : m.ReturnType == typeof(float) ? nameof(FbModels.FloatPrefix)
                : m.ReturnType == typeof(bool) ? nameof(FbModels.BoolPrefix)
                : m.ReturnType == typeof(DiplomacyModel.DiplomacyStance?) ? nameof(FbModels.StancePrefix)
                : null;
            if (prefix == null) { Log.Warn($"{FourberieLayer.Tag}models: {m.Name} returns {m.ReturnType.Name}; left as written"); continue; }
            h.Patch(m, prefix: new HarmonyMethod(typeof(FbModels), prefix) { priority = Priority.First });
        }
        var summed = _found.Count(f => f.Item2 == FbModelTable.Kind.Summed);
        var followers = _found.Count(f => f.Item2 == FbModelTable.Kind.Follower);
        return $"{_found.Count - summed - followers} model answer(s) given as their owner, {summed} summed over connected players, {followers} for bandit followers without a book";
    }
}
