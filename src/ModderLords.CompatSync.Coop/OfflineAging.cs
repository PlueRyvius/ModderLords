using System;
using System.Collections.Generic;
using System.Linq;
using GameInterface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using ModderLords.CompatSync;
using TaleWorlds.CampaignSystem;

namespace ModderLords.CompatSync.Coop;

/// <summary>Whose age <see cref="ModderLordsSettings.OfflineAging"/> holds while a player is offline.</summary>
public enum OfflineAgingScope
{
    /// <summary>Everyone ages as usual.</summary>
    Off,
    /// <summary>The player's own hero.</summary>
    Self,
    /// <summary>The player's hero, their spouse and their children.</summary>
    Family,
    /// <summary>The player's hero and every hero in their party (companions, family riding with them).</summary>
    Party,
    /// <summary>The player's hero and every hero of their clan (family, companions, other clan members).</summary>
    Clan,
}

/// <summary>
/// Server only: <see cref="ModderLordsSettings.OfflineAging"/>. A hero's age is not stored; the game works it out from
/// the birthday (<c>Hero.Age</c> is now minus <c>BirthDay</c>), so every hour the campaign runs ages everyone. While a
/// player is offline this moves the birthday of the heroes in the chosen scope forward by the time that passed, so
/// their age stands still. It uses the game's own <c>Hero.SetBirthDay</c>, which Coop sends to every player, and the
/// birthday the game already saves: nothing else is saved, and without this module the heroes simply age again.
/// <para>A hero someone online would also hold (two players in one clan, one of them online) keeps aging. Each hero's
/// shift is collected and applied once a game day, and at once when the hero stops being held (the player is back),
/// so a returning player gets every hour back. A server restart loses at most the part of a day not yet applied.</para>
/// </summary>
public static class OfflineAging
{
    private static readonly Dictionary<Hero, double> Pending = new Dictionary<Hero, double>();
    private static Campaign? _campaign;
    private static CampaignTime _last;
    private static int _shifted;
    private static double _shiftedDays;

    /// <summary>From the adapter tick; the server only.</summary>
    public static void Tick()
    {
        try { if (Common.ModInformation.IsClient) return; } catch { return; }
        var campaign = Campaign.Current;
        if (campaign is null) { Reset(null); return; }
        var now = CampaignTime.Now;
        if (!ReferenceEquals(campaign, _campaign)) { Reset(campaign); _last = now; return; }
        var elapsed = (now - _last).ToDays;
        _last = now;
        if (elapsed < 0) elapsed = 0;

        var scope = ModderLordsSettings.OfflineAging;
        var held = scope == OfflineAgingScope.Off || CampaignOptions.IsLifeDeathCycleDisabled
            ? new HashSet<Hero>()
            : HeldHeroes(scope, out _);

        // A hero no longer held (the player is back, or the scope changed) gets what is still owed at once.
        foreach (var hero in Pending.Keys.Where(h => !held.Contains(h)).ToList())
        {
            Shift(hero, Pending[hero]);
            Pending.Remove(hero);
        }
        foreach (var hero in held)
        {
            Pending.TryGetValue(hero, out var days);
            days += elapsed;
            if (days >= 1) { Shift(hero, days); days = 0; }
            Pending[hero] = days;
        }
        if (_shifted > 0)
        {
            Log.Info($"offline aging ({scope}): held the age of {_shifted} hero(es), {_shiftedDays:F1} day(s) in all");
            _shifted = 0;
            _shiftedDays = 0;
        }
    }

    /// <summary>
    /// The heroes whose age is held now: those in an offline player's scope, less those in an online player's.
    /// <paramref name="offlinePlayers"/> counts the players offline.
    /// </summary>
    public static HashSet<Hero> HeldHeroes(OfflineAgingScope scope, out int offlinePlayers)
    {
        var offline = new HashSet<Hero>();
        var online = new HashSet<Hero>();
        offlinePlayers = 0;
        if (!ContainerProvider.TryResolve<IPlayerManager>(out var players) || !ContainerProvider.TryResolve<IObjectManager>(out var objects))
            return offline;
        foreach (var p in players.Players.ToList())
        {
            if (!objects.TryGetObject<Hero>(p.HeroId, out var hero) || hero is null) continue;
            var isOnline = players.TryGetPeer(p.ControllerId, out var peer) && peer is not null && players.IsConnected(p);
            if (!isOnline) offlinePlayers++;
            foreach (var h in InScope(hero, scope)) (isOnline ? online : offline).Add(h);
        }
        offline.ExceptWith(online);
        return offline;
    }

    /// <summary>The living heroes a player's hero brings under <paramref name="scope"/>, the hero included.</summary>
    public static IEnumerable<Hero> InScope(Hero hero, OfflineAgingScope scope)
    {
        var heroes = new HashSet<Hero> { hero };
        switch (scope)
        {
            case OfflineAgingScope.Family:
                if (hero.Spouse is { } spouse) heroes.Add(spouse);
                foreach (var child in hero.Children) heroes.Add(child);
                break;
            case OfflineAgingScope.Party:
                if (hero.PartyBelongedTo?.MemberRoster is { } roster)
                    foreach (var element in roster.GetTroopRoster())
                        if (element.Character?.HeroObject is { } member) heroes.Add(member);
                break;
            case OfflineAgingScope.Clan:
                if (hero.Clan is { } clan)
                {
                    foreach (var h in clan.Heroes) heroes.Add(h);
                    foreach (var h in clan.Companions) heroes.Add(h);
                }
                break;
        }
        return heroes.Where(h => h.IsAlive);
    }

    private static void Shift(Hero hero, double days)
    {
        if (days <= 0 || !hero.IsAlive || CampaignOptions.IsLifeDeathCycleDisabled) return;
        // SetBirthDay is the game's own setter: Coop sends the new birthday (and default age) to every player.
        hero.SetBirthDay(hero.BirthDay + CampaignTime.Days((float)days));
        _shifted++;
        _shiftedDays += days;
    }

    private static void Reset(Campaign? campaign)
    {
        Pending.Clear();
        _campaign = campaign;
        _shifted = 0;
        _shiftedDays = 0;
    }
}
