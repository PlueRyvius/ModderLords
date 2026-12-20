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
/// Server only: runs every mod's "character creation is over" handlers for a player who makes a character after the
/// server loaded its campaign, as that player.
/// <para>
/// A mod sets a player up when their character is made: Retinues unlocks the clan's troops, others hand out starting
/// items, gold or flags. In single player that event fires once, for the one player. On a Coop server it fired when the
/// server made its world, before any player existed, and never again: a player's own game makes their character in a
/// campaign it throws away (it loads the server's save next), and the server only adds the finished hero. So every
/// player who joined a running server missed that setup, whatever the host's settings said.
/// </para>
/// <para>
/// So once a new player hero has its clan and party, the server invokes the mods' listeners on the game's
/// OnCharacterCreationIsOver event (each of its phases, in the game's order) inside <see cref="ServerRelay.PlayerScope"/>,
/// so the mod's "the player" (Hero.MainHero, Clan.PlayerClan, MobileParty.MainParty) is that player. The game's own
/// listeners and Coop's are left alone (<see cref="NewPlayerSetupPolicy"/>). A hero that existed when the campaign
/// loaded is never replayed: it made its character before, and rejoining is not making one.
/// </para>
/// </summary>
public static class NewPlayerSetup
{
    private static readonly NewPlayerTracker<Hero> Tracker = new NewPlayerTracker<Hero>();
    private static Campaign? _campaign;
    private static DateTime _next;
    private static HashSet<string>? _skipped;

    /// <summary>Player heroes replayed this server run, for the verification line.</summary>
    internal static int Replayed { get; private set; }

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
            Log.Info($"new player setup: watching for players who make a character on this server ({heroes.Count} heroes existed at load)");
            return;
        }

        var now = DateTime.UtcNow;
        if (now < _next) return;
        _next = now.AddSeconds(1);
        if (!ContainerProvider.TryResolve<IPlayerManager>(out var players)) return;
        foreach (var p in players.Players.ToList())
        {
            if (p.ControllerId == "Server" || PlayerHeroes.HeroFor(p.HeroId) is not { } hero) continue;
            if (!Tracker.TakeNew(hero, hero.IsAlive && hero.Clan != null && hero.PartyBelongedTo != null)) continue;
            Log.Info($"new player setup: {hero.Name} made a character on this server; " + Replay(hero));
        }
    }

    /// <summary>Runs the mods' OnCharacterCreationIsOver listeners as <paramref name="hero"/>; returns what it did.</summary>
    internal static string Replay(Hero hero)
    {
        var events = AccessTools.Property(typeof(Campaign), "CampaignEvents")?.GetValue(Campaign.Current, null);
        var field = events is null ? null : AccessTools.Field(events.GetType(), "_onCharacterCreationIsOverEvent");
        var ev = field?.GetValue(events);
        if (ev is null) return "the game's OnCharacterCreationIsOver event was not found, nothing run";

        var listeners = Listeners(ev, out var skipped);
        if (listeners.Count == 0) return $"no mod listens to character creation ({skipped} game or Coop listener(s) left alone)";

        // v1.5 invokes the event once per phase (0..OnCharacterCreationIsOverEventIndexMax-1); v1.4 once, with no argument.
        var takesIndex = listeners[0].Action.GetType().GetGenericArguments().Length == 1;
        var phases = takesIndex ? PhaseCount() : 1;
        var failed = new List<string>();
        using (new ServerRelay.PlayerScope(hero, hero.PartyBelongedTo))
        {
            for (var i = 0; i < phases; i++)
                foreach (var (owner, action) in listeners)
                {
                    try { action.DynamicInvoke(takesIndex ? new object[] { i } : Array.Empty<object>()); }
                    catch (Exception ex)
                    {
                        var who = owner?.GetType().FullName ?? "?";
                        if (failed.Count < 5) failed.Add($"{who} (phase {i}): {ex.GetBaseException().Message}");
                        Log.Warn($"new player setup: {who} failed for {hero.Name} in phase {i}: {ex.GetBaseException().Message}");
                    }
                }
        }
        Replayed++;
        var owners = string.Join(", ", listeners.Select(l => l.Owner?.GetType().FullName ?? "?").Distinct());
        return $"ran {listeners.Count} mod listener(s) as them over {phases} phase(s): {owners}" +
               (failed.Count > 0 ? $"; {failed.Count} failure(s)" : "") + $"; {skipped} game or Coop listener(s) left alone";
    }

    /// <summary>The mods' listeners on the event, in the order the game calls them.</summary>
    private static List<(object? Owner, Delegate Action)> Listeners(object ev, out int skipped)
    {
        skipped = 0;
        var found = new List<(object?, Delegate)>();
        var skippedFolders = SkippedFolders();
        var rec = AccessTools.Field(ev.GetType(), "_nonSerializedListenerList")?.GetValue(ev);
        while (rec != null)
        {
            var t = rec.GetType();
            var owner = AccessTools.Property(t, "Owner")?.GetValue(rec, null);
            var action = AccessTools.Property(t, "Action")?.GetValue(rec, null) as Delegate;
            if (action != null)
            {
                var location = SafeLocation((owner?.GetType() ?? action.Method.DeclaringType)?.Assembly);
                if (NewPlayerSetupPolicy.IsModListener(location, skippedFolders)) found.Add((owner, action));
                else skipped++;
            }
            rec = AccessTools.Field(t, "Next")?.GetValue(rec);
        }
        return found;
    }

    private static int PhaseCount()
    {
        var max = AccessTools.Field(typeof(CampaignEvents), "OnCharacterCreationIsOverEventIndexMax");
        return max?.IsLiteral == true && max.GetRawConstantValue() is int n && n > 0 ? n : 10;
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
