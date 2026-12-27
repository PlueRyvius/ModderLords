using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using ModderLords.Coop.Launch;
using ModderLords.Core.Profiles;
using ModderLords.Remote;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>
/// Remote Linux hosting, the parts that need no machine: the launch translated for Linux, ModderLords' SSH key line,
/// and the upload sync's diff and archive.
/// </summary>
public class RemoteHostingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-remote-" + Guid.NewGuid().ToString("N"));

    public RemoteHostingTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private LaunchPlan Plan(Dictionary<string, string>? extra = null, ServerVisibility? visibility = ServerVisibility.FriendsOnly) => new()
    {
        Paths = ServerPaths.Create(_root),
        ModuleIds = ["Bannerlord.Harmony", "Native", "SandBoxCore", "SandBox", "Coop", "Retinues", "DedicatedServer.Windows"],
        SaveName = "world one",
        Password = "secret",
        Visibility = visibility,
        ExtraEnvironment = extra ?? new Dictionary<string, string>(),
    };

    private static readonly RemoteLayout Layout = new("linux-test");

    [Fact]
    public void A_script_on_the_server_reads_nothing_from_the_connection()
    {
        // A command that reads its input would wait forever: the SSH channel never ends it.
        var command = RemoteShell.ScriptCommand("/tmp/x.sh", ["a b"]);

        Assert.Equal("bash /tmp/x.sh 'a b' < /dev/null; rc=$?; rm -f /tmp/x.sh; exit $rc", command);
    }

    [Fact]
    public void Provisioning_reads_the_stock_server_version_from_its_file()
    {
        // The pattern ran into the file name once, so grep read its input instead and setup never finished.
        var line = Scripts.Read("provision.sh").Split('\n').Single(l => l.Contains("<Version value"));

        Assert.Contains("' \"$ROOT/stock/Modules/Native/SubModule.xml\"", line);
    }

    [Fact]
    public void The_linux_starter_runs_with_the_same_modules_save_and_password()
    {
        var spec = RemoteLaunchSpec.From(Plan(), Layout, ["Bannerlord.Harmony", "Retinues"], acceptEula: false);

        Assert.Equal("TaleWorlds.Starter.DotNetCore.Linux.dll", spec.Arguments[0]);
        Assert.Equal("_MODULES_*Bannerlord.Harmony*Native*SandBoxCore*SandBox*Coop*Retinues*DedicatedServer.Windows*_MODULES_", spec.Arguments[1]);
        Assert.Contains("world one", spec.Arguments);
        Assert.Contains("secret", spec.Arguments);
    }

    [Fact]
    public void There_is_no_steam_visibility_on_linux()
    {
        var spec = RemoteLaunchSpec.From(Plan(), Layout, [], acceptEula: false);

        Assert.DoesNotContain("/coopvisibility", spec.Arguments);
        Assert.DoesNotContain("friends_only", spec.Arguments);
    }

    [Fact]
    public void Paths_point_at_the_profiles_folders_on_the_box()
    {
        var env = RemoteLaunchSpec.From(Plan(), Layout, [], acceptEula: false).Environment;

        Assert.Equal("/opt/modderlords/servers/linux-test/bin/Win64_Shipping_Server/dotnet", env["DOTNET_ROOT"]);
        Assert.Equal("/var/lib/modderlords/linux-test", env["BANNERLORD_USER_DIR"]);
        Assert.Equal("/var/lib/modderlords/linux-test/CoopData", env["COOP_DATA_DIR"]);
        Assert.DoesNotContain(env.Values, v => v.Contains(":\\", StringComparison.Ordinal));
    }

    [Fact]
    public void The_hook_searches_coops_bins_first_then_each_mods()
    {
        var plan = Plan(new Dictionary<string, string>
        {
            ["DOTNET_STARTUP_HOOKS"] = @"C:\ML\bin\ModderLords.Hook.dll",
            [HookSetup.SearchDirsVariable] = @"C:\a;C:\b",
            [HookSetup.DesktopDirVariable] = @"C:\Games\Bannerlord\bin\Win64_Shipping_Client\Microsoft.WindowsDesktop.App",
            [HookSetup.SidecarVariable] = @"C:\ML\logs\hook.log",
        });

        var spec = RemoteLaunchSpec.From(plan, Layout, ["Bannerlord.Harmony", "Retinues"], acceptEula: false);

        Assert.Equal("/opt/modderlords/servers/linux-test/bin/Win64_Shipping_Server/ModderLords.Hook.dll", spec.Environment["DOTNET_STARTUP_HOOKS"]);
        var dirs = spec.Environment[HookSetup.SearchDirsVariable].Split(';');
        Assert.Equal("/opt/modderlords/servers/linux-test/Modules/Coop/bin/Win64_Shipping_Server", dirs[0]);
        Assert.Equal("/opt/modderlords/servers/linux-test/Modules/Retinues/bin/Win64_Shipping_Server", dirs[^1]);
        Assert.Equal("/var/lib/modderlords/linux-test/logs/hook.log", spec.Environment[HookSetup.SidecarVariable]);
        Assert.False(spec.Environment.ContainsKey(HookSetup.DesktopDirVariable));
        Assert.Contains(HookSetup.DesktopDirVariable, spec.Dropped);
    }

    [Fact]
    public void A_mod_named_like_Coop_does_not_take_Coops_place_in_the_search()
    {
        var plan = new LaunchPlan
        {
            Paths = ServerPaths.Create(_root),
            ModuleIds = ["Bannerlord.Harmony", "Native", "CoopWarehouses", "Coop"],
            SaveName = "world one",
            ExtraEnvironment = new Dictionary<string, string> { ["DOTNET_STARTUP_HOOKS"] = @"C:\ML\bin\ModderLords.Hook.dll" },
        };
        var dirs = RemoteLaunchSpec.From(plan, Layout, ["Bannerlord.Harmony", "CoopWarehouses"], acceptEula: false).Environment[HookSetup.SearchDirsVariable].Split(';');
        // Coop's own Harmony has to win: the one in Bannerlord.Harmony is built for the game, not for the server.
        Assert.Equal("/opt/modderlords/servers/linux-test/Modules/Coop/bin/Win64_Shipping_Server", dirs[0]);
        Assert.Contains("/opt/modderlords/servers/linux-test/Modules/CoopWarehouses/bin/Win64_Shipping_Server", dirs);
    }

    [Fact]
    public void Live_settings_use_a_folder_on_the_machine()
    {
        var spec = RemoteLaunchSpec.From(Plan(new Dictionary<string, string>
        {
            [ModderLords.Coop.Live.LiveProtocol.EnvVar] = @"C:\Users\me\AppData\Local\ModderLords\live\Linux",
        }), Layout, [], acceptEula: false);

        Assert.Equal("/var/lib/modderlords/linux-test/live", spec.Environment[ModderLords.Coop.Live.LiveProtocol.EnvVar]);
        Assert.DoesNotContain(ModderLords.Coop.Live.LiveProtocol.EnvVar, spec.Dropped);
        Assert.Equal("/var/lib/modderlords/linux-test/ModderLords/bans.json", Layout.Bans);
    }

    [Fact]
    public void A_scheduled_restart_is_warned_ten_minutes_ahead_by_the_machine_itself()
    {
        Assert.Equal("[Timer]\nOnActiveSec=230min\n", LinuxServerSetup.RestartInterval(4));
        Assert.Equal("modderlords-restart@linux-test.timer", Layout.RestartTimer);

        var unit = Scripts.Read("modderlords-coop@.service");
        Assert.Contains("ExecStartPost=-+/usr/bin/systemctl restart modderlords-restart@%i.timer", unit);
        Assert.Contains("ExecStopPost=-+/usr/bin/systemctl stop modderlords-restart@%i.timer", unit);
        Assert.Contains("ExecStart=/opt/modderlords/restart.sh %i", Scripts.Read("modderlords-restart@.service"));
        Assert.Contains("[Timer]", Scripts.Read("modderlords-restart@.timer"));
        var script = Scripts.Read("restart.sh");
        Assert.Contains("modderlords.announce", script);
        Assert.Contains("The server restarts in 10 minutes. The campaign is saved first; rejoin once it is back.", script);
        Assert.DoesNotContain("\r", script);
    }

    [Fact]
    public void A_variable_naming_a_folder_on_this_pc_is_left_out_and_said()
    {
        var spec = RemoteLaunchSpec.From(Plan(new Dictionary<string, string>
        {
            ["MODDERLORDS_SOME_MAP"] = @"D:\overlay\map.xml",
            ["MODDERLORDS_CLIENT_OPTIONAL"] = "ModA;ModB",
        }), Layout, [], acceptEula: false);

        Assert.Contains("MODDERLORDS_SOME_MAP", spec.Dropped);
        Assert.Equal("ModA;ModB", spec.Environment["MODDERLORDS_CLIENT_OPTIONAL"]);
    }

    [Fact]
    public void Coops_terms_are_accepted_only_when_asked()
    {
        Assert.False(RemoteLaunchSpec.From(Plan(), Layout, [], acceptEula: false).Environment.ContainsKey("DS_ACCEPT_EULA"));
        Assert.Equal("true", RemoteLaunchSpec.From(Plan(), Layout, [], acceptEula: true).Environment["DS_ACCEPT_EULA"]);
    }

    [Fact]
    public void The_environment_file_escapes_quotes_and_backslashes()
    {
        var spec = new RemoteLaunchSpec([], new Dictionary<string, string> { ["A"] = "say \"hi\" \\ bye" }, []);

        Assert.Equal("A=\"say \\\"hi\\\" \\\\ bye\"\n", spec.EnvironmentFile());
    }

    [Fact]
    public void A_password_with_a_line_break_is_refused() =>
        Assert.Throws<ArgumentException>(() => RemoteLaunchSpec.From(Plan() is var p ? new LaunchPlan
        {
            Paths = p.Paths, ModuleIds = p.ModuleIds, Password = "two\nlines",
        } : null!, Layout, [], acceptEula: false));

    [Fact]
    public void The_public_key_line_is_what_dotnet_reads_back()
    {
        using var rsa = RSA.Create(2048);
        var line = RemoteKeys.OpenSshPublicLine(rsa.ExportParameters(false));

        Assert.StartsWith("ssh-rsa ", line);
        Assert.EndsWith(" " + RemoteKeys.Comment, line);
        // The blob is: string "ssh-rsa", mpint e, mpint n. Read it back and compare.
        var blob = Convert.FromBase64String(line.Split(' ')[1]);
        var (type, rest) = ReadString(blob);
        var (e, rest2) = ReadString(rest);
        var (n, _) = ReadString(rest2);
        Assert.Equal("ssh-rsa", System.Text.Encoding.ASCII.GetString(type));
        var expected = rsa.ExportParameters(false);
        Assert.Equal(expected.Exponent, e.SkipWhile(b => b == 0).ToArray());
        Assert.Equal(expected.Modulus, n.SkipWhile(b => b == 0).ToArray());
        Assert.Equal(0, n[0]); // the modulus' top bit is set, so an mpint leads with a zero byte
    }

    private static (byte[] Value, byte[] Remaining) ReadString(byte[] data)
    {
        var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data);
        return (data[4..(4 + length)], data[(4 + length)..]);
    }

    [Fact]
    public void Only_new_and_changed_files_are_sent_and_gone_ones_removed()
    {
        var local = new Dictionary<string, string> { ["a.dll"] = "1:10", ["b.dll"] = "2:20", ["c.dll"] = "3:30" };
        var remote = new Dictionary<string, string> { ["a.dll"] = "1:10", ["b.dll"] = "old:20", ["gone.dll"] = "9:9" };

        var (changed, removed) = RemoteFileSync.Diff(local, remote);

        Assert.Equal(["b.dll", "c.dll"], changed);
        Assert.Equal(["gone.dll"], removed);
    }

    [Theory]
    [InlineData("../etc/passwd")]
    [InlineData("/etc/passwd")]
    [InlineData("bin\\x.dll")]
    [InlineData("a//b")]
    [InlineData("")]
    public void A_path_that_could_leave_the_folder_is_refused(string path) =>
        Assert.Throws<ArgumentException>(() => RemoteFileSync.CheckRelative(path));

    [Fact]
    public void A_broken_manifest_means_everything_is_sent_again() =>
        Assert.Empty(RemoteFileSync.ParseManifest("{ not json"));

    [Fact]
    public void The_archive_holds_each_file_at_its_relative_path()
    {
        var a = Path.Combine(_root, "a.txt");
        var b = Path.Combine(_root, "b.bin");
        File.WriteAllText(a, "alpha");
        File.WriteAllBytes(b, [1, 2, 3]);
        var archive = Path.Combine(_root, "x.tgz");

        RemoteFileSync.WriteArchive(archive, [new SyncFile("bin/Win64_Shipping_Server/a.txt", a), new SyncFile("Modules/X/b.bin", b)]);

        using var gzip = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        var entries = new List<(string Name, byte[] Data)>();
        while (reader.GetNextEntry() is { } entry)
        {
            using var ms = new MemoryStream();
            entry.DataStream?.CopyTo(ms);
            entries.Add((entry.Name, ms.ToArray()));
        }
        Assert.Equal(["bin/Win64_Shipping_Server/a.txt", "Modules/X/b.bin"], entries.Select(e => e.Name));
        Assert.Equal("alpha", System.Text.Encoding.UTF8.GetString(entries[0].Data));
        Assert.Equal([1, 2, 3], entries[1].Data);
    }

    [Theory]
    [InlineData("Linux-Test", "linux-test")]
    [InlineData("Nightly v1.5.7 (Retinues)", "nightly-v1-5-7-retinues")]
    [InlineData("!!!", "default")]
    public void Profile_names_become_safe_folder_and_unit_names(string name, string slug) =>
        Assert.Equal(slug, RemoteHosts.Slug(name));
}
