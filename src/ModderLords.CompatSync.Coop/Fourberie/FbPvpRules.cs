using System;
using System.Collections.Generic;
using System.Linq;

namespace ModderLords.CompatSync.Coop.Fourberie;

/// <summary>
/// The host's choices for Fourberie in co-op, shown in the Mod settings tab (<see cref="StaticSettingsSource.Own"/>). Only
/// the server's own values decide anything; the copy Settings sync puts on a player's PC is never read.
/// </summary>
public static class FourberieCoopSettings
{
    /// <summary>
    /// Players may act against each other through Fourberie. Off: the server refuses it when the target is another
    /// player, or their clan, party, settlement, workshop, alley or bandit followers (<see cref="FbPvp"/>).
    /// </summary>
    public static bool PlayersMayActAgainstEachOther { get; set; }
}

/// <summary>The rule behind <see cref="FbPvp"/>, by id only, so it can be tested without a game.</summary>
internal static class FbPvpRules
{
    /// <summary>
    /// Whether a target belongs to a player other than the one acting: it is another player's hero, or its clan is
    /// another player's and not the acting player's too (two players may share a clan).
    /// </summary>
    internal static bool IsAnotherPlayers(string? actorHero, string? actorClan, string? targetHero, string? targetClan,
        IEnumerable<(string Hero, string? Clan)> players)
    {
        if (targetHero != null && targetHero == actorHero) return false;
        foreach (var (hero, clan) in players)
        {
            if (hero == actorHero) continue;
            if (targetHero != null && hero == targetHero) return true;
            if (targetClan != null && targetClan != actorClan && clan == targetClan) return true;
        }
        return false;
    }

    private const int Bribe = 4, Locate = 7;

    /// <summary>
    /// True while a scheme in this slot (7 or 8) is under way and would harm its victim. Fourberie keeps the kind under
    /// the slot, and under ten times the slot plus 1 to 3 once its outcome is drawn. Bribing and locating harm nobody.
    /// A scheme whose kind cannot be read counts as harmful.
    /// </summary>
    internal static bool IsHarmfulSchemeUnderWay(IDictionary<int, int> crimeValues, int slot) =>
        crimeValues.ContainsKey(slot * 100 + 40) && IsHarmfulScheme(crimeValues, slot);

    internal static bool IsHarmfulScheme(IDictionary<int, int> crimeValues, int slot)
    {
        foreach (var key in new[] { slot * 10 + 1, slot * 10 + 2, slot * 10 + 3, slot })
            if (crimeValues.TryGetValue(key, out var kind)) return kind != Bribe && kind != Locate;
        return true;
    }

    /// <summary>
    /// A gold transfer's arguments (giver hero and party, recipient hero and party, amount) with a positive amount: the
    /// game writes a settlement paying a hero as the hero giving the settlement a negative amount, and then the giver is
    /// the one who pays nothing.
    /// </summary>
    internal static object?[] PaidForward(object?[] gold)
    {
        if (gold.Length < 5 || gold[4] is not int amount || amount >= 0 || amount == int.MinValue) return gold;
        var forward = (object?[])gold.Clone();
        (forward[0], forward[1], forward[2], forward[3], forward[4]) = (gold[2], gold[3], gold[0], gold[1], -amount);
        return forward;
    }

    /// <summary>Within a tenth of the price: a town's numbers can differ a little between a player's PC and the server.</summary>
    internal static bool IsAbout(int paid, int price) => price > 0 && Math.Abs((long)paid - price) * 10 <= price;

    /// <summary>Takes the parties another player already leads out of a player's list; returns how many went.</summary>
    internal static int RemoveTaken<T>(ICollection<T> mine, IEnumerable<T> others)
    {
        var taken = mine.Intersect(others).ToList();
        foreach (var party in taken) mine.Remove(party);
        return taken.Count;
    }
}

/// <summary>One refused action often arrives as several changes: the same line to the same player is said once per few seconds.</summary>
internal sealed class FbPvpNotices
{
    internal static readonly TimeSpan Quiet = TimeSpan.FromSeconds(10);
    private readonly Dictionary<string, DateTime> _said = new Dictionary<string, DateTime>(StringComparer.Ordinal);

    internal bool ShouldSay(string player, string text, DateTime now)
    {
        foreach (var old in _said.Where(p => now - p.Value >= Quiet).Select(p => p.Key).ToList()) _said.Remove(old);
        var key = player + "|" + text;
        if (_said.ContainsKey(key)) return false;
        _said[key] = now;
        return true;
    }
}
