using System.IO.Compression;
using ModderLords.Core.Support;

namespace ModderLords.Core.Tests;

public class CrashTriageTests
{
    private static readonly IReadOnlyList<TriageModule> Modules = CrashTriage.ReadManifests(
    [
        """<Module><Id value="FormationManager" /><SubModules><SubModule><DLLName value="FormationManager.dll" /></SubModule></SubModules></Module>""",
        """<Module><Id value = "Bannerlord.UIExtenderEx"/><DLLName value="Bannerlord.UIExtenderEx.dll" /></Module>""",
        """<Module><Id value="Coop"/><DLLName value="Coop.dll"/></Module>""",
        """<Module><Id value="EquipBestItemReloaded"/></Module>""",
    ]);

    // Shortened from a real bundle: a mod's UI mixin throws while the party screen is built, then the half-built
    // screen throws on every frame.
    private const string PartyScreenLog = """
        [(1) 23:14:37 INF GameInterface.Services.GameDebug.Patches.CharacterCreationIntroPatch] Game State is changing to MapState
        [(1) 23:14:44 INF GameInterface.Services.GameDebug.Patches.CharacterCreationIntroPatch] Game State is changing to PartyState
        [(1) 23:14:44 ERR GameInterface.Registry.Auto.LifetimePatches Client created managed Equipment; caller=   at System.Environment.GetStackTrace(Exception e, Boolean needFileInfo)
           at TaleWorlds.CampaignSystem.ViewModelCollection.Party.PartyVM..ctor_Patch1(PartyVM this, PartyScreenLogic partyScreenLogic)
        [(1) 23:14:44 ERR GameInterface.Services.UI.Patches.ScreenManagerRobustnessPatches] Failed to run TaleWorlds.ScreenSystem.ScreenManager.Tick
        System.Reflection.TargetInvocationException: Exception has been thrown by the target of an invocation. ---> System.ArgumentOutOfRangeException: Exception of type 'System.ArgumentOutOfRangeException' was thrown.
        Parameter name: role
        Actual value was MountedCrossbowman.
           at FormationManager.Data.TroopRoleCatalog.GetConfiguredFormation(TroopRole role, Settings settings)
           at FormationManager.UI.PartyCharacterVMMixin.Refresh()
           --- End of inner exception stack trace ---
           at System.RuntimeMethodHandle.InvokeMethod(Object target, Object[] arguments, Signature sig, Boolean constructor)
           at Bannerlord.UIExtenderEx.Components.ViewModelComponent.InitializeMixinsForVMInstance(ViewModel instance) in /_/src/ViewModelComponent.cs:line 362
           at SandBox.GauntletUI.GauntletPartyScreen.OnReady()
        [(1) 23:14:44 ERR GameInterface.Services.UI.Patches.ScreenManagerRobustnessPatches] Failed to run TaleWorlds.ScreenSystem.ScreenManager.Tick
        System.NullReferenceException: Object reference not set to an instance of an object.
           at SandBox.GauntletUI.GauntletPartyScreen.OnFrameTick_Patch1(GauntletPartyScreen this, Single dt)
        [(1) 23:14:44 ERR GameInterface.Services.UI.Patches.ScreenManagerRobustnessPatches] Failed to run TaleWorlds.ScreenSystem.ScreenManager.Tick
        System.NullReferenceException: Object reference not set to an instance of an object.
           at SandBox.GauntletUI.GauntletPartyScreen.OnFrameTick_Patch1(GauntletPartyScreen this, Single dt)
        """;

    [Fact]
    public void Blames_the_mod_whose_code_threw_and_keeps_the_details()
    {
        var report = CrashTriage.Analyze([("Coop_client.log", PartyScreenLog)], Modules);
        var cause = Assert.IsType<TriageError>(report.LikelyCause);
        Assert.Equal("FormationManager", cause.ModuleId);
        Assert.Equal("ArgumentOutOfRangeException", cause.Type);
        Assert.Contains("MountedCrossbowman", cause.Detail);
        Assert.Equal("FormationManager.Data.TroopRoleCatalog.GetConfiguredFormation", cause.BlamedFrame);
        Assert.Equal("PartyState", cause.GameState);
    }

    [Fact]
    public void Counts_repeats_and_puts_game_only_fallout_after_the_cause()
    {
        var report = CrashTriage.Analyze([("Coop_client.log", PartyScreenLog)], Modules);
        Assert.Equal(2, report.Errors.Count);
        var fallout = report.Errors[1];
        Assert.Null(fallout.ModuleId);
        Assert.Equal("NullReferenceException", fallout.Type);
        Assert.Equal(2, fallout.Count);
    }

    [Fact]
    public void Ignores_logged_stack_traces_that_are_not_exceptions()
    {
        var log = """
            [(1) 10:00:00 ERR GameInterface.Registry.Auto.LifetimePatches Client created managed Equipment; caller=   at System.Environment.GetStackTrace(Exception e, Boolean needFileInfo)
               at FormationManager.UI.PartyCharacterVMMixin.Refresh()
            """;
        Assert.Empty(CrashTriage.Analyze([("a.log", log)], Modules).Errors);
    }

    [Fact]
    public void Blames_a_framework_only_when_no_other_mod_is_in_the_trace()
    {
        var log = """
            System.InvalidOperationException: bad mixin
               at Bannerlord.UIExtenderEx.Components.ViewModelComponent.InitializeMixinsForVMInstance(ViewModel instance)
               at TaleWorlds.Library.ViewModel..ctor()
            """;
        var cause = CrashTriage.Analyze([("a.log", log)], Modules).LikelyCause;
        Assert.Equal("Bannerlord.UIExtenderEx", cause?.ModuleId);
        Assert.Equal("bad mixin", cause?.Detail);
    }

    [Fact]
    public void Matches_a_namespace_to_a_module_id_that_starts_with_it()
    {
        var log = """
            System.MissingMethodException: Method not found: 'Void TaleWorlds.Core.Equipment.Foo()'.
               at EquipBestItem.ViewModels.EquipBestItemViewModel.Run()
            """;
        var cause = CrashTriage.Analyze([("a.log", log)], Modules).LikelyCause;
        Assert.Equal("EquipBestItemReloaded", cause?.ModuleId);
        Assert.Contains("different version", CrashTriage.Hint(cause!.Type));
    }

    [Fact]
    public void Reads_a_zipped_bundle()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mltriage-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var zipPath = Path.Combine(dir, "bundle.zip");
        try
        {
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                Write(zip, "manifests/001-FormationManager-SubModule.xml",
                    """<Module><Id value="FormationManager" /><DLLName value="FormationManager.dll" /></Module>""");
                Write(zip, "logs/game logs/Coop_client.log", PartyScreenLog);
                Write(zip, "environment.json", "{}");
            }
            var report = CrashTriage.AnalyzeBundle(zipPath);
            Assert.Equal(["logs/game logs/Coop_client.log"], report.FilesRead);
            Assert.Equal("FormationManager", report.LikelyCause?.ModuleId);
            var text = CrashTriage.Format(report);
            Assert.Contains("Likely cause: FormationManager", text);
            Assert.Contains("the party screen", text);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Says_so_when_there_are_no_exceptions()
    {
        var report = CrashTriage.Analyze([("a.log", "all fine\n")], Modules);
        Assert.Null(report.LikelyCause);
        Assert.Contains("No .NET exceptions", CrashTriage.Format(report));
    }

    private static void Write(ZipArchive zip, string name, string text)
    {
        using var w = new StreamWriter(zip.CreateEntry(name).Open());
        w.Write(text);
    }
}

public class CrashTriageLastSessionTests
{
    private static readonly DateTime T = new(2026, 12, 12, 20, 0, 0, DateTimeKind.Utc);

    private static TriageLogFile F(string name, int createdMin, int writtenMin) =>
        new(@"C:\logs\" + name, T.AddMinutes(createdMin), T.AddMinutes(writtenMin));

    [Fact]
    public void Keeps_the_newest_game_log_and_logs_written_since_it_started()
    {
        var picked = CrashTriage.LastSession(
        [
            F("rgl_log_100.txt", -3000, -2900),      // last week's game
            F("rgl_log_200.txt", 0, 30),             // today's game
            F("rgl_log_errors_200.txt", 0, 30),
            F("Coop_client.log", -9000, 30),         // rewritten each launch: creation time is old
            F("butterlib20261205.txt", -9000, -8000),
            F("butterlib20261212.txt", -60, 25),
        ]);
        Assert.Equal(
            [@"C:\logs\rgl_log_200.txt", @"C:\logs\rgl_log_errors_200.txt", @"C:\logs\Coop_client.log", @"C:\logs\butterlib20261212.txt"],
            picked);
    }

    [Fact]
    public void Drops_a_server_log_from_an_earlier_hosting()
    {
        var picked = CrashTriage.LastSession([F("coop-server-1.log", -500, -400), F("rgl_log_200.txt", 0, 30)]);
        Assert.Equal([@"C:\logs\rgl_log_200.txt"], picked);
    }

    [Fact]
    public void Keeps_both_sides_when_host_and_game_ran_together()
    {
        var picked = CrashTriage.LastSession([F("coop-server-1.log", -1, 30), F("rgl_log_200.txt", 0, 30)]);
        Assert.Equal(2, picked.Count);
    }

    [Fact]
    public void Builds_modules_from_the_catalogue()
    {
        var modules = CrashTriage.ModulesFrom([("FormationManager", ["FormationManager.dll"]), ("Coop", ["Coop.dll"])]);
        Assert.Contains("GameInterface", modules.Single(m => m.Id == "Coop").CodeRoots);
        Assert.True(modules.Single(m => m.Id == "Coop").Framework);
    }
}
