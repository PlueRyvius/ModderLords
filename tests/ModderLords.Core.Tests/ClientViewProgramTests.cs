using ModderLords.Core.Launch;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;

namespace ModderLords.Core.Tests;

/// <summary>
/// A mod that ships its own program is copied into the private client view, not linked. Reported 2026-12-24: Limitless's
/// injector loads its patcher by the real path behind the link, and Limitless then turns itself off. What the game
/// saves into the copy goes back to the installed mod.
/// </summary>
public sealed class ClientViewProgramTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ModderLords-viewprogram-" + Guid.NewGuid().ToString("N"));
    private string Views => Path.Combine(_root, "views");
    private readonly List<string> _views = [];

    private string Mod(string id, params string[] files)
    {
        var folder = Path.Combine(_root, "local", id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SubModule.xml"), $"<Module><Id value='{id}'/><Name value='{id}'/><Version value='v1.0.0'/><SubModules/></Module>");
        foreach (var f in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, f))!);
            File.WriteAllText(Path.Combine(folder, f), "original");
        }
        return folder;
    }

    /// <summary>The mod's folder in a new view.</summary>
    private string View(string folder, params string[] leftOut)
    {
        var game = Path.Combine(_root, "game");
        Directory.CreateDirectory(GamePaths.ClientBin(game));
        var mod = ModuleCatalog.TryParse(folder, ModuleSourceKind.Custom, out _)!;
        var view = ClientModuleView.Create(new ClientLaunchPlan
        {
            GameRoot = game, ModuleIds = [mod.Id], SelectedModules = [mod], RequiresIsolatedView = true,
            ExcludedFolders = new Dictionary<string, IReadOnlyList<string>> { [mod.Id] = leftOut },
        }, Views);
        _views.Add(view);
        return Path.Combine(view, "Modules", mod.Id);
    }

    private string Limitless() => Mod("Limitless", "ModConfig.json", @"System\Patcher.dll", @"System\Injector.exe", @"bin\Win64_Shipping_Client\Limitless.dll", @"ModuleData\x.xml");

    [Fact]
    public void Folders_with_a_program_are_real_and_the_rest_are_links()
    {
        if (!OperatingSystem.IsWindows()) return;
        var installed = Limitless();
        var shown = View(installed);
        Assert.False(Junction.IsJunction(shown));
        Assert.False(Junction.IsJunction(Path.Combine(shown, "System")));
        Assert.True(File.Exists(Path.Combine(shown, "System", "Patcher.dll")));
        Assert.True(File.Exists(Path.Combine(shown, "ModConfig.json")));
        Assert.True(Junction.PointsTo(Path.Combine(shown, "bin"), Path.Combine(installed, "bin")));
        Assert.True(Junction.PointsTo(Path.Combine(shown, "ModuleData"), Path.Combine(installed, "ModuleData")));
    }

    [Fact]
    public void A_mod_without_a_program_is_still_one_link()
    {
        if (!OperatingSystem.IsWindows()) return;
        var installed = Mod("Plain", "config.json", @"bin\Win64_Shipping_Client\Plain.dll");
        Assert.True(Junction.PointsTo(View(installed), installed));
        Assert.Empty(ClientViewCopies.CarryBackAll(Views));
    }

    [Fact]
    public void A_server_only_folder_stays_out_even_when_it_holds_a_program()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.False(Directory.Exists(Path.Combine(View(Limitless(), "System"), "System")));
    }

    [Fact]
    public void Changed_and_new_files_go_back_once_and_unchanged_ones_are_not_written()
    {
        if (!OperatingSystem.IsWindows()) return;
        var installed = Limitless();
        var shown = View(installed);
        File.WriteAllText(Path.Combine(shown, "ModConfig.json"), "20070 slots");
        File.WriteAllText(Path.Combine(shown, "System", "new.ini"), "made by the game");
        var back = ClientViewCopies.CarryBackAll(Views);
        Assert.Equal(new[] { "ModConfig.json", "new.ini" }, back.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("20070 slots", File.ReadAllText(Path.Combine(installed, "ModConfig.json")));
        Assert.Equal("made by the game", File.ReadAllText(Path.Combine(installed, "System", "new.ini")));
        // The player then edits the installed file; an old view must not undo that.
        File.WriteAllText(Path.Combine(installed, "ModConfig.json"), "edited later");
        Assert.Empty(ClientViewCopies.CarryBackAll(Views));
        Assert.Equal("edited later", File.ReadAllText(Path.Combine(installed, "ModConfig.json")));
    }

    [Fact]
    public void A_file_updated_in_the_installed_mod_meanwhile_is_left_alone()
    {
        if (!OperatingSystem.IsWindows()) return;
        var installed = Limitless();
        File.WriteAllText(Path.Combine(View(installed), "ModConfig.json"), "from the game");
        File.WriteAllText(Path.Combine(installed, "ModConfig.json"), "from an update");
        Assert.Empty(ClientViewCopies.CarryBackAll(Views));
        Assert.Equal("from an update", File.ReadAllText(Path.Combine(installed, "ModConfig.json")));
    }

    [Fact]
    public void A_removed_mod_is_not_brought_back()
    {
        if (!OperatingSystem.IsWindows()) return;
        var installed = Limitless();
        File.WriteAllText(Path.Combine(View(installed), "ModConfig.json"), "from the game");
        Directory.Delete(installed, true);
        Assert.Empty(ClientViewCopies.CarryBackAll(Views));
        Assert.False(Directory.Exists(installed));
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows() || !Directory.Exists(_root)) return;
        // Unlink before removing the owned fixture; never recurse through a junction.
        foreach (var view in _views)
        {
            foreach (var mod in Directory.GetDirectories(Path.Combine(view, "Modules")))
                if (Junction.IsJunction(mod)) Junction.Remove(mod);
                else foreach (var dir in Directory.GetDirectories(mod)) if (Junction.IsJunction(dir)) Junction.Remove(dir);
            foreach (var dir in Directory.GetDirectories(view)) if (Junction.IsJunction(dir)) Junction.Remove(dir);
        }
        Directory.Delete(_root, true);
    }
}
