using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameInterface;
using GameInterface.Services.Players;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace ModderLords.CompatSync.Coop;

/// <summary>
/// Server only: lets a mod set up a player who makes a character, or joins, after the server loaded its campaign.
/// <para>
/// Mods set a player up when a campaign starts or a character is made: Retinues unlocks the clan's troops on
/// OnCharacterCreationIsOver, others hand out starting items or flags, or loop over clans at session launch. On a Coop
/// server all of that ran when the server made or loaded its world, before the player's hero existed. A joining
/// player's own game makes their character in a campaign it then throws away (it loads the server's save next), and the
/// server only adds the finished hero. So a player who joined a running server missed that setup.
/// </para>
/// <para>
/// Replaying those events is not safe: a listener may assume a brand-new campaign (Retinues' doctrines listener resets
/// every clan's doctrines). So a mod opts in with a public static class <c>CoopPlayerSetup</c>, found by reflection and
/// never referenced, as HostSettings is:
/// <list type="bullet">
/// <item><c>NewPlayer</c>: once for each player hero made after the server loaded (never for a hero that existed at load).</item>
/// <item><c>PlayerJoined</c>: each time a player comes online with their hero, rejoins included, after any NewPlayer.</item>
/// </list>
/// Each may take no argument or the hero's StringId, and return void or a one-line report for the log (null: nothing
/// done for this player, left out of the log). Both run inside
/// <see cref="ServerRelay.PlayerScope"/>, so the mod's "the player" (Hero.MainHero, Clan.PlayerClan,
/// MobileParty.MainParty) is that player and its single-player setup code works unchanged.
/// </para>
/// <para>
/// When a new player makes a character, the log also names the mods' OnCharacterCreationIsOver listeners that were not
/// run, so a mod that needs the contract shows up there.
/// </para>
/// </summary>
public static class NewPlayerSetup
{
    private sealed class Contract
    {
        public string Mod = "";
        public MethodInfo? NewPlayer;
        public MethodInfo? Joined;
    }

    private static readonly NewPlayerTracker<Hero> Tracker = new NewPlayerTracker<Hero>();
    private static Campaign? _campaign;
    private static DateTime _next;
    private static HashSet<string>? _skipped;
    private static List<Contract>? _contracts;

    /// <summary>From the adapter tick.</summary>
    public static void Tick()
    {
        try { if (Common.ModInformation.IsClient) return; } catch { return; }
        var campaign = Campaign.Current;
        if (campaign is null) { _campaign = null; return; }
        if (!ReferenceEquals(campaign, _campaign))
        {
            var heroes = Hero.AllAliveHeroes.Concat(Hero.DeadOrDisabledHeroes).ToList();
            if (heroes.Count == 0) return;   // not loaded yet
            _campaign = campaign;
            Tracker.Loaded(heroes);
            var contracts = Contracts();
            Log.Info($"new player setup: {heroes.Count} heroes existed at load; " + (contracts.Count == 0
                ? "no mod offers CoopPlayerSetup"
                : "CoopPlayerSetup from " + string.Join(", ", contracts.Select(c => c.Mod + " (" + Describe(c) + ")"))));
            return;
        }

        var now = DateTime.UtcNow;
        if (now < _next) return;
        _next = now.AddSeconds(1);
        if (!ContainerProvider.TryResolve<IPlayerManager>(out var players)) return;
        var online = new List<Hero>();
        foreach (var p in players.Players.ToList())
        {
            if (p.ControllerId == "Server" || PlayerHeroes.HeroFor(p.HeroId) is not { } hero) continue;
            var ready = hero.IsAlive && hero.Clan != null && hero.PartyBelongedTo != null;
            if (Tracker.TakeNew(hero, ready)) OnNewPlayer(hero);
            bool connected;
            try { connected = players.TryGetPeer(p.ControllerId, out var peer) && peer is not null && players.IsConnected(p); }
            catch { connected = false; }
            if (ready && connected) online.Add(hero);
        }
        foreach (var hero in Tracker.Joined(online)) Run(hero, "joined", c => c.Joined);
    }

    private static void OnNewPlayer(Hero hero)
    {
        Run(hero, "made a character on this server", c => c.NewPlayer);
        var notRun = CreationListeners();
        if (notRun.Count > 0)
            Log.Info($"new player setup: not run for {hero.Name} (no CoopPlayerSetup): the character-creation listeners of {string.Join(", ", notRun)}");
    }

    /// <summary>Calls the given method of every mod's contract as <paramref name="hero"/>, and logs what each did.</summary>
    private static void Run(Hero hero, string what, Func<Contract, MethodInfo?> pick)
    {
        var lines = new List<string>();
        foreach (var c in Contracts())
        {
            var m = pick(c);
            if (m is null) continue;
            try
            {
                object? result;
                using (new ServerRelay.PlayerScope(hero, hero.PartyBelongedTo))
                    result = m.Invoke(null, m.GetParameters().Length == 1 ? new object[] { hero.StringId } : Array.Empty<object>());
                // A string method that returns null had nothing to do for this player: left out of the log.
                if (m.ReturnType == typeof(string) && result is null) continue;
                lines.Add(c.Mod + ": " + (result as string is { Length: > 0 } s ? s : "done"));
            }
            catch (Exception ex)
            {
                lines.Add(c.Mod + ": failed");
                Log.Warn($"new player setup: {c.Mod}.{m.Name} failed for {hero.Name}: {ex.GetBaseException().Message}");
            }
        }
        Log.Info($"new player setup: {hero.Name} {what}" + (lines.Count == 0 ? "; no mod set them up" : "; " + string.Join("; ", lines)));
    }

    private static string Describe(Contract c) =>
        string.Join(", ", new[] { c.NewPlayer?.Name, c.Joined?.Name }.Where(n => n != null));

    /// <summary>Every loaded mod's CoopPlayerSetup, found once per server run.</summary>
    private static List<Contract> Contracts()
    {
        if (_contracts != null) return _contracts;
        var found = new List<Contract>();
        var skipped = SkippedFolders();
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!NewPlayerSetupPolicy.IsModAssembly(SafeLocation(asm), skipped)) continue;
            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray()!; }
            catch { continue; }
            foreach (var t in types)
            {
                if (t.Name != NewPlayerSetupPolicy.ContractClass || !t.IsPublic || !(t.IsAbstract && t.IsSealed)) continue;
                var c = new Contract
                {
                    Mod = (NewPlayerSetupPolicy.ModuleFolder(SafeLocation(asm)) ?? asm.GetName().Name) + " " + t.FullName,
                    NewPlayer = Method(t, NewPlayerSetupPolicy.NewPlayerMethod),
                    Joined = Method(t, NewPlayerSetupPolicy.PlayerJoinedMethod),
                };
                if (c.NewPlayer != null || c.Joined != null) found.Add(c);
                else Log.Warn($"new player setup: {t.FullName} has neither NewPlayer() nor PlayerJoined() as public static methods taking nothing or a string");
            }
        }
        return _contracts = found;
    }

    private static MethodInfo? Method(Type t, string name) =>
        t.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(m => m.Name == name && !m.IsGenericMethod
            && (m.GetParameters().Length == 0 || m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string))
            && (m.ReturnType == typeof(void) || m.ReturnType == typeof(string)));

    /// <summary>The types of mods' listeners on OnCharacterCreationIsOver, for the "not run" line.</summary>
    private static List<string> CreationListeners()
    {
        var names = new List<string>();
        try
        {
            var events = AccessTools.Property(typeof(Campaign), "CampaignEvents")?.GetValue(Campaign.Current, null);
            var ev = events is null ? null : AccessTools.Field(events.GetType(), "_onCharacterCreationIsOverEvent")?.GetValue(events);
            var rec = ev is null ? null : AccessTools.Field(ev.GetType(), "_nonSerializedListenerList")?.GetValue(ev);
            var skipped = SkippedFolders();
            while (rec != null)
            {
                var t = rec.GetType();
                var owner = AccessTools.Property(t, "Owner")?.GetValue(rec, null);
                var action = AccessTools.Property(t, "Action")?.GetValue(rec, null) as Delegate;
                var type = owner?.GetType() ?? action?.Method.DeclaringType;
                if (type != null && NewPlayerSetupPolicy.IsModAssembly(SafeLocation(type.Assembly), skipped) && !names.Contains(type.FullName!))
                    names.Add(type.FullName!);
                rec = AccessTools.Field(t, "Next")?.GetValue(rec);
            }
        }
        catch (Exception ex) { names.Add("(could not read the listeners: " + ex.GetBaseException().Message + ")"); }
        return names;
    }

    private static HashSet<string> SkippedFolders()
    {
        if (_skipped != null) return _skipped;
        var set = new HashSet<string>(NewPlayerSetupPolicy.SkippedModules, StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var m in TaleWorlds.ModuleManager.ModuleHelper.GetModules())
                if (m.IsOfficial) set.Add(System.IO.Path.GetFileName(m.FolderPath.TrimEnd('/', '\\')));
        }
        catch (Exception ex) { Log.Warn("new player setup: could not list the official modules: " + ex.GetBaseException().Message); }
        return _skipped = set;
    }

    private static string? SafeLocation(Assembly? a)
    {
        try { return a is null || a.IsDynamic ? null : a.Location; } catch { return null; }
    }
}
