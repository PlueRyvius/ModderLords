using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModderLords.Foundry.Tests;

/// <summary>A new version of a mod that is already in the Foundry: taking it in, what changed, the background ids
/// in the table, and the update request's own merge.</summary>
public sealed class NewVersionTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("foundry").FullName;
    private readonly FoundryStore _store;
    private readonly Intake _intake;
    public NewVersionTests()
    {
        _store = new(Path.Combine(_dir, "data"));
        _intake = new(_store, new Installs(_store, Path.Combine(_dir, "nogame"), []));
    }
    public void Dispose() => Directory.Delete(_dir, true);

    private void Put(string root, string path, string text)
    {
        var full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    /// <summary>A mod that came with its source, as a folder: SubModule.xml with the data files it loads, and the files given.</summary>
    private string Download(string name, string version, string[] loads, params (string Path, string Text)[] files)
    {
        var root = Path.Combine(_dir, name);
        Put(root, "SubModule.xml", $"<Module><Name value=\"My Mod\"/><Id value=\"MyMod\"/><Version value=\"{version}\"/><SubModules/><Xmls>"
            + string.Concat(loads.Select(l => $"<XmlNode><XmlName id=\"Items\" path=\"{l}\"/></XmlNode>")) + "</Xmls></Module>");
        foreach (var (path, text) in files) Put(root, path, text);
        return root;
    }

    private string V1() => Download("v1", "v1.0.0", ["a_items", "b_items", "c_items"],
        ("Src/Same.cs", "class Same { }"), ("Src/Spaced.cs", "class Spaced { int a; }"), ("Src/Changed.cs", "class Changed { int a; }"),
        ("Src/Gone.cs", "class Gone { }"), ("ModuleData/items.xml", "<Items/>"), ("ModuleData/same.xml", "<Same/>"), ("ModuleData/gone.xml", "<Gone/>"));

    private string V2() => Download("v2", "v1.1.0", ["b_items", "bb_items", "c_items"],
        ("Src/Same.cs", "class Same { }"), ("Src/Spaced.cs", "class Spaced\r\n{\r\n\tint a;\r\n}\r\n"), ("Src/Changed.cs", "class Changed { int b; }"),
        ("Src/New.cs", "class New { }"), ("ModuleData/items.xml", "<Items><Item/></Items>"), ("ModuleData/same.xml", "<Same/>"), ("ModuleData/new.xml", "<New/>"));

    private static string L(IEnumerable<string> list) => string.Join(", ", list);

    private string ModFile(string name) => Path.Combine(_store.ModDir("MyMod"), name);

    // ---- what changed ----

    [Fact]
    public void A_source_files_hash_ignores_all_whitespace_and_nothing_else()
    {
        Assert.Equal(Versions.TextHash("class A { int a; }"), Versions.TextHash("class A\r\n{\r\n\tint a;\n}\n\n"));
        Assert.Equal(Versions.TextHash("class A { int a; }"), Versions.TextHash("\uFEFFclassA{inta;}"));
        Assert.NotEqual(Versions.TextHash("class A { int a; }"), Versions.TextHash("class A { int b; }"));
        Assert.NotEqual(Versions.TextHash("class A { int a; }"), Versions.TextHash("class a { int a; }"));
    }

    [Fact]
    public void Source_and_data_files_are_compared_apart_and_each_is_added_removed_changed_or_the_same()
    {
        var (old, now) = (V1(), V2());
        Put(old, "obj/Debug/Made.cs", "class Made { }");                  // build output is not source
        Put(now, "bin/Win64_Shipping_Client/MyMod.dll", "new build");     // the mod's own DLL is compared as source
        Put(old, "bin/Win64_Shipping_Client/MyMod.dll", "old build");
        Put(now, "bin/Win64_Shipping_Client/Library.dll", "a library");   // a DLL that is not the mod's own is data
        Put(now, "bin/Win64_Shipping_Client/MyMod.pdb", "symbols");

        var source = Versions.CompareSource(old, now);
        Assert.Equal(("Src/New.cs", "Src/Gone.cs", "Src/Changed.cs", 2), (L(source.Added), L(source.Removed), L(source.Changed), source.Same));

        var data = Versions.CompareData(old, now, ["MyMod.dll"]);
        Assert.Equal(["bin/Win64_Shipping_Client/Library.dll", "ModuleData/new.xml"], data.Added);
        Assert.Equal(["ModuleData/gone.xml"], data.Removed);
        Assert.Equal(["ModuleData/items.xml", "SubModule.xml"], data.Changed);
        Assert.Equal(1, data.Same);
        Assert.True(data.Any);
        Assert.False(Versions.CompareSource(old, old).Any);
        Assert.Empty(Versions.CompareSource(null, Path.Combine(_dir, "nowhere")).Added);
    }

    // ---- taking a version in ----

    [Fact]
    public async Task A_new_version_moves_the_old_files_to_previous_and_says_what_changed()
    {
        var mod = await _intake.AddAsync(V1());
        (mod.Step, mod.Attention) = (Step.Decide, Attention.OnHold);
        _store.Save(mod);
        File.WriteAllText(ModFile("features.json"), "[]");
        File.WriteAllText(ModFile("faults.json"), "{ \"lastId\": 0, \"faults\": [] }");
        File.WriteAllText(ModFile("usage.json"), "[]");
        File.WriteAllText(ModFile("board.json"), "{ \"does\": \"x\" }");

        var change = await _intake.NewVersionAsync(mod, V2());

        Assert.Equal(("v1.0.0", "v1.1.0"), (change.From, change.To));
        Assert.Equal(("Src/New.cs", "Src/Gone.cs", "Src/Changed.cs", 2), (L(change.Added), L(change.Removed), L(change.Changed), change.Same));
        Assert.Equal(("ModuleData/new.xml", "ModuleData/gone.xml", "ModuleData/items.xml, SubModule.xml", 1), (L(change.Data.Added), L(change.Data.Removed), L(change.Data.Changed), change.Data.Same));
        Assert.Equal("Of 4 source files: 1 changed, 1 added, 1 removed. Of 4 other files: 2 changed, 1 added, 1 removed.", change.Counts());
        Assert.True(change.TableUpdated);   // there is no table, so nothing for an update to do
        Assert.False(change.Pending);

        // The old files are in previous, the new ones in their place.
        Assert.Equal("class Changed { int a; }", File.ReadAllText(Path.Combine(_store.PreviousDir("MyMod"), "module", "Src", "Changed.cs")));
        Assert.True(File.Exists(Path.Combine(_store.PreviousDir("MyMod"), "module", "Src", "Gone.cs")));
        Assert.Equal("class Changed { int b; }", File.ReadAllText(Path.Combine(_store.ModuleDir("MyMod"), "Src", "Changed.cs")));
        Assert.False(File.Exists(Path.Combine(_store.ModuleDir("MyMod"), "Src", "Gone.cs")));
        Assert.False(Directory.Exists(ModFile("incoming")));
        Assert.False(Directory.Exists(ModFile("previous.old")));

        // changed.json is what was returned, and status.json has the new version and remembers the old one.
        var saved = _store.LoadChanged("MyMod")!;
        Assert.Equal((change.From, change.To, L(change.Changed)), (saved.From, saved.To, L(saved.Changed)));
        using (var json = JsonDocument.Parse(File.ReadAllText(ModFile("changed.json"))))
            Assert.Equal(["from", "to", "at", "added", "removed", "changed", "same", "data", "background", "readingDropped", "tableUpdated"], json.RootElement.EnumerateObject().Select(p => p.Name));
        var status = Assert.Single(_store.LoadMods());
        Assert.Equal(("v1.1.0", "v1.0.0", Step.Decide, Attention.OnHold), (status.Version, status.PreviousVersion, status.Step, status.Attention));
        Assert.Equal("v1.1.0", mod.Version);

        // The new background list, and everything else in the folder as it was.
        Assert.Equal(["b_items", "bb_items", "c_items"], _store.LoadBackground("MyMod").Select(p => p.Where));
        Assert.Equal("[]", File.ReadAllText(ModFile("features.json")));
        Assert.Equal("{ \"lastId\": 0, \"faults\": [] }", File.ReadAllText(ModFile("faults.json")));
        Assert.Equal("[]", File.ReadAllText(ModFile("usage.json")));
        Assert.Equal("{ \"does\": \"x\" }", File.ReadAllText(ModFile("board.json")));
    }

    [Fact]
    public async Task Only_one_previous_is_kept_and_a_version_that_changed_nothing_says_so()
    {
        var mod = await _intake.AddAsync(V1());
        Assert.Contains("Only one earlier version is kept there.", Versions.Before(_store, mod));
        await _intake.NewVersionAsync(mod, V2());
        Assert.Contains("the copy of v1.0.0 that is there now is deleted", Versions.Before(_store, mod));

        // The same files again under a new version number: nothing changed, and previous now holds v1.1.0.
        var same = V2();
        File.WriteAllText(Path.Combine(same, "SubModule.xml"), File.ReadAllText(Path.Combine(same, "SubModule.xml")));
        Put(same, "Src/Spaced.cs", "class Spaced { int a; }");   // only laid out again
        var change = await _intake.NewVersionAsync(mod, same);

        Assert.Equal(("v1.1.0", "v1.1.0"), (change.From, change.To));
        Assert.False(change.Any);
        Assert.Equal(4, change.Same);
        Assert.Equal("class Changed { int b; }", File.ReadAllText(Path.Combine(_store.PreviousDir("MyMod"), "module", "Src", "Changed.cs")));
        Assert.False(File.Exists(Path.Combine(_store.PreviousDir("MyMod"), "module", "Src", "Gone.cs")));   // v1.0.0 is gone
        Assert.Equal("v1.1.0", mod.PreviousVersion);
    }

    [Fact]
    public async Task A_new_version_that_cannot_be_taken_in_leaves_the_old_one_in_place()
    {
        var mod = await _intake.AddAsync(V1());
        await _intake.NewVersionAsync(mod, V2());
        string[] Listing() => [.. Directory.EnumerateFileSystemEntries(_store.ModDir("MyMod"), "*", SearchOption.AllDirectories).Order()
            .Select(p => p + (File.Exists(p) ? " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))) : ""))];
        var before = Listing();

        // Another mod, nothing that is a mod, and a path that is not there: refused before anything moves.
        var other = Path.Combine(_dir, "other");
        Put(other, "SubModule.xml", "<Module><Name value=\"Other\"/><Id value=\"Other\"/><Version value=\"v9\"/><SubModules/></Module>");
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => _intake.NewVersionAsync(mod, other));
        Assert.Contains("That is Other, not My Mod (MyMod)", ex.Message);
        var empty = Directory.CreateDirectory(Path.Combine(_dir, "empty")).FullName;
        await Assert.ThrowsAsync<InvalidDataException>(() => _intake.NewVersionAsync(mod, empty));
        await Assert.ThrowsAsync<InvalidDataException>(() => _intake.NewVersionAsync(mod, Path.Combine(_dir, "nothing.zip")));
        Assert.Equal(before, Listing());

        // It fails part way: a file of the version in place is held open, so its folder cannot be moved. The
        // older previous, which was already moved aside by then, is put back.
        var v3 = Download("v3", "v1.2.0", ["c_items"], ("Src/Same.cs", "class Same { int more; }"));
        using (File.Open(Path.Combine(_store.ModuleDir("MyMod"), "Src", "Same.cs"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            ex = await Assert.ThrowsAsync<InvalidDataException>(() => _intake.NewVersionAsync(mod, v3));
            Assert.Contains("the old one is back in place", ex.Message);
        }
        Assert.Equal(before, Listing());
        Assert.Equal(("v1.1.0", "v1.0.0"), (mod.Version, mod.PreviousVersion));
        Assert.Equal("v1.1.0", Assert.Single(_store.LoadMods()).Version);

        // And once nothing holds it, the same download goes in.
        Assert.Equal("v1.2.0", (await _intake.NewVersionAsync(mod, v3)).To);
    }

    // ---- background ids ----

    private static BackgroundPart P(int n, string kind, string what, string where, string feature = "") => new("B" + n, kind, what, where, feature);

    [Fact]
    public void Old_background_parts_are_matched_to_new_ones_by_kind_what_and_where()
    {
        BackgroundPart[] old =
        [
            P(1, "Game event", "DailyTick", "A::OnDay"), P(2, "Game event", "DailyTick", "Gone::OnDay"), P(3, "Patch on the game", "Changes Hero.Gold", "P::Prefix"),
            P(4, "Saved data", "Keeps its own data in the save", "A::SyncData"), P(5, "Game rule", "Replaces X", "T", "Mod.One"), P(6, "Game rule", "Replaces X", "T", "Mod.Two"),
        ];
        BackgroundPart[] now =
        [
            P(1, "Battle code", "Runs inside battles and scenes", "New"), P(2, "Game event", "DailyTick", "A::OnDay"), P(3, "Game event", "WeeklyTick", "A::OnDay"),
            P(4, "Game rule", "Replaces X", "T", "Mod.Two"), P(5, "Game rule", "Replaces X", "T", "Mod.One"),
            P(6, "Patch on the game", "Changes Hero.Gold, which Coop changes too", "P::Prefix"), P(7, "Saved data", "Keeps its own data in the save", "A::SyncData"),
        ];
        var map = Versions.MatchParts(old, now);
        Assert.Equal(new Dictionary<string, string> { ["B1"] = "B2", ["B3"] = "B6", ["B4"] = "B7", ["B5"] = "B5", ["B6"] = "B4" }, map.OrderBy(p => p.Key).ToDictionary());
        Assert.False(map.ContainsKey("B2"));

        var gone = new List<string>();
        Assert.Equal(["B2", "B4-B7", "all"], Versions.Rewrite(["B1-B6", "all"], map, gone.Add));
        Assert.Equal(["B2"], gone);
        Assert.Equal(["B4", "B5"], Versions.Rewrite(["b6", "B5"], map));
        Assert.Empty(Versions.Rewrite(["B2"], map));
    }

    private const string Table = """
        {
          "summary": "s", "size": "small", "recommendation": "go", "why": "w", "permission": "MIT", "madeBy": "a field the Foundry does not know",
          "rows": [
            { "id": "R1", "what": "Daily gold", "pattern": "server-only", "where": "A::OnDay", "state": "gold", "fix": "gate", "test": "run",
              "covers": ["B1-B2"], "ours": "built", "oursNote": "Gate.cs", "weight": "major", "suites": ["mod/gold"], "handNote": "kept" },
            { "id": "R2", "what": "Loads items", "pattern": "safe", "where": "items", "covers": ["B3"], "fromReview": true },
            { "id": "R4", "what": "Bribe", "pattern": "player-action", "where": "B::Bribe", "state": "", "fix": "send", "test": "click", "covers": [] }
          ],
          "areas": {},
          "clear": [ { "parts": ["B1", "B3"], "why": "read" } ],
          "lastId": 6,
          "reading": [ { "file": "Src/Same.cs", "how": "read" }, { "file": "src\\changed.cs", "how": "read" }, { "file": "Src/Gone.cs", "how": "searched" } ]
        }
        """;

    [Fact]
    public async Task The_tables_covers_and_clear_follow_the_new_background_ids_and_nothing_else_in_it_changes()
    {
        var mod = await _intake.AddAsync(V1());   // B1 a_items, B2 b_items, B3 c_items
        File.WriteAllText(_store.AssessmentPath("MyMod"), Table);

        var change = await _intake.NewVersionAsync(mod, V2());   // B1 b_items, B2 bb_items, B3 c_items

        var table = JsonNode.Parse(File.ReadAllText(_store.AssessmentPath("MyMod")))!.AsObject();
        var rows = table["rows"]!.AsArray();
        Assert.Equal("[\"B1\"]", rows[0]!["covers"]!.ToJsonString());            // B1 has gone; B2 is B1 now
        Assert.Equal("[\"B3\"]", rows[1]!["covers"]!.ToJsonString());
        Assert.Equal("[]", rows[2]!["covers"]!.ToJsonString());
        Assert.Equal("[\"B3\"]", table["clear"]![0]!["parts"]!.ToJsonString());
        Assert.Equal("read", (string)table["clear"]![0]!["why"]!);
        // Fields the Foundry does not know, and everything set on a row, are still there.
        Assert.Equal("a field the Foundry does not know", (string)table["madeBy"]!);
        Assert.Equal(("kept", "built", "Gate.cs", "major", "[\"mod/gold\"]"),
            ((string)rows[0]!["handNote"]!, (string)rows[0]!["ours"]!, (string)rows[0]!["oursNote"]!, (string)rows[0]!["weight"]!, rows[0]!["suites"]!.ToJsonString()));
        Assert.Equal(6, (int)table["lastId"]!);
        // The reading entries of the changed and the removed file are gone: their new text has not been read.
        Assert.Equal("Src/Same.cs", (string)Assert.Single(table["reading"]!.AsArray())!["file"]!);

        Assert.Equal(2, change.ReadingDropped);
        Assert.Equal(2, change.Background.Matched);
        var dropped = Assert.Single(change.Background.Dropped);
        Assert.Equal(("B1", "a_items", true), (dropped.Id, dropped.Where, dropped.Cleared));
        Assert.Equal(["R1"], dropped.Rows);
        Assert.Equal(("B2", "bb_items"), (Assert.Single(change.Background.Added).Id, change.Background.Added[0].Where));
        Assert.Equal(["B2"], change.Background.Uncovered);
        Assert.False(change.TableUpdated);
        Assert.True(change.Pending);
        Assert.Equal(["B2"], Checklist.Unaccounted(_store.LoadBackground("MyMod"), _store.LoadAssessment("MyMod")!).Select(p => p.Id));
    }

    [Fact]
    public async Task While_the_table_was_never_updated_previous_stays_the_version_it_describes()
    {
        var mod = await _intake.AddAsync(V1());
        File.WriteAllText(_store.AssessmentPath("MyMod"), Table);
        await _intake.NewVersionAsync(mod, V2());
        Assert.Contains("The table has not been updated since v1.0.0", Versions.Before(_store, mod));

        var v3 = Download("v3", "v1.2.0", ["b_items", "c_items"], ("Src/Same.cs", "class Same { }"), ("Src/Spaced.cs", "class Spaced { int a; }"),
            ("Src/Changed.cs", "class Changed { int a; }"), ("Src/Third.cs", "class Third { }"), ("ModuleData/same.xml", "<Same/>"));
        var change = await _intake.NewVersionAsync(mod, v3);

        // Compared with v1.0.0, which the table describes: Changed.cs is as it was then, so it is not listed.
        Assert.Equal(("v1.0.0", "v1.2.0"), (change.From, change.To));
        Assert.Equal(("Src/Third.cs", "Src/Gone.cs", 3), (L(change.Added), L(change.Removed), change.Same));
        Assert.Empty(change.Changed);
        Assert.True(File.Exists(Path.Combine(_store.PreviousDir("MyMod"), "module", "Src", "Gone.cs")));
        Assert.Equal("v1.0.0", mod.PreviousVersion);
        Assert.Equal(["B1", "B2"], change.Background.Dropped.Select(p => p.Id));   // a_items from before, and bb_items now
        Assert.False(Directory.Exists(ModFile("previous.old")));

        // Once the table is updated, the next version replaces previous as usual.
        File.WriteAllText(_store.UpdatePath("MyMod"), "{ \"summary\": \"Nothing that matters.\" }");
        TableUpdates.Apply(_store, mod);
        Assert.True(_store.LoadChanged("MyMod")!.TableUpdated);
        Assert.Contains("The files of v1.2.0 move to `previous`", Versions.Before(_store, mod));
    }

    // ---- the update's merge ----

    private static JsonObject Json(string text) => JsonNode.Parse(text)!.AsObject();

    [Fact]
    public void An_update_adds_changes_and_drops_rows_by_id_and_keeps_what_it_does_not_name()
    {
        var table = Json(Table);
        var untouched = table["rows"]![1]!.ToJsonString();
        var outcome = TableUpdates.Merge(table, Json("""
            {
              "add": [ { "id": "R1", "what": "Ransom", "pattern": "player-action", "where": "C::Ransom", "state": "", "fix": "send", "test": "click", "weight": "Major", "covers": ["B2"], "fromReview": true },
                       { "what": "No fix", "pattern": "server-only", "where": "C::Tick", "test": "run" },
                       { "what": "Bribe", "pattern": "player-action", "where": "B::Bribe", "fix": "send", "test": "click" } ],
              "change": [ { "id": "r1", "where": "A::OnDayEnd", "fix": "", "covers": ["B1"], "id2": "ignored", "fromReview": true, "handNote": "not the update's to set" },
                          { "id": "R4", "pattern": "magic" },
                          { "id": "R4", "ours": "PARTLY", "oursNote": "half" },
                          { "id": "R9", "fix": "x" } ],
              "drop": [ { "id": "R2", "why": "removed" }, "R77", { "id": "R5" } ],
              "clear": [ { "parts": ["B9"], "why": "only draws" }, { "parts": ["B8"], "why": "" } ],
              "reading": [ { "file": "Src/Changed.cs", "how": "read" }, { "file": "src/same.cs", "how": "searched" } ],
              "size": "Medium", "why": "12 rows now",
              "summary": " The ransom screen is new. "
            }
            """));

        Assert.Equal(("R7", "R1, R4", "R2", 3), (L(outcome.Added), L(outcome.Changed), L(outcome.Dropped), outcome.UnknownIds));
        Assert.Equal(3, outcome.LeftOut.Count);
        Assert.Contains(outcome.LeftOut, l => l.Contains("No fix: no fix is given"));
        Assert.Contains(outcome.LeftOut, l => l.Contains("\"Bribe\" is in the table already"));
        Assert.Contains(outcome.LeftOut, l => l.StartsWith("R4: ") && l.Contains("magic"));
        Assert.Equal(("small", "medium", "The ransom screen is new."), (outcome.SizeFrom, outcome.SizeTo, outcome.Summary));

        var rows = table["rows"]!.AsArray();
        Assert.Equal(["R1", "R4", "R7"], rows.Select(r => (string)r!["id"]!));
        // The changed row keeps its id and every field the update did not give: ours, weight, suites, a field the
        // Foundry does not know, and its fix, which the update left empty.
        var r1 = rows[0]!;
        Assert.Equal(("A::OnDayEnd", "gate", "[\"B1\"]", "built", "Gate.cs", "major", "[\"mod/gold\"]", "kept"),
            ((string)r1["where"]!, (string)r1["fix"]!, r1["covers"]!.ToJsonString(), (string)r1["ours"]!, (string)r1["oursNote"]!, (string)r1["weight"]!, r1["suites"]!.ToJsonString(), (string)r1["handNote"]!));
        Assert.Null(r1["fromReview"]);   // never marked as the second pass's
        Assert.Null(r1["id2"]);
        Assert.Equal(("player-action", "partly", "half"), ((string)rows[1]!["pattern"]!, (string)rows[1]!["ours"]!, (string)rows[1]!["oursNote"]!));
        // The new row has an id above every id ever given, not the one the chat wrote, and is not the second pass's.
        Assert.Equal(("Ransom", "major", false), ((string)rows[2]!["what"]!, (string)rows[2]!["weight"]!, (bool)rows[2]!["fromReview"]!));
        Assert.Equal(7, (int)table["lastId"]!);

        Assert.Equal("a field the Foundry does not know", (string)table["madeBy"]!);
        Assert.Equal(("medium", "12 rows now"), ((string)table["size"]!, (string)table["why"]!));
        Assert.Equal(2, table["clear"]!.AsArray().Count);
        Assert.Equal("[\"B9\"]", table["clear"]![1]!["parts"]!.ToJsonString());
        // The reading goes up only: Same.cs stays read, and Changed.cs, which the table already had as read, stays.
        var reading = table["reading"]!.Deserialize<List<ReadEntry>>(FoundryStore.Json)!;
        Assert.All(reading.Where(e => e.File is "Src/Same.cs" or "src\\changed.cs"), e => Assert.Equal("read", e.How));

        // A row the update did not name is byte for byte what it was (R2 was dropped, so look at a fresh table).
        var again = Json(Table);
        TableUpdates.Merge(again, Json("{ \"change\": [ { \"id\": \"R4\", \"ours\": \"none\" } ] }"));
        Assert.Equal(untouched, again["rows"]![1]!.ToJsonString());
        Assert.Equal(Json(Table)["rows"]![0]!.ToJsonString(), again["rows"]![0]!.ToJsonString());
    }

    [Fact]
    public void A_change_needs_no_pattern_and_none_takes_ours_off()
    {
        var table = Json(Table);
        var outcome = TableUpdates.Merge(table, Json("""{ "change": [ { "id": "R1", "what": "Daily gold for every clan", "ours": "none" }, { "id": "R2", "weight": "heavy" } ] }"""));
        Assert.Equal(["R1"], outcome.Changed);
        Assert.Contains("heavy", Assert.Single(outcome.LeftOut));
        var r1 = table["rows"]![0]!;
        Assert.Equal(("Daily gold for every clan", "server-only", "", ""), ((string)r1["what"]!, (string)r1["pattern"]!, (string)r1["ours"]!, (string)r1["oursNote"]!));
        Assert.Empty(TableUpdates.Merge(table, Json("{ }")).Changed);
        Assert.Throws<InvalidDataException>(() => TableUpdates.Merge(Json("{ }"), Json("{ }")));
    }

    [Fact]
    public async Task Applying_an_update_takes_dropped_rows_out_of_the_features_keeps_a_log_and_leaves_the_mods_step_alone()
    {
        var mod = await _intake.AddAsync(V1());
        File.WriteAllText(_store.AssessmentPath("MyMod"), Table);
        await _intake.NewVersionAsync(mod, V2());
        (mod.Step, mod.Attention) = (Step.Decide, Attention.Approved);
        _store.Save(mod);
        var status = File.ReadAllText(ModFile("status.json"));
        _store.SaveFeatures("MyMod",
        [
            new() { Label = "Gold each day", Rows = ["R1"], State = Feature.Working, Note = "seen" },
            new() { Label = "Items", Rows = ["R2"], State = Feature.InProgress },
            new() { Label = "Bribes", Rows = ["R4"] },
        ]);

        await Assert.ThrowsAsync<InvalidDataException>(() => Task.Run(() => TableUpdates.Apply(_store, mod)));   // no update.json
        File.WriteAllText(_store.UpdatePath("MyMod"), """
            { "add": [ { "what": "Ransom", "pattern": "player-action", "where": "C::Ransom", "fix": "send", "test": "click" },
                       { "what": "A label", "pattern": "safe", "where": "C::Label" } ],
              "change": [ { "id": "R1", "state": "gold of every clan" } ],
              "drop": [ { "id": "R2", "why": "the items were removed" }, { "id": "R40" } ],
              "summary": "Ransoms are new and the items are gone." }
            """);
        var entry = TableUpdates.Apply(_store, mod);

        Assert.Equal("Updated from v1.0.0 to v1.1.0: 2 rows added, 1 changed, 1 dropped. Features changed: Gold each day, Items. Left with no rows: Items. "
            + "1 new row is in no feature yet: write the board text again to place it. 1 line named a row the table does not have.", entry.Text());
        Assert.Equal("Ransoms are new and the items are gone.", entry.Summary);

        // The feature that lost its only row is kept, with its state; the others are as they were.
        var features = _store.LoadFeatures("MyMod");
        Assert.Equal([("Gold each day", "R1", Feature.Working, "seen"), ("Items", "", Feature.InProgress, ""), ("Bribes", "R4", Feature.NotStarted, "")],
            features.Select(f => (f.Label, string.Join(",", f.Rows), f.State, f.Note)));

        var table = _store.LoadAssessment("MyMod")!;
        Assert.Equal(["R1", "R4", "R7", "R8"], table.Rows.Select(r => r.Id));
        Assert.Equal(8, table.LastId);
        Assert.All(table.Rows, r => Assert.False(r.FromReview));
        Assert.Contains("madeBy", File.ReadAllText(_store.AssessmentPath("MyMod")));

        // The mod's step, its attention and everything else in status.json are as they were.
        Assert.Equal(status, File.ReadAllText(ModFile("status.json")));
        Assert.True(_store.LoadChanged("MyMod")!.TableUpdated);

        // The log is kept newest first.
        File.WriteAllText(_store.UpdatePath("MyMod"), "{ \"drop\": [\"R8\"], \"summary\": \"The label went.\" }");
        TableUpdates.Apply(_store, mod);
        var log = _store.LoadUpdateLog("MyMod");
        Assert.Equal(["The label went.", "Ransoms are new and the items are gone."], log.Select(e => e.Summary));
        Assert.Equal("Updated from v1.0.0 to v1.1.0: 0 rows added, 0 changed, 1 dropped.", log[0].Text());
        Assert.Equal(["R7", "R8"], log[1].Added);
    }

    // ---- the request ----

    [Fact]
    public void An_update_is_a_side_job_that_leaves_the_mods_step_alone()
    {
        Assert.True(RequestKind.KeepsStep(RequestKind.Update));
        Assert.Equal("Update the table", UsageLog.KindName(RequestKind.Update));
    }

    [Fact]
    public async Task The_update_instructions_name_the_versions_the_changed_files_and_what_to_write()
    {
        var mod = await _intake.AddAsync(V1());
        File.WriteAllText(_store.AssessmentPath("MyMod"), Table);
        var change = await _intake.NewVersionAsync(mod, V2());
        var uncovered = Checklist.Unaccounted(_store.LoadBackground("MyMod"), _store.LoadAssessment("MyMod")!);
        var text = Instructions.Update(_store, mod, change, uncovered).Replace("{REQUEST}", "r1");

        Assert.Contains("This mod was mapped at version v1.0.0. Version v1.1.0 has now been taken in.", text);
        Assert.Contains("Source files changed (1): \n\n- Src/Changed.cs", text);
        Assert.Contains("Source files added (1): \n\n- Src/New.cs", text);
        Assert.Contains("Source files removed (1): \n\n- Src/Gone.cs", text);
        Assert.Contains("- ModuleData/items.xml", text);
        Assert.Contains("2 source files did not change.", text);
        Assert.Contains($"The new version's source: `{_store.ModuleDir("MyMod")}`", text);
        Assert.Contains($"The version before: `{_store.PreviousDir("MyMod")}`", text);
        Assert.Contains($"Its source is `{Path.Combine(_store.PreviousDir("MyMod"), "module")}`", text);
        Assert.Contains($"The table: `{_store.AssessmentPath("MyMod")}`", text);
        Assert.Contains(_store.ChangedPath("MyMod"), text);
        Assert.Contains($"Write `{_store.UpdatePath("MyMod")}`", text);
        Assert.Contains("`B1` Data file: Loads Items (a_items), covered by R1", text);        // gone, with its old id
        Assert.Contains("`B2` Data file: Loads Items (bb_items), new in this version", text);   // uncovered, with its new id
        Assert.Contains("Don't map the mod again.", text);
        Assert.Contains("Don't read or re-map the unchanged files otherwise.", text);
        Assert.Contains("use `unknown` whenever you are not\n  sure", text.Replace("\r\n", "\n"));
        Assert.Contains("Never run the mod's files.", text);
        foreach (var field in new[] { "\"add\"", "\"change\"", "\"drop\"", "\"reading\"", "\"summary\"" }) Assert.Contains(field, text);
        // The same ending as every other request.
        Assert.Contains("CLAUDE_CODE_SESSION_ID", text);
        Assert.Contains(Path.Combine(_store.Root, "requests", "done", "r1.json"), text);
        Assert.DoesNotContain("Our own module", text);

        // Our own module is named as it is for a map, and long lists are cut and point at the file.
        var ours = Path.Combine(_dir, "ours");
        mod.OursFolder = Directory.CreateDirectory(ours).FullName;
        change.Changed = [.. Enumerable.Range(1, Instructions.UpdateListMax + 5).Select(i => $"Src/File{i}.cs")];
        text = Instructions.Update(_store, mod, change, uncovered);
        Assert.Contains($"Its source is in `{ours}`.", text);
        Assert.Contains($"- Src/File{Instructions.UpdateListMax}.cs", text);
        Assert.DoesNotContain($"- Src/File{Instructions.UpdateListMax + 1}.cs", text);
        Assert.Contains($"…and 5 more: the whole list is in `{_store.ChangedPath("MyMod")}`.", text);
    }
}
