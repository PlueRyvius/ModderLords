using System;
using System.Collections.Generic;
using System.Linq;

namespace ModderLords.CompatSync.Coop;

/// <summary>
/// The rules behind <see cref="NewPlayerSetup"/>, free of game types so the tests can check them: which assemblies are
/// a mod's, and how a mod's step id is formed.
/// </summary>
public static class NewPlayerSetupPolicy
{
    /// <summary>The contract class a mod offers: a public static class of this name, in any namespace.</summary>
    public const string ContractClass = "CoopPlayerSetup";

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

    /// <summary>A step's id in the log and the ledger: the mod's module folder and the step's own name.</summary>
    public static string StepId(string module, string step) => module + "/" + step;

    /// <summary>
    /// The step names a mod listed, cleaned: blanks and repeats dropped, and names with a '/' or a tab (which would
    /// break the step id or the ledger line) refused into <paramref name="refused"/>.
    /// </summary>
    public static List<string> CleanSteps(IEnumerable<string?>? names, List<string> refused)
    {
        var kept = new List<string>();
        foreach (var raw in names ?? Enumerable.Empty<string?>())
        {
            var n = raw?.Trim();
            if (string.IsNullOrEmpty(n)) continue;
            if (n!.IndexOf('/') >= 0 || n.IndexOf('\t') >= 0) { refused.Add(n); continue; }
            if (!kept.Contains(n, StringComparer.Ordinal)) kept.Add(n);
        }
        return kept;
    }
}

/// <summary>
/// Which player heroes are new: a hero that existed when the campaign loaded made its character in an earlier server
/// run (or is a single-player hero someone took over), so it is never new; a hero that appears later is.
/// </summary>
public sealed class NewPlayerTracker<THero> where THero : class
{
    private readonly HashSet<THero> _atLoad = new HashSet<THero>(ReferenceComparer.Instance);

    /// <summary>The heroes in the world when the campaign finished loading. Forgets a previous campaign's.</summary>
    public void Loaded(IEnumerable<THero> heroes)
    {
        _atLoad.Clear();
        foreach (var h in heroes) _atLoad.Add(h);
    }

    public int AtLoad => _atLoad.Count;

    public bool IsNew(THero hero) => !_atLoad.Contains(hero);

    private sealed class ReferenceComparer : IEqualityComparer<THero>
    {
        public static readonly ReferenceComparer Instance = new ReferenceComparer();
        public bool Equals(THero? x, THero? y) => ReferenceEquals(x, y);
        public int GetHashCode(THero obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}

/// <summary>
/// Which steps have run for which hero in one campaign, kept in a file beside it so a rejoin, a reload or a restarted
/// server never runs a step twice for the same hero. One line per run, tab-separated: step id, hero id, clan id, the
/// campaign time it ran at (whole seconds), and when (UTC).
/// <para>
/// A run recorded at a campaign time later than the world just loaded is forgotten: that world was saved before the
/// run (a host went back to an older save, or a test started from a fresh copy of one), so it never had that setup.
/// </para>
/// </summary>
public sealed class StepLedger
{
    private readonly HashSet<string> _done = new HashSet<string>(StringComparer.Ordinal);
    private readonly List<string> _lines = new List<string>();

    /// <summary>The ledger's lines, minus runs after <paramref name="nowTime"/> (counted in <paramref name="forgotten"/>).</summary>
    public static StepLedger Parse(IEnumerable<string> lines, long nowTime, out int forgotten)
    {
        forgotten = 0;
        var ledger = new StepLedger();
        foreach (var line in lines)
        {
            var parts = line.Split('\t');
            if (parts.Length < 4 || parts[0].Length == 0 || parts[1].Length == 0 || !long.TryParse(parts[3], out var time)) continue;
            if (time > nowTime) { forgotten++; continue; }
            if (ledger._done.Add(Key(parts[0], parts[1]))) ledger._lines.Add(line);
        }
        return ledger;
    }

    public bool HasRun(string stepId, string heroId) => _done.Contains(Key(stepId, heroId));

    /// <summary>Records a run; false when it was already recorded.</summary>
    public bool Mark(string stepId, string heroId, string clanId, long campaignTime, DateTime utc)
    {
        if (!_done.Add(Key(stepId, heroId))) return false;
        _lines.Add(string.Join("\t", stepId, heroId, clanId, campaignTime.ToString(System.Globalization.CultureInfo.InvariantCulture),
            utc.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));
        return true;
    }

    public int Count => _lines.Count;

    public IReadOnlyList<string> Lines => _lines;

    private static string Key(string stepId, string heroId) => stepId + "\t" + heroId;
}
