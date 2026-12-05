using System.IO;
using System.Runtime.CompilerServices;
using ModderLords.Core.CoopDownload;
using ModderLords.Core.Drops;
using ModderLords.Core.Profiles;
using ModderLords.Core.Testing;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>
/// Points ModderLords' data folder at a temp folder for the whole test run, before any test starts. Dev builds and
/// these tests run on the maintainer's own PC, where <c>%LOCALAPPDATA%\ModderLords</c> holds real profiles: a run
/// once added every profile it created to the real Recent list. Set once for the process rather than per test,
/// because test classes run in parallel and a per-test swap would race.
/// </summary>
internal static class TestDataRoot
{
    public static readonly string Root = Path.Combine(Path.GetTempPath(), "ModderLords-ui-tests", "data-" + Guid.NewGuid().ToString("N"));

    /// <summary>The real data folder, as the app would find it without the override.</summary>
    public static readonly string RealRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModderLords");

    /// <summary>The real Recent list when the run started, to show that no test added to it.</summary>
    public static readonly IReadOnlyList<string> RealRecentAtStart = ReadRealRecent();

    [ModuleInitializer]
    internal static void Use()
    {
        Directory.CreateDirectory(Root);
        ProfileStore.RootDirOverride = Root;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(Root, true); } catch { /* A leftover temp folder is harmless. */ }
        };
    }

    public static IReadOnlyList<string> ReadRealRecent()
    {
        var path = Path.Combine(RealRoot, "profile-index.json");
        try
        {
            return File.Exists(path)
                ? System.Text.Json.JsonSerializer.Deserialize<ProfileIndex>(File.ReadAllText(path))?.Recent ?? []
                : [];
        }
        catch (IOException) { return []; }
        catch (System.Text.Json.JsonException) { return []; }
    }
}

public class TestDataRootTests
{
    [Fact]
    public void EveryDataPathIsInTheRunsOwnTempFolder()
    {
        Assert.NotEqual(TestDataRoot.RealRoot, TestDataRoot.Root, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(TestDataRoot.Root, ProfileStore.RootDir);
        string[] paths =
        [
            ProfileStore.ProfilesDir,
            ProfileStore.PathFor("x"),
            ProfileStore.OverlayDirFor("x"),
            ProfileStore.DeletedDir,
            ProfileIndexStore.Path,
            UiStateStore.Path,
            TestSuites.WorldsDir,
            ModPackageInstaller.ReplacedModulesDir,
            DownloadedMods.LegacyRoot,
            CoopInstaller.InstallsFile,
        ];
        foreach (var path in paths)
            Assert.StartsWith(TestDataRoot.Root + Path.DirectorySeparatorChar, path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoTestProfileReachesTheRealRecentList()
    {
        // Only names tests make, so the real app saving a profile meanwhile cannot fail this.
        var added = TestDataRoot.ReadRealRecent().Except(TestDataRoot.RealRecentAtStart)
            .Where(n => n.StartsWith("ui-", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(added);
    }
}
