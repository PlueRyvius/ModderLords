using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModderLords.Coop.Linux;

/// <summary>One file of the Coop package and where it goes in the Linux server, relative to the server root.</summary>
public sealed record LinuxServerFile(string Source, string Target);

/// <summary>
/// What to lay over TaleWorlds' stock Linux dedicated server to make it a Coop server: <see cref="Files"/> copied to
/// their targets (relative paths with '/'), and <see cref="DepsJson"/> written as <see cref="LinuxServerLayout.DepsFile"/>
/// in the server bin. <see cref="Problems"/> is empty when the package looks complete.
/// </summary>
public sealed record LinuxServerPlan(
    IReadOnlyList<LinuxServerFile> Files,
    string DepsJson,
    IReadOnlyList<string> ModuleNames,
    IReadOnlyList<string> Problems);

/// <summary>
/// Turns the Windows Coop dedicated server package into a Linux one. Coop publishes Windows only, but its server is
/// TaleWorlds' stock dedicated server engine with Coop's managed assemblies and modules on top, and TaleWorlds also
/// publishes that engine for Linux (Steam app <see cref="StockServerAppId"/>, anonymous download). So the Linux server
/// is the stock Linux engine with the same managed overlay. Proven on Ubuntu on 2026-12-20 with Coop 0.1.9.
///
/// The layout differs from TaleWorlds' in one way: the real bin folder is named <see cref="BinDir"/>, as on Windows,
/// and <see cref="LinuxBinLink"/> is a link to it. Mods decide where they are from that name (Retinues' server boot
/// checks that the working folder ends in Win64_Shipping_Server), so a Windows-shaped server needs no change to any
/// mod. Each module's bin/Linux64_Shipping_Server is likewise a link to its Win64_Shipping_Server, because the Linux
/// engine looks for module assemblies there.
///
/// Nothing here touches the disk except to read the package; copying is the caller's job.
/// </summary>
public static class LinuxServerLayout
{
    /// <summary>Mount and Blade II: Dedicated Server, as published by TaleWorlds on Steam (Linux and Windows depots).</summary>
    public const int StockServerAppId = 1863440;

    public const string BinDir = "bin/Win64_Shipping_Server";
    public const string LinuxBinLink = "bin/Linux64_Shipping_Server";
    public const string StarterDll = "TaleWorlds.Starter.DotNetCore.Linux.dll";
    public const string DepsFile = "TaleWorlds.Starter.DotNetCore.Linux.deps.json";

    private const string WindowsDepsFile = "TaleWorlds.Starter.DotNetCore.deps.json";
    private const string WindowsTarget = "TaleWorlds.Starter.DotNetCore/1.0.0";
    private const string LinuxTarget = "TaleWorlds.Starter.DotNetCore.Linux/1.0.0";

    /// <summary>Loose files of the package's server bin that the server needs but no deps.json lists.</summary>
    private static readonly string[] ExtraBinPatterns = { "default_new_game*.sav", "steam_appid.txt" };

    /// <summary>
    /// The overlay for the Coop package whose engine folder is <paramref name="coopEngineRoot"/> (the folder holding
    /// bin\Win64_Shipping_Server and Modules; <c>ServerPaths.StockEngineRoot</c>).
    /// </summary>
    public static LinuxServerPlan Plan(string coopEngineRoot)
    {
        var problems = new List<string>();
        var files = new List<LinuxServerFile>();
        var bin = Path.Combine(coopEngineRoot, "bin", "Win64_Shipping_Server");
        var depsPath = Path.Combine(bin, WindowsDepsFile);
        if (!File.Exists(depsPath))
            return new LinuxServerPlan(files, "", Array.Empty<string>(), new[] { $"The Coop server package has no {WindowsDepsFile} in {bin}." });

        var rewrite = RewriteDeps(File.ReadAllText(depsPath), name => File.Exists(Path.Combine(bin, name)));
        problems.AddRange(rewrite.Problems);
        foreach (var name in rewrite.FromPackage)
            files.Add(new LinuxServerFile(Path.Combine(bin, name), BinDir + "/" + name));
        foreach (var pattern in ExtraBinPatterns)
            foreach (var path in Directory.EnumerateFiles(bin, pattern).OrderBy(p => p, StringComparer.Ordinal))
                files.Add(new LinuxServerFile(path, BinDir + "/" + Path.GetFileName(path)));

        var parameters = Path.Combine(coopEngineRoot, "Parameters");
        if (Directory.Exists(parameters)) AddTree(files, parameters, "Parameters");

        var modules = new List<string>();
        var modulesRoot = Path.Combine(coopEngineRoot, "Modules");
        if (Directory.Exists(modulesRoot))
        {
            foreach (var dir in Directory.EnumerateDirectories(modulesRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(dir);
                // A link here is one of ModderLords' own (a mod in the overlay), not part of the package: mods are
                // staged separately, from their real folders.
                if (new DirectoryInfo(dir).LinkTarget != null) continue;
                modules.Add(name);
                AddTree(files, dir, "Modules/" + name);
            }
        }
        if (!modules.Contains("Coop", StringComparer.OrdinalIgnoreCase))
            problems.Add("The Coop server package has no Coop module.");

        return new LinuxServerPlan(files, rewrite.Json, modules, problems);
    }

    /// <summary>The result of <see cref="RewriteDeps"/>.</summary>
    public sealed record DepsRewrite(string Json, IReadOnlyList<string> FromPackage, IReadOnlyList<string> Problems);

    /// <summary>
    /// Makes the package's TaleWorlds.Starter.DotNetCore.deps.json describe the Linux starter. The .NET host reads the
    /// deps.json named after the program it runs, and without it the extra libraries Coop ships (System.Text.Json 10
    /// and others its server loads) are not on the load list, so Coop's module fails to start with a bare
    /// System.Exception from the engine.
    ///
    /// The target is renamed to the Linux starter and the Windows starter's own entry dropped. Every other runtime
    /// file is kept when the package has it (<paramref name="inPackage"/>), and is then one of the files to copy;
    /// TaleWorlds.Starter.* files come from the stock server, so they stay listed without being copied. Anything else
    /// the package lacks is dropped, because the host refuses to start when a listed file is missing.
    /// </summary>
    public static DepsRewrite RewriteDeps(string windowsDepsJson, Func<string, bool> inPackage)
    {
        var problems = new List<string>();
        var copy = new List<string>();
        JsonNode? root;
        try { root = JsonNode.Parse(windowsDepsJson); }
        catch (JsonException ex) { return new DepsRewrite("", copy, new[] { $"{WindowsDepsFile} is not valid JSON: {ex.Message}" }); }

        var found = false;
        if (root?["targets"] is JsonObject targets)
        {
            foreach (var (_, targetNode) in targets.ToList())
            {
                if (targetNode is not JsonObject target || target[WindowsTarget] is not JsonObject entry) continue;
                found = true;
                target.Remove(WindowsTarget);
                target[LinuxTarget] = entry;
                if (entry["runtime"] is not JsonObject runtime) continue;
                foreach (var name in runtime.Select(p => p.Key).ToList())
                {
                    if (string.Equals(name, "TaleWorlds.Starter.DotNetCore.dll", StringComparison.OrdinalIgnoreCase)) runtime.Remove(name);
                    else if (name.StartsWith("TaleWorlds.Starter.", StringComparison.OrdinalIgnoreCase)) continue;
                    else if (inPackage(name)) copy.Add(name);
                    else runtime.Remove(name);
                }
                if (!runtime.ContainsKey(StarterDll)) runtime[StarterDll] = new JsonObject();
            }
        }
        if (root?["libraries"] is JsonObject libraries && libraries[WindowsTarget] is JsonNode library)
        {
            libraries.Remove(WindowsTarget);
            libraries[LinuxTarget] = library;
        }
        if (!found) problems.Add($"{WindowsDepsFile} has no {WindowsTarget} target; this Coop package is laid out differently.");

        var json = root!.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        return new DepsRewrite(json, copy, problems);
    }

    private static void AddTree(List<LinuxServerFile> files, string sourceDir, string targetDir)
    {
        foreach (var path in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(sourceDir, path).Replace('\\', '/');
            files.Add(new LinuxServerFile(path, targetDir + "/" + relative));
        }
    }
}
