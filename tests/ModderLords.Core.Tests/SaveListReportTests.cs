using ModderLords.Coop.Launch;
using ModderLords.Coop.Saves;
using ModderLords.Core.Saves;
using ModderLords.Core.Support;
using Xunit;

namespace ModderLords.Core.Tests;

public sealed class SaveListReportTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ml-savelist-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Every_save_is_listed_by_code_with_its_backups()
    {
        var paths = new ServerPaths(_root, Path.Combine(_root, "data"), Path.Combine(_root, "coop"));
        void Save(string name, int minutesAgo)
        {
            Directory.CreateDirectory(paths.SavesDir);
            var file = Path.Combine(paths.SavesDir, name + ".sav");
            File.WriteAllText(file, "not a real save");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-minutesAgo));
        }
        Save("Old world", 60);
        Save("New world", 10);
        Save("New world.backup1", 20);
        Save(SaveHeaderReader.TemplateSaveName, 1);
        Assert.NotNull(SaveBackups.Take(paths, "New world", SaveBackups.Kind.Start, DateTime.Now));
        Save("Gone world", 30);
        Assert.NotNull(SaveBackups.Take(paths, "Gone world", SaveBackups.Kind.Start, DateTime.Now));
        File.Delete(Path.Combine(paths.SavesDir, "Gone world.sav"));

        var list = SaveListReport.List(paths, "old WORLD ");
        Assert.Equal(new[] { "New world", "New world.backup1", "Old world", "Gone world" }.Select(LaunchHistory.Code), list.Select(e => e.Save));
        Assert.Equal([false, false, true, false], list.Select(e => e.Selected));
        Assert.Equal([true, true, true, false], list.Select(e => e.OnDisk));
        Assert.Equal([1, 0, 0, 1], list.Select(e => e.Backups));
        Assert.Equal(LaunchHistory.Code("New world"), list[1].CoopCopyOf);
        Assert.False(list[0].Readable);
        Assert.InRange(list[0].NewestBackupUtc!.Value, DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow.AddMinutes(1));

        var text = SaveListReport.Describe(paths, "Old world", remote: false);
        Assert.DoesNotContain("world", text.Replace("ServerIsOnAnotherMachine", ""), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void No_saves_folder_is_an_empty_list() =>
        Assert.Empty(SaveListReport.List(new ServerPaths(_root, Path.Combine(_root, "none"), Path.Combine(_root, "none")), null));
}
