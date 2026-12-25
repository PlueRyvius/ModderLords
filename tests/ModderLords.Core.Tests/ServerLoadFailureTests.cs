using System.IO.Compression;
using System.Text.Json;
using Bannerlord.ModuleManager;
using ModderLords.Coop.Launch;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Reports;
using ModderLords.Core.Support;

namespace ModderLords.Core.Tests;

/// <summary>The engine's "OnSubModuleLoad failed for" line: read, matched to its mod, told to the host, reported by type only.</summary>
public sealed class ServerLoadFailureTests : IDisposable
{
    private const string Line = @"[17:02:54.594] OnSubModuleLoad failed for Bannerlord Module Loader (Bannerlord.ModuleLoader.Example.Screens.dll): DirectoryNotFoundException: Could not find a part of the path 'C:\Users\someone\server\engine\Modules\SandBox\GUI\Prefabs\Inventory\Example.xml'.";

    private readonly string _dir = Directory.CreateTempSubdirectory("mlload").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ModSelection Mod(string id, string dll, ServerRole role = ServerRole.Run) => new(
        new DiscoveredModule(id, "v1.2.0", @"X\" + id, ModuleSourceKind.Workshop, new ModuleInfoExtended
        {
            Id = id, Name = id,
            SubModules = [new SubModuleInfoExtended { Name = "Bannerlord Module Loader", DLLName = dll }],
        }), role);

    private static readonly ModSelection[] Mods =
        [Mod("Other", "Bannerlord.ModuleLoader.Other.dll"), Mod("ExampleScreens", "Bannerlord.ModuleLoader.Example.Screens.dll")];

    [Fact]
    public void The_line_is_read_whole_and_other_lines_are_not()
    {
        var f = SubModuleLoadFailure.Parse(Line + " \r")!;
        Assert.Equal(("Bannerlord Module Loader", "Bannerlord.ModuleLoader.Example.Screens.dll", "DirectoryNotFoundException"), (f.SubModule, f.Dll, f.ExceptionType));
        Assert.StartsWith("Could not find a part of the path", f.Message);
        Assert.EndsWith("Example.xml'.", f.Message);

        var brackets = SubModuleLoadFailure.Parse("OnSubModuleLoad failed for My Mod (Beta) (My.Mod.dll): NullReferenceException")!;
        Assert.Equal(("My Mod (Beta)", "My.Mod.dll", "NullReferenceException", ""), (brackets.SubModule, brackets.Dll, brackets.ExceptionType, brackets.Message));

        Assert.Null(SubModuleLoadFailure.Parse("[17:02:54.594] Assembly load result: SUCCESS"));
        Assert.Null(SubModuleLoadFailure.Parse("a chat line about OnSubModuleLoad failed for reasons"));
    }

    [Theory]
    [InlineData("Loader.X.dll", "A", "Loader.X.dll", "B", "b.dll", "A")]                            // the manifest lists it
    [InlineData("Bannerlord.ModuleLoader.My.Mod.dll", "Mine", "My.Mod.dll", "B", "b.dll", "Mine")]  // the loader's name for a listed DLL
    [InlineData("Bannerlord.ModuleLoader.My.Mod.dll", "My.Mod", "", "B", "b.dll", "My.Mod")]        // nothing listed: the id
    [InlineData("Shared.dll", "Shared", "Shared.dll", "B", "Shared.dll", "Shared")]                 // two ship it: the one named like it
    [InlineData("Shared.dll", "A", "Shared.dll", "B", "Shared.dll", null)]                          // two ship it: no guess
    [InlineData("Bannerlord.New.dll", "Bannerlord.Old", "Bannerlord.Old.dll", "B", "b.dll", null)]  // a shared first word is no match
    public void The_dll_names_its_module(string dll, string id1, string dll1, string id2, string dll2, string? owner) =>
        Assert.Equal(owner, new SubModuleLoadFailure("x", dll, "Exception", "").Owner([(id1, [dll1]), (id2, [dll2])]));

    [Fact]
    public void Only_the_log_of_that_process_and_that_run_counts()
    {
        var started = DateTimeOffset.Now;
        var log = Path.Combine(_dir, "rgl_log_4242.txt");
        File.WriteAllLines(log, ["[17:02:50.000] Loading assembly", Line]);

        Assert.Equal("ExampleScreens", ServerLoadFailure.Read(4242, started, Mods, _dir)!.ModuleId);
        Assert.Null(ServerLoadFailure.Read(4243, started, Mods, _dir));
        Assert.Null(ServerLoadFailure.Read(null, started, Mods, _dir));
        // An older process had the same id.
        File.SetLastWriteTimeUtc(log, started.UtcDateTime.AddHours(-1));
        Assert.Null(ServerLoadFailure.Read(4242, started, Mods, _dir));

        File.WriteAllText(Path.Combine(_dir, "rgl_log_7.txt"), "[17:02:50.000] all fine\n");
        Assert.Null(ServerLoadFailure.Read(7, started, Mods, _dir));
    }

    [Fact]
    public void The_host_is_told_which_mod_why_and_what_to_do()
    {
        var text = WorldCreationRun.FailureMessage(-532462766, ServerLoadFailure.For(SubModuleLoadFailure.Parse(Line)!, Mods));
        Assert.StartsWith("World creation stopped with exit code -532462766; no usable save was written. ExampleScreens v1.2.0 failed", text);
        Assert.Contains("DirectoryNotFoundException: Could not find a part of the path", text);
        Assert.Contains("Client only on the Mods tab", text);
        Assert.EndsWith("no usable save was written.", WorldCreationRun.FailureMessage(12, null));
    }

    [Theory]
    [InlineData("SomeMod", ServerRole.Run, true)]
    [InlineData("SomeMod", ServerRole.AsShipped, true)]
    [InlineData("SomeMod", ServerRole.DependencyOnly, false)]   // already is
    [InlineData("TAOM", ServerRole.Run, false)]                 // the world needs it
    [InlineData("Coop", ServerRole.AsShipped, false)]
    [InlineData("ModderLords.Compat", ServerRole.AsShipped, false)]
    public void Client_only_is_suggested_only_where_it_can_help(string id, ServerRole role, bool suggested)
    {
        var f = ServerLoadFailure.For(new SubModuleLoadFailure("x", "Y.dll", "TypeLoadException", "z"), [Mod(id, "Y.dll", role)]);
        Assert.Equal(id, f.ModuleId);
        Assert.Equal(suggested, f.SuggestClientOnly);
        Assert.Equal(suggested, f.Describe().Contains("Client only"));
    }

    [Fact]
    public void An_unknown_dll_is_named_as_the_engine_names_it()
    {
        var f = ServerLoadFailure.For(SubModuleLoadFailure.Parse(Line)!, []);
        Assert.Null(f.ModuleId);
        Assert.Contains("'Bannerlord Module Loader' (Bannerlord.ModuleLoader.Example.Screens.dll) failed", f.Describe());
    }

    private static ServerReport Report(ServerSessionWatch watch, string? type) =>
        watch.Finish(unchecked((int)0xE0434352), false, TimeSpan.FromSeconds(6), new("1.0.0", null, null), [new("ExampleScreens", "v1.2.0")], type)!;

    [Fact]
    public void A_failed_start_reports_the_type_and_nothing_else_of_the_line()
    {
        var report = Report(new ServerSessionWatch(), SubModuleLoadFailure.Parse(Line)!.ExceptionType);
        Assert.Equal(ServerReport.FailedStart, report.Kind);
        Assert.Equal("DirectoryNotFoundException", report.Signature!.Type);
        Assert.Empty(report.Signature.Frames);
        var json = JsonSerializer.Serialize(report);
        foreach (var kept in new[] { "someone", "Users", "Could not", "Example.xml", ".dll", "17:02" }) Assert.DoesNotContain(kept, json);

        Assert.Null(Report(new ServerSessionWatch(), @"C:\Users\someone").Signature);   // not a type
    }

    [Fact]
    public void The_consoles_own_trace_of_the_same_error_is_kept_and_a_crash_while_serving_is_not_a_load_failure()
    {
        ServerSessionWatch Traced(params string[] before)
        {
            var w = new ServerSessionWatch();
            foreach (var l in before) w.Observe(l);
            w.Observe("System.IO.DirectoryNotFoundException: x");
            w.Observe("   at Some.Mod.OnSubModuleLoad()");
            return w;
        }
        Assert.Single(Report(Traced(), "DirectoryNotFoundException").Signature!.Frames);
        Assert.Equal("TypeLoadException", Report(Traced(), "TypeLoadException").Signature!.Type);
        Assert.Equal("System.IO.DirectoryNotFoundException", Report(Traced("SERVING"), "TypeLoadException").Signature!.Type);
    }

    [Fact]
    public void Triage_of_a_bundle_names_the_mod_that_failed_to_load()
    {
        var zipPath = Path.Combine(_dir, "bundle.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            void Add(string name, string text) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(text); }
            Add("manifests/a.xml", """<Module><Id value="Bannerlord.Other"/><DLLName value="Bannerlord.ModuleLoader.Other.dll"/></Module>""");
            Add("manifests/b.xml", """<Module><Id value="ExampleScreens"/><DLLName value="Bannerlord.ModuleLoader.Example.Screens.dll"/></Module>""");
            Add("logs/game logs/rgl_log_1.txt", "[17:02:50.000] Loading assembly\r\n" + Line + " \r\n");
        }
        var report = CrashTriage.AnalyzeBundle(zipPath);
        var cause = report.LikelyCause!;
        Assert.Equal(("ExampleScreens", "DirectoryNotFoundException", 2), (cause.ModuleId, cause.Type, cause.Line));
        var text = CrashTriage.Format(report);
        Assert.Contains("Likely cause: ExampleScreens", text);
        Assert.Contains("OnSubModuleLoad (Bannerlord.ModuleLoader.Example.Screens.dll)", text);
        Assert.NotEqual("", CrashTriage.Hint(cause.Type));
    }
}
