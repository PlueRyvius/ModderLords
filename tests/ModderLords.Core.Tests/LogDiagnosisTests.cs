using System.IO.Compression;
using ModderLords.Core.Drops;

namespace ModderLords.Core.Tests;

/// <summary>Reading logs dropped on the window (2026-12-04): the game's, the watchdog's and Coop's, on this PC only.</summary>
public sealed class LogDiagnosisTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ModderLords-logs-" + Guid.NewGuid().ToString("N"));

    public LogDiagnosisTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    /// <summary>The lines the game's crash dumper writes, as in a v1.5.7 watchdog log, with a managed crash.</summary>
    private const string Watchdog = """
        CrashDumper Configuration
        	PID: 			37896
        Waiting for an exception event...
        Debuggee message: #TW#crash_tags.txt#TW#Runtime#TW#Arguments#TW#_MODULES_*Bannerlord.Harmony*Bannerlord.ButterLib*Native*SandBoxCore*Sandbox*CoopNightly*DualWield*_MODULES_
        Debuggee message: #TW#crash_tags.txt#TW#Runtime#TW#Build Version#TW#v1.5.7.125802.125802
        Debuggee message: #TW#crash_tags.txt#TW#Used Modules#TW#Bannerlord.Harmony#TW#Exists and Active (Version: v2.4.2.248)
        Debuggee message: #TW#crash_tags.txt#TW#Used Modules#TW#Bannerlord.ButterLib#TW#Exists and Active (Version: v2.12.0.0)
        Debuggee message: #TW#crash_tags.txt#TW#Used Modules#TW#DualWield#TW#Exists and Active (Version: v1.3.0)
        Debuggee message: #TW#crash_tags.txt#TW#Used Modules#TW#Native#TW#Exists and Active (Version: v1.5.7)
        ExceptionCode: 0xE0434352
        Parameter-0: 0x0000000080004003
        """;

    private const string GameLog = """
        [19:06:05.628] Loading xml file: $BASE/Modules/Native/SubModule.xml.
        [19:07:12.001] System.NullReferenceException: Object reference not set to an instance of an object.
        [19:07:12.001]    at DualWield.Behaviors.OffHandBehavior.OnTick(Single dt) in C:\Users\someone\src\OffHand.cs:line 42
        [19:07:12.001]    at TaleWorlds.MountAndBlade.Mission.Tick(Single dt)
        [19:07:12.002] Something else happened.
        [19:07:13.500] System.InvalidOperationException: Collection was modified.
        [19:07:13.500]    at TaleWorlds.CampaignSystem.Campaign.Tick()
        [19:07:13.600] Done.
        """;

    [Fact]
    public void Reads_the_crash_the_modules_and_every_exception()
    {
        var d = LogDiagnosis.From([("watchdog_log_37896.txt", Watchdog), ("rgl_log_37896.txt", GameLog)]);

        Assert.Equal("NullReferenceException", d.Crash);
        Assert.Equal("v1.5.7.125802.125802", d.GameVersion);
        Assert.Equal(["Bannerlord.Harmony", "Bannerlord.ButterLib", "Native", "SandBoxCore", "Sandbox", "CoopNightly", "DualWield"], d.Modules.Select(m => m.Id));
        Assert.Equal("v1.3.0", d.Modules.Single(m => m.Id == "DualWield").Version);
        Assert.Equal(2, d.Exceptions.Count);
        Assert.Equal("System.NullReferenceException", d.Exceptions[0].Signature.Type);
        Assert.StartsWith("DualWield.Behaviors.OffHandBehavior.OnTick", d.Exceptions[0].Signature.Frames[0]);
        Assert.DoesNotContain(d.Exceptions[0].Signature.Frames, f => f.Contains("someone"));   // no paths
        Assert.Equal(["DualWield"], d.ModsInStack);
        var text = d.ToText();
        Assert.Contains("The game crashed: NullReferenceException.", text);
        Assert.Contains("Mods whose code is in those errors: DualWield", text);
    }

    [Fact]
    public void Says_which_mods_a_refused_join_was_about()
    {
        const string coop = "[12:00:00] Join validation denied (ModuleValidation): Wrong version of module 'Better Time' (BetterTime) detected. Server uses 'v1.2.0', client uses 'v1.1.0'.";
        var d = LogDiagnosis.From([("Coop_client.log", coop)]);
        var r = Assert.Single(d.RefusedJoin);
        Assert.Equal(("BetterTime", "v1.2.0", "v1.1.0"), (r.Id, r.Server, r.Client));
        Assert.Contains("BetterTime: server v1.2.0, this PC v1.1.0", d.ToText());
    }

    [Fact]
    public void A_refused_join_over_ModderLords_own_module_says_update_ModderLords()
    {
        const string coop = "[12:00:00] Join validation denied (ModuleValidation): Wrong version of module 'ModderLords Compat' (ModderLords.Compat) detected. Server uses 'v0.1.67', client uses 'v0.1.66'.";
        var text = LogDiagnosis.From([("Coop_client.log", coop)]).ToText();
        Assert.Contains("Update ModderLords on this PC", text);
        Assert.Contains("installs ModderLords.Compat", text);
    }

    [Fact]
    public void A_refused_join_over_another_mod_does_not_blame_ModderLords()
    {
        const string coop = "[12:00:00] Join validation denied (ModuleValidation): Wrong version of module 'Better Time' (BetterTime) detected. Server uses 'v1.2.0', client uses 'v1.1.0'.";
        Assert.DoesNotContain("Update ModderLords", LogDiagnosis.From([("Coop_client.log", coop)]).ToText());
    }

    [Fact]
    public void The_games_own_modules_and_short_ids_are_never_blamed()
    {
        var mods = LogDiagnosis.ModsInFrames(["Native", "SandBox", "UI", "Bannerlord.ButterLib"],
            ["TaleWorlds.Native.Foo()", "Sandbox.View.Bar()", "UIExtenderEx.Baz()", "Bannerlord.ButterLib.Common.Qux()"]);
        Assert.Equal(["Bannerlord.ButterLib"], mods);
    }

    [Fact]
    public void Reads_a_zipped_crash_folder_and_skips_the_dump()
    {
        var zip = Path.Combine(_root, "crash.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            Write(archive, "2026-12-04_19.07.12/watchdog_log_37896.txt", Watchdog);
            Write(archive, "2026-12-04_19.07.12/rgl_log_37896.txt", GameLog);
            Write(archive, "2026-12-04_19.07.12/dump.dmp", "MDMP");
            Write(archive, "2026-12-04_19.07.12/readme.txt", "not a log");
        }
        Assert.Equal(DropKind.Logs, DropClassifier.Classify(zip).Kind);
        var d = LogDiagnosis.Analyze(zip);
        Assert.Equal(2, d.FilesRead.Count);
        Assert.DoesNotContain(d.FilesRead, f => f.EndsWith(".dmp") || f.EndsWith("readme.txt"));
        Assert.Equal("NullReferenceException", d.Crash);

        static void Write(ZipArchive a, string name, string text)
        {
            using var w = new StreamWriter(a.CreateEntry(name).Open());
            w.Write(text);
        }
    }

    [Fact]
    public void Reads_a_single_log_file()
    {
        var file = Path.Combine(_root, "rgl_log_1.txt");
        File.WriteAllText(file, GameLog);
        var d = LogDiagnosis.Analyze(file);
        Assert.Equal(["rgl_log_1.txt"], d.FilesRead);
        Assert.Equal(2, d.Exceptions.Count);
    }
}
