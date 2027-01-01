namespace ModderLords.Core.Launch;

/// <summary>The game was not started because its own required modules are not in its Modules folder.</summary>
public sealed class MissingBaseModulesException(IReadOnlyList<string> modules, string folder)
    : InvalidOperationException(string.Format(MessageFormat, string.Join(", ", modules), folder))
{
    /// <summary>{0} the missing modules, {1} the folder checked. The app translates it, so it is its own key.</summary>
    public const string MessageFormat = "Bannerlord was not started. Modules that are part of the game itself were not found: {0}.\n\n"
        + "Folder checked: {1}\n\n"
        + "The game cannot start without them. First check that the game folder set for this profile is the right one (Folders…). "
        + "If it is, the game's files are damaged or incomplete. On Steam, right-click Bannerlord, then Properties > Installed Files > "
        + "Verify integrity of game files. For a GOG, Xbox or copied install, repair or reinstall the game.";

    public IReadOnlyList<string> Modules { get; } = modules;
    public string Folder { get; } = folder;
}

/// <summary>
/// How to start the player's game with an exact module set, bypassing the TaleWorlds launcher.
///
/// VERIFIED 2026-09-06 against Bannerlord v1.4.8.119303: Bannerlord.exe takes the same
/// _MODULES_*A*B*_MODULES_ token the TaleWorlds launcher builds, the ids in it are resolved against BOTH the
/// game's Modules folder and the Steam Workshop content folder, and the token completely replaces whatever
/// Configs\LauncherData.xml says. Unique Workshop IDs resolve directly; ambiguous copies use a private view
/// with physical module links because the engine chooses the first matching ID, ahead of Workshop copies.
/// </summary>
public sealed record ClientLaunchPlan
{
    public required string GameRoot { get; init; }

    /// <summary>Module ids in load order. Order is significant and is passed through exactly as given.</summary>
    public required IReadOnlyList<string> ModuleIds { get; init; }
    public IReadOnlyList<Modules.DiscoveredModule> SelectedModules { get; init; } = [];
    public IReadOnlyList<string> MissingModules { get; init; } = [];

    /// <summary>The game's own required modules (<see cref="Modules.OfficialModules.RequiredIds"/>) that are not in its
    /// Modules folder. The game crashes as it loads without them, so <see cref="ClientLaunchSession.Start"/> refuses.</summary>
    public IReadOnlyList<string> MissingBaseModules { get; init; } = [];
    public bool RequiresIsolatedView { get; init; }

    /// <summary>
    /// Module id to the top-level folders of that mod this game must not be shown ("server only" folders), already
    /// checked against the selected copy by <see cref="ClientFolderExclusions.Resolve"/>. An entry forces the private
    /// view: launched from its real folder a mod is all or nothing, so there is no other way to leave a folder out.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ExcludedFolders { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether this launch runs from a private view rather than the game's own folder.</summary>
    public bool UsesIsolatedView => RequiresIsolatedView || ExcludedFolders.Values.Any(f => f.Count > 0);
    public ModderLords.Analysis.AnalysisRequest? OperationInputs { get; init; }

    public string WorkingDirectory => GamePaths.ClientBin(GameRoot);
    public string Exe => Path.Combine(WorkingDirectory, ClientLauncher.GameExeName);

    /// <summary>The engine's module list argument, e.g. <c>_MODULES_*Native*SandBoxCore*_MODULES_</c>.</summary>
    public string ModuleToken => "_MODULES_*" + string.Join("*", ModuleIds) + "*_MODULES_";

    /// <summary>
    /// Arguments after the module token, for other modules to read, e.g. Coop's <c>/autoconnect host:port</c> (the smoke
    /// test). Empty for a normal launch.
    /// </summary>
    public IReadOnlyList<string> ExtraArguments { get; init; } = [];

    public IReadOnlyList<string> Arguments => [ModuleToken, .. ExtraArguments];

    public IEnumerable<string> Validate()
    {
        if (!Directory.Exists(GameRoot)) yield return $"Game install not found: {GameRoot}";
        else if (!File.Exists(Exe)) yield return $"Missing game executable: {Exe}";
        if (ModuleIds.Count == 0) yield return "No modules selected.";
        foreach (var id in ModuleIds.Where(id => id.Contains('*')))
            yield return $"Module id contains '*', which separates ids in the launch argument: {id}";
    }

    /// <summary>The command line, for the console and for bug reports. Nothing secret goes on it.</summary>
    public string Describe() => $"\"{Exe}\" {string.Join(" ", Arguments)}";
}
