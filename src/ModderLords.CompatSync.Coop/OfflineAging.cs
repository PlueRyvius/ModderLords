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
/// <para>A player's own hero follows only that player's connection: marriage to, or a clan shared with, a player who is
/// online changes nothing for it. The relatives and clan members a scope adds are never players' heroes. They keep
/// aging while an online player's scope also takes them in, and while they are active on the map without their player
/// (<see cref="IsActiveElsewhere"/>).</para>
/// <para>Each hero's shift is collected and applied once a game day, before every save, and at once when the hero stops
/// being held (the player is back), so neither a returning player nor a server restart loses an hour.</para>
/// </summary>
public static class OfflineAging
{
    private static readonly Dictionary<Hero, double> Pending = new Dictionary<Hero, double>();
    private static Campaign? _campaign;
    private static CampaignTime _last;
    private static int _shifted;
    private static double _shiftedDays;
    private static readonly object Listener = new object();

    /// <summary>From the adapter tick; the server only.</summary>
    public static void Tick()
    {
        try { if (Common.ModInformation.IsClient) return; } catch { return; }
        var campaign = Campaign.Current;
        if (campaign is null) { Reset(null); return; }
        var now = CampaignTime.Now;
        if (!ReferenceEquals(campaign, _campaign)) { Reset(campaign); _last = now; SettleBeforeSaves(); return; }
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
    /// The heroes whose age is held now: every offline player's own hero, and the others in their scope who are in no
    /// online player's scope and not active on the map without them.
    /// <paramref name="offlinePlayers"/> counts the players offline.
    /// </summary>
    public static HashSet<Hero> HeldHeroes(OfflineAgingScope scope, out int offlinePlayers)
    {
        var held = new HashSet<Hero>();
        offlinePlayers = 0;
        if (!ContainerProvider.TryResolve<IPlayerManager>(out var players) || !ContainerProvider.TryResolve<IObjectManager>(out var objects))
            return held;
        var isOnlineByHero = new Dictionary<Hero, bool>();
        foreach (var p in players.Players.ToList())
        {
            if (!objects.TryGetObject<Hero>(p.HeroId, out var hero) || hero is null) continue;
            isOnlineByHero[hero] = players.TryGetPeer(p.ControllerId, out var peer) && peer is not null && players.IsConnected(p);
        }

        var withOnline = new HashSet<Hero>();
        foreach (var pair in isOnlineByHero)
        {
            if (!pair.Value) offlinePlayers++;
            foreach (var h in InScope(pair.Key, scope))
            {
                if (isOnlineByHero.ContainsKey(h)) continue; // another player's hero, or this one: see below
                if (pair.Value) withOnline.Add(h);
                else if (!IsActiveElsewhere(h, pair.Key)) held.Add(h);
            }
        }
        held.ExceptWith(withOnline);
        foreach (var pair in isOnlineByHero)
            if (!pair.Value && pair.Key.IsAlive) held.Add(pair.Key);
        return held;
    }

    /// <summary>
    /// Whether a hero is doing something on the map without the offline player: governing a fief, or leading or riding
    /// with a party other than the player's own. Coop takes the player's party off the map while they are away, so the
    /// heroes in it are not active; anyone who is ages as usual, or they would serve their clan without growing old.
    /// </summary>
    public static bool IsActiveElsewhere(Hero hero, Hero player) =>
        hero.GovernorOf != null || (hero.PartyBelongedTo is { } party && party != player.PartyBelongedTo);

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

    /// <summary>Applies what is still owed before each save: only the birthday is saved, not <see cref="Pending"/>.</summary>
    private static void SettleBeforeSaves()
    {
        try
        {
            CampaignEvents.OnBeforeSaveEvent.AddNonSerializedListener(Listener, () =>
            {
                foreach (var hero in Pending.Keys.ToList())
                {
                    Shift(hero, Pending[hero]);
                    Pending[hero] = 0;
                }
            });
        }
        catch (Exception ex) { Log.Warn("offline aging: cannot listen for saves, so a restart can lose part of a day: " + ex.GetBaseException().Message); }
    }

    private static void Reset(Campaign? campaign)
    {
        Pending.Clear();
        _campaign = campaign;
        _shifted = 0;
        _shiftedDays = 0;
    }
}
