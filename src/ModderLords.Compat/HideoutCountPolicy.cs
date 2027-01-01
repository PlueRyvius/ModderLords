using System;
using System.Collections.Generic;

namespace ModderLords.Compat;

/// <summary>
/// The decisions of <see cref="HideoutCountGuard"/>. Kept free of TaleWorlds types so the test project can compile it in.
/// </summary>
internal sealed class HideoutCountPolicy
{
    public const int MaxLogged = 100;

    private readonly HashSet<string> _logged = new HashSet<string>(StringComparer.Ordinal);
    private readonly object _lock = new object();

    /// <summary>
    /// Ours only when the party had no hideout before, which the game's own code throws on. Never when another prefix
    /// already skipped the original: that mod chose not to count the party.
    /// </summary>
    public static bool ShouldHandle(bool runOriginal, object? oldHideout) => runOriginal && oldHideout is null;

    /// <summary>
    /// Moves one party's count from its old home to its new one. An unknown old home is left alone, and with no new
    /// home nothing has moved.
    /// </summary>
    public static void Move<T>(IDictionary<T, int> counts, T? from, T? to) where T : class
    {
        if (to is null) return;
        if (from is not null)
        {
            counts.TryGetValue(from, out var old);
            counts[from] = old - 1;
        }
        counts.TryGetValue(to, out var current);
        counts[to] = current + 1;
    }

    /// <summary>True the first time a party is seen, up to <see cref="MaxLogged"/> parties per run.</summary>
    public bool ShouldLog(string partyId)
    {
        lock (_lock) return _logged.Count < MaxLogged && _logged.Add(partyId);
    }
}
