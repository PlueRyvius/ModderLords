using System.Text.RegularExpressions;
using ModderLords.Core.Launch;
using ModderLords.Core.Profiles;

namespace ModderLords.Core.Testing;

/// <summary>What each lane of <c>test-lanes</c> runs, and the data folder it runs from.</summary>
public static partial class TestLanePlan
{
    /// <summary>Two have been run side by side; each server and game pair takes about 5 GB of memory.</summary>
    public const int MaxLanes = 4;

    [GeneratedRegex("\"([^\"]*)\"|(\\S+)")]
    private static partial Regex Words();

    /// <summary>
    /// The lanes file: one lane's <c>test</c> arguments per line; empty lines and lines starting with # are skipped.
    /// Returns what is wrong with it, or null.
    /// </summary>
    public static string? Parse(IEnumerable<string> lines, out IReadOnlyList<IReadOnlyList<string>> lanes)
    {
        var read = lines.Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#')
            .Select(l => (IReadOnlyList<string>)Words().Matches(l).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Value).ToList()).ToList();
        lanes = read;
        if (read.Count == 0) return "no lanes: write one lane's test arguments per line";
        if (read.Count > MaxLanes) return $"{read.Count} lanes; the most is {MaxLanes}";
        for (var i = 0; i < read.Count; i++)
        {
            bool Has(string option) => read[i].Contains(option, StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(Value(read[i], "--profile"))) return $"lane {i + 1} needs --profile NAME";
            if (Has("--single-player")) return $"lane {i + 1}: lanes are for Coop runs; single-player runs share the game's own saves";
            if (Has("--keep-client") || Has("--keep-server")) return $"lane {i + 1}: --keep-client and --keep-server would keep the lanes from ending";
        }
        return null;
    }

    /// <summary>The value given for an option, or null.</summary>
    public static string? Value(IReadOnlyList<string> args, string option)
    {
        for (var i = 0; i + 1 < args.Count; i++)
            if (args[i].Equals(option, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }

    /// <summary>
    /// Copies what a run reads from ModderLords' data folder into a lane's: the profile, the records beside it, and the
    /// test worlds. A world the lane made itself since is newer and stays.
    /// </summary>
    public static void Prepare(string mainRoot, string laneRoot, string profile)
    {
        Directory.CreateDirectory(laneRoot);
        void Copy(string file, string folder, bool onlyNewer = false)
        {
            var to = Path.Combine(laneRoot, folder, Path.GetFileName(file));
            if (onlyNewer && File.Exists(to) && File.GetLastWriteTimeUtc(to) >= File.GetLastWriteTimeUtc(file)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to, overwrite: true);
        }
        IEnumerable<string> Files(string folder, string pattern) =>
            Directory.Exists(Path.Combine(mainRoot, folder)) ? Directory.EnumerateFiles(Path.Combine(mainRoot, folder), pattern) : [];

        var name = ProfileStore.Safe(profile);
        foreach (var file in Files("", "*.json")) Copy(file, "");
        foreach (var file in Files("profiles", name + ".*")) Copy(file, "profiles");
        foreach (var file in Files("cache", name + ".*")) Copy(file, "cache");
        foreach (var file in Files("test-worlds", "*")) Copy(file, "test-worlds", onlyNewer: true);
    }
}
