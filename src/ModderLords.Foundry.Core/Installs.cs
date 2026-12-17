using ModderLords.Core.Launch;
using ModderLords.Core.Modules;

namespace ModderLords.Foundry;

/// <summary>A version of Coop or the game that can be compared: on disk, remembered from a snapshot, or both.</summary>
public sealed record ProductVersion(string Product, string Version, string? Folder, string Where)
{
    public string Display => $"{Version}  ({Where})";
}

/// <summary>Finds the game, the installed Coop copies and the mods, and keeps the snapshots.</summary>
public sealed class Installs(FoundryStore store, string? gameRoot = null, IReadOnlyList<string>? steamLibraries = null)
{
    public const string Coop = "coop", Game = "game";
    public static readonly IReadOnlySet<string> CoopAssemblies =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Common", "Coop", "Coop.Core", "Coop.Steam", "Coop.Naval", "GameInterface", "Missions", "Missions.Naval" };
    private static readonly string[] GameModules = ["SandBoxCore", "SandBox", "StoryMode", "CustomBattle"];
    private const string ClientBin = @"bin\Win64_Shipping_Client";
    private const string CoopWorkshopId = "3770450698";

    public IReadOnlyList<string> Libraries { get; } = steamLibraries ?? GamePaths.SteamLibraries().ToList();
    public string? GameRoot { get; } = gameRoot ?? GamePaths.FindGameRoot();

    public string? WorkshopFolder(string id) => Libraries
        .Select(l => Path.Combine(l, "steamapps", "workshop", "content", ModuleCatalog.BannerlordAppId.ToString(), id)).FirstOrDefault(Directory.Exists);

    public string? ModuleFolder(ShippedMod mod)
    {
        var folder = mod.Folder.Length > 0 ? mod.Folder : GameRoot == null ? null : Path.Combine(GameRoot, "Modules", mod.Id);
        return folder != null && File.Exists(Path.Combine(folder, "SubModule.xml")) ? folder : null;
    }

    public static DiscoveredModule? Module(string folder) => ModuleCatalog.TryParse(folder, ModuleSourceKind.Custom, out _);
    public static IReadOnlyList<string> Dlls(string moduleFolder) =>
        Directory.Exists(Path.Combine(moduleFolder, ClientBin)) ? Directory.GetFiles(Path.Combine(moduleFolder, ClientBin), "*.dll") : [];

    /// <summary>Oldest first. A version found on disk wins over its snapshot.</summary>
    public IReadOnlyList<ProductVersion> Versions(string product)
    {
        var found = new List<ProductVersion>();
        if (product == Coop)
        {
            if (GameRoot != null)
                foreach (var name in new[] { "Coop", "CoopNightly" }) Add(Path.Combine(GameRoot, "Modules", name), name == "Coop" ? "game folder" : "nightly folder");
            if (WorkshopFolder(CoopWorkshopId) is { } workshop) Add(workshop, "Steam Workshop");
        }
        else if (GameRoot != null && Module(Path.Combine(GameRoot, "Modules", "Native")) is { } native)
            found.Add(new(Game, native.Version, GameRoot, "installed"));

        if (Directory.Exists(store.VersionsDir))
            foreach (var file in Directory.EnumerateFiles(store.VersionsDir, product + "-*.gz"))
            {
                var version = Path.GetFileName(file)[(product.Length + 1)..^".json.gz".Length];
                if (found.All(f => f.Version != version)) found.Add(new(product, version, null, "saved earlier"));
            }
        return found.OrderBy(f => Number(f.Version)).ToList();

        void Add(string folder, string where)
        {
            if (!File.Exists(Path.Combine(folder, ClientBin, "GameInterface.dll")) || Module(folder) is not { } m) return;
            if (found.All(f => f.Version != m.Version)) found.Add(new(Coop, m.Version, folder, where));
        }
    }

    private static Version Number(string version) =>
        System.Version.TryParse(new string(version.SkipWhile(c => !char.IsDigit(c)).TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).TrimEnd('.'), out var v) ? v : new(0, 0);

    /// <summary>
    /// The surface of a version. A snapshot is reused only while the files it was read from are the same, because a
    /// nightly can keep its version number while its code changes.
    /// </summary>
    public Surface Load(ProductVersion version, CancellationToken ct = default)
    {
        var path = Path.Combine(store.VersionsDir, $"{version.Product}-{FoundryStore.SafeName(version.Version)}.json.gz");
        if (version.Folder == null)
            return Surface.Load(path) ?? throw new InvalidDataException($"The saved copy of {version.Version} is from an older Foundry and that version is no longer installed.");
        var files = Files(version).ToList();
        var stamp = string.Join("\n", files.Select(f => $"{Path.GetFileName(f)}|{new FileInfo(f).Length}|{File.GetLastWriteTimeUtc(f).Ticks}"));
        if (File.Exists(path + ".from") && File.ReadAllText(path + ".from") == stamp && Surface.Load(path) is { } saved) return saved;
        var surface = Surface.Read(version.Product, version.Version, files, ct);
        surface.Save(path);
        File.WriteAllText(path + ".from", stamp);
        return surface;
    }

    /// <summary>The newest installed Coop's own DLLs, or null when Coop isn't installed.</summary>
    public IEnumerable<string>? CoopFiles() => Versions(Coop).LastOrDefault(v => v.Folder != null) is { } v ? Files(v) : null;

    private static IEnumerable<string> Files(ProductVersion version)
    {
        var bin = Path.Combine(version.Folder!, ClientBin);
        if (version.Product == Coop) return CoopAssemblies.Select(a => Path.Combine(bin, a + ".dll")).Where(File.Exists).Order();
        return Directory.EnumerateFiles(bin, "TaleWorlds.*.dll")
            .Concat(GameModules.Select(m => Path.Combine(version.Folder!, "Modules", m, ClientBin)).Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*.dll")))
            .Order();
    }

    public UpdateCheck Check(string moduleFolder, Surface from, Surface to)
    {
        var names = from.Product == Coop ? CoopAssemblies : GameAssemblyNames();
        // Coop ships the Harmony the mods run with.
        var search = Versions(Coop).Concat(Versions(Game)).Where(v => v.Folder != null).Select(v => Path.Combine(v.Folder!, ClientBin));
        return UpdateCheck.Compare(DependencyReader.Read(Dlls(moduleFolder), names, search, from, to), from, to);
    }

    private IReadOnlySet<string> GameAssemblyNames() => Versions(Game).Where(v => v.Folder != null).SelectMany(Files)
        .Select(f => Path.GetFileNameWithoutExtension(f)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
