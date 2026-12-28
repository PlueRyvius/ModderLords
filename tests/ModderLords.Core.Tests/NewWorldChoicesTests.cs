using ModderLords.Coop.Launch;
using ModderLords.Coop.Saves;
using ModderLords.Core.Overlay;
using ModderLords.Core.Profiles;
using static ModderLords.Coop.Launch.NewWorldChoices;

namespace ModderLords.Core.Tests;

/// <summary>
/// The Host tab's New world box: when it shows, what stops Create, and what Create writes. A player reported (2026-12)
/// that a new server world had no War Sails and none of their settings, with no choice ever shown.
/// </summary>
public class NewWorldChoicesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-newworld-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static readonly Func<string, bool> NoSaves = _ => false;
    private static readonly Func<string, bool> AllKeys = _ => true;

    private static Current Now(int mods = 3, bool taom = false, bool generate = false, bool warSails = false,
        bool canRun = true, bool template = true, string preset = "Warrior") =>
        new("world_1", mods, taom, generate, warSails, canRun, template, preset);

    private static Answer Pick(bool generate = false, bool warSails = false, string preset = "Warrior", string name = "world_1") =>
        new(name, generate, warSails, preset);

    // ---- when it shows -------------------------------------------------------------------------------

    [Fact] public void AsksWithNoSaveName() => Assert.True(Asks("", NoSaves));
    [Fact] public void AsksWhenTheSaveIsMissing() => Assert.True(Asks("world_1", NoSaves));
    [Fact] public void NeverAsksForASaveThatExists() => Assert.False(Asks("world_1", n => n == "world_1"));
    [Fact] public void TrimsTheNameBeforeLooking() => Assert.False(Asks(" world_1 ", n => n == "world_1"));

    // ---- generating ----------------------------------------------------------------------------------

    [Fact] public void TaomAlwaysGenerates() => Assert.True(Generates(Now(taom: true), Pick(generate: false)));
    [Fact] public void NoModsNeverGenerates() => Assert.False(Generates(Now(mods: 0), Pick(generate: true)));
    [Fact] public void ModsGenerateWhenTicked() => Assert.True(Generates(Now(), Pick(generate: true)));
    [Fact] public void ModsCopyTheTemplateWhenNot() => Assert.False(Generates(Now(), Pick(generate: false)));

    // ---- what stops Create ---------------------------------------------------------------------------

    [Fact] public void AGoodAnswerHasNoProblem() => Assert.Null(Problem(Now(), Pick(), NoSaves));

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("world.sav")]
    public void ABadNameIsAProblem(string name) => Assert.NotNull(Problem(Now(), Pick(name: name), NoSaves));

    [Fact]
    public void AnExistingSaveNameIsAProblem() =>
        Assert.Contains("already exists", Problem(Now(), Pick(name: "old"), n => n == "old"));

    [Fact]
    public void WarSailsFromTheTemplateNeedsTheWarSailsTemplate()
    {
        Assert.Null(Problem(Now(template: true), Pick(warSails: true), NoSaves));
        Assert.Contains("Make the world with your mods", Problem(Now(template: false), Pick(warSails: true), NoSaves));
        Assert.Contains("Turn War Sails off", Problem(Now(mods: 0, template: false), Pick(warSails: true), NoSaves));
        // Generated with the mods, War Sails is loaded with them: no template needed.
        Assert.Null(Problem(Now(template: false), Pick(warSails: true, generate: true), NoSaves));
        Assert.Null(Problem(Now(taom: true, template: false), Pick(warSails: true), NoSaves));
    }

    // ---- what Create writes --------------------------------------------------------------------------

    [Fact]
    public void NothingChangedWritesNothing()
    {
        var c = ChangesFor(Now(), Pick(), AllKeys);
        Assert.Equal("world_1", c.SaveName);
        Assert.Null(c.GenerateWithMods);
        Assert.Empty(c.ModConfig);
    }

    [Fact]
    public void TickingGenerateWritesTheProfile() => Assert.True(ChangesFor(Now(), Pick(generate: true), AllKeys).GenerateWithMods);

    [Fact]
    public void GenerateIsLeftAloneWithoutModsOrWithTaom()
    {
        Assert.Null(ChangesFor(Now(mods: 0), Pick(generate: true), AllKeys).GenerateWithMods);
        Assert.Null(ChangesFor(Now(taom: true), Pick(generate: true), AllKeys).GenerateWithMods);
    }

    [Fact]
    public void WarSailsWritesModConfig()
    {
        Assert.Equal([("modOptions.warSails", "true")], ChangesFor(Now(), Pick(warSails: true), AllKeys).ModConfig);
        Assert.Equal([("modOptions.warSails", "false")], ChangesFor(Now(warSails: true), Pick(warSails: false), AllKeys).ModConfig);
    }

    // Coop's server package ships War Sails whether or not the host owns it; a host without it could not join the world.
    [Fact]
    public void WarSailsStartsOffWhenTheHostsGameLacksIt()
    {
        Assert.True(StartsWithWarSails(Now(warSails: true) with { HostHasWarSails = true }));
        Assert.True(StartsWithWarSails(Now(warSails: true)), "no game folder known: keep the server's setting");
        Assert.False(StartsWithWarSails(Now(warSails: true) with { HostHasWarSails = false }));
        Assert.False(StartsWithWarSails(Now(warSails: false) with { HostHasWarSails = true }));
        Assert.False(StartsWithWarSails(Now(warSails: true, canRun: false)));
    }

    [Fact]
    public void LeavingWarSailsOffForAHostWithoutItTurnsItOff() =>
        Assert.Equal([("modOptions.warSails", "false")],
            ChangesFor(Now(warSails: true) with { HostHasWarSails = false }, Pick(warSails: false), AllKeys).ModConfig);

    [Fact]
    public void TheGameHasWarSailsWhenItsModuleFolderIsThere()
    {
        Assert.Null(GameHasWarSails(null));
        Assert.Null(GameHasWarSails(Path.Combine(_root, "no-such-game")));
        Directory.CreateDirectory(Path.Combine(_root, "Modules", "Native"));
        Assert.False(GameHasWarSails(_root));
        Directory.CreateDirectory(Path.Combine(_root, "Modules", "NavalDLC"));
        Assert.True(GameHasWarSails(_root));
    }

    [Fact]
    public void WarSailsIsLeftAloneWhenTheBuildCannotRunIt() =>
        Assert.Empty(ChangesFor(Now(canRun: false), Pick(warSails: true), AllKeys).ModConfig);

    [Fact]
    public void APresetWritesItsDifficultyValues()
    {
        var c = ChangesFor(Now(preset: "Custom"), Pick(preset: "Bannerlord"), AllKeys).ModConfig;
        Assert.Contains(("difficulty.combatAIDifficulty", "\"Realistic\""), c);
        Assert.Contains(("difficulty.stealthAndDisguiseDifficulty", "\"Easy\""), c);
        Assert.DoesNotContain(c, x => x.Path == "modOptions.warSails");
    }

    [Fact]
    public void APresetSkipsKeysTheFileDoesNotHave()
    {
        var c = ChangesFor(Now(), Pick(preset: "Freebooter"), p => p != "difficulty.stealthAndDisguiseDifficulty").ModConfig;
        Assert.DoesNotContain(c, x => x.Path == "difficulty.stealthAndDisguiseDifficulty");
        Assert.Contains(("difficulty.battleDeath", "\"VeryEasy\""), c);
    }

    [Fact]
    public void CustomKeepsTheDifficultyAsItIs() => Assert.Empty(ChangesFor(Now(preset: "Custom"), Pick(preset: "Custom"), AllKeys).ModConfig);

    [Fact]
    public void WhatCreateWritesLandsInModConfig()
    {
        var paths = Paths();
        File.WriteAllText(Path.Combine(paths.StockModulesRoot, "Coop", "mod-config.default.json"),
            "{\n  // Coop's comment\n  \"difficulty\": { \"battleDeath\": \"Easy\" },\n  \"modOptions\": { \"warSails\": false }\n}");
        var keys = Coop.Config.ModConfig.Read(paths).Select(s => s.Path).ToHashSet();
        var changes = ChangesFor(Now(), Pick(warSails: true, preset: "Bannerlord"), keys.Contains);
        Assert.Equal(2, Coop.Config.ModConfig.Apply(paths, changes.ModConfig));
        Assert.True(LaunchSession.WarSailsOn(paths));
        var text = File.ReadAllText(paths.ModConfigPath);
        Assert.Contains("\"battleDeath\": \"Realistic\"", text);
        Assert.Contains("// Coop's comment", text);
    }

    // ---- Server tab settings ----------------------------------------------------------------------------

    private static readonly ServerChoices Defaults = ServerChoices.From(new Profile());

    [Fact]
    public void ANewProfileHasServerGuardsAndSettingsSyncOn()
    {
        Assert.True(Defaults.CompatGuards);
        Assert.True(Defaults.SettingsSync);
    }

    /// <summary>The default is for new profiles: one saved with Settings sync off must not gain a mod its players lack.</summary>
    [Fact]
    public void AProfileSavedWithSettingsSyncOffKeepsIt()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new Profile { SettingsSync = false });
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<Profile>(json)!.SettingsSync);
    }

    [Fact]
    public void UnchangedServerSettingsWriteNothing() =>
        Assert.Null(ChangesFor(Now() with { Server = Defaults }, Pick() with { Server = Defaults with { ServerName = "  " } }, AllKeys).Server);

    [Fact]
    public void ChangedServerSettingsAreStoredTrimmed()
    {
        var picked = Defaults with { ServerName = " My server ", Password = "pw", SettingsSync = false, Visibility = ServerVisibility.FriendsOnly };
        var server = ChangesFor(Now() with { Server = Defaults }, Pick() with { Server = picked }, AllKeys).Server;
        Assert.NotNull(server);
        var profile = new Profile();
        server.ApplyTo(profile);
        Assert.Equal("My server", profile.Server.ServerName);
        Assert.Equal("pw", profile.Server.Password);
        Assert.False(profile.SettingsSync);
        Assert.Equal(ServerVisibility.FriendsOnly, profile.Server.Visibility);
        Assert.Equal(Defaults with { ServerName = "My server", Password = "pw", SettingsSync = false, Visibility = ServerVisibility.FriendsOnly },
            ServerChoices.From(profile));
    }

    [Fact]
    public void ModsThatNeedSettingsSyncStopCreateWithoutIt()
    {
        var needs = SyncNeededFor(["TAOM", "TAOM_Map", "LOTRLOME_Armory"], hasClientOptional: true);
        Assert.Contains("TAOM", needs);
        Assert.Contains("Client optional mods", needs);
        var now = Now() with { Server = Defaults, SyncNeededBy = needs };
        Assert.Contains("Settings sync", Problem(now, Pick() with { Server = Defaults with { SettingsSync = false } }, NoSaves));
        Assert.Null(Problem(now, Pick() with { Server = Defaults with { SettingsSync = true } }, NoSaves));
    }

    [Fact]
    public void DependencyOnlyModsLoseTheirCampaignSetupButLibrariesDoNot()
    {
        var mods = new[]
        {
            new ProfileMod { Id = "Bannerlord.Harmony", Role = ServerRole.DependencyOnly },
            new ProfileMod { Id = "Bannerlord.UIExtenderEx", Role = ServerRole.DependencyOnly },
            new ProfileMod { Id = "RBMCampaign", Role = ServerRole.DependencyOnly },
            new ProfileMod { Id = "Diplomacy", Role = ServerRole.Run },
        };
        Assert.Equal(["RBMCampaign"], SetupSkippedFor(mods));
    }

    [Fact]
    public void TheSideListHasTheServersModsInLoadOrderByName()
    {
        var mods = new[]
        {
            new ProfileMod { Id = "Bannerlord.Harmony", Role = ServerRole.DependencyOnly },
            new ProfileMod { Id = "Diplomacy", Role = ServerRole.Run },
            new ProfileMod { Id = "BetterMaps", Role = ServerRole.ClientOptional },
            new ProfileMod { Id = "RBMCampaign", Role = ServerRole.DependencyOnly },
            new ProfileMod { Id = "NoName", Role = ServerRole.Run },
        };
        var names = new Dictionary<string, string> { ["Bannerlord.Harmony"] = "Harmony", ["Diplomacy"] = "Diplomacy", ["BetterMaps"] = "Better Maps", ["RBMCampaign"] = "RBM Campaign", ["NoName"] = "" };
        var list = WorldModsFor(mods, id => names.GetValueOrDefault(id));
        // Client optional mods aren't loaded by the server; a mod with no name shows its id; libraries aren't flagged.
        Assert.Equal(
            [new WorldMod("Harmony", false), new WorldMod("Diplomacy", false), new WorldMod("RBM Campaign", true), new WorldMod("NoName", false)],
            list);
    }

    [Fact]
    public void PlainModsNeedNoSettingsSync() => Assert.Empty(SyncNeededFor(["SomeMod", "OtherMod"], hasClientOptional: false));

    // ---- the template a new world is copied from -------------------------------------------------------

    [Fact]
    public void WarSailsPicksTheWarSailsTemplate()
    {
        var paths = Paths();
        var saves = Path.Combine(paths.DedicatedServerRoot, "server-data", "Game Saves");
        Directory.CreateDirectory(saves);
        File.WriteAllText(Path.Combine(saves, SavePreparer.TemplateFileName), "plain");
        Assert.EndsWith(SavePreparer.TemplateFileName, SavePreparer.FindTemplate(paths, warSails: false));
        // Never the plain one with War Sails on: Coop would stop that server with exit code 9.
        Assert.Null(SavePreparer.FindTemplate(paths, warSails: true));
        File.WriteAllText(Path.Combine(saves, SavePreparer.WarSailsTemplateFileName), "naval");
        Assert.EndsWith(SavePreparer.WarSailsTemplateFileName, SavePreparer.FindTemplate(paths, warSails: true));
    }

    [Fact]
    public void ANewWorldWithWarSailsIsCopiedFromTheWarSailsTemplate()
    {
        var paths = Paths();
        File.WriteAllText(Path.Combine(paths.StockModulesRoot, "Coop", "mod-config.default.json"), "{\"modOptions\":{\"warSails\": true}}");
        var saves = Path.Combine(paths.DedicatedServerRoot, "server-data", "Game Saves");
        Directory.CreateDirectory(saves);
        File.WriteAllText(Path.Combine(saves, SavePreparer.TemplateFileName), "plain");
        var missing = Assert.Throws<FileNotFoundException>(() => SavePreparer.EnsureExists(paths, "w1"));
        Assert.Contains("exit code 9", missing.Message);
        File.WriteAllText(Path.Combine(saves, SavePreparer.WarSailsTemplateFileName), "naval");
        SavePreparer.EnsureExists(paths, "w1");
        Assert.Equal("naval", File.ReadAllText(SavePreparer.SavePath(paths, "w1")));
    }

    // The creation pass names a scratch save for Coop to make (WorldCreationRun.StandInName), never the new world's own
    // name, which Coop would make from its template first and the creation hook would then refuse to overwrite.
    [Fact]
    public void TheCreationStandInIsAFreshNameThatIsRemovedAfterwards()
    {
        var paths = Paths();
        var standIn = WorldCreationRun.StandInName();
        Assert.NotEqual(standIn, WorldCreationRun.StandInName());
        SavePreparer.ValidateSaveName(standIn);
        Directory.CreateDirectory(paths.SavesDir);
        File.WriteAllText(SavePreparer.SavePath(paths, standIn), "copy");
        File.WriteAllText(SavePreparer.SessionPath(SavePreparer.SavePath(paths, standIn)), "{}");
        File.WriteAllText(SavePreparer.SavePath(paths, "world_1"), "the new world");
        WorldCreationRun.RemoveStandIn(paths, standIn);
        Assert.Equal(["world_1.sav"], Directory.GetFiles(paths.SavesDir).Select(Path.GetFileName));
    }

    private ServerPaths Paths()
    {
        var paths = new ServerPaths(_root, Path.Combine(_root, "data"), Path.Combine(_root, "coopdata"));
        Directory.CreateDirectory(Path.Combine(paths.StockModulesRoot, "Coop"));
        return paths;
    }
}
