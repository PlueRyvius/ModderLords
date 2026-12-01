using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;

namespace ModderLords.Core.Tests;

/// <summary>
/// Copies of the profile's mods in the server's engine\Modules, and moving them aside.
///
/// Support case 2026-12-01: a host had copied MCM and Retinues (among others) into the server by hand. ModderLords
/// would not link over the real folders, the copies had no server build, and the Mod settings tab stayed empty.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public class ServerModuleCopiesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-copies-" + Guid.NewGuid().ToString("N"));
    private string Modules => Path.Combine(_root, "engine", "Modules");

    public ServerModuleCopiesTests() => Directory.CreateDirectory(Modules);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private string MakeModule(string folderName, string id)
    {
        var folder = Path.Combine(Modules, folderName);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SubModule.xml"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Module>
              <Name value="{id}"/>
              <Id value="{id}"/>
              <Version value="v1.0.0"/>
              <SubModules/>
            </Module>
            """);
        return folder;
    }

    private IReadOnlyList<ServerModuleCopies.Copy> Blocking(params string[] ids) =>
        ServerModuleCopies.Blocking(Modules, ModuleCatalog.Scan(Modules, null, [], []).ForeignServerModules, ids);

    [Fact]
    public void Copies_of_enabled_mods_are_listed_and_others_are_not()
    {
        MakeModule("Native", "Native");
        MakeModule("Coop", "CoopNightly");
        MakeModule("Retinues", "Retinues");
        MakeModule("Bannerlord.MBOptionScreen", "Bannerlord.MBOptionScreen");
        MakeModule("ImprovedGarrisons", "ImprovedGarrisons");

        var copies = Blocking("Retinues", "Bannerlord.MBOptionScreen", "Native", "CoopNightly");

        Assert.Equal(new[] { "Bannerlord.MBOptionScreen", "Retinues" }, copies.Select(c => c.Id).OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void A_copy_in_a_folder_named_differently_from_its_id_is_found_by_id()
    {
        MakeModule("Mod Configuration Menu v5", "Bannerlord.MBOptionScreen");

        var copy = Assert.Single(Blocking("Bannerlord.MBOptionScreen"));

        Assert.Equal("Mod Configuration Menu v5", copy.FolderName);
    }

    [Fact]
    public void A_folder_named_after_the_id_blocks_the_link_even_without_a_manifest()
    {
        Directory.CreateDirectory(Path.Combine(Modules, "Retinues"));

        Assert.Single(Blocking("Retinues"));
    }

    [Fact]
    public void A_junction_the_launcher_made_is_not_a_copy()
    {
        var target = Path.Combine(_root, "game", "Retinues");
        Directory.CreateDirectory(target);
        Junction.Create(Path.Combine(Modules, "Retinues"), target);

        Assert.Empty(Blocking("Retinues"));
    }

    [Fact]
    public void Moving_aside_keeps_the_folders_outside_Modules_and_frees_the_name()
    {
        var retinues = MakeModule("Retinues", "Retinues");
        File.WriteAllText(Path.Combine(retinues, "keep.txt"), "x");

        var moved = Assert.Single(ServerModuleCopies.MoveAside(_root, Blocking("Retinues"), new DateTime(2026, 12, 1, 8, 0, 0)));

        Assert.False(Directory.Exists(retinues));
        Assert.Equal(Path.Combine(_root, ServerModuleCopies.MovedAsideFolderName, "20261201-080000", "Retinues"), moved.To);
        Assert.True(File.Exists(Path.Combine(moved.To, "keep.txt")));
        Assert.Empty(ModuleCatalog.Scan(Modules, null, [], []).ForeignServerModules);
    }

    [Fact]
    public void Moving_aside_twice_in_the_same_second_does_not_overwrite()
    {
        var when = new DateTime(2026, 12, 1, 8, 0, 0);
        MakeModule("Retinues", "Retinues");
        var first = ServerModuleCopies.MoveAside(_root, Blocking("Retinues"), when).Single();
        MakeModule("Retinues", "Retinues");
        var second = ServerModuleCopies.MoveAside(_root, Blocking("Retinues"), when).Single();

        Assert.NotEqual(first.To, second.To);
        Assert.True(Directory.Exists(first.To));
        Assert.True(Directory.Exists(second.To));
    }
}
