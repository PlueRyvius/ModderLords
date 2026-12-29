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

    private static string Checked(string input)
    {
        input = input.Trim().Trim('"');
        if (input.Length == 0) throw new InvalidDataException("Paste a link, or choose a zip or folder.");
        if (input.Contains("nexusmods.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Nexus needs your sign-in to download. Download the mod there, then drop the zip here.");
        return input;
    }

    /// <summary>
    /// A new version of a mod that is already here, from a link, a zip or a folder as <see cref="AddAsync"/> takes
    /// them. The new files go through the same steps as a new mod's (the same reader, the same decompiling, the same
    /// checks), in a folder of their own beside the old ones; only when all of that has worked are the old
    /// <c>module</c> and <c>code</c> moved to <c>previous</c> and the new ones put in their place
    /// (<see cref="Versions.TakeIn"/>). If anything fails before that, the mod's folder is as it was. The table,
    /// the feature list, the faults, the usage and the board text stay. Returns what changed, which is also written
    /// to changed.json.
    /// </summary>
    public async Task<VersionChange> NewVersionAsync(ModStatus mod, string input, Action<string>? progress = null, CancellationToken ct = default)
    {
        input = Checked(input);
        if (!Directory.Exists(store.ModuleDir(mod.Id))) throw new InvalidDataException($"{mod.Name} has no module folder to replace. Remove it and add it as a new mod.");
        var staging = Path.Combine(store.Root, "staging", Guid.NewGuid().ToString("N")[..8]);
        var incoming = Path.Combine(store.ModDir(mod.Id), "incoming");
        try
        {
            if (Directory.Exists(incoming)) DeleteTree(incoming);
            var folder = await LocateAsync(input, staging, progress, ct);
            progress?.Invoke("Reading the new version");
            using var reader = ArchiveReader.Open(folder);
            var modules = FindModules(reader);
            if (modules.Count == 0) throw new InvalidDataException("No SubModule.xml was found, so this does not look like a Bannerlord mod.");
            var chosen = modules.FirstOrDefault(m => m.Module.Id.Equals(mod.Id, StringComparison.OrdinalIgnoreCase));
            if (chosen.Module == null)
                throw new InvalidDataException($"That is {string.Join(", ", modules.Select(m => m.Module.Id).Distinct())}, not {mod.Name} ({mod.Id}). Nothing was changed.");

            var next = new ModStatus { Id = mod.Id, Name = mod.Name, Version = chosen.Module.Version };
            progress?.Invoke("Copying the new version beside the old one");
            var hasSource = reader.Entries.Any(e => e.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
            var prefix = hasSource || chosen.Prefix.Length == 0 ? "" : chosen.Prefix + "\\";
            var module = Path.Combine(incoming, "module");
            reader.Extract(module, p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !IsGit(p), p => p[prefix.Length..], ct: ct);
            var parts = await MakeReadableAsync(next, module, Path.Combine(incoming, "code"), Path.Combine(incoming, "scan.json"), hasSource, progress, ct);
            progress?.Invoke("Comparing it with the version before");
            return await Task.Run(() => Versions.TakeIn(store, mod, next, incoming, parts, input), ct);
        }
        finally
        {
            if (Directory.Exists(staging)) DeleteTree(staging);
            if (Directory.Exists(incoming)) DeleteTree(incoming);
        }
    }

    public async Task<ModStatus> AddAsync(string input, Action<string>? progress = null, CancellationToken ct = default)
    {
        input = Checked(input);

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
            if (Directory.Exists(store.ModDir(status.Id))) throw new InvalidDataException($"{status.Name} is already in the list. For a newer download of it, open the mod and press New version….");

            progress?.Invoke("Copying it into its own folder");
            // A repository is taken whole, since its code sits beside the module rather than in it.
            var hasSource = reader.Entries.Any(e => e.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
            var prefix = hasSource || chosen.Prefix.Length == 0 ? "" : chosen.Prefix + "\\";
            reader.Extract(store.ModuleDir(status.Id), p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !IsGit(p), p => p[prefix.Length..], ct: ct);
            var others = modules.Select(m => m.Module.Id).Where(id => id != status.Id).Distinct().ToList();
            if (others.Count > 0) status.Note = "Also in this download: " + string.Join(", ", others);

            try
            {
                store.SaveBackground(status.Id, await MakeReadableAsync(status, store.ModuleDir(status.Id), store.CodeDir(status.Id), Path.Combine(store.ModDir(status.Id), "scan.json"), hasSource, progress, ct));
                progress?.Invoke("Counting its lines");
                await Task.Run(() => Parts.TryEnsure(store, status, always: true), ct);   // a big mod is cut into parts; a failure here never stops the intake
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

    /// <summary>Decompiles the mod's DLLs in <paramref name="module"/> into <paramref name="code"/> when it came
    /// without source, checks them against the game, and writes the scan. Returns the background parts. The folders
    /// are named, so a new version is made readable beside the old one before anything is replaced.</summary>
    private async Task<IReadOnlyList<BackgroundPart>> MakeReadableAsync(ModStatus status, string module, string code, string scan, bool hasSource, Action<string>? progress, CancellationToken ct)
    {
        var dlls = Directory.GetFiles(module, "*.dll", SearchOption.AllDirectories);
        foreach (var dll in dlls.Where(IsModCode).DistinctBy(Path.GetFileName))
        {
            using (var stream = File.OpenRead(dll)) status.Files[Path.GetFileName(dll)] = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
            if (hasSource) continue;
            progress?.Invoke("Decompiling " + Path.GetFileName(dll));
            await DecompileAsync(dll, Path.Combine(code, Path.GetFileNameWithoutExtension(dll)), ct);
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
        var parts = await Task.Run(() => Background(module), ct);
        progress?.Invoke("Scanning what it changes");
        await Task.Run(() => Scan(module, scan, ct), ct);
        return parts;
    }

    /// <summary>Also called before a request, for mods added before the Foundry made this list.</summary>
    public void ListBackground(ModStatus status) => store.SaveBackground(status.Id, Background(store.ModuleDir(status.Id)));

    private IReadOnlyList<BackgroundPart> Background(string module)
    {
        var dlls = Directory.GetFiles(module, "*.dll", SearchOption.AllDirectories).Where(IsModCode).DistinctBy(Path.GetFileName);
        var manifest = Directory.EnumerateFiles(module, "SubModule.xml", SearchOption.AllDirectories).OrderBy(p => p.Length).FirstOrDefault();
        return Checklist.Read(dlls, installs.GameRoot is { } root ? GameFolders(root) : [], manifest,
            installs.CoopFiles() is { } coop ? Checklist.PatchTargets(coop) : null);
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
    private void Scan(string moduleDir, string into, CancellationToken ct)
    {
        var manifest = Directory.EnumerateFiles(moduleDir, "SubModule.xml", SearchOption.AllDirectories).OrderBy(p => p.Length).FirstOrDefault();
        if (manifest == null || installs.GameRoot == null || Installs.Module(Path.GetDirectoryName(manifest)!) is not { HasClientBin: true } module) return;
        var search = Directory.EnumerateDirectories(Path.Combine(installs.GameRoot, "Modules")).Select(d => Path.Combine(d, "bin", "Win64_Shipping_Client"))
            .Append(Path.Combine(installs.GameRoot, "bin", "Win64_Shipping_Client")).Prepend(module.ClientBin).Where(Directory.Exists).ToImmutableArray();
        var entries = module.Info.SubModules.Select(s => s.DLLName).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToImmutableArray();
        var game = installs.Versions(Installs.Game).LastOrDefault()?.Version ?? "unknown";
        var report = new OperationAnalyzer(Path.Combine(store.Root, "analysis-cache"))
            .Analyze(new([new(module.Id, module.Version, module.FolderPath, entries)], search, search, game), ct);
        File.WriteAllText(into, JsonSerializer.Serialize(
            report.Operations.Where(o => o.Side == ExecutionSide.Client).Select(o => new { o.EntryPoint, Authority = o.Authority.ToString(), o.Effects }), FoundryStore.Json));
    }

    private static void DeleteTree(string folder) => Versions.DeleteTree(folder);
}
