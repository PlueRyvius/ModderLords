using System.Net;
using System.Text;
using System.Text.Json;

namespace ModderLords.Foundry.Tests;

/// <summary>The private list of what our own module for a mod does wrongly: the file, the ids, the merge after a
/// second pass, the instructions that ask for it, and that none of it reaches the board.</summary>
public sealed class FaultsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("foundry").FullName;
    private readonly FoundryStore _store;
    public FaultsTests()
    {
        _store = new(Path.Combine(_dir, "data"));
        Directory.CreateDirectory(_store.ModDir("M"));
    }
    public void Dispose() => Directory.Delete(_dir, true);

    private const string Folder = @"D:\src\coop-compat\SomeModCoopCompat";
    private static ModStatus Mod(string folder = "", string repo = "") => new() { Id = "M", Name = "M", Version = "v1", OursFolder = folder, OursRepo = repo };
    private static Fault F(string what, string where, string file, string test = "play it", string state = "", string note = "", string how = "", string id = "") =>
        new() { Id = id, What = what, Where = where, File = file, Test = test, State = state, Note = note, HowFound = how };
    private void WriteFaults(string json) => File.WriteAllText(_store.FaultsPath("M"), json);
    private void WriteReview(string json) => File.WriteAllText(_store.FaultsReviewPath("M"), json);

    [Fact]
    public void No_file_is_an_empty_list_and_writes_nothing()
    {
        var list = _store.LoadFaults("M");
        Assert.Empty(list.Faults);
        Assert.Equal(0, list.LastId);
        Assert.False(File.Exists(_store.FaultsPath("M")));
    }

    [Fact]
    public void A_plain_list_is_read_given_ids_and_saved_in_the_apps_form()
    {
        WriteFaults("""
            [ { "what": "Ransom answer never sent", "where": "Ransom::Answer", "file": "Sync/RansomSync.cs", "howFound": "read", "test": "answer an offer", "state": "Confirmed", "note": "seen twice" },
              { "what": "Gold given twice", "where": "Bribe::Pay", "file": "Bribe.cs", "howFound": "Seen in game" } ]
            """);
        var list = _store.LoadFaults("M");
        Assert.Equal(["F1", "F2"], list.Faults.Select(f => f.Id));
        Assert.Equal(["confirmed", "open"], list.Faults.Select(f => f.State));
        Assert.Equal(["read", "seen in game"], list.Faults.Select(f => f.HowFound));
        Assert.Equal(2, list.LastId);

        var json = File.ReadAllText(_store.FaultsPath("M"));
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(2, doc.RootElement.GetProperty("lastId").GetInt32());
        var first = doc.RootElement.GetProperty("faults")[0];
        Assert.Equal(["id", "what", "where", "file", "howFound", "test", "state", "note"], first.EnumerateObject().Select(p => p.Name));
        Assert.Equal("seen twice", first.GetProperty("note").GetString());

        var again = _store.LoadFaults("M");
        Assert.Equal(["F1", "F2"], again.Faults.Select(f => f.Id));
        Assert.Equal(json, File.ReadAllText(_store.FaultsPath("M")));   // a tidy file is not written again
    }

    [Fact]
    public void A_removed_faults_id_is_never_given_again()
    {
        var list = new FaultList();
        Faults.Add(list, "one", "A::B", "a.cs", "");
        var second = Faults.Add(list, "two", "A::C", "b.cs", "");
        Assert.Equal(("F2", "open", "seen in game"), (second.Id, second.State, second.HowFound));
        list.Faults.Remove(second);
        _store.SaveFaults("M", list);

        var back = _store.LoadFaults("M");
        Assert.Equal(2, back.LastId);
        Assert.Equal("F3", Faults.Add(back, "three", "A::D", "c.cs", "").Id);

        // Nor is one a hand-edited file uses twice, or one below the highest ever given.
        var edited = new FaultList { LastId = 7, Faults = [F("a", "A::A", "a.cs", id: "F2"), F("b", "A::B", "b.cs", id: "F2"), F("c", "A::C", "c.cs", id: "nonsense")] };
        Assert.True(Faults.Tidy(edited));
        Assert.Equal(["F2", "F8", "F9"], edited.Faults.Select(f => f.Id));
        Assert.Equal(9, edited.LastId);
    }

    [Fact]
    public void Open_faults_are_the_open_and_the_confirmed_ones()
    {
        var list = new FaultList { Faults = [F("a", "A", "a", state: "open"), F("b", "B", "b", state: "confirmed"), F("c", "C", "c", state: "fixed"), F("d", "D", "d", state: "not a fault"), F("e", "E", "e", state: "something else")] };
        Faults.Tidy(list);
        Assert.Equal("open", list.Faults[4].State);   // a state the app does not know is treated as open, never hidden
        Assert.Equal(3, Faults.OpenCount(list.Faults));
    }

    [Fact]
    public void A_merge_keeps_the_id_state_note_and_how_found_and_refreshes_the_wording()
    {
        var list = new FaultList { Faults = [
            F("Old words", "Ransom::Answer", "Sync/RansomSync.cs", "old test", "fixed", "fixed in #12", "seen in game"),
            F("Not mentioned", "Bribe::Pay", "Bribe.cs", "pay a bribe", "not a fault", "by design") ] };
        Faults.Tidy(list);

        var merge = Faults.Merge(list, [
            F("New words", "  ransom::answer ", "SYNC/RANSOMSYNC.CS", "new test", "open", "the second pass's own note", "read", "F99"),
            F("A new fault", "Siege::Start", "Siege.cs", "start a siege", "fixed", "ignored"),
            F("Same place, another file", "Ransom::Answer", "Other.cs"),
            F("", "X::Y", "x.cs"),
            F("Names nothing", "", " ") ]);

        Assert.Equal(new FaultMerge(2, 1, 2), merge);
        Assert.Equal(["F1", "F2", "F3", "F4"], list.Faults.Select(f => f.Id));
        var kept = list.Faults[0];
        Assert.Equal(("fixed", "fixed in #12", "seen in game"), (kept.State, kept.Note, kept.HowFound));
        Assert.Equal(("New words", "new test"), (kept.What, kept.Test));
        var untouched = list.Faults[1];
        Assert.Equal(("Not mentioned", "Bribe::Pay", "Bribe.cs", "pay a bribe", "not a fault", "by design"),
            (untouched.What, untouched.Where, untouched.File, untouched.Test, untouched.State, untouched.Note));
        var added = list.Faults[2];
        Assert.Equal(("A new fault", "open", "", "read"), (added.What, added.State, added.Note, added.HowFound));
        Assert.Equal("Other.cs", list.Faults[3].File);
    }

    [Fact]
    public void Merging_the_same_second_pass_twice_adds_nothing_the_second_time()
    {
        var list = new FaultList();
        Fault[] found = [F("a", "A::A", "a.cs"), F("b", "A::B", "b.cs"), F("a again", "a::a", "A.cs")];
        Assert.Equal(new FaultMerge(2, 0, 0), Faults.Merge(list, found));
        list.Faults[0].State = Faults.Confirmed;
        Assert.Equal(new FaultMerge(0, 2, 0), Faults.Merge(list, found));
        Assert.Equal(2, list.Faults.Count);
        Assert.Equal(Faults.Confirmed, list.Faults[0].State);
    }

    [Fact]
    public void A_finished_second_pass_is_merged_into_the_file()
    {
        WriteFaults("""{ "lastId": 4, "faults": [ { "id": "F4", "what": "Old", "where": "Ransom::Answer", "file": "RansomSync.cs", "howFound": "read", "test": "", "state": "confirmed", "note": "mine" } ] }""");
        WriteReview("""
            [ { "what": "Better words", "where": "Ransom::Answer", "file": "ransomsync.cs", "test": "answer an offer", "howFound": "read" },
              { "what": "New one", "where": "Siege::Start", "file": "Siege.cs", "test": "start a siege", "howFound": "read" } ]
            """);
        var line = _store.MergeFaultsReview("M", expected: true);
        Assert.Equal("Faults from the second pass: 1 new, 1 already listed.", line);
        var list = _store.LoadFaults("M");
        Assert.Equal(["F4", "F5"], list.Faults.Select(f => f.Id));
        Assert.Equal(("Better words", "confirmed", "mine", "answer an offer"), (list.Faults[0].What, list.Faults[0].State, list.Faults[0].Note, list.Faults[0].Test));
        Assert.Equal("open", list.Faults[1].State);
    }

    [Fact]
    public void A_missing_or_bad_review_file_is_a_line_and_changes_nothing()
    {
        const string mine = """{ "lastId": 1, "faults": [ { "id": "F1", "what": "Old", "where": "A::B", "file": "a.cs", "howFound": "read", "test": "", "state": "fixed", "note": "mine" } ] }""";
        WriteFaults(mine);

        Assert.Null(_store.MergeFaultsReview("M", expected: false));   // a mod without our module was never asked for one
        Assert.Contains("wrote no faults-review.json", _store.MergeFaultsReview("M", expected: true));

        WriteReview("[ { \"what\": ");
        var bad = _store.MergeFaultsReview("M", expected: true);
        Assert.Contains("were not taken in", bad);
        Assert.Contains("faults-review.json", bad);

        WriteReview("\"a sentence, not a list\"");
        Assert.Contains("must hold a list of faults", _store.MergeFaultsReview("M", expected: true));

        WriteReview("""[ "not a fault object" ]""");
        Assert.Contains("were not taken in", _store.MergeFaultsReview("M", expected: true));

        Assert.Equal(mine, File.ReadAllText(_store.FaultsPath("M")));
    }

    [Fact]
    public void A_bad_faults_file_throws_with_its_name_is_left_alone_and_stops_a_merge_without_failing_it()
    {
        WriteFaults("{ this is not json");
        var ex = Assert.Throws<InvalidDataException>(() => _store.LoadFaults("M"));
        Assert.Contains("faults.json", ex.Message);

        WriteReview("""[ { "what": "New", "where": "A::B", "file": "a.cs" } ]""");
        Assert.Contains("were not taken in", _store.MergeFaultsReview("M", expected: true));
        Assert.Equal("{ this is not json", File.ReadAllText(_store.FaultsPath("M")));
    }

    [Fact]
    public void A_bad_faults_or_usage_file_does_not_stop_the_mod_or_its_table_from_loading()
    {
        _store.Save(Mod());
        WriteFaults("[ broken");
        File.WriteAllText(_store.UsagePath("M"), "[ broken");
        Assert.Equal("M", Assert.Single(_store.LoadMods()).Id);
        Assert.Null(_store.LoadAssessment("M"));
        Assert.Empty(_store.LoadFeatures("M"));
    }

    [Fact]
    public void The_second_pass_asks_for_faults_only_for_a_mod_with_our_module()
    {
        var without = Instructions.Review(_store, Mod(), [], []);
        Assert.DoesNotContain("fault", without, StringComparison.OrdinalIgnoreCase);

        foreach (var mod in new[] { Mod(Folder), Mod(repo: "AndyTallGit/coop-compat") })
        {
            var with = Instructions.Review(_store, mod, [], []);
            Assert.Contains(_store.FaultsReviewPath("M"), with);
            Assert.Contains("\"howFound\": \"read\"", with);
            Assert.Contains("is not a fault", with);
            // Everything added for our module sits in one block; take it out and the text is the other mod's, word for word.
            var (from, to) = (with.IndexOf("## Our own module", StringComparison.Ordinal), with.IndexOf("## Usage", StringComparison.Ordinal));
            Assert.True(from > 0 && to > from);
            var usage = without.IndexOf("## Usage", StringComparison.Ordinal);
            Assert.Equal(without[..usage].TrimEnd(), with[..from].TrimEnd());
            Assert.Equal(without[usage..], with[to..]);
        }
    }

    [Fact]
    public void A_map_never_asks_for_the_faults_file()
    {
        Assert.DoesNotContain("faults-review.json", Instructions.Map(_store, Mod(Folder)));
        Assert.DoesNotContain("faults-review.json", Instructions.Map(_store, Mod()));
    }

    private sealed class Fake(Action<string> sent) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            sent(request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct));
            return new(HttpStatusCode.OK) { Content = new StringContent("""{ "status": "hidden", "created": false }""", Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Nothing_from_the_faults_reaches_the_board()
    {
        const string what = "ZZ-FAULT-WHAT ransom answer is dropped", note = "ZZ-FAULT-NOTE fixed in a branch", file = "ZZFaultFile.cs", where = "ZZFaultType::ZZFaultMethod", test = "ZZ-FAULT-TEST answer it";
        var mod = Mod(Folder);
        _store.Save(mod);
        _store.SaveFaults("M", new() { Faults = [F(what, where, file, test, "confirmed", note, "seen in game")] });
        WriteReview(JsonSerializer.Serialize(new[] { F(what, where, file, test) }, FoundryStore.Json));
        Assert.NotNull(_store.MergeFaultsReview("M", expected: true));
        var features = new List<Feature> { new() { Label = "Ransoms work for every player", State = "in_progress", Rows = ["R1"], Note = "" } };
        _store.SaveFeatures("M", features);
        const string board = """{ "does": "Adds ransoms.", "why": "A few actions would go through the server.", "work": [ { "label": "player actions", "count": 1 } ], "off": [] }""";
        _store.SaveBoard("M", board);

        var keyPath = Path.Combine(_dir, "key.txt");
        File.WriteAllText(keyPath, "a-test-foundry-key-that-is-long-enough\n");
        var bodies = new List<string>();
        var link = new Board(new HttpClient(new Fake(bodies.Add)), new Uri("https://board.example/"), null, keyPath);
        // Both of the app's publishes, built as the app builds them: from the saved board text and feature list.
        Assert.True((await link.PublishAsync(mod.Name, "", "small", _store.LoadBoard("M"), Feature.ForBoard(_store.LoadFeatures("M")))).Ok);
        Assert.True((await link.PublishAsync(mod.Name, "", null, null, Feature.ForBoard(_store.LoadFeatures("M")))).Ok);
        Assert.Equal(2, bodies.Count);

        var instructions = Instructions.Board(_store, mod, 1, "0.1.9").Replace("{REQUEST}", "r1");
        foreach (var text in bodies.Append(instructions))
        {
            foreach (var secret in new[] { what, note, file, where, test, "ZZ", "faults.json", "faults-review", "howFound", "seen in game" })
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }
        foreach (var body in bodies) Assert.DoesNotContain("fault", body, StringComparison.OrdinalIgnoreCase);
        // The board's instructions name our module's faults only to say they are private.
        Assert.Contains("our own module, its file names and its faults", instructions);
    }
}
