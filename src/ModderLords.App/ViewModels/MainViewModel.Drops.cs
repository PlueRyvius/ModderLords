using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using ModderLords.App.Localization;
using ModderLords.Core.CoopDownload;
using ModderLords.Core.Drops;
using ModderLords.Core.Export;
using ModderLords.Core.Launch;
using ModderLords.Core.Modules;
using ModderLords.Core.Profiles;

namespace ModderLords.App.ViewModels;

/// <summary>
/// Files dropped on the window (or picked with Add files…): every one is looked at first, a preview says what each is
/// and what will happen, and only Install writes anything. Mods go into the store beside the exe and are pinned in the
/// chosen profile; see <see cref="ModPackageInstaller"/>.
/// </summary>
public partial class MainViewModel
{
    /// <summary>Shows the preview and returns true for Install. A test seam; the app shows <see cref="DropPreviewWindow"/>.</summary>
    public Func<DropPreviewViewModel, bool> ShowDropPreview { get; set; } = model =>
        new DropPreviewWindow(model) { Owner = ActiveWindow() }.ShowDialog() == true;

    /// <summary>The window the files were dropped on (the Profiles window, say), so the preview opens over it.</summary>
    private static Window? ActiveWindow() =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;

    /// <summary>True while a drop is being read or installed, so a second one waits its turn.</summary>
    public bool IsHandlingDrop { get; private set; }

    /// <summary>Where added mods are kept, for the Mods folder button's tooltip.</summary>
    public string ModsStoreTip => Loc.F("Open the folder where mods you add are kept, one folder per version: {0}", DownloadedMods.Root);

    /// <summary>Opens the store in Explorer, making it first if nothing has been added yet.</summary>
    [RelayCommand]
    private void OpenModsStore()
    {
        try
        {
            Directory.CreateDirectory(DownloadedMods.Root);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(DownloadedMods.Root) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Status = Loc.F("Could not open {0}: {1}", DownloadedMods.Root, ex.Message);
        }
    }

    /// <summary>What the file picker offers: everything a drop takes.</summary>
    internal const string AddFilesFilter =
        "Mods, Coop packages, mod lists, characters, saves and logs|*.zip;*.7z;*.rar;*.json;*.mlchar;*.sav;*.txt;*.log|All files|*.*";

    [RelayCommand]
    private async Task AddFiles()
    {
        var pick = new OpenFileDialog { Multiselect = true, Filter = AddFilesFilter, Title = Loc.T("Add files to ModderLords") };
        if (pick.ShowDialog() != true) return;
        await DropFilesAsync(pick.FileNames);
    }

    /// <summary>
    /// Looks at <paramref name="paths"/>, shows the preview, and does what it says. <paramref name="profileName"/>
    /// preselects the profile the mods go into; the open one when null.
    /// </summary>
    public async Task DropFilesAsync(IReadOnlyList<string> paths, string? profileName = null)
    {
        if (paths.Count == 0 || IsHandlingDrop) return;
        IsHandlingDrop = true;
        try
        {
            Status = paths.Count == 1 ? Loc.F("Looking at {0}…", Path.GetFileName(paths[0])) : Loc.F("Looking at {0} files…", paths.Count);
            var items = await Task.Run(() => paths.Select(DropClassifier.Classify).ToList());
            var installed = ScannedCatalog?.Catalog.Modules ?? [];
            var host = IsHost;
            var previewItems = await Task.Run(() => items.Select(i => new DropPreviewItem(i,
                i.Kind == DropKind.Mods ? ModPackageInstaller.Plan(i, installed, host) : [])).ToList());
            var gameRoot = ScannedCatalog?.GameRoot;
            foreach (var p in previewItems) Prepare(p, gameRoot);

            var target = profileName ?? (Profile.VerifiedId is null ? Profile.Name : null);
            // The open profile and the one asked for are always offered, even when the list has not caught up yet.
            var profiles = ProfileNames.Append(Profile.Name).Append(profileName).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var preview = new DropPreviewViewModel(previewItems, profiles, target, canCopyToModules: !host && gameRoot is not null);
            if (!ShowDropPreview(preview))
            {
                Status = Loc.T("Nothing was added");
                return;
            }
            await RunDropAsync(preview, gameRoot);
        }
        finally { IsHandlingDrop = false; }
    }

    /// <summary>Says what a drop that is not a set of mods will do, and whether it can be done now.</summary>
    private void Prepare(DropPreviewItem p, string? gameRoot)
    {
        var item = p.Item;
        switch (item.Kind)
        {
            case DropKind.CoopClient:
                PrepareCoopClient(p, gameRoot);
                break;
            case DropKind.CoopServer:
                PrepareCoopServer(p, gameRoot);
                break;
            case DropKind.ModList when item.ModList is { } list:
                p.CanAct = p.Act = true;
                p.ActLabel = Loc.F("Import this list ({0} mods)", list.Mods.Count);
                p.Action = Loc.T("Opens the import window, where you choose to set up the game's launcher to match, make a profile from it, or both.");
                break;
            case DropKind.Character:
                if (IsHost && Host?.Characters is { CanImportNow: true } chars)
                {
                    p.CanAct = p.Act = true;
                    p.ActLabel = Loc.F("Import onto {0}", chars.ImportTargetName ?? "");
                    p.Action = Loc.T("The server checks it against this world first, and you pick what to apply.");
                }
                else p.Action = Loc.T("To import a character, start the server, select a player on the Characters tab, then drop the file again.");
                break;
            case DropKind.Save:
                if (IsHost && Host is not null)
                {
                    p.CanAct = p.Act = true;
                    p.ActLabel = Loc.T("Add it to the server's saves");
                    p.InputLabel = Loc.T("Save name:");
                    p.CheckInput = name => name.Length == 0 ? Loc.T("Give the save a name.")
                        : name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? Loc.T("A save name cannot hold any of \\ / : * ? \" < > |") : null;
                    p.SetInput(Path.GetFileNameWithoutExtension(item.Path));
                }
                else p.Action = Loc.T("Saves are added to a server. Switch to Host mode and drop it again.");
                break;
            case DropKind.Logs:
                p.CanAct = p.Act = true;
                p.ActLabel = Loc.T("Read these logs");
                p.Action = Loc.T("Says what crashed, which mods are in the error, and which mods were loaded. Read on this PC only; nothing is sent.");
                break;
        }
    }

    private static void PrepareCoopClient(DropPreviewItem p, string? gameRoot)
    {
        if (p.Item.Modules.FirstOrDefault()?.Module is not { } m) return;
        if (gameRoot is null)
        {
            p.Action = Loc.T("Bannerlord was not found, so Coop cannot be installed into it.");
            return;
        }
        var nightly = m.Id.Equals(CoopInstallPlanner.NightlyModuleId, StringComparison.OrdinalIgnoreCase);
        if ((nightly ? CoopInstaller.NightlyFolderProblem(gameRoot) : CoopInstaller.ClientFolderProblem(gameRoot)) is { } problem)
        {
            p.Action = Loc.T(problem);
            return;
        }
        var game = CoopGameSupport.GameVersion(gameRoot);
        if (CoopGameSupport.BuiltFor(m) is { } built && game is not null && !CoopGameSupport.SameGame(built, game))
        {
            p.Action = Loc.F("This Coop {0} is for Bannerlord {1}, and this PC's game is {2}. It would crash the game, so it is not installed.",
                m.Version, built, CoopGameSupport.ShortVersion(game) ?? game);
            return;
        }
        var folder = Path.Combine(gameRoot, "Modules", nightly ? CoopInstallPlanner.NightlyModuleId : CoopInstallPlanner.ClientModuleId);
        var existing = File.Exists(Path.Combine(folder, "SubModule.xml"))
            ? ModuleCatalog.TryParse(folder, ModuleSourceKind.GameModules, out _)?.Version : null;
        p.CanAct = p.Act = true;
        p.ActLabel = nightly ? Loc.F("Install the Coop nightly {0}", m.Version) : Loc.F("Install Coop {0}", m.Version);
        p.Action = existing is null ? Loc.F("Goes into {0}.", folder)
            : nightly ? Loc.F("Replaces the nightly {0} in {1}. That one is kept in replaced-modules.", existing, folder)
            : Loc.F("Replaces Coop {0} in {1}.", existing, folder);
    }

    private void PrepareCoopServer(DropPreviewItem p, string? gameRoot)
    {
        // The version is inside a 2.6 GB solid archive, too slow to read for a preview; the file name usually says it.
        var tag = Regex.Match(Path.GetFileName(p.Item.Path), @"v\d+(\.\d+)+").Value is { Length: > 0 } t ? t : "new";
        var appDir = AppContext.BaseDirectory;
        var temp = Path.GetTempPath();
        p.CanAct = p.Act = true;
        p.ActLabel = Loc.T("Install the dedicated server");
        p.InputLabel = Loc.T("Into folder:");
        p.CheckInput = folder => CoopInstallPlanner.ServerFolderProblem(folder, gameRoot, appDir, temp, CoopDownloadOffer.NonEmptyDirectory) is { } why ? Loc.T(why) : null;
        p.SetInput(CoopInstallPlanner.DefaultServerFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), tag, path => Directory.Exists(path) || File.Exists(path)));
        p.Action = IsHost
            ? Loc.T("This profile uses it once it is installed (unless the server is running).")
            : Loc.T("To host with it, choose it as the server folder (Folders…) in Host mode.");
    }

    /// <summary>Does what the preview said for every ticked file that is not a set of mods. Returns how many were done.</summary>
    private async Task<int> RunOthersAsync(DropPreviewViewModel preview, string? gameRoot)
    {
        var done = 0;
        // Mod lists and logs last: each opens a window of its own.
        foreach (var p in preview.ChosenOthers.OrderBy(p => p.Item.Kind is DropKind.ModList or DropKind.Logs).ToList())
        {
            if (p.HasInput && p.InputProblem is { Length: > 0 } why)
            {
                Messages.Add(Loc.F("{0} was not added: {1}", p.Name, why));
                continue;
            }
            try
            {
                var ok = p.Item.Kind switch
                {
                    DropKind.CoopClient => await InstallDroppedCoopClientAsync(p.Item, gameRoot),
                    DropKind.CoopServer => await InstallDroppedServerAsync(p.Item, p.Input.Trim()),
                    DropKind.Save => Host?.ImportSaveFrom(p.Item.Path, p.Input.Trim()) == true,
                    DropKind.Character => await ImportDroppedCharacterAsync(p.Item.Path),
                    DropKind.ModList when p.Item.ModList is { } list => ImportDroppedList(list, p.Item.Path),
                    DropKind.Logs => await ReadDroppedLogsAsync(p.Item.Path),
                    _ => false,
                };
                if (ok) done++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            {
                Messages.Add(Loc.F("Could not add {0}: {1}", p.Name, ex.Message));
            }
        }
        return done;
    }

    private async Task<bool> InstallDroppedCoopClientAsync(DropItem item, string? gameRoot)
    {
        if (gameRoot is null) return false;
        if (ClientLauncher.IsClientRunning())
        {
            Messages.Add(Loc.F("Close Bannerlord before installing Coop from {0}; nothing was changed.", item.Name));
            return false;
        }
        Status = Loc.F("Installing Coop from {0}…", item.Name);
        var staged = await Task.Run(() => CoopInstaller.StageLocalClient(item.Path, gameRoot));
        var (id, version) = (staged.IsNightly ? CoopInstallPlanner.NightlyModuleId : CoopInstallPlanner.ClientModuleId, staged.Version);
        try
        {
            if (CoopInstaller.FitProblem(staged, CoopGameSupport.GameVersion(gameRoot), version) is { } fit)
            {
                Messages.Add(Loc.T(fit));
                return false;
            }
            CoopInstaller.CommitClient(staged, gameRoot);
            staged = null;
        }
        finally
        {
            if (staged is not null) CoopInstaller.Discard(staged);
        }
        Messages.Add(Loc.F("Installed {0} {1} into {2}", id, version, Path.Combine(gameRoot, "Modules", id)));
        Rescan();
        return true;
    }

    private async Task<bool> InstallDroppedServerAsync(DropItem item, string folder)
    {
        long total = 0;
        try { total = await Task.Run(() => CoopInstaller.UnpackedSize(item.Path)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { }
        var progress = new Progress<long>(n => Status = total > 0
            ? Loc.F("Unpacking the dedicated server… {0}%", Math.Min(100, n * 100 / total))
            : Loc.F("Unpacking the dedicated server… {0} MB", n >> 20));
        var version = await CoopInstaller.InstallLocalServerAsync(item.Path, folder, progress);
        Messages.Add(Loc.F("Installed the Coop {0} dedicated server into {1}", version, folder));
        if (IsHost && Host is { } host && !host.IsRunning && !host.IsLaunching)
        {
            ApplyFolders(Profile.GameRoot, folder, Profile.CustomModRoots);
            if (SaveProfileCommand.CanExecute(null)) SaveProfileCommand.Execute(null);
            Messages.Add(Loc.F("Profile {0} now uses it.", Profile.Name));
        }
        else Messages.Add(Loc.T("To host with it, choose it as the server folder (Folders…) in Host mode."));
        return true;
    }

    private async Task<bool> ImportDroppedCharacterAsync(string path)
    {
        if (Host?.Characters is not { CanImportNow: true } chars) return false;
        await chars.ImportFrom(path);
        return true;
    }

    /// <summary>Shows what logs say. A test seam; the app shows <see cref="LogDiagnosisWindow"/>.</summary>
    public Action<LogDiagnosis, string> ShowLogDiagnosis { get; set; } = (diagnosis, path) =>
        new LogDiagnosisWindow(diagnosis, path) { Owner = ActiveWindow() }.ShowDialog();

    private async Task<bool> ReadDroppedLogsAsync(string path)
    {
        Status = Loc.F("Reading {0}…", Path.GetFileName(path.TrimEnd('\\', '/')));
        var stats = CrashStats;
        var diagnosis = await Task.Run(() => LogDiagnosis.Analyze(path, stats));
        ShowLogDiagnosis(diagnosis, path);
        return true;
    }

    private bool ImportDroppedList(ModListFile list, string path)
    {
        ImportListFrom(list, path);
        return true;
    }

    private async Task RunDropAsync(DropPreviewViewModel preview, string? gameRoot)
    {
        var chosen = preview.Chosen.ToList();
        var done = new List<InstalledModule>();
        if (chosen.Count > 0)
        {
            var modulesDir = preview.CopyToModules && gameRoot is not null ? GamePaths.ModulesDir(gameRoot) : null;
            var total = Math.Max(1, chosen.Sum(c => c.Row.Plan.Sides.Sum(s => s.Bytes)));
            long finished = 0;
            foreach (var group in chosen.GroupBy(c => c.Item))
            {
                var options = new DropInstallOptions(IsHost, modulesDir,
                    group.Where(c => c.Row.ReplaceBuild).Select(c => c.Row.Id).ToHashSet(StringComparer.OrdinalIgnoreCase));
                var start = finished;
                var progress = new Progress<long>(n => Status = Loc.F("Installing mods… {0}%", Math.Min(100, (start + n) * 100 / total)));
                try
                {
                    var results = await Task.Run(() => ModPackageInstaller.Install(group.Key.Item, group.Select(c => c.Row.Plan), options, progress));
                    done.AddRange(results);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    Messages.Add(Loc.F("Could not install from {0}: {1}", group.Key.Name, ex.Message));
                }
                finished += group.Sum(c => c.Row.Plan.Sides.Sum(s => s.Bytes));
            }
            foreach (var d in done)
            {
                Messages.Add(Loc.F("Installed {0} {1} into {2}", d.Id, d.Version, d.Folder));
                if (d.ModulesCopy is not null) Messages.Add(Loc.F("Copied {0} into {1}", d.Id, d.ModulesCopy));
                if (d.MovedAside is not null) Messages.Add(Loc.F("The copy of {0} that was in Modules is kept at {1}", d.Id, d.MovedAside));
            }
            foreach (var missing in chosen.SelectMany(c => c.Row.Plan.MissingDependencies).Distinct(StringComparer.OrdinalIgnoreCase))
                Messages.Add(Loc.F("A mod you added needs {0}, which is not installed.", missing));
        }

        if (done.Count > 0 && preview.TargetProfile is { } name) AddToProfile(name, done);
        else if (done.Count > 0) Rescan();

        var others = await RunOthersAsync(preview, gameRoot);
        if (others > 0)
        {
            Status = done.Count > 0 ? Loc.F("Installed {0} mods and added {1} other files; see Messages", done.Count, others) : Loc.T("Done; see Messages");
            return;
        }
        if (!chosen.Any() && preview.ChosenOthers.Any())
        {
            Status = Loc.T("Nothing was added; see Messages");
            return;
        }
        Status = done.Count switch
        {
            0 when chosen.Count > 0 => Loc.T("No mods were installed; see Messages"),
            0 => Loc.T("Nothing to install"),
            1 => Loc.F("Installed {0}", done[0].Id),
            _ => Loc.F("Installed {0} mods", done.Count),
        };
    }

    /// <summary>Pins the installed copies in a profile: the open one through its rows, so unsaved edits survive.</summary>
    private void AddToProfile(string name, IReadOnlyList<InstalledModule> installed)
    {
        if (name.Equals(Profile.Name, StringComparison.OrdinalIgnoreCase))
        {
            if (Profile.VerifiedId is not null)
            {
                Messages.Add(Loc.F("{0} is a verified profile, so the mods were installed but not added to it. Make a copy of it to change its mods.", name));
                Rescan();
                return;
            }
            // Rows first (so edits not saved yet are kept), then the pins, then rows again from the profile, so the
            // save that follows sees the pinned copies ticked rather than whatever was ticked before.
            CollectProfileFromRows();
            ProfileChangeLog.Edited(name, nameof(AddToProfile), "adding " + string.Join(", ", installed.Select(i => i.Id)));
            ProfilePins.Apply(Profile, installed);
            Rescan();
            SaveProfileCommand.Execute(null);
            return;
        }
        var other = ProfileStore.TryLoad(name, out _);
        if (other is null) { Messages.Add(Loc.F("Profile {0} could not be read, so the mods were not added to it.", name)); return; }
        if (other.VerifiedId is not null)
        {
            Messages.Add(Loc.F("{0} is a verified profile, so the mods were installed but not added to it. Make a copy of it to change its mods.", name));
            return;
        }
        ProfilePins.Apply(other, installed);
        ProfileStore.Save(other);
        Messages.Add(Loc.F("Added {0} to profile {1}", string.Join(", ", installed.Select(i => i.Id)), name));
        Rescan();
    }
}
