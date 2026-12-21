using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ModderLords.App.Localization;
using ModderLords.Core.CoopDownload;
using ModderLords.Core.Updates;

namespace ModderLords.App;

/// <summary>
/// Asks whether to download Bannerlord Coop (the client module and/or the dedicated server, each with its own tick box),
/// and on Yes downloads, checks and installs the ticked ones with progress and a Cancel. Nothing is downloaded before Yes. The order keeps every
/// failure harmless: the small client zip first, to check it fits the installed game before 2.6 GB is fetched; then
/// the server into a new folder; the game's Modules\Coop is replaced last.
/// </summary>
public partial class CoopDownloadWindow : Window
{
    private readonly CoopManifest _manifest;
    private readonly CoopOffer _offer;
    private readonly string? _gameRoot;
    private readonly string? _gameVersion;
    private readonly Func<string, string?> _folderProblem;
    private readonly CheckBox? _clientBox;
    private readonly CheckBox? _serverBox;
    private CancellationTokenSource? _cancel;
    private bool _running;
    private bool _finished;

    /// <summary>The user said No: the caller remembers the release so it is not offered again.</summary>
    public bool Declined { get; private set; }

    /// <summary>The release does not fit this PC's game; the caller treats it as declined.</summary>
    public bool DoesNotFit { get; private set; }

    /// <summary>The user said Yes with the game module unticked: the caller remembers it for this release.</summary>
    public bool SkippedClient { get; private set; }

    /// <summary>The user said Yes with the dedicated server unticked.</summary>
    public bool SkippedServer { get; private set; }

    public bool ClientInstalled { get; private set; }
    public string? ServerInstalledAt { get; private set; }

    public CoopDownloadWindow(CoopManifest manifest, CoopOffer offer, string? gameRoot, string? gameVersion, string defaultServerFolder,
        Func<string, string?> folderProblem)
    {
        InitializeComponent();
        _manifest = manifest;
        _offer = offer;
        _gameRoot = gameRoot;
        _gameVersion = gameVersion;
        _folderProblem = folderProblem;

        if (offer.Client)
            _clientBox = AddPart(Loc.F("Coop {0} game module ({1}), into {2}", manifest.Tag, Size(manifest.Client.Bytes),
                gameRoot is null ? "Modules\\Coop" : CoopInstallPlanner.ClientFolder(gameRoot))
                + (offer.ClientFrom is { } c ? Loc.F(", replacing {0}", c) : ""),
                Loc.T("Every player needs it to join a Coop server."));
        if (offer.Server)
            _serverBox = AddPart(Loc.F("Coop {0} dedicated server ({1} download, about {2} installed)", manifest.Tag, Size(manifest.Server.Bytes),
                Size(CoopInstallPlanner.ServerExtractEstimate(manifest.Server.Bytes)))
                + (offer.ServerFrom is { } s ? Loc.F(". Your {0} server stays where it is.", s) : ""),
                Loc.T("Only needed to host a server."));
        if (offer.Kind == CoopOfferKind.FirstInstall && !offer.Client)
            Packages.Children.Add(new TextBlock
            {
                Text = Loc.T("The game module is not included: Bannerlord was not found, or its Modules\\Coop folder holds something ModderLords leaves alone."),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4),
            });

        ServerFolder.Text = defaultServerFolder;
        Validate();
    }

    /// <summary>Whether the game module is part of what Yes downloads.</summary>
    public bool WantsClient => _clientBox?.IsChecked == true;

    /// <summary>Whether the dedicated server is part of what Yes downloads.</summary>
    public bool WantsServer => _serverBox?.IsChecked == true;

    /// <summary>One package the offer holds: a tick box, ticked to start with, and a muted line saying who needs it.</summary>
    private CheckBox AddPart(string text, string who)
    {
        var lines = new StackPanel();
        lines.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        var whoLine = new TextBlock { Text = who, TextWrapping = TextWrapping.Wrap };
        whoLine.SetResourceReference(TextBlock.ForegroundProperty, "MutedForeground");
        lines.Children.Add(whoLine);
        var box = new CheckBox { Content = lines, IsChecked = true, Margin = new Thickness(0, 0, 0, 6), VerticalContentAlignment = VerticalAlignment.Top };
        box.Checked += (_, _) => Validate();
        box.Unchecked += (_, _) => Validate();
        Packages.Children.Add(box);
        return box;
    }

    private static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{Math.Max(1, bytes >> 20)} MB";

    private void ServerFolder_Changed(object sender, TextChangedEventArgs e) => Validate();

    private bool Validate()
    {
        // A first install's question names what is ticked; with nothing ticked it names the whole offer.
        var (client, server) = WantsClient || WantsServer ? (WantsClient, WantsServer) : (_offer.Client, _offer.Server);
        Question.Text = _offer.Kind switch
        {
            CoopOfferKind.FirstInstall => client
                ? server ? Loc.T("Download Coop and the Coop dedicated server?") : Loc.T("Download Coop?")
                : Loc.T("Download the Coop dedicated server?"),
            CoopOfferKind.AddServer => Loc.T("Download the Coop dedicated server?"),
            _ => Loc.F("Coop {0} is available. Download it?", _manifest.Tag),
        };
        ServerFolderPanel.Visibility = WantsServer ? Visibility.Visible : Visibility.Collapsed;
        var problem = WantsServer ? _folderProblem(ServerFolder.Text.Trim()) : null;
        ShowProblem(problem);
        var ok = problem is null && (WantsClient || WantsServer);
        YesButton.IsEnabled = ok;
        return ok;
    }

    private void ShowProblem(string? text)
    {
        Problem.Text = text ?? "";
        Problem.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("Choose a folder for the Coop dedicated server") };
        if (dlg.ShowDialog(this) != true) return;
        // A folder that already has things in it gets the server in a new folder inside it.
        var chosen = dlg.FolderName;
        ServerFolder.Text = Directory.Exists(chosen) && Directory.EnumerateFileSystemEntries(chosen).Any()
            ? Path.Combine(chosen, $"BannerlordCoop Dedicated Server {_manifest.Tag}")
            : chosen;
    }

    /// <summary>No: not this release. Closing the window without answering asks again on a later start.</summary>
    private void No_Click(object sender, RoutedEventArgs e)
    {
        if (_running) { _cancel?.Cancel(); return; }
        if (!_finished) Declined = true;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Closing mid-way stops the work; the window closes once it has cleaned up.
        if (_running)
        {
            _cancel?.Cancel();
            e.Cancel = true;
            return;
        }
        base.OnClosing(e);
    }

    private async void Yes_Click(object sender, RoutedEventArgs e)
    {
        if (_finished) { Close(); return; }
        if (!Validate()) return;
        if (SpaceProblem() is { } space) { ShowProblem(space); return; }
        if (WantsClient && Process.GetProcessesByName("Bannerlord").Length > 0)
        {
            ShowProblem(Loc.T("Close Bannerlord first: its Modules\\Coop folder is in use while the game runs."));
            return;
        }

        SkippedClient = _offer.Client && !WantsClient;
        SkippedServer = _offer.Server && !WantsServer;
        _running = true;
        _cancel = new CancellationTokenSource();
        ShowProblem(null);
        YesButton.Visibility = Visibility.Collapsed;
        NoButton.Content = Loc.T("Cancel");
        ServerFolder.IsEnabled = false;
        Packages.IsEnabled = false;
        ServerFolderPanel.IsEnabled = false;
        ProgressPanel.Visibility = Visibility.Visible;
        try
        {
            await RunAsync(_cancel.Token);
            Step.Text = ServerInstalledAt is { } at
                ? ClientInstalled ? Loc.F("Done. Coop {0} is installed, and the server is in {1}.", _manifest.Tag, at)
                                  : Loc.F("Done. The Coop {0} server is in {1}.", _manifest.Tag, at)
                : Loc.F("Done. Coop {0} is installed.", _manifest.Tag);
            Bar.Value = 1;
            Detail.Text = "";
        }
        catch (OperationCanceledException)
        {
            Step.Text = Loc.T("Stopped. Nothing was changed. The part already downloaded is kept, so the next try resumes.");
        }
        catch (Exception ex)
        {
            Step.Text = Loc.T("Coop was not installed.");
            ShowProblem(ex.Message);
        }
        finally
        {
            _running = false;
            _finished = true;
            NoButton.Content = Loc.T("Close");
        }
    }

    private string? SpaceProblem()
    {
        var downloads = CoopInstaller.DownloadDir(_manifest.Tag);
        var toDownload = (WantsClient ? Remaining(_manifest.Client) : 0) + (WantsServer ? Remaining(_manifest.Server) : 0);
        var need = CoopInstallPlanner.SpaceNeeded(downloads, toDownload, WantsServer ? ServerFolder.Text.Trim() : null,
            CoopInstallPlanner.ServerExtractEstimate(_manifest.Server.Bytes));
        foreach (var (drive, bytes) in need)
        {
            long free;
            try { free = new DriveInfo(drive).AvailableFreeSpace; }
            catch (Exception) { continue; }
            if (free < bytes) return Loc.F("Not enough free space on {0}: {1} is needed and {2} is free.", drive, Size(bytes), Size(free));
        }
        return null;

        long Remaining(CoopPackage p)
        {
            var file = Path.Combine(downloads, p.Name);
            if (File.Exists(file)) return 0;
            var part = file + CoopPackageDownloader.PartSuffix;
            return p.Bytes - (File.Exists(part) ? new FileInfo(part).Length : 0);
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var http = UpdateInstaller.CreateDownloadClient();
        var downloads = CoopInstaller.DownloadDir(_manifest.Tag);

        // 1. The client zip: small, and it says which game this release is for. Only when the game module is wanted.
        string? zip = null;
        StagedCoopClient? staged = null;
        try
        {
            if (WantsClient && _gameRoot is not null)
            {
                Step.Text = Loc.F("Downloading {0}…", _manifest.Client.Name);
                var clientZip = await CoopPackageDownloader.DownloadAsync(_manifest.Client, downloads, http, Bytes(_manifest.Client.Bytes), ct);
                zip = clientZip;
                Step.Text = Loc.T("Checking the game module…");
                staged = await Task.Run(() => CoopInstaller.StageClient(clientZip, _manifest, _gameRoot), ct);
                if (CoopInstaller.FitProblem(staged, _gameVersion, _manifest.Tag) is { } fit)
                {
                    DoesNotFit = true;
                    throw new InvalidOperationException(fit);
                }
            }

            // 2. The server, into its own new folder.
            if (WantsServer)
            {
                Step.Text = Loc.F("Downloading {0}…", _manifest.Server.Name);
                var archive = await CoopPackageDownloader.DownloadAsync(_manifest.Server, downloads, http, Bytes(_manifest.Server.Bytes), ct);
                Step.Text = Loc.T("Unpacking the dedicated server…");
                var folder = ServerFolder.Text.Trim();
                var total = await Task.Run(() => CoopInstaller.UnpackedSize(archive), ct);
                await CoopInstaller.InstallServerAsync(archive, _manifest, folder, Bytes(total), ct);
                ServerInstalledAt = folder;
                TryDeleteFile(archive);
            }

            // 3. Modules\Coop, last.
            if (staged is not null)
            {
                // Not cancelled from here: the server is already in place, and this is one rename.
                Step.Text = Loc.T("Installing the game module…");
                CoopInstaller.CommitClient(staged, _gameRoot!);
                staged = null;
                ClientInstalled = true;
            }
            if (zip is not null) TryDeleteFile(zip);
            try { if (Directory.Exists(downloads) && !Directory.EnumerateFileSystemEntries(downloads).Any()) Directory.Delete(downloads); }
            catch (Exception) { }
        }
        finally
        {
            if (staged is not null) CoopInstaller.Discard(staged);
        }
    }

    /// <summary>Progress for one file: the bar and "x / y MB", throttled to what the eye can follow.</summary>
    private IProgress<long> Bytes(long total)
    {
        var last = 0L;
        return new Progress<long>(done =>
        {
            if (done != total && Environment.TickCount64 - last < 100) return;
            last = Environment.TickCount64;
            Bar.Value = total > 0 ? Math.Min(1, done / (double)total) : 0;
            Detail.Text = $"{done >> 20} / {total >> 20} MB";
        });
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); } catch (Exception) { }
    }
}
