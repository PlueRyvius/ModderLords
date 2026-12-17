using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mono.Cecil;
using ModderLords.Analysis;
using ModderLords.Core.Drops;
using ModderLords.Core.Modules;

namespace ModderLords.Foundry;

/// <summary>
/// Step 1: gets a mod into its own folder and readable. Nothing from the mod is ever run: archives are unpacked by
/// ModderLords' own reader, repositories are cloned without hooks or submodules, and DLLs are only read.
/// </summary>
public sealed partial class Intake(FoundryStore store, Installs installs)
{
    [GeneratedRegex(@"^https://github\.com/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+?)(?:\.git)?(?:/.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex GitHub();
    [GeneratedRegex(@"^https://steamcommunity\.com/(?:sharedfiles|workshop)/filedetails/\?(?:.*&)?id=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex Steam();

    public async Task<ModStatus> AddAsync(string input, Action<string>? progress = null, CancellationToken ct = default)
    {
        input = input.Trim().Trim('"');
        if (input.Length == 0) throw new InvalidDataException("Paste a link, or choose a zip or folder.");
        if (input.Contains("nexusmods.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Nexus needs your sign-in to download. Download the mod there, then drop the zip here.");

        var staging = Path.Combine(store.Root, "staging", Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var folder = await LocateAsync(input, staging, progress, ct);
            progress?.Invoke("Reading the mod");
            using var reader = ArchiveReader.Open(folder);
            var modules = FindModules(reader);
            if (modules.Count == 0) throw new InvalidDataException("No SubModule.xml was found, so this does not look like a Bannerlord mod.");
            var chosen = modules.FirstOrDefault(m => m.Module.HasCode);
            if (chosen.Module == null) chosen = modules[0];

            var status = new ModStatus
            {
                Id = chosen.Module.Id,
                Name = chosen.Module.Info.Name is { Length: > 0 } n ? n : chosen.Module.Id,
                Version = chosen.Module.Version,
                Source = input,
                Attention = Attention.Working,
            };
            if (Directory.Exists(store.ModDir(status.Id))) throw new InvalidDataException($"{status.Name} is already in the list.");

            progress?.Invoke("Copying it into its own folder");
            // A repository is taken whole, since its code sits beside the module rather than in it.
            var hasSource = reader.Entries.Any(e => e.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
            var prefix = hasSource || chosen.Prefix.Length == 0 ? "" : chosen.Prefix + "\\";
            reader.Extract(store.ModuleDir(status.Id), p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !IsGit(p), p => p[prefix.Length..], ct: ct);
            var others = modules.Select(m => m.Module.Id).Where(id => id != status.Id).Distinct().ToList();
            if (others.Count > 0) status.Note = "Also in this download: " + string.Join(", ", others);

            try
            {
                await MakeReadableAsync(status, hasSource, progress, ct);
                status.Step = Step.Map;
                status.Attention = Attention.NeedsYou;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                status.Note = $"{status.Note} {ex.Message}".Trim();
                status.Attention = Attention.Failed;
            }
            store.Save(status);
            return status;
        }
        finally
        {
            if (Directory.Exists(staging)) DeleteTree(staging);
        }
    }

    private async Task<string> LocateAsync(string input, string staging, Action<string>? progress, CancellationToken ct)
    {
        if (GitHub().Match(input) is { Success: true } g)
        {
            progress?.Invoke("Getting the code from GitHub");
            var clone = await Processes.RunAsync("git", ["-c", "core.hooksPath=NUL", "clone", "--depth", "1", "--no-recurse-submodules", "--",
                $"https://github.com/{g.Groups[1].Value}/{g.Groups[2].Value}.git", staging], ct: ct);
            if (clone.ExitCode != 0) throw new InvalidDataException("GitHub: " + (clone.Error.Trim().Split('\n').LastOrDefault() ?? "the clone failed."));
            return staging;
        }
        if (Steam().Match(input) is { Success: true } s)
            return installs.WorkshopFolder(s.Groups[1].Value)
                ?? throw new InvalidDataException("That Workshop mod is not downloaded on this PC. Subscribe to it in Steam, wait for the download, then add it again.");
        if (Uri.TryCreate(input, UriKind.Absolute, out var uri) && !uri.IsFile)
            throw new InvalidDataException("That link is not one the Foundry can read. Use GitHub, a Steam Workshop item, or a downloaded zip.");
        if (!Directory.Exists(input) && !File.Exists(input)) throw new InvalidDataException("There is nothing at that path.");
        return input;
    }

    private static bool IsGit(string path) => path.StartsWith(".git\\", StringComparison.OrdinalIgnoreCase);

    private static List<(string Prefix, DiscoveredModule Module)> FindModules(ArchiveReader reader)
    {
        var modules = new List<(string, DiscoveredModule)>();
        foreach (var m in reader.Entries.Where(e => Path.GetFileName(e.Path).Equals("SubModule.xml", StringComparison.OrdinalIgnoreCase) && !IsGit(e.Path))
                     .OrderBy(e => e.Path.Count(c => c == '\\')))
            if (reader.Read(m.Path) is { } bytes && Parse(bytes, m.Path) is { } parsed)
                modules.Add((Path.GetDirectoryName(m.Path) ?? "", parsed));
        return modules;
    }

    private static DiscoveredModule? Parse(byte[] bytes, string path)
    {
        try
        {
            var doc = new System.Xml.XmlDocument { XmlResolver = null };
            doc.Load(new MemoryStream(bytes));
            return ModuleCatalog.TryParse(doc, Path.GetDirectoryName(path) ?? "", ModuleSourceKind.Custom, out _);
        }
        catch (System.Xml.XmlException) { return null; }
    }

    private async Task MakeReadableAsync(ModStatus status, bool hasSource, Action<string>? progress, CancellationToken ct)
    {
        var dlls = Directory.GetFiles(store.ModuleDir(status.Id), "*.dll", SearchOption.AllDirectories);
        foreach (var dll in dlls.Where(IsModCode).DistinctBy(Path.GetFileName))
        {
            using (var stream = File.OpenRead(dll)) status.Files[Path.GetFileName(dll)] = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
            if (hasSource) continue;
            progress?.Invoke("Decompiling " + Path.GetFileName(dll));
            await DecompileAsync(dll, Path.Combine(store.CodeDir(status.Id), Path.GetFileNameWithoutExtension(dll)), ct);
        }
        if (installs.GameRoot is { } root)
        {
            progress?.Invoke("Checking it against the game");
            var mine = dlls.Where(IsModCode).DistinctBy(Path.GetFileName).ToList();
            if (mine.Count > 0)
            {
                status.GameProblems = [.. await Task.Run(() => GameCheck.Problems(mine, GameFolders(root)), ct)];
                status.CheckedGame = installs.Versions(Installs.Game).LastOrDefault()?.Version ?? "unknown";
            }
        }
        progress?.Invoke("Listing what runs in the background");
        await Task.Run(() => ListBackground(status), ct);
        progress?.Invoke("Scanning what it changes");
        await Task.Run(() => Scan(status, ct), ct);
    }

    /// <summary>Also called before a request, for mods added before the Foundry made this list.</summary>
    public void ListBackground(ModStatus status)
    {
        var module = store.ModuleDir(status.Id);
        var dlls = Directory.GetFiles(module, "*.dll", SearchOption.AllDirectories).Where(IsModCode).DistinctBy(Path.GetFileName);
        var manifest = Directory.EnumerateFiles(module, "SubModule.xml", SearchOption.AllDirectories).OrderBy(p => p.Length).FirstOrDefault();
        store.SaveBackground(status.Id, Checklist.Read(dlls, installs.GameRoot is { } root ? GameFolders(root) : [], manifest,
            installs.CoopFiles() is { } coop ? Checklist.PatchTargets(coop) : null));
    }

    private static IEnumerable<string> GameFolders(string root) =>
        new[] { "Native", "SandBoxCore", "SandBox", "StoryMode", "CustomBattle", "NavalDLC" }.Select(m => Path.Combine(root, "Modules", m, "bin", "Win64_Shipping_Client"))
            .Prepend(Path.Combine(root, "bin", "Win64_Shipping_Client")).Where(Directory.Exists);

    /// <summary>The mod's own code, as opposed to a library it carries: it talks to the game.</summary>
    private static bool IsModCode(string dll)
    {
        try
        {
            using var assembly = AssemblyDefinition.ReadAssembly(dll);
            return !assembly.Name.Name.StartsWith("TaleWorlds.", StringComparison.Ordinal)
                && assembly.MainModule.AssemblyReferences.Any(r => r.Name.StartsWith("TaleWorlds.", StringComparison.Ordinal));
        }
        catch (BadImageFormatException) { return false; }
    }

    private static async Task DecompileAsync(string dll, string into, CancellationToken ct)
    {
        var exe = Processes.Find("ilspycmd.exe")
            ?? throw new InvalidDataException("ilspycmd is not installed, so the mod could not be decompiled. Run: dotnet tool install -g ilspycmd");
        Directory.CreateDirectory(into);
        var result = await Processes.RunAsync(exe, ["-p", "-o", into, dll], ct: ct);
        if (result.ExitCode != 0) throw new InvalidDataException($"{Path.GetFileName(dll)} could not be decompiled: {result.Error.Trim().Split('\n')[0]}");
    }

    /// <summary>ModderLords' own analyzer, as a starting list for the mapping. It is a hint, never the table itself.</summary>
    private void Scan(ModStatus status, CancellationToken ct)
    {
        var manifest = Directory.EnumerateFiles(store.ModuleDir(status.Id), "SubModule.xml", SearchOption.AllDirectories).OrderBy(p => p.Length).FirstOrDefault();
        if (manifest == null || installs.GameRoot == null || Installs.Module(Path.GetDirectoryName(manifest)!) is not { HasClientBin: true } module) return;
        var search = Directory.EnumerateDirectories(Path.Combine(installs.GameRoot, "Modules")).Select(d => Path.Combine(d, "bin", "Win64_Shipping_Client"))
            .Append(Path.Combine(installs.GameRoot, "bin", "Win64_Shipping_Client")).Prepend(module.ClientBin).Where(Directory.Exists).ToImmutableArray();
        var entries = module.Info.SubModules.Select(s => s.DLLName).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToImmutableArray();
        var game = installs.Versions(Installs.Game).LastOrDefault()?.Version ?? "unknown";
        var report = new OperationAnalyzer(Path.Combine(store.Root, "analysis-cache"))
            .Analyze(new([new(module.Id, module.Version, module.FolderPath, entries)], search, search, game), ct);
        File.WriteAllText(Path.Combine(store.ModDir(status.Id), "scan.json"), JsonSerializer.Serialize(
            report.Operations.Where(o => o.Side == ExecutionSide.Client).Select(o => new { o.EntryPoint, Authority = o.Authority.ToString(), o.Effects }), FoundryStore.Json));
    }

    private static void DeleteTree(string folder)
    {
        // git marks its objects read-only
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }
}
