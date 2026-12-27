using ModderLords.Core.Compat;
using ModderLords.Core.Profiles;
using ModderLords.Core.Updates;
using ModderLords.Coop.Launch;

/// <summary>
/// <c>compat</c>: ModderLords' compat files in versions of their own (docs/LIVE-SERVERS.md). Lists what the index has,
/// gets a version, and sets which one a profile uses.
/// </summary>
internal static class CompatCommands
{
    public const string Usage =
        "          compat list [--refresh] | get MODULE VERSION [--zip PATH] | use MODULE VERSION|newest|bundled --profile NAME   (compat files in a version of their own)";

    public static async Task<int> RunAsync(string[] args, Dictionary<string, string> opts)
    {
        var words = Words(args);
        try
        {
            switch (words.ElementAtOrDefault(0))
            {
                case "list": return await ListAsync(opts.ContainsKey("refresh"));
                case "get": await GetAsync(Release(words), opts.GetValueOrDefault("zip")); return 0;
                case "use": return await UseAsync(words, opts);
                default: Console.WriteLine(Usage.Trim()); return 1;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException)
        {
            Console.Error.WriteLine("[ModderLords] " + ex.Message);
            return 2;
        }
    }

    /// <summary>The words after "compat" that are not options or an option's value.</summary>
    private static List<string> Words(string[] args)
    {
        var words = new List<string>();
        for (var i = Array.IndexOf(args, "compat") + 1; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) { words.Add(args[i]); continue; }
            if (args[i] != "--refresh") i++;
        }
        return words;
    }

    /// <summary>Before a launch: gets the versions the profile chose, as the app does.</summary>
    public static async Task DownloadChosenAsync(Profile profile)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };
        foreach (var m in await CompatReleaseStore.DownloadChosenAsync(profile, http, refresh: true)) Console.WriteLine("[ModderLords] " + m);
    }

    private static async Task<int> ListAsync(bool refresh)
    {
        if (refresh)
        {
            using var http = UpdateChecker.CreateCheckClient();
            var r = await CompatReleasesRemote.Default.RefreshAsync(http, CompatReleases.ReadBundled(CompatReleases.BundledPath));
            Console.WriteLine($"[ModderLords] list of compat releases: {r.Outcome}{(r.Reason is null ? "" : " (" + r.Reason + ")")}");
        }
        var file = CompatReleases.Current;
        foreach (var module in CompatReleases.Modules)
        {
            var bundled = module == LaunchSession.SyncModuleId ? LaunchSession.LocateSyncModule() : LaunchSession.LocateCompanion(module);
            Console.WriteLine($"{module}: {bundled?.Version ?? "none"} came with ModderLords");
            var newest = file.Newest(module, CompatReleases.Running);
            foreach (var release in file.Releases.Where(r => r.Module == module))
            {
                var about = new List<string>();
                if (release == newest) about.Add("newest");
                if (release.Test) about.Add("test build");
                if (CompatReleaseStore.Installed(module, release.Version) is not null) about.Add("on this PC");
                if (release.Problem(CompatReleases.Running) is { } problem) about.Add(problem);
                Console.WriteLine($"  {release.Version,-12} {release.Date,-10} {string.Join(", ", about)}{(release.Notes is null ? "" : "  " + release.Notes)}");
            }
        }
        return 0;
    }

    private static CompatRelease Release(IReadOnlyList<string> words)
    {
        if (words.Count < 3) throw new ArgumentException("name a module and a version, e.g. ModderLords.Compat v0.1.71");
        var file = CompatReleases.Current;
        return words[2].Equals("newest", StringComparison.OrdinalIgnoreCase)
            ? file.Newest(words[1], CompatReleases.Running) ?? throw new InvalidOperationException($"there is no release of {words[1]} for this ModderLords")
            : file.Find(words[1], words[2]) ?? throw new InvalidOperationException($"{words[1]} {words[2]} is not in the list of compat releases");
    }

    private static async Task GetAsync(CompatRelease release, string? zip)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        var folder = await CompatReleaseStore.InstallAsync(release, http, zip is null ? null : Path.GetFullPath(zip));
        Console.WriteLine($"[ModderLords] {release.Module} {release.Version} is in {folder}");
    }

    private static async Task<int> UseAsync(IReadOnlyList<string> words, Dictionary<string, string> opts)
    {
        var name = opts.GetValueOrDefault("profile") ?? throw new ArgumentException("use needs --profile NAME");
        var profile = ProfileStore.Load(name) ?? throw new ArgumentException("profile not found: " + name);
        if (words.Count < 3) throw new ArgumentException("name a module and a version, or \"bundled\"");
        var module = CompatReleases.Modules.FirstOrDefault(m => m.Equals(words[1], StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"{words[1]} is not a module that is released on its own ({string.Join(", ", CompatReleases.Modules)})");
        if (words[2].Equals("bundled", StringComparison.OrdinalIgnoreCase)) profile.UseCompatVersion(module, null);
        else if (words[2].Equals(CompatReleaseStore.Newest, StringComparison.OrdinalIgnoreCase)) profile.UseCompatVersion(module, CompatReleaseStore.Newest);
        else
        {
            var release = Release(words);
            await GetAsync(release, opts.GetValueOrDefault("zip"));
            profile.UseCompatVersion(module, release.Version);
        }
        ProfileStore.Save(profile);
        Console.WriteLine($"[ModderLords] {name} uses {module} {profile.CompatVersionOf(module) ?? "as it came with ModderLords"}");
        return 0;
    }
}
