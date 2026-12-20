using System;
using System.Collections.Generic;

namespace ModderLords.CompatSync.Coop;

/// <summary>
/// The rules behind <see cref="NewPlayerSetup"/>, free of game types so the tests can check them: which assemblies are
/// a mod's, which player heroes are new to this server run, and which players just came online.
/// </summary>
public static class NewPlayerSetupPolicy
{
    /// <summary>The contract class a mod offers: a public static class of this name, in any namespace.</summary>
    public const string ContractClass = "CoopPlayerSetup";

    /// <summary>Called once for each player hero made after the server loaded its campaign.</summary>
    public const string NewPlayerMethod = "NewPlayer";

    /// <summary>Called each time a player comes online with their hero, a rejoin included.</summary>
    public const string PlayerJoinedMethod = "PlayerJoined";

    /// <summary>
    /// Module folders that are never a mod's: the game's own modules, Coop, the dedicated server, and the libraries
    /// every mod uses. The game adds every module it marks official at run time.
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

    /// <summary>True when an assembly loaded from <paramref name="assemblyLocation"/> belongs to a mod.</summary>
    public static bool IsModAssembly(string? assemblyLocation, ICollection<string> skippedFolders)
    {
        var folder = ModuleFolder(assemblyLocation);
        if (folder is null) return false;
        foreach (var skipped in skippedFolders)
            if (folder.Equals(skipped, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}

/// <summary>
/// Which player heroes are new, once each, and which came online since the last look. A hero that existed when the
/// campaign loaded made its character in an earlier server run (or is a single-player hero someone took over), so it
/// is never new; a hero that appears later is, once it is <c>ready</c> (Coop gives a joining player's hero its clan
/// and party a moment after adding it).
/// </summary>
public sealed class NewPlayerTracker<THero> where THero : class
{
    private readonly HashSet<THero> _atLoad = new HashSet<THero>(ReferenceComparer.Instance);
    private readonly HashSet<THero> _handled = new HashSet<THero>(ReferenceComparer.Instance);
    private HashSet<THero> _online = new HashSet<THero>(ReferenceComparer.Instance);

    /// <summary>The heroes in the world when the campaign finished loading. Forgets everything from a previous campaign.</summary>
    public void Loaded(IEnumerable<THero> heroes)
    {
        _atLoad.Clear();
        _handled.Clear();
        _online = new HashSet<THero>(ReferenceComparer.Instance);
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

    /// <summary>
    /// The heroes in <paramref name="onlineNow"/> (online players' heroes that are ready) that were not online at the
    /// last call: players who joined since. A hero that goes offline and comes back is returned again.
    /// </summary>
    public List<THero> Joined(IEnumerable<THero> onlineNow)
    {
        var now = new HashSet<THero>(onlineNow, ReferenceComparer.Instance);
        var joined = new List<THero>();
        foreach (var h in now)
            if (!_online.Contains(h)) joined.Add(h);
        _online = now;
        return joined;
    }

    private sealed class ReferenceComparer : IEqualityComparer<THero>
    {
        public static readonly ReferenceComparer Instance = new ReferenceComparer();
        public bool Equals(THero? x, THero? y) => ReferenceEquals(x, y);
        public int GetHashCode(THero obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
