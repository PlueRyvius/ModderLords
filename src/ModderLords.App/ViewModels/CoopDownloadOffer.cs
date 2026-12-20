using System.IO;
using System.Windows;
using ModderLords.App.Localization;
using ModderLords.Core.CoopDownload;
using ModderLords.Core.Launch;
using ModderLords.Core.Logs;
using ModderLords.Core.Profiles;
using ModderLords.Core.Updates;
using ModderLords.Coop.Launch;

namespace ModderLords.App.ViewModels;

/// <summary>
/// Offers Bannerlord Coop: both the client module and the dedicated server to a PC that has neither, and a newer
/// release to one that has an older one. Asks GitHub quietly; downloads nothing until the user says Yes in
/// <see cref="CoopDownloadWindow"/>.
/// </summary>
public static class CoopDownloadOffer
{
    /// <summary>How long a startup check that found nothing is trusted. An offer the user has not answered is made again.</summary>
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromHours(6);

    /// <summary>
    /// Checks and, when there is something to offer, asks. <paramref name="userAsked"/> (the Updates button) skips the
    /// quiet period and offers a release the user once said No to. Returns a line for the status bar, or null.
    /// </summary>
    public static async Task<string?> CheckAsync(MainViewModel main, UiState ui, bool userAsked)
    {
        if (!userAsked && (!ui.CheckForUpdates || (ui.LastCoopCheckUtc is { } last && DateTime.UtcNow - last < QuietPeriod))) return null;

        CoopFeedResult feed;
        using (var http = UpdateChecker.CreateCheckClient()) feed = await CoopReleaseFeed.LatestAsync(http);
        if (feed.Manifest is not { } latest)
        {
            if (feed.Problem is { } why) main.Log(LogCategory.Tool, "[ModderLords] Coop release check: " + why);
            return userAsked ? Loc.T("Could not read the latest Coop release from GitHub.") : null;
        }

        var profile = main.Profile;
        var look = await Task.Run(() => Look(profile));
        var offer = userAsked
            ? CoopInstallPlanner.Decide(latest, look.Clients, look.Servers, null, look.ClientBlocked is not null, offerMissingServer: true)
            : CoopInstallPlanner.Decide(latest, look.Clients, look.Servers, ui.CoopDeclinedTag, look.ClientBlocked is not null,
                ui.CoopDeclinedClientTag, ui.CoopDeclinedServerTag);
        if (offer.Kind == CoopOfferKind.None)
        {
            if (!userAsked)
            {
                ui.LastCoopCheckUtc = DateTime.UtcNow;
                UiStateStore.Save(ui);
            }
            return userAsked ? Loc.F("Coop {0} is the latest release.", latest.Tag) : null;
        }
        if (main.Host is { } host && (host.IsRunning || host.IsLaunching))
            return userAsked ? Loc.F("Coop {0} is available. Stop the server, then click Updates to download it.", latest.Tag) : null;

        var appDir = AppContext.BaseDirectory;
        var temp = Path.GetTempPath();
        var defaultFolder = CoopInstallPlanner.DefaultServerFolder(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), latest.Tag,
            p => Directory.Exists(p) || File.Exists(p));
        var win = new CoopDownloadWindow(latest, offer, look.GameRoot, look.GameVersion, defaultFolder,
            folder => CoopInstallPlanner.ServerFolderProblem(folder, look.GameRoot, appDir, temp, NonEmptyDirectory) is { } p ? Loc.T(p) : null)
        {
            Owner = Application.Current.MainWindow,
        };
        win.ShowDialog();

        if (win.Declined || win.DoesNotFit)
        {
            ui.CoopDeclinedTag = latest.Tag;
            UiStateStore.Save(ui);
        }
        else if (win.SkippedClient || win.SkippedServer)
        {
            // A part left unticked is not offered again for this release on startup; Updates still offers it.
            if (win.SkippedClient) ui.CoopDeclinedClientTag = latest.Tag;
            if (win.SkippedServer) ui.CoopDeclinedServerTag = latest.Tag;
            UiStateStore.Save(ui);
        }
        if (look.ClientBlocked is { } blocked && offer.Server) main.Log(LogCategory.Tool, "[ModderLords] Coop: " + blocked);

        if (win.ServerInstalledAt is { } root)
        {
            main.Log(LogCategory.Tool, $"[ModderLords] Coop {latest.Tag} dedicated server installed in {root}");
            // Point this profile at it; other profiles find it through ServerPaths.FindCoopServerRoots.
            main.ApplyFolders(profile.GameRoot, root, profile.CustomModRoots);
            if (main.SaveProfileCommand.CanExecute(null)) main.SaveProfileCommand.Execute(null);
        }
        if (win.ClientInstalled)
        {
            main.Log(LogCategory.Tool, $"[ModderLords] Coop {latest.Tag} installed in {CoopInstallPlanner.ClientFolder(look.GameRoot!)}");
            if (win.ServerInstalledAt is null) main.Rescan();
        }
        return win.ClientInstalled || win.ServerInstalledAt is not null ? Loc.F("Coop {0} installed.", latest.Tag) : null;
    }

    private sealed record Found(string? GameRoot, string? GameVersion, IReadOnlyList<InstalledCoopClient> Clients,
        IReadOnlyList<InstalledCoopServer> Servers, string? ClientBlocked);

    /// <summary>What this PC has: Coop clients in the game's Modules and the Workshop, and every Coop server ModderLords can find.</summary>
    private static Found Look(Profile profile)
    {
        var gameRoot = ClientLauncher.ResolveGameRoot(profile);
        var onlyProfile = false;
#if DEBUG
        // Dev builds only: look at nothing but the profile's own folders, so the first-run offer can be tried on a PC
        // that has Coop in the Workshop or a nightly (docs/DEVELOPMENT.md, "Trying the Coop download offer").
        onlyProfile = Environment.GetEnvironmentVariable("MODDERLORDS_COOP_LOOKUP") == "profile";
#endif
        var workshop = onlyProfile ? [] : ServerPaths.SteamLibraries()
            .Select(lib => Path.Combine(lib, "steamapps", "workshop", "content", "261550", ServerPaths.CoopWorkshopItemId.ToString()));
        var clients = CoopInstaller.FindClients(gameRoot, workshop);

        var roots = onlyProfile ? CoopInstaller.KnownServerRoots().ToList() : ServerPaths.FindCoopServerRoots().ToList();
        if (profile.DedicatedServerRoot is { } configured && CoopInstallPlanner.IsServerRoot(configured)) roots.Add(configured);
        var servers = roots.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(r => new InstalledCoopServer(r, CoopInstaller.ServerCoopVersion(r))).ToList();

        var blocked = gameRoot is null ? "Bannerlord was not found" : CoopInstaller.ClientFolderProblem(gameRoot);
        return new Found(gameRoot, gameRoot is null ? null : CoopGameSupport.GameVersion(gameRoot), clients, servers, blocked);
    }

    internal static bool NonEmptyDirectory(string path)
    {
        try { return Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any(); }
        catch (Exception) { return true; }
    }
}
