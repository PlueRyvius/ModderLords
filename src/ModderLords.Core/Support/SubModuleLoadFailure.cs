using System.Text.RegularExpressions;

namespace ModderLords.Core.Support;

/// <summary>
/// The engine's own word for a mod that threw while it was loading, from <c>rgl_log_&lt;pid&gt;.txt</c>:
/// <c>[17:02:54.594] OnSubModuleLoad failed for Name (Some.dll): SomeException: message</c>. The engine writes it and
/// ends at once, and a dedicated server prints none of it to the console, so the log is the only place that names the mod.
/// </summary>
/// <param name="SubModule">The submodule's name in the manifest. Not always telling: every mod loaded through BUTR's
/// loader is called "Bannerlord Module Loader".</param>
/// <param name="Dll">The submodule's DLL file name, which says whose it is.</param>
/// <param name="ExceptionType">As the engine writes it: no namespace.</param>
/// <param name="Message">The exception's message. May hold paths: for this PC only, never for a report.</param>
public sealed partial record SubModuleLoadFailure(string SubModule, string Dll, string ExceptionType, string Message)
{
    // BUTR's loader ships renamed per mod: Bannerlord.ModuleLoader.<the mod's own DLL name>.dll.
    private const string LoaderPrefix = "Bannerlord.ModuleLoader.";

    /// <summary>The failure in one log line, or null when the line is about something else.</summary>
    public static SubModuleLoadFailure? Parse(string line)
    {
        if (!line.Contains("OnSubModuleLoad failed for ", StringComparison.Ordinal)) return null;
        var m = LineRx().Match(line.TrimEnd());
        return m.Success
            ? new SubModuleLoadFailure(m.Groups["name"].Value.Trim(), m.Groups["dll"].Value.Trim(), m.Groups["type"].Value, m.Groups["msg"].Value.Trim())
            : null;
    }

    /// <summary>
    /// The last failure in the log engine process <paramref name="pid"/> wrote, or null when it has none or cannot be
    /// read. A log not written since <paramref name="startedAt"/> is an older process's that had the same id.
    /// </summary>
    public static SubModuleLoadFailure? FromEngineLog(string logsDir, int pid, DateTimeOffset startedAt)
    {
        try
        {
            var path = Path.Combine(logsDir, $"rgl_log_{pid}.txt");
            if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < startedAt.UtcDateTime - TimeSpan.FromSeconds(2)) return null;
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            SubModuleLoadFailure? last = null;
            while (reader.ReadLine() is { } line) last = Parse(line) ?? last;
            return last;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The id of the module that ships <see cref="Dll"/>, by the DLL names each module's manifest lists; else the
    /// module named like the DLL. Null when none fits, or when several do and none is named like it.
    /// </summary>
    public string? Owner(IEnumerable<(string Id, IEnumerable<string> DllNames)> modules)
    {
        var all = modules.ToList();
        var name = WithoutExtension(Dll);
        var own = name.StartsWith(LoaderPrefix, StringComparison.OrdinalIgnoreCase) ? name[LoaderPrefix.Length..] : name;
        List<string> Listing(string dll) => all
            .Where(m => m.DllNames.Any(d => WithoutExtension(d).Equals(dll, StringComparison.OrdinalIgnoreCase)))
            .Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var owners = Listing(name);
        if (owners.Count == 0) owners = Listing(own);
        if (owners.Count == 1) return owners[0];
        return (owners.Count > 0 ? owners : all.Select(m => m.Id)).FirstOrDefault(id => id.Equals(own, StringComparison.OrdinalIgnoreCase));
    }

    // Not Path.GetFileNameWithoutExtension alone: a name given without ".dll" would lose its last dotted part.
    private static string WithoutExtension(string dll)
    {
        var name = Path.GetFileName(dll.Trim());
        return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    [GeneratedRegex(@"^(?:\[[\d:.]+\]\s*)?OnSubModuleLoad failed for (?<name>.*?)\s*\((?<dll>[^()]+\.dll)\):\s*(?<type>[A-Za-z_][\w.`+]*)(?::\s*(?<msg>.*))?$", RegexOptions.IgnoreCase)]
    private static partial Regex LineRx();
}
