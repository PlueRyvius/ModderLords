using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace ModderLords.CompatSync.Coop.Fourberie;

/// <summary>
/// A value one thread rebuilds and any thread reads. Each rebuild makes a new value and publishes it with one assignment,
/// so a reader gets the old one or the new one, whole. Nothing may change a value once it is published.
///
/// Free of game and Coop types so the tests compile it in.
/// </summary>
internal sealed class FbSnapshot<T> where T : class
{
    private readonly Func<T> _build;
    private volatile T _now;
    private DateTime _builtAt = DateTime.MinValue;

    public FbSnapshot(T empty, Func<T> build)
    {
        _now = empty;
        _build = build;
    }

    public T Now => _now;

    /// <summary>Game thread only. Rebuilds at most once per <paramref name="age"/>; a build that fails leaves the last value standing.</summary>
    public void Refresh(DateTime now, TimeSpan age)
    {
        if (now - _builtAt < age) return;
        _builtAt = now;
        _now = _build();
    }
}

/// <summary>
/// What Fourberie's models give a bandit party that follows a player: FModelHelperSpeed.CalculateBaseSpeed and
/// FModelPartyTransition, which ask nothing but "is it in _banditsFollowers". FourberieSurfaceTests holds these to the mod.
/// </summary>
internal static class FbFollowerRules
{
    internal const float HordeCallSpeed = 2f;
    internal const float TransitionHours = 1f;

    /// <summary>A copy of every player's follower list (each a _banditsFollowers value, or null for a player without one).</summary>
    internal static HashSet<T> Copy<T>(IEnumerable<object?> lists) where T : class =>
        new HashSet<T>(lists.OfType<IEnumerable>().SelectMany(l => l.OfType<T>()));

    internal static float SpeedBonus(bool atSea) => atSea ? 0f : HordeCallSpeed;
}
