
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
/// The one place that turns a Profile into a running engine: resolve paths, discover modules, pick sources, compute
/// the order, apply the overlay, render server-config.json, prepare the save, build the plan, start the process.
/// Used by both the CLI and the app so they cannot drift.
/// </summary>
public sealed class LaunchSession
{
    public const int DefaultCreateWorldTimeoutSeconds = 900;

    /// <summary>
    /// Optional bundle root used by diagnostics to run the shared launch code with a packaged release's hook and
    /// compatibility modules. Normal app and CLI launches leave this null, which keeps the existing AppContext lookup.
    /// </summary>
    public static string? BundledRoot { get => CompatReleaseStore.BundledRoot; set => CompatReleaseStore.BundledRoot = value; }

    public sealed record Prepared(
        ServerPaths Paths,
        ModuleCatalog Catalog,
        IReadOnlyList<ModSelection> Selections,
        LoadOrder.Result Order,
        OverlayPlan OverlayPlan,
        LaunchPlan Plan,
        IReadOnlyList<string> Messages)
    {
        /// <summary>Mods each player may run or not; never on the server (<see cref="ServerRole.ClientOptional"/>).</summary>
        public IReadOnlyList<ModSelection> ClientOptional { get; init; } = [];

        /// <summary>The engine-agnostic half of this launch, for the code shared with the client path.</summary>
        public ModuleSelectionResult Modules => new(Catalog, Selections, Order) { ClientOptional = ClientOptional };
        public ModderLords.Analysis.CompatibilityPlan? OperationPlan { get; init; }

        /// <summary>Why a real launch would refuse to start. Only a preview has any: a launch throws the first instead.</summary>
        public IReadOnlyList<string> Refusals { get; init; } = [];
    }

    public sealed record HeadlessContent(IReadOnlyDictionary<string, string> AssetPaths, IReadOnlyDictionary<string, string> MapPaths);

    /// <summary>Submodule class types that survive DependencyOnly, from the compat database (MCM's settings core when no DB ships).</summary>
    public static IReadOnlyCollection<string> KeepForDependencyOnly => CompatDb.Current.KeepForDependencyOnly();

    public static ServerPaths ResolvePaths(Profile profile) => ResolvePaths(profile, out _);

    /// <summary>
    /// The server package this profile hosts from. It follows the game installed here: a Coop server runs one game
    /// version, and the players' games (this PC's among them) have to be on it. <paramref name="note"/> says when the
    /// package is not the profile's own folder, or when none here runs this game.
    /// </summary>
    public static ServerPaths ResolvePaths(Profile profile, out string? note) =>
        TryResolvePaths(profile, out note) ?? throw new InvalidOperationException(NoServerMessage);

    /// <summary>What to tell someone whose PC has no Coop dedicated server for this profile.</summary>
    public const string NoServerMessage =
        "No Coop dedicated server found. Click Updates to download it, or point Folders… at one you already have (the Steam Workshop's Coop item includes one).";

    /// <summary><see cref="ResolvePaths(Profile, out string?)"/>, or null when no server package is installed.</summary>
    public static ServerPaths? TryResolvePaths(Profile profile, out string? note)
    {
        var gameRoot = profile.GameRoot ?? ModuleCatalog.FindGameRoot(ServerPaths.SteamLibraries().ToList());
        var choice = ServerPaths.ChooseRoot(profile.DedicatedServerRoot, gameRoot);
        LaunchDecisions.RecordServerChoice(profile, gameRoot, choice);
        note = choice.Note;
        return choice.Root is { } root ? ServerView.For(ServerPaths.Create(root)) : null;
    }

    /// <summary>
    /// The server package's own modules that the engine loads. Coop's v1.5.7 server packages carry War Sails
    /// (NavalDLC), and their host loads it only when <c>modOptions.warSails</c> in mod-config.json is true, which it is
    /// not by default. Loaded anyway, Coop stops the server with exit code 10, before any module starts (2026-11-19).
    /// </summary>
    public static List<DiscoveredModule> ServerStock(ModuleCatalog catalog, ServerPaths paths)
    {
        var warSails = WarSailsOn(paths);
        return catalog.Modules.Where(m => m.IsStock && (warSails || !OfficialModules.IsDlc(m.Id))).ToList();
    }

    /// <summary>
    /// Whether the host turned War Sails on in mod-config.json: the CoopData copy, or the package's template while
    /// there is none. Read only: unlike <see cref="ModConfig.Read"/>, this never creates the CoopData copy.
    /// </summary>
    public static bool WarSailsOn(ServerPaths paths)
    {
        var file = File.Exists(paths.ModConfigPath) ? paths.ModConfigPath : ModConfig.TemplatePath(paths);
        if (file is null) return false;
        try
        {
            return CommentedJson.Leaves(File.ReadAllText(file))
                .Any(l => l.Path.Equals("modOptions.warSails", StringComparison.OrdinalIgnoreCase) && l.RawValue == "true");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return false; }
    }

    public static ModuleCatalog Scan(Profile profile, ServerPaths paths, out string? gameRoot)
    {
        var libraries = ServerPaths.SteamLibraries().ToList();
        gameRoot = profile.GameRoot ?? ModuleCatalog.FindGameRoot(libraries);
        return ModuleCatalog.Scan(paths.StockModulesRoot, gameRoot, libraries, profile.CustomModRoots);
    }

    /// <summary>Picks a concrete folder for each enabled profile mod. Shared with the client launch path.</summary>
    public static IReadOnlyList<ModSelection> Select(Profile profile, ModuleCatalog catalog, List<string> messages)
        => ModuleSelector.Select(profile, catalog, messages, ModuleSelector.ModuleSide.Server)
            .Where(s => s.Role != ServerRole.ClientOptional && !ClientManifest.CoopClientModuleIds.Contains(s.Module.Id) &&
                !catalog.Modules.Any(m => m.IsStock && m.Id.Equals(s.Module.Id, StringComparison.OrdinalIgnoreCase))).ToList();

    /// <summary>
    /// The profile's Client optional mods that are installed on this PC, as a player's game would load them. The
    /// server takes no copy of them: only their ids, to leave out of the join check (<see cref="ClientOptionalMods"/>).
    /// </summary>
    public static IReadOnlyList<ModSelection> SelectClientOptional(Profile profile, ModuleCatalog catalog)
        => ModuleSelector.Select(profile, catalog, new List<string>(), ModuleSelector.ModuleSide.Client)
            .Where(s => s.Role == ServerRole.ClientOptional && !ClientManifest.CoopClientModuleIds.Contains(s.Module.Id) &&
                !ClientManifest.IsServerOnly(s.Module.Id) &&
                !catalog.Modules.Any(m => m.IsStock && m.Id.Equals(s.Module.Id, StringComparison.OrdinalIgnoreCase))).ToList();

    public const string CompatModuleId = "DedicatedServer.ModderLordsCompat";
    public const string SyncModuleId = "ModderLords.Compat";

    /// <summary>
    /// The standalone Coop compat modules the launcher ships (<c>coop-compat/</c> in the repository), by the mod each
    /// one is for. Each works without ModderLords too; the launcher only puts it in place and right after its mod, on
    /// the server and, through the server's list, on every player's game. They hold no world state of their own.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> CompanionModules =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            ["BellumCivile"] = "BellumCivile.CoopCompat",
            ["BetterEconomy"] = "BetterEconomy.CoopCompat",
        };

    /// <summary>A bundled companion module, shipped under compat\ next to the executable.</summary>
    public static DiscoveredModule? LocateCompanion(string companionId) => LocateBundled(companionId);

    /// <summary>The launcher's own guard module, shipped under compat\ next to the executable.</summary>
    public static DiscoveredModule? LocateCompatModule() => LocateBundled(CompatModuleId);

    /// <summary>The shared client+server sync module, shipped under compat\ next to the executable (players install a copy).</summary>
    public static DiscoveredModule? LocateSyncModule() => LocateBundled(SyncModuleId);

    private static DiscoveredModule? LocateBundled(string id) => CompatReleaseStore.Bundled(id);

    /// <summary>
    /// ModderLords' own modules this launch would run older than the save was last played with, by the versions the game
    /// writes in the save. They keep data in the world, which an older version may not read.
    /// </summary>
    public static IReadOnlyList<(string Module, string Save, string Launch)> OlderThanSave(Profile profile, SaveHeader? save) =>
        save is null ? [] : CompatReleases.Modules
            .Select(id => (Module: id, Save: save.ModuleVersions.FirstOrDefault(v => v.Key.Equals(id, StringComparison.OrdinalIgnoreCase)).Value, Launch: LocateFor(profile, id)?.Version))
            .Where(v => v.Save is { Length: > 0 } && v.Launch is not null && SaveHeaderReader.CompareVersions(v.Launch, v.Save) < 0)
            .Select(v => (v.Module, v.Save, v.Launch!)).ToList();

    /// <summary>Adds the bundled compat modules to the selections when the profile asks for them and they are installed.</summary>
    public static IReadOnlyList<ModSelection> WithCompat(Profile profile, IReadOnlyList<ModSelection> selections, List<string> messages,
        bool requireCompat = false)
        => WithCompat(profile, selections, messages, id => LocateFor(profile, id), requireCompat);

    /// <summary>
    /// The copy of one of the launcher's own modules a profile's server runs: the release the profile chose
    /// (<see cref="Profile.CompatVersions"/>), or else the one shipped beside the exe. A choice that cannot be used falls
    /// back to the shipped one here; <see cref="CompatChoices"/> says so, and a launch stops there.
    /// </summary>
    public static DiscoveredModule? LocateFor(Profile profile, string id) =>
        CompatReleaseStore.Chosen(profile, id, out _, out _) ?? LocateBundled(id);

    /// <summary>What the profile's chosen compat versions come to for this launch; the problems stop a real one.</summary>
    private static (IReadOnlyList<string> Problems, IReadOnlyList<string> Notes) CompatChoices(Profile profile, IReadOnlyList<ModSelection> selections)
    {
        var (problems, notes) = (new List<string>(), new List<string>());
        foreach (var id in CompatReleases.Modules.Where(id => selections.Any(s => s.Module.Id.Equals(id, StringComparison.OrdinalIgnoreCase))))
        {
            var copy = CompatReleaseStore.Chosen(profile, id, out var problem, out var note);
            if (problem is not null) problems.Add(problem);
            if (note is not null) notes.Add(note);
            if (copy is not null) notes.Add($"{id}: using {copy.Version}, chosen for this profile (ModderLords came with {LocateBundled(id)?.Version ?? "none"})");
        }
        return (problems, notes);
    }

    /// <summary>
    /// As above, with the bundled-module lookup supplied (tests). The launcher's own modules always come from compat\ next
    /// to the exe, or from the release the profile chose: recipes.json is written beside the server's copy, so a copy a profile ticked — usually the one Launch client installed
    /// into the game's Modules on a machine that also hosts — would load on the server without the recipe.
    /// </summary>
    /// <param name="requireCompat">
    /// That this launch cannot work without the compat module, whatever the profile's Server-guards tick says.
    /// World creation is the case: <c>WorldCreator</c> lives in that module and is the only thing that reads
    /// MODDERLORDS_CREATE_WORLD, so without it the variables are set and nobody acts on them. Measured 2026-09-19:
    /// a profile with guards off asked for a generated world, got no creation pass at all, and the process silently
    /// carried on as an ordinary server hosting a template world instead.
    /// </param>
    public static IReadOnlyList<ModSelection> WithCompat(Profile profile, IReadOnlyList<ModSelection> selections, List<string> messages,
        Func<string, DiscoveredModule?> locateBundled, bool requireCompat = false)
    {
        var list = new List<ModSelection>();
        foreach (var s in selections)
        {
            var own = BundledIds.Contains(s.Module.Id) ? locateBundled(s.Module.Id) : null;
            if (own is null) { list.Add(s); continue; }
            if (!SameFolder(own.FolderPath, s.Module.FolderPath))
                messages.Add($"{s.Module.Id}: the server uses the launcher's own copy, not the one ticked in the profile ({s.Module.FolderPath})");
            list.Add(new ModSelection(own, ServerRole.AsShipped));
        }
        if ((profile.CompatGuards || requireCompat) && !list.Any(s => s.Module.Id.Equals(CompatModuleId, StringComparison.OrdinalIgnoreCase)))
        {
            var compat = locateBundled(CompatModuleId);
            if (compat is null)
                messages.Add(requireCompat && !profile.CompatGuards
                    ? "WARNING generating a world needs the compat module, but it is missing next to the launcher; the world cannot be generated"
                    : "server guards requested but the compat module is missing next to the launcher; continuing without it");
            else
            {
                list.Add(new ModSelection(compat, ServerRole.AsShipped));
                // Said out loud: the profile has guards off, and the launch is overriding that for this run.
                if (!profile.CompatGuards)
                    messages.Add($"generating a world needs {CompatModuleId}, so it is loaded for this launch even though Server guards is off");
            }
        }
        if (profile.SettingsSync && !list.Any(s => s.Module.Id.Equals(SyncModuleId, StringComparison.OrdinalIgnoreCase)))
        {
            var sync = locateBundled(SyncModuleId);
            if (sync is null) messages.Add("settings sync requested but the ModderLords.Compat module is missing next to the launcher; continuing without it");
            else list.Add(new ModSelection(sync, ServerRole.AsShipped));
        }
        AddCompanions(list, messages, locateBundled);
        return list;
    }

    /// <summary>
    /// Puts each mod's bundled companion module right after it. Both sides must load the same modules in the same
    /// order, so it goes in the server's list, and players get it from there like any other mod on it.
    /// </summary>
    private static void AddCompanions(List<ModSelection> list, List<string> messages, Func<string, DiscoveredModule?> locateBundled)
    {
        foreach (var (modId, companionId) in CompanionModules)
        {
            var at = list.FindIndex(s => s.Module.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
            if (at < 0) continue;
            if (list.FindIndex(s => s.Module.Id.Equals(companionId, StringComparison.OrdinalIgnoreCase)) is var existing and >= 0)
            {
                // A profile that ticked it (already swapped for the launcher's own copy above) keeps it, moved after its mod.
                if (existing > at) continue;
                var ticked = list[existing];
                list.RemoveAt(existing);
                list.Insert(at, ticked);
                continue;
            }
            var companion = locateBundled(companionId);
            if (companion is null)
            {
                messages.Add($"{modId}: its co-op compat module {companionId} is missing next to the launcher; {modId} runs without its co-op fixes");
                continue;
            }
            list.Insert(at + 1, new ModSelection(companion, ServerRole.AsShipped));
            messages.Add($"{modId}: added its co-op compat module {companionId} {companion.Version} after it");
        }
    }

    /// <summary>
    /// A mod whose co-op compat module runs on the server while the mod's own code does not, by the host's choice of
    /// role. Players' games run both, so the two sides differ although the mod lists match: report 00dj (2026-12-25) was
    /// Bellum Civile on Client only, where Coop refused every player over kingdom decision types only they had. A
    /// warning, not a refusal: whether players can still join depends on the mod.
    /// </summary>
    public static IEnumerable<string> CompanionWithoutMod(Profile profile, IReadOnlyList<ModSelection> selections)
    {
        foreach (var (modId, companionId) in CompanionModules)
        {
            if (!selections.Any(s => s.Module.Id.Equals(companionId, StringComparison.OrdinalIgnoreCase))) continue;
            var mod = profile.EnabledMods.FirstOrDefault(m => m.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
            if (mod?.Role is not (ServerRole.DependencyOnly or ServerRole.ClientOptional)) continue;
            yield return $"{modId} is set to {RoleLabels.For(mod.Role)}, so the server does not run it, but its co-op module {companionId} does run. " +
                         "Players' games run both, so Coop can refuse them even though their mods match, and the world is saved without " +
                         $"{modId}'s own data. Set {modId} to {RoleLabels.ServerAndClient} on the Mods tab, or turn it off.";
        }
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Everything except starting the process. Applies the overlay and writes server-config.json.</summary>
    /// <param name="scanned">
    /// A catalogue already scanned for this profile, reused only for a preview (<paramref name="applySideEffects"/>
    /// false). A real launch ignores it and scans fresh, so it can never act on a folder that has since changed.
    /// </param>
    /// <param name="allowWorldCreation">
    /// That the caller is willing and able to run a creation pass before hosting. Only <c>HostViewModel.Launch</c>
    /// is: it starts the generated plan, waits for it, and then prepares again. Everything else (previews, the CLI's
    /// dry run) passes false, and a save that has to exist is then bootstrapped from the template as before.
    /// </param>
    /// <summary>
    /// The server runs Coop's own bundled server package, which a game update does not touch; the players' games load
    /// the Coop module installed beside the game. When that module does not fit the game installed here (the players'
    /// game, usually), say so at launch: nobody on that game version can join. Null when it fits or cannot be checked.
    /// </summary>
    private static string? CoopPlayersWarning(ModuleCatalog catalog, string? gameRoot)
    {
        if (gameRoot is null) return null;
        var server = catalog.Modules.FirstOrDefault(m => m.IsStock && CoopGameSupport.IsCoop(m.Id));
        var players = catalog.Modules.Where(m => !m.IsStock && CoopGameSupport.IsCoop(m.Id) && m.HasClientBin).ToList();
        var coop = players.FirstOrDefault(m => server is not null && m.Version == server.Version) ?? players.FirstOrDefault();
        if (coop is null) return null;
        var officials = catalog.Modules.Where(m => m.Source == ModuleSourceKind.GameModules && OfficialModules.IsGameModule(m.Id));
        try { return CoopGameSupport.Warning(coop, gameRoot, officials, forHost: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static Prepared Prepare(Profile profile, bool applySideEffects = true, bool allowWorldCreation = false,
        (ModuleCatalog Catalog, string? GameRoot)? scanned = null, bool experimentalCompat = false)
    {
        if (!applySideEffects) return PrepareCore(profile, applySideEffects, allowWorldCreation, scanned, experimentalCompat);
        Prepared prepared;
        try { prepared = PrepareCore(profile, applySideEffects, allowWorldCreation, scanned, experimentalCompat); }
        catch (InvalidOperationException ex)
        {
            LaunchDecisions.RecordRefused(profile, ex);
            throw;
        }
        LaunchDecisions.RecordPrepared(profile, prepared);
        return prepared;
    }

    private static Prepared PrepareCore(Profile profile, bool applySideEffects, bool allowWorldCreation,
        (ModuleCatalog Catalog, string? GameRoot)? scanned, bool experimentalCompat)
    {
        var compatDb = CompatDb.Current;
        var messages = new List<string>();
        var refusals = new List<string>();
        void Refuse(string why)
        {
            if (applySideEffects) throw new InvalidOperationException(why);
            refusals.Add(why);
        }
        var paths = ResolvePaths(profile, out var serverNote);
        if (serverNote is not null) messages.Add(serverNote);
        var problems = paths.Validate().ToList();
        if (problems.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, problems));
        // Before anything asks which folders exist: the hook's search dirs are filtered to the ones that do.
        if (applySideEffects) ServerView.Build(paths);
        if (ServerView.Describe(paths) is { } viewNote) messages.Add(viewNote);

        string? gameRoot;
        ModuleCatalog catalog;
        if (!applySideEffects && scanned is { } previous) (catalog, gameRoot) = previous;
        else catalog = Scan(profile, paths, out gameRoot);
        messages.AddRange(catalog.Problems.Select(p => "catalog: " + p));
        messages.AddRange(catalog.ForeignServerModules.Select(ModuleCatalog.ForeignServerModuleNote));
        if (CoopPlayersWarning(catalog, gameRoot) is { } coopWarning) messages.Add(coopWarning);
        // Decided from the profile's own enabled ids, before selections resolve, because the answer changes which
        // modules are selected: a generated world needs the compat module in the list.
        var requestedIds = profile.EnabledMods.Where(m => m.Role != ServerRole.ClientOptional).Select(m => m.Id).ToList();
        var requestedCreation = allowWorldCreation && WorldCreationPolicy
            .Decide(requestedIds, profile.SaveName, name => SavePreparer.Exists(paths, name), profile.GenerateWorldWithActiveMods)
            .ShouldCreate && !string.IsNullOrWhiteSpace(profile.SaveName);
        var selections = WithCompat(profile, Select(profile, catalog, messages), messages, requireCompat: requestedCreation);
        var choices = CompatChoices(profile, selections);
        if (choices.Problems.Count > 0) Refuse(string.Join(Environment.NewLine, choices.Problems));
        messages.AddRange(choices.Problems.Select(p => "WARNING " + p));
        messages.AddRange(choices.Notes);
        selections = CompatHostCopy.Use(profile, selections, create: applySideEffects);
        // A Client optional mod that is not installed here is not missing: the server never loads it.
        var missing = profile.EnabledMods.Where(pm => pm.Role != ServerRole.ClientOptional &&
            !ClientManifest.CoopClientModuleIds.Contains(pm.Id) &&
            !selections.Any(s => s.Module.Id.Equals(pm.Id, StringComparison.OrdinalIgnoreCase)) &&
            !catalog.Modules.Any(m => m.IsStock && m.Id.Equals(pm.Id, StringComparison.OrdinalIgnoreCase)))
            .Select(pm => pm.Id).ToList();
        if (missing.Count > 0) Refuse("Missing selected mods: " + string.Join(", ", missing) +
            ". Download them and Rescan, or untick them. The imported list has been kept.");

        // Client optional: by id, from the profile, so a mod the host has not installed still counts for the players
        // who have. The join check is relaxed inside ModderLords.Compat, so without that module on the server a
        // player running one of these would simply be refused.
        var optionalIds = ClientOptionalMods.Ids(profile.EnabledMods.Where(m => m.Role == ServerRole.ClientOptional).Select(m => m.Id));
        var clientOptional = SelectClientOptional(profile, catalog);
        if (optionalIds.Count > 0)
        {
            messages.Add($"client optional: {string.Join(", ", optionalIds)} {(optionalIds.Count == 1 ? "is" : "are")} not loaded or listed on the server; "
                + "players may join with or without " + (optionalIds.Count == 1 ? "it" : "them"));
            if (!selections.Any(s => s.Module.Id.Equals(SyncModuleId, StringComparison.OrdinalIgnoreCase)))
            {
                var problem = $"{RoleLabels.ClientOptional} mods need Settings sync on: the server leaves them out of its join check inside the "
                    + $"{SyncModuleId} module, which it loads only with Settings sync. Turn it on in the Server tab, or give "
                    + $"{string.Join(", ", optionalIds)} another role.";
                Refuse(problem);
                messages.Add("WARNING " + problem);
            }
        }

        // A curated "Broken" verdict has to reach the console before the engine starts. It was only ever a badge on
        // the Mods tab, so a mod known to hang the server looked no different from any other at launch -- which cost
        // two fifteen-minute stalls before anyone connected the two. A warning, not a refusal: the verdict is a
        // record of what was observed, and overruling it is the user's call.
        foreach (var s in selections)
            if (compatDb.Find(s.Module.Id) is { Verdict: CompatVerdict.Broken } broken)
                messages.Add($"WARNING {s.Module.Id} is recorded as Broken on the Coop server" +
                             (string.IsNullOrWhiteSpace(broken.Notes) ? "." : ": " + broken.Notes));

        foreach (var problem in CompanionWithoutMod(profile, selections)) messages.Add("WARNING " + problem);

        // Also not judgement calls: a TAOM install with its content missing, or a TAOM launch without the module that
        // carries ModderLords' TAOM support. Both would start and then fail in ways that look like co-op bugs.
        var taomProblems = TaomLaunchPolicy.InstallProblems(selections.Select(s => (s.Module.Id, s.Module.FolderPath))).ToList();
        if (TaomLaunchPolicy.SyncProblem(selections.Select(s => s.Module.Id), profile.SettingsSync) is { } taomSync) taomProblems.Add(taomSync);
        // Same for Living Economy: its co-op layer is in that module too (docs/LIVING-ECONOMY-LAYER.md).
        if (LivingEconomyLaunchPolicy.SyncProblem(selections.Select(s => s.Module.Id), profile.SettingsSync) is { } leSync) taomProblems.Add(leSync);
        // And Fourberie (docs/FOURBERIE-LAYER-PLAN.md).
        if (FourberieLaunchPolicy.SyncProblem(selections.Select(s => s.Module.Id), profile.SettingsSync) is { } fbSync) taomProblems.Add(fbSync);
        foreach (var problem in taomProblems)
        {
            Refuse(problem);
            messages.Add("WARNING " + problem);
        }
        if (LivingEconomyLaunchPolicy.ServerOnlyLogicProblem(ServerOnlyMods(profile, experimentalCompat)) is { } leServerOnly)
            messages.Add("WARNING " + leServerOnly);
        if (FourberieLaunchPolicy.ServerOnlyLogicProblem(ServerOnlyMods(profile, experimentalCompat)) is { } fbServerOnly)
            messages.Add("WARNING " + fbServerOnly);

        // The one decision both halves of world creation read: this block's messages, and the EnsureExists guard
        // further down. Computing it once is what keeps them from disagreeing about whether a world is being made.
        var moduleIds = selections.Select(s => s.Module.Id).ToList();
        // Counted from the profile's enabled mods, not the resolved selections: the selections include modules the
        // launcher adds itself (compat, sync) and exclude any that failed to resolve, so the two disagreed - one
        // launch said "8 active mod(s)" and "9 active mod(s)" two lines apart. The user's tick list is the honest number.
        var creation = WorldCreationPolicy.Decide(requestedIds, profile.SaveName,
            name => SavePreparer.Exists(paths, name), profile.GenerateWorldWithActiveMods);
        var willCreateWorld = allowWorldCreation && creation.ShouldCreate && !string.IsNullOrWhiteSpace(profile.SaveName);

        var taomSaveMessage = TaomLaunchPolicy.MessageFor(moduleIds, profile.SaveName,
            name => SavePreparer.Exists(paths, name));
        if (taomSaveMessage is not null)
        {
            var canCreate = willCreateWorld && TaomLaunchPolicy.HasCompleteRecipe(moduleIds);
            if (!canCreate) Refuse(taomSaveMessage);
            // One or the other, never both. Printing the "create it in Bannerlord and import it" advice directly
            // under "this will be created automatically" told the user to do work the launcher was about to do.
            if (canCreate) messages.Add("TAOM: this campaign will be created automatically before the server starts");
            else messages.Add("TAOM: " + taomSaveMessage);
        }
        else if (creation.Message is { } creationMessage)
        {
            // Suppressed when the caller cannot act on it: a preview saying "will be generated" about a run it is not
            // going to make would be a lie. The vanilla-template warning is printed either way — it is true either way.
            if (willCreateWorld || !creation.ShouldCreate) messages.Add(creationMessage);
        }

        // The silent one. AsShipped over a manifest that excludes itself from dedicated servers means the engine
        // skips the mod's code and the launcher strips nothing, so nothing anywhere says the mod is inert - while
        // the save header goes on listing it. This is what cost six launches on 2026-09-19 chasing RBM Campaign.
        foreach (var selection in selections.Where(s => s.Role == ServerRole.AsShipped))
        {
            var manifest = Path.Combine(selection.Module.FolderPath, "SubModule.xml");
            if (!File.Exists(manifest)) continue;
            string xml;
            try { xml = File.ReadAllText(manifest); } catch (IOException) { continue; }
            if (!ManifestRewriter.IsExcludedFromDedicatedServer(xml)) continue;
            messages.Add($"WARNING {selection.Module.Id} is As-shipped {RoleLabels.OnModsTab(ServerRole.AsShipped)}, and its manifest excludes it from dedicated " +
                         "servers (DedicatedServerType=none), so the engine will load none of its code. The module " +
                         $"still appears in the load order and in any save header written here. Set it to {RoleLabels.InLog(ServerRole.Run)} to load " +
                         "it anyway" + (willCreateWorld ? " - without it, whatever it would set up at campaign creation will be missing from this world." : "."));
        }

        // What DependencyOnly costs, said at the one moment it matters. A mod whose code is not loaded cannot run
        // its creation-time setup, so the generated world is missing whatever that setup would have built - and
        // nothing said so: RBM Campaign's economy pass was found missing only by playing the world and reading the
        // mod's own complaint. The load-order entry being present is what makes this invisible; the save header
        // lists the mod either way.
        if (willCreateWorld)
        {
            var silent = profile.EnabledMods.Where(m => m.Role == ServerRole.DependencyOnly).Select(m => m.Id).ToList();
            if (silent.Count > 0)
                messages.Add($"note: {string.Join(", ", silent)} {(silent.Count == 1 ? "is" : "are")} {RoleLabels.InLog(ServerRole.DependencyOnly)}, so " +
                             $"{(silent.Count == 1 ? "its" : "their")} code will not run while this world is generated. " +
                             "Anything one of them would set up at campaign creation will be missing from it, even though " +
                             "the save header lists the module.");
        }

        // Refused before the engine starts, because the alternative is a crash five seconds in with no explanation
        // attached to it: four launches were spent on 2026-09-19 narrowing this down one module at a time.
        if (ClientStackPolicy.Problem(profile) is { } clientStackProblem)
        {
            Refuse(clientStackProblem);
            messages.Add("WARNING " + clientStackProblem);
        }
        if (ClientStackPolicy.Warning(profile) is { } clientStackWarning) messages.Add(clientStackWarning);

        // Refused, not warned: the old warning was one line in a long console, and on 2026-09-14 a TAOM host and join ran
        // with a generated recipe that no peer ever loaded. Ticking Server-only logic asks for gating; without Settings sync
        // it silently does nothing.
        if (ServerOnlyLogicProblem(profile, selections.Select(s => s.Module.Id), experimentalCompat) is { } serverOnlyProblem)
        {
            Refuse(serverOnlyProblem);
            messages.Add("WARNING " + serverOnlyProblem);
        }
        if (IgnoredServerOnlyTicks(profile, selections.Select(s => s.Module.Id), experimentalCompat) is { Count: > 0 } ignored)
            messages.Add($"experimental compatibility is off: Server-only logic for {string.Join(", ", ignored)} is ignored (Server tab, Advanced)");

        var stock = ServerStock(catalog, paths);
        var order = LoadOrder.Compute(stock, selections.Select(s => s.Module).ToList(), profile.Mods.Select(m => m.Id).ToList(),
            policy: profile.ManualLoadOrder ? LoadOrder.OrderPolicy.Manual : LoadOrder.OrderPolicy.Suggest,
            knownToFollowCoop: compatDb.ClientFollowsCoop());
        messages.AddRange(order.Issues.Select(i => "order: " + i));

        var overlayRoot = ProfileStore.OverlayDirFor(profile.Name);
        var content = PrepareHeadlessContent(overlayRoot, selections, applySideEffects, messages);
        var headlessAssets = content.AssetPaths;
        var headlessMaps = content.MapPaths;
        var overlayPlan = OverlayPlanner.Plan(overlayRoot, paths.ModulesRoot, selections,
            headlessAssetPaths: headlessAssets, headlessMapPaths: headlessMaps, record: compatDb.Find,
            profileExcludedFolders: ProfileExcludedFolders(profile));
        // The planner's warnings (a Run mod that declares itself client-only and reaches for the render stack) have to
        // reach the launch messages: the CLI prints plan notes itself, the app only ever sees this list.
        foreach (var e in overlayPlan.Entries)
            foreach (var n in e.Notes.Where(n => n.StartsWith("WARNING", StringComparison.Ordinal)))
                messages.Add($"{e.Selection.Module.Id}: {n}");
        // Leaving folders out is an experiment a host runs to find out what hangs their server, so the log has to
        // show what the experiment was: which copy of the mod the server read and what it was not shown. Only mods
        // that asked for it get a line; one per mod on every launch would bury the lines that mean something.
        foreach (var e in overlayPlan.Entries)
        {
            foreach (var n in e.Notes.Where(n => n.StartsWith(OverlayPlanner.LeftOutNote, StringComparison.Ordinal)))
                messages.Add($"{e.Selection.Module.Id}: server uses {e.Selection.Module.FolderPath}; {n}");
            foreach (var n in e.Notes.Where(n => n.StartsWith(OverlayPlanner.NotLeftOutNote, StringComparison.Ordinal)))
                messages.Add($"{e.Selection.Module.Id}: {n}");
        }

        var extraEnv = new Dictionary<string, string>();
        foreach (var kv in HeadlessMapEnvironment(headlessMaps)) extraEnv[kv.Key] = kv.Value;
        if (optionalIds.Count > 0) extraEnv[ClientOptionalMods.Variable] = ClientOptionalMods.Format(optionalIds);
        if (selections.Count > 0)
        {
            var hook = HookSetup.LocateHook();
            if (hook is null) messages.Add("ModderLords.Hook.dll is missing next to the launcher; mods with helper DLLs will fail to load");
            else foreach (var kv in HookSetup.Environment(hook, HookSetup.SearchDirs(paths, overlayPlan.Entries, gameRoot), sidecarPath: HookSetup.SidecarPathFor(DateTime.Now), desktopDir: HookSetup.DesktopFrameworkDir(gameRoot))) extraEnv[kv.Key] = kv.Value;
        }
        // Host-side live MCM edits: the sync module polls this directory (see Live/LiveSettingsClient). Only meaningful
        // when the module is loaded, so it is tied to SettingsSync; a fresh dir per launch so nothing stale is shown.
        if (profile.SettingsSync)
        {
            var liveDir = Live.LiveProtocol.LiveDirFor(profile.Name);
            extraEnv[Live.LiveProtocol.EnvVar] = liveDir;
            if (applySideEffects)
            {
                Live.LiveProtocol.Reset(liveDir);
                var (overrides, compatDefaults) = Live.CompatSettingsDefaults.Merge(Live.SettingsOverridesStore.Load(profile.Name), ModDefaultSettings(selections, compatDb));
                foreach (var d in compatDefaults)
                    messages.Add($"{d.ModId}: compat database sets {d.SettingsId}.{d.PropId} = {d.Value} for co-op (override it in Mod settings to change)");
                if (!overrides.IsEmpty)
                {
                    Live.SettingsOverridesStore.WriteToLiveDir(liveDir, overrides);
                    messages.Add($"mod settings: {overrides.Count} override(s) in {overrides.Objects.Count} settings object(s) staged; applied once the server has loaded");
                }
            }
        }
        else
        {
            // The defaults travel through settings sync; without it the server would get them and clients would not.
            foreach (var (modId, defaults) in ModDefaultSettings(selections, compatDb))
                messages.Add($"WARNING {modId}: the compat database needs settings sync for {string.Join(", ", defaults.SelectMany(o => o.Value.Keys.Select(p => o.Key + "." + p)))}; turn Settings sync on");
        }

        // Mods that detect co-op by module id carry their own list and miss the id this Coop loads under (TAOM.Dependencies
        // lists "Coop"; the Workshop build is "CoopNightly"), so every peer runs their single-player paths. The compat
        // database names the lines each needs. The mod's own folder is edited: the client reads that copy, and the
        // overlay mirrors top-level files from it for the server when it is applied below.
        if (applySideEffects)
        {
            var tokens = new Dictionary<string, string>
            {
                [EnsureLinesApplier.CoopModuleIdToken] = catalog.Modules.FirstOrDefault(m => m.IsStock && m.FolderName == "Coop")?.Id ?? "CoopNightly",
            };
            foreach (var s in selections)
                if (compatDb.Find(s.Module.Id) is { EnsureLines.Count: > 0 } rec)
                    foreach (var m in EnsureLinesApplier.Apply(s.Module.FolderPath, rec.EnsureLines, tokens))
                        messages.Add($"{s.Module.Id}: {m}");
        }

        if (applySideEffects)
        {
            var applier = new OverlayApplier { KeepForDependencyOnly = compatDb.KeepForDependencyOnly() };
            var result = applier.Apply(overlayPlan);
            foreach (var a in result.Applied) foreach (var c in a.ManifestChanges) messages.Add($"{a.ModuleId}: {c}");
            foreach (var r in result.Removed) messages.Add("removed stale junction " + r);
            foreach (var w in result.Warnings) messages.Add("WARNING " + w);
            // Refused, not warned. The module list still names these mods and the engine skips a listed module it
            // cannot find without saying so: on 2026-10-05 a host on an exFAT drive had all eight links fail, the
            // server came up vanilla, and the first sign was a player being rejected for the mods it did not load.
            if (result.Failed.Count > 0)
                throw new InvalidOperationException(
                    $"Could not link {result.Failed.Count} mod(s) into the dedicated server, so it would start without them:" +
                    Environment.NewLine + string.Join(Environment.NewLine, result.Failed));
            foreach (var s in selections)
            {
                var pm = profile.Mods.FirstOrDefault(m => m.Id.Equals(s.Module.Id, StringComparison.OrdinalIgnoreCase));
                if (pm is not null) pm.LastVersion = s.Module.Version;
            }

            // Always called, both ways: a launch without a map mod has to put SandBox's original cache back.
            var cacheModules = selections.Select(s => s.Module).ToList();
            var cache = DistanceCacheOverride.Sync(paths, cacheModules, DistanceCacheOverride.Needed(cacheModules));
            messages.AddRange(cache.Messages);

            ServerConfig.Write(paths, profile.SaveName, profile.Server);
            WriteRecipes(profile, selections, messages, experimentalCompat);
            // Skipped only when a creation pass is about to write this save itself. Bootstrapping it from the
            // template first would make the creation pass refuse: it will not overwrite a save that exists.
            if (!string.IsNullOrWhiteSpace(profile.SaveName) && !willCreateWorld)
            {
                var prep = SavePreparer.EnsureExists(paths, profile.SaveName);
                if (prep.CreatedFromTemplate) messages.Add($"save '{profile.SaveName}' did not exist; created a fresh world from {prep.TemplateUsed}");
            }
        }

        // Pre-flight: does the world we are about to load actually match the modules we are about to run? Warn only —
        // outside applySideEffects too, so --dry-run reports it without the save having to be created first.
        // The template is passed so the check still fires when the save has not been created yet — which is every
        // --dry-run, and every first launch of a new profile. Without it the most common mismatch of all (a brand
        // new world stamped from the vanilla template under a heavily modded load order) was reported only after
        // the file had already been written, and not at all in dry-run.
        // The template is withheld when a world is being generated: FreshWorldMessages would otherwise announce a
        // bootstrap from default_new_game.sav that is not going to happen, and advise running create-world - which
        // is exactly what this launch is doing. It contradicted the generation messages three lines above it.
        // Mods that replace the campaign map: a version change on one of these is the one worth a WARNING.
        var mapModuleIds = new HashSet<string>(
            selections.Where(s => Directory.Exists(Path.Combine(s.Module.FolderPath, "SceneObj", "Main_map"))).Select(s => s.Module.Id),
            StringComparer.OrdinalIgnoreCase);
        var saveMessages = SaveModuleCheck.MessagesForLaunch(
            paths.SavesDir, profile.SaveName, PlannedCommunityVersions(selections),
            willCreateWorld ? null : SavePreparer.FindTemplate(paths), mapModuleIds);
        messages.AddRange(saveMessages);
        // The warning above is true and stays, but a host who has just made a mod Client optional would read it as
        // something having gone wrong. Say which of the named mods are missing on purpose.
        var optionalInSave = optionalIds.Where(id => saveMessages.Any(m => m.Contains("not in this launch", StringComparison.Ordinal)
            && System.Text.RegularExpressions.Regex.IsMatch(m, @"(?<![\w.])" + System.Text.RegularExpressions.Regex.Escape(id) + @"(?![\w.])"))).ToList();
        if (optionalInSave.Count > 0)
            messages.Add($"note: {string.Join(", ", optionalInSave)} {(optionalInSave.Count == 1 ? "was" : "were")} on the server when this save was made and "
                + $"{(optionalInSave.Count == 1 ? "is" : "are")} now {RoleLabels.ClientOptional}, so the save names {(optionalInSave.Count == 1 ? "it" : "them")}. "
                + "A mod that only changes what a player sees keeps nothing in a save; if this one does keep something, give it its old role back.");

        ModderLords.Analysis.CompatibilityPlan? operationPlan = null;
        // Full operation analysis is explicit in the UI. Launch performs it when an approved managed adapter
        // is relevant; unvalidated contracts cannot alter a running game merely by being discovered.
        var eligibleOperations = ModderLords.Analysis.CompatibilityPlanner.BundledContracts().Any(c => c.Provider == "ModderLords" &&
            ((c.OfflineValidated && c.RuntimeValidated) || ModderLords.Operations.OperationValidationMode.Allows(c.Id)) &&
            selections.Any(s => s.Module.Id == c.Module));
        if (profile.AutomaticCompatibility && eligibleOperations)
        {
            var request = OperationAnalysisService.CreateRequest(profile, new(catalog, selections, order), gameRoot ?? "", paths.ServerBin);
            var operationReport = OperationAnalysisService.Analyze(request);
            operationPlan = operationReport.Plan;
            foreach (var decision in operationPlan.Contracts) messages.Add($"operations: {decision.Contract.Operation}: {decision.Decision} — {decision.Reason}");
            if (operationPlan.RequiresRuntime)
            {
                if (!profile.SettingsSync) throw new InvalidOperationException("Validated operations require the shared compatibility module. Enable Settings sync or disable Automatic validated contracts for diagnostic-only launching.");
                if (applySideEffects)
                {
                    var operationPath = OperationPreparation.Stage(operationPlan, Path.Combine(paths.DataDir, "operation-sessions"));
                    extraEnv[OperationPreparation.PlanEnvironmentVariable] = operationPath;
                    extraEnv[OperationPreparation.InputsEnvironmentVariable] = OperationPreparation.StageInputs(operationReport, Path.GetDirectoryName(operationPath)!);
                }
            }
        }
        if (!string.IsNullOrWhiteSpace(profile.SaveName) && !willCreateWorld)
            ApplyCharacterTakeover(SavePreparer.SavePath(paths, profile.SaveName),
                selections.Any(s => s.Module.Id.Equals(SyncModuleId, StringComparison.OrdinalIgnoreCase)), extraEnv, messages);
        if (!string.IsNullOrWhiteSpace(profile.Server.ServerName))
        {
            if (profile.CompatGuards) extraEnv["MODDERLORDS_SERVER_NAME"] = profile.Server.ServerName.Trim();
            else messages.Add("WARNING server name: shown only with Server guards on (the guards module advertises it); players see the Steam name");
        }
        if (JoinPortMessage(profile.Server) is { } portMessage) messages.Add(portMessage);
        var plan = new LaunchPlan
        {
            Paths = paths,
            ModuleIds = order.ModuleIds,
            EnginePort = profile.Server.EnginePort,
            Region = profile.Server.Region,
            SaveName = string.IsNullOrWhiteSpace(profile.SaveName) ? null : profile.SaveName,
            Password = string.IsNullOrEmpty(profile.Server.Password) ? null : profile.Server.Password,
            ServeFromConfigFile = profile.Server.JoinPortInUse != ServerSettings.CoopJoinPort,
            Visibility = profile.Server.Visibility,
            ExtraEnvironment = extraEnv,
        };
        return new Prepared(paths, catalog, selections, order, overlayPlan, plan, messages) { OperationPlan = operationPlan, ClientOptional = clientOptional, Refusals = refusals };
    }

    /// <summary>What the Console says when the server cannot use the profile's join port; null when it can.</summary>
    public static string? JoinPortMessage(ServerSettings server) => !server.VisibilityHoldsJoinPort ? null
        : $"WARNING join port: the server listens on UDP {ServerSettings.CoopJoinPort}, not {server.JoinPort}. Coop can only use another port "
          + "when Steam visibility is Public or Steam discoverability is off (Server tab). Players and port forwarding need "
          + $"{ServerSettings.CoopJoinPort}.";

    /// <summary>
    /// Tells the server about a character takeover still waiting beside the save it is about to load. The server's
    /// half is in <see cref="SyncModuleId"/>, so without it the player would silently be asked for a new character.
    /// </summary>
    public static void ApplyCharacterTakeover(string savePath, bool syncModuleLoaded, IDictionary<string, string> environment, List<string> messages)
    {
        if (CharacterTakeover.Pending(savePath) is not { } takeover) return;
        var who = takeover.PlatformName is { Length: > 0 } name ? name : takeover.ControllerId;
        if (!syncModuleLoaded)
        {
            messages.Add($"WARNING {who} was chosen to take over this save's character, which needs the {SyncModuleId} module on the server. "
                + "Turn on Settings sync on the Server tab, or they will be asked to make a new character.");
            return;
        }
        environment[CharacterTakeover.Variable] = CharacterTakeover.PathFor(savePath);
        messages.Add($"{who} takes over this save's character when they join");
    }

    /// <summary>Stages safe server assets and a render-free map under the profile overlay. It never writes into an
    /// installed mod or the official server package.</summary>
    public static HeadlessContent PrepareHeadlessContent(string overlayRoot, IReadOnlyList<ModSelection> selections,
        bool applySideEffects, List<string> messages)
    {
        var assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var maps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!applySideEffects) return new HeadlessContent(assets, maps);
        var generatedRoot = Path.Combine(overlayRoot, ".generated");
        if (!TaomLaunchPolicy.IsTaom(selections.Select(s => s.Module.Id)))
        {
            PrepareMapModScene(generatedRoot, selections, maps, messages);
            return new HeadlessContent(assets, maps);
        }
        try
        {
            foreach (var selection in selections.Where(s => TaomLaunchPolicy.NeedsPreparation(s.Module.Id)))
            {
                var projection = HeadlessAssetProjection.Prepare(selection.Module.Id, selection.Module.FolderPath, generatedRoot);
                if (projection is not null)
                {
                    assets[selection.Module.Id] = projection.OutputPath;
                    messages.Add(projection.Reused
                        ? $"TAOM: reusing prepared server assets for {selection.Module.Id}"
                        : $"TAOM: prepared {projection.AssetCount} simulation assets for {selection.Module.Id} ({projection.Bytes / 1024 / 1024} MB)");
                }
            }

            var map = selections.FirstOrDefault(s => s.Module.Id.Equals("TAOM_Map", StringComparison.OrdinalIgnoreCase));
            if (map is not null)
            {
                var source = Path.Combine(map.Module.FolderPath, "SceneObj", "Main_map");
                var output = Path.Combine(generatedRoot, "TAOM_Map", "Main_map");
                var keepTerrain = !string.IsNullOrEmpty(
                    Environment.GetEnvironmentVariable(HeadlessMapProjection.KeepTerrainVariable));
                var projection = HeadlessMapProjection.Prepare(source, output, keepTerrain);
                maps[map.Module.Id] = projection.OutputPath;
                messages.Add((projection.Reused ? "TAOM: reusing prepared server map" : "TAOM: prepared a private headless map")
                    + (keepTerrain ? " WITH its terrain descriptor kept (" + HeadlessMapProjection.KeepTerrainVariable + ")" : ""));
            }
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("TAOM server preparation failed: " + ex.Message, ex);
        }
        return new HeadlessContent(assets, maps);
    }

    /// <summary>Selected mods that replace the campaign map: they ship their own <c>SceneObj\Main_map</c> scene.</summary>
    public static IReadOnlyList<ModSelection> MapMods(IEnumerable<ModSelection> selections) =>
        selections.Where(s => !s.Module.IsStock
            && !s.Module.FolderName.Equals("SandBox", StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(s.Module.FolderPath, "SceneObj", "Main_map", "scene.xscene"))).ToList();

    /// <summary>
    /// The same render-free map TAOM gets, for any other mod that replaces the campaign map. Without it the server
    /// simulates that mod's world on the vanilla map: 848 x 848 terrain, vanilla borders and navmesh. Measured
    /// 2026-10-10 with Empires of Europe 1100 (1696 x 1696): every party past 848 threw IndexOutOfRangeException in
    /// DefaultMapWeatherModel.GetWeatherEventInPosition on each movement tick, tens of thousands of times.
    ///
    /// A scene this cannot prepare is a warning, not a refusal: the launch is then no worse than it was before.
    /// </summary>
    private static void PrepareMapModScene(string generatedRoot, IReadOnlyList<ModSelection> selections,
        Dictionary<string, string> maps, List<string> messages)
    {
        var mapMods = MapMods(selections);
        if (mapMods.Count == 0) return;
        // Last in the list wins, as it does for the distance cache: the engine serves one Main_map.
        var map = mapMods[^1];
        if (mapMods.Count > 1)
            messages.Add($"map: {mapMods.Count} mods ship a campaign map ({string.Join(", ", mapMods.Select(m => m.Module.Id))}); the server uses {map.Module.Id}'s");
        try
        {
            var source = Path.Combine(map.Module.FolderPath, "SceneObj", "Main_map");
            var projection = HeadlessMapProjection.Prepare(source, Path.Combine(generatedRoot, map.Module.Id, "Main_map"));
            maps[map.Module.Id] = projection.OutputPath;
            messages.Add($"map: {(projection.Reused ? "reusing the prepared" : "prepared a")} server copy of {map.Module.Id}'s campaign map");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Xml.XmlException or FormatException)
        {
            messages.Add($"WARNING {map.Module.Id} replaces the campaign map but its map could not be prepared for the server ({ex.Message}). "
                + "The server will run this world on the vanilla map's size and paths, and parties outside that area will fail to move.");
        }
    }

    /// <summary>What tells the server-side module which prepared map to serve. Empty when no mod replaces the map.</summary>
    public static IReadOnlyDictionary<string, string> HeadlessMapEnvironment(IReadOnlyDictionary<string, string> mapPaths)
    {
        var env = new Dictionary<string, string>();
        foreach (var kv in mapPaths)
        {
            env["MODDERLORDS_HEADLESS_MAP"] = Path.Combine(kv.Value, "modderlords-map.xml");
            env["MODDERLORDS_HEADLESS_MAP_MODULE"] = kv.Key;
        }
        return env;
    }

    /// <summary>Creates the first phase of an automatic TAOM launch. It generates the campaign and exits; the caller
    /// must start the ordinary plan again after the generated save appears.</summary>
    public static LaunchPlan CreateWorldPlan(Prepared prepared, string saveName, int timeoutSeconds = DefaultCreateWorldTimeoutSeconds)
    {
        SavePreparer.ValidateSaveName(saveName);
        if (SavePreparer.Exists(prepared.Paths, saveName))
            throw new InvalidOperationException($"Save '{saveName}' already exists; automatic world creation will not overwrite it.");
        var env = prepared.Plan.ExtraEnvironment.ToDictionary(k => k.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);
        env["MODDERLORDS_CREATE_WORLD"] = saveName;
        env["MODDERLORDS_CREATE_WORLD_TIMEOUT"] = timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        env["MODDERLORDS_CREATE_WORLD_LOG"] = Path.Combine(prepared.Paths.LogsDir,
            $"worldcreate-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");
        return new LaunchPlan
        {
            Paths = prepared.Plan.Paths,
            ModuleIds = prepared.Plan.ModuleIds,
            EnginePort = prepared.Plan.EnginePort,
            Region = prepared.Plan.Region,
            SaveName = null,
            Password = null,
            Visibility = null,
            ExtraEnvironment = env,
        };
    }

    public sealed record Drift(string ModuleId, string LastVersion, string CurrentVersion);

    /// <summary>Mods whose installed version differs from what the profile last launched with. Players must update too; a running server needs a restart.</summary>
    public static IReadOnlyList<Drift> DetectDrift(Profile profile, ModuleCatalog catalog)
    {
        var list = new List<Drift>();
        var scratch = new List<string>();
        foreach (var sel in Select(profile, catalog, scratch))
        {
            var pm = profile.Mods.FirstOrDefault(m => m.Id.Equals(sel.Module.Id, StringComparison.OrdinalIgnoreCase));
            if (pm?.LastVersion is { } last && !SaveHeaderReader.VersionsEqual(last, sel.Module.Version))
                list.Add(new Drift(sel.Module.Id, last, sel.Module.Version));
        }
        return list;
    }

    /// <summary>The compat database's setting defaults for every selected mod that has any.</summary>
    private static IEnumerable<(string ModId, IReadOnlyDictionary<string, Dictionary<string, string>> Defaults)> ModDefaultSettings(IEnumerable<ModSelection> selections, CompatDb compatDb)
    {
        foreach (var s in selections)
            if (compatDb.Find(s.Module.Id) is { DefaultSettings.Count: > 0 } rec)
                yield return (s.Module.Id, rec.DefaultSettings);
    }

    /// <summary>Re-creates the junctions/shadow folders for the profile without touching configs or saves (after a workshop update or Steam re-download).</summary>
    public static OverlayApplier.ApplyResult Resync(Profile profile)
    {
        var compatDb = CompatDb.Current;
        var paths = ResolvePaths(profile);
        ServerView.Build(paths);
        var catalog = Scan(profile, paths, out _);
        var selections = CompatHostCopy.Use(profile, WithCompat(profile, Select(profile, catalog, new List<string>()), new List<string>()), create: false);
        var plan = OverlayPlanner.Plan(ProfileStore.OverlayDirFor(profile.Name), paths.ModulesRoot, selections, record: compatDb.Find,
            profileExcludedFolders: ProfileExcludedFolders(profile));
        return new OverlayApplier { KeepForDependencyOnly = compatDb.KeepForDependencyOnly() }.Apply(plan);
    }

    /// <summary>
    /// The profile's own "leave these folders out on the server" list for a mod, or null when it has none and the
    /// compat record decides. Passed to both Prepare and Resync: a re-sync that forgot it would quietly put the
    /// folders back until the next launch.
    /// </summary>
    private static Func<string, IReadOnlyList<string>?> ProfileExcludedFolders(Profile profile) =>
        id => profile.Mods.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.ServerExcludedFolders;

    /// <summary>
    /// Server-only logic is ticked for a mod that will run, but Settings sync is off. The shared ModderLords.Compat module
    /// is what carries the recipe to players and applies it, so without it nothing is gated and players keep running
    /// that code themselves. Null when there is nothing to stop.
    /// </summary>
    public static string? ServerOnlyLogicProblem(Profile profile, IEnumerable<string> selectedModIds, bool experimentalCompat = true)
    {
        if (profile.SettingsSync || !experimentalCompat) return null;
        var selected = new HashSet<string>(selectedModIds, StringComparer.OrdinalIgnoreCase);
        var flagged = profile.Mods.Where(m => m.Enabled && m.ServerAuthoritative && selected.Contains(m.Id)).Select(m => m.Id).ToList();
        if (flagged.Count == 0) return null;
        return $"Server-only logic is ticked for {string.Join(", ", flagged)}, but Settings sync is off. Settings sync loads the shared "
             + "ModderLords.Compat module, which sends the recipe to players and applies it; without it nothing is gated and players "
             + "keep running that code themselves. Turn on Settings sync (each player also needs this build's compat\\ModderLords.Compat "
             + "in their Modules), or untick Server-only logic for those mods.";
    }

    /// <summary>
    /// Ticked Server-only logic that this launch will not act on because experimental compatibility is off. The ticks
    /// stay in the profile, so turning it back on restores them. Empty when it is on.
    /// </summary>
    public static IReadOnlyList<string> IgnoredServerOnlyTicks(Profile profile, IEnumerable<string> selectedModIds, bool experimentalCompat)
    {
        if (experimentalCompat) return [];
        var selected = new HashSet<string>(selectedModIds, StringComparer.OrdinalIgnoreCase);
        return profile.Mods.Where(m => m.Enabled && m.ServerAuthoritative && selected.Contains(m.Id)).Select(m => m.Id).ToList();
    }

    /// <summary>
    /// The mods whose code the recipe may gate, rewrite or relay. Experimental compatibility (per-mod gates, relays,
    /// player-check rewrites, state sync, tracing) is off unless the user turned it on: then this is empty, and
    /// recipes.json carries only the general parts (settings hints, battle scene exclusions).
    /// </summary>
    public static HashSet<string> ServerOnlyMods(Profile profile, bool experimentalCompat) => experimentalCompat
        ? profile.Mods.Where(m => m.Enabled && m.ServerAuthoritative).Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase)
        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Layer 1: recipes.json inside the server's sync module (the bundled one, or the profile's own copy of a release), built from the scan of every mod flagged server-authoritative.</summary>
    public static void WriteRecipes(Profile profile, IReadOnlyList<ModSelection> selections, List<string> messages, bool experimentalCompat = false)
    {
        // Never into a release folder: this PC's game reads the file from there too (CompatHostCopy).
        var sync = selections.Select(s => s.Module).FirstOrDefault(m => m.Id.Equals(SyncModuleId, StringComparison.OrdinalIgnoreCase) && CompatHostCopy.Holds(m.FolderPath))
            ?? LocateSyncModule();
        var flagged = ServerOnlyMods(profile, experimentalCompat);
        // Ground-truth tracing (docs/DEVELOPMENT.md, "Authority classifier, step 8"): both sides count every traced entry point.
        var traced = (experimentalCompat ? Environment.GetEnvironmentVariable("MODDERLORDS_TRACE_MODS") ?? "" : "")
            .Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(id => selections.Any(s => s.Module.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            .Select(id => selections.First(s => s.Module.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Module.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (sync is null)
        {
            if (flagged.Count > 0) messages.Add("server-only logic requested but the ModderLords.Compat module is missing; recipes not written");
            return;
        }
        var flaggedSelections = selections.Where(s => flagged.Contains(s.Module.Id)).ToList();
        var analysed = selections.Where(s => flagged.Contains(s.Module.Id) || traced.Contains(s.Module.Id)).ToList();
        var entries = flaggedSelections.Select(s =>
        {
            var pm = profile.Mods.First(m => m.Id.Equals(s.Module.Id, StringComparison.OrdinalIgnoreCase));
            return (s.Module.Id, AssemblyScan.Scan(s.Module), (IReadOnlyCollection<string>)pm.ClientSideBehaviors);
        }).ToList();
        var authority = traced.Count > 0 ? BuildAuthorityReports(analysed.Where(s => traced.Contains(s.Module.Id)).ToList(), messages) : null;
        var db = CompatDb.Current;
        var hints = selections.Select(s => db.Find(s.Module.Id)).Where(r => r is not null)
            .Select(r => (r!.Id, (IReadOnlyList<string>)r.SettingsTypes, (IReadOnlyList<string>)r.IgnoreSettingsTypes)).ToList();
        // Field battles: the server's scene choice is what every client loads, so scenes without a terrain shader cache
        // must not be chosen. The server install ships no scene content; the launcher sees the game's and the mods'.
        IReadOnlyList<string>? excludedScenes = null;
        if (Environment.GetEnvironmentVariable("MODDERLORDS_BATTLE_SCENE_PICK") != "0")
        {
            excludedScenes = global::ModderLords.Core.Compat.BattleSceneCache.Scan(selections.Select(s => s.Module.FolderPath));
            if (excludedScenes.Count > 0)
                messages.Add($"battle scenes: {excludedScenes.Count} scene(s) ship without a terrain shader cache and will not be chosen for field battles"
                    + (excludedScenes.Any(s => s.StartsWith("battle_terrain", StringComparison.Ordinal)) ? $" ({string.Join(", ", excludedScenes.Where(s => s.StartsWith("battle_terrain", StringComparison.Ordinal)).Take(4))})" : ""));
        }
        var set = Compat.RecipeSet.Build(entries, "ModderLords", hints, authority, excludedScenes, traced);
        var playersOwn = SettingsLockPolicy.PlayersOwn(profile, selections.Select(s => s.Module.Id));
        if (playersOwn.Count > 0)
        {
            set.PlayersOwnSettings = playersOwn;
            messages.Add($"settings sync: players keep their own settings for {string.Join(", ", playersOwn)}");
            foreach (var warning in SettingsLockPolicy.Warnings(playersOwn, id => db.Find(id)?.DefaultSettings.Count > 0)) messages.Add("WARNING " + warning);
        }
        set.WriteInto(sync.FolderPath);
        if (traced.Count > 0 && (authority is null || traced.Any(t => !set.Mods.Any(m => m.Id.Equals(t, StringComparison.OrdinalIgnoreCase) && m.TraceRoots is { Count: > 0 }))))
            messages.Add("trace: MODDERLORDS_TRACE_MODS names a mod that could not be analysed; it is not traced");
        foreach (var r in set.Mods)
        {
            if (r.TraceRoots is { Count: > 0 }) messages.Add($"trace {r.Id}: {r.TraceRoots.Count} entry point(s) counted on both sides (MODDERLORDS_TRACE_MODS); compare with: trace-diff --mod {r.Id}");
            if (r.CampaignBehaviors.Count + r.MissionBehaviors.Count > 0) messages.Add($"recipe {r.Id}: {r.CampaignBehaviors.Count} campaign behaviour(s), {r.MissionBehaviors.Count} mission behaviour(s) server-only");
            if (r.Handlers.Count + r.Unpatch.Count > 0) messages.Add($"recipe {r.Id}: {r.Handlers.Count} handler(s) server-only, {r.Unpatch.Count} leaking postfix(es) removed on clients");
            if (r.Notes is { } notes) messages.Add($"recipe {r.Id}: {notes}" + (notes.Contains("relay", StringComparison.Ordinal) || notes.Contains("review", StringComparison.Ordinal) ? $" (details: authority --mod {r.Id})" : ""));
            if (r.Settings is { } h) messages.Add($"recipe {r.Id}: settings hints {h.Include.Count} include, {h.Exclude.Count} exclude");
        }
    }

    /// <summary>
    /// Static authority analysis for the mods flagged server-authoritative, against the installed Coop. Null when Coop's
    /// GameInterface.dll cannot be found or read, in which case recipes fall back to whole-behaviour gating.
    /// </summary>
    private static IReadOnlyDictionary<string, global::ModderLords.Core.Compat.Authority.AuthorityReport>? BuildAuthorityReports(
        IReadOnlyList<ModSelection> flagged, List<string> messages)
    {
        if (flagged.Count == 0) return null;
        try
        {
            var gameInterface = global::ModderLords.Core.Compat.Authority.CoopSinks.FindGameInterface(ServerPaths.SteamLibraries());
            if (gameInterface is null)
            {
                messages.Add("server-only logic: Coop's GameInterface.dll not found, so whole behaviours are gated instead of the code analysis");
                return null;
            }
            var coop = global::ModderLords.Core.Compat.Authority.CoopSinks.Load(gameInterface);
            var reports = new Dictionary<string, global::ModderLords.Core.Compat.Authority.AuthorityReport>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in flagged)
            {
                var report = global::ModderLords.Core.Compat.Authority.AuthorityScan.Classify(
                    global::ModderLords.Core.Compat.Authority.ModAnalysis.Analyse(s.Module), coop);
                reports[s.Module.Id] = report;
                messages.Add($"authority {s.Module.Id}: {report.Summary}");
            }
            return reports;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
        {
            messages.Add("server-only logic: code analysis failed (" + ex.Message + "), so whole behaviours are gated");
            return null;
        }
    }

    /// <summary>Planned community modules with the versions the server will advertise (for save diffs and client export).</summary>
    public static IReadOnlyDictionary<string, string> PlannedCommunityVersions(Prepared p) => PlannedCommunityVersions(p.Selections);

    /// <summary>The launcher's own bundled modules are added to every launch and are not part of anyone's world.</summary>
    private static readonly IReadOnlySet<string> BundledIds =
        new HashSet<string>(new[] { CompatModuleId, SyncModuleId }.Concat(CompanionModules.Values), StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyDictionary<string, string> PlannedCommunityVersions(IReadOnlyList<ModSelection> selections) =>
        selections.Where(s => !BundledIds.Contains(s.Module.Id))
            .ToDictionary(s => s.Module.Id, s => s.Module.Version, StringComparer.OrdinalIgnoreCase);
}
