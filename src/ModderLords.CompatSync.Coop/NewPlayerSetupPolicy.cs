using System;
using System.Collections.Generic;

namespace ModderLords.CompatSync.Coop;

/// <summary>
/// The rules behind <see cref="NewPlayerSetup"/>, free of game types so the tests can check them: whose
/// character-creation listeners are a mod's, and which player heroes are new to this server run.
/// </summary>
public static class NewPlayerSetupPolicy
{
    /// <summary>
    /// Module folders whose listeners are never replayed: the game's own modules (Coop already sets up a joining
    /// player's hero for what the game itself does), Coop, the dedicated server, and the libraries every mod uses.
    /// The game adds every module it marks official at run time.
    /// </summary>
    public static readonly string[] SkippedModules =
    {
        "Native", "SandBox", "SandBoxCore", "StoryMode", "CustomBattle", "Multiplayer", "BirthAndDeath", "NavalDLC",
        "Coop", "CoopNightly", "DedicatedServer.Windows", "DedicatedServer.Linux",
        "Bannerlord.Harmony", "Bannerlord.ButterLib", "Bannerlord.UIExtenderEx", "Bannerlord.MBOptionScreen",
    };

    /// <summary>
    /// The module folder an assembly was loaded from (<c>...\Modules\&lt;folder&gt;\bin\...</c>), or null when it was not
    /// loaded from a module: the game's own bin folder, or an assembly made in memory. Either slash, so a Linux
    /// server's paths read the same.
    /// </summary>
    public static string? ModuleFolder(string? assemblyLocation)
    {
        if (string.IsNullOrEmpty(assemblyLocation)) return null;
        var parts = assemblyLocation!.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        for (var i = parts.Length - 2; i >= 0; i--)
            if (parts[i].Equals("Modules", StringComparison.OrdinalIgnoreCase)) return parts[i + 1];
        return null;
    }

    /// <summary>True when a listener whose owner's assembly was loaded from <paramref name="assemblyLocation"/> is a mod's.</summary>
    public static bool IsModListener(string? assemblyLocation, ICollection<string> skippedFolders)
    {
        var folder = ModuleFolder(assemblyLocation);
        if (folder is null) return false;
        foreach (var skipped in skippedFolders)
            if (folder.Equals(skipped, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}

/// <summary>
/// Which player heroes get the replay, once each. A hero that existed when the campaign loaded made its character in
/// an earlier server run (or is a single-player hero someone took over), so it is never new; a hero that appears later
/// is. It is replayed once it has a clan and a party, which Coop gives a joining player's hero a moment after adding it.
/// </summary>
public sealed class NewPlayerTracker<THero> where THero : class
{
    private readonly HashSet<THero> _atLoad = new HashSet<THero>(ReferenceComparer.Instance);
    private readonly HashSet<THero> _handled = new HashSet<THero>(ReferenceComparer.Instance);

    /// <summary>The heroes in the world when the campaign finished loading. Forgets everything from a previous campaign.</summary>
    public void Loaded(IEnumerable<THero> heroes)
    {
        _atLoad.Clear();
        _handled.Clear();
        foreach (var h in heroes) _atLoad.Add(h);
    }

    public int AtLoad => _atLoad.Count;

    /// <summary>True exactly once for a player hero made after load that is <paramref name="ready"/>; false otherwise.</summary>
    public bool TakeNew(THero hero, bool ready)
    {
        if (_atLoad.Contains(hero) || _handled.Contains(hero) || !ready) return false;
        _handled.Add(hero);
        return true;
    }

    private sealed class ReferenceComparer : IEqualityComparer<THero>
    {
        public static readonly ReferenceComparer Instance = new ReferenceComparer();
        public bool Equals(THero? x, THero? y) => ReferenceEquals(x, y);
        public int GetHashCode(THero obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
