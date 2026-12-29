using ModderLords.Core.Saves;
using ModderLords.Coop.Launch;
using ModderLords.Coop.Saves;
using ModderLords.Core.Launch;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Profiles;
using ModderLords.Core.Smoke;
using ModderLords.Core.Testing;

namespace ModderLords.Coop.Testing;

/// <summary>What to run: the CLI's <c>test</c> options and the app's Tests tab both become one of these.</summary>
public sealed record InGameTestOptions
{
    /// <summary>The profile, by name: each launch loads it fresh, since a run changes it in memory (its save, its mods).</summary>
    public required string ProfileName { get; init; }
    /// <summary>The dedicated server's folders; null to resolve them from the profile, as the app does.</summary>
    public ServerPaths? Paths { get; init; }
    public bool SinglePlayer { get; init; }
    /// <summary>One suite (module/suite, a unique suite name, or a file path), or several with commas between; null to pick suites.</summary>
    public string? Suite { get; init; }
    /// <summary>Only these test modules (plus core); null for every module that applies.</summary>
    public IReadOnlyCollection<string>? Modules { get; init; }
    public string? OnlyMod { get; init; }
    public bool WithOthers { get; init; }
    /// <summary>A test world (a name under test-worlds), copied fresh for every launch; null for a fresh copy of the profile's save.</summary>
    public string? World { get; init; }
    /// <summary>Generate the profile's test world again even when the kept one still fits (ProfileTestWorld).</summary>
    public bool NewWorld { get; init; }
    /// <summary>Coop: make the hero save again even when the one kept from an earlier run still fits (HeroWorldCache).</summary>
    public bool NewHero { get; init; }
    public bool KeepClient { get; init; }
    /// <summary>Coop: give every suite a world of its own instead of sharing where suites can (SuiteSelection.ShareWorlds).</summary>
    public bool FreshWorlds { get; init; }
    public bool KeepOpenOnFail { get; init; }
    public bool KeepServer { get; init; }
    /// <summary>Minimize the game's window for the run instead of keeping it behind other windows.</summary>
    public bool Minimized { get; init; }
    /// <summary>Launch without checking the mods' calls into the game first (ApiCheck), to see a break fail in the game.</summary>
    public bool SkipApiCheck { get; init; }
    /// <summary>The game's Configs folder, whose two settings files the run changes and puts back; null for the player's own.</summary>
    public string? GameConfigsDir { get; init; }
    /// <summary>Where the launcher's compat folder is (module step DLLs); null for next to this process.</summary>
    public string? BundledRoot { get; init; }
    /// <summary>
    /// A mod's release zip (decision 27): checked (PackageCheck), unpacked into ModderLords' own folder and pinned for
    /// this run in memory, never written over the player's copy. With no suite or modules named, the run picks the
    /// test modules that require that mod.
    /// </summary>
    public string? Package { get; init; }
    /// <summary>The version the package's SubModule.xml must say; null for any.</summary>
    public string? PackageVersion { get; init; }
    /// <summary>Only check the package; start no game.</summary>
    public bool PackageCheckOnly { get; init; }
    /// <summary>The mod under test and its unpacked copy, once <see cref="Package"/> is unpacked.</summary>
    public (string ModId, string Folder)? PackagePin { get; init; }
    /// <summary>
    /// The folder of the results history (TestHistory); null for MODDERLORDS_TEST_HISTORY_DIR, else the tests folder.
    /// It can be a share that several PCs write to.
    /// </summary>
    public string? HistoryDir { get; init; }
}

/// <summary>How a run ended: the exit code the CLI returns, every launch's report and run folder, and why it stopped early.</summary>
public sealed record InGameTestResult(int ExitCode, IReadOnlyList<TestReport> Reports, IReadOnlyList<string> RunFolders, string? Problem)
{
    public bool Passed => ExitCode == 0;
}

/// <summary>
/// The in-game test harness's run (docs/INGAME-TEST-HARNESS.md): picks the suites, makes one plan per launch, starts
/// the game (and in Coop the server and its join), drives the steps through a run folder and writes the reports. The
/// CLI's <c>test</c> command and the app's Tests tab both call this, so they never differ.
/// </summary>
public static class InGameTestRun
{
    private static readonly HashSet<string> CoopIds = new(["Coop", "CoopNightly"], StringComparer.OrdinalIgnoreCase);

    public static async Task<InGameTestResult> RunAsync(InGameTestOptions options, Action<string> say, CancellationToken cancel)
    {
        if (ClientLauncher.IsClientRunning())
        {
            say("[ModderLords] Bannerlord is already running; close it first.");
            return new InGameTestResult(2, [], [], "Bannerlord is already running; close it first.");
        }
        // The game opens in a small window and keeps running unfocused, so the PC stays usable; the player's settings
        // files are put back byte for byte at the end, however the run ends.
        foreach (var note in TestRunRetention.Prune(Path.Combine(ProfileStore.RootDir, "tests"), DateTimeOffset.Now)) say("[ModderLords] " + note);
        var settings = TestRunGameSettings.Apply(options.GameConfigsDir ?? TestRunGameSettings.DefaultConfigsDir, out var applied);
        foreach (var note in applied) say("[ModderLords] " + note);
        try { return await Run(options, say, cancel); }
        finally
        {
            // A game just closed can still be listed for a moment.
            for (var i = 0; i < 20 && ClientLauncher.IsClientRunning(); i++) await Task.Delay(500, CancellationToken.None);
            foreach (var note in settings.Restore()) say("[ModderLords] " + note);
            if (ClientLauncher.IsClientRunning())
            {
                // A game kept open saves its settings (the test window) when it closes. The app is still running then
                // and puts them back again; the CLI has exited by then.
                say("[ModderLords] the game is still open and may save the test window size when it closes; if it opens windowed next time, set Display mode back in its options.");
                _ = Task.Run(async () =>
                {
                    foreach (var game in System.Diagnostics.Process.GetProcessesByName("Bannerlord")) await game.WaitForExitAsync();
                    settings.Restore();
                });
            }
        }
    }

    private static async Task<InGameTestResult> Run(InGameTestOptions options, Action<string> say, CancellationToken cancel)
    {
        var reports = new List<TestReport>();
        var folders = new List<string>();
        InGameTestResult Stop(string problem) { say("[ModderLords] " + problem); return new InGameTestResult(2, reports, folders, problem); }

        var profile = ProfileStore.Load(options.ProfileName);
        if (profile is null) return Stop("profile not found: " + options.ProfileName);
        if (options.Package is { } zip)
        {
            if (PreparePackage(zip, profile, ref options, say) is { } packageProblem) return Stop(packageProblem);
            if (options.PackageCheckOnly) return new InGameTestResult(0, reports, folders, null);
        }
        if (ClientLauncher.IsClientRunning()) return Stop("Bannerlord is already running; close it first.");

        // The suites named (one as v1), or with none named the core suite plus every suite this profile's mods meet.
        IReadOnlyList<TestPlan>? namedSuite = null;
        // An upgrade world saved on a newer game than this one is left out: the older game crashes loading it.
        var installedGame = ClientLauncher.ResolveGameRoot(profile) is { } gameRoot ? CoopGameSupport.GameVersion(gameRoot) : null;
        string? SavedOn(string world) => WorldSavedOn(TestSuites.WorldsDir, world);
        var left = new List<string>();
        if (options.Suite is { } suiteArg)
        {
            var names = SuiteSelection.SplitNames(suiteArg, File.Exists);
            if (names.Count == 0) return Stop("--suite names no suite");
            var named = new List<TestPlan>();
            foreach (var name in names)
            {
                TestPlan testPlan;
                try { testPlan = TestSuites.Load(name); }
                catch (Exception ex) { return Stop("suite: " + ex.Message); }
                if (testPlan.Mode == SuiteMode.Both) testPlan = testPlan.ForMode(options.SinglePlayer);
                if (testPlan.After is { } first)
                    return Stop($"suite {testPlan.Name} continues the world suite {first} keeps; run its module (--modules) so {first} runs first");
                // An API v2 suite leaves the world and the wait for the map and Coop's join to the run's setup, so it
                // runs as a picked suite below. Without that setup its steps started while the game was loading.
                if (testPlan.Api < 2)
                {
                    if (names.Count > 1) return Stop($"suite {testPlan.Name} is an API v1 suite, which runs alone: name it by itself");
                    // Steps all on "game": just the player's game, no server (decision 15).
                    var one = testPlan.SinglePlayer
                        ? await RunSinglePlayer(profile, testPlan, options, say, cancel)
                        : await RunCoop(profile, testPlan, options, say, cancel);
                    if (one.Report is not null)
                        RecordHistory(options, one.Report, [testPlan], InstalledMods(profile, testPlan.SinglePlayer, say), testPlan.SinglePlayer, one.ExitCode, say);
                    return Collect(one);
                }
                if (names.Count > 1 && !testPlan.RunsIn(options.SinglePlayer))
                    return Stop($"suite {testPlan.Name} is {(options.SinglePlayer ? "Coop" : "single-player")} only");
                // A named upgrade suite runs on each kept upgrade world, as when picked.
                if (testPlan.OnUpgradeWorlds)
                {
                    var worlds = SuiteSelection.UpgradeWorlds(testPlan, TestWorlds(), SavedOn, installedGame, left);
                    if (worlds.Count == 0 && left.Count > 0)
                        return Stop($"suite {testPlan.Name} has no upgrade world this game can load: " + string.Join("; ", left));
                    if (worlds.Count == 0)
                        return Stop($"suite {testPlan.Name} runs on upgrade worlds, and none is kept for {string.Join(" or ", testPlan.Requires.Select(r => r.Id))} in {TestSuites.WorldsDir}");
                    named.AddRange(worlds);
                }
                else named.Add(testPlan);
            }
            namedSuite = named;
        }

        var installed = InstalledMods(profile, options.SinglePlayer, say);
        if (installed is null) return Stop("the profile's mods could not be read");
        if (namedSuite is null && options.Modules is { } picked)
        {
            var unknown = picked.Where(m => TestSuites.Module(m) is null).ToList();
            if (unknown.Count > 0)
                return Stop($"no test module {string.Join(", ", unknown)} (there are: {string.Join(", ", TestSuites.Modules().Select(m => m.Id))}; test --list says more)");
            foreach (var m in picked.Select(TestSuites.Module))
                if (SuiteSelection.Unmet(m!.Requires, installed) is { Count: > 0 } unmet)
                    say($"[ModderLords] test module {m.Id} is unavailable here: needs {string.Join(", ", unmet.Select(r => SuiteSelection.Describe(r, installed)))}");
        }
        IReadOnlyList<TestPlan> chosen;
        if (namedSuite is not null) chosen = namedSuite;
        else
        {
            try { chosen = SuiteSelection.Select(TestSuites.LoadAll(), installed, options.SinglePlayer, options.OnlyMod, options.WithOthers, left, options.Modules, TestWorlds(), SavedOn, installedGame); }
            catch (Exception ex) { return Stop("suites: " + ex.Message); }
            // With nothing picked, a module whose step DLL this build lacks is left out, not failed: a release
            // packaged on a PC without that mod has no DLL for it. A module picked by name still stops below.
            if (options.Modules is null)
                chosen = chosen.Where(p =>
                {
                    if (TestSuites.Module(p.Module) is not { } m || MissingStepsDll(m, options.BundledRoot) is not { } dll) return true;
                    left.Add($"{p.Module}/{p.Name}: this build has no {Path.GetFileName(dll)}");
                    return false;
                }).ToList();
        }
        say($"[ModderLords] {(options.SinglePlayer ? "single-player" : "Coop")} suites for {profile.Name}: {string.Join(", ", chosen.Select(p => p.Module.Length > 0 ? p.Module + "/" + p.Name : p.Name))}");
        foreach (var why in left) say("[ModderLords]   left out " + why);

        var (loads, missingDll) = ModuleLoads(chosen, options);
        if (missingDll is not null) return Stop(missingDll);

        if (options.SinglePlayer)
        {
            // One launch: the run makes its world (or loads the test world) once, and loads it fresh before each suite
            // that needs a fresh world.
            string? spWorld = null;
            var saves = Path.Combine(GamePaths.UserDataDir(), "Game Saves");
            // Every test world the run loads (--world, and each suite's own: a named world or an upgrade world) is
            // copied fresh into the game's saves, so no run sees what an earlier one left.
            var testWorlds = chosen.Select(p => p.NamedWorld).OfType<string>().ToList();
            if (options.World is { } named) testWorlds.Insert(0, named);
            foreach (var w in testWorlds.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var worldFile = TestSuites.WorldPath(w);
                if (!File.Exists(worldFile)) return Stop($"test world not found: {worldFile}");
                Directory.CreateDirectory(saves);
                File.Copy(worldFile, Path.Combine(saves, SuiteSelection.SaveFor(w) + ".sav"), overwrite: true);
                say($"[ModderLords] world {w} copied fresh -> {Path.Combine(saves, SuiteSelection.SaveFor(w) + ".sav")}");
            }
            if (options.World is { } runWorld) spWorld = SuiteSelection.SaveFor(runWorld);
            var composed = SuiteSelection.Compose("selected", chosen, (suite, i) => SuiteSelection.SinglePlayerSetup(suite, i, spWorld)) with { Loads = loads };
            var ran = await RunSinglePlayer(profile, composed, options, say, cancel);
            if (ran.Report is not null) RecordHistory(options, ran.Report, chosen, installed, singlePlayer: true, ran.ExitCode, say);
            return Collect(ran);
        }

        // Coop: each fresh world restarts the server on a fresh copy, and the player's game, started once, goes back to
        // the main menu and joins it again (docs/INGAME-TEST-HARNESS.md, "One launch, many suites"); shared suites run
        // with the suite before them. A game that cannot rejoin is closed and that suite started again from scratch.
        // Suites that can share a world do; one that fails there runs again alone, added to the end of the list.
        var launches = SuiteSelection.CoopLaunches(options.FreshWorlds ? chosen : SuiteSelection.ShareWorlds(chosen)).ToList();
        var planned = launches.Count;
        var carry = new CoopClientCarry();
        try { return await RunCoopLaunches(); }
        finally
        {
            // A game kept for a suite that never ran (cancelled, or a launch that stopped before its server started).
            if (carry.Game is { HasExited: false } waiting && !options.KeepClient)
            {
                say("[ModderLords] closing the game kept for the next suite…");
                await CloseGame(waiting);
            }
            // Not while a game kept open (--keep-client) runs: Coop's auto-join keeps the file read-only until it closes.
            if (carry.Config is { } config && !ClientLauncher.IsClientRunning()) say("[ModderLords] " + config.Restore());
            // The run folder's copy has done its work; a later run uses the one HeroWorldCache keeps.
            if (carry.HeroWorld is { } hero && !carry.HeroFromCache)
                foreach (var file in new[] { hero, SavePreparer.SessionPath(hero) })
                    try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        async Task<InGameTestResult> RunCoopLaunches()
        {
        var exit = 0;
        // What each suite's launch kept (suite → world) and reported, for the suites that continue its world.
        var keptBy = new Dictionary<string, string>(StringComparer.Ordinal);
        var valuesBy = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        var failedShared = new List<string>();
        int? JoinPortOf(int i) => launches[i].Select(p => p.JoinPort).FirstOrDefault(p => p is not null);
        string LaunchName(int i) => planned == 1 ? "selected" : $"selected-{i + 1}";
        // Every fresh world has no hero for the test player, so each join would make a character (about 35 s). When
        // enough launches start from the run's world, a setup-only launch makes one first, and the server's save of it
        // starts each of those launches instead.
        bool OnHeroWorld(int i) => StartsOnRunWorld(launches[i]);
        var runWorld = options.World ?? (WorldCreationRun.Generates(profile) ? ProfileTestWorld.Name(profile.Name) : null);
        var onHeroWorld = Enumerable.Range(0, launches.Count).Count(OnHeroWorld);
        // An earlier run's hero save serves this one while the game, the mods and the world are the ones it was made with.
        var heroCache = runWorld is null ? null : new HeroWorldCache(Path.Combine(ProfileStore.RootDir, "hero-worlds"), runWorld);
        string? HeroKey() => HeroWorldCache.Key(TestSuites.WorldPath(runWorld!), installedGame,
            typeof(InGameTestRun).Assembly.GetName().Version?.ToString() ?? "", profile.EnabledMods.Select(m => m.Id), installed,
            SteamAccounts.OnThisPc().Select(a => a.Id.ToString()));
        if (heroCache is not null && onHeroWorld > 0 && !options.NewHero && !options.NewWorld && heroCache.Find(HeroKey()) is { } keptHero)
        {
            carry.HeroWorld = keptHero;
            carry.HeroFromCache = true;
            say($"[ModderLords] using the hero save kept from an earlier run: {keptHero} (--new-hero makes a new one)");
        }
        var heroPending = heroCache is not null && carry.HeroWorld is null && onHeroWorld > 0
            && (onHeroWorld >= HeroWorldMinLaunches || options.NewHero || heroCache.AskedBefore(HeroKey()));
        bool HeroFirst(int i) => heroPending && OnHeroWorld(i);
        var n = 0;
        for (; n < launches.Count && !cancel.IsCancellationRequested; n++)
        {
            say($"[ModderLords] launch {n + 1}/{launches.Count}: {string.Join(", ", launches[n].Select(p => p.Name))}");
            var composed = SuiteSelection.Compose(LaunchName(n), launches[n], SuiteSelection.CoopSetup) with
            {
                Loads = loads, NewPlayer = StartsAsNewPlayer(launches[n]),
                PlayerCulture = launches[n].Select(p => p.PlayerCulture).FirstOrDefault(c => c is not null),
                JoinPort = JoinPortOf(n),
            };
            var launchOptions = ForLaunch(options, launches[n]);
            if (launches[n][0].After is { } after)
            {
                // The server starts on the world the suite before kept in this run, and the steps can read its values.
                if (!keptBy.TryGetValue(after, out var kept))
                {
                    say($"[ModderLords] {launches[n][0].Name} continues {after}'s world, and {after} kept none in this run (it failed before coop.saveWorld?); skipped");
                    exit = 1;
                    continue;
                }
                launchOptions = options with { World = kept, NewWorld = false };
                composed = composed with { Seed = valuesBy[after] };
            }
            if (HeroFirst(n))
            {
                heroPending = false;
                say($"[ModderLords] making this run's hero save: the server starts on {runWorld}, the player's game makes its character, and the server's save of it starts each later suite");
                carry.NextName = composed.Name;
                carry.NextJoinPort = composed.JoinPort;
                carry.MakeHero = true;
                var heroRun = SuiteSelection.Compose("hero-world", [HeroSuite], SuiteSelection.CoopSetup) with { Loads = loads };
                var made = await RunCoop(LoadProfile(options), heroRun, options, say, cancel, null, carry);
                carry.MakeHero = false;
                carry.RejoinFailed = false;
                if (carry.HeroWorld is { } madeHero && heroCache!.Keep(madeHero, HeroKey()))
                    say("[ModderLords] the hero save is kept for later runs too, until the game, a mod's version or the world changes");
                if (carry.HeroWorld is null)
                    say($"[ModderLords] no hero save was made{(made.Folder is null ? "" : $" (evidence: {made.Folder})")}; each suite makes its own character on joining");
                if (cancel.IsCancellationRequested) break;
            }
            carry.UseHero = carry.HeroWorld is not null && OnHeroWorld(n);
            var fresh = LoadProfile(options);
            var keptNow = new Dictionary<string, string>(StringComparer.Ordinal);
            carry.NextName = n + 1 < launches.Count ? (HeroFirst(n + 1) ? "hero-world" : LaunchName(n + 1)) : null;
            // The hero save launch runs on the profile's own port, whatever the suite after it asks for.
            carry.NextJoinPort = n + 1 < launches.Count && !HeroFirst(n + 1) ? JoinPortOf(n + 1) : null;
            var rejoining = carry.Game is { HasExited: false };
            var one = await RunCoop(fresh, composed, launchOptions, say, cancel, keptNow, carry);
            if (rejoining && carry.RejoinFailed && !cancel.IsCancellationRequested)
            {
                // The kept game could not join the restarted server: this suite starts again with a game of its own.
                carry.RejoinFailed = false;
                if (one.Folder is not null) say($"[ModderLords] the kept game did not rejoin (evidence: {one.Folder}); starting the game again for {launches[n][0].Name}");
                keptNow.Clear();
                one = await RunCoop(LoadProfile(options), composed, launchOptions, say, cancel, keptNow, carry);
            }
            if (one.Report is null && carry.UseHero && carry.HeroFromCache && !cancel.IsCancellationRequested)
            {
                // Never reached the map from the kept save: whether or not the save is why, no later run should trust it.
                heroCache!.Drop();
                carry.HeroWorld = null;
                carry.HeroFromCache = false;
                say("[ModderLords] the game never reached the map from the kept hero save, so it is dropped; the next launch makes its own character");
            }
            if (one.Report is not null)
            {
                reports.Add(one.Report);
                RecordHistory(options, one.Report, launches[n], installed, singlePlayer: false, one.ExitCode, say);
                foreach (var suite in launches[n])
                {
                    valuesBy[suite.Name] = one.Report.Values;
                    if (keptNow.TryGetValue(suite.Name, out var world)) keptBy[suite.Name] = world;
                }
            }
            if (one.Folder is not null) folders.Add(one.Folder);
            if (one.ExitCode != 0)
            {
                var again = one.Report is null || options.FreshWorlds ? [] : SuiteSelection.Reruns(launches[n], one.Report);
                if (again.Count == 0 || !SuiteSelection.RerunsSettle(launches[n], one.Report!)) exit = 1;
                foreach (var launch in again)
                {
                    launches.Add(launch);
                    if (launch.Count == 1) failedShared.Add(launch[0].Name);
                    say($"[ModderLords] {string.Join(", ", launch.Select(p => p.Name))}: did not pass in the shared world; running again in a fresh one");
                }
            }
            // A game just closed can still be listed for a while (a second game process shutting down after the one the
            // run killed), so give it time before deciding it was kept open. A game kept for the next suite is meant to run.
            if (carry.Game is null)
            {
                for (var i = 0; i < 60 && ClientLauncher.IsClientRunning(); i++) await Task.Delay(500, CancellationToken.None);
                if (ClientLauncher.IsClientRunning()) { say("[ModderLords] the game is still running (kept open?); the remaining launches are skipped."); return new InGameTestResult(1, reports, folders, "the game was kept open"); }
            }
        }
        if (n < launches.Count) exit = 1;   // cancelled: a suite still to run again has not passed
        // Named at the end: a suite that needs a fresh world to pass should say so, or stop depending on it.
        foreach (var name in failedShared.Distinct())
            if (reports.LastOrDefault(r => r.Suites.Any(s => s.Suite == name)) is { } last && last.Worlds.Any(w => w.Count == 1 && w[0] == name))
                say($"[ModderLords] {name}: failed in the shared world, {(last.Passed ? "PASSED" : "FAILED again")} alone in a fresh one"
                    + (last.Passed ? " (look at why: a real bug in a used world, or \"world\": \"fresh\")" : ""));
        return new InGameTestResult(exit, reports, folders, null);
        }

        InGameTestResult Collect((int ExitCode, TestReport? Report, string? Folder, string? Problem) one)
        {
            if (one.Report is not null) reports.Add(one.Report);
            if (one.Folder is not null) folders.Add(one.Folder);
            return new InGameTestResult(one.ExitCode, reports, folders, one.Problem);
        }
    }

    /// <summary>
    /// Appends a launch's suites to the results history (TestHistory): one line each, in the folder
    /// <see cref="InGameTestOptions.HistoryDir"/> names, else MODDERLORDS_TEST_HISTORY_DIR, else the tests folder.
    /// Whatever goes wrong is said and nothing more: a run never fails because its history could not be written.
    /// </summary>
    /// <param name="mods">The profile's mods and their versions (<see cref="InstalledMods"/>); null when they could not be read.</param>
    public static void RecordHistory(InGameTestOptions options, TestReport report, IReadOnlyList<TestPlan> suites,
        IReadOnlyDictionary<string, string?>? mods, bool singlePlayer, int launchExitCode, Action<string> say, string? testsFolder = null)
    {
        try
        {
            var folder = TestHistory.Folder(options.HistoryDir, testsFolder ?? Path.Combine(ProfileStore.RootDir, "tests"));
            var entries = TestHistory.Entries(report, suites, mods ?? new Dictionary<string, string?>(), singlePlayer, launchExitCode, Environment.MachineName);
            if (TestHistory.Append(folder, entries) is { } problem) say("[ModderLords] " + problem);
            else if (entries.Count > 0) say($"[ModderLords] results history: {entries.Count} suite(s) added to {Path.Combine(folder, TestHistory.FileName)}");
        }
        catch (Exception ex) { say("[ModderLords] the results history was not written: " + ex.Message); }
    }

    /// <summary>
    /// The profile's enabled mods with the versions that would load, for suite requirements; null (said) when the game
    /// cannot be found. Single player leaves Coop out, as its run does.
    /// </summary>
    /// <param name="scanned">A catalogue already scanned for this profile (the app's last Rescan), to skip a fresh scan.</param>
    public static Dictionary<string, string?>? InstalledMods(Profile profile, bool singlePlayer, Action<string> say,
        (Core.Modules.ModuleCatalog Catalog, string? GameRoot)? scanned = null)
    {
        try
        {
            var client = ClientLaunchSession.Prepare(profile, scanned);
            var mods = client.Mods.ToDictionary(m => m.Id, m => (string?)m.Version, StringComparer.OrdinalIgnoreCase);
            // A DLC the profile loads is an official module, not one of its mods; a suite can require it (War Sails).
            foreach (var dlc in client.Officials.Where(m => Core.Modules.OfficialModules.IsDlc(m.Id))) mods[dlc.Id] = dlc.Version.ToString();
            if (singlePlayer) foreach (var id in CoopIds) mods.Remove(id);
            return mods;
        }
        catch (Exception ex) { say("[ModderLords] mods: " + ex.Message); return null; }
    }

    /// <summary>
    /// Before a launch: the calls into the game that each community mod in <paramref name="plan"/> (ModderLords.Compat
    /// included) and each test module DLL in <paramref name="extraDlls"/> makes, against the installed game's
    /// assemblies (its bin folder and the bin folders of the modules the launch loads). Null when nothing is missing or
    /// the check is skipped; otherwise why the run stops, naming each DLL and what it calls that the game lacks.
    /// </summary>
    private static string? CheckApi(ClientLaunchPlan plan, IEnumerable<string> extraDlls, InGameTestOptions options, Action<string> say)
    {
        if (options.SkipApiCheck) { say("[ModderLords] game API check skipped (--skip-api-check)"); return null; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var found = ApiProblems(plan, extraDlls, out var checkedCount);
        say($"[ModderLords] game API check: {checkedCount} DLL(s) against the installed game, {found.Count} with missing calls ({clock.ElapsedMilliseconds} ms)");
        if (found.Count == 0) return null;
        foreach (var line in found) say("[ModderLords]   " + line);
        return "a mod calls into the game what this game version no longer has, so it would fail or crash in the game: "
               + string.Join(" | ", found) + " (update the mod, or run with --skip-api-check to see it fail in the game)";
    }

    /// <summary>
    /// What <see cref="CheckApi"/> finds, one line per DLL with something missing: "Mod\bin\...\X.dll: method T::M (2
    /// parameters); ...". <paramref name="checkedCount"/> is how many DLLs were checked.
    /// </summary>
    public static IReadOnlyList<string> ApiProblems(ClientLaunchPlan plan, IEnumerable<string> extraDlls, out int checkedCount)
    {
        var game = ApiIndex.Of(ApiIndex.DllsIn([Path.Combine(plan.GameRoot, "bin", "Win64_Shipping_Client"), .. plan.SelectedModules.Select(m => m.ClientBin)]));
        // Only what the game loads: the DLLs each SubModule.xml names, and what they reference beside them. Framework
        // mods ship a DLL per game version (MCM's Bannerlord.MBOptionScreen.v1.2.12.dll, ...) and load the one that
        // fits at runtime; the others would all be reported.
        var mods = plan.SelectedModules.Where(m => !m.IsOfficial).ToList();
        var dlls = mods
            .SelectMany(m => ApiCheck.LoadedDlls(m.ClientBin, m.Info.SubModules.Select(s => s.DLLName)))
            .Concat(extraDlls.Where(File.Exists)).ToList();
        // A mod's Coop adapter (ModderLords.CompatSync.Coop, Retinues.Coop, CoopWarehouses.Coop) is loaded by name only
        // once Coop is there, so nothing the SubModule.xml names references it. With Coop in the launch it runs too.
        if (plan.SelectedModules.Any(m => CoopIds.Contains(m.Id)))
            dlls.AddRange(mods.SelectMany(m => CoopAdapters(m.ClientBin)).Where(a => !dlls.Contains(a, StringComparer.OrdinalIgnoreCase)));
        checkedCount = dlls.Count;
        return ApiCheck.CheckAll(dlls, game)
            .Select(f => $"{Shorten(f.Dll, plan.SelectedModules)}: {string.Join("; ", f.Missing.Take(8))}{(f.Missing.Count > 8 ? $"; and {f.Missing.Count - 8} more" : "")}")
            .ToList();
    }

    /// <summary>The DLLs in <paramref name="bin"/> named like a Coop adapter, "*.Coop.dll".</summary>
    public static IEnumerable<string> CoopAdapters(string bin) =>
        Directory.Exists(bin) ? Directory.EnumerateFiles(bin, "*.Coop.dll") : [];

    /// <summary>"ModId\X.dll" for a DLL in a selected module's folder; the full path otherwise.</summary>
    private static string Shorten(string dll, IEnumerable<Core.Modules.DiscoveredModule> modules) =>
        modules.FirstOrDefault(m => dll.StartsWith(Path.GetFullPath(m.FolderPath), StringComparison.OrdinalIgnoreCase)) is { } owner
            ? owner.Id + "\\" + Path.GetFileName(dll)
            : dll;

    /// <summary>
    /// The game API check alone, for <c>test --api-check</c>: the profile's client launch as a single-player test run
    /// would make it (ModderLords.Compat added, Coop left out unless <paramref name="singlePlayer"/> is false), and
    /// every test module DLL this launcher has. Returns the lines found; empty when nothing is missing.
    /// </summary>
    public static IReadOnlyList<string> ApiProblemsFor(Profile profile, bool singlePlayer, Action<string> say, string? bundledRoot = null)
    {
        if (singlePlayer)
            foreach (var mod in profile.Mods.Where(m => CoopIds.Contains(m.Id) && m.Enabled)) mod.Enabled = false;
        if (!profile.Mods.Any(m => m.Id.Equals(LaunchSession.SyncModuleId, StringComparison.OrdinalIgnoreCase)))
            profile.Mods.Add(new ProfileMod { Id = LaunchSession.SyncModuleId, Role = ServerRole.AsShipped });
        var client = ClientLaunchSession.Prepare(profile);
        var stepDlls = TestSuites.Modules().Where(m => m.StepsDll is not null)
            .Select(m => Path.Combine(bundledRoot ?? LaunchSession.BundledRoot ?? AppContext.BaseDirectory, "compat", m.StepsDll!));
        var found = ApiProblems(client.Plan, stepDlls, out var count);
        say($"[ModderLords] game API check: {count} DLL(s) of {profile.Name} against {client.Plan.GameRoot}");
        return found;
    }

    /// <summary>
    /// The options a Coop launch runs with: a suite that names a test world of its own (<c>"world": "name"</c>) starts
    /// the server on it, also when the run has another (<c>--world</c>), as in single player.
    /// </summary>
    public static InGameTestOptions ForLaunch(InGameTestOptions options, IReadOnlyList<TestPlan> launch) =>
        launch[0].NamedWorld is { } own ? options with { World = own } : options;

    /// <summary>
    /// Whether a Coop launch starts from the run's world, and so can start from its hero save instead. A suite with a
    /// world of its own, one continuing a kept world (After) and one that checks the join or a new character
    /// (NewPlayer) do not.
    /// </summary>
    public static bool StartsOnRunWorld(IReadOnlyList<TestPlan> launch) =>
        launch[0].After is null && launch[0].NamedWorld is null && !launch.Any(s => s.NewPlayer);

    /// <summary>
    /// Whether a Coop launch's player must join as a new player: a suite in it says <c>"newPlayer": true</c> and the
    /// launch starts from the run's world (a profile's save or <c>--world</c>). The run's world may already list the
    /// test players (the server writes a world back with Coop's session file; a host has played on a profile's save), so
    /// they are taken out of its fresh copy. A suite's own world and a kept one (After) are used as they are: one kept
    /// with the test player's hero on purpose (<c>session/takeover-reload</c>) is why.
    /// </summary>
    public static bool StartsAsNewPlayer(IReadOnlyList<TestPlan> launch) =>
        launch[0].After is null && launch[0].NamedWorld is null && launch.Any(s => s.NewPlayer);

    /// <summary>
    /// The save a Coop run with no test world copies the profile's save to, fresh for each launch, so the server's
    /// shutdown save never lands on the profile's own: tests change the world they run on.
    /// </summary>
    public static string OwnSaveCopy(string saveName) => "mltest-own-" + saveName;

    /// <summary>Step name of the launcher's own check that a new player made a character.</summary>
    public const string NewPlayerCheckStep = "harness.newPlayer";

    /// <summary>
    /// The launcher's check for a launch whose player had to be new (<see cref="StartsAsNewPlayer"/>): a failed step
    /// when the game reached the map, its ModderLords.Compat log was read, and no character was made, so the player came
    /// back as a hero the world already had and the suite tested a returning player. Null when it passed or cannot tell.
    /// </summary>
    public static StepReport? NewPlayerCheck(TestReport report, bool gameLogSeen, bool characterStarted)
    {
        if (!gameLogSeen || characterStarted || report.Steps.Count == 0) return null;
        return new StepReport
        {
            Index = report.Steps.Max(s => s.Index) + 1,
            Step = NewPlayerCheckStep,
            Side = "launcher",
            Outcome = StepOutcome.Fail,
            Message = "a newPlayer suite's player made no character: they joined as a hero the world already had, so the suite tested a returning player",
        };
    }

    /// <summary>The launcher's own check of a suite's <see cref="TestPlan.JoinPort"/>, on side "launcher".</summary>
    public const string JoinPortCheckStep = "harness.joinPort";

    /// <summary>
    /// Whether the serving server listens on the join port its suite asked for, as a step of the report. A join alone
    /// does not show it: the game is sent to the port the launcher thinks the server is on.
    /// </summary>
    /// <param name="openPorts">The UDP ports open on this PC while the server serves.</param>
    public static StepReport JoinPortCheck(int joinPort, IReadOnlyCollection<int> openPorts, int index) => new()
    {
        Index = index,
        Step = JoinPortCheckStep,
        Side = "launcher",
        Outcome = openPorts.Contains(joinPort) ? StepOutcome.Pass : StepOutcome.Fail,
        Message = openPorts.Contains(joinPort) ? $"UDP {joinPort} is open"
            : $"nothing listens on UDP {joinPort}, the join port this suite asked for"
              + (openPorts.Contains(ServerSettings.CoopJoinPort) ? $"; UDP {ServerSettings.CoopJoinPort}, Coop's own, is open" : ""),
    };

    /// <summary>
    /// Copies each save a passed <c>game.keepWorld</c> step reported (values <c>keptSave</c> and <c>keptWorld</c>)
    /// from the game's saves into test-worlds, with a note (<c>&lt;world&gt;.kept.json</c>) saying which run made it.
    /// <c>&lt;world&gt;.json</c> is Coop's session file, so one left from a replaced world is deleted. An upgrade world is
    /// made this way on a mod's released version (decision 27).
    /// </summary>
    public static IReadOnlyList<string> KeepWorlds(TestReport report, string gameSaves, string worldsDir)
    {
        var said = new List<string>();
        foreach (var step in report.Steps.Where(s => s.Outcome == StepOutcome.Pass))
        {
            if (!step.Values.TryGetValue("keptSave", out var save) || !step.Values.TryGetValue("keptWorld", out var world)) continue;
            if (world.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || save.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                said.Add($"not keeping world \"{world}\": not a file name");
                continue;
            }
            var from = Path.Combine(gameSaves, save + ".sav");
            if (!File.Exists(from)) { said.Add($"not keeping world {world}: {from} is missing"); continue; }
            Directory.CreateDirectory(worldsDir);
            var to = Path.Combine(worldsDir, world + ".sav");
            var replaced = File.Exists(to);
            File.Copy(from, to, overwrite: true);
            File.Delete(SavePreparer.SessionPath(to));
            var note = new System.Text.Json.Nodes.JsonObject
            {
                ["world"] = world,
                ["madeBy"] = $"{report.RunId} {step.Suite}/{step.Step}".Trim(),
                ["at"] = DateTimeOffset.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
                ["versions"] = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(report.Versions)),
            };
            File.WriteAllText(Path.Combine(worldsDir, world + ".kept.json"), note.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            said.Add($"kept world {world}{(replaced ? " (replaced the one there)" : "")} -> {to}");
        }
        return said;
    }

    /// <summary>
    /// Keeps the world a passed <c>coop.saveWorld</c> step asked for (value <c>keptWorld</c>): the server's shutdown save
    /// <paramref name="serverSave"/>, copied into test-worlds with Coop's session file beside it as <c>&lt;world&gt;.json</c>
    /// (what <see cref="SavePreparer.ImportFrom"/> copies back) and a note as <c>&lt;world&gt;.kept.json</c>. Call it once
    /// the server has stopped.
    /// </summary>
    public static IReadOnlyList<string> KeepCoopWorlds(TestReport report, string serverSaves, string serverSave, string worldsDir, Dictionary<string, string>? kept = null)
    {
        var said = new List<string>();
        foreach (var step in report.Steps.Where(s => s.Outcome == StepOutcome.Pass && s.Step == "coop.saveWorld"))
        {
            if (!step.Values.TryGetValue("keptWorld", out var world)) continue;
            if (world.Length == 0 || world.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                said.Add($"not keeping world \"{world}\": not a file name");
                continue;
            }
            var from = Path.Combine(serverSaves, serverSave + ".sav");
            var session = SavePreparer.SessionPath(from);
            if (!File.Exists(from) || !File.Exists(session)) { said.Add($"not keeping world {world}: {(File.Exists(from) ? session : from)} is missing"); continue; }
            Directory.CreateDirectory(worldsDir);
            var to = Path.Combine(worldsDir, world + ".sav");
            File.Copy(from, to, overwrite: true);
            File.Copy(session, SavePreparer.SessionPath(to), overwrite: true);
            var note = new System.Text.Json.Nodes.JsonObject
            {
                ["world"] = world,
                ["madeBy"] = $"{report.RunId} {step.Suite}/{step.Step}".Trim(),
                ["from"] = from,
                ["at"] = DateTimeOffset.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
                ["versions"] = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(report.Versions)),
            };
            File.WriteAllText(Path.Combine(worldsDir, world + ".kept.json"), note.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            if (kept is not null && step.Suite.Length > 0) kept[step.Suite] = world;
            said.Add($"kept the server's shutdown save {serverSave} with its Coop session as test world {world} -> {to}");
        }
        return said;
    }

    /// <summary>
    /// Keeps the hero save launch's world: the server's shutdown save <paramref name="serverSave"/> with Coop's session
    /// file (which player plays which hero), copied to <paramref name="folder"/> once the player's game joined. Returns
    /// what was done, for the log.
    /// </summary>
    private static string KeepHeroWorld(TestReport report, string serverSave, string folder, string world, CoopClientCarry carry)
    {
        if (!report.Steps.Any(s => s.Step == "game.joined" && s.Outcome == StepOutcome.Pass)) return "no hero save: the player's game never joined";
        var session = SavePreparer.SessionPath(serverSave);
        if (!File.Exists(serverSave) || !File.Exists(session)) return $"no hero save: {(File.Exists(serverSave) ? session : serverSave)} is missing";
        try
        {
            Directory.CreateDirectory(folder);
            var to = Path.Combine(folder, world + ".sav");
            File.Copy(serverSave, to, overwrite: true);
            File.Copy(session, SavePreparer.SessionPath(to), overwrite: true);
            carry.HeroWorld = to;
            return $"hero save kept for this run -> {to}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "no hero save: " + ex.Message; }
    }

    /// <summary>
    /// The run's profile as it is on disk, with the package under test pinned again: each Coop launch loads it anew, and
    /// without the pin it would run the installed copy of the mod instead.
    /// </summary>
    private static Profile LoadProfile(InGameTestOptions options) => WithPackage(ProfileStore.Load(options.ProfileName)!, options);

    /// <summary>The profile with the package under test in place of its own copy of that mod; unchanged without one.</summary>
    public static Profile WithPackage(Profile profile, InGameTestOptions options)
    {
        if (options.PackagePin is { } pin) Pin(profile, pin.ModId, pin.Folder);
        return profile;
    }

    /// <summary>Makes the profile load a mod from this folder, in memory: the profile on disk is not changed.</summary>
    private static void Pin(Profile profile, string modId, string folder)
    {
        var mod = profile.Mods.FirstOrDefault(m => m.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (mod is null) profile.Mods.Add(mod = new ProfileMod { Id = modId, Role = ServerRole.AsShipped });
        mod.Enabled = true;
        mod.SourcePath = folder;
    }

    /// <summary>
    /// <c>--package</c>: checks the release zip; if it is fit to publish, unpacks it into
    /// %LOCALAPPDATA%\ModderLords\package-tests\&lt;Mod&gt;-&lt;version&gt;-&lt;hash&gt; and pins that copy in the profile, in memory.
    /// With no suite or modules named, the run then picks the test modules that require the mod. Null when ready; the
    /// reason to stop otherwise.
    /// </summary>
    private static string? PreparePackage(string zip, Profile profile, ref InGameTestOptions options, Action<string> say)
    {
        if (!File.Exists(zip)) return "package not found: " + zip;
        var modId = PackageCheck.ModIdOf(zip);
        var modules = modId is null ? [] : TestSuites.Modules().Where(m => m.Requires.Any(r => r.Id.Equals(modId, StringComparison.OrdinalIgnoreCase))).ToList();
        var atLeast = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, n) in modules.SelectMany(m => m.PackageAtLeast)) atLeast[path] = Math.Max(n, atLeast.GetValueOrDefault(path));
        var report = PackageCheck.Inspect(zip, modId, options.PackageVersion, atLeast);
        foreach (var line in report.ToText().Split('\n')) say("[ModderLords] " + line.TrimEnd());
        if (!report.Ok) return "the release zip is not fit to publish: " + string.Join("; ", report.Problems);
        if (options.PackageCheckOnly) return null;

        var parent = Path.Combine(ProfileStore.RootDir, "package-tests", $"{report.ModId}-{report.Version}-{report.Sha256[..8]}");
        string folder;
        try { folder = PackageCheck.Unpack(zip, report.ModId!, parent); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return "could not unpack the release zip: " + ex.Message; }
        options = options with { PackagePin = (report.ModId!, folder) };
        Pin(profile, report.ModId!, folder);
        say($"[ModderLords] package unpacked to {folder}; this run loads {report.ModId} from there");
        if (options.Suite is null && options.Modules is null)
        {
            if (modules.Count == 0) return $"no test module requires {report.ModId}, so there is nothing to run the package against (name --modules or --suite)";
            options = options with { Modules = modules.Select(m => m.Id).ToList() };
            say("[ModderLords] testing it with " + string.Join(", ", modules.Select(m => m.Id)));
        }
        return null;
    }

    /// <summary>
    /// The game version a kept test world was saved on: the save's own header ("v1.5.7.125802"), else the version
    /// its note recorded when it was kept (versions.game.game); null when neither says.
    /// </summary>
    public static string? WorldSavedOn(string worldsDir, string world)
    {
        if (Core.Saves.SaveHeaderReader.TryRead(Path.Combine(worldsDir, world + ".sav"), out _) is { ApplicationVersion: { Length: > 0 } fromHeader })
            return fromHeader;
        // Single-player worlds kept before the note was named .kept.json have it as <world>.json.
        foreach (var name in new[] { world + ".kept.json", world + ".json" })
        {
            try
            {
                var note = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(worldsDir, name)));
                if (note?["versions"]?["game"]?["game"]?.GetValue<string>() is { Length: > 0 } fromNote) return fromNote;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { }
        }
        return null;
    }

    /// <summary>The test worlds kept under test-worlds, by name.</summary>
    public static IReadOnlyList<string> TestWorlds() =>
        Directory.Exists(TestSuites.WorldsDir)
            ? Directory.EnumerateFiles(TestSuites.WorldsDir, "*.sav").Select(Path.GetFileNameWithoutExtension).OfType<string>().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList()
            : [];

    /// <summary>
    /// A Coop test run: the smoke test's server and join, then the plan's steps inside both games, driven through a run
    /// folder, with a pass/fail per step.
    /// </summary>
    /// <summary>
    /// The suites' modules' own step DLLs, from the compat folder next to this launcher (decision 30); a problem when
    /// one is missing.
    /// </summary>
    private static (List<ModuleLoad> Loads, string? Problem) ModuleLoads(IEnumerable<TestPlan> plans, InGameTestOptions options)
    {
        var loads = new List<ModuleLoad>();
        foreach (var m in plans.Select(p => TestSuites.Module(p.Module)).Where(m => m?.StepsDll is not null).Distinct())
        {
            if (MissingStepsDll(m!, options.BundledRoot) is { } missing)
                return (loads, $"test module {m!.Id}: {missing} is missing (is it built into the compat folder?)");
            loads.Add(new ModuleLoad(m!.Id, StepsDllPath(m, options.BundledRoot), m.StepsType!, m.Requires.Select(r => r.Id).ToList()));
        }
        return (loads, null);
    }

    private static string StepsDllPath(TestModule m, string? bundledRoot) =>
        Path.Combine(bundledRoot ?? LaunchSession.BundledRoot ?? AppContext.BaseDirectory, "compat", m.StepsDll!);

    /// <summary>
    /// Where a module's step DLL should be, when this build lacks it; null when it is there or the module has none.
    /// Such a DLL is built only on a PC with its mod installed (Directory.Build.props), so a release can lack it.
    /// </summary>
    public static string? MissingStepsDll(TestModule m, string? bundledRoot = null) =>
        m.StepsDll is null || File.Exists(StepsDllPath(m, bundledRoot)) ? null : StepsDllPath(m, bundledRoot);

    /// <summary>
    /// The player's game carried from one launch of a Coop run to the next: the server restarts on each fresh world,
    /// the game stays open at the main menu and joins it again.
    /// </summary>
    private sealed class CoopClientCarry
    {
        /// <summary>The next launch's plan name, so this launch hands its game over to it; null on the last launch.</summary>
        public string? NextName { get; set; }
        /// <summary>The next launch's own join port (<see cref="TestPlan.JoinPort"/>); null for the profile's.</summary>
        public int? NextJoinPort { get; set; }
        /// <summary>The game kept at the main menu, already told to go on in <see cref="Next"/>'s run folder.</summary>
        public System.Diagnostics.Process? Game { get; set; }
        public FileTestRunChannel.Reservation? Next { get; set; }
        /// <summary>engine_config.txt before the run's first game started; put back once the last game closes.</summary>
        public EngineConfigGuard? Config { get; set; }
        /// <summary>The kept game never got back onto the map: the caller starts this launch again with a new game.</summary>
        public bool RejoinFailed { get; set; }
        /// <summary>
        /// The run's hero save: the run's world as the server saved it just after the test player's character was made
        /// (a .sav with Coop's session file beside it, in the launch's run folder); null until made.
        /// </summary>
        public string? HeroWorld { get; set; }
        /// <summary><see cref="HeroWorld"/> is an earlier run's (<see cref="HeroWorldCache"/>): not this run's to delete.</summary>
        public bool HeroFromCache { get; set; }
        /// <summary>This launch is the setup-only one that makes <see cref="HeroWorld"/>.</summary>
        public bool MakeHero { get; set; }
        /// <summary>This launch's server starts on a fresh copy of <see cref="HeroWorld"/> instead of the plain world.</summary>
        public bool UseHero { get; set; }
    }

    /// <summary>
    /// A hero save costs a launch of its own (a server start and a character); it pays when at least this many launches
    /// start from it, each skipping its character creation.
    /// </summary>
    private const int HeroWorldMinLaunches = 3;

    /// <summary>The hero save launch's one suite, after the usual Coop setup (on the map, joined, paused).</summary>
    private static readonly TestPlan HeroSuite = new()
    {
        Name = "hero",
        Api = TestPlan.SupportedApi,
        Mode = SuiteMode.Coop,
        Steps = [new PlanStep { Id = "game.whoAmI", Side = "client:1", As = "me" }],
    };

    /// <summary>How long a kept game may take to answer the next run's hello once the launcher asks it to join.</summary>
    private static readonly TimeSpan JoinHelloTimeout = TimeSpan.FromMinutes(2);

    /// <summary>How long the player's game may take to leave to the main menu between suites.</summary>
    private static readonly TimeSpan LeaveTimeout = TimeSpan.FromMinutes(4);

    private static async Task CloseGame(System.Diagnostics.Process game)
    {
        try { game.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
        try { await game.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token); } catch (OperationCanceledException) { }
    }

    /// <param name="kept">Filled with each suite's kept world (suite → test world) when its <c>coop.saveWorld</c> passed.</param>
    /// <param name="carry">
    /// The run's player's game between launches: reused when one is kept, handed on at the end when there is a next
    /// launch; null for a run of one launch.
    /// </param>
    private static async Task<(int ExitCode, TestReport? Report, string? Folder, string? Problem)> RunCoop(Profile profile, TestPlan testPlan,
        InGameTestOptions options, Action<string> say, CancellationToken cancel, Dictionary<string, string>? kept = null, CoopClientCarry? carry = null)
    {
        (int, TestReport?, string?, string?) Stop(string problem)
        {
            say("[ModderLords] " + problem);
            // A game kept for this launch was told to run here: it cannot serve the next one.
            if (carry?.Game is { } waiting)
            {
                if (!waiting.HasExited) CloseGame(waiting).GetAwaiter().GetResult();
                carry.Game = null;
                carry.Next = null;
                if (carry.Config is { } config) say("[ModderLords] " + config.Restore());
            }
            return (2, null, null, problem);
        }
        async Task CloseAndRestore(System.Diagnostics.Process? game)
        {
            if (game is { HasExited: false }) await CloseGame(game);
            if (carry?.Config is { } config) say("[ModderLords] " + config.Restore());
        }
        if (profile.Server.Password.Length > 0) return Stop("This server has a password, and Coop's automatic join cannot send one. Clear it for the test.");
        if (testPlan.JoinPort is { } joinPort)
        {
            // In memory only, as the save name below. Steam off: a server hidden on Steam stays on Coop's own port.
            profile.Server.JoinPort = joinPort;
            profile.Server.Steam = false;
            say($"[ModderLords] this launch's server uses join port {joinPort}, with Steam off");
        }
        var paths = options.Paths ?? LaunchSession.ResolvePaths(profile);

        // Every run starts from the same world, copied fresh over the last run's copy.
        var world = options.World ?? testPlan.World;

        // A profile whose world is generated (TAOM, or the Host tab's tick box) gets a test world of its own, generated
        // once with the Host tab's code and kept under test-worlds; from then on it is a named world like any other.
        // The profile's own save is left alone.
        if (world is null && WorldCreationRun.Generates(profile))
        {
            world = ProfileTestWorld.Name(profile.Name);
            var mods = profile.EnabledMods.Select(m => m.Id).ToList();
            if (ProfileTestWorld.Stale(TestSuites.WorldsDir, world, mods, options.NewWorld) is { } why)
            {
                var generated = "mltest-" + world;
                say($"[ModderLords] {why}: generating '{world}' with this profile's mods, as the Host tab does; a large mod set takes several minutes");
                try
                {
                    // Creation only runs when the save is missing; this name is the harness's own copy.
                    foreach (var file in new[] { SavePreparer.SavePath(paths, generated), SavePreparer.SessionPath(SavePreparer.SavePath(paths, generated)) })
                        if (File.Exists(file)) File.Delete(file);
                    profile.SaveName = generated;
                    var creating = LaunchSession.Prepare(profile, allowWorldCreation: true);
                    foreach (var m in creating.Messages) say("[ModderLords] " + m);
                    await WorldCreationRun.RunAsync(creating, generated, profile.Server, Path.Combine(ProfileStore.RootDir, "logs"),
                        m => say("[ModderLords] " + m),
                        new WorldCreationRun.Hooks
                        {
                            Line = line =>
                            {
                                if (line.Text.Contains("worldcreate:", StringComparison.OrdinalIgnoreCase)) say("[ModderLords] " + line.Text.Trim());
                            },
                        }, cancel);
                    var keptAt = ProfileTestWorld.Keep(SavePreparer.SavePath(paths, generated), TestSuites.WorldsDir, world, mods);
                    say($"[ModderLords] test world kept -> {keptAt}");
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    return Stop("could not generate the test world: " + ex.Message);
                }
            }
        }

        if (world is not null)
        {
            var hero = carry is { UseHero: true, HeroWorld: { } heroSave } ? heroSave : null;
            var worldFile = hero ?? TestSuites.WorldPath(world);
            if (!File.Exists(worldFile)) return Stop($"test world not found: {worldFile} (put a .sav there, with its co-op session file beside it)");
            CharacterTakeover? takeover = null;
            if (testPlan.Takeover)
            {
                if (SteamAccounts.OnThisPc().FirstOrDefault() is not { } account)
                    return Stop("this suite has the test player take over the world's character, and no Steam account was found on this PC");
                takeover = new CharacterTakeover(account.Id, account.Name);
            }
            try
            {
                // The last run's copy is only a copy: replaced, not kept beside it.
                var imported = SavePreparer.ImportFrom(worldFile, paths, "mltest-" + world, overwrite: true, testCopy: true, takeover: takeover);
                foreach (var w in imported.Warnings) say("[ModderLords] WARNING " + w);
                say(hero is null
                    ? $"[ModderLords] world {world} copied fresh -> {imported.SavePath}"
                    : $"[ModderLords] world {world} with the test player's hero copied fresh from the hero save -> {imported.SavePath}");
            }
            catch (Exception ex) { return Stop("could not copy the test world: " + ex.Message); }
            profile.SaveName = "mltest-" + world;
        }
        else if (!string.IsNullOrWhiteSpace(profile.SaveName))
        {
            // No test world: the profile's save, copied fresh like one. Run in place, the server's shutdown save (and
            // Coop's session file, with the test players in it) would be written back over the profile's own, and the
            // next run would start from that.
            try
            {
                var copy = OwnSaveCopy(profile.SaveName);
                var own = SavePreparer.SavePath(paths, profile.SaveName);
                if (File.Exists(own))
                {
                    var imported = SavePreparer.ImportFrom(own, paths, copy, overwrite: true, testCopy: true);
                    foreach (var w in imported.Warnings) say("[ModderLords] WARNING " + w);
                    say($"[ModderLords] the profile's save {profile.SaveName} copied fresh -> {imported.SavePath}; the profile's own is left alone");
                }
                else
                {
                    // No save yet: the launch makes the copy from Coop's template, as it would have made the profile's.
                    var stale = SavePreparer.SavePath(paths, copy);
                    foreach (var file in new[] { stale, SavePreparer.SessionPath(stale) }) File.Delete(file);
                }
                profile.SaveName = copy;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                return Stop("could not copy the profile's save: " + ex.Message);
            }
        }

        // A launch whose player must be new: the test players come out of the fresh copy's session file, whatever
        // earlier runs (or a host playing on the save) left in it.
        var newPlayer = StartsAsNewPlayer([testPlan]);
        if (newPlayer)
        {
            try
            {
                var accounts = SteamAccounts.OnThisPc().Select(a => a.Id).ToList();
                var dropped = SavePreparer.DropTestPlayers(SavePreparer.SessionPath(SavePreparer.SavePath(paths, profile.SaveName)), accounts);
                if (dropped.Count > 0)
                    say($"[ModderLords] new player: took {dropped.Count} test player(s) out of this world's co-op session file ({string.Join(", ", dropped)}), so the player makes a character"
                        + (accounts.Count == 0 ? "; no Steam account was found on this PC, so every player was taken out" : ""));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                return Stop("could not take the test players out of the world's co-op session file: " + ex.Message);
            }
        }

        LaunchSession.Prepared prepared;
        try { prepared = LaunchSession.Prepare(profile); }
        catch (InvalidOperationException ex) { return Stop(ex.Message); }
        if (ServerModuleListCheck.Problem(prepared.Plan.ModuleIds, prepared.Selections.Select(s => s.Module.Id),
                prepared.Catalog.ForeignServerModules) is { } unrequested)
        {
            foreach (var m in prepared.Messages) say("[ModderLords] " + m);
            return Stop(unrequested);
        }
        // A game kept from the launch before waits at the main menu for this run's folder, which it was told about.
        var keptGame = carry?.Game is { HasExited: false } carried && carry.Next is not null ? carried : null;
        var testsRoot = Path.Combine(ProfileStore.RootDir, "tests");
        var channel = FileTestRunChannel.Create(testsRoot, testPlan, DateTimeOffset.Now, keptGame is not null ? carry!.Next : null);
        say($"[ModderLords] test run {channel.RunId} -> {channel.Folder}");
        foreach (var m in prepared.Messages) say("[ModderLords] " + m);
        if (!prepared.Selections.Any(sel => sel.Module.Id.Equals(LaunchSession.SyncModuleId, StringComparison.OrdinalIgnoreCase)))
            return Stop($"the test agent lives in {LaunchSession.SyncModuleId}, which this profile does not load.");
        // The kept game has it loaded: its files are in use, and the first launch installed them.
        if (keptGame is null) say("[ModderLords] " + ClientModuleInstaller.Ensure(ClientLauncher.ResolveGameRoot(profile)).Message);
        if (carry is not null) carry.Config ??= new EngineConfigGuard(EngineConfigGuard.DefaultPath);
        // client:2 and up: more players' games on this PC, started with client:1 and closed with this launch. Such a
        // launch hands no game on to the next.
        var extraSides = Enumerable.Range(2, Math.Max(0, testPlan.Clients - 1)).Select(n => "client:" + n.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var extras = new List<(string Side, System.Diagnostics.Process Game)>();
        // Nor does one before a launch on another join port: a kept game joins only the address it was started with.
        var handOver = carry?.NextName is not null && extraSides.Count == 0 && carry.NextJoinPort == testPlan.JoinPort;
        ClientLaunchSession.Prepared client;
        try { client = ServerMatchedClient.Prepare(prepared, profile); }
        catch (Exception ex) { return Stop("client plan: " + ex.Message); }
        if (CheckApi(client.Plan, testPlan.Loads.Select(l => l.Dll), options, say) is { } broken) return Stop(broken);
        // The copies picked for each side, hashed now, for mods.fingerprint to check the loaded copies against.
        foreach (var line in PickedCopies.Write(channel.Folder, "server", prepared.Selections.Select(s => s.Module))
            .Concat(PickedCopies.Write(channel.Folder, "client:1", client.Plan.SelectedModules, client.Plan.ExcludedFolders))
            .Concat(extraSides.SelectMany(side => PickedCopies.Write(channel.Folder, side, client.Plan.SelectedModules, client.Plan.ExcludedFolders))))
            say("[ModderLords] picked " + line);
        // The switch reaches the server through its own launch plan only, never this process's environment, so the
        // player's game (started from here) cannot inherit it and no ordinary Host launch can carry it.
        var serverPlan = prepared.Plan.WithEnvironment(FileTestRunChannel.ServerVariable, channel.SwitchValue("server"));
        var serverDump = new ServerDump(channel.Folder);
        foreach (var (name, value) in serverDump.Environment) serverPlan = serverPlan.WithEnvironment(name, value);

        string? gameGone = null;
        EngineProcess? engine = null;
        // Rejoining: Coop's join failing ends the wait for the map at once, rather than at the smoke test's timeouts.
        using var joinFailed = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        // The server and the player's game write crash reports to the same folder; either one crashing ends the run.
        var crash = new CrashWatch(ServerPaths.CrashesDir)
        {
            WhoIs = pid => engine?.ProcessId?.ToString(System.Globalization.CultureInfo.InvariantCulture) == pid ? "the server"
                : extras.FirstOrDefault(e => e.Game.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == pid).Side is { } extraSide ? extraSide + "'s game"
                : "the game",
        };
        // An extra player's game that exits ends the run as the first one's would.
        string? ExtraGone()
        {
            foreach (var (side, game) in extras)
                if (game.HasExited) return $"{side}'s game exited (code {game.ExitCode})";
            return null;
        }
        // The server's own exit names its cause (an access violation, say); its watchdog log may say nothing yet.
        string? ServerGone() => engine is { Exited.IsCompleted: true } e
            ? $"the server exited during the step: {ExitCodeExplainer.Explain(e.Exited.Result)}"
            : null;
        // A crashed server is kept alive while it writes its dump, so it has not exited yet: say so at once rather than
        // waiting out the step as a game that "may have crashed or hung".
        string? ServerDumping() => serverDump.Writing ? $"the server crashed (its dump is being written to {serverDump.Folder})" : null;
        // Every game starts and joins at once, so a later player's game may still be making its character when client:1
        // is on the map: their hellos get longer.
        var sequencerOptions = extraSides.Count == 0 ? new TestSequencerOptions() : new TestSequencerOptions { HelloTimeout = TimeSpan.FromMinutes(6) };
        var sequencer = new TestSequencer(channel, sequencerOptions) { Abort = () => gameGone ?? ServerGone() ?? ServerDumping() ?? ExtraGone() ?? crash.Check() };
        sequencer.Progress += line => say("[test] " + line);
        Task<TestReport>? testRun = null;
        var runner = new Core.Smoke.SmokeRunner(new Core.Smoke.SmokeOptions
        {
            GameRoot = client.GameRoot,
            JoinPort = profile.Server.JoinPortInUse,
            SteadyFor = TimeSpan.Zero,
            // Still wait for the server to list the player on the map, but not the 15 s guess after it: the run's setup
            // waits for Coop's own join-finished signal on the player's game.
            JoinSettle = TimeSpan.Zero,
            CloseClientWhenDone = !options.KeepClient && !handOver,
            ClientAlreadyRunning = keptGame is not null,
            EngineConfig = carry?.Config,
            ReportRoot = channel.Folder,
            // No time command: the steps pause the campaign themselves (game.pause), so the numbers they read hold still.
            SendServerCommand = null,
            ServerAlive = () => engine is not { IsRunning: false },
            ExtraLaunchArguments = [FileTestRunChannel.ClientArgument, channel.SwitchValue("client:1")],
            // Handing over, the run is ended after the game has left (the sequencer's End below).
            WhileOnMap = token => testRun = sequencer.RunAsync(testPlan, channel.RunId, cancel, end: !handOver),
        });
        runner.Progress += line => say("[smoke] " + line);

        using var testLogWriter = new StreamWriter(Path.Combine(channel.Folder, "server-console.log")) { AutoFlush = true };
        using var server = EngineProcess.Start(serverPlan);
        engine = server;
        server.LineReceived += line =>
        {
            runner.ServerLine(line.Text);
            serverDump.Observe(line.Text);
            lock (testLogWriter) testLogWriter.WriteLine($"{line.At:HH:mm:ss.fff} {line.Text}");
        };
        _ = server.Exited.ContinueWith(t => runner.ServerExited(t.Result), TaskScheduler.Default);
        // A backstop beside the runner's own checks: once the server has gone, the wait for the map ends within 90 s
        // whatever the runner is doing.
        _ = server.Exited.ContinueWith(_ => { try { joinFailed.CancelAfter(TimeSpan.FromSeconds(90)); } catch (ObjectDisposedException) { } }, TaskScheduler.Default);

        using var windowWatch = new CancellationTokenSource();
        var responder = CrashResponder.RunAsync(crash, () => serverDump.Writing, say, windowWatch.Token);
        Task? joinWatch = null;
        if (carry is not null) { carry.Game = null; carry.Next = null; }
        StepReport? portCheck = null;
        var smokeReport = await runner.RunAsync(args =>
        {
            // The server is serving now, and it may be gone by the time the steps are done.
            if (testPlan.JoinPort is { } wanted)
            {
                portCheck = JoinPortCheck(wanted, System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Select(e => e.Port).ToHashSet(), 0);
                say($"[ModderLords] join port: {portCheck.Message}");
            }
            // The other players' games start beside client:1 with the same join, each with its own side in the switch.
            foreach (var side in extraSides)
            {
                var own = args.Select(a => a == channel.SwitchValue("client:1") ? channel.SwitchValue(side) : a).ToList();
                var extra = ClientLaunchSession.Start(client.Plan with { ExtraArguments = own }, note => say($"[ModderLords] {side}: {note}"), TestGameWindow.StartFor(options.Minimized));
                extras.Add((side, extra));
                say($"[ModderLords] {side}'s game started (pid {extra.Id})");
                _ = TestGameWindow.Watch(extra, options.Minimized, note => say($"[ModderLords] {side}: {note}"), windowWatch.Token);
            }
            if (keptGame is not null)
            {
                // The server is serving: the kept game joins it as Coop's own automatic join would at start.
                say("[ModderLords] the game kept from the last suite joins the restarted server");
                channel.Send(new System.Text.Json.Nodes.JsonObject
                {
                    ["op"] = "step", ["seq"] = 0, ["side"] = "client:1", ["step"] = "coop.join",
                    ["args"] = new System.Text.Json.Nodes.JsonObject(), ["timeoutMs"] = (long)TimeSpan.FromMinutes(10).TotalMilliseconds,
                }.ToJsonString());
                joinWatch = WatchJoin(channel.Folder, say, joinFailed, windowWatch.Token);
                _ = TestGameWindow.Watch(keptGame, options.Minimized, note => say("[ModderLords] " + note), windowWatch.Token);
                return keptGame;
            }
            var started = ClientLaunchSession.Start(client.Plan with { ExtraArguments = args }, note => say("[ModderLords] " + note), TestGameWindow.StartFor(options.Minimized));
            _ = TestGameWindow.Watch(started, options.Minimized, note => say("[ModderLords] " + note), windowWatch.Token);
            return started;
        }, joinFailed.Token);
        // The game or server may have gone before the steps finished; the step waiting is then reported as such.
        gameGone = "the game or the server exited before the step finished";
        var testReport = testRun is null ? null : await testRun;
        // A game kept open is the player's from here.
        windowWatch.Cancel();
        if (joinWatch is not null) await joinWatch;
        var game = runner.Client ?? keptGame;
        if (keptGame is not null && testReport is null && carry is not null)
        {
            // The kept game never got back onto the map: no step of this suite ran, so the caller runs it again with a
            // game of its own.
            carry.RejoinFailed = true;
            sequencer.End();
            await CloseAndRestore(game);
        }
        else if (handOver)
        {
            // Between suites: the game leaves to the main menu while the server still runs, then is told where the next
            // suite's run will be. Anything that went wrong closes it instead, and the next suite starts its own.
            gameGone = null;
            var fit = testReport is not null && game is { HasExited: false } && crash.CrashedSides().Count == 0 && !server.Exited.IsCompleted;
            var leave = fit ? await sequencer.RunStepAsync("client:1", "coop.leave", LeaveTimeout, cancel) : null;
            if (leave?.Outcome == StepOutcome.Pass)
            {
                var next = FileTestRunChannel.Reserve(testsRoot, carry!.NextName!, DateTimeOffset.Now);
                sequencer.End("client:1", next);
                carry.Game = game;
                carry.Next = next;
                say("[ModderLords] the game left to the main menu; it stays open for the next suite");
            }
            else
            {
                sequencer.End();
                if (leave is not null) say($"[ModderLords] the game could not leave to the main menu ({leave.Outcome}: {leave.Message}); closing it, the next suite starts its own");
                await CloseAndRestore(game);
            }
        }
        // The other players' games close with the launch (kept only when asked), and each one's ModderLords log is kept.
        foreach (var (side, extra) in extras)
        {
            if (options.KeepClient && !extra.HasExited) say($"[ModderLords] {side}'s game was left running, as asked");
            else if (!extra.HasExited) await CloseGame(extra);
            if (KeepExtraLog(side, channel.Folder) is { } keptLog) say($"[ModderLords] {side}'s log kept: {keptLog}");
        }
        // A player who had to be new and made no character came back as a hero the world had: the report fails.
        if (newPlayer && testReport is not null && NewPlayerCheck(testReport, smokeReport.GameLogSeen, smokeReport.CharacterStarted) is { } notNew)
            testReport = testReport with { Steps = [.. testReport.Steps, notNew] };
        if (portCheck is not null && testReport is { Steps.Count: > 0 })
            testReport = testReport with { Steps = [.. testReport.Steps, portCheck with { Index = testReport.Steps.Max(s => s.Index) + 1 }] };
        say("");
        say(smokeReport.ToText());
        if (testReport is null) say("[ModderLords] the game never reached the campaign map, so no step ran; see the smoke report above.");
        else
        {
            await File.WriteAllTextAsync(Path.Combine(channel.Folder, "report.json"), testReport.ToJson(), CancellationToken.None);
            await File.WriteAllTextAsync(Path.Combine(channel.Folder, "report.txt"), testReport.ToText(), CancellationToken.None);
            say(testReport.ToText());
        }
        // A crashed server writes its dump before anything may close it; then the crash prompts are answered.
        await serverDump.WaitAsync(() => !server.Exited.IsCompleted, say);
        await responder;
        if (crash.CrashedSides().Count > 0 && CrashPrompt.AnswerNo() is > 0 and var answered)
            say($"[ModderLords] answered {answered} crash prompt(s) with No; the engine logs are kept in the run folder");
        if (server.Exited.IsCompleted && server.Exited.Result != 0)
            say($"[ModderLords] the server exited: {ExitCodeExplainer.Explain(server.Exited.Result)}");
        foreach (var side in crash.CrashedSides()) say($"[ModderLords] {side} crashed in this run");
        foreach (var file in crash.CopyLogs(channel.Folder)) say("[ModderLords] crash log kept: " + file);
        foreach (var file in serverDump.Files()) say($"[ModderLords] server dump kept: {file} (open with dotnet-dump analyze; clrstack -all)");
        say($"[ModderLords] evidence and logs: {channel.Folder}");
        if (options.KeepServer && !handOver && !server.Exited.IsCompleted)
        {
            // Kept for a person to play on: this process stays and keeps reading the server's output (a pipe nobody
            // reads fills up and stalls the server), and the server still dies with it. Ends when the server exits;
            // Ctrl+C (or ending the task) stops the server instead.
            say($"[ModderLords] suites done ({(testReport?.Passed == true ? "pass" : "not passed")}); the server keeps running until it exits or this is stopped (Ctrl+C)");
            try { await server.Exited.WaitAsync(cancel); }
            catch (OperationCanceledException) { }
            say(server.Exited.IsCompleted ? "[ModderLords] the kept server exited" : "[ModderLords] stopped; stopping the kept server…");
        }
        if ((!options.KeepServer || handOver || cancel.IsCancellationRequested) && !server.Exited.IsCompleted)
        {
            say("[ModderLords] stopping the server…");
            await server.StopAsync(TimeSpan.FromSeconds(60));
        }
        // The world a coop.saveWorld step asked to keep is the server's shutdown save, so it is copied once the server
        // has stopped (and a server kept running has saved nothing yet).
        if (testReport is not null && server.Exited.IsCompleted)
            foreach (var line in KeepCoopWorlds(testReport, paths.SavesDir, profile.SaveName, TestSuites.WorldsDir, kept)) say("[ModderLords] " + line);
        if (carry is { MakeHero: true } && world is not null && testReport is not null && server.Exited.IsCompleted)
            say("[ModderLords] " + KeepHeroWorld(testReport, SavePreparer.SavePath(paths, profile.SaveName), Path.Combine(channel.Folder, "hero-world"), world, carry));
        // Both reports count: steps that pass in a game that then crashed, or where Coop logged a fatal error, still fail.
        var passed = testReport?.Passed == true && smokeReport.Overall != Core.Smoke.SmokeVerdict.Fail;
        return (passed ? 0 : 1, testReport, channel.Folder, testReport is not null ? null
            : portCheck is { Outcome: StepOutcome.Fail } ? "the game never reached the campaign map: " + portCheck.Message : "the game never reached the campaign map");
    }

    /// <summary>
    /// Copies client:N's own ModderLords log (ModLogs\ModderLords.Compat-client-N.log, named so by the game itself in a
    /// test run) into the run folder; null when there is none.
    /// </summary>
    private static string? KeepExtraLog(string side, string folder)
    {
        var name = "ModderLords.Compat-" + side.Replace(':', '-') + ".log";
        var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord", "Configs", "ModLogs", name);
        if (!File.Exists(log)) return null;
        try { File.Copy(log, Path.Combine(folder, name), overwrite: true); return Path.Combine(folder, name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Watches the kept game's <c>coop.join</c> (sent with seq 0, outside the plan) in the run folder, and cancels
    /// <paramref name="failed"/> when it fails, so the wait for the map ends and the suite is started again.
    /// </summary>
    private static async Task WatchJoin(string folder, Action<string> say, CancellationTokenSource failed, CancellationToken stop)
    {
        var tail = new Core.Smoke.LogTail(Path.Combine(folder, FileTestRunChannel.ResultsFile("client:1")), fromStart: true);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var hello = false;
        while (!stop.IsCancellationRequested && !failed.IsCancellationRequested)
        {
            // The kept game reads run.json within a frame of it appearing; one that has not answered by now never will
            // (its agent stopped), and the smoke test's own limits would wait out a still-busy game for 20 minutes.
            if (!hello && clock.Elapsed > JoinHelloTimeout)
            {
                say($"[ModderLords] the kept game never joined this run (no hello within {JoinHelloTimeout.TotalSeconds:F0} s)");
                failed.Cancel();
                return;
            }
            foreach (var line in tail.ReadNew())
            {
                System.Text.Json.Nodes.JsonNode? node;
                try { node = System.Text.Json.Nodes.JsonNode.Parse(line); }
                catch (System.Text.Json.JsonException) { continue; }
                if (node?["op"]?.ToString() == "hello") hello = true;
                if (node?["op"]?.ToString() != "result" || node["seq"]?.ToString() != "0") continue;
                if (node["status"]?.ToString() == "pass") { say("[ModderLords] the kept game joined the restarted server"); return; }
                say($"[ModderLords] the kept game could not join: {node["message"]}");
                failed.Cancel();
                return;
            }
            try { await Task.Delay(500, stop); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// A single-player test run: the profile's game with ModderLords.Compat (where the test agent lives) and without Coop,
    /// started with the test switch on side "game". The run's own steps load or create the world from the main menu.
    /// </summary>
    private static async Task<(int ExitCode, TestReport? Report, string? Folder, string? Problem)> RunSinglePlayer(Profile profile, TestPlan testPlan,
        InGameTestOptions options, Action<string> say, CancellationToken cancel)
    {
        (int, TestReport?, string?, string?) Stop(string problem) { say("[ModderLords] " + problem); return (2, null, null, problem); }
        // In memory only: the profile on disk is not changed.
        foreach (var mod in profile.Mods.Where(m => CoopIds.Contains(m.Id) && m.Enabled))
        {
            mod.Enabled = false;
            say($"[ModderLords] single player: {mod.Id} is left out of this run");
        }
        if (profile.Mods.FirstOrDefault(m => m.Id.Equals(LaunchSession.SyncModuleId, StringComparison.OrdinalIgnoreCase)) is { } sync) sync.Enabled = true;
        else profile.Mods.Add(new ProfileMod { Id = LaunchSession.SyncModuleId, Role = ServerRole.AsShipped });
        say("[ModderLords] " + ClientModuleInstaller.Ensure(ClientLauncher.ResolveGameRoot(profile)).Message);

        ClientLaunchSession.Prepared client;
        try { client = ClientLaunchSession.Prepare(profile); }
        catch (Exception ex) { return Stop("client plan: " + ex.Message); }
        foreach (var m in client.Messages) say("[ModderLords] " + m);
        if (CheckApi(client.Plan, testPlan.Loads.Select(l => l.Dll), options, say) is { } broken) return Stop(broken);

        var channel = FileTestRunChannel.Create(Path.Combine(ProfileStore.RootDir, "tests"), testPlan, DateTimeOffset.Now);
        say($"[ModderLords] single-player test run {channel.RunId} -> {channel.Folder}");
        foreach (var line in PickedCopies.Write(channel.Folder, TestPlan.GameSide, client.Plan.SelectedModules, client.Plan.ExcludedFolders))
            say("[ModderLords] picked " + line);
        var plan = client.Plan with { ExtraArguments = [FileTestRunChannel.ClientArgument, channel.SwitchValue(TestPlan.GameSide)] };
        say("[ModderLords] " + plan.Describe());

        var crash = new CrashWatch(ServerPaths.CrashesDir);
        System.Diagnostics.Process game;
        try { game = ClientLaunchSession.Start(plan, note => say("[ModderLords] " + note), TestGameWindow.StartFor(options.Minimized)); }
        catch (Exception ex) { return Stop("could not start the game: " + ex.Message); }
        using var windowWatch = new CancellationTokenSource();
        _ = TestGameWindow.Watch(game, options.Minimized, note => say("[ModderLords] " + note), windowWatch.Token);
        var responder = CrashResponder.RunAsync(crash, () => false, say, windowWatch.Token);

        // The run starts at launch here, not on the map as in Coop, so the hello waits out the game's start-up; a game
        // that exits or crashes on the way ends the wait sooner.
        var sequencer = new TestSequencer(channel, new TestSequencerOptions { HelloTimeout = TimeSpan.FromMinutes(10) })
        {
            Abort = () => game.HasExited ? $"the game exited (code {game.ExitCode})" : crash.Check(),
        };
        sequencer.Progress += line => say("[test] " + line);
        var testReport = await sequencer.RunAsync(testPlan, channel.RunId, cancel);
        windowWatch.Cancel();
        await responder;
        if (crash.CrashedSides().Count > 0 && CrashPrompt.AnswerNo() is > 0 and var answered)
            say($"[ModderLords] answered {answered} crash prompt(s) with No; the engine logs are kept in the run folder");

        await File.WriteAllTextAsync(Path.Combine(channel.Folder, "report.json"), testReport.ToJson(), CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(channel.Folder, "report.txt"), testReport.ToText(), CancellationToken.None);
        say("");
        say(testReport.ToText());
        say($"[ModderLords] evidence and logs: {channel.Folder}");
        foreach (var line in KeepWorlds(testReport, Path.Combine(GamePaths.UserDataDir(), "Game Saves"), TestSuites.WorldsDir))
            say("[ModderLords] " + line);

        foreach (var file in crash.CopyLogs(channel.Folder)) say("[ModderLords] crash log kept: " + file);

        // A crashed game is closed even when asked to keep it: its crash prompt was answered No, so no dump is written;
        // the engine logs copied above say what crashed.
        var keep = !crash.Crashed && (options.KeepClient || (options.KeepOpenOnFail && !testReport.Passed));
        if (keep && !game.HasExited) say("[ModderLords] the game was left running, as asked");
        else if (!game.HasExited)
        {
            say(crash.Crashed ? "[ModderLords] closing the crashed game and its crash dialog…" : "[ModderLords] closing the game…");
            try { game.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
            try { await game.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token); } catch (OperationCanceledException) { }
        }
        return (testReport.Passed ? 0 : 1, testReport, channel.Folder, null);
    }
}
