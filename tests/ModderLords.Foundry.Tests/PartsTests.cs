using System.Text.Json;

namespace ModderLords.Foundry.Tests;

/// <summary>A big mod's cut into parts: counting lines, the cut itself, parts.json, the instructions that name the
/// parts, and the progress lines the Summary tab reads.</summary>
public sealed class PartsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("foundry").FullName;
    private readonly FoundryStore _store;
    public PartsTests()
    {
        _store = new(Path.Combine(_dir, "data"));
        Directory.CreateDirectory(_store.ModDir("M"));
    }
    public void Dispose() => Directory.Delete(_dir, true);

    private static ModStatus Mod(string version = "v1") => new() { Id = "M", Name = "M", Version = version };
    private static string Lf(string text) => text.Replace("\r\n", "\n");
    private static SourceLines F(string path, int lines, string ns = "Mod") => new(path, lines, ns, [Path.GetFileNameWithoutExtension(path)]);

    /// <summary>Writes a source file of that many lines under the mod's <c>code</c> or <c>module</c> folder.</summary>
    private void Put(string path, int lines, string ns = "Mod", string folder = "code")
    {
        var full = Path.Combine(_store.ModDir("M"), folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var head = ns.Length > 0 ? $"namespace {ns};\npublic class {Path.GetFileNameWithoutExtension(path)} {{ }}\n" : "// nothing\n// here\n";
        File.WriteAllText(full, head + string.Concat(Enumerable.Repeat("//\n", lines - 2)));
    }

    /// <summary>A mod over the threshold: 8 namespaces of 5 files, 2,000 lines each, 80,000 in all.</summary>
    private void PutBig()
    {
        foreach (var ns in new[] { "Court", "Council", "Feudal", "Treaty", "War", "Marriage", "Faction", "Title" })
            for (var i = 1; i <= 5; i++) Put($"Mod/{ns}/{ns}Thing{i}.cs", 2000, "Mod." + ns);
    }

    /// <summary>A made-up mod of 100,000 lines: one flat namespace of 60 name families, and some small ones.</summary>
    private static List<SourceLines> Made()
    {
        var files = new List<SourceLines>();
        string[] words = ["Court", "Council", "Feudal", "Treaty", "War", "Marriage", "Faction", "Title", "Claim", "Crown", "Regency", "Vassal"];
        for (var w = 0; w < words.Length; w++)
            for (var i = 0; i < 5; i++)
            {
                files.Add(F($"Mod/Mod.Behaviors/{words[w]}Thing{i}Behavior.cs", 900 + 37 * w + 11 * i, "Mod.Behaviors"));
                files.Add(F($"Mod/Mod.UI/{words[w]}Thing{i}VM.cs", 150 + i, "Mod.UI"));
                files.Add(F($"Mod/Mod.Patches/{words[w]}Thing{i}Patch.cs", 40, "Mod.Patches"));
            }
        for (var i = 0; i < 40; i++) files.Add(F($"Mod/Mod.Util/Tool{i:00}.cs", 300 + i, "Mod.Util"));
        for (var i = 0; i < 12; i++) files.Add(F($"Mod/Mod.Data/Table{i:00}.cs", 1500, "Mod.Data"));
        return files;
    }

    // ---- lines ----

    [Theory]
    [InlineData("", 0)]
    [InlineData("a", 1)]
    [InlineData("a\n", 1)]
    [InlineData("a\nb", 2)]
    [InlineData("a\r\nb\r\n", 2)]
    [InlineData("\n\n\n", 3)]
    public void Lines_are_counted_as_an_editor_shows_them(string text, int lines) => Assert.Equal(lines, Parts.CountLines(text));

    [Fact]
    public void The_lines_counted_are_those_of_the_files_reading_counts()
    {
        Put("Mod/A.cs", 30);
        Put("Mod/Sub/B.cs", 70, "Mod.Sub");
        Put("Mod/obj/Generated.cs", 500);
        Put("Mod/bin/Copy.cs", 500);
        File.WriteAllText(Path.Combine(_store.CodeDir("M"), "Mod", "notes.txt"), "x\ny\n");

        var files = Parts.Measure(Reading.SourceDir(_store, "M"));

        Assert.Equal(Reading.Files(Reading.SourceDir(_store, "M")).Select(f => f.Path).Order(), files.Select(f => f.Path).Order());
        Assert.Equal(100, files.Sum(f => f.Lines));
        Assert.Equal("Mod.Sub", files.Single(f => f.Path == "Mod/Sub/B.cs").Namespace);
        Assert.Contains("B", files.Single(f => f.Path == "Mod/Sub/B.cs").Types);
        Assert.Equal(30, Parts.Lines(_store.CodeDir("M"), ["Mod/A.cs", "Mod/Gone.cs"]));
    }

    [Fact]
    public void A_mod_that_came_with_source_is_counted_from_module()
    {
        Put("Src/Main.cs", 40, folder: "module");
        Put("Src/obj/Gen.cs", 400, folder: "module");
        Assert.Equal(40, Parts.Measure(Reading.SourceDir(_store, "M")).Sum(f => f.Lines));
    }

    // ---- the cut ----

    [Fact]
    public void The_same_files_give_the_same_parts_in_any_order()
    {
        var files = Made();
        var first = JsonSerializer.Serialize(Parts.Cut(files, []));
        var shuffled = files.ToArray();
        new Random(7).Shuffle(shuffled);

        Assert.Equal(first, JsonSerializer.Serialize(Parts.Cut(shuffled, [])));
        Assert.Equal(first, JsonSerializer.Serialize(Parts.Cut([.. files.AsEnumerable().Reverse()], [])));
    }

    [Fact]
    public void Every_file_is_in_exactly_one_part_and_the_lines_add_up()
    {
        var files = Made();
        var (parts, _) = Parts.Cut(files, []);

        Assert.Equal(files.Select(f => f.Path).Order(), parts.SelectMany(p => p.Files).Order());
        Assert.Equal(files.Sum(f => f.Lines), parts.Sum(p => p.Lines));
        Assert.All(parts, p => Assert.Equal(p.Lines, files.Where(f => p.Files.Contains(f.Path)).Sum(f => f.Lines)));
        Assert.Equal(Enumerable.Range(1, parts.Count).Select(i => "P" + i), parts.Select(p => p.Id));
        Assert.Equal(parts.Count, parts.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(parts, p => Assert.DoesNotContain(':', p.Name));   // a progress line puts a colon after the name
    }

    [Fact]
    public void Parts_are_near_the_target_and_none_is_over_the_limit()
    {
        var files = Made();
        var (parts, _) = Parts.Cut(files, []);

        Assert.InRange(parts.Count, 4, 7);   // 100,000 lines at 20,000
        Assert.All(parts, p => Assert.InRange(p.Lines, Parts.Target / 4, Parts.Limit(Parts.Target)));
        // A smaller target gives more parts, under the same rule.
        var small = Parts.Cut(files, [], 5000).Parts;
        Assert.True(small.Count > parts.Count);
        Assert.All(small, p => Assert.True(p.Lines <= Parts.Limit(5000), $"{p.Name}: {p.Lines}"));
    }

    [Fact]
    public void A_file_bigger_than_the_target_is_a_part_of_its_own()
    {
        var files = Made();
        files.Add(F("Mod/Mod.Behaviors/Everything.cs", 31_000, "Mod.Behaviors"));

        var parts = Parts.Cut(files, []).Parts;

        var big = parts.Single(p => p.Files.Contains("Mod/Mod.Behaviors/Everything.cs"));
        Assert.Equal(["Mod/Mod.Behaviors/Everything.cs"], big.Files);
        Assert.All(parts.Where(p => p != big), p => Assert.True(p.Lines <= Parts.Limit(Parts.Target)));
    }

    [Fact]
    public void A_file_and_its_siblings_stay_together_across_namespaces()
    {
        var parts = Parts.Cut(Made(), []).Parts;

        foreach (var stem in new[] { "CourtThing0", "WarThing3", "VassalThing4" })
        {
            var home = parts.Single(p => p.Files.Contains($"Mod/Mod.Behaviors/{stem}Behavior.cs"));
            Assert.Contains($"Mod/Mod.UI/{stem}VM.cs", home.Files);
            Assert.Contains($"Mod/Mod.Patches/{stem}Patch.cs", home.Files);
        }
    }

    [Theory]
    [InlineData("Campaign/RansomBehavior.cs", "Ransom")]
    [InlineData("UI/RansomVM.cs", "Ransom")]
    [InlineData("UI/RansomViewModelMixin.cs", "Ransom")]
    [InlineData("Patches/RansomPatch.cs", "Ransom")]
    [InlineData("Ransom.Offers.cs", "Ransom")]
    [InlineData("Ransom.cs", "Ransom")]
    [InlineData("Preview.cs", "Preview")]   // not "Pre" and a View
    [InlineData("Patch.cs", "Patch")]
    [InlineData("RansomOfferHelper.cs", "RansomOffer")]
    public void A_stem_is_the_name_without_its_role(string path, string stem) => Assert.Equal(stem, Parts.Stem(path));

    [Fact]
    public void A_namespace_too_big_is_cut_by_its_folders_and_a_folder_too_big_by_leading_words()
    {
        var files = new List<SourceLines>();
        // One namespace over several folders: cut by folder.
        foreach (var folder in new[] { "Terrain", "Tactics", "Orders", "Voices" })
            for (var i = 0; i < 10; i++) files.Add(F($"Ai/{folder}/{folder}File{i}.cs", 1800, "Ai"));
        // One namespace in one folder: cut by the leading word of the names.
        foreach (var word in new[] { "Court", "Feudal", "Treaty" })
            for (var i = 0; i < 10; i++) files.Add(F($"Flat/{word}Thing{i}.cs", 1800, "Flat"));

        var parts = Parts.Cut(files, []).Parts;

        Assert.Equal(7, parts.Count);
        foreach (var folder in new[] { "Terrain", "Tactics", "Orders", "Voices" })
            Assert.Equal($"{folder} (Ai)", parts.Single(p => p.Files.Contains($"Ai/{folder}/{folder}File0.cs")).Name);
        foreach (var word in new[] { "Court", "Feudal", "Treaty" })
        {
            var part = parts.Single(p => p.Files.Contains($"Flat/{word}Thing0.cs"));
            Assert.Equal(word, part.Name);
            Assert.All(part.Files, f => Assert.StartsWith($"Flat/{word}", f));
        }
    }

    [Fact]
    public void Small_namespaces_are_joined_and_named_by_the_biggest()
    {
        var files = new List<SourceLines>();
        for (var i = 0; i < 30; i++) files.Add(F($"Mod.Court/C{i}.cs", 300, "Mod.Court"));       //  9,000
        for (var i = 0; i < 20; i++) files.Add(F($"Mod.Council/K{i}.cs", 300, "Mod.Council"));   //  6,000
        for (var i = 0; i < 10; i++) files.Add(F($"Mod.CivilWar/W{i}.cs", 300, "Mod.CivilWar")); //  3,000

        var part = Assert.Single(Parts.Cut(files, []).Parts);

        Assert.Equal("Court, council and civil war", part.Name);
        Assert.Equal(18_000, part.Lines);
    }

    [Fact]
    public void A_file_with_no_namespace_line_goes_with_its_folder()
    {
        var files = Made();
        files.Add(new("Mod/Mod.Data/Loose.cs", 10, "", []));

        var parts = Parts.Cut(files, []).Parts;

        Assert.Same(parts.Single(p => p.Files.Contains("Mod/Mod.Data/Table00.cs")), parts.Single(p => p.Files.Contains("Mod/Mod.Data/Loose.cs")));
    }

    [Fact]
    public void Background_parts_go_to_the_part_that_holds_their_file_and_the_rest_are_shared()
    {
        var files = Made();
        files.Add(new("Mod/Mod.Util/Odd.cs", 20, "Mod.Util", ["Odd", "HiddenInOdd"]));
        BackgroundPart[] background =
        [
            new("B1", "Data file", "Loads Items", "items"),
            new("B2", "Game event", "DailyTickEvent", "CourtThing0Behavior::OnDay", "Mod.Behaviors"),
            new("B3", "Patch on the game", "Changes Hero.Gold", "WarThing3Patch::Prefix", "Mod.Patches"),
            new("B4", "Saved data", "Keeps its own data in the save", "Table05+Nested::SyncData", "Mod.Data"),
            new("B5", "Start-up", "Runs when a campaign starts", "HiddenInOdd::OnGameStart", "Mod.Util"),
            new("B6", "Other mod", "Requires Harmony", "SubModule.xml"),
            new("B7", "Server files", "Has unpacked assets", "Assets"),
            new("B8", "Game event", "TickEvent", "NobodyHasThis::Tick", "Mod.Behaviors"),
        ];

        var (parts, shared) = Parts.Cut(files, background);

        Assert.Equal(["B1", "B6", "B7", "B8"], shared);
        string In(string id) => parts.Single(p => p.Background.Contains(id)).Id;
        string Of(string file) => parts.Single(p => p.Files.Contains(file)).Id;
        Assert.Equal(Of("Mod/Mod.Behaviors/CourtThing0Behavior.cs"), In("B2"));
        Assert.Equal(Of("Mod/Mod.Patches/WarThing3Patch.cs"), In("B3"));
        Assert.Equal(Of("Mod/Mod.Data/Table05.cs"), In("B4"));
        Assert.Equal(Of("Mod/Mod.Util/Odd.cs"), In("B5"));   // found by the type the file declares
        Assert.Equal(background.Length, shared.Count + parts.Sum(p => p.Background.Count));
    }

    // ---- parts.json ----

    [Fact]
    public void A_mod_under_the_threshold_gets_no_file_and_one_over_it_does()
    {
        Put("Mod/A.cs", 500);
        Put("Mod/B.cs", 500);

        Assert.Null(Parts.Refresh(_store, Mod()));
        Assert.False(File.Exists(_store.PartsPath("M")));
        Assert.Null(Parts.Refresh(_store, Mod(), threshold: 1000));   // exactly at the threshold is not over it

        var cut = Parts.Refresh(_store, Mod(), threshold: 999, target: 600)!;
        Assert.Equal(1000, cut.Lines);
        Assert.Equal(600, cut.Target);
        Assert.Equal("v1", cut.Version);
        Assert.Equal(2, cut.Parts.Count);
        using var json = JsonDocument.Parse(File.ReadAllText(_store.PartsPath("M")));
        foreach (var name in new[] { "lines", "target", "made", "version", "parts", "shared" }) Assert.True(json.RootElement.TryGetProperty(name, out _), name);
        var part = json.RootElement.GetProperty("parts")[0];
        foreach (var name in new[] { "id", "name", "lines", "files", "background" }) Assert.True(part.TryGetProperty(name, out _), name);

        // It shrank: the file goes.
        Assert.Null(Parts.Refresh(_store, Mod()));
        Assert.False(File.Exists(_store.PartsPath("M")));
        Assert.Equal(60_000, Parts.Threshold);
    }

    [Fact]
    public void The_file_is_kept_while_the_source_is_the_same_and_written_again_when_it_changes()
    {
        PutBig();
        _store.SaveBackground("M", [new("B1", "Game event", "DailyTickEvent", "CourtThing1::OnDay", "Mod.Court")]);
        var first = Parts.Ensure(_store, Mod())!;
        Assert.Equal(80_000, first.Lines);
        Assert.Equal(40, first.Parts.Sum(p => p.Files.Count));
        Assert.Single(first.Parts.SelectMany(p => p.Background));

        Assert.Equal(first.Made, Parts.Ensure(_store, Mod())!.Made);   // nothing changed: not written again

        Put("Mod/Court/CourtThing6.cs", 2000, "Mod.Court");            // a file more
        var second = Parts.Ensure(_store, Mod())!;
        Assert.NotEqual(first.Made, second.Made);
        Assert.Equal(82_000, second.Lines);
        Assert.Contains("Mod/Court/CourtThing6.cs", second.Parts.SelectMany(p => p.Files));

        var third = Parts.Ensure(_store, Mod("v2"))!;                  // another version of the mod
        Assert.NotEqual(second.Made, third.Made);
        Assert.Equal("v2", third.Version);

        File.WriteAllText(_store.PartsPath("M"), "{ not json");        // a broken file is the app's own: made again
        Assert.Equal(82_000, Parts.Ensure(_store, Mod("v2"))!.Lines);

        var before = Parts.Ensure(_store, Mod("v2"))!.Made;
        Assert.NotEqual(before, Parts.Refresh(_store, Mod("v2"))!.Made);   // before a map it is always written again
    }

    [Fact]
    public void A_new_background_list_makes_the_file_again()
    {
        PutBig();
        var first = Parts.Ensure(_store, Mod())!;
        Assert.Empty(first.Parts.SelectMany(p => p.Background));

        _store.SaveBackground("M", [new("B1", "Game event", "DailyTickEvent", "WarThing2::OnDay", "Mod.War")]);
        File.SetLastWriteTimeUtc(_store.BackgroundPath("M"), DateTime.UtcNow.AddSeconds(5));

        Assert.Equal(["B1"], Parts.Ensure(_store, Mod())!.Parts.SelectMany(p => p.Background));
    }

    // ---- instructions ----

    [Fact]
    public void A_big_mods_map_names_the_parts_the_progress_line_and_the_file()
    {
        PutBig();
        _store.SaveBackground("M", [new("B1", "Data file", "Loads Items", "items"), new("B2", "Game event", "DailyTickEvent", "CourtThing1::OnDay", "Mod.Court")]);
        var cut = Parts.Refresh(_store, Mod())!;

        var text = Instructions.Map(_store, Mod());

        Assert.Contains("## A big mod: map it in parts", text);
        Assert.Contains("80,000 lines of source", text);
        Assert.Contains($"`{_store.PartsPath("M")}`", text);
        for (var i = 0; i < cut.Parts.Count; i++)
            Assert.Contains($"- Part {i + 1} of {cut.Parts.Count}, `{cut.Parts[i].Id}`, {cut.Parts[i].Name}: {Parts.Number(cut.Parts[i].Lines)} lines in {cut.Parts[i].Files.Count} files", text);
        Assert.Contains($"Part 3 of {cut.Parts.Count}, {cut.Parts[2].Name}: done, 41 rows", text);
        Assert.Contains("runs on the same model as you", text);
        Assert.Contains("Anything it saw that belongs to another part", text);
        Assert.Contains("They are B1.", text);                          // the shared background parts stay with the chat
        Assert.DoesNotContain("CourtThing1.cs", text);                  // the files are in parts.json, not in the instructions
        // The progress lines the instructions show are lines the app reads.
        var states = Parts.States([$"Part 3 of {cut.Parts.Count}, {cut.Parts[2].Name}: done, 41 rows"], cut.Parts);
        Assert.Equal("done, 41 rows", states[2].State);
    }

    [Fact]
    public void The_parts_section_is_all_that_a_big_mods_map_adds()
    {
        PutBig();
        Parts.Refresh(_store, Mod());
        var with = Lf(Instructions.Map(_store, Mod()));
        File.Delete(_store.PartsPath("M"));
        var without = Lf(Instructions.Map(_store, Mod()));

        var start = with.IndexOf("\n\n## A big mod: map it in parts", StringComparison.Ordinal);
        var end = with.IndexOf("\n\n## What you read", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        Assert.Equal(without, with[..start] + with[end..]);
    }

    [Fact]
    public void A_small_mods_instructions_say_nothing_of_parts()
    {
        Put("Mod/A.cs", 500);
        Put("Mod/B.cs", 500);
        var before = (Map: Instructions.Map(_store, Mod()), Review: Instructions.Review(_store, Mod(), [], []));

        Assert.Null(Parts.Ensure(_store, Mod()));   // what the app does before a request

        Assert.Equal(before.Map, Instructions.Map(_store, Mod()));
        Assert.Equal(before.Review, Instructions.Review(_store, Mod(), [], []));
        var change = new VersionChange { From = "v1", To = "v2", Changed = ["Mod/A.cs"], Added = ["Mod/B.cs"] };
        foreach (var text in new[] { before.Map, before.Review, Instructions.Update(_store, Mod(), change, []) })
        {
            Assert.DoesNotContain("parts.json", text);
            Assert.DoesNotContain("A big mod:", text);
            Assert.DoesNotContain("Part 1 of", text);
        }
        // A parts.json with no parts in it, or one that cannot be read, changes nothing either.
        _store.SaveParts("M", new() { Lines = 1000, Target = Parts.Target });
        Assert.Equal(before.Map, Instructions.Map(_store, Mod()));
        File.WriteAllText(_store.PartsPath("M"), "{ not json");
        Assert.Equal(before.Map, Instructions.Map(_store, Mod()));
        Assert.Equal(before.Review, Instructions.Review(_store, Mod(), [], []));
    }

    [Fact]
    public void A_big_mods_second_pass_is_told_of_the_cut_and_may_make_its_own()
    {
        PutBig();
        var cut = Parts.Refresh(_store, Mod())!;

        var text = Instructions.Review(_store, Mod(), [], []);

        Assert.Contains("### A big mod: the cut into parts", text);
        Assert.Contains($"`{_store.PartsPath("M")}`", text);
        Assert.Contains("You may use the same\ncut, or make your own.", Lf(text));
        Assert.Contains("Being independent", text);
        Assert.Contains($"- Part 1 of {cut.Parts.Count}, `P1`, {cut.Parts[0].Name}", text);
        Assert.Contains("These are the largest files it did not report as read", text);   // 5a's list is still there
        Assert.True(text.IndexOf("### What was read", StringComparison.Ordinal) < text.IndexOf("### A big mod", StringComparison.Ordinal));
    }

    [Fact]
    public void An_update_names_the_parts_only_when_the_changed_files_are_over_the_threshold()
    {
        PutBig();
        Parts.Refresh(_store, Mod());
        var all = Parts.Measure(Reading.SourceDir(_store, "M")).Select(f => f.Path).ToList();

        var few = Instructions.Update(_store, Mod(), new() { From = "v1", To = "v2", Changed = [.. all.Take(10)], Added = [.. all.Skip(10).Take(5)] }, []);   // 30,000 lines
        Assert.DoesNotContain("parts.json", few);
        Assert.DoesNotContain("A big update", few);

        var many = Lf(Instructions.Update(_store, Mod(), new() { From = "v1", To = "v2", Changed = [.. all.Take(25)], Added = [.. all.Skip(25).Take(10)] }, []));  // 70,000 lines
        Assert.Contains("## A big update: read it in parts", many);
        Assert.Contains("The changed and added files hold 70,000 lines", many);
        Assert.Contains($"`{_store.PartsPath("M")}`", many);

        // Without the section the two are the same request.
        var start = many.IndexOf("\n\n## A big update", StringComparison.Ordinal);
        var end = many.IndexOf("\n\n## Usage", StringComparison.Ordinal);
        File.Delete(_store.PartsPath("M"));
        Assert.Equal(Lf(Instructions.Update(_store, Mod(), new() { From = "v1", To = "v2", Changed = [.. all.Take(25)], Added = [.. all.Skip(25).Take(10)] }, [])), many[..start] + many[end..]);
    }

    // ---- progress lines ----

    [Fact]
    public void Progress_lines_give_each_part_its_latest_state()
    {
        List<ModPart> parts = [new() { Id = "P1", Name = "Court and council" }, new() { Id = "P2", Name = "Feudal (claim to title)" }, new() { Id = "P3", Name = "Patches" }, new() { Id = "P4", Name = "UI" }];
        string[] lines =
        [
            "Reading the mod's description",
            "Part 1 of 4, Court and council: started",
            "Part 2 of 4, Feudal (claim to title): started",
            "",
            "part 3 of 4 - Patches - started",
            "Part 1 of 4, Court and council: done, 41 rows",
            "Part 2 of 4: halfway, 300 of 600 files",
            "Part 9 of 4, Nothing: done",
            "Part two of four: done",
            "Partition code looks odd",
            "  Part 3 of 9, the patches: failed: ran out of room",
            "Merging the tables",
        ];

        var states = Parts.States(lines, parts);

        Assert.Equal([1, 2, 3, 4], states.Select(s => s.Number));
        Assert.Equal("done, 41 rows", states[0].State);
        Assert.Equal("halfway, 300 of 600 files", states[1].State);
        Assert.Equal("failed: ran out of room", states[2].State);   // another name and another total are let through
        Assert.Equal("", states[3].State);                          // never named
        Assert.Equal("started", Parts.States(["Part 4 of 4, UI"], parts)[3].State);
        Assert.All(Parts.States(null, parts), s => Assert.Equal("", s.State));
        Assert.Empty(Parts.States(lines, []));
    }

    [Fact]
    public void The_progress_file_is_read_whole_for_the_parts_and_by_its_last_line_as_before()
    {
        var requests = new Requests(_store);
        requests.Prepare();
        Assert.Empty(requests.ProgressLines("r1"));
        File.WriteAllLines(Path.Combine(_store.Root, "requests", "progress", "r1.txt"), ["Part 1 of 2, A: started", "Part 1 of 2, A: done, 3 rows", ""]);

        Assert.Equal(3, requests.ProgressLines("r1").Count);
        Assert.Equal("Part 1 of 2, A: done, 3 rows", requests.LastProgress("r1"));
    }

    [Fact]
    public void The_line_for_the_summary_tab()
    {
        var cut = new PartsFile { Lines = 190_000, Parts = [.. Enumerable.Range(1, 9).Select(i => new ModPart { Id = "P" + i })] };
        Assert.Equal("190,000 lines in 9 parts", Parts.Line(cut));
    }
}
