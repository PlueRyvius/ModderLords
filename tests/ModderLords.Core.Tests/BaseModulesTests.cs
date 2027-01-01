using ModderLords.Core.Launch;
using ModderLords.Core.Modules;
using ModderLords.Core.Profiles;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>
/// The game's own required modules. A profile whose saved list had lost SandBoxCore and Sandbox started the game
/// without them, and it crashed as Coop loaded (2026-12-27). They are needed whatever the list says, and a launch that
/// cannot find them in the game's Modules folder is refused.
/// </summary>
[Collection(nameof(CompatReleasesTests))]   // it moves the data folder too, so neither runs beside another test
public sealed class BaseModulesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ModderLords-base-modules-" + Guid.NewGuid().ToString("N"));
    private readonly string _game;
    private readonly string? _dataBefore = ProfileStore.RootDirOverride;

    public BaseModulesTests()
    {
        _game = Path.Combine(_root, "game");
        ProfileStore.RootDirOverride = Path.Combine(_root, "data");     // a refused launch is written to the decision log
        Directory.CreateDirectory(GamePaths.ClientBin(_game));
        File.WriteAllText(Path.Combine(GamePaths.ClientBin(_game), "Bannerlord.exe"), "fixture");
        Module("Native", "Native");
        Module("SandBoxCore", "SandBoxCore");
        Module("SandBox", "Sandbox");       // the folder and the id differ in the real game too
        Module("StoryMode", "StoryMode");
        Module("AMod", "AMod");
    }

    public void Dispose()
    {
        ProfileStore.RootDirOverride = _dataBefore;
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string FolderOf(string name) => Path.Combine(_game, "Modules", name);

    private void Module(string folderName, string id)
    {
        Directory.CreateDirectory(FolderOf(folderName));
        File.WriteAllText(Path.Combine(FolderOf(folderName), "SubModule.xml"),
            $"<Module><Id value='{id}'/><Name value='{id}'/><Version value='v1.0.0'/><SubModules/></Module>");
    }

    private ClientLaunchSession.Prepared Prepare(params string[] officials) => ClientLaunchSession.Prepare(new Profile
    {
        Name = "base-modules", GameRoot = _game, ClientOfficialModules = [.. officials], Mods = [new ProfileMod { Id = "AMod" }],
    }, (ModuleCatalog.Scan("", _game, [], []), _game));

    [Fact]
    public void A_missing_required_module_stops_the_launch_and_is_named_with_the_folder()
    {
        Directory.Delete(FolderOf("SandBoxCore"), true);
        Directory.Delete(FolderOf("SandBox"), true);

        var plan = Prepare("Native", "SandBoxCore", "Sandbox", "StoryMode").Plan;
        var refused = Assert.Throws<MissingBaseModulesException>(() => ClientLaunchSession.Start(plan));

        Assert.Equal(["SandBoxCore", "Sandbox"], refused.Modules);
        Assert.Contains("SandBoxCore, Sandbox", refused.Message);
        Assert.Contains(GamePaths.ModulesDir(_game), refused.Message);
        Assert.DoesNotContain("untick", refused.Message);
    }

    [Fact]
    public void A_saved_list_that_lost_them_still_stops_the_launch_and_recovers_once_they_are_back()
    {
        Directory.Delete(FolderOf("SandBoxCore"), true);
        Directory.Delete(FolderOf("SandBox"), true);
        string[] saved = ["Native", "StoryMode"];

        var broken = Prepare(saved).Plan;
        Assert.Equal(["SandBoxCore", "Sandbox"], broken.MissingBaseModules);
        Assert.Throws<MissingBaseModulesException>(() => ClientLaunchSession.Start(broken));

        Module("SandBoxCore", "SandBoxCore");
        Module("SandBox", "Sandbox");
        var mended = Prepare(saved).Plan;
        Assert.Empty(mended.MissingBaseModules);
        Assert.Equal(["Native", "SandBoxCore", "Sandbox", "StoryMode", "AMod"], mended.ModuleIds);
    }

    [Fact]
    public void Optional_modules_that_are_off_or_not_installed_do_not_block()
    {
        Directory.Delete(FolderOf("StoryMode"), true);

        var plan = Prepare("Native", "SandBoxCore", "Sandbox").Plan;

        Assert.Empty(plan.MissingBaseModules);
        Assert.Empty(plan.MissingModules);
    }

    [Fact]
    public void A_normal_launch_is_the_same_as_before()
    {
        var prepared = Prepare("Native", "SandBoxCore", "SandBox", "StoryMode");

        Assert.Equal(["Native", "SandBoxCore", "Sandbox", "StoryMode", "AMod"], prepared.Plan.ModuleIds);
        Assert.Empty(prepared.Plan.MissingBaseModules);
        Assert.Empty(prepared.Plan.MissingModules);
        Assert.DoesNotContain(prepared.Messages, m => m.Contains("the game's own module"));
    }

    [Theory]
    [InlineData("gone", "no such folder")]
    [InlineData("no manifest", "no SubModule.xml")]
    [InlineData("bad manifest", "could not be read")]
    public void The_launch_log_says_what_was_found_on_disk(string state, string expected)
    {
        var manifest = Path.Combine(FolderOf("SandBoxCore"), "SubModule.xml");
        if (state == "gone") Directory.Delete(FolderOf("SandBoxCore"), true);
        else if (state == "no manifest") File.Delete(manifest);
        else File.WriteAllText(manifest, "<Module><Id value=");

        var prepared = Prepare("Native", "StoryMode");

        Assert.Equal(["SandBoxCore"], prepared.Plan.MissingBaseModules);
        Assert.Contains(prepared.Messages, m => m.Contains("module SandBoxCore was not found") && m.Contains(expected));
    }

    [Fact]
    public void With_no_module_at_all_the_game_files_are_still_the_reason_given()
    {
        Directory.Delete(Path.Combine(_game, "Modules"), true);

        Assert.Throws<MissingBaseModulesException>(() => ClientLaunchSession.Prepare(
            new Profile { Name = "empty", GameRoot = _game }, (ModuleCatalog.Scan("", _game, [], []), _game)));
    }

    [Fact]
    public void WithRequired_puts_back_only_what_is_absent()
    {
        Assert.Equal(["SandBoxCore", "Sandbox", "Native", "NavalDLC"], OfficialModules.WithRequired(["Native", "NavalDLC"]));
        Assert.Equal(["Native", "SandBoxCore", "SandBox"], OfficialModules.WithRequired(["Native", "SandBoxCore", "SandBox"]));
        Assert.All(OfficialModules.RequiredIds, id => Assert.Contains(id, OfficialModules.Required));
    }
}
