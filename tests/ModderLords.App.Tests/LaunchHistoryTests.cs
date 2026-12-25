using System.IO;
using ModderLords.Core.Modules;
using ModderLords.Core.Support;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>Other tests launch into the same run's history, so each test reads only the entries it made.</summary>
[Collection("launch history")]
public sealed class LaunchHistoryTests
{
    internal static LaunchRecord New(string? save = null, string kind = LaunchRecord.Server) =>
        new() { Id = Guid.NewGuid().ToString("N"), Kind = kind, StartedUtc = DateTime.UtcNow, Profile = "p", Save = save };

    private static LaunchRecord Get(string id) => LaunchHistory.Load().Single(l => l.Id == id);

    [Fact]
    public void A_launch_is_there_from_its_start_and_says_later_how_it_went()
    {
        var id = LaunchHistory.Begin(New() with { Mods = [new("BellumCivile", "v1.0.0", "Run", "abcd1234")] });
        Assert.Null(Get(id).End);   // the PC could go down now
        for (var i = 0; i < 10; i++) LaunchHistory.Refused(id, "reason " + i % 7);
        LaunchHistory.Update(id, l => l with { Served = true, PlayerOnMap = true, End = LaunchEnd.Stopped, ExitCode = 0, Seconds = 60 });

        var saved = Get(id);
        Assert.Equal(10, saved.Refused);
        Assert.Equal(5, saved.RefusedOver.Count);
        Assert.Equal("Run", Assert.Single(saved.Mods).Role);
        Assert.True(saved.Worked);
        LaunchHistory.Update("gone", _ => throw new InvalidOperationException());
        LaunchHistory.Update(id, _ => throw new InvalidOperationException());   // never reaches the launch
        Assert.True(Get(id).Worked);
    }

    [Fact]
    public void What_counts_as_working()
    {
        Assert.False((New() with { Served = true, End = LaunchEnd.Stopped }).Worked);   // nobody got in
        Assert.True((New() with { PlayerOnMap = true }).Worked);                          // still running, or the PC went down
        Assert.False((New() with { PlayerOnMap = true, End = LaunchEnd.Crashed }).Worked);
        Assert.True((New(kind: LaunchRecord.Game) with { End = LaunchEnd.Closed, Seconds = 900 }).Worked);
        Assert.False((New(kind: LaunchRecord.Game) with { End = LaunchEnd.Closed, Seconds = 20 }).Worked);   // gave up at the menu
    }

    [Fact]
    public void The_last_working_launch_of_each_save_outlives_newer_ones()
    {
        var worked = New("a") with { PlayerOnMap = true };
        var older = New("a") with { PlayerOnMap = true };
        List<LaunchRecord> all = [older, worked, .. Enumerable.Range(0, 80).Select(_ => New("a")), .. Enumerable.Range(0, 5).Select(_ => New("b"))];
        var kept = LaunchHistory.Trim(all);
        Assert.Equal(LaunchHistory.Keep + 1, kept.Count);
        Assert.Same(worked, kept[0]);
        Assert.Same(all[^1], kept[^1]);
    }

    [Fact]
    public void Launches_noted_at_once_all_arrive()
    {
        var ids = Enumerable.Range(0, 12).Select(_ => New()).ToList();
        Parallel.ForEach(ids, l => LaunchHistory.Begin(l));
        Assert.Equal(12, LaunchHistory.Load().Count(l => ids.Any(i => i.Id == l.Id)));
    }

    /// <summary>A Workshop update that keeps the version number is exactly the change nobody can see.</summary>
    [Fact]
    public void Changed_files_show_even_when_the_version_does_not_and_times_do_not_count()
    {
        var folder = Directory.CreateTempSubdirectory("ml-fingerprint-").FullName;
        var module = new DiscoveredModule("CrashyMod", "v1.0.0", folder, default, new Bannerlord.ModuleManager.ModuleInfoExtended());
        Assert.Null(LaunchHistory.Fingerprint(module));   // no manifest to read
        File.WriteAllText(Path.Combine(folder, "SubModule.xml"), "<Module/>");
        var bin = Path.Combine(module.FolderPath, "bin", "Win64_Shipping_Client");
        Directory.CreateDirectory(bin);
        var dll = Path.Combine(bin, "Crashy.dll");
        File.WriteAllText(dll, "one");
        var first = LaunchHistory.Fingerprint(module);
        Assert.Matches("^[0-9a-f]{8}$", first);
        File.SetLastWriteTimeUtc(dll, DateTime.UtcNow.AddDays(-3));
        Assert.Equal(first, LaunchHistory.Fingerprint(module));
        File.WriteAllText(dll, "two");
        Assert.NotEqual(first, LaunchHistory.Fingerprint(module));
        Directory.Delete(folder, true);
    }
}
