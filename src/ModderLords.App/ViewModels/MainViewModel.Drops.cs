using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using ModderLords.App.Localization;
using ModderLords.Core.Drops;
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
        new DropPreviewWindow(model) { Owner = Application.Current?.MainWindow }.ShowDialog() == true;

    /// <summary>True while a drop is being read or installed, so a second one waits its turn.</summary>
    public bool IsHandlingDrop { get; private set; }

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
            foreach (var p in previewItems) p.Action = ActionFor(p.Item);

            var gameRoot = ScannedCatalog?.GameRoot;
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

    /// <summary>What a drop that is not a set of mods will do. Filled in kind by kind.</summary>
    private string? ActionFor(DropItem item) => item.Kind switch
    {
        DropKind.Mods or DropKind.Unknown => null,
        _ => Loc.T("ModderLords cannot add this kind of file from a drop yet."),
    };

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
