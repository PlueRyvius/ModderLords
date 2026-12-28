namespace ModderLords.Foundry.Tests;

/// <summary>Our own module read from a repository: the names git may be given, and the Foundry's own copy, fetched
/// here from a bare repository in a temp folder. Nothing in these tests reaches the network.</summary>
public sealed class OursCopyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("foundry").FullName;
    private readonly FoundryStore _store;
    private readonly OursCopy _copy;
    private string Work => Path.Combine(_dir, "work");
    private string Bare => Path.Combine(_dir, "remotes", "us", "compat.git");

    public OursCopyTests()
    {
        _store = new(Path.Combine(_dir, "data"));
        _copy = new(_store, new Uri(Path.Combine(_dir, "remotes") + Path.DirectorySeparatorChar).AbsoluteUri);
    }

    public void Dispose()
    {
        // Git marks its object files read-only, and Windows will not delete those.
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private static string Git(string dir, params string[] args)
    {
        Directory.CreateDirectory(dir);
        var result = Processes.RunAsync("git", args, dir).GetAwaiter().GetResult();
        Assert.True(result.ExitCode == 0, $"git {string.Join(' ', args)}: {result.Error}");
        return result.Output.Trim();
    }

    private void Write(string file, string text)
    {
        var path = Path.Combine(Work, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Commit(string message)
    {
        Git(Work, "add", "-A");
        Git(Work, "commit", "--quiet", "-m", message);
        Git(Work, "push", "--quiet", "origin", "HEAD");
        return Git(Work, "rev-parse", "HEAD");
    }

    /// <summary>A repository with our module in src/OurModule and other things beside it, pushed to the bare one.</summary>
    private string Remote()
    {
        Git(Bare, "init", "--quiet", "--bare", "--initial-branch=main");
        Git(Bare, "config", "uploadpack.allowFilter", "true");
        Git(Work, "init", "--quiet", "--initial-branch=main");
        Git(Work, "config", "user.name", "Foundry Tests");
        Git(Work, "config", "user.email", "tests@example.invalid");
        Git(Work, "config", "commit.gpgsign", "false");
        Git(Work, "remote", "add", "origin", Bare);
        Write("README.md", "top");
        Write("src/OurModule/Sync.cs", "class Sync { }");
        Write("src/OurModule/Deep/Gate.cs", "class Gate { }");
        Write("src/Other/Big.cs", "class Big { }");
        return Commit("first");
    }

    private static ModStatus Mod(string repo = "us/compat", string branch = "", string path = "src/OurModule") =>
        new() { Id = "Some.Mod", Name = "Some Mod", Version = "v1", OursRepo = repo, OursBranch = branch, OursPath = path };

    [Theory]
    [InlineData("us/compat", "us/compat")]
    [InlineData("  Us-2/Compat.Mod_x  ", "Us-2/Compat.Mod_x")]
    [InlineData("https://github.com/us/compat", "us/compat")]
    [InlineData("https://github.com/us/compat.git", "us/compat")]
    [InlineData("https://github.com/us/compat/", "us/compat")]
    [InlineData("github.com/us/compat", "us/compat")]
    [InlineData("", "")]
    public void A_repository_is_kept_as_owner_and_name(string typed, string kept) => Assert.Equal(kept, OursCopy.Repo(typed));

    [Theory]
    [InlineData("compat")]
    [InlineData("us/compat/extra")]
    [InlineData("-us/compat")]
    [InlineData("us/-compat")]
    [InlineData("us/--upload-pack=calc")]
    [InlineData("us/..")]
    [InlineData("../compat")]
    [InlineData("us/com pat")]
    [InlineData("us/compat;x")]
    [InlineData("http://github.com/us/compat")]
    [InlineData("https://example.com/us/compat")]
    [InlineData("git@github.com:us/compat.git")]
    [InlineData("file:///c:/repo")]
    [InlineData("https://github.com/us/compat/tree/main")]
    public void A_repository_git_could_misread_is_refused(string typed) => Assert.Throws<OursCopyException>(() => OursCopy.Repo(typed));

    [Theory]
    [InlineData("", "")]
    [InlineData(" main ", "main")]
    [InlineData("feature/addon-api", "feature/addon-api")]
    [InlineData("release-1.2_x", "release-1.2_x")]
    public void A_branch_is_kept_as_typed(string typed, string kept) => Assert.Equal(kept, OursCopy.Branch(typed));

    [Theory]
    [InlineData("-main")]
    [InlineData("--upload-pack=calc")]
    [InlineData("a..b")]
    [InlineData("a b")]
    [InlineData("/main")]
    [InlineData("main/")]
    [InlineData("a//b")]
    [InlineData("main.lock")]
    [InlineData("main~1")]
    [InlineData("a:b")]
    [InlineData("a@{1}")]
    [InlineData("a*")]
    public void A_branch_git_could_misread_is_refused(string typed) => Assert.Throws<OursCopyException>(() => OursCopy.Branch(typed));

    [Theory]
    [InlineData("", "")]
    [InlineData("/", "")]
    [InlineData("src/OurModule", "src/OurModule")]
    [InlineData(@"\src\OurModule\", "src/OurModule")]
    [InlineData("src/Our Module.Coop_x-1", "src/Our Module.Coop_x-1")]
    [InlineData(".github/x", ".github/x")]
    public void A_folder_is_kept_with_forward_slashes(string typed, string kept) => Assert.Equal(kept, OursCopy.Folder(typed));

    [Theory]
    [InlineData("..")]
    [InlineData("src/../..")]
    [InlineData("src/..hidden")]
    [InlineData("-src")]
    [InlineData("src/--x")]
    [InlineData("src/*")]
    [InlineData("src/!x")]
    [InlineData("src/a?")]
    [InlineData("C:/src")]
    [InlineData("src/x.")]
    [InlineData("src/[a]")]
    public void A_folder_that_could_leave_the_repository_or_be_read_as_an_option_is_refused(string typed) =>
        Assert.Throws<OursCopyException>(() => OursCopy.Folder(typed));

    [Fact]
    public void Our_module_is_the_fetched_copy_then_the_local_folder_then_nothing()
    {
        var copy = Path.Combine(_store.Root, "ours", "Some.Mod");
        Assert.Equal(Path.Combine(copy, "src", "OurModule"), OursCopy.Source(_store, Mod()));
        Assert.Equal(copy, OursCopy.Source(_store, Mod(path: "")));
        var both = Mod();
        both.OursFolder = @"D:\src\local";
        Assert.Equal(Path.Combine(copy, "src", "OurModule"), OursCopy.Source(_store, both));
        Assert.Equal(@"D:\src\local", OursCopy.Source(_store, new() { Id = "M", OursFolder = @" D:\src\local " }));
        Assert.Equal("", OursCopy.Source(_store, new() { Id = "M" }));
    }

    [Fact]
    public void The_instructions_name_the_copy_and_are_unchanged_for_a_mod_without_a_module_of_ours()
    {
        var plain = new ModStatus { Id = "Some.Mod", Name = "Some Mod", Version = "v1" };
        var read = new ModStatus { Id = "Some.Mod", Name = "Some Mod", Version = "v1", OursBranch = "main", OursPath = "src/OurModule", OursRead = new("abc", DateTimeOffset.Now) };
        Assert.Equal(Instructions.Map(_store, plain), Instructions.Map(_store, read));   // a branch and a path mean nothing without a repository
        Assert.DoesNotContain("Our own module", Instructions.Map(_store, plain));

        var folder = Path.Combine(_store.Root, "ours", "Some.Mod", "src", "OurModule");
        foreach (var text in new[] { Instructions.Map(_store, Mod()), Instructions.Review(_store, Mod(), [], []) })
        {
            Assert.Contains("## Our own module", text);
            Assert.Contains($"Its source is in `{folder}`.", text);
            Assert.Contains("the Foundry's own copy of `us/compat`", text);
        }
        var local = new ModStatus { Id = "Some.Mod", Name = "Some Mod", Version = "v1", OursFolder = @"D:\src\local" };
        Assert.Contains(@"Its source is in `D:\src\local`.", Instructions.Map(_store, local));
        Assert.DoesNotContain("own copy", Instructions.Map(_store, local));
    }

    [Fact]
    public void The_repository_and_the_commit_read_are_saved_with_the_mod()
    {
        var mod = Mod(branch: "main");
        mod.OursRead = new("0123456789abcdef0123456789abcdef01234567", new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero));
        _store.Save(mod);
        var json = File.ReadAllText(Path.Combine(_store.ModDir("Some.Mod"), "status.json"));
        foreach (var name in new[] { "\"oursRepo\": \"us/compat\"", "\"oursBranch\": \"main\"", "\"oursPath\": \"src/OurModule\"", "\"oursRead\":", "\"commit\":" }) Assert.Contains(name, json);
        var back = Assert.Single(_store.LoadMods());
        Assert.Equal(mod.OursRead, back.OursRead);

        File.WriteAllText(Path.Combine(_store.ModDir("Some.Mod"), "status.json"), """{ "id": "Some.Mod", "name": "Some Mod", "oursFolder": "D:\\x", "oursAsked": true }""");
        back = Assert.Single(_store.LoadMods());
        Assert.Equal(("", "", "", null, @"D:\x"), (back.OursRepo, back.OursBranch, back.OursPath, back.OursRead, back.OursFolder));
    }

    [Fact]
    public async Task The_first_fetch_copies_only_the_modules_folder_and_returns_the_commit()
    {
        var first = Remote();
        Assert.Equal(first, await _copy.FetchAsync(Mod()));
        var copy = _store.OursDir("Some.Mod");
        Assert.Equal("class Sync { }", File.ReadAllText(Path.Combine(OursCopy.Source(_store, Mod()), "Sync.cs")));
        Assert.True(File.Exists(Path.Combine(copy, "src", "OurModule", "Deep", "Gate.cs")));
        Assert.False(Directory.Exists(Path.Combine(copy, "src", "Other")));
        Assert.False(File.Exists(Path.Combine(copy, "README.md")));
        Assert.Equal("1", Git(copy, "rev-list", "--count", "HEAD"));   // one commit deep
    }

    [Fact]
    public async Task A_push_shows_as_a_new_remote_head_and_the_next_fetch_reads_it()
    {
        var first = Remote();
        var mod = Mod();
        await _copy.FetchAsync(mod);
        Assert.Equal(first, await _copy.RemoteHeadAsync(mod));

        Write("src/OurModule/Sync.cs", "class Sync { int more; }");
        Write("src/OurModule/New.cs", "class New { }");
        File.Delete(Path.Combine(Work, "src", "OurModule", "Deep", "Gate.cs"));
        var second = Commit("second");
        Assert.NotEqual(first, second);
        Assert.Equal(second, await _copy.RemoteHeadAsync(mod));
        Assert.Equal("class Sync { }", File.ReadAllText(Path.Combine(OursCopy.Source(_store, mod), "Sync.cs")));   // asking fetched nothing

        Assert.Equal(second, await _copy.FetchAsync(mod));
        var folder = OursCopy.Source(_store, mod);
        Assert.Equal("class Sync { int more; }", File.ReadAllText(Path.Combine(folder, "Sync.cs")));
        Assert.True(File.Exists(Path.Combine(folder, "New.cs")));
        Assert.False(File.Exists(Path.Combine(folder, "Deep", "Gate.cs")));
    }

    [Fact]
    public async Task A_named_branch_is_read_and_an_empty_one_means_the_default()
    {
        var main = Remote();
        Git(Work, "checkout", "--quiet", "-b", "feature/next");
        Write("src/OurModule/Next.cs", "class Next { }");
        var next = Commit("next");

        Assert.Equal(main, await _copy.RemoteHeadAsync(Mod()));
        Assert.Equal(next, await _copy.RemoteHeadAsync(Mod(branch: "feature/next")));
        Assert.Equal(next, await _copy.FetchAsync(Mod(branch: "feature/next")));
        Assert.True(File.Exists(Path.Combine(OursCopy.Source(_store, Mod()), "Next.cs")));
        // The same copy goes back to the default branch when the branch is cleared.
        Assert.Equal(main, await _copy.FetchAsync(Mod()));
        Assert.False(File.Exists(Path.Combine(OursCopy.Source(_store, Mod()), "Next.cs")));
    }

    [Fact]
    public async Task An_empty_folder_reads_the_whole_repository_and_a_changed_folder_moves_the_copy()
    {
        var first = Remote();
        Assert.Equal(first, await _copy.FetchAsync(Mod(path: "")));
        var copy = _store.OursDir("Some.Mod");
        Assert.True(File.Exists(Path.Combine(copy, "README.md")));
        Assert.True(File.Exists(Path.Combine(copy, "src", "Other", "Big.cs")));

        await _copy.FetchAsync(Mod(path: "src/Other"));
        Assert.True(File.Exists(Path.Combine(copy, "src", "Other", "Big.cs")));
        Assert.False(Directory.Exists(Path.Combine(copy, "src", "OurModule")));
        Assert.False(File.Exists(Path.Combine(copy, "README.md")));
    }

    [Fact]
    public async Task What_went_wrong_is_said_in_plain_words()
    {
        Remote();
        var none = await Assert.ThrowsAsync<OursCopyException>(() => _copy.FetchAsync(Mod(repo: "us/nothing")));
        Assert.StartsWith("The repository us/nothing was not found, or git on this PC has no access to it.", none.Message);
        Assert.StartsWith("The repository us/nothing was not found", (await Assert.ThrowsAsync<OursCopyException>(() => _copy.RemoteHeadAsync(Mod(repo: "us/nothing")))).Message);

        Assert.Equal("us/compat has no branch named gone.", (await Assert.ThrowsAsync<OursCopyException>(() => _copy.FetchAsync(Mod(branch: "gone")))).Message);
        Assert.Equal("us/compat has no branch named gone.", (await Assert.ThrowsAsync<OursCopyException>(() => _copy.RemoteHeadAsync(Mod(branch: "gone")))).Message);

        var path = await Assert.ThrowsAsync<OursCopyException>(() => _copy.FetchAsync(Mod(path: "src/Missing")));
        Assert.StartsWith("us/compat has no folder src/Missing.", path.Message);

        var missing = new OursCopy(_store, "file:///nowhere/", git: "git-that-is-not-installed");
        Assert.StartsWith("Git was not found on this PC.", (await Assert.ThrowsAsync<OursCopyException>(() => missing.FetchAsync(Mod()))).Message);

        // Names are checked before git is started at all.
        await Assert.ThrowsAsync<OursCopyException>(() => missing.FetchAsync(Mod(branch: "--upload-pack=calc")));
        await Assert.ThrowsAsync<OursCopyException>(() => missing.RemoteHeadAsync(Mod(repo: "--upload-pack=calc")));
        Assert.StartsWith("No repository is set", (await Assert.ThrowsAsync<OursCopyException>(() => _copy.FetchAsync(Mod(repo: "")))).Message);
    }

    [Fact]
    public async Task Git_that_does_not_finish_is_stopped()
    {
        Remote();
        var slow = new OursCopy(_store, new Uri(Path.Combine(_dir, "remotes") + Path.DirectorySeparatorChar).AbsoluteUri) { FetchTimeout = TimeSpan.Zero, CheckTimeout = TimeSpan.Zero };
        Assert.Contains("was stopped", (await Assert.ThrowsAsync<OursCopyException>(() => slow.RemoteHeadAsync(Mod()))).Message);
        Assert.Contains("was stopped", (await Assert.ThrowsAsync<OursCopyException>(() => slow.FetchAsync(Mod()))).Message);
    }
}
