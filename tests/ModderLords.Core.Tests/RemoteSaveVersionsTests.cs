using ModderLords.Coop.Saves;
using ModderLords.Remote;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>A world's versions on a Linux machine (RemoteSaveVersions), against folders standing in for the machine.</summary>
public sealed class RemoteSaveVersionsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-remote-saves-" + Guid.NewGuid().ToString("N"));
    private static readonly RemoteLayout Layout = new("linux-test");

    public RemoteSaveVersionsTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    /// <summary>Paths on the machine map to the same paths under a temporary folder.</summary>
    private sealed class MachineFiles(string root) : IRemoteFiles
    {
        public string Local(string remote) => Path.Combine(root, remote.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
        public IReadOnlyList<RemoteFileInfo> List(string remoteDir) => Directory.Exists(Local(remoteDir))
            ? Directory.EnumerateFiles(Local(remoteDir)).Select(p => new FileInfo(p)).Select(f => new RemoteFileInfo(f.Name, f.LastWriteTimeUtc, f.Length)).ToList()
            : [];
        public void Download(string remotePath, string localPath) => File.Copy(Local(remotePath), localPath, overwrite: true);
        public void Upload(string localPath, string remotePath) => File.Copy(localPath, Local(remotePath), overwrite: true);
        public void Delete(string remotePath) => File.Delete(Local(remotePath));
    }

    private void Put(MachineFiles m, string remote, string text, DateTime? written = null)
    {
        var path = m.Local(remote);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        if (written is { } w) File.SetLastWriteTimeUtc(path, w);
    }

    [Fact]
    public void The_world_there_comes_first_then_older_copies_newest_first()
    {
        var m = new MachineFiles(Path.Combine(_root, "machine"));
        var saves = Layout.Saves;
        var backups = Layout.BackupsFor("world");
        Put(m, saves + "/world.sav", "now", new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc));
        Put(m, saves + "/world.json", "{}");
        Put(m, saves + "/world.backup1.sav", "coop1", new DateTime(2026, 12, 20, 11, 0, 0, DateTimeKind.Utc));
        Put(m, saves + "/other.sav", "x");
        Put(m, backups + "/20261220-103000-start.sav", "start");
        Put(m, backups + "/20261220-103000-start.json", "{}");
        Put(m, backups + "/20261220-113000-running.sav", "running");
        Put(m, backups + "/20261220-113000-running.sav.tmp", "half");
        Put(m, backups + "/notes.sav", "not a backup");

        var versions = RemoteSaveVersions.List(m, Layout, "world");

        Assert.Equal(4, versions.Count);
        Assert.All(versions, v => Assert.True(v.Version.OnMachine));
        Assert.True(versions[0].Version.IsCurrent);
        Assert.Equal("/var/lib/modderlords/linux-test/Game Saves/world.sav", versions[0].Version.SavePath);
        Assert.Equal("/var/lib/modderlords/linux-test/Game Saves/world.json", versions[0].Version.SessionPath);
        Assert.Equal(3, versions[0].Size);
        // backup.sh stamps in UTC; the list shows local time.
        var running = new DateTime(2026, 12, 20, 11, 30, 0, DateTimeKind.Utc).ToLocalTime();
        Assert.Equal(running, versions[1].Version.WrittenAt);
        Assert.Equal(SaveBackups.LabelFor(running, SaveBackups.Kind.Running), versions[1].Version.Label);
        Assert.Null(versions[1].Version.SessionPath);
        Assert.Equal(SaveBackups.VersionKind.CoopPrevious, versions[2].Version.Kind);
        Assert.EndsWith("/save-backups/world/20261220-103000-start.sav", versions[3].Version.SavePath);
        Assert.EndsWith("/save-backups/world/20261220-103000-start.json", versions[3].Version.SessionPath);
    }

    [Fact]
    public void A_world_the_machine_does_not_have_lists_nothing()
    {
        var m = new MachineFiles(Path.Combine(_root, "machine"));
        Assert.Empty(RemoteSaveVersions.List(m, Layout, "world"));
    }

    [Fact]
    public void A_version_copied_here_brings_its_player_file_or_removes_a_stale_one()
    {
        var m = new MachineFiles(Path.Combine(_root, "machine"));
        Put(m, Layout.Saves + "/world.sav", "there");
        Put(m, Layout.Saves + "/world.json", "{\"Players\":[]}");
        Put(m, Layout.BackupsFor("world") + "/20261220-103000-running.sav", "older");
        var versions = RemoteSaveVersions.List(m, Layout, "world");
        var here = Path.Combine(_root, "here", "world.sav");
        Directory.CreateDirectory(Path.GetDirectoryName(here)!);

        RemoteSaveVersions.Download(m, versions[0].Version, here);
        Assert.Equal("there", File.ReadAllText(here));
        Assert.Equal("{\"Players\":[]}", File.ReadAllText(Path.ChangeExtension(here, ".json")));

        RemoteSaveVersions.Download(m, versions[1].Version, here);
        Assert.Equal("older", File.ReadAllText(here));
        Assert.False(File.Exists(Path.ChangeExtension(here, ".json")));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(here)!, "*.modderlords-tmp"));
    }

    [Fact]
    public void Backups_are_taken_by_the_machine_around_each_run()
    {
        var unit = Scripts.Read("modderlords-coop@.service");
        Assert.Contains("ExecStartPre=-/opt/modderlords/backup.sh %i start", unit);
        Assert.Contains("ExecStartPost=-+/usr/bin/systemctl restart modderlords-backup@%i.timer", unit);
        Assert.Contains("ExecStopPost=-/opt/modderlords/backup.sh %i stopped", unit);
        Assert.Contains("ExecStart=/opt/modderlords/backup.sh %i running", Scripts.Read("modderlords-backup@.service"));
        Assert.Contains("OnUnitActiveSec=1h", Scripts.Read("modderlords-backup@.timer"));
        var script = Scripts.Read("backup.sh");
        Assert.DoesNotContain("\r", script);
        Assert.Contains("date -u +%Y%m%d-%H%M%S", script);   // the stamp ParseName reads, in UTC
        Assert.Equal("/var/lib/modderlords/linux-test/ModderLords/save-backups/world", Layout.BackupsFor("world"));
    }

    [Fact]
    public void Backup_names_are_read_the_same_here_and_there()
    {
        Assert.Equal((new DateTime(2026, 12, 20, 10, 30, 0), SaveBackups.Kind.Replaced), SaveBackups.ParseName("20261220-103000-replaced.sav"));
        Assert.Null(SaveBackups.ParseName("20261220-103000-running.sav.tmp"));
        Assert.Null(SaveBackups.ParseName("20261220-103000-other.sav"));
        Assert.Null(SaveBackups.ParseName("world.sav"));
    }
}
