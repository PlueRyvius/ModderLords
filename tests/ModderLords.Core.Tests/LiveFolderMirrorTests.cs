using ModderLords.Coop.Live;
using ModderLords.Remote;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>The live settings folder kept in step with a Linux server's (<see cref="LiveFolderMirror"/>), against a folder standing in for the machine.</summary>
public class LiveFolderMirrorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-mirror-" + Guid.NewGuid().ToString("N"));
    private string Here => Path.Combine(_root, "here");
    private string There => Path.Combine(_root, "there");
    private readonly FolderFiles _machine;

    public LiveFolderMirrorTests()
    {
        Directory.CreateDirectory(Here);
        Directory.CreateDirectory(There);
        _machine = new FolderFiles(There);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    /// <summary>The machine's folder as a folder on this PC; remote paths are "/live/..." under it.</summary>
    private sealed class FolderFiles(string root) : IRemoteFiles
    {
        public List<string> Uploads { get; } = new();
        private string Local(string remote) => Path.Combine(root, remote.TrimStart('/').Replace("live/", ""));
        public IReadOnlyList<RemoteFileInfo> List(string remoteDir) =>
            Directory.EnumerateFiles(root).Select(p => new FileInfo(p)).Select(f => new RemoteFileInfo(f.Name, f.LastWriteTimeUtc, f.Length)).ToList();
        public void Download(string remotePath, string localPath) => File.Copy(Local(remotePath), localPath, overwrite: true);
        public void Upload(string localPath, string remotePath) { Uploads.Add(remotePath); File.Copy(localPath, Local(remotePath), overwrite: true); }
        public void Delete(string remotePath) => File.Delete(Local(remotePath));
    }

    private LiveFolderMirror Mirror(bool alreadySent = false, IReadOnlyList<(string, string)>? singles = null) =>
        new(_machine, Here, "/live", singles, alreadySent);

    [Fact]
    public void The_servers_settings_arrive_here_and_again_when_they_change()
    {
        var mirror = Mirror();
        File.WriteAllText(Path.Combine(There, LiveProtocol.SettingsFileName), "{\"SchemaVersion\":1}");

        mirror.SyncOnce();
        Assert.Equal("{\"SchemaVersion\":1}", File.ReadAllText(Path.Combine(Here, LiveProtocol.SettingsFileName)));
        Assert.Equal(0, mirror.SyncOnce());

        File.WriteAllText(Path.Combine(There, LiveProtocol.SettingsFileName), "{\"SchemaVersion\":1,\"Objects\":[]}");
        File.SetLastWriteTimeUtc(Path.Combine(There, LiveProtocol.SettingsFileName), DateTime.UtcNow.AddSeconds(5));
        mirror.SyncOnce();
        Assert.Contains("Objects", File.ReadAllText(Path.Combine(Here, LiveProtocol.SettingsFileName)));
    }

    [Fact]
    public void A_request_goes_to_the_server_and_its_answer_comes_back_through_the_client()
    {
        var mirror = Mirror();
        var token = LiveProtocol.WriteRequest(Here, new LiveApplyRequest { SettingsId = "Retinues", Values = { ["Cap"] = "5" } });

        mirror.SyncOnce();
        var request = Path.Combine(There, LiveProtocol.RequestFileName(token));
        Assert.True(File.Exists(request));

        // The server takes the request and answers it.
        File.Delete(request);
        File.WriteAllText(Path.Combine(There, LiveProtocol.AckFileName(token)), "{\"Ok\":true,\"Changed\":1,\"Report\":\"done\"}");
        mirror.SyncOnce();

        Assert.False(LiveProtocol.RequestPending(Here, token));
        Assert.False(File.Exists(Path.Combine(There, LiveProtocol.AckFileName(token))));
        var ack = LiveProtocol.TakeAck(Here, token);
        Assert.NotNull(ack);
        Assert.True(ack!.Ok);
        Assert.Equal(1, ack.Changed);
    }

    [Fact]
    public void A_file_the_server_is_still_writing_is_left_alone()
    {
        var mirror = Mirror();
        File.WriteAllText(Path.Combine(There, "ack-1.json.tmp"), "{");
        File.WriteAllText(Path.Combine(Here, "apply-2.json.tmp"), "{");

        Assert.Equal(0, mirror.SyncOnce());
        Assert.False(File.Exists(Path.Combine(Here, "ack-1.json.tmp")));
        Assert.False(File.Exists(Path.Combine(There, "apply-2.json.tmp")));
    }

    [Fact]
    public void Staged_overrides_are_sent_once_and_their_answer_stays_on_the_server()
    {
        var mirror = Mirror();
        File.WriteAllText(Path.Combine(Here, LiveProtocol.OverridesFileName), "{}");
        File.WriteAllText(Path.Combine(There, LiveProtocol.OverridesAckFileName), "{\"Applied\":[]}");

        mirror.SyncOnce();
        mirror.SyncOnce();

        Assert.Single(_machine.Uploads, u => u.EndsWith(LiveProtocol.OverridesFileName));
        Assert.True(File.Exists(Path.Combine(Here, LiveProtocol.OverridesAckFileName)));
        Assert.True(File.Exists(Path.Combine(There, LiveProtocol.OverridesAckFileName)));
    }

    [Fact]
    public void Reconnecting_to_a_running_server_sends_only_what_changes_afterwards()
    {
        File.WriteAllText(Path.Combine(Here, LiveProtocol.OverridesFileName), "{}");
        var mirror = Mirror(alreadySent: true);

        mirror.SyncOnce();
        Assert.Empty(_machine.Uploads);

        var token = LiveProtocol.WriteRequest(Here, new LiveApplyRequest { SettingsId = "X" });
        mirror.SyncOnce();
        Assert.Equal(["/live/" + LiveProtocol.RequestFileName(token)], _machine.Uploads);
    }

    [Fact]
    public void The_ban_list_goes_to_the_server_whenever_it_changes_here()
    {
        var bans = Path.Combine(_root, "bans.json");
        File.WriteAllText(bans, "[]");
        var mirror = Mirror(singles: [(bans, "/live/bans.json")]);

        mirror.SyncOnce();
        mirror.SyncOnce();
        Assert.Single(_machine.Uploads);

        File.WriteAllText(bans, "[{\"SteamId\":\"7656\"}]");
        File.SetLastWriteTimeUtc(bans, DateTime.UtcNow.AddSeconds(5));
        mirror.SyncOnce();
        Assert.Equal(2, _machine.Uploads.Count);
        Assert.Contains("7656", File.ReadAllText(Path.Combine(There, "bans.json")));
    }

    [Fact]
    public void With_settings_sync_off_only_the_ban_list_is_sent()
    {
        var bans = Path.Combine(_root, "bans.json");
        File.WriteAllText(bans, "[]");
        File.WriteAllText(Path.Combine(There, LiveProtocol.SettingsFileName), "{}");
        var mirror = new LiveFolderMirror(_machine, null, "/live", [(bans, "/live/bans.json")]);

        Assert.Equal(1, mirror.SyncOnce());
        Assert.False(File.Exists(Path.Combine(Here, LiveProtocol.SettingsFileName)));
    }
}
