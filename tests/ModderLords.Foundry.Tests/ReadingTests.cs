using System.Text.Json;

namespace ModderLords.Foundry.Tests;

/// <summary>What a chat says it read of a mod's source: which files the app counts, how the report is counted
/// against them, how a second pass's list is merged, and the instructions that ask for it.</summary>
public sealed class ReadingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("foundry").FullName;
    private readonly FoundryStore _store;
    public ReadingTests()
    {
        _store = new(Path.Combine(_dir, "data"));
        Directory.CreateDirectory(_store.ModDir("M"));
    }
    public void Dispose() => Directory.Delete(_dir, true);

    private static ModStatus Mod() => new() { Id = "M", Name = "M", Version = "v1" };
    private static ReadEntry E(string file, string how) => new() { File = file, How = how };

    /// <summary>Writes a file of the given size under the mod's <c>code</c> or <c>module</c> folder.</summary>
    private void Put(string folder, string path, int bytes = 10)
    {
        var full = Path.Combine(_store.ModDir("M"), folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, new byte[bytes]);
    }

    private IReadOnlyList<SourceFile> Source() => Reading.Files(Reading.SourceDir(_store, "M"));

    /// <summary>Four decompiled files: Big 5000 bytes, Mid 3000, Small 2000, Tiny 100.</summary>
    private IReadOnlyList<SourceFile> Four()
    {
        Put("code", "Mod/Campaign/Big.cs", 5000);
        Put("code", "Mod/Campaign/Mid.cs", 3000);
        Put("code", "Mod/UI/Small.cs", 2000);
        Put("code", "Mod/Tiny.cs", 100);
        return Source();
    }

    [Fact]
    public void Source_files_are_the_cs_files_of_code_largest_first()
    {
        Put("code", "Mod/A.cs", 300);
        Put("code", "Mod/Sub/B.CS", 900);
        Put("code", "Mod/Mod.csproj", 5000);
        Put("code", "Mod/app.xml", 5000);
        Put("module", "bin/Win64_Shipping_Client/Mod.dll", 9000);
        Put("module", "ModuleData/items.xml", 400);

        Assert.Equal(_store.CodeDir("M"), Reading.SourceDir(_store, "M"));
        Assert.Equal([new("Mod/Sub/B.CS", 900), new("Mod/A.cs", 300)], Source());
    }

    [Fact]
    public void A_mod_that_came_with_source_is_counted_from_module_without_build_output()
    {
        Put("module", "Src/Main.cs", 700);
        Put("module", "Src/obj/Debug/Generated.cs", 800);
        Put("module", "Src/bin/Release/Copy.cs", 800);
        Put("module", "SubModule.xml", 200);

        Assert.Equal(_store.ModuleDir("M"), Reading.SourceDir(_store, "M"));
        Assert.Equal([new("Src/Main.cs", 700)], Source());
    }

    [Fact]
    public void A_mod_with_no_folders_has_no_source_and_says_so()
    {
        Assert.Null(Reading.SourceDir(_store, "M"));
        Assert.Empty(Source());
        var count = Reading.Count(Source(), [E("A.cs", "read")]);
        Assert.Equal(new ReadingCount(0, 0, 0, 0, 0, 1), count);
        Assert.Equal("No source files were found in this mod's folder.", Reading.Line(count));
    }

    [Fact]
    public void Counting_takes_either_slash_any_case_and_the_highest_of_duplicates()
    {
        var files = Four();
        var count = Reading.Count(files,
        [
            E(@"mod\campaign\BIG.cs", "Read"),              // back slashes, another case
            E("./Mod/Campaign/Mid.cs", "searched"),
            E("Mod/Campaign/Mid.cs", "not opened"),         // a second entry for the same file: the highest wins
            E("Mod/UI/Small.cs", "not opened"),
            E("Mod/UI/Small.cs", " NOT-OPENED "),
        ]);
        Assert.Equal(new ReadingCount(Files: 4, Read: 1, Searched: 1, NotOpened: 1, NotReported: 1, Missing: 0), count);
        Assert.Equal("Of 4 files: 1 read, 1 searched, 1 not opened, 1 not reported", Reading.Line(count));
    }

    [Fact]
    public void An_unknown_how_is_not_reported_and_a_file_that_is_not_there_is_only_noted()
    {
        var files = Four();
        var count = Reading.Count(files,
        [
            E("Mod/Campaign/Big.cs", "skimmed"),
            E("Mod/Campaign/Mid.cs", ""),
            E("Mod/Gone.cs", "read"),
            E("Mod/Gone.cs", "read"),                        // one file, named twice: one note
            E("Other/AlsoGone.cs", "searched"),
            E("", "read"),
            null!,
        ]);
        Assert.Equal(new ReadingCount(Files: 4, Read: 0, Searched: 0, NotOpened: 0, NotReported: 4, Missing: 2), count);
    }

    [Fact]
    public void An_old_table_with_no_reading_shows_every_file_as_not_reported()
    {
        var files = Four();
        File.WriteAllText(_store.AssessmentPath("M"), """{ "summary": "old", "rows": [ { "what": "w", "pattern": "safe", "where": "A::B" } ] }""");
        var old = _store.LoadAssessment("M")!;
        Assert.Empty(old.Reading);
        Assert.Equal(new ReadingCount(4, 0, 0, 0, 4, 0), Reading.Count(files, old.Reading));
        Assert.Equal(new ReadingCount(4, 0, 0, 0, 4, 0), Reading.Count(files, null));

        File.WriteAllText(_store.AssessmentPath("M"), """{ "summary": "old", "reading": null, "rows": [] }""");
        Assert.Equal(new ReadingCount(4, 0, 0, 0, 4, 0), Reading.Count(files, _store.LoadAssessment("M")!.Reading));
    }

    [Fact]
    public void The_largest_files_not_yet_read_come_first_with_what_was_reported()
    {
        var files = Four();
        var largest = Reading.LargestUnread(files, [E("Mod/Campaign/Big.cs", "read"), E("Mod/UI/Small.cs", "searched")]);
        Assert.Equal([new("Mod/Campaign/Mid.cs", 3000, ""), new("Mod/UI/Small.cs", 2000, "searched"), new("Mod/Tiny.cs", 100, "")], largest);
        Assert.Equal(["Mod/Campaign/Big.cs", "Mod/Campaign/Mid.cs"], Reading.LargestUnread(files, null, max: 2).Select(f => f.Path));
        Assert.Empty(Reading.LargestUnread(files, files.Select(f => E(f.Path, "read"))));
        Assert.Equal(("3 KB", "1 KB", "not reported", "searched"), (Reading.Kb(3000), Reading.Kb(100), Reading.HowText(""), Reading.HowText("searched")));
    }

    [Fact]
    public void A_second_pass_raises_a_file_and_never_lowers_one()
    {
        var stored = new List<ReadEntry> { E("Mod/A.cs", "read"), E("Mod/B.cs", "searched"), E("Mod/C.cs", "not opened"), E("Mod/D.cs", "glanced") };
        var changed = Reading.Merge(stored,
        [
            E("Mod/A.cs", "searched"),          // lower: ignored
            E(@"mod\b.cs", "READ"),             // searched to read
            E("Mod/C.cs", "not opened"),        // the same: nothing to do
            E("Mod/D.cs", "searched"),          // over a value the Foundry does not know
            E(@"Mod\New.cs", "searched"),       // a file the map never listed
            E("Mod/New.cs", "read"),            // and its highest entry is the one added
            E("Mod/Odd.cs", "skimmed"),         // unknown: changes nothing
            E("", "read"),
        ]);
        Assert.Equal(3, changed);
        Assert.Equal([("Mod/A.cs", "read"), ("Mod/B.cs", "read"), ("Mod/C.cs", "not opened"), ("Mod/D.cs", "searched"), ("Mod/New.cs", "read")],
            stored.Select(e => (e.File, e.How)));
        Assert.Equal(0, Reading.Merge(stored, null));
    }

    [Fact]
    public void Merging_a_review_adds_its_reading_to_the_tables_and_leaves_the_rows_alone()
    {
        var a = new Assessment
        {
            Rows = [new() { Id = "R1", What = "w", Pattern = "safe", Where = "A::B", Weight = "major", Ours = "built" }],
            Reading = [E("Mod/A.cs", "searched"), E("Mod/B.cs", "read")],
        };
        var review = new Review { Reading = [E("Mod/A.cs", "read"), E("Mod/B.cs", "not opened"), E("Mod/C.cs", "searched")] };
        Assert.Empty(AssessmentCheck.Merge(a, review));
        Assert.Equal([("Mod/A.cs", "read"), ("Mod/B.cs", "read"), ("Mod/C.cs", "searched")], a.Reading.Select(e => (e.File, e.How)));
        Assert.Equal(("R1", "major", "built"), (a.Rows[0].Id, a.Rows[0].Weight, a.Rows[0].Ours));

        // An old table, and a review that says nothing of what it read.
        var old = new Assessment { Rows = [new() { What = "w", Pattern = "safe", Where = "A::B" }], Reading = null! };
        Assert.Empty(AssessmentCheck.Merge(old, new Review { Reading = null! }));
        Assert.Empty(old.Reading);
    }

    [Fact]
    public void The_reading_is_saved_with_the_table_and_a_fill_does_not_touch_it()
    {
        File.WriteAllText(_store.AssessmentPath("M"), """
            { "rows": [ { "what": "w", "pattern": "safe", "where": "A::B" } ],
              "reading": [ { "file": "Mod/A.cs", "how": "read" }, { "file": "Mod/B.cs", "how": "not opened" } ] }
            """);
        var a = _store.LoadAssessment("M")!;      // gives the row its id, and saves
        Assert.Empty(AssessmentCheck.Fill(a, [new() { Id = "R1", Weight = "minor" }]));
        _store.Save("M", a);

        using var doc = JsonDocument.Parse(File.ReadAllText(_store.AssessmentPath("M")));
        var reading = doc.RootElement.GetProperty("reading");
        Assert.Equal(["file", "how"], reading[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal([("Mod/A.cs", "read"), ("Mod/B.cs", "not opened")], reading.EnumerateArray().Select(e => (e.GetProperty("file").GetString()!, e.GetProperty("how").GetString()!)));
        Assert.Equal("minor", doc.RootElement.GetProperty("rows")[0].GetProperty("weight").GetString());
    }

    [Fact]
    public void The_map_is_asked_for_a_reading_of_every_source_file_in_the_three_words()
    {
        Four();
        var text = Instructions.Map(_store, Mod());
        Assert.Contains("## What you read", text);
        Assert.Contains("\"reading\": [", text);
        foreach (var word in new[] { "`read`", "`searched`", "`not opened`" }) Assert.Contains(word, text);
        Assert.Contains($"`{_store.CodeDir("M")}` (4 of them)", text);
        Assert.Contains("List every source file, including the ones you never opened.", text);
        Assert.Contains("each reports its own list", text);          // helpers
        Assert.Contains("The app gives you no list to copy.", text);
        Assert.DoesNotContain("Big.cs", text);                       // nothing to copy
        Assert.DoesNotContain("reading", Instructions.Fill(_store, Mod()));
        Assert.DoesNotContain("\"reading\"", Instructions.Board(_store, Mod(), 5, "0.1.9"));
    }

    [Fact]
    public void The_second_pass_is_told_the_largest_files_not_yet_read_and_asked_for_its_own_reading()
    {
        Four();
        var first = new Assessment { Reading = [E("Mod/Campaign/Big.cs", "read"), E("Mod/UI/Small.cs", "searched")] };
        var text = Instructions.Review(_store, Mod(), [], [], first);
        Assert.Contains("### What was read", text);
        Assert.Contains("of the mod's 4 source files: 1 read, 1 searched, 0 not opened, 2 not reported", text);
        Assert.Contains("- `Mod/Campaign/Mid.cs` (3 KB, not reported)\n- `Mod/UI/Small.cs` (2 KB, searched)\n- `Mod/Tiny.cs` (1 KB, not reported)", text.Replace("\r\n", "\n"));
        Assert.DoesNotContain("`Mod/Campaign/Big.cs`", text);
        Assert.Contains($"Add your own `reading` to `{_store.ReviewPath("M")}`", text);
        foreach (var word in new[] { "`read`", "`searched`", "`not opened`" }) Assert.Contains(word, text);
        Assert.True(text.IndexOf("### What was read", StringComparison.Ordinal) < text.IndexOf("## Usage", StringComparison.Ordinal));

        // An old table: every file is a place to start, largest first.
        var old = Instructions.Review(_store, Mod(), [], []);
        Assert.Contains("0 read, 0 searched, 0 not opened, 4 not reported", old);
        Assert.Contains("- `Mod/Campaign/Big.cs` (5 KB, not reported)", old);

        // Everything read: no list, and still a request for its own.
        var all = Instructions.Review(_store, Mod(), [], [], new Assessment { Reading = [.. Source().Select(f => E(f.Path, "read"))] });
        Assert.Contains("reports all 4 source files as read", all);
        Assert.Contains("Add your own `reading`", all);
    }

    [Fact]
    public void The_second_pass_is_given_at_most_twenty_files_to_start_with()
    {
        for (var i = 0; i < 30; i++) Put("code", $"Mod/F{i:00}.cs", 1000 + i);
        var text = Instructions.Review(_store, Mod(), [], []);
        Assert.Equal(Reading.StartWith, text.Split('\n').Count(l => l.TrimStart().StartsWith("- `Mod/F", StringComparison.Ordinal)));
        Assert.Contains("`Mod/F29.cs`", text);
        Assert.DoesNotContain("`Mod/F09.cs`", text);
    }
}
