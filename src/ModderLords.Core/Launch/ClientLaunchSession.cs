using ModderLords.Core.Compat;
using ModderLords.Core.Modules;
using System.Collections.Immutable;
using ModderLords.Core.Profiles;

namespace ModderLords.Core.Launch;

/// <summary>
/// Turns a profile into a running copy of the player's own game: find the install, discover mods wherever they
/// live, order them, and hand back the command line. The player-facing sibling of <see cref="LaunchSession"/>.
///
/// It shares the catalogue and sorter with the server path. Ambiguous IDs and custom roots use a private client
/// view so the requested copy wins over the game's normal discovery order, and so does a mod with a "server only"
/// folder to leave out. No manifests are rewritten and no server config, save preparation, or resolver hook is involved.
/// </summary>
public static class ClientLaunchSession
{
    public sealed record Prepared(
        string GameRoot,
        ModuleCatalog Catalog,
        IReadOnlyList<DiscoveredModule> Officials,
        IReadOnlyList<DiscoveredModule> Mods,
        LoadOrder.Result Order,
        ClientLaunchPlan Plan,
        IReadOnlyList<string> Messages)
    {
        /// <summary>The engine-agnostic half of this launch. Roles are meaningless on the client, so every mod is
        /// reported as it ships; the ids, versions and order are what the shared export code reads.</summary>
        public ModuleSelectionResult Modules =>
            new(Catalog, Mods.Select(m => new Overlay.ModSelection(m, Overlay.ServerRole.AsShipped)).ToList(), Order);
    }

    /// <summary>Discovers modules for a client launch: the game's own Modules folder, every Steam Workshop item,
    /// and any extra folders the profile names. No dedicated server is involved, so no server root is scanned.</summary>
    public static ModuleCatalog Scan(Profile profile, out string? gameRoot)
    {
        var libraries = GamePaths.SteamLibraries().ToList();
        gameRoot = profile.GameRoot ?? ModuleCatalog.FindGameRoot(libraries);
        return ModuleCatalog.Scan(serverModulesRoot: "", gameRoot, libraries, profile.CustomModRoots);
    }

    /// <param name="scanned">
    /// A catalogue the caller has already scanned for this profile, with the game root that scan found. The app's
    /// order preview passes the one from its last Rescan, so ticking a box does not walk the whole Workshop again.
    /// A launch passes nothing and always scans fresh.
    /// </param>
    public static Prepared Prepare(Profile profile, (ModuleCatalog Catalog, string? GameRoot)? scanned = null)
    {
        var messages = new List<string>();
        string? gameRoot;
        ModuleCatalog catalog;
        if (scanned is { } s) (catalog, gameRoot) = s;
        else catalog = Scan(profile, out gameRoot);
        Support.DecisionRecord.Record("client.game", gameRoot is null ? "none" : "found",
            gameRoot is null ? "Bannerlord install not found. Set the game folder in the profile."
            : profile.GameRoot is not null ? "The game folder set in the profile." : "The first Steam library holding Bannerlord.",
            ("gameRoot", gameRoot), ("profileFolder", profile.GameRoot),
            ("gameVersion", gameRoot is null ? null : CoopGameSupport.GameVersion(gameRoot)));
        if (gameRoot is null)
            throw new InvalidOperationException("Bannerlord install not found. Set the game folder in the profile.");
        messages.AddRange(catalog.Problems.Select(p => "catalog: " + p));

        // Officials come from the game folder only: a Workshop item is never an official module, and matching by
        // FOLDER name is what the sorter's head/tail lookups use (SandBox the folder carries the id "Sandbox").
        var installedOfficials = catalog.Modules
            .Where(m => m.Source == ModuleSourceKind.GameModules && OfficialModules.IsGameModule(m.Id))
            .ToList();
        // The required ones are wanted whatever the profile's saved list says.
        var wantedOfficials = OfficialModules.WithRequired(profile.ClientOfficialModules);
        var officials = wantedOfficials
            .Select(want => installedOfficials.FirstOrDefault(m => m.FolderName.Equals(want, StringComparison.OrdinalIgnoreCase)
                                                                  || m.Id.Equals(want, StringComparison.OrdinalIgnoreCase)))
            .Where(m => m is not null).Select(m => m!)
            .DistinctBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var missingBase = OfficialModules.RequiredIds
            .Where(id => !officials.Any(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var id in missingBase)
            messages.Add($"WARNING the game's own module {id} was not found in {GamePaths.ModulesDir(gameRoot)} ({WhyNotFound(gameRoot, id)}); the game cannot start without it");
        foreach (var want in wantedOfficials.Where(id => !OfficialModules.IsRequired(id)))
            if (!officials.Any(m => m.FolderName.Equals(want, StringComparison.OrdinalIgnoreCase) || m.Id.Equals(want, StringComparison.OrdinalIgnoreCase)))
                messages.Add($"official module {want} is not installed in {GamePaths.ModulesDir(gameRoot)}; skipped");

        // Roles are a dedicated-server concept (they decide what the overlay strips out of a manifest). On the
        // player's own machine every enabled mod simply loads, so the selection is used for its module list only.
        var mods = ModuleSelector.Select(profile, catalog, messages, ModuleSelector.ModuleSide.Client).Select(s => s.Module).ToList();
        // A compat module the profile uses in a version of its own: that release, not the copy in the game's Modules
        // folder, which every profile shares and only ever goes up.
        var compatMissing = new List<string>();
        for (var i = 0; i < mods.Count; i++)
        {
            var chosen = CompatReleaseStore.Chosen(profile, mods[i].Id, out var problem, out var note);
            if (problem is not null) { messages.Add("WARNING " + problem); compatMissing.Add($"{mods[i].Id} {profile.CompatVersionOf(mods[i].Id)}"); }
            if (note is not null) messages.Add(note);
            if (chosen is null) continue;
            messages.Add($"{chosen.Id}: using {chosen.Version}, chosen for this profile");
            mods[i] = chosen;
        }
        // The profile names one Coop (Coop is the Workshop's release, CoopNightly the nightlies), but each is built for
        // one game version. When the game here is on the other one, load the Coop installed for it instead.
        var preferredOrder = profile.Mods.Select(m => m.Id).ToList();
        var thisGame = CoopGameSupport.GameVersion(gameRoot);
        var coops = mods.Where(m => CoopGameSupport.IsCoop(m.Id)).ToList();
        if (coops.Count > 1)
        {
            // Both ticked: the two builds declare each other incompatible, so only one can load.
            var keep = coops.FirstOrDefault(m => CoopGameSupport.SameGame(CoopGameSupport.BuiltFor(m), thisGame)) ?? coops[0];
            mods.RemoveAll(m => CoopGameSupport.IsCoop(m.Id) && !ReferenceEquals(m, keep));
            messages.Add($"{string.Join(" and ", coops.Select(m => m.Id))} are both ticked and cannot load together: loading {keep.Id} {keep.Version}"
                + (CoopGameSupport.BuiltFor(keep) is { } built ? $", built for game {built}" : ""));
        }
        var coopAt = mods.FindIndex(m => CoopGameSupport.IsCoop(m.Id));
        if (coopAt >= 0 && CoopGameSupport.BetterCoopFor(mods[coopAt],
                catalog.Modules.Where(m => !m.IsStock && m.HasClientBin), thisGame) is { } fits)
        {
            var named = mods[coopAt];
            messages.Add($"{named.Id} {named.Version} is built for game {CoopGameSupport.BuiltFor(named)}, and this game is "
                + $"{CoopGameSupport.ShortVersion(thisGame)}: loading {fits.Id} {fits.Version}, built for it, in its place");
            mods[coopAt] = fits;
            preferredOrder = preferredOrder.Select(id => id.Equals(named.Id, StringComparison.OrdinalIgnoreCase) ? fits.Id : id).ToList();
        }
        // A Coop built for another game version crashes this game as it loads; say so before it does.
        if (mods.FirstOrDefault(m => CoopGameSupport.IsCoop(m.Id)) is { } coop && CoopGameSupport.Warning(coop, gameRoot, installedOfficials) is { } coopWarning)
            messages.Add(coopWarning);
        {
            var loaded = mods.FirstOrDefault(m => CoopGameSupport.IsCoop(m.Id));
            var swapped = coopAt >= 0 && loaded is not null && !profile.Mods.Any(p => p.Enabled && p.Id.Equals(loaded.Id, StringComparison.OrdinalIgnoreCase));
            var warning = loaded is null ? null : CoopGameSupport.Warning(loaded, gameRoot, installedOfficials);
            Support.DecisionRecord.Record("client.coop", loaded is null ? "not used" : warning is not null ? "mismatched" : swapped ? "swapped" : "loaded",
                loaded is null ? "The profile loads no Coop mod."
                : warning ?? (swapped ? $"The profile names another Coop, built for a different game version; {loaded.Id} is built for this one and loads in its place."
                    : $"{loaded.Id} is built for this game version."),
                ("coop", loaded?.Id), ("version", loaded?.Version.ToString()), ("builtFor", loaded is null ? null : CoopGameSupport.BuiltFor(loaded)),
                ("gameVersion", thisGame), ("folder", loaded?.FolderPath));
        }

        var order = LoadOrder.Compute(officials, mods, preferredOrder, LoadOrder.Profile.Client,
            profile.ManualLoadOrder ? LoadOrder.OrderPolicy.Manual : LoadOrder.OrderPolicy.Suggest,
            CompatDb.Current.ClientFollowsCoop());
        messages.AddRange(order.Issues.Select(i => "order: " + i));

        // "Server only" folders. Community mods only: the profile has no entry for an official module, and hiding
        // part of the game's own modules from the game is not something a tick box should be able to do.
        var excludedFolders = ClientFolderExclusions.Resolve(mods, profile, messages, CompatDb.Current);

        var plan = new ClientLaunchPlan
        {
            GameRoot = gameRoot, ModuleIds = order.ModuleIds,
            ExcludedFolders = excludedFolders,
            SelectedModules = officials.Concat(mods).ToList(),
            // A Client optional mod this player does not have is not missing: the game starts without it.
            MissingModules = profile.EnabledMods.Where(pm => pm.Role != Overlay.ServerRole.ClientOptional && !mods.Any(m => m.Id.Equals(pm.Id, StringComparison.OrdinalIgnoreCase))
                    // A Coop row is met by the Coop loaded in its place for this game version.
                    && !(CoopGameSupport.IsCoop(pm.Id) && mods.Any(m => CoopGameSupport.IsCoop(m.Id))))
                .Select(pm => pm.Id).Concat(profile.ClientOfficialModules.Where(id => !officials.Any(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))))
                .Concat(compatMissing)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            MissingBaseModules = missingBase,
            RequiresIsolatedView = excludedFolders.Count > 0 || mods.Any(m => m.Source == ModuleSourceKind.Custom ||
                catalog.Candidates(m.Id).Select(c => Path.GetFullPath(c.FolderPath)).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1),
        };
        var problems = plan.Validate().ToList();
        // With no mods and no game modules at all, "No modules selected" would hide the real cause.
        if (plan.ModuleIds.Count == 0 && missingBase.Count > 0) throw new MissingBaseModulesException(missingBase, GamePaths.ModulesDir(gameRoot));
        if (problems.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, problems));
        if (profile.AutomaticCompatibility && ModderLords.Analysis.CompatibilityPlanner.BundledContracts().Any(c =>
            c.Provider == "ModderLords" && ((c.OfflineValidated && c.RuntimeValidated) || ModderLords.Operations.OperationValidationMode.Allows(c.Id)) &&
            mods.Any(m => m.Id == c.Module)))
        {
            var inputs = Compat.OperationAnalysisService.CreateRequest(profile,
                new(catalog, mods.Select(m => new Overlay.ModSelection(m, Overlay.ServerRole.AsShipped)).ToList(), order), gameRoot);
            plan = plan with { OperationInputs = inputs with { Modules = inputs.Modules.Select(m => m with { RunsOnServer = false }).ToImmutableArray() } };
        }

        return new Prepared(gameRoot, catalog, officials, mods, order, plan, messages);
    }

    /// <summary>What is on disk where a required module should be, for the launch log: gone, or there but unreadable.</summary>
    private static string WhyNotFound(string gameRoot, string id)
    {
        var folder = Path.Combine(GamePaths.ModulesDir(gameRoot), id);
        return !Directory.Exists(folder) ? "no such folder"
            : !File.Exists(Path.Combine(folder, "SubModule.xml")) ? "its folder has no SubModule.xml, or it cannot be accessed"
            : "its SubModule.xml could not be read as this module";
    }

    /// <summary>
    /// Starts the game detached, exactly as <see cref="ClientLauncher.Start"/> does: no job object, because closing
    /// ModderLords must never close the player's game.
    /// </summary>
    /// <param name="note">Told what the launch did on the way that a player may need to know. Optional.</param>
    /// <param name="window">
    /// How the game's first window shows. Test runs pass <see cref="GameWindowStart.Behind"/> or
    /// <see cref="GameWindowStart.Minimized"/> so the game never takes the player's focus or mouse. Applies to a launch
    /// without operation inputs (those need their own environment, so they start as before).
    /// </param>
    public static System.Diagnostics.Process Start(ClientLaunchPlan plan, Action<string>? note = null, GameWindowStart window = GameWindowStart.Normal)
    {
        // First: the advice below, to untick what is missing, is wrong for these.
        var modulesDir = GamePaths.ModulesDir(plan.GameRoot);
        var missingBase = plan.MissingBaseModules.Count > 0 ? new MissingBaseModulesException(plan.MissingBaseModules, modulesDir) : null;
        Support.DecisionRecord.Allowed("client.baseModules", missingBase is null,
            missingBase?.Message ?? "The game's own required modules are installed.",
            ("missing", plan.MissingBaseModules), ("folder", modulesDir));
        if (missingBase is not null) throw missingBase;
        if (plan.MissingModules.Count > 0)
            throw new InvalidOperationException("Missing selected mods: " + string.Join(", ", plan.MissingModules) +
                ". Download them and Rescan, or untick them to launch without them. The imported list has been kept.");
        var errors = plan.Validate().ToList();
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        if (Unblock(plan) is { } unblocked) note?.Invoke(unblocked);
        // Without this the game stops on a "Mod change detected" box after every change of mods until someone presses OK.
        if (OperatingSystem.IsWindows() && ShaderCacheMapping.Prepare(plan.ModuleIds) is { } shaders) note?.Invoke(shaders);
        // From the real game folder: a private view links Native to it, so hiding the video there hides it for the view too.
        if (IntroVideo.Hide(plan.GameRoot) is { } intro) note?.Invoke(intro);
        if (plan.UsesIsolatedView && OperatingSystem.IsWindows())
        {
            // First what the last game changed: this view is copied from the installed mods.
            CarryBackSettings();
            plan = plan with { GameRoot = ClientModuleView.Create(plan, ViewsRoot) };
        }
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = plan.Exe,
            WorkingDirectory = plan.WorkingDirectory,
            UseShellExecute = plan.OperationInputs == null,
        };
        if (plan.OperationInputs != null)
        {
            var report = Compat.OperationAnalysisService.Analyze(plan.OperationInputs);
            var directory = Path.Combine(Profiles.ProfileStore.RootDir, "operation-client-sessions", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "local-inputs.json");
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                System.Text.Json.JsonSerializer.Serialize(stream, new { report.Plan.ModuleOrder, report.Gaps,
                    Files = report.LocalFiles, Values = report.Fingerprints.Where(f => f.Module == "$environment") }, ModderLords.Analysis.AnalysisJson.Options);
            psi.Environment["MODDERLORDS_OPERATION_INPUTS"] = path;
            // A server plan must arrive through the authenticated operation channel, not an inherited environment.
            psi.Environment.Remove("MODDERLORDS_OPERATION_PLAN");
        }
        foreach (var argument in plan.Arguments) psi.ArgumentList.Add(argument);
        System.Diagnostics.Process game;
        try
        {
            game = window != GameWindowStart.Normal && psi.UseShellExecute && OperatingSystem.IsWindows()
                ? BackgroundLaunch.Start(psi.FileName, psi.WorkingDirectory, psi.ArgumentList, window)
                : System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("Windows did not start " + plan.Exe);
        }
        catch { if (!ClientLauncher.IsClientRunning()) IntroVideo.RestoreAll(); throw; }
        IntroVideo.RestoreWhenExited(game);
        if (plan.UsesIsolatedView) CarryBackWhenExited(game);
        return game;
    }

    /// <summary>Where the private game views are made, one folder per launch.</summary>
    public static string ViewsRoot => Path.Combine(Profiles.ProfileStore.RootDir, "client-launches");

    /// <summary>
    /// Takes the settings a mod saved into a view's copy back to the installed mod (<see cref="ClientViewCopies"/>).
    /// Does nothing while a game is running. Run when a game exits, before a view is made, and when the app starts, for
    /// a game that outlived ModderLords.
    /// </summary>
    public static void CarryBackSettings()
    {
        if (ClientLauncher.IsClientRunning()) return;
        try { ClientViewCopies.CarryBackAll(ViewsRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void CarryBackWhenExited(System.Diagnostics.Process game)
    {
        try
        {
            game.EnableRaisingEvents = true;
            game.Exited += (_, _) => CarryBackSettings();
            if (game.HasExited) CarryBackSettings();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    /// <summary>
    /// Takes Windows' "downloaded from the internet" mark off the assemblies of every mod about to load, and says
    /// what it did, or null when nothing was marked.
    ///
    /// A marked DLL is refused by the game ("An attempt was made to load an assembly from a network location") and
    /// the mod then does nothing. The Mods tab offers a button for it, but a player who launches from Host mode never
    /// sees that list, and the game names the file by its path inside the launch view, which is a link: the marked
    /// file is the mod's own, wherever it was unzipped. Reported 2026-10-11 by a player who had checked the copy in
    /// the game folder, found no Unblock box on it, and had no way to tell that the launch used another copy.
    /// </summary>
    public static string? Unblock(ClientLaunchPlan plan)
    {
        var blocked = plan.SelectedModules
            .Select(m => (m.Id, Files: BlockedFiles.Find(m.FolderPath)))
            .Where(m => m.Files.Count > 0).ToList();
        if (blocked.Count == 0) return null;
        foreach (var mod in blocked) BlockedFiles.UnblockAll(mod.Files);
        var refused = blocked.Select(m => (m.Id, Count: m.Files.Count(BlockedFiles.IsBlocked))).Where(m => m.Count > 0).ToList();
        var mods = string.Join(", ", blocked.Select(m => m.Id));
        return refused.Count == 0
            ? $"unblocked {blocked.Sum(m => m.Files.Count)} file(s) Windows had marked as downloaded, in {mods}"
            : $"Windows has marked files in {mods} as downloaded and {refused.Sum(m => m.Count)} could not be unblocked " +
              $"({string.Join(", ", refused.Select(m => m.Id))}). The game will not load them. Close Bannerlord and its launcher and try again, " +
              "or run ModderLords as administrator once.";
    }
}
