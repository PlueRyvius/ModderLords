using System.Text;
using ModderLords.Core.Saves;
using ModderLords.Coop.Launch;
using ModderLords.Coop.Saves;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>
/// Phase 1b: the server can only load a world that exists, and the only world it can make itself is a copy of the
/// pre-baked vanilla template. A world built with the server's own modules has to come from the real game.
/// </summary>
public class SaveImportTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("modderlords-import").FullName;
    private readonly string _client;
    private readonly ServerPaths _paths;

    public SaveImportTests()
    {
        _client = Path.Combine(_root, "client");
        Directory.CreateDirectory(_client);
        _paths = ServerPaths.Create(Path.Combine(_root, "DedicatedServer"), Path.Combine(_root, "CoopData"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string ClientSave(string name, string modules, string versions = "")
    {
        var json = "{\"List\":{\"Modules\":\"" + modules + "\"" + versions + "}}";
        var path = Path.Combine(_client, name + ".sav");
        var body = Encoding.UTF8.GetBytes(json);
        using var fs = File.Create(path);
        fs.Write(BitConverter.GetBytes(body.Length));
        fs.Write(body);
        fs.Write(new byte[128]);   // stand-in for the world payload, so the copy is not trivially empty
        return path;
    }

    [Fact]
    public void Imports_a_modded_client_world_into_the_servers_saves()
    {
        var src = ClientSave("MyCampaign", "Native;SandBoxCore;Sandbox;Coop;TAOM;TAOM_Map");
        var r = SavePreparer.ImportFrom(src, _paths, "taomworld");

        Assert.Equal(SavePreparer.SavePath(_paths, "taomworld"), r.SavePath);
        Assert.True(File.Exists(r.SavePath));
        Assert.Equal(new FileInfo(src).Length, new FileInfo(r.SavePath).Length);
        Assert.False(r.Overwrote);
        Assert.Empty(r.Warnings);
    }

    private static readonly CharacterTakeover Player = new("76561190000000001", "Tester");

    [Fact]
    public void A_takeover_is_written_beside_the_imported_save()
    {
        var r = SavePreparer.ImportFrom(ClientSave("solo", "Native;Sandbox;Coop"), _paths, "solo", takeover: Player);

        Assert.Equal(Player, r.Takeover);
        Assert.Equal(Player, CharacterTakeover.Read(r.SavePath));
        Assert.Equal(Player, CharacterTakeover.Pending(r.SavePath));
    }

    [Fact]
    public void A_takeover_is_done_once_coops_session_file_lists_the_player()
    {
        var r = SavePreparer.ImportFrom(ClientSave("solo", "Native;Sandbox;Coop"), _paths, "solo", takeover: Player);
        File.WriteAllText(SavePreparer.SessionPath(r.SavePath), """{"Players":[{"ControllerId":"76561190000000001","HeroId":"Hero_main_hero"}]}""");

        Assert.Null(CharacterTakeover.Pending(r.SavePath));
    }

    [Fact]
    public void A_save_that_already_has_players_gets_no_takeover()
    {
        var src = ClientSave("hosted", "Native;Sandbox;Coop");
        File.WriteAllText(SavePreparer.SessionPath(src), """{"Players":[{"ControllerId":"76561190000000002"}]}""");
        var r = SavePreparer.ImportFrom(src, _paths, "hosted", takeover: Player);

        Assert.Null(r.Takeover);
        Assert.False(File.Exists(CharacterTakeover.PathFor(r.SavePath)));
        Assert.Contains(r.Warnings, w => w.Contains("takeover was not set up"));
    }

    [Fact]
    public void Importing_again_without_a_takeover_drops_the_earlier_one()
    {
        var src = ClientSave("solo", "Native;Sandbox;Coop");
        var first = SavePreparer.ImportFrom(src, _paths, "solo", takeover: Player);
        SavePreparer.ImportFrom(src, _paths, "solo", overwrite: true);

        Assert.False(File.Exists(CharacterTakeover.PathFor(first.SavePath)));
    }

    [Fact]
    public void A_takeover_with_something_that_is_not_an_id_is_refused_before_anything_is_copied()
    {
        var src = ClientSave("solo", "Native;Sandbox;Coop");
        Assert.Throws<ArgumentException>(() => SavePreparer.ImportFrom(src, _paths, "solo", takeover: new CharacterTakeover("bob")));
        Assert.False(SavePreparer.Exists(_paths, "solo"));
    }

    [Fact]
    public void A_launch_names_the_request_only_while_it_is_pending_and_the_server_module_loads()
    {
        var r = SavePreparer.ImportFrom(ClientSave("solo", "Native;Sandbox;Coop"), _paths, "solo", takeover: Player);
        var environment = new Dictionary<string, string>();
        var messages = new List<string>();

        LaunchSession.ApplyCharacterTakeover(r.SavePath, syncModuleLoaded: false, environment, messages);
        Assert.Empty(environment);
        Assert.StartsWith("WARNING", Assert.Single(messages));

        LaunchSession.ApplyCharacterTakeover(r.SavePath, syncModuleLoaded: true, environment, messages);
        Assert.Equal(CharacterTakeover.PathFor(r.SavePath), environment[CharacterTakeover.Variable]);
    }

    [Fact]
    public void Steams_account_list_is_read_most_recent_first_without_sign_in_names()
    {
        var accounts = SteamAccounts.Parse("""
            "users"
            {
            	"76561190000000001"
            	{
            		"AccountName"		"secretlogin"
            		"PersonaName"		"Old Friend"
            		"MostRecent"		"0"
            	}
            	"76561190000000002"
            	{
            		"AccountName"		"otherlogin"
            		"PersonaName"		"The \"Host\""
            		"MostRecent"		"1"
            	}
            }
            """);

        Assert.Equal(["76561190000000002", "76561190000000001"], accounts.Select(a => a.Id));
        Assert.Equal("The \"Host\"", accounts[0].Name);
        Assert.DoesNotContain(accounts, a => a.ToString().Contains("login"));
    }

    [Fact]
    public void Warns_when_the_world_was_not_built_with_coop()
    {
        // Measured on the real machine: the only client save present listed [ModularSmithing2] and no Coop module.
        // That world cannot be expected to satisfy Coop's handshake, and the import is the last place to say so.
        var src = ClientSave("Testing", "Native;SandBoxCore;Sandbox;ModularSmithing2");
        var r = SavePreparer.ImportFrom(src, _paths, "testing");
        Assert.Contains(r.Warnings, w => w.Contains("does not list a Coop module"));
        Assert.True(File.Exists(r.SavePath));   // warned, not blocked
    }

    [Fact]
    public void Refuses_to_replace_an_existing_save_unless_asked()
    {
        var src = ClientSave("MyCampaign", "Native;Coop;TAOM");
        SavePreparer.ImportFrom(src, _paths, "world");
        var ex = Assert.Throws<InvalidOperationException>(() => SavePreparer.ImportFrom(src, _paths, "world"));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public void Overwriting_keeps_the_save_it_replaced()
    {
        var first = ClientSave("First", "Native;Coop;TAOM");
        SavePreparer.ImportFrom(first, _paths, "world");
        var second = ClientSave("Second", "Native;Coop;TAOM;TAOM_Map");

        var r = SavePreparer.ImportFrom(second, _paths, "world", overwrite: true);
        Assert.True(r.Overwrote);
        Assert.Contains(r.Warnings, w => w.Contains("has been kept as"));
        // A hosted world is not something to destroy on a flag; the previous one is still on disk.
        Assert.NotEmpty(Directory.GetFiles(_paths.SavesDir, "world.sav.replaced-*"));
    }

    [Fact]
    public void A_test_runs_fresh_copy_replaces_the_last_one_without_keeping_it_or_warning_about_a_server_save()
    {
        // A test run copies its world fresh every run; keeping each replaced copy left 56 of them beside one world.
        // A generated test world is the server's own save, so it lists server-only modules.
        var first = ClientSave("First", "Native;Coop;DedicatedServer.Windows");
        File.WriteAllText(Path.ChangeExtension(first, ".json"), "{\"Players\":[]}");
        SavePreparer.ImportFrom(first, _paths, "mltest-world");
        var r = SavePreparer.ImportFrom(first, _paths, "mltest-world", overwrite: true, testCopy: true);

        Assert.True(r.Overwrote);
        Assert.Empty(r.Warnings);
        Assert.Empty(Directory.GetFiles(_paths.SavesDir, "*.replaced-*"));
        Assert.True(r.SessionCopied);
    }

    [Fact]
    public void The_coop_session_file_beside_the_save_comes_with_it()
    {
        // Reported 2026-10-11: a world moved from the in-game Coop host kept its characters and lost their owners,
        // because only the .sav was copied. The "Players" list lives in <name>.json beside it.
        var src = ClientSave("save006", "Native;SandBoxCore;Sandbox;Coop");
        var session = "{\"UniqueGameId\":\"save006\",\"Players\":[{\"ControllerId\":\"a\",\"HeroId\":\"Hero_Player\"},{\"ControllerId\":\"b\",\"HeroId\":\"Hero_Player2913\"}]}";
        File.WriteAllText(Path.ChangeExtension(src, ".json"), session);

        var r = SavePreparer.ImportFrom(src, _paths, "world");

        Assert.True(r.SessionCopied);
        Assert.Equal(2, r.SessionPlayers);
        Assert.Empty(r.Warnings);
        // Byte for byte: Coop reads it with its own serializer, so nothing here rewrites it.
        Assert.Equal(session, File.ReadAllText(Path.Combine(_paths.SavesDir, "world.json")));
    }

    [Fact]
    public void A_save_with_no_session_file_says_so_and_copies_none()
    {
        var src = ClientSave("MyCampaign", "Native;Coop");
        var r = SavePreparer.ImportFrom(src, _paths, "world");
        Assert.False(r.SessionCopied);
        Assert.False(File.Exists(Path.Combine(_paths.SavesDir, "world.json")));
    }

    [Fact]
    public void A_replaced_worlds_session_file_does_not_stay_paired_with_the_new_world()
    {
        var first = ClientSave("First", "Native;Coop");
        File.WriteAllText(Path.ChangeExtension(first, ".json"), "{\"Players\":[{\"ControllerId\":\"old\"}]}");
        SavePreparer.ImportFrom(first, _paths, "world");

        // The second world has no session of its own. The first one's must not be left to load with it.
        var second = ClientSave("Second", "Native;Coop");
        var r = SavePreparer.ImportFrom(second, _paths, "world", overwrite: true);

        Assert.False(r.SessionCopied);
        Assert.False(File.Exists(Path.Combine(_paths.SavesDir, "world.json")));
        Assert.Contains("old", File.ReadAllText(Assert.Single(Directory.GetFiles(_paths.SavesDir, "world.json.replaced-*"))));
    }

    [Fact]
    public void An_unreadable_session_file_is_still_copied_and_warned_about()
    {
        var src = ClientSave("MyCampaign", "Native;Coop");
        File.WriteAllText(Path.ChangeExtension(src, ".json"), "not json");
        var r = SavePreparer.ImportFrom(src, _paths, "world");
        Assert.True(r.SessionCopied);
        Assert.Null(r.SessionPlayers);
        Assert.Contains(r.Warnings, w => w.Contains("could not be read"));
        Assert.True(File.Exists(Path.Combine(_paths.SavesDir, "world.json")));
    }

    [Fact]
    public void A_missing_source_names_the_path_rather_than_half_importing()
    {
        var missing = Path.Combine(_client, "nope.sav");
        Assert.Throws<FileNotFoundException>(() => SavePreparer.ImportFrom(missing, _paths, "world"));
        Assert.False(File.Exists(SavePreparer.SavePath(_paths, "world")));
    }

    [Fact]
    public void A_file_that_is_not_a_save_warns_rather_than_throwing()
    {
        var junk = Path.Combine(_client, "junk.sav");
        File.WriteAllBytes(junk, new byte[] { 1, 2, 3 });
        var r = SavePreparer.ImportFrom(junk, _paths, "world");
        Assert.Contains(r.Warnings, w => w.Contains("header could not be read"));
    }

    [Fact]
    public void The_save_name_is_still_validated()
    {
        var src = ClientSave("MyCampaign", "Native;Coop");
        Assert.Throws<ArgumentException>(() => SavePreparer.ImportFrom(src, _paths, "sub/dir"));
        Assert.Throws<ArgumentException>(() => SavePreparer.ImportFrom(src, _paths, "world.sav"));
    }

    [Fact]
    public void An_imported_world_is_accepted_by_the_preflight_check_that_rejects_a_mismatched_one()
    {
        // The two halves of the plan have to compose: importing a world built with TAOM is only worth doing if
        // launching TAOM against it then stops warning. Verified against the real CLI too.
        var src = ClientSave("MyCampaign", "Native;SandBoxCore;Sandbox;Coop;TAOM;TAOM_Map",
            ",\"Module_TAOM\":\"v1.0.0.0\",\"Module_TAOM_Map\":\"v1.0.0.0\"");
        var r = SavePreparer.ImportFrom(src, _paths, "taomworld");

        var taom = new Dictionary<string, string> { ["TAOM"] = "v1.0.0", ["TAOM_Map"] = "v1.0.0" };
        Assert.Empty(Core.Saves.SaveModuleCheck.Messages(r.SavePath, taom));

        var wrong = new Dictionary<string, string> { ["ModularSmithing2"] = "v0.9.30" };
        Assert.Contains("WARNING", Assert.Single(Core.Saves.SaveModuleCheck.Messages(r.SavePath, wrong)));
    }
    [Fact]
    public void Test_players_are_taken_out_of_a_session_file_and_others_kept()
    {
        const string me = "76561190000000001";
        Assert.True(SavePreparer.IsTestPlayer(me, [me]));
        Assert.True(SavePreparer.IsTestPlayer(me + "-2", [me]));
        Assert.True(SavePreparer.IsTestPlayer(me + "-12", [me]));
        Assert.False(SavePreparer.IsTestPlayer(me + "-", [me]));
        Assert.False(SavePreparer.IsTestPlayer(me + "-x", [me]));
        Assert.False(SavePreparer.IsTestPlayer(me + "5", [me]));
        Assert.False(SavePreparer.IsTestPlayer("76561190000000002", [me]));

        // As a dedicated server writes it back after a test run: client:1 and client:2, and a real player.
        var session = Path.Combine(_root, "w.json");
        File.WriteAllText(session, "{\"UniqueGameId\":\"w\",\"Players\":["
            + "{\"ControllerId\":\"" + me + "\",\"HeroId\":\"Hero_Player\"},"
            + "{\"ControllerId\":\"" + me + "-2\",\"HeroId\":\"Hero_Player2863\"},"
            + "{\"ControllerId\":\"76561190000000002\",\"HeroId\":\"Hero_Player7\"}],"
            + "\"CraftingPlayerData\":{\"PlayerOpenNewPartXpDictionary\":{\"Hero_Player\":{}}}}");

        Assert.Equal(["Hero_Player", "Hero_Player2863"], SavePreparer.DropTestPlayers(session, [me]));
        using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(session)))
        {
            var left = doc.RootElement.GetProperty("Players");
            Assert.Equal("Hero_Player7", Assert.Single(left.EnumerateArray()).GetProperty("HeroId").GetString());
            Assert.Equal("w", doc.RootElement.GetProperty("UniqueGameId").GetString());
            Assert.True(doc.RootElement.GetProperty("CraftingPlayerData").TryGetProperty("PlayerOpenNewPartXpDictionary", out _));
        }
        // Nothing more to take out: the file is left as it is.
        Assert.Empty(SavePreparer.DropTestPlayers(session, [me]));
        // No account known: every player comes out.
        Assert.Equal(["Hero_Player7"], SavePreparer.DropTestPlayers(session, []));
        Assert.Empty(SavePreparer.DropTestPlayers(Path.Combine(_root, "missing.json"), [me]));
    }
}
