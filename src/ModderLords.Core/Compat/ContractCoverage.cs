using ModderLords.Analysis;
using ModderLords.Core.Modules;

namespace ModderLords.Core.Compat;

/// <summary>
/// What the shipped operation contracts (<see cref="CompatibilityPlanner.BundledContracts"/>) say about one mod, in
/// words a host can act on: where its Coop support comes from, whether that provider is installed, and whether a file
/// the contract is pinned to differs from the copy on this PC.
///
/// A summary, not the launch decision. The launch still runs <see cref="CompatibilityPlanner.Build"/> on the full
/// inputs; this reads only the files the contracts name, so the Mods tab can show it for every mod.
/// </summary>
public static class ContractCoverage
{
    /// <summary>Read once: the Mods tab asks for every row.</summary>
    private static readonly Lazy<IReadOnlyList<OperationContract>> Bundled = new(() => CompatibilityPlanner.BundledContracts());

    /// <summary>One line per contract for <paramref name="mod"/>; empty for a mod no contract covers.</summary>
    /// <param name="installed">The installed copy of a module by id, or null when it is not on this PC.</param>
    public static IReadOnlyList<string> Describe(DiscoveredModule mod, Func<string, DiscoveredModule?> installed,
        IEnumerable<OperationContract>? contracts = null)
    {
        var lines = new List<string>();
        foreach (var c in (contracts ?? Bundled.Value).Where(c => c.Module.Equals(mod.Id, StringComparison.OrdinalIgnoreCase)))
        {
            var external = c.Provider != "ModderLords";
            var provider = external ? installed(c.Provider) : null;
            var differs = DifferingModules(c, mod, installed);

            var text = c.Operation + ": " + (c.Suppressed
                    ? $"{c.Provider} turns this feature off under Coop"
                    : external
                        ? $"Coop support comes from {c.Provider}"
                        : c is { OfflineValidated: true, RuntimeValidated: true }
                            ? "Coop support built into ModderLords"
                            : "Coop support in ModderLords, still being tested and not active");
            if (external && provider is null) text += $" ({c.Provider} is not installed)";
            text += ".";
            if (differs.Count > 0)
                text += " It was made for another version of " + string.Join(" and ", differs) + ", so it may not apply to yours.";
            lines.Add(text);
        }
        return lines;
    }

    /// <summary>The modules whose strictly pinned files are missing or differ on this PC. Unpinned files are not checked.</summary>
    private static List<string> DifferingModules(OperationContract c, DiscoveredModule mod, Func<string, DiscoveredModule?> installed)
    {
        var differs = new List<string>();
        foreach (var group in c.Requires.Where(r => r.Strict).GroupBy(r => r.Module, StringComparer.OrdinalIgnoreCase))
        {
            var module = group.Key.Equals(mod.Id, StringComparison.OrdinalIgnoreCase) ? mod : installed(group.Key);
            if (module is null) continue; // a provider that is not installed is said once, above
            if (group.Any(r => !Matches(module, r))) differs.Add(module.Id);
        }
        return differs;
    }

    private static bool Matches(DiscoveredModule module, RequiredFingerprint r)
    {
        try
        {
            var path = FileFor(module, r);
            return path is not null && AnalysisJson.FileHash(path).Equals(r.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Where the analyzer would read the file: the side's bin (the client bin when a mod ships no server bin), or its
    /// Adapters folder, or, for a file with no side, the mod folder.
    /// </summary>
    private static string? FileFor(DiscoveredModule module, RequiredFingerprint r)
    {
        if (r.Side is null)
        {
            var p = Path.Combine(module.FolderPath, r.Name.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(p) ? p : null;
        }
        var bins = r.Side == ExecutionSide.Server ? new[] { module.ServerBin, module.ClientBin } : new[] { module.ClientBin };
        foreach (var bin in bins)
            foreach (var p in new[] { Path.Combine(bin, r.Name), Path.Combine(bin, "Adapters", r.Name) })
                if (File.Exists(p)) return p;
        return null;
    }
}
