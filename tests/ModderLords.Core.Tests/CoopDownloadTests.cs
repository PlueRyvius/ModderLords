using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using ModderLords.Core.CoopDownload;

namespace ModderLords.Core.Tests;

/// <summary>
/// The offer to download Coop and its dedicated server (2026-12-01): reading a Coop release's manifest.json, deciding
/// what to offer, choosing where things go, and downloading, checking and installing them.
/// </summary>
[Collection("DownloadedMods root")]   // shares CoopInstaller.InstallsFileOverride with LocalCoopDropTests
public sealed class CoopDownloadTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ModderLords-coop-download-" + Guid.NewGuid().ToString("N"));

    public CoopDownloadTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        CoopInstaller.InstallsFileOverride = null;
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    /// <summary>The manifest.json of the v0.1.8 release, as published on 2026-11-21.</summary>
    private const string V018 = """
        {
          "tag": "v0.1.8",
          "client_sha": "ff01e7c6705f0c716633d3d4d839f94f3c0ccae9",
          "server_sha": "d4f212472a6a9da9fe0aa7347170acbe8f184d53",
          "windows": {
            "name": "BannerlordCoop-DedicatedServer-Win64-v0.1.8.7z",
            "bytes": 2640033244,
            "sha256": "2a001ef0bf8ded39a7deb9f315fd7a8f7deccefb588f12feba0c1182eb5421ca",
            "url": "https://pub-c80efa34191141fd803f8508e025f726.r2.dev/release/v0.1.8/BannerlordCoop-DedicatedServer-Win64-v0.1.8.7z"
          },
          "client": {
            "name": "BannerlordCoop-v0.1.8.zip",
            "bytes": 13351745,
            "sha256": "e04fa86aeb1f485fbaaf29f2d3263d9df22c2a857c49eceda38ddd92ced7bae8",
            "url": "https://pub-c80efa34191141fd803f8508e025f726.r2.dev/release/v0.1.8/BannerlordCoop-v0.1.8.zip"
          }
        }
        """;

    private static CoopManifest Latest => CoopManifest.Parse(V018)!;

    // ---- the manifest -------------------------------------------------------------------------------------------

    [Fact]
    public void Reads_the_published_manifest()
    {
        var m = CoopManifest.Parse(V018);
        Assert.NotNull(m);
        Assert.Equal("v0.1.8", m.Tag);
        Assert.Equal(new Version(0, 1, 8), m.Version);
        Assert.Equal("BannerlordCoop-v0.1.8.zip", m.Client.Name);
        Assert.Equal(13351745, m.Client.Bytes);
        Assert.Equal("BannerlordCoop-DedicatedServer-Win64-v0.1.8.7z", m.Server.Name);
        Assert.Equal(2640033244, m.Server.Bytes);
        Assert.Equal("2a001ef0bf8ded39a7deb9f315fd7a8f7deccefb588f12feba0c1182eb5421ca", m.Server.Sha256);
    }

    [Theory]
    [InlineData("\"https://pub-c80efa34191141fd803f8508e025f726.r2.dev/release/v0.1.8/BannerlordCoop-v0.1.8.zip\"", "\"http://example.com/BannerlordCoop-v0.1.8.zip\"")]
    [InlineData("\"e04fa86aeb1f485fbaaf29f2d3263d9df22c2a857c49eceda38ddd92ced7bae8\"", "\"e04fa86a\"")]
    [InlineData("\"e04fa86aeb1f485fbaaf29f2d3263d9df22c2a857c49eceda38ddd92ced7bae8\"", "\"zz4fa86aeb1f485fbaaf29f2d3263d9df22c2a857c49eceda38ddd92ced7bae8\"")]
    [InlineData("\"BannerlordCoop-v0.1.8.zip\"", "\"..\\\\evil.zip\"")]
    [InlineData("13351745", "0")]
    [InlineData("\"v0.1.8\"", "\"v0.1.8-rc1\"")]
    [InlineData("\"windows\"", "\"linux\"")]
    public void Refuses_a_manifest_it_cannot_trust(string original, string replacement) =>
        Assert.Null(CoopManifest.Parse(V018.Replace(original, replacement)));

    [Fact]
    public void Local_file_urls_only_for_a_test_feed()
    {
        var json = V018.Replace("https://pub-c80efa34191141fd803f8508e025f726.r2.dev/release/v0.1.8/BannerlordCoop-v0.1.8.zip", "file:///C:/feed/BannerlordCoop-v0.1.8.zip");
        Assert.Null(CoopManifest.Parse(json));
        Assert.NotNull(CoopManifest.Parse(json, allowLocalFiles: true));
    }

    [Theory]
    [InlineData("v0.1.8", "0.1.8")]
    [InlineData("V0.1.8", "0.1.8")]
    [InlineData("0.1.8", "0.1.8")]
    [InlineData("v0.1.8.2", "0.1.8.2")]
    public void Parses_release_versions(string text, string expected) =>
        Assert.Equal(Version.Parse(expected), CoopManifest.ParseVersion(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v0.1")]
    [InlineData("v0.1.8-nightly")]
    [InlineData("e1.5.7.1")]
    [InlineData("v0.1.x")]
    public void Refuses_what_is_not_a_release_version(string? text) => Assert.Null(CoopManifest.ParseVersion(text));

    [Theory]
    [InlineData("v0.1.7", "v0.1.8", -1)]
    [InlineData("v0.1.8", "v0.1.8.0", 0)]
    [InlineData("v0.1.10", "v0.1.9", 1)]
    [InlineData("v0.2.0", "v0.1.99", 1)]
    public void Compares_versions_numerically(string a, string b, int sign) =>
        Assert.Equal(sign, Math.Sign(CoopManifest.Compare(CoopManifest.ParseVersion(a)!, CoopManifest.ParseVersion(b)!)));

    [Fact]
    public void Finds_the_manifest_asset_of_the_latest_release()
    {
        const string release = """
            {"tag_name":"v0.1.8","draft":false,"prerelease":false,"assets":[
              {"name":"BannerlordCoop-v0.1.8.zip","browser_download_url":"https://github.com/x/BannerlordCoop-v0.1.8.zip"},
              {"name":"manifest.json","browser_download_url":"https://github.com/x/manifest.json"}]}
            """;
        Assert.Equal(("v0.1.8", "https://github.com/x/manifest.json"), CoopReleaseFeed.ManifestUrl(release));
        Assert.Null(CoopReleaseFeed.ManifestUrl(release.Replace("\"prerelease\":false", "\"prerelease\":true")));
        Assert.Null(CoopReleaseFeed.ManifestUrl(release.Replace("manifest.json", "notes.txt")));
        Assert.Null(CoopReleaseFeed.ManifestUrl("not json"));
    }

    // ---- what to offer --------------------------------------------------------------------------------------------

    private static InstalledCoopClient Client(string id, string version, bool workshop = false) => new(id, version, $@"C:\x\{id}", workshop);
    private static InstalledCoopServer Server(string version) => new($@"C:\servers\{version}", version);

    [Fact]
    public void A_PC_with_neither_is_offered_both()
    {
        var offer = CoopInstallPlanner.Decide(Latest, [], [], null);
        Assert.Equal(new CoopOffer(CoopOfferKind.FirstInstall, true, true), offer);
    }

    [Fact]
    public void Up_to_date_is_offered_nothing() =>
        Assert.Equal(CoopOffer.Nothing, CoopInstallPlanner.Decide(Latest, [Client("Coop", "v0.1.8")], [Server("v0.1.8")], null));

    [Fact]
    public void An_older_client_and_server_are_both_offered_the_update()
    {
        var offer = CoopInstallPlanner.Decide(Latest, [Client("Coop", "v0.1.7", workshop: true)], [Server("v0.1.7")], null);
        Assert.Equal(new CoopOffer(CoopOfferKind.Update, true, true, "v0.1.7", "v0.1.7"), offer);
    }

    [Fact]
    public void A_player_without_a_server_is_not_pushed_one()
    {
        var offer = CoopInstallPlanner.Decide(Latest, [Client("Coop", "v0.1.7")], [], null);
        Assert.Equal(new CoopOffer(CoopOfferKind.Update, true, false, "v0.1.7"), offer);
    }

    [Fact]
    public void The_newest_server_counts()
    {
        // The Workshop's 0.1.7 server for game v1.4.8 stays beside a 0.1.8 one: that is not out of date.
        var offer = CoopInstallPlanner.Decide(Latest, [Client("Coop", "v0.1.8")], [Server("v0.1.7"), Server("v0.1.8")], null);
        Assert.Equal(CoopOffer.Nothing, offer);
    }

    [Fact]
    public void A_nightly_client_is_left_alone()
    {
        var offer = CoopInstallPlanner.Decide(Latest, [Client("CoopNightly", "v0.1.8")], [Server("v0.1.7")], null);
        Assert.Equal(new CoopOffer(CoopOfferKind.Update, false, true, null, "v0.1.7"), offer);
    }

    [Fact]
    public void A_blocked_client_folder_takes_no_client()
    {
        Assert.Equal(new CoopOffer(CoopOfferKind.FirstInstall, false, true), CoopInstallPlanner.Decide(Latest, [], [], null, clientFolderBlocked: true));
        Assert.Equal(CoopOffer.Nothing, CoopInstallPlanner.Decide(Latest, [Client("Coop", "v0.1.7")], [], null, clientFolderBlocked: true));
    }

    [Fact]
    public void Updates_offers_the_server_to_a_player_who_has_only_the_game_module()
    {
        var current = new[] { Client("Coop", "v0.1.8") };
        // Startup never pushes a server on a player.
        Assert.Equal(CoopOffer.Nothing, CoopInstallPlanner.Decide(Latest, current, [], null));
        // Updates (the user asked) offers it on its own, and with a newer game module when one is due.
        Assert.Equal(new CoopOffer(CoopOfferKind.AddServer, false, true),
            CoopInstallPlanner.Decide(Latest, current, [], null, offerMissingServer: true));
        Assert.Equal(new CoopOffer(CoopOfferKind.Update, true, true, "v0.1.7"),
            CoopInstallPlanner.Decide(Latest, [Client("Coop", "v0.1.7")], [], null, offerMissingServer: true));
        // A PC that has a server is unchanged.
        Assert.Equal(CoopOffer.Nothing, CoopInstallPlanner.Decide(Latest, current, [Server("v0.1.8")], null, offerMissingServer: true));
    }

    [Fact]
    public void A_part_left_unticked_is_left_out_of_that_release_only()
    {
        var both = new[] { Client("Coop", "v0.1.7") };
        var servers = new[] { Server("v0.1.7") };
        Assert.Equal(new CoopOffer(CoopOfferKind.Update, true, false, "v0.1.7"),
            CoopInstallPlanner.Decide(Latest, both, servers, null, declinedServerTag: "v0.1.8"));
        Assert.Equal(new CoopOffer(CoopOfferKind.Update, false, true, null, "v0.1.7"),
            CoopInstallPlanner.Decide(Latest, both, servers, null, declinedClientTag: "v0.1.8"));
        Assert.Equal(CoopOffer.Nothing,
            CoopInstallPlanner.Decide(Latest, both, servers, null, declinedClientTag: "v0.1.8", declinedServerTag: "v0.1.8"));
        // Unticked for an older release: the newer one offers it again.
        Assert.Equal(new CoopOffer(CoopOfferKind.Update, true, true, "v0.1.7", "v0.1.7"),
            CoopInstallPlanner.Decide(Latest, both, servers, null, declinedServerTag: "v0.1.7"));
    }

    [Fact]
    public void A_declined_release_is_not_offered_again_but_a_newer_one_is()
    {
        Assert.Equal(CoopOffer.Nothing, CoopInstallPlanner.Decide(Latest, [], [], "v0.1.8"));
        Assert.Equal(CoopOfferKind.FirstInstall, CoopInstallPlanner.Decide(Latest, [], [], "v0.1.7").Kind);
    }

    [Theory]
    [InlineData(null, false, null)]
    [InlineData("Coop", false, null)]
    [InlineData("CoopNightly", false, "nightly")]
    [InlineData("SomethingElse", false, "another module")]
    [InlineData("Coop", true, "link")]
    public void Says_when_Modules_Coop_cannot_take_the_release(string? id, bool isLink, string? expected)
    {
        var problem = CoopInstallPlanner.ClientFolderProblem(id, isLink);
        if (expected is null) Assert.Null(problem);
        else Assert.Contains(expected, problem!, StringComparison.OrdinalIgnoreCase);
    }

    // ---- where the server goes ------------------------------------------------------------------------------------

    [Fact]
    public void The_default_server_folder_is_in_Documents()
    {
        Assert.Equal(@"C:\Users\p\Documents\BannerlordCoop Dedicated Server v0.1.8",
            CoopInstallPlanner.DefaultServerFolder(@"C:\Users\p\Documents", @"C:\Users\p", "v0.1.8", _ => false));
    }

    [Fact]
    public void Not_in_a_OneDrive_Documents()
    {
        Assert.Equal(@"C:\Users\p\BannerlordCoop Dedicated Server v0.1.8",
            CoopInstallPlanner.DefaultServerFolder(@"C:\Users\p\OneDrive\Documents", @"C:\Users\p", "v0.1.8", _ => false));
    }

    [Fact]
    public void A_taken_name_gets_a_number()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\D\BannerlordCoop Dedicated Server v0.1.8", @"C:\D\BannerlordCoop Dedicated Server v0.1.8 (2)" };
        Assert.Equal(@"C:\D\BannerlordCoop Dedicated Server v0.1.8 (3)", CoopInstallPlanner.DefaultServerFolder(@"C:\D", @"C:\U", "v0.1.8", taken.Contains));
    }

    private static string? Problem(string folder, bool nonEmpty = false) => CoopInstallPlanner.ServerFolderProblem(folder,
        gameRoot: @"D:\Steam\steamapps\common\Mount & Blade II Bannerlord",
        appDir: @"C:\Users\p\AppData\Local\Temp\Rar$EXa1234.5678\ModderLords",
        tempDir: @"C:\Users\p\AppData\Local\Temp", _ => nonEmpty);

    [Theory]
    [InlineData(@"D:\Games\Coop Server")]
    [InlineData(@"C:\Users\p\Documents\BannerlordCoop Dedicated Server v0.1.8")]
    public void Accepts_an_ordinary_new_folder(string folder) => Assert.Null(Problem(folder));

    [Theory]
    [InlineData(@"relative\folder", "full folder path")]
    [InlineData(@"D:\", "top of a drive")]
    [InlineData(@"D:\Steam\steamapps\workshop\content\261550\3770450698\DedicatedServer", "Steam")]
    [InlineData(@"E:\SteamLibrary\steamapps\common\Coop", "Steam")]
    [InlineData(@"C:\Users\p\AppData\Local\Temp\Rar$EXa1234.5678\ModderLords\server", "ModderLords runs from")]
    [InlineData(@"C:\Users\p\AppData\Local\Temp\coop", "temporary")]
    public void Refuses_folders_someone_else_manages(string folder, string expected) =>
        Assert.Contains(expected, Problem(folder)!, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Refuses_the_game_folder_and_a_folder_with_files()
    {
        Assert.Contains("Bannerlord", CoopInstallPlanner.ServerFolderProblem(@"D:\Games\Bannerlord\Server", @"D:\Games\Bannerlord", @"C:\ML", @"C:\T", _ => false));
        Assert.Contains("not empty", Problem(@"D:\Games\Coop Server", nonEmpty: true)!);
    }

    [Fact]
    public void Adds_up_space_per_drive()
    {
        var one = CoopInstallPlanner.SpaceNeeded(@"C:\Users\p\AppData\Local\ModderLords\downloads", 100, @"C:\Users\p\Documents\Server", 160);
        Assert.Equal(260, one[@"C:\"]);
        var two = CoopInstallPlanner.SpaceNeeded(@"C:\Users\p\AppData\Local\ModderLords\downloads", 100, @"D:\Server", 160);
        Assert.Equal(100, two[@"C:\"]);
        Assert.Equal(160, two[@"D:\"]);
        Assert.True(CoopInstallPlanner.ServerExtractEstimate(2640033244) > 3932593537);
    }

    // ---- downloading --------------------------------------------------------------------------------------------

    private (CoopPackage Package, byte[] Bytes) Source(int length = 3 << 20)
    {
        var bytes = new byte[length];
        new Random(7).NextBytes(bytes);
        var path = Path.Combine(_root, "source.bin");
        File.WriteAllBytes(path, bytes);
        return (new CoopPackage("package.bin", bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), new Uri(path).AbsoluteUri), bytes);
    }

    private string Downloads => Path.Combine(_root, "downloads");

    [Fact]
    public async Task Downloads_and_verifies()
    {
        var (package, bytes) = Source();
        using var http = new HttpClient();
        var file = await CoopPackageDownloader.DownloadAsync(package, Downloads, http);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
        Assert.False(File.Exists(file + CoopPackageDownloader.PartSuffix));
    }

    [Fact]
    public async Task A_file_with_another_hash_is_deleted_and_refused()
    {
        var (package, _) = Source();
        var wrong = package with { Sha256 = new string('0', 64) };
        using var http = new HttpClient();
        await Assert.ThrowsAsync<InvalidDataException>(() => CoopPackageDownloader.DownloadAsync(wrong, Downloads, http));
        Assert.Empty(Directory.GetFiles(Downloads));
    }

    [Fact]
    public async Task Resumes_from_the_part_file()
    {
        var (package, bytes) = Source();
        Directory.CreateDirectory(Downloads);
        await File.WriteAllBytesAsync(Path.Combine(Downloads, package.Name + CoopPackageDownloader.PartSuffix), bytes[..(1 << 20)]);
        long first = -1;
        var progress = new SyncProgress(p => { if (first < 0) first = p; });
        using var http = new HttpClient();
        var file = await CoopPackageDownloader.DownloadAsync(package, Downloads, http, progress);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
        Assert.Equal(1 << 20, first);   // the first report is the part already on disk
    }

    [Fact]
    public async Task A_part_longer_than_the_package_starts_again()
    {
        var (package, bytes) = Source();
        Directory.CreateDirectory(Downloads);
        await File.WriteAllBytesAsync(Path.Combine(Downloads, package.Name + CoopPackageDownloader.PartSuffix), new byte[bytes.Length + 10]);
        using var http = new HttpClient();
        Assert.Equal(bytes, await File.ReadAllBytesAsync(await CoopPackageDownloader.DownloadAsync(package, Downloads, http)));
    }

    [Fact]
    public async Task A_verified_download_is_used_again_without_downloading()
    {
        var (package, bytes) = Source();
        using var http = new HttpClient();
        await CoopPackageDownloader.DownloadAsync(package, Downloads, http);
        File.Delete(new Uri(package.Url).LocalPath);   // the source is gone; the kept file must be enough
        Assert.Equal(bytes, await File.ReadAllBytesAsync(await CoopPackageDownloader.DownloadAsync(package, Downloads, http)));
    }

    [Fact]
    public async Task A_server_that_ignores_Range_restarts_the_download()
    {
        var (package, bytes) = Source();
        var http = new HttpClient(new WholeFileHandler(bytes));
        var web = package with { Url = "https://downloads.example/package.bin" };
        Directory.CreateDirectory(Downloads);
        await File.WriteAllBytesAsync(Path.Combine(Downloads, web.Name + CoopPackageDownloader.PartSuffix), bytes[..1000]);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(await CoopPackageDownloader.DownloadAsync(web, Downloads, http)));
    }

    [Fact]
    public async Task Resumes_over_http_with_a_range()
    {
        var (package, bytes) = Source();
        var handler = new RangeHandler(bytes);
        var http = new HttpClient(handler);
        var web = package with { Url = "https://downloads.example/package.bin" };
        Directory.CreateDirectory(Downloads);
        await File.WriteAllBytesAsync(Path.Combine(Downloads, web.Name + CoopPackageDownloader.PartSuffix), bytes[..1000]);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(await CoopPackageDownloader.DownloadAsync(web, Downloads, http)));
        Assert.Equal(1000, handler.AskedFrom);
    }

    [Theory]
    [InlineData("ServerTUI.exe")]            // Coop 0.1.9 and later
    [InlineData("BannerlordCoopServer.exe")] // Coop 0.1.8 and earlier
    public void A_server_folder_is_known_by_either_program_name(string exe)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ml-srvroot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Assert.False(CoopInstallPlanner.IsServerRoot(folder));
            File.WriteAllText(Path.Combine(folder, exe), "MZ");
            Assert.True(CoopInstallPlanner.IsServerRoot(folder));
            Assert.True(CoopInstallPlanner.IsServerExeName(exe.ToUpperInvariant()));
        }
        finally { Directory.Delete(folder, true); }
    }

    private sealed class SyncProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    private sealed class WholeFileHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }

    private sealed class RangeHandler(byte[] bytes) : HttpMessageHandler
    {
        public long? AskedFrom { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var from = request.Headers.Range?.Ranges.First().From ?? 0;
            AskedFrom = from;
            var response = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes[(int)from..]),
            };
            if (from > 0) response.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from, bytes.Length - 1, bytes.Length);
            return Task.FromResult(response);
        }
    }

    // ---- installing the client ----------------------------------------------------------------------------------

    private string Game()
    {
        var game = Path.Combine(_root, "game");
        Directory.CreateDirectory(Path.Combine(game, "Modules"));
        return game;
    }

    private static string SubModule(string id, string version, string builtFor) =>
        $"<Module><Id value='{id}'/><Name value='{id}'/><Version value='{version}'/>" +
        $"<DependedModules><DependedModule Id='Native' DependentVersion='{builtFor}'/></DependedModules><SubModules/></Module>";

    private string ClientZip(string version = "v0.1.8", string builtFor = "v1.5.7")
    {
        var zip = Path.Combine(_root, $"client-{Guid.NewGuid():N}.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        using (var w = new StreamWriter(archive.CreateEntry("Coop/SubModule.xml").Open())) w.Write(SubModule("Coop", version, builtFor));
        using (var w = new StreamWriter(archive.CreateEntry("Coop/bin/Win64_Shipping_Client/Coop.dll").Open())) w.Write("new");
        return zip;
    }

    private static void WriteModule(string folder, string id, string version)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SubModule.xml"), SubModule(id, version, "v1.4.8"));
        File.WriteAllText(Path.Combine(folder, "old.txt"), "old");
    }

    [Fact]
    public void Installs_the_client_into_Modules_Coop_replacing_an_older_release()
    {
        var game = Game();
        WriteModule(Path.Combine(game, "Modules", "Coop"), "Coop", "v0.1.7");
        var staged = CoopInstaller.StageClient(ClientZip(), Latest, game);
        Assert.Null(CoopInstaller.FitProblem(staged, "v1.5.7.0", Latest.Tag));
        CoopInstaller.CommitClient(staged, game);

        var coop = Path.Combine(game, "Modules", "Coop");
        Assert.Contains("v0.1.8", File.ReadAllText(Path.Combine(coop, "SubModule.xml")));
        Assert.False(File.Exists(Path.Combine(coop, "old.txt")));   // replaced as a whole, never merged
        Assert.Equal(["Coop"], Directory.GetDirectories(Path.Combine(game, "Modules")).Select(Path.GetFileName));
        var found = CoopInstaller.FindClients(game, []);
        Assert.Equal("v0.1.8", Assert.Single(found).Version);
    }

    [Fact]
    public void A_client_for_another_game_version_does_not_fit()
    {
        var game = Game();
        var staged = CoopInstaller.StageClient(ClientZip(builtFor: "v1.5.7"), Latest, game);
        Assert.Contains("v1.4.8", CoopInstaller.FitProblem(staged, "v1.4.8", Latest.Tag));
        CoopInstaller.Discard(staged);
        Assert.Empty(Directory.GetDirectories(Path.Combine(game, "Modules")));
    }

    [Fact]
    public void A_zip_with_another_version_is_refused()
    {
        var game = Game();
        Assert.Throws<InvalidDataException>(() => CoopInstaller.StageClient(ClientZip(version: "v0.1.7"), Latest, game));
        Assert.Empty(Directory.GetDirectories(Path.Combine(game, "Modules")));
    }

    [Fact]
    public void A_nightly_in_Modules_Coop_is_never_replaced()
    {
        var game = Game();
        var coop = Path.Combine(game, "Modules", "Coop");
        WriteModule(coop, "CoopNightly", "v0.1.8");
        Assert.Contains("nightly", CoopInstaller.ClientFolderProblem(game), StringComparison.OrdinalIgnoreCase);
        var staged = CoopInstaller.StageClient(ClientZip(), Latest, game);
        Assert.Throws<InvalidOperationException>(() => CoopInstaller.CommitClient(staged, game));
        CoopInstaller.Discard(staged);
        Assert.Contains("CoopNightly", File.ReadAllText(Path.Combine(coop, "SubModule.xml")));
    }

    [Fact]
    public void Finds_nightly_and_workshop_clients()
    {
        var game = Game();
        WriteModule(Path.Combine(game, "Modules", "Coop"), "CoopNightly", "v0.1.8");
        WriteModule(Path.Combine(game, "Modules", "Native"), "Native", "v1.5.7");
        var workshop = Path.Combine(_root, "workshop", "3770450698");
        WriteModule(workshop, "Coop", "v0.1.7");
        var found = CoopInstaller.FindClients(game, [workshop]);
        Assert.Equal(2, found.Count);
        Assert.Contains(found, c => c.Id == "CoopNightly" && !c.IsWorkshop);
        Assert.Contains(found, c => c.Id == "Coop" && c.IsWorkshop && c.Version == "v0.1.7");
    }

    // ---- installing the server ----------------------------------------------------------------------------------

    private static string ServerFixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "coop-server-v0.1.8.7z");

    [Fact]
    public async Task Unpacks_the_server_into_a_new_folder_and_remembers_it()
    {
        CoopInstaller.InstallsFileOverride = Path.Combine(_root, "coop-installs.json");
        var folder = Path.Combine(_root, "servers", "BannerlordCoop Dedicated Server v0.1.8");
        Assert.True(CoopInstaller.UnpackedSize(ServerFixture) > 0);
        await CoopInstaller.InstallServerAsync(ServerFixture, Latest, folder);
        Assert.True(File.Exists(Path.Combine(folder, CoopInstallPlanner.ServerExeNames[1])));
        Assert.Equal("v0.1.8", CoopInstaller.ServerCoopVersion(folder));
        Assert.False(Directory.Exists(folder + ".modderlords-partial"));
        Assert.Equal([folder], CoopInstaller.KnownServerRoots());
    }

    [Fact]
    public async Task Refuses_an_archive_carrying_another_version_and_leaves_nothing()
    {
        CoopInstaller.InstallsFileOverride = Path.Combine(_root, "coop-installs.json");
        var folder = Path.Combine(_root, "servers", "next");
        var newer = Latest with { Tag = "v0.1.9", Version = new Version(0, 1, 9) };
        await Assert.ThrowsAsync<InvalidDataException>(() => CoopInstaller.InstallServerAsync(ServerFixture, newer, folder));
        Assert.False(Directory.Exists(folder));
        Assert.False(Directory.Exists(folder + ".modderlords-partial"));
        Assert.Empty(CoopInstaller.KnownServerRoots());
    }

    [Fact]
    public async Task Never_unpacks_over_a_folder_with_files()
    {
        var folder = Path.Combine(_root, "servers", "used");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "mine.txt"), "keep");
        await Assert.ThrowsAsync<IOException>(() => CoopInstaller.InstallServerAsync(ServerFixture, Latest, folder));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(folder, "mine.txt")));
    }

    [Fact]
    public async Task A_cancelled_unpack_leaves_no_half_server()
    {
        var folder = Path.Combine(_root, "servers", "cancelled");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CoopInstaller.InstallServerAsync(ServerFixture, Latest, folder, ct: cts.Token));
        Assert.False(Directory.Exists(folder));
        Assert.False(Directory.Exists(folder + ".modderlords-partial"));
    }
}
