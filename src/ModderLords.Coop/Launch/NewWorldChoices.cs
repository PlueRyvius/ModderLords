using ModderLords.Core.Support;
using ModderLords.Coop.Config;
using ModderLords.Coop.Saves;
using ModderLords.Core.Overlay;
using ModderLords.Core.Profiles;

namespace ModderLords.Coop.Launch;

/// <summary>
/// The Host tab's New world box: the settings a new campaign keeps for good, asked for when a launch is about to make
/// one. Whether the world is generated with the profile's mods, War Sails, and the campaign difficulty are fixed when
/// the world is made, and before this box a new host could get a world without their mods or War Sails without ever
/// seeing a choice (a player's report, 2026-12: "the save didn't have the DLC or other custom settings").
/// <para>
/// It also shows the Server tab settings a new host decides on before a first launch (server name, password, Steam,
/// Settings sync, Server guards), because a host who doesn't read the hints never opens
/// that tab. Those can be changed later; they are here so they are seen.
/// </para>
/// <para>
/// This type is the decision, free of WPF: when the box shows (<see cref="Asks"/>), what stops Create
/// (<see cref="Problem"/>), and what an answer writes (<see cref="ChangesFor"/>): to the profile and to Coop's
/// mod-config.json, the same as editing them on the Server and Gameplay tabs.
/// </para>
/// </summary>
public static class NewWorldChoices
{
    /// <summary>What is set now, as the box opens.</summary>
    /// <param name="SaveName">The name to offer: the profile's, or a new one when it has none.</param>
    /// <param name="ModCount">Enabled community mods the server loads (Client optional mods left out).</param>
    /// <param name="IsTaom">TAOM is enabled: its world is always generated, whatever the tick box says.</param>
    /// <param name="GenerateWithMods">The profile's "Generate a new world with the active mods".</param>
    /// <param name="WarSailsOn"><c>modOptions.warSails</c> in mod-config.json.</param>
    /// <param name="BuildCanRunWarSails">This Coop build can run War Sails (<see cref="SaveWarSailsCheck.BuildCanRun"/>).</param>
    /// <param name="HasWarSailsTemplate">The package has <see cref="SavePreparer.WarSailsTemplateFileName"/>.</param>
    /// <param name="DifficultyPreset">The preset the difficulty values match, or <see cref="DifficultyPresets.Custom"/>.</param>
    /// <param name="Server">The profile's Server tab settings shown in the box.</param>
    /// <param name="SyncNeededBy">What in the profile needs Settings sync on (<see cref="SyncNeededFor"/>).</param>
    /// <param name="SetupSkipped">Mods whose campaign-start setup won't run in a generated world (<see cref="SetupSkippedFor"/>).</param>
    /// <param name="HostHasWarSails">The host's own game has War Sails installed (<see cref="GameHasWarSails"/>); null when
    /// the game folder is not known.</param>
    /// <param name="WorldMods">The mods the box lists as in the world (<see cref="WorldModsFor"/>).</param>
    public sealed record Current(string SaveName, int ModCount, bool IsTaom, bool GenerateWithMods, bool WarSailsOn,
        bool BuildCanRunWarSails, bool HasWarSailsTemplate, string DifficultyPreset, ServerChoices? Server = null,
        IReadOnlyList<string>? SyncNeededBy = null, IReadOnlyList<string>? SetupSkipped = null, bool? HostHasWarSails = null,
        IReadOnlyList<WorldMod>? WorldMods = null)
    {
        public IReadOnlyList<string> SkippedSetup => SetupSkipped ?? [];
        public IReadOnlyList<WorldMod> Mods => WorldMods ?? [];
        public bool HasMods => ModCount > 0;
        public ServerChoices ServerNow => Server ?? ServerChoices.From(new Profile());
        public IReadOnlyList<string> SyncNeeds => SyncNeededBy ?? [];
    }

    /// <summary>The Server tab settings the box shows, as the profile stores them.</summary>
    public sealed record ServerChoices(string ServerName, string Password, bool Steam, ServerVisibility Visibility,
        bool SettingsSync, bool CompatGuards)
    {
        public static ServerChoices From(Profile p) => new(p.Server.ServerName, p.Server.Password, p.Server.Steam,
            p.Server.Visibility, p.SettingsSync, p.CompatGuards);

        /// <summary>Writes these into <paramref name="p"/>, as the Server tab's bindings do.</summary>
        public void ApplyTo(Profile p)
        {
            p.Server.ServerName = ServerName.Trim();
            p.Server.Password = Password;
            p.Server.Steam = Steam;
            p.Server.Visibility = Visibility;
            p.SettingsSync = SettingsSync;
            p.CompatGuards = CompatGuards;
        }
    }

    /// <summary>What the host picked. <paramref name="DifficultyPreset"/> Custom keeps the values as they are.</summary>
    public sealed record Answer(string SaveName, bool GenerateWithMods, bool WarSails, string DifficultyPreset, ServerChoices? Server = null);

    /// <summary>Libraries with nothing to set up in a campaign: Dependency-only is their normal role, not a loss.</summary>
    private static readonly HashSet<string> Libraries = new(StringComparer.OrdinalIgnoreCase)
        { "Bannerlord.Harmony", "Bannerlord.ButterLib", "Bannerlord.MBOptionScreen", "Bannerlord.UIExtenderEx" };

    /// <summary>
    /// Mods set to Dependency-only, apart from the libraries every modded server loads that way: their code doesn't run
    /// on the server, so it doesn't run while a world is generated either, and whatever they would set up when a
    /// campaign starts is missing from it for good. The launch log said so in a note; the box says it before the world
    /// is made, while it can still be changed on the Mods tab.
    /// </summary>
    public static IReadOnlyList<string> SetupSkippedFor(IEnumerable<ProfileMod> enabled) =>
        enabled.Where(SkipsSetup).Select(m => m.Id).ToList();

    private static bool SkipsSetup(ProfileMod m) => m.Role == ServerRole.DependencyOnly && !Libraries.Contains(m.Id);

    /// <summary>A mod as the box's side list shows it: its name, and whether its campaign-start setup won't run.</summary>
    public sealed record WorldMod(string Name, bool DependencyOnly);

    /// <summary>
    /// The list beside the settings, so the host can check what goes into the world: the mods the server loads, in the
    /// profile's load order, by the name the Mods tab shows (<paramref name="nameOf"/>; the id when it has none).
    /// Client optional mods are left out, as from <see cref="Current.ModCount"/>: the server doesn't load them.
    /// </summary>
    public static IReadOnlyList<WorldMod> WorldModsFor(IEnumerable<ProfileMod> enabled, Func<string, string?> nameOf) =>
        enabled.Where(m => m.Role != ServerRole.ClientOptional)
            .Select(m => new WorldMod(nameOf(m.Id) is { Length: > 0 } name ? name : m.Id, SkipsSetup(m)))
            .ToList();

    /// <summary>
    /// What in a profile needs Settings sync on, by name: mods whose co-op support is in the ModderLords.Compat module
    /// (TAOM, Living Economy, Fourberie), and Client optional mods, which the server leaves out of its join check
    /// inside that module. The launch refuses each of these without it.
    /// </summary>
    public static IReadOnlyList<string> SyncNeededFor(IReadOnlyCollection<string> moduleIds, bool hasClientOptional)
    {
        var needs = new List<string>();
        if (TaomLaunchPolicy.SyncProblem(moduleIds, false) is not null) needs.Add("TAOM");
        if (LivingEconomyLaunchPolicy.SyncProblem(moduleIds, false) is not null) needs.Add("Living Economy");
        if (FourberieLaunchPolicy.SyncProblem(moduleIds, false) is not null) needs.Add("Fourberie");
        if (hasClientOptional) needs.Add("Client optional mods");
        return needs;
    }

    /// <summary>
    /// What Create writes. <paramref name="Server"/> is the Server tab settings to store, null when unchanged.
    /// <paramref name="GenerateWithMods"/> is null when the profile's tick box is left alone (no
    /// mods to generate with, or TAOM, which generates either way); <paramref name="ModConfig"/> is mod-config.json
    /// path and raw JSON value pairs for <see cref="ModConfig.Apply"/>, empty when nothing there changes.
    /// </summary>
    public sealed record Changes(string SaveName, bool? GenerateWithMods, IReadOnlyList<(string Path, string RawValue)> ModConfig,
        ServerChoices? Server = null);

    /// <summary>
    /// Whether launching with <paramref name="saveName"/> makes a new world: there is no save name yet, or no save of
    /// that name on disk. A save that exists is loaded as it is, and nothing in this box applies to it.
    /// </summary>
    public static bool Asks(string? saveName, Func<string, bool> saveExists) =>
        string.IsNullOrWhiteSpace(saveName) || !saveExists(saveName.Trim());

    /// <summary>Whether the world is generated in an engine run with the mods loaded, rather than copied from Coop's template.</summary>
    public static bool Generates(Current current, Answer answer) => current.IsTaom || (current.HasMods && answer.GenerateWithMods);

    /// <summary>Whether the box offers War Sails at all: only when this Coop build can run it.</summary>
    public static bool OffersWarSails(Current current) => current.BuildCanRunWarSails;

    /// <summary>Records whether the new-world box offers War Sails, and why, with what the answer was based on.</summary>
    public static void RecordWarSails(Current current, ServerPaths paths)
    {
        var inPackage = Directory.Exists(Path.Combine(paths.StockModulesRoot, SaveWarSailsCheck.WarSailsModuleId));
        var template = Config.ModConfig.TemplatePath(paths);
        var reason = current.BuildCanRunWarSails
            ? current.HostHasWarSails != false ? "This Coop server can run War Sails." : "This Coop server can run War Sails, but this PC's game doesn't have War Sails, so the box starts unticked."
            : !inPackage ? "This Coop server's package has no War Sails: it is a build for a Bannerlord version before v1.5.7."
            : template is null ? "This Coop server's package has no gameplay settings file to read War Sails from."
            : "This Coop server's gameplay settings have no War Sails switch: it is a build for a Bannerlord version before v1.5.7.";
        DecisionRecord.Shown("host.newWorld.warSails", current.BuildCanRunWarSails, reason,
            ("serverCoop", ModderLords.Core.CoopDownload.CoopInstaller.ServerCoopVersion(paths.DedicatedServerRoot)),
            ("warSailsInPackage", inPackage), ("gameplayTemplate", template), ("serverHasItOn", current.WarSailsOn),
            ("gameHasWarSails", current.HostHasWarSails));
    }

    /// <summary>
    /// Whether the box starts with War Sails ticked: when the server has it on, unless the host's own game lacks it.
    /// Coop's server package ships War Sails whether or not anyone owns it, so a host without the DLC would otherwise
    /// make a world they cannot join.
    /// </summary>
    public static bool StartsWithWarSails(Current current) =>
        current.BuildCanRunWarSails && current.WarSailsOn && current.HostHasWarSails != false;

    /// <summary>Whether the host's game (its root folder) has War Sails installed; null when there is no game folder.
    /// Steam installs the DLC's module folder only for an owner.</summary>
    public static bool? GameHasWarSails(string? gameRoot) =>
        string.IsNullOrEmpty(gameRoot) || !Directory.Exists(gameRoot) ? null
            : Directory.Exists(Path.Combine(gameRoot, "Modules", SaveWarSailsCheck.WarSailsModuleId));

    /// <summary>
    /// Why Create cannot go ahead with <paramref name="answer"/>, or null when it can. The box shows this and keeps
    /// Create disabled until the host fixes it. The text is English and a format: <c>{0}</c> is the save name and
    /// <c>{1}</c> the list of what needs Settings sync, so the box can translate it before filling it in.
    /// </summary>
    public static string? Problem(Current current, Answer answer, Func<string, bool> saveExists)
    {
        var problem = ProblemCore(current, answer, saveExists);
        DecisionRecord.Allowed("host.newWorld.create", problem is null,
            problem is null ? "The new world can be created." : Fill(problem, answer.SaveName.Trim(), string.Join(", ", current.SyncNeededBy ?? [])),
            ("save", answer.SaveName), ("warSails", answer.WarSails), ("generate", Generates(current, answer)), ("settingsSync", answer.Server?.SettingsSync));
        return problem;
    }

    private static string Fill(string format, params object[] args)
    {
        try { return string.Format(format, args); }
        catch (FormatException) { return format; }
    }

    private static string? ProblemCore(Current current, Answer answer, Func<string, bool> saveExists)
    {
        var name = answer.SaveName.Trim();
        try { SavePreparer.ValidateSaveName(name); }
        catch (ArgumentException e) { return e.Message; }
        if (saveExists(name))
            return "A save called '{0}' already exists. Pick another name for the new world, or pick that save on the Saves list to load it.";
        // A world copied from the plain template has no NavalDLC in its header, and Coop stops a server whose save and
        // setting disagree (exit code 9). Generating loads War Sails with the rest, and so does the War Sails template.
        if (answer.WarSails && current.BuildCanRunWarSails && !Generates(current, answer) && !current.HasWarSailsTemplate)
            return current.HasMods
                ? "This Coop server has no War Sails template world, so a world with War Sails has to be made with your mods. Tick \"Make the world with your mods\", or turn War Sails off."
                : "This Coop server has no War Sails template world, so it cannot make a new world with War Sails. Turn War Sails off, or update the Coop server.";
        // The launch would refuse these anyway, after the host had already been through this box: say so here.
        if (answer.Server is { SettingsSync: false } && current.SyncNeeds.Count > 0)
            return "{1} need Settings sync on: every player loads that support from the ModderLords.Compat module. Tick Settings sync.";
        return null;
    }

    /// <summary>
    /// What Create writes for <paramref name="answer"/>: only what differs from <paramref name="current"/>, and in
    /// mod-config.json only keys the file has (<paramref name="configHas"/>), as the Gameplay tab edits only the rows
    /// it shows. Coop builds differ in which difficulty options they carry.
    /// </summary>
    public static Changes ChangesFor(Current current, Answer answer, Func<string, bool> configHas)
    {
        bool? generate = current.HasMods && !current.IsTaom && answer.GenerateWithMods != current.GenerateWithMods
            ? answer.GenerateWithMods : null;
        var config = new List<(string, string)>();
        if (current.BuildCanRunWarSails && answer.WarSails != current.WarSailsOn)
            config.Add(("modOptions.warSails", answer.WarSails ? "true" : "false"));
        if (!answer.DifficultyPreset.Equals(current.DifficultyPreset, StringComparison.OrdinalIgnoreCase))
            foreach (var (path, value) in DifficultyPresets.ValuesFor(answer.DifficultyPreset).Where(v => configHas(v.Path)))
                config.Add((path, ModConfig.Encode(System.Text.Json.JsonValueKind.String, value)));
        var server = answer.Server is { } picked && picked with { ServerName = picked.ServerName.Trim() } != current.ServerNow
            ? picked with { ServerName = picked.ServerName.Trim() } : null;
        return new Changes(answer.SaveName.Trim(), generate, config, server);
    }

    /// <summary>The name offered when the profile has none: the same one an unnamed launch would get.</summary>
    public static string NewSaveName(bool isTaom, DateTime now) => (isTaom ? "taom_" : "world_") + now.ToString("yyyyMMdd_HHmmss");
}
