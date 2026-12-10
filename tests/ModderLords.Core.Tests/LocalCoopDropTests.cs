using System.IO.Compression;
using ModderLords.Core.CoopDownload;
using ModderLords.Core.Drops;

namespace ModderLords.Core.Tests;

/// <summary>
/// Coop packages the user dropped on the window (2026-12-04): no GitHub manifest, so the version comes from the
/// package itself. A release goes to Modules\Coop as a download does; a nightly goes to Modules\CoopNightly with the
/// one it replaces kept aside; a server package goes to a new folder.
/// </summary>
[Collection("DownloadedMods root")]
public sealed class LocalCoopDropTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ModderLords-local-coop-" + Guid.NewGuid().ToString("N"));

    public LocalCoopDropTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "game", "Modules"));
        ModPackageInstaller.ReplacedModulesDirOverride = Path.Combine(_root, "replaced");
        CoopInstaller.InstallsFileOverride = Path.Combine(_root, "coop-installs.json");
    }

    public void Dispose()
    {
        ModPackageInstaller.ReplacedModulesDirOverride = null;
        CoopInstaller.InstallsFileOverride = null;
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string Game => Path.Combine(_root, "game");
    private string Modules => Path.Combine(Game, "Modules");

    private static string SubModule(string id, string version, string builtFor = "v1.5.7") =>
        $"<Module><Id value='{id}'/><Name value='{id}'/><Version value='{version}'/>" +
        $"<DependedModules><DependedModule Id='Native' DependentVersion='{builtFor}'/></DependedModules><SubModules/></Module>";

    /// <summary>A client package with the module under <paramref name="prefix"/> (a nightly zip has an extra folder).</summary>
    private string ClientZip(string id, string version, string prefix = "")
    {
        var zip = Path.Combine(_root, $"{id}-{Guid.NewGuid():N}.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        using (var w = new StreamWriter(archive.CreateEntry($"{prefix}{id}/SubModule.xml").Open())) w.Write(SubModule(id, version));
        using (var w = new StreamWriter(archive.CreateEntry($"{prefix}{id}/bin/Win64_Shipping_Client/Coop.dll").Open())) w.Write("new");
        return zip;
    }

    private void WriteModule(string folder, string id, string version)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SubModule.xml"), SubModule(id, version, "v1.5.7"));
        File.WriteAllText(Path.Combine(folder, "old.txt"), "old");
    }

    [Fact]
    public void A_dropped_release_replaces_Modules_Coop_with_its_own_version()
    {
        WriteModule(Path.Combine(Modules, "Coop"), "Coop", "v0.1.7");
        var staged = CoopInstaller.StageLocalClient(ClientZip("Coop", "v0.1.9"), Game);
        Assert.False(staged.IsNightly);
        Assert.Equal("v0.1.9", staged.Version);
        Assert.Null(CoopInstaller.FitProblem(staged, "v1.5.7.0", "v0.1.9"));
        CoopInstaller.CommitClient(staged, Game);

        Assert.Contains("v0.1.9", File.ReadAllText(Path.Combine(Modules, "Coop", "SubModule.xml")));
        Assert.False(File.Exists(Path.Combine(Modules, "Coop", "old.txt")));
        Assert.Equal(["Coop"], Directory.GetDirectories(Modules).Select(Path.GetFileName));
    }

    [Fact]
    public void A_dropped_nightly_goes_to_Modules_CoopNightly_and_keeps_the_old_one_aside()
    {
        WriteModule(Path.Combine(Modules, "Coop"), "Coop", "v0.1.8");
        WriteModule(Path.Combine(Modules, "CoopNightly"), "CoopNightly", "v0.1.8.100");
        var staged = CoopInstaller.StageLocalClient(ClientZip("CoopNightly", "v0.1.8.200", "BannerlordCoop-nightly/Modules/"), Game);
        Assert.True(staged.IsNightly);
        CoopInstaller.CommitClient(staged, Game);

        Assert.Contains("v0.1.8.200", File.ReadAllText(Path.Combine(Modules, "CoopNightly", "SubModule.xml")));
        Assert.Contains("v0.1.8", File.ReadAllText(Path.Combine(Modules, "Coop", "SubModule.xml")));   // the release is untouched
        var aside = Assert.Single(Directory.GetDirectories(Path.Combine(_root, "replaced")));
        Assert.StartsWith("CoopNightly-", Path.GetFileName(aside));
        Assert.Equal("old", File.ReadAllText(Path.Combine(aside, "old.txt")));
        Assert.Equal(["Coop", "CoopNightly"], Directory.GetDirectories(Modules).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void A_nightly_never_replaces_another_module_in_Modules_CoopNightly()
    {
        WriteModule(Path.Combine(Modules, "CoopNightly"), "SomethingElse", "v1.0.0");
        Assert.NotNull(CoopInstaller.NightlyFolderProblem(Game));
        var staged = CoopInstaller.StageLocalClient(ClientZip("CoopNightly", "v0.1.8.200"), Game);
        Assert.Throws<InvalidOperationException>(() => CoopInstaller.CommitClient(staged, Game));
        CoopInstaller.Discard(staged);
        Assert.Contains("SomethingElse", File.ReadAllText(Path.Combine(Modules, "CoopNightly", "SubModule.xml")));
        Assert.Equal(["CoopNightly"], Directory.GetDirectories(Modules).Select(Path.GetFileName));
    }

    [Fact]
    public void A_package_without_a_Coop_module_is_refused_and_leaves_nothing()
    {
        Assert.Throws<InvalidDataException>(() => CoopInstaller.StageLocalClient(ClientZip("SomeMod", "v1.0.0"), Game));
        Assert.Empty(Directory.GetDirectories(Modules));
    }

    private static string ServerFixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "coop-server-v0.1.8.7z");

    [Fact]
    public async Task A_dropped_server_package_installs_with_its_own_version_and_is_remembered()
    {
        var folder = Path.Combine(_root, "servers", "dropped");
        var version = await CoopInstaller.InstallLocalServerAsync(ServerFixture, folder);
        Assert.Equal("v0.1.8", version);
        Assert.True(File.Exists(Path.Combine(folder, CoopInstallPlanner.ServerExeNames[1])));
        Assert.Equal([folder], CoopInstaller.KnownServerRoots());
    }

    [Fact]
    public void The_classifier_sees_the_server_fixture_as_a_server()
    {
        Assert.Equal(DropKind.CoopServer, DropClassifier.Classify(ServerFixture).Kind);
    }
}
