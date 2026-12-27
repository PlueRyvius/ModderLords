using ModderLords.Core.Compat;
using ModderLords.Core.Config;
using ModderLords.Core.Export;
using ModderLords.Core.Launch;
using ModderLords.Core.Logs;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Perf;
using ModderLords.Core.Profiles;
using ModderLords.Core.Saves;
using ModderLords.Coop.Compat;
using ModderLords.Coop.Config;
using ModderLords.Coop.Launch;
using ModderLords.Coop.Live;
using ModderLords.Coop.Saves;

namespace ModderLords.Coop.Launch;

/// <summary>
/// Locations of the official Bannerlord Coop dedicated server package and the data directories the server owns.
/// Nothing here is written; it only resolves and validates paths.
/// </summary>
public sealed record ServerPaths(string DedicatedServerRoot, string DataDir, string CoopDataDir)
{
    public const long CoopWorkshopItemId = 3770450698;

    /// <summary>
    /// A private copy-free view of the server (see <see cref="ServerView"/>) that the engine runs from when the
    /// drive holding <see cref="DedicatedServerRoot"/> cannot hold junctions. Null on a normal install.
    /// </summary>
    public string? ViewRoot { get; init; }

    /// <summary>The engine folder the server is launched from: the view's when there is one, otherwise the real one.</summary>
    public string EngineRoot => Path.Combine(ViewRoot ?? DedicatedServerRoot, "engine");
    /// <summary>The engine folder as installed, whatever the server is launched from.</summary>
    public string StockEngineRoot => Path.Combine(DedicatedServerRoot, "engine");
    /// <summary>The installed engine\Modules: where the stock modules really are, never where a view puts its links.</summary>
    public string StockModulesRoot => Path.Combine(StockEngineRoot, "Modules");
    public string ServerBin => Path.Combine(EngineRoot, "bin", "Win64_Shipping_Server");
    public string ModulesRoot => Path.Combine(EngineRoot, "Modules");
    public string DotnetExe => Path.Combine(EngineRoot, "dotnet", "dotnet.exe");
    public string StarterDll => Path.Combine(ServerBin, "TaleWorlds.Starter.DotNetCore.dll");
    /// <summary>The package's own server program: ServerTUI.exe since Coop 0.1.9, BannerlordCoopServer.exe before.</summary>
    public string OfficialHostExe => ModderLords.Core.CoopDownload.CoopInstallPlanner.ServerExeNames
        .Select(n => Path.Combine(DedicatedServerRoot, n)).FirstOrDefault(File.Exists)
        ?? Path.Combine(DedicatedServerRoot, ModderLords.Core.CoopDownload.CoopInstallPlanner.ServerExeNames[0]);
    public string ServerConfigPath => Path.Combine(DataDir, "server-config.json");
    public string ModConfigPath => Path.Combine(CoopDataDir, "mod-config.json");
    public string SavesDir => Path.Combine(DataDir, "Game Saves");
    public string LogsDir => Path.Combine(DataDir, "logs");

    /// <summary>
    /// Where the engine writes crash reports. Not under <see cref="DataDir"/> and not ours: the retail game uses
    /// the same folder, which is why <see cref="Preflight.RotateCrashDirs"/> caps it rather than emptying it.
    /// </summary>
    public static string CrashesDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "Mount and Blade II Bannerlord", "crashes");

    /// <summary>Where every engine process, the game's or a server's, writes its rgl_log_&lt;pid&gt;.txt: beside <see cref="CrashesDir"/>.</summary>
    public static string EngineLogsDir => Path.Combine(Path.GetDirectoryName(CrashesDir)!, "logs");

    /// <summary>
    /// Where the real game keeps a player's saves: Documents\Mount and Blade II Bannerlord\Game Saves. The server
    /// writes to <see cref="SavesDir"/> under CoopData instead, and nothing copies between the two, which is why a
    /// world made by a modded client cannot be hosted without an explicit import.
    /// </summary>
    public static string ClientSavesDir()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(docs))
            docs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents");
        return Path.Combine(docs, "Mount and Blade II Bannerlord", "Game Saves");
    }

    /// <summary>Default data dir used by the official host: Documents\Mount and Blade II Bannerlord\CoopData.</summary>
    public static string DefaultCoopDataDir()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(docs))
            docs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents");
        return Path.Combine(docs, "Mount and Blade II Bannerlord", "CoopData");
    }

    public static ServerPaths Create(string dedicatedServerRoot, string? dataDir = null, string? coopDataDir = null)
    {
        coopDataDir ??= TestLane.Active ? Path.Combine(ProfileStore.RootDir, "CoopData") : DefaultCoopDataDir();
        dataDir ??= Path.Combine(coopDataDir, "DedicatedServer");
        return new ServerPaths(Path.GetFullPath(dedicatedServerRoot), Path.GetFullPath(dataDir), Path.GetFullPath(coopDataDir));
    }

    /// <summary>Looks for the workshop copy of the Coop item across every Steam library on this machine.</summary>
    public static IEnumerable<string> FindWorkshopDedicatedServerRoots()
    {
        foreach (var lib in SteamLibraries())
        {
            var candidate = Path.Combine(lib, "steamapps", "workshop", "content", "261550", CoopWorkshopItemId.ToString(), "DedicatedServer");
            if (ModderLords.Core.CoopDownload.CoopInstallPlanner.IsServerRoot(candidate))
                yield return candidate;
        }
    }

    /// <summary>
    /// Where Coop's nightly installer puts the server unless told otherwise: Downloads\BannerlordCoop Dedicated Server.
    /// </summary>
    public static string NightlyInstallerDefaultRoot() => NightlyInstallerRootOverride ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "BannerlordCoop Dedicated Server");

    /// <summary>Tests only: a folder to use in place of the nightly installer's default, so this PC's own nightly is not found.</summary>
    public static string? NightlyInstallerRootOverride { get; set; }

    /// <summary>
    /// Every Coop server package this PC has in a known place: the Workshop item's (Coop's release, for one game
    /// version), the servers ModderLords downloaded for the user (newest first), and the nightly installer's default
    /// folder (the nightlies, often for a newer one).
    /// </summary>
    public static IEnumerable<string> FindCoopServerRoots()
    {
        foreach (var root in FindWorkshopDedicatedServerRoots()) yield return root;
        foreach (var root in ModderLords.Core.CoopDownload.CoopInstaller.KnownServerRoots()) yield return root;
        var nightly = NightlyInstallerDefaultRoot();
        if (ModderLords.Core.CoopDownload.CoopInstallPlanner.IsServerRoot(nightly)) yield return nightly;
    }

    /// <summary>
    /// The Coop server package to host from for the game installed at <paramref name="gameRoot"/>: the profile's
    /// folder when it runs that game, else a package found here that does (see <see cref="CoopGameSupport.PickServer"/>).
    /// </summary>
    public static CoopGameSupport.ServerChoice ChooseRoot(string? configured, string? gameRoot) =>
        CoopGameSupport.PickServer(configured, FindCoopServerRoots(),
            gameRoot is null ? null : CoopGameSupport.GameVersion(gameRoot), CoopGameSupport.ServerGameVersion);

    /// <summary>Kept as a forwarder so existing callers on the server side read the same as they did.</summary>
    public static IEnumerable<string> SteamLibraries() => GamePaths.SteamLibraries();

    public IEnumerable<string> Validate()
    {
        if (!File.Exists(OfficialHostExe)) yield return $"Missing official host: {OfficialHostExe}";
        // Against the installation, not the view: this runs before a view has been built, and what it asks is
        // whether the package is complete.
        var dotnet = Path.Combine(StockEngineRoot, "dotnet", "dotnet.exe");
        var starter = Path.Combine(StockEngineRoot, "bin", "Win64_Shipping_Server", "TaleWorlds.Starter.DotNetCore.dll");
        if (!File.Exists(dotnet)) yield return $"Missing bundled .NET: {dotnet}";
        if (!File.Exists(starter)) yield return $"Missing engine starter: {starter}";
        foreach (var m in new[] { "Native", "SandBoxCore", "SandBox", "Coop", "DedicatedServer.Windows" })
            if (!File.Exists(Path.Combine(StockModulesRoot, m, "SubModule.xml"))) yield return $"Missing stock module: {m}";
    }
}
