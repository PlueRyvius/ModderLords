namespace ModderLords.Core.CoopDownload;

/// <summary>A Coop client module found on this PC: its manifest id ("Coop" or "CoopNightly"), its version and folder.</summary>
public sealed record InstalledCoopClient(string Id, string? Version, string Folder, bool IsWorkshop);

/// <summary>A Coop dedicated server package found on this PC, and the Coop version its engine carries.</summary>
public sealed record InstalledCoopServer(string Root, string? Version);

/// <summary>Why a Coop download is offered.</summary>
/// <summary>
/// What the offer is: nothing; Coop for a PC with none; a newer release of what is installed; or the dedicated server
/// for a PC that has the game module but no server (only when the user asked, with Updates).
/// </summary>
public enum CoopOfferKind { None, FirstInstall, Update, AddServer }

/// <summary>What to offer: which of the two packages, and the versions they would replace (null when there is none).</summary>
public sealed record CoopOffer(CoopOfferKind Kind, bool Client, bool Server, string? ClientFrom = null, string? ServerFrom = null)
{
    public static CoopOffer Nothing { get; } = new(CoopOfferKind.None, false, false);
}

/// <summary>
/// Decides what to offer and where things go. Pure: every input is passed in, so each rule has a test.
/// </summary>
public static class CoopInstallPlanner
{
    public const string ClientModuleId = "Coop";
    public const string NightlyModuleId = "CoopNightly";
    /// <summary>The server package's own program: ServerTUI.exe since Coop 0.1.9, BannerlordCoopServer.exe before.</summary>
    public static readonly IReadOnlyList<string> ServerExeNames = ["ServerTUI.exe", "BannerlordCoopServer.exe"];

    /// <summary>Whether <paramref name="fileName"/> is a server package's own program, of any Coop version.</summary>
    public static bool IsServerExeName(string fileName) =>
        ServerExeNames.Any(n => n.Equals(fileName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether <paramref name="folder"/> is the top of a Coop server package, of any Coop version.</summary>
    public static bool IsServerRoot(string folder) => ServerExeNames.Any(n => File.Exists(Path.Combine(folder, n)));

    /// <summary>
    /// The offer for <paramref name="latest"/>. A PC with no Coop client and no Coop server at all is offered both
    /// (first install). Otherwise only what is installed and older than the release is offered: a player without a
    /// server is never pushed a 2.6 GB server, and someone running the nightlies (CoopNightly) keeps them.
    /// Nothing is offered for a release the user turned down (<paramref name="declinedTag"/>), and a part they left
    /// unticked for a release (<paramref name="declinedClientTag"/>, <paramref name="declinedServerTag"/>) is left out.
    /// </summary>
    /// <param name="offerMissingServer">The user asked (Updates): a PC with the game module and no server is offered the
    /// server too, so a player who skipped it can host later.</param>
    /// <param name="clientFolderBlocked">The game's Modules\Coop folder cannot take a release (a nightly or a link lives there).</param>
    public static CoopOffer Decide(CoopManifest latest, IReadOnlyList<InstalledCoopClient> clients, IReadOnlyList<InstalledCoopServer> servers,
        string? declinedTag, bool clientFolderBlocked = false, string? declinedClientTag = null, string? declinedServerTag = null,
        bool offerMissingServer = false)
    {
        if (Covers(declinedTag, latest)) return CoopOffer.Nothing;
        var due = WhatIsDue(latest, clients, servers, clientFolderBlocked, offerMissingServer);
        var client = due.Client && !Covers(declinedClientTag, latest);
        var server = due.Server && !Covers(declinedServerTag, latest);
        if (!client && !server) return CoopOffer.Nothing;
        return due with
        {
            Client = client, Server = server,
            ClientFrom = client ? due.ClientFrom : null, ServerFrom = server ? due.ServerFrom : null,
        };
    }

    /// <summary>Whether a release the user answered (<paramref name="tag"/>) is this one or a later one.</summary>
    private static bool Covers(string? tag, CoopManifest latest) =>
        tag is not null && CoopManifest.ParseVersion(tag) is { } answered && CoopManifest.Compare(answered, latest.Version) >= 0;

    private static CoopOffer WhatIsDue(CoopManifest latest, IReadOnlyList<InstalledCoopClient> clients, IReadOnlyList<InstalledCoopServer> servers,
        bool clientFolderBlocked, bool offerMissingServer)
    {
        if (clients.Count == 0 && servers.Count == 0)
            return new CoopOffer(CoopOfferKind.FirstInstall, Client: !clientFolderBlocked, Server: true);

        // A release client is "Coop": the nightly id is a separate install the user chose, and is left alone.
        var releaseClients = clients.Where(c => c.Id.Equals(ClientModuleId, StringComparison.OrdinalIgnoreCase)).ToList();
        var clientHave = Newest(releaseClients.Select(c => c.Version));
        var clientOld = releaseClients.Count > 0 && !clientFolderBlocked && IsOlder(clientHave, latest.Version);

        var serverHave = Newest(servers.Select(s => s.Version));
        var serverOld = servers.Count > 0 && IsOlder(serverHave, latest.Version);

        if (offerMissingServer && servers.Count == 0)
            return clientOld
                ? new CoopOffer(CoopOfferKind.Update, true, true, Display(clientHave))
                : new CoopOffer(CoopOfferKind.AddServer, false, true);

        if (!clientOld && !serverOld) return CoopOffer.Nothing;
        return new CoopOffer(CoopOfferKind.Update, clientOld, serverOld,
            clientOld ? Display(clientHave) : null, serverOld ? Display(serverHave) : null);
    }

    /// <summary>Unknown counts as older: a package whose version cannot be read is offered the release.</summary>
    private static bool IsOlder(Version? have, Version latest) => have is null || CoopManifest.Compare(have, latest) < 0;

    private static Version? Newest(IEnumerable<string?> versions) =>
        versions.Select(CoopManifest.ParseVersion).Where(v => v is not null).Select(v => v!).OrderByDescending(v => v, Comparer<Version>.Create(CoopManifest.Compare)).FirstOrDefault();

    private static string Display(Version? v) => v is null ? "?" : "v" + v;

    // ---- where things go ------------------------------------------------------------------------------------------

    /// <summary>The release client's folder: the game's own Modules\Coop.</summary>
    public static string ClientFolder(string gameRoot) => Path.Combine(gameRoot, "Modules", ClientModuleId);

    /// <summary>
    /// Why the game's Modules\Coop cannot take a release client, or null when it can. A folder that is a link (it may
    /// point into the Workshop's folder, which Steam manages) or that holds another module (the nightly's CoopNightly)
    /// is left alone.
    /// </summary>
    public static string? ClientFolderProblem(string? existingId, bool isLink)
    {
        if (isLink) return "Modules\\Coop is a link to another folder, so it is left alone";
        if (existingId is null || existingId.Equals(ClientModuleId, StringComparison.OrdinalIgnoreCase)) return null;
        if (existingId.Equals(NightlyModuleId, StringComparison.OrdinalIgnoreCase)) return "Modules\\Coop holds the Coop nightly (CoopNightly), which is left alone";
        return $"Modules\\Coop holds another module ({existingId}), which is left alone";
    }

    /// <summary>
    /// Where a new server goes unless the user picks another folder: Documents\BannerlordCoop Dedicated Server v0.1.8,
    /// or the user's own folder when Documents is kept in OneDrive (a 4 GB server does not belong in a synced folder).
    /// A name already taken by something else gets " (2)", " (3)" and so on.
    /// </summary>
    public static string DefaultServerFolder(string documents, string userProfile, string tag, Func<string, bool> occupied)
    {
        var parent = string.IsNullOrWhiteSpace(documents) || documents.Contains("OneDrive", StringComparison.OrdinalIgnoreCase)
            ? userProfile : documents;
        var name = $"BannerlordCoop Dedicated Server {tag}";
        var candidate = Path.Combine(parent, name);
        for (var i = 2; occupied(candidate) && i < 100; i++) candidate = Path.Combine(parent, $"{name} ({i})");
        return candidate;
    }

    /// <summary>
    /// Why <paramref name="folder"/> cannot take a new server, or null when it can. It must be a full path to a new
    /// or empty folder, and outside every place someone else manages or cleans up: Steam's folders (a Workshop
    /// download is replaced by Steam), the game's own folder, the folder ModderLords runs from (which may be an
    /// archive tool's temporary folder), and Windows' temporary folder.
    /// </summary>
    public static string? ServerFolderProblem(string folder, string? gameRoot, string appDir, string tempDir, Func<string, bool> isNonEmptyDirectory)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder)) return "Choose a full folder path, such as D:\\Games\\Coop Server.";
        string full;
        try { full = Path.GetFullPath(folder); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return "That is not a valid folder path."; }
        if (Path.GetPathRoot(full) is { } root && Under(root, full)) return "Choose a folder, not the top of a drive.";
        var parts = full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p.Equals("steamapps", StringComparison.OrdinalIgnoreCase)))
            return "Steam manages that folder. Choose a folder outside Steam.";
        if (gameRoot is not null && Under(gameRoot, full)) return "That is inside Bannerlord's own folder. Choose a folder outside the game.";
        if (Under(appDir, full)) return "That is inside the folder ModderLords runs from. Choose another folder.";
        if (Under(tempDir, full)) return "That is a temporary folder that Windows or an archive tool may empty. Choose another folder.";
        if (isNonEmptyDirectory(full)) return "That folder is not empty. Choose a new or empty folder.";
        return null;
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="parent"/> or inside it.</summary>
    public static bool Under(string parent, string path)
    {
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        var c = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return c.Equals(p, StringComparison.OrdinalIgnoreCase)
               || c.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Disk space a server install needs on the drive it goes to: the extracted package, which the archive does not
    /// say until it is downloaded (v0.1.8: 2.6 GB packed, 3.9 GB unpacked), so 1.6 times the download, plus 5%.
    /// </summary>
    public static long ServerExtractEstimate(long archiveBytes) => (long)(archiveBytes * 1.6) + (archiveBytes / 20);

    /// <summary>
    /// What each drive needs: the downloads (less what an earlier attempt already has) on the download drive, and the
    /// unpacked server on the server's drive. One drive holding both needs the sum.
    /// </summary>
    public static IReadOnlyDictionary<string, long> SpaceNeeded(string downloadDir, long downloadBytes, string? serverFolder, long serverBytes)
    {
        var need = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        void Add(string path, long bytes)
        {
            if (bytes <= 0) return;
            var root = Path.GetPathRoot(Path.GetFullPath(path)) ?? path;
            need[root] = need.GetValueOrDefault(root) + bytes;
        }
        Add(downloadDir, downloadBytes);
        if (serverFolder is not null) Add(serverFolder, serverBytes);
        return need;
    }
}
