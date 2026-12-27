using ModderLords.Core.Compat.Authority;
using ModderLords.Core.Compat;
using ModderLords.Core.Export;
using ModderLords.Core.Launch;
using ModderLords.Coop.Launch;
using ModderLords.Coop.Compat;
using ModderLords.Core.Logs;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Profiles;
using ModderLords.Core.Saves;
using ModderLords.Coop.Saves;
using ModderLords.Coop.Config;

// Command-line driver (Phase 0/1). Commands:
//   catalog  [--root <DedicatedServer>] [--source <dir>]...
//   sync     --mods Id[:Run|DependencyOnly|AsShipped],...  [--remove-all]
//   launch   [--mods ...] [--save NAME] [--port 7210] [--join-port 4200] [--region EU] [--dry-run] [--quiet-engine] [--stop-after SECONDS]
//            [--manual-order] [--stall-seconds N|off]
//            [--create-world NAME] [--create-world-timeout SECONDS]
//            [--data-dir PATH] [--coop-data-dir PATH] [--world-log PATH] [--bundle-root PATH]
//   saves
//   import-save --from NAME|PATH [--as NAME] [--overwrite] [--takeover [STEAMID]]
//   smoke    --profile NAME [--save NAME] [--steady SECONDS] [--no-time] [--keep-client] [--keep-server]
//   smoke    --attach --server-log PATH [--server-commands PATH] (--profile-file PATH | --profile NAME) [--join-host H] [--join-port N] [--steady SECONDS] [--no-time] [--keep-client]
//   test     --profile NAME --suite NAME|PATH[,NAME...] [--world NAME | --new-world] [--new-hero] [--fresh-worlds] [--keep-client] [--keep-server] [--minimized] [--skip-api-check] [--package ZIP [--package-version V]] | test --profile NAME --api-check [--single-player] | test --package ZIP --package-check
//   test-lanes FILE   (several Coop test runs at once, each with its own server and game; one run's test arguments per line)
//   authority --mod ID [--all] [--json] [--out PATH]
//   trace-diff --mod ID --trace-server FILE --trace-client FILE [--coop-client-log FILE] [--all] [--json] [--out PATH]
//   triage   BUNDLE.zip|FOLDER [--json]
//   remote   add|setup|start|stop|status|logs|send NAME ...   (Coop server on a Linux machine; RemoteCommands.cs)

var opts = ParseArgs(args);
// A game started by an earlier command (launch exits at once) has its intro video put back once no game is running.
if (!ClientLauncher.AnyClientRunning()) IntroVideo.RestoreAll();
ClientLaunchSession.CarryBackSettings();
// Diagnostics can run the shared launch path with the exact hook/compat payload from a packaged release. Normal
// launches leave this unset and continue resolving modules beside the current executable.
ModderLords.Coop.Launch.LaunchSession.BundledRoot = opts.GetValueOrDefault("bundle-root") is { Length: > 0 } bundleRoot
    ? Path.GetFullPath(bundleRoot) : null;
if (opts.ContainsKey("data-dir") && opts.ContainsKey("profile"))
{
    Console.Error.WriteLine("[ModderLords] --data-dir diagnostics cannot use saved profiles; pass --mods explicitly.");
    return 2;
}
// Diagnostic invocations must not migrate or touch the user's launcher data.
if (!opts.ContainsKey("data-dir") && opts.GetValueOrDefault("cmd") is not ("analyze" or "triage")) DataDirMigration.RunIfNeeded();
if (!opts.TryGetValue("cmd", out var cmd))
{
    Console.WriteLine("commands: catalog | sync --mods Id[:Role],... [--remove-all] | launch [--mods ...] [--save NAME] [--port N] [--join-port N] [--region EU] [--dry-run] [--quiet-engine] [--stop-after S]");
    Console.WriteLine("          play --profile NAME|--profile-file PATH [--dry-run]   (start the player's own game with a profile's mods)");
    Console.WriteLine("          smoke --profile NAME [--save NAME] [--steady SECONDS] [--keep-client] [--keep-server]   (start the server, join it with this PC's game, report)");
    Console.WriteLine("          test --profile NAME --suite NAME|PATH[,NAME...] [--world NAME | --new-world] [--new-hero] [--fresh-worlds] [--keep-client] [--keep-server] [--minimized] [--skip-api-check] [--package ZIP [--package-version V]] | test --profile NAME --api-check [--single-player] | test --package ZIP --package-check   (run in-game checks on server + this PC's game; docs/INGAME-TEST-HARNESS.md)");
    Console.WriteLine("          test-lanes FILE   (several Coop test runs at once; one run's test arguments per line of FILE)");
    Console.WriteLine("          analyze --profile NAME [--root DedicatedServer] [--json] [--cache-dir PATH]   (read-only operation analysis)");
    Console.WriteLine("          launch --create-world NAME [--create-world-timeout S] [--data-dir PATH] [--world-log PATH] [--bundle-root PATH]   (generate, save, exit)");
    Console.WriteLine("          saves | import-save --from NAME|PATH [--as NAME] [--overwrite] [--takeover [STEAMID]]   (seed the server with a world the real game built)");
    Console.WriteLine("          authority --mod ID [--all] [--json] [--out PATH]   (which parts of a mod must be server-only, read from its code)");
    Console.WriteLine("          trace-diff --mod ID --trace-server FILE --trace-client FILE [--coop-client-log FILE] [--all] [--json] [--out PATH]   (verdicts vs what ran; traces from MODDERLORDS_TRACE_MODS)");
    Console.WriteLine("          triage BUNDLE.zip|FOLDER [--json]   (read a support bundle's logs and name the mod most likely behind an error)");
    Console.WriteLine(RemoteCommands.Usage);
    return 1;
}

// Reads a support bundle someone sent; needs no game, server or profile.
if (cmd == "triage")
{
    var bundle = opts.GetValueOrDefault("bundle") ?? args.SkipWhile(a => a != "triage").Skip(1).FirstOrDefault(a => !a.StartsWith("--"));
    if (bundle is null || !(File.Exists(bundle) || Directory.Exists(bundle)))
    {
        Console.Error.WriteLine("triage BUNDLE.zip|FOLDER [--json]   (a support bundle from ModderLords, zipped or extracted)");
        return 2;
    }
    var triage = ModderLords.Core.Support.CrashTriage.AnalyzeBundle(bundle);
    Console.WriteLine(opts.ContainsKey("json")
        ? System.Text.Json.JsonSerializer.Serialize(triage, new System.Text.Json.JsonSerializerOptions { WriteIndented = true })
        : ModderLords.Core.Support.CrashTriage.Format(triage));
    return 0;
}

// A server on another machine: resolves the local Coop package itself, through the profile.
if (cmd == "test-lanes")
{
    var lanesFile = args.SkipWhile(a => a != "test-lanes").Skip(1).FirstOrDefault(a => !a.StartsWith("--"));
    if (lanesFile is null || !File.Exists(lanesFile))
    {
        Console.Error.WriteLine("test-lanes FILE   (several Coop test runs at once; one run's test arguments per line of FILE)");
        return 2;
    }
    using var lanesCancel = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; lanesCancel.Cancel(); };
    return await ModderLords.Coop.Testing.TestLanes.RunAsync(Environment.ProcessPath!, File.ReadAllLines(lanesFile), Console.WriteLine, lanesCancel.Token);
}
if (cmd == "remote") return await RemoteCommands.RunAsync(args, opts);

// The player-side launch needs no dedicated server at all, so it runs before the server package is resolved.
if (cmd == "analyze")
{
    try
    {
        var profileFile = opts.GetValueOrDefault("profile-file");
        var name = opts.GetValueOrDefault("profile");
        var profile = profileFile != null ? System.Text.Json.JsonSerializer.Deserialize<Profile>(File.ReadAllText(profileFile), ModderLords.Analysis.AnalysisJson.Options)
            : name != null ? ProfileStore.Load(name) : null;
        if (profile == null) throw new ArgumentException("analyze requires --profile NAME or --profile-file PATH");
        if (opts.TryGetValue("root", out var analysisRoot)) profile.DedicatedServerRoot = analysisRoot;
        ModderLords.Analysis.AnalysisRequest request;
        if (profile.DedicatedServerRoot is not null)
            request = ModderLords.Coop.Compat.OperationPreparation.Resolve(profile);
        else
        {
            var prepared = ClientLaunchSession.Prepare(profile);
            request = ModderLords.Core.Compat.OperationAnalysisService.CreateRequest(profile, prepared.Modules, prepared.GameRoot);
        }
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        var report = ModderLords.Core.Compat.OperationAnalysisService.Analyze(request, cancellation.Token, opts.GetValueOrDefault("cache-dir"));
        if (opts.ContainsKey("json")) Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(report, ModderLords.Analysis.AnalysisJson.Options));
        else
        {
            Console.WriteLine(report.Summary);
            foreach (var decision in report.Plan.Contracts) Console.WriteLine($"{decision.Contract.Operation}: {decision.Decision} — {decision.Reason}");
            foreach (var operation in report.Operations) Console.WriteLine($"{operation.Module} [{operation.Side}] {operation.EntryPoint}: {operation.Authority}; {string.Join(", ", operation.Effects)}");
            foreach (var gap in report.Gaps) Console.WriteLine($"INCOMPLETE {gap.Module}: {gap.Code}: {gap.Detail}");
        }
        return 0;
    }
    catch (OperationCanceledException) { Console.Error.WriteLine("Analysis cancelled"); return 130; }
    catch (Exception ex) { Console.Error.WriteLine("Analysis failed: " + ex.Message); return 2; }
}

if (cmd == "play")
{
    var profileFile = opts.GetValueOrDefault("profile-file");
    var profileName = opts.GetValueOrDefault("profile");
    Profile? playProfile;
    try
    {
        playProfile = profileFile != null
            ? System.Text.Json.JsonSerializer.Deserialize<Profile>(File.ReadAllText(profileFile), ModderLords.Analysis.AnalysisJson.Options)
            : ProfileStore.Load(profileName ?? "default");
    }
    catch (Exception ex) { Console.Error.WriteLine("Could not read player profile: " + ex.Message); return 2; }
    if (playProfile is null)
    {
        Console.Error.WriteLine(profileFile != null ? $"No readable profile at '{profileFile}'." : $"No profile named '{profileName ?? "default"}'. Try: profiles");
        return 2;
    }

    ClientLaunchSession.Prepared prepared;
    try { prepared = ClientLaunchSession.Prepare(playProfile); }
    catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 2; }

    foreach (var m in prepared.Messages) Console.WriteLine("[ModderLords] " + m);
    Console.WriteLine($"game   : {prepared.GameRoot}");
    Console.WriteLine($"mods   : {prepared.Mods.Count} enabled, {prepared.Officials.Count} official");
    foreach (var id in prepared.Plan.ModuleIds)
    {
        var origin = prepared.Officials.FirstOrDefault(m => m.Id == id)?.Source
                  ?? prepared.Mods.FirstOrDefault(m => m.Id == id)?.Source;
        Console.WriteLine($"  {id,-32} {origin}");
    }
    Console.WriteLine("command: " + prepared.Plan.Describe());
    if (opts.ContainsKey("dry-run")) return 0;

    if (ClientLauncher.IsClientRunning()) { Console.Error.WriteLine("Bannerlord (or its launcher) is already running."); return 2; }
    var started = ClientLaunchSession.Start(prepared.Plan, note => Console.WriteLine("[ModderLords] " + note));
    Console.WriteLine($"started pid {started.Id}");
    return 0;
}

var root = opts.GetValueOrDefault("root");
if (root is null)
{
    // The Coop server package for the game installed here (Workshop release or nightly), as a profile launch picks it.
    var choice = ServerPaths.ChooseRoot(null, opts.GetValueOrDefault("game") ?? ModuleCatalog.FindGameRoot(ServerPaths.SteamLibraries().ToList()));
    root = choice.Root;
    if (choice.Note is not null) Console.WriteLine("[ModderLords] " + choice.Note);
}
if (root is null) { Console.Error.WriteLine("No DedicatedServer folder found; pass --root."); return 2; }
var diagnosticData = opts.GetValueOrDefault("data-dir");
var paths = ServerView.For(ServerPaths.Create(root, diagnosticData,
    opts.GetValueOrDefault("coop-data-dir") ?? (diagnosticData is null ? null : Path.Combine(diagnosticData, "CoopData"))));
// Validate creation before overlays, config, caches, or logs can be changed.
if (cmd == "launch" && opts.GetValueOrDefault("create-world") is { } requestedWorld)
{
    try { WorldCreationRequest.Validate(paths, requestedWorld, opts.ContainsKey("save")); }
    catch (Exception ex) { Console.Error.WriteLine("[ModderLords] --create-world: " + ex.Message); return 2; }
}
var problems = paths.Validate().ToList();
foreach (var p in problems) Console.Error.WriteLine("[ModderLords] " + p);
if (problems.Count > 0) return 2;

var libraries = ServerPaths.SteamLibraries().ToList();
var gameRoot = opts.GetValueOrDefault("game") ?? ModuleCatalog.FindGameRoot(libraries);
var customRoots = opts.TryGetValue("source", out var src) ? src.Split(';', StringSplitOptions.RemoveEmptyEntries) : [];
var catalog = ModuleCatalog.Scan(paths.StockModulesRoot, gameRoot, libraries, customRoots);
foreach (var p in catalog.Problems) Console.Error.WriteLine("[ModderLords] catalog: " + p);

var overlayRoot = diagnosticData is null
    ? ProfileStore.OverlayDirFor("default")
    : Path.Combine(paths.DataDir, "overlay");
var applier = new OverlayApplier { KeepForDependencyOnly = LaunchSession.KeepForDependencyOnly };

switch (cmd)
{
    case "profiles":
        Console.WriteLine("profiles dir: " + ProfileStore.ProfilesDir);
        foreach (var n in ProfileStore.List()) Console.WriteLine("  " + n + (ProfileStore.Load(n) is null ? "  (FAILS TO LOAD)" : ""));
        return 0;

    // The server cannot build a world with its own modules; the real game can. This carries one across.
    case "saves":
    {
        Console.WriteLine("client saves: " + ServerPaths.ClientSavesDir());
        foreach (var h in SavePreparer.ClientSaves())
            Console.WriteLine($"  {h.Name,-28} {h.ApplicationVersion,-16} day {h.DayLong,-10:F0} {h.LastWriteUtc.ToLocalTime():yyyy-MM-dd HH:mm}  [{string.Join(", ", h.CommunityModuleIds)}]");
        Console.WriteLine("server saves: " + paths.SavesDir);
        foreach (var h in SaveHeaderReader.ReadAll(paths.SavesDir))
            Console.WriteLine($"  {h.Name,-28} {h.ApplicationVersion,-16} day {h.DayLong,-10:F0} {h.LastWriteUtc.ToLocalTime():yyyy-MM-dd HH:mm}  [{string.Join(", ", h.CommunityModuleIds)}]");
        return 0;
    }

    case "import-save":
    {
        var from = opts.GetValueOrDefault("from");
        if (from is null) { Console.Error.WriteLine("import-save --from NAME|PATH [--as NAME] [--overwrite] [--takeover [STEAMID]]   (NAME is a client save; see: saves. --takeover: that player, or this PC's Steam account, takes over the save's character)"); return 2; }
        // A bare name means one of the player's own saves; anything path-like is taken as given.
        var source = File.Exists(from) ? from : Path.Combine(ServerPaths.ClientSavesDir(), from + ".sav");
        var target = opts.GetValueOrDefault("as") ?? Path.GetFileNameWithoutExtension(source);
        CharacterTakeover? takeover = null;
        if (opts.TryGetValue("takeover", out var who))
        {
            var accounts = SteamAccounts.OnThisPc();
            var id = who is "true" or "" ? accounts.FirstOrDefault()?.Id : who;
            if (!CharacterTakeover.IsValidId(id))
            {
                Console.Error.WriteLine(who is "true" or ""
                    ? "[ModderLords] no Steam account was found on this PC; name the player: --takeover STEAMID"
                    : $"[ModderLords] --takeover wants a Steam ID (17 digits), not '{who}'");
                return 2;
            }
            takeover = new CharacterTakeover(id!, accounts.FirstOrDefault(a => a.Id == id)?.Name);
        }
        try
        {
            var r = SavePreparer.ImportFrom(source, paths, target, opts.ContainsKey("overwrite"), takeover: takeover);
            foreach (var w in r.Warnings) Console.WriteLine("[ModderLords] WARNING " + w);
            Console.WriteLine($"[ModderLords] imported {r.SourcePath}");
            Console.WriteLine($"[ModderLords]       -> {r.SavePath}");
            Console.WriteLine(r.SessionCopied
                ? $"[ModderLords] co-op session file copied with it: {r.SessionPlayers?.ToString() ?? "an unreadable number of"} player character(s)"
                : "[ModderLords] no co-op session file beside that save; it carries no player characters");
            if (r.Takeover is { } t) Console.WriteLine($"[ModderLords] {t.PlatformName ?? t.ControllerId} takes over the save's character when they join");
            Console.WriteLine($"[ModderLords] host it with: launch --mods ... --save {target}");
        }
        catch (Exception ex) { Console.Error.WriteLine("[ModderLords] import failed: " + ex.Message); return 2; }
        return 0;
    }

    // Static authority analysis: nothing is loaded or launched.
    case "authority":
    {
        var modId = opts.GetValueOrDefault("mod");
        if (modId is null || modId == "true") { Console.Error.WriteLine("authority --mod ID [--all] [--json] [--out PATH]   (ID as listed by: catalog)"); return 2; }
        var mod = catalog.Modules.FirstOrDefault(m => m.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (mod is null) { Console.Error.WriteLine($"No module '{modId}' in the catalog. Try: catalog"); return 2; }
        var gameInterface = CoopSinks.FindGameInterface(libraries);
        if (gameInterface is null) { Console.Error.WriteLine("Coop's GameInterface.dll was not found (game Modules\\Coop or a Workshop item)."); return 2; }
        var coop = CoopSinks.Load(gameInterface);
        var report = AuthorityScan.Classify(ModAnalysis.Analyse(mod), coop);
        if (opts.GetValueOrDefault("out") is { } outPath && outPath != "true") File.WriteAllText(outPath, report.ToJson());
        if (opts.ContainsKey("json")) { Console.WriteLine(report.ToJson()); return 0; }

        Console.WriteLine($"coop   : {coop.Summary}");
        Console.WriteLine($"{mod.Id} {mod.Version}: {report.Summary}");
        if (report.PlayerComparisonMethods.Count > 0)
            Console.WriteLine($"  player checks: {report.PlayerComparisonMethods.Count} server-run method(s) ask \"is this the player's?\" (rewritten to any player on the server)");
        if (report.SyncStateMembers.Count > 0)
            Console.WriteLine($"  state sync: {report.SyncStateMembers.Count} static field(s) sent from the server to clients");
        foreach (var n in report.Notes.Take(5)) Console.WriteLine("  note: " + n);
        var shown = opts.ContainsKey("all") ? report.Roots : report.ActionNeeded;
        foreach (var r in shown.OrderBy(r => r.Verdict).ThenBy(r => r.Root.Method, StringComparer.Ordinal))
        {
            Console.WriteLine($"  {r.Verdict,-15} {r.Root.Trigger,-12} {r.Root.Method}{(r.Opaque ? "  (uses reflection)" : "")}");
            Console.WriteLine($"      {r.Reason}");
            if (r.Evidence.Count > 0) Console.WriteLine("      via " + string.Join(" -> ", r.Evidence));
            foreach (var f in r.Flags ?? []) Console.WriteLine("      flag: " + f);
            if (r.GateInstead is { Count: > 0 } g) Console.WriteLine("      diagnostic gate candidates (inactive): " + string.Join(", ", g));
            if (r.RelayVia is { } via) Console.WriteLine("      diagnostic relay candidate (inactive): " + via);
            if (r.SharedState is { Count: > 0 } st) Console.WriteLine("      shared state: " + string.Join(", ", st.Select(f => report.SyncStateMembers.Contains(f) ? f + " (diagnostic candidate, inactive)" : f + " (not syncable: instance or unsupported type)")));
        }
        return 0;
    }

    // Ground truth: the verdicts of `authority` against the trace files one host + client session wrote.
    case "trace-diff":
    {
        var modId = opts.GetValueOrDefault("mod");
        var serverPath = opts.GetValueOrDefault("trace-server");
        var clientPath = opts.GetValueOrDefault("trace-client");
        if (modId is null or "true" || serverPath is null or "true" || clientPath is null or "true")
        {
            Console.Error.WriteLine("trace-diff --mod ID --trace-server FILE --trace-client FILE [--coop-client-log FILE] [--all] [--json] [--out PATH]");
            Console.Error.WriteLine("  FILEs are Documents\\Mount and Blade II Bannerlord\\Configs\\ModLogs\\ModderLords.Compat-trace-{server,client}.jsonl, written when MODDERLORDS_TRACE_MODS named the mod at launch.");
            return 2;
        }
        var mod = catalog.Modules.FirstOrDefault(m => m.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (mod is null) { Console.Error.WriteLine($"No module '{modId}' in the catalog. Try: catalog"); return 2; }
        if (!File.Exists(serverPath)) { Console.Error.WriteLine("server trace not found: " + serverPath); return 2; }
        if (!File.Exists(clientPath)) { Console.Error.WriteLine("client trace not found: " + clientPath); return 2; }
        var gameInterface = CoopSinks.FindGameInterface(libraries);
        if (gameInterface is null) { Console.Error.WriteLine("Coop's GameInterface.dll was not found (game Modules\\Coop or a Workshop item)."); return 2; }
        var report = AuthorityScan.Classify(ModAnalysis.Analyse(mod), CoopSinks.Load(gameInterface));
        var serverTrace = TraceDiff.ParseTraceFile(serverPath);
        var clientTrace = TraceDiff.ParseTraceFile(clientPath);
        var diff = TraceDiff.Compare(report, serverTrace, clientTrace);
        if (opts.GetValueOrDefault("coop-client-log") is { } coopLog && coopLog != "true" && File.Exists(coopLog))
        {
            // The client trace clock starts when the module loads; the compat client log's first line is stamped at that moment.
            var startedAt = TimeSpan.Zero;
            var compatLog = Path.Combine(Path.GetDirectoryName(clientPath) ?? ".", "ModderLords.Compat-client.log");
            if (File.Exists(compatLog) && File.ReadLines(compatLog).FirstOrDefault() is { } first && first.Length >= 19
                && DateTime.TryParseExact(first[..19], "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var started))
                startedAt = started.TimeOfDay;
            else Console.WriteLine("  note: ModderLords.Compat-client.log not found next to the client trace; error windows are counted from midnight");
            diff = TraceDiff.AnnotateErrorBursts(diff, File.ReadLines(coopLog), startedAt, clientTrace);
        }
        if (opts.GetValueOrDefault("out") is { } outPath && outPath != "true") File.WriteAllText(outPath, diff.ToJson());
        if (opts.ContainsKey("json")) { Console.WriteLine(diff.ToJson()); return 0; }

        Console.WriteLine($"{mod.Id} {mod.Version}: {diff.Summary}");
        foreach (var kv in diff.Totals.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var t = kv.Value;
            Console.WriteLine($"  {kv.Key,-20} predicted {t.Expected,4}  contradicted {t.FalseNegativeCandidates,4}  untestable {t.Untestable,4}  never exercised {t.NeverExercised,4}  soundness {t.SoundnessText}");
        }
        if (diff.Unmatched.Count > 0) Console.WriteLine($"  {diff.Unmatched.Count} traced method(s) are not roots of this report (stale recipe?): {string.Join(", ", diff.Unmatched.Take(5))}");
        var rows = opts.ContainsKey("all") ? diff.Joins : diff.Joins.Where(j => j.Outcome == TraceOutcome.FalseNegativeCandidate).ToList();
        if (rows.Count > 0) Console.WriteLine(opts.ContainsKey("all") ? "  every root:" : "  contradicted (read these first):");
        foreach (var j in rows)
        {
            Console.WriteLine($"  {j.Outcome,-22} {j.Verdict,-19} {j.Trigger,-12} {j.Method}");
            Console.WriteLine($"      {j.Reason}" + (j.ErrorsNearby > 0 ? $"; {j.ErrorsNearby} Coop client error(s) in the same 30 s window" : ""));
        }
        return 0;
    }

    case "catalog":
        Console.WriteLine($"game root : {gameRoot ?? "(not found)"}");
        Console.WriteLine($"server    : {paths.DedicatedServerRoot}");
        foreach (var m in catalog.Modules.OrderBy(m => m.IsStock ? 0 : 1).ThenBy(m => m.Id))
        {
            var bins = (m.HasServerBin ? "S" : "-") + (m.HasClientBin ? "C" : "-");
            var flags = (m.IsOfficial ? " official" : "") + (m.HasHeadlessExclusions ? " client-only-tags" : "") + (m.HasCode ? "" : " data-only");
            Console.WriteLine($"{m.Source,-11} {m.Id,-28} {m.Version,-14} bins={bins}{flags}  {m.FolderPath}");
        }
        return 0;

    case "sync":
    {
        if (opts.ContainsKey("remove-all"))
        {
            foreach (var r in applier.RemoveAll(overlayRoot)) Console.WriteLine("[ModderLords] removed junction " + r);
            return 0;
        }
        var selections = ParseSelections(opts.GetValueOrDefault("mods"), catalog, out var selErrors);
        foreach (var e in selErrors) Console.Error.WriteLine("[ModderLords] " + e);
        if (selErrors.Count > 0) return 2;
        var result = ApplyOverlay(selections);
        return result is null ? 2 : 0;
    }

    // What Launch client would do to this PC's Bannerlord launcher mod list, without touching anything.
    case "client-plan" when opts.ContainsKey("profile"):
    {
        var name = opts["profile"];
        var profile = ProfileStore.Load(name);
        if (profile is null) { Console.Error.WriteLine("[ModderLords] no such profile: " + name); return 2; }
        var prepared = LaunchSession.Prepare(profile, applySideEffects: false);
        var installed = prepared.Catalog.Modules
            .Where(m => m.Source is ModuleSourceKind.GameModules or ModuleSourceKind.Workshop)
            .Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var launcherData = ClientManifest.DefaultLauncherDataPath();

        Console.WriteLine("launcher data : " + launcherData);
        Console.WriteLine("server order  : " + string.Join(", ", prepared.Order.ModuleIds));
        foreach (var issue in prepared.Order.Issues) Console.WriteLine("order issue   : " + issue);
        Console.WriteLine("module check  : " + (ServerModuleListCheck.Problem(prepared.Plan.ModuleIds, prepared.Selections.Select(s => s.Module.Id),
            prepared.Catalog.ForeignServerModules) ?? "ok, only the server package and the profile's mods"));
        Console.WriteLine("server mods   : " + string.Join(", ", ClientManifest.From(prepared.Modules).Select(e => $"{e.Id} {e.Version}")));
        Console.WriteLine("client-visible: " + string.Join(", ", installed.OrderBy(x => x)));
        var plan = LauncherDataSync.ComputePlan(ClientManifest.From(prepared.Modules), prepared.Order, launcherData, installed,
            installedVersions: LauncherDataSync.ClientSideVersions(prepared.Catalog.Modules), clientOptional: prepared.Modules.ClientOptionalIds);
        Console.WriteLine("target order  : " + string.Join(", ", plan.TargetOrder));
        Console.WriteLine(plan.Changes.Count == 0 ? "no changes" : "changes:");
        foreach (var ch in plan.Changes) Console.WriteLine("  " + ch);
        return 0;
    }

    case "smoke" when opts.ContainsKey("attach"):
    {
        // Against a server that is already running (started by a script or another app): its console log is tailed
        // instead of starting one, and the game is started from a client profile file (or a saved profile).
        if (!opts.TryGetValue("server-log", out var serverLog)) { Console.Error.WriteLine("smoke --attach needs --server-log PATH (the running server's console log)"); return 2; }
        Profile? clientProfile;
        try
        {
            clientProfile = opts.TryGetValue("profile-file", out var clientFile)
                ? System.Text.Json.JsonSerializer.Deserialize<Profile>(File.ReadAllText(clientFile), ModderLords.Analysis.AnalysisJson.Options)
                : opts.TryGetValue("profile", out var clientName) ? ProfileStore.Load(clientName) : null;
        }
        catch (Exception ex) { Console.Error.WriteLine("Could not read the client profile: " + ex.Message); return 2; }
        if (clientProfile is null) { Console.Error.WriteLine("smoke --attach needs --profile-file PATH or --profile NAME for the game"); return 2; }
        if (ModderLords.Core.Launch.ClientLauncher.IsClientRunning()) { Console.Error.WriteLine("Bannerlord is already running; close it first."); return 2; }
        ClientLaunchSession.Prepared attachClient;
        try { attachClient = ClientLaunchSession.Prepare(clientProfile); }
        catch (Exception ex) { Console.Error.WriteLine("[ModderLords] client plan: " + ex.Message); return 2; }

        var attachRunner = new ModderLords.Core.Smoke.SmokeRunner(new ModderLords.Core.Smoke.SmokeOptions
        {
            GameRoot = attachClient.GameRoot,
            JoinHost = opts.GetValueOrDefault("join-host") ?? "127.0.0.1",
            JoinPort = int.TryParse(opts.GetValueOrDefault("join-port"), out var attachPort) ? attachPort : 4200,
            SteadyFor = TimeSpan.FromSeconds(int.TryParse(opts.GetValueOrDefault("steady"), out var attachSteady) ? attachSteady : 60),
            CloseClientWhenDone = !opts.ContainsKey("keep-client"),
            ReportRoot = Path.Combine(ProfileStore.RootDir, "smoke"),
            // A scripted server reads its console input from a file: one line appended is one command sent.
            SendServerCommand = opts.TryGetValue("server-commands", out var commandFile) && !opts.ContainsKey("no-time")
                ? command => File.AppendAllTextAsync(commandFile, command + Environment.NewLine) : null,
        });
        attachRunner.Progress += line => Console.WriteLine("[smoke] " + line);
        using var attachCancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; attachCancel.Cancel(); };
        // From the top of the file: SERVING went by before the test started.
        var serverTail = new ModderLords.Core.Smoke.LogTail(serverLog, fromStart: true);
        var tailing = Task.Run(async () =>
        {
            while (!attachCancel.IsCancellationRequested)
            {
                foreach (var line in serverTail.ReadNew()) attachRunner.ServerLine(line);
                try { await Task.Delay(500, attachCancel.Token); } catch (OperationCanceledException) { }
            }
        });
        var attachReport = await attachRunner.RunAsync(args => ClientLaunchSession.Start(attachClient.Plan with { ExtraArguments = args }), attachCancel.Token);
        attachCancel.Cancel();
        await tailing;
        Console.WriteLine();
        Console.WriteLine(attachReport.ToText());
        return attachReport.Overall == ModderLords.Core.Smoke.SmokeVerdict.Fail ? 1 : 0;
    }

    case "smoke":
    {
        // The client smoke test: this profile's server, then this PC's game joining it by itself (Coop's /autoconnect),
        // watched until it has stayed on the campaign map; see ModderLords.Core.Smoke.SmokeRunner.
        if (!opts.TryGetValue("profile", out var smokeProfileName)) { Console.Error.WriteLine("smoke needs --profile NAME (a Host profile)"); return 2; }
        var profile = ProfileStore.Load(smokeProfileName);
        if (profile is null) { Console.Error.WriteLine("[ModderLords] profile not found: " + smokeProfileName); return 2; }
        if (opts.TryGetValue("save", out var smokeSave)) profile.SaveName = smokeSave;
        if (ModderLords.Core.Launch.ClientLauncher.IsClientRunning()) { Console.Error.WriteLine("Bannerlord is already running; close it first."); return 2; }
        if (profile.Server.Password.Length > 0) { Console.Error.WriteLine("This server has a password, and Coop's automatic join cannot send one. Clear it for the test."); return 2; }

        var prepared = LaunchSession.Prepare(profile);
        foreach (var m in prepared.Messages) Console.WriteLine("[ModderLords] " + m);
        // Installed before the client plan, as the app does: the plan compares the client's copy with the server's, so a
        // copy one release behind would refuse the very run that was about to update it.
        if (prepared.Selections.Any(sel => sel.Module.Id.Equals(LaunchSession.SyncModuleId, StringComparison.OrdinalIgnoreCase)))
            Console.WriteLine("[ModderLords] " + ClientModuleInstaller.Ensure(ModderLords.Core.Launch.ClientLauncher.ResolveGameRoot(profile)).Message);
        ClientLaunchSession.Prepared client;
        try { client = ServerMatchedClient.Prepare(prepared, profile); }
        catch (Exception ex) { Console.Error.WriteLine("[ModderLords] client plan: " + ex.Message); return 2; }

        var steady = int.TryParse(opts.GetValueOrDefault("steady"), out var steadySeconds) ? steadySeconds : 60;
        EngineProcess? engineRef = null;
        var runner = new ModderLords.Core.Smoke.SmokeRunner(new ModderLords.Core.Smoke.SmokeOptions
        {
            GameRoot = client.GameRoot,
            JoinPort = profile.Server.JoinPort,
            SteadyFor = TimeSpan.FromSeconds(steady),
            CloseClientWhenDone = !opts.ContainsKey("keep-client"),
            ReportRoot = Path.Combine(ProfileStore.RootDir, "smoke"),
            SendServerCommand = opts.ContainsKey("no-time") ? null : command => engineRef!.SendCommandAsync(command),
            ServerAlive = () => engineRef is not { IsRunning: false },
        });
        runner.Progress += line => Console.WriteLine("[smoke] " + line);

        var smokeLog = Path.Combine(Path.GetTempPath(), $"modderlords-smoke-server-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        using var smokeLogWriter = new StreamWriter(smokeLog) { AutoFlush = true };
        Console.WriteLine($"[ModderLords] server output -> {smokeLog}");
        using var engine = EngineProcess.Start(prepared.Plan);
        engineRef = engine;
        engine.LineReceived += line =>
        {
            runner.ServerLine(line.Text);
            lock (smokeLogWriter) smokeLogWriter.WriteLine($"{line.At:HH:mm:ss.fff} {line.Text}");
        };
        _ = engine.Exited.ContinueWith(t => runner.ServerExited(t.Result), TaskScheduler.Default);
        using var smokeCancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; smokeCancel.Cancel(); };

        var report = await runner.RunAsync(args => ClientLaunchSession.Start(client.Plan with { ExtraArguments = args }), smokeCancel.Token);
        Console.WriteLine();
        Console.WriteLine(report.ToText());
        if (opts.ContainsKey("keep-server") && !engine.Exited.IsCompleted)
        {
            // Stays and keeps reading the server's output (an unread pipe stalls it); the server still dies with us.
            Console.WriteLine("[ModderLords] the server keeps running until it exits or this is stopped (Ctrl+C)");
            try { await engine.Exited.WaitAsync(smokeCancel.Token); }
            catch (OperationCanceledException) { }
        }
        if ((!opts.ContainsKey("keep-server") || smokeCancel.IsCancellationRequested) && !engine.Exited.IsCompleted)
        {
            Console.WriteLine("[ModderLords] stopping the server…");
            await engine.StopAsync(TimeSpan.FromSeconds(60));
        }
        return report.Overall == ModderLords.Core.Smoke.SmokeVerdict.Fail ? 1 : 0;
    }

    case "test":
    {
        // The in-game test harness (docs/INGAME-TEST-HARNESS.md): the smoke test's server and join, then a suite's steps
        // run inside both games, driven through a run folder, with a pass/fail per step.
        // --list: what exists, as JSON, for a person or an AI agent (docs/WRITING-TEST-MODULES.md); no game starts.
        if (opts.ContainsKey("list"))
        {
            var listProfile = opts.TryGetValue("profile", out var listName) ? ProfileStore.Load(listName) : null;
            if (opts.ContainsKey("profile") && listProfile is null) { Console.Error.WriteLine("[ModderLords] profile not found: " + listName); return 2; }
            var listMods = listProfile is null ? null : ModderLords.Coop.Testing.InGameTestRun.InstalledMods(listProfile, opts.ContainsKey("single-player"), Console.WriteLine);
            Console.WriteLine(ModderLords.Core.Testing.TestCatalog.ToJson(ModderLords.Core.Testing.TestSuites.Modules(), listMods, listProfile?.Name));
            return 0;
        }
        // --package ZIP --package-check: check a mod's release zip before publishing it (decision 27); no game starts.
        if (opts.ContainsKey("package-check") && opts.GetValueOrDefault("package") is { } checkZip)
        {
            if (!File.Exists(checkZip)) { Console.Error.WriteLine("[ModderLords] package not found: " + checkZip); return 2; }
            var checkMod = ModderLords.Core.Testing.PackageCheck.ModIdOf(checkZip);
            var floors = ModderLords.Core.Testing.TestSuites.Modules()
                .Where(m => checkMod is not null && m.Requires.Any(r => r.Id.Equals(checkMod, StringComparison.OrdinalIgnoreCase)))
                .SelectMany(m => m.PackageAtLeast).GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Max(kv => kv.Value), StringComparer.OrdinalIgnoreCase);
            var package = ModderLords.Core.Testing.PackageCheck.Inspect(checkZip, checkMod, opts.GetValueOrDefault("package-version"), floors);
            Console.WriteLine(package.ToText());
            return package.Ok ? 0 : 1;
        }
        if (!opts.TryGetValue("profile", out var testProfileName)) { Console.Error.WriteLine("test needs --profile NAME"); return 2; }
        // --api-check: only check the profile's mods' calls into the installed game, as a run does before launching; no
        // game starts. Exit 1 when something is missing.
        if (opts.ContainsKey("api-check"))
        {
            var checkProfile = ProfileStore.Load(testProfileName);
            if (checkProfile is null) { Console.Error.WriteLine("[ModderLords] profile not found: " + testProfileName); return 2; }
            var missingApi = ModderLords.Coop.Testing.InGameTestRun.ApiProblemsFor(checkProfile, opts.ContainsKey("single-player"), Console.WriteLine);
            foreach (var line in missingApi) Console.WriteLine("[ModderLords]   " + line);
            Console.WriteLine(missingApi.Count == 0 ? "[ModderLords] every call into the game resolves" : $"[ModderLords] {missingApi.Count} DLL(s) call what this game no longer has");
            return missingApi.Count == 0 ? 0 : 1;
        }
        // The run itself is shared with the app's Tests tab (ModderLords.Coop.Testing.InGameTestRun).
        using var testCancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; testCancel.Cancel(); };
        var result = await ModderLords.Coop.Testing.InGameTestRun.RunAsync(new ModderLords.Coop.Testing.InGameTestOptions
        {
            ProfileName = testProfileName,
            Paths = paths,
            SinglePlayer = opts.ContainsKey("single-player"),
            Suite = opts.GetValueOrDefault("suite"),
            Modules = opts.GetValueOrDefault("modules")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            OnlyMod = opts.GetValueOrDefault("mod"),
            WithOthers = opts.ContainsKey("with-others"),
            World = opts.GetValueOrDefault("world"),
            KeepClient = opts.ContainsKey("keep-client"),
            FreshWorlds = opts.ContainsKey("fresh-worlds"),
            KeepOpenOnFail = opts.ContainsKey("keep-open-on-fail"),
            KeepServer = opts.ContainsKey("keep-server"),
            Minimized = opts.ContainsKey("minimized"),
            SkipApiCheck = opts.ContainsKey("skip-api-check"),
            NewWorld = opts.ContainsKey("new-world"),
            NewHero = opts.ContainsKey("new-hero"),
            Package = opts.GetValueOrDefault("package"),
            PackageVersion = opts.GetValueOrDefault("package-version"),
        }, Console.WriteLine, testCancel.Token);
        return result.ExitCode;
    }

    case "launch" when opts.ContainsKey("profile"):
    {
        // Same path the app uses: profile -> overlay -> config -> recipes -> engine.
        var profile = ProfileStore.Load(opts["profile"]);
        if (profile is null) { Console.Error.WriteLine("[ModderLords] profile not found: " + opts["profile"]); return 2; }
        if (opts.TryGetValue("save", out var ps)) profile.SaveName = ps;
        var prepared = LaunchSession.Prepare(profile, applySideEffects: !opts.ContainsKey("dry-run"));
        foreach (var m in prepared.Messages) Console.WriteLine("[ModderLords] " + m);
        Console.WriteLine("[ModderLords] launch plan");
        Console.Write(prepared.Plan.Describe());
        if (opts.ContainsKey("dry-run")) return 0;
        ProfileStore.Save(profile);
        return await RunEngine(prepared.Plan, opts, prepared.Selections);
    }

    case "launch":
    {
        var selections = ParseSelections(opts.GetValueOrDefault("mods"), catalog, out var selErrors);
        foreach (var e in selErrors) Console.Error.WriteLine("[ModderLords] " + e);
        if (selErrors.Count > 0) return 2;
        if (opts.ContainsKey("settings-sync"))
        {
            var sync = LaunchSession.LocateSyncModule();
            if (sync is null) Console.Error.WriteLine("[ModderLords] --settings-sync: module not found under compat\\ next to the CLI");
            else selections.Add(new ModSelection(sync, ServerRole.AsShipped));
        }
        if (opts.ContainsKey("compat") || opts.ContainsKey("create-world"))
        {
            var compat = LaunchSession.LocateCompatModule();
            if (compat is null) { Console.Error.WriteLine("[ModderLords] required compatibility module not found under compat\\ next to the CLI"); return 2; }
            else selections.Add(new ModSelection(compat, ServerRole.AsShipped));
        }
        // Client optional mods are never on the server; it only needs their ids, to leave out of the join check.
        var optionalIds = ClientOptionalMods.Ids(selections.Where(s => s.Role == ServerRole.ClientOptional).Select(s => s.Module.Id));
        selections.RemoveAll(s => s.Role == ServerRole.ClientOptional);
        if (optionalIds.Count > 0)
            Console.WriteLine("[ModderLords] client optional: " + string.Join(", ", optionalIds) + " not loaded or listed on the server (needs --settings-sync for the join check)");
        foreach (var s in selections)
        {
            var scan = ModderLords.Core.Compat.AssemblyScan.Scan(s.Module);
            Console.WriteLine($"[ModderLords] scan {s.Module.Id,-28} {scan.Summary}" + (scan.Notes.Count > 0 ? "  (" + string.Join("; ", scan.Notes) + ")" : ""));
        }

        var stock = LaunchSession.ServerStock(catalog, paths);
        // The order the mods were typed in is the user's stated intent; it used to be discarded, so --mods could not
        // express an order at all. --manual-order makes it authoritative over what the manifests declare.
        var order = LoadOrder.Compute(stock, selections.Select(s => s.Module).ToList(), selections.Select(s => s.Module.Id).ToList(),
            policy: opts.ContainsKey("manual-order") ? LoadOrder.OrderPolicy.Manual : LoadOrder.OrderPolicy.Suggest);
        foreach (var i in order.Issues) Console.WriteLine("[ModderLords] order: " + i);


        // Overlay first (it decides the junction paths the hook's search dirs point at), then the plan.
        OverlayPlan? overlayPlan = null;
        var contentMessages = new List<string>();
        var headlessContent = LaunchSession.PrepareHeadlessContent(overlayRoot, selections, !opts.ContainsKey("dry-run"), contentMessages);
        if (selections.Count > 0 && !opts.ContainsKey("dry-run"))
        {
            overlayPlan = OverlayPlanner.Plan(overlayRoot, paths.ModulesRoot, selections,
                headlessAssetPaths: headlessContent.AssetPaths, headlessMapPaths: headlessContent.MapPaths);
            if (ApplyOverlay(selections, overlayPlan) is null) return 2;
        }

        // World creation: the compat module generates a campaign in-process and exits. Mutually exclusive
        // with --save, because there is deliberately no save to load yet.
        var createWorld = opts.GetValueOrDefault("create-world");
        if (createWorld is not null && opts.ContainsKey("save"))
        {
            Console.Error.WriteLine("[ModderLords] --create-world and --save are mutually exclusive: one makes a world, the other loads one");
            return 2;
        }

        var extraEnv = new Dictionary<string, string>();
        foreach (var kv in LaunchSession.HeadlessMapEnvironment(headlessContent.MapPaths)) extraEnv[kv.Key] = kv.Value;
        if (optionalIds.Count > 0) extraEnv[ClientOptionalMods.Variable] = ClientOptionalMods.Format(optionalIds);
        if (createWorld is not null)
        {
            try { SavePreparer.ValidateSaveName(createWorld); }
            catch (Exception ex) { Console.Error.WriteLine("[ModderLords] --create-world: " + ex.Message); return 2; }
            extraEnv["MODDERLORDS_CREATE_WORLD"] = createWorld;
            extraEnv["MODDERLORDS_CREATE_WORLD_LOG"] = opts.GetValueOrDefault("world-log")
                ?? Path.Combine(paths.LogsDir, $"worldcreate-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");
            if (opts.GetValueOrDefault("create-world-timeout") is { } t) extraEnv["MODDERLORDS_CREATE_WORLD_TIMEOUT"] = t;
            Console.WriteLine($"[ModderLords] create-world mode: the server will generate '{createWorld}' and exit; it will not serve");
        }
        if (selections.Count > 0)
        {
            var hook = HookSetup.LocateHook();
            if (hook is null) { Console.Error.WriteLine("[ModderLords] ModderLords.Hook.dll not found next to the launcher; mods with helper DLLs will fail to load"); }
            else
            {
                var dirs = HookSetup.SearchDirs(paths, (overlayPlan ?? OverlayPlanner.Plan(overlayRoot, paths.ModulesRoot, selections)).Entries, gameRoot);
                foreach (var kv in HookSetup.Environment(hook, dirs, verbose: opts.ContainsKey("hook-verbose"), sidecarPath: diagnosticData is null ? HookSetup.SidecarPathFor(DateTime.Now) : Path.Combine(paths.LogsDir, $"hook-{Guid.NewGuid():N}.log"), desktopDir: HookSetup.DesktopFrameworkDir(gameRoot))) extraEnv[kv.Key] = kv.Value;
            }
        }

        // The normal desktop/profile path prepares validated operation sessions. Diagnostic --data-dir launches use
        // this equivalent path only for the explicit, exact Bellum 1.3.1 acceptance token; contract metadata stays
        // unvalidated and all other ad-hoc launches remain unchanged.
        var validationEligible = ModderLords.Analysis.CompatibilityPlanner.BundledContracts().Any(c =>
            ModderLords.Operations.OperationValidationMode.Allows(c.Id) && selections.Any(s => s.Module.Id == c.Module));
        if (validationEligible)
        {
            if (!selections.Any(s => s.Module.Id == ModderLords.Coop.Launch.LaunchSession.SyncModuleId))
            {
                Console.Error.WriteLine("[ModderLords] isolated Bellum validation requires --settings-sync");
                return 2;
            }
            var validationProfile = new Profile { AutomaticCompatibility = true };
            validationProfile.Mods = selections.Select(s => new ProfileMod
            {
                Id = s.Module.Id, Role = s.Role, Enabled = true, SourcePath = s.Module.FolderPath,
            }).ToList();
            var operationReport = OperationAnalysisService.Analyze(OperationAnalysisService.CreateRequest(validationProfile,
                new(catalog, selections, order), gameRoot ?? "", paths.ServerBin), cacheDirectory: Path.Combine(paths.DataDir, "analysis-cache"));
            foreach (var decision in operationReport.Plan.Contracts)
                Console.WriteLine($"[ModderLords] operations: {decision.Contract.Operation}: {decision.Decision} — {decision.Reason}");
            foreach (var gap in operationReport.Gaps)
                Console.WriteLine($"[ModderLords] operations gap: {gap.Module}: {gap.Code} — {gap.Detail}");
            if (!operationReport.Plan.RequiresRuntime)
            {
                Console.Error.WriteLine("[ModderLords] isolated Bellum validation did not produce an active runtime plan");
                return 2;
            }
            if (!opts.ContainsKey("dry-run"))
            {
                var operationPath = OperationPreparation.Stage(operationReport.Plan, Path.Combine(paths.DataDir, "operation-sessions"));
                extraEnv[OperationPreparation.PlanEnvironmentVariable] = operationPath;
                extraEnv[OperationPreparation.InputsEnvironmentVariable] = OperationPreparation.StageInputs(operationReport, Path.GetDirectoryName(operationPath)!);
            }
            Console.WriteLine("[ModderLords] WARNING Bellum 1.3.1 adapters enabled for this isolated validation process only; production flags remain false");
        }

        var plan = new LaunchPlan
        {
            Paths = paths,
            ModuleIds = order.ModuleIds,
            EnginePort = int.TryParse(opts.GetValueOrDefault("port"), out var port) ? port : 7210,
            Region = opts.GetValueOrDefault("region") ?? "EU",
            SaveName = opts.GetValueOrDefault("save"),
            Visibility = diagnosticData is null ? null : ModderLords.Core.Profiles.ServerVisibility.None,
            ExtraEnvironment = extraEnv,
        };
        // Decided by the mods, as in LaunchSession.Prepare: on while a selected mod replaces the campaign map, and
        // called both ways so a launch without one restores SandBox's original. --mod-distance-cache is still accepted
        // and changes nothing.
        var cacheModules = selections.Select(x => x.Module).ToList();
        if (!opts.ContainsKey("dry-run"))
            foreach (var m in DistanceCacheOverride.Sync(paths, cacheModules, DistanceCacheOverride.Needed(cacheModules)).Messages)
                Console.WriteLine("[ModderLords] " + m);

        // Pre-flight: the world about to be loaded vs the modules about to load it. This ad-hoc --mods path is the one
        // used for diagnostic runs, so it needs the check as much as LaunchSession.Prepare does. Warn, never block.
        if (createWorld is null)
        {
            foreach (var m in SaveModuleCheck.MessagesForLaunch(paths.SavesDir, plan.SaveName,
                         selections.ToDictionary(x => x.Module.Id, x => x.Module.Version, StringComparer.OrdinalIgnoreCase)))
            {
                var c0 = Console.ForegroundColor;
                Console.ForegroundColor = m.StartsWith("WARNING", StringComparison.Ordinal) ? ConsoleColor.Yellow : ConsoleColor.Gray;
                Console.WriteLine("[ModderLords] " + m);
                Console.ForegroundColor = c0;
            }
        }

        Console.WriteLine("[ModderLords] launch plan");
        foreach (var m in contentMessages) Console.WriteLine("[ModderLords] " + m);
        Console.Write(plan.Describe());
        if (opts.ContainsKey("dry-run")) return 0;

        if (createWorld is not null)
        {
            // Nothing to bootstrap: generating the world is the entire point of this run.
            Console.WriteLine($"[ModderLords] not preparing a save; '{createWorld}' is what this run will create");
        }
        else if (plan.SaveName is { } saveName)
        {
            var prep = SavePreparer.EnsureExists(paths, saveName);
            Console.WriteLine(prep.CreatedFromTemplate
                ? $"[ModderLords] save '{saveName}' did not exist; created a fresh world from {prep.TemplateUsed}"
                : $"[ModderLords] hosting existing save {prep.SavePath}");
        }
        // The official server chooses its save from server-config.json. Render the ad-hoc request explicitly so a
        // previous run cannot make --create-world load an unrelated old campaign (or make --save load the wrong one).
        var configured = ServerConfig.Read(paths.ServerConfigPath);
        var adHocSettings = configured?.Settings ?? new ServerSettings();
        // --port is the ENGINE port. JoinPort is the Coop port clients dial, a different number entirely (7210
        // against 4200 by default), and assigning one to the other both misdirects clients and rewrites the user's
        // server-config.json behind their back. Keep what is configured unless --join-port says otherwise.
        if (int.TryParse(opts.GetValueOrDefault("join-port"), out var joinPort)) adHocSettings.JoinPort = joinPort;
        if (diagnosticData is not null) adHocSettings.Steam = false;
        // --compat is intentionally driven by the existing server-config.json. Preserve its save name when no
        // explicit --save was supplied. World creation is the one exception: it names a scratch save that Coop makes
        // and that is deleted afterwards (WorldCreationRun.StandInName says why).
        var standIn = createWorld is not null ? WorldCreationRun.StandInName() : null;
        var configuredSave = standIn ?? plan.SaveName ?? configured?.SaveName ?? "";
        ServerConfig.Write(paths, configuredSave, adHocSettings);
        CreationDiagnostics? creationDiagnostics = null;
        if (createWorld is not null)
        {
            creationDiagnostics = CreationDiagnostics.Start(paths.LogsDir, plan, createWorld);
            Console.WriteLine($"[ModderLords] creation diagnostics -> {creationDiagnostics.ManifestPath}");
        }
        try { return await RunEngine(plan, opts, selections, creationDiagnostics); }
        finally { if (standIn is not null) WorldCreationRun.RemoveStandIn(paths, standIn); }
    }

    default:
        Console.Error.WriteLine("unknown command " + cmd);
        return 1;
}

OverlayApplier.ApplyResult? ApplyOverlay(List<ModSelection> selections, OverlayPlan? planned = null)
{
    var plan = planned ?? OverlayPlanner.Plan(overlayRoot, paths.ModulesRoot, selections);
    foreach (var e in plan.Entries)
    {
        Console.WriteLine($"[ModderLords] overlay {e.Selection.Module.Id} [{e.Selection.Role}] {e.Kind} <- {e.Selection.Module.FolderPath}");
        foreach (var n in e.Notes) Console.WriteLine($"             - {n}");
    }
    try
    {
        ServerView.Build(paths);
        if (ServerView.Describe(paths) is { } viewNote) Console.WriteLine("[ModderLords] " + viewNote);
        var result = applier.Apply(plan);
        foreach (var a in result.Applied)
            foreach (var c in a.ManifestChanges) Console.WriteLine($"             {a.ModuleId}: {c}");
        foreach (var r in result.Removed) Console.WriteLine("[ModderLords] removed stale junction " + r);
        foreach (var w in result.Warnings) Console.WriteLine("[ModderLords] WARNING " + w);
        if (result.Failed.Count > 0)
        {
            Console.Error.WriteLine($"[ModderLords] overlay failed: {result.Failed.Count} mod(s) could not be linked into the server");
            return null;
        }
        return result;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("[ModderLords] overlay failed: " + ex.Message);
        return null;
    }
}

static List<ModSelection> ParseSelections(string? spec, ModuleCatalog catalog, out List<string> errors)
{
    errors = new List<string>();
    var list = new List<ModSelection>();
    if (string.IsNullOrWhiteSpace(spec)) return list;
    foreach (var item in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        var parts = item.Split(':', 2);
        var id = parts[0];
        var role = ServerRole.Run;
        if (parts.Length == 2 && !Enum.TryParse(parts[1], ignoreCase: true, out role)) { errors.Add($"{item}: unknown role '{parts[1]}' (Run|DependencyOnly|AsShipped|ClientOptional)"); continue; }
        var candidates = catalog.Candidates(id).ToList();
        if (candidates.Count == 0) { errors.Add($"{id}: not found in game Modules, workshop, or custom sources"); continue; }
        // Prefer a folder named after the id (a real install) over workshop-id-named copies, then the highest version.
        var pick = candidates.OrderByDescending(c => c.FolderName.Equals(id, StringComparison.OrdinalIgnoreCase)).ThenByDescending(c => c.Version).First();
        if (candidates.Count > 1) Console.WriteLine($"[ModderLords] {id}: {candidates.Count} copies found, using {pick.FolderPath} ({pick.Version})");
        list.Add(new ModSelection(pick, role));
    }
    return list;
}

static async Task<int> RunEngine(LaunchPlan plan, Dictionary<string, string> opts, IReadOnlyList<ModSelection> selections, CreationDiagnostics? creationDiagnostics = null)
{
    using (creationDiagnostics)
    {
    var quietEngine = opts.ContainsKey("quiet-engine");
    var stopAfter = int.TryParse(opts.GetValueOrDefault("stop-after"), out var s) ? s : 0;
    var logPath = Path.Combine(Path.GetTempPath(), $"modderlords-launch-{DateTime.Now:yyyyMMdd-HHmmss}.log");
    using var log = new StreamWriter(logPath) { AutoFlush = true };
    Console.WriteLine($"[ModderLords] full output -> {logPath}");

    using var engine = EngineProcess.Start(plan);
    creationDiagnostics?.Attach(engine.ProcessId);
    Console.WriteLine($"[ModderLords] engine pid {engine.ProcessId}. Type a command and Enter to send it; 'quit' stops the server.");
    var serving = new TaskCompletionSource();
    // A campaign load that repeats one state forever exits with nothing and logs nothing fatal. Call it out rather
    // than running for minutes looking healthy.
    var stallThreshold = LoadStallDetector.ParseThreshold(opts.GetValueOrDefault("stall-seconds"));
    if (opts.ContainsKey("stall-seconds") && stallThreshold is null)
        Console.Error.WriteLine("[ModderLords] --stall-seconds: expected a number of seconds, or 'off'; using the default");
    var stall = new LoadStallDetector(engine.StartedAt, stallThreshold);
    Console.WriteLine(stall.IsEnabled
        ? $"[ModderLords] will report if loading goes quiet for {stall.Threshold.TotalMinutes:0.#} min (--stall-seconds N, or off)"
        : "[ModderLords] loading-progress warnings are off");
    void Warn(string message)
    {
        log.WriteLine(message);
        var c0 = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine("[ModderLords] " + message);
        Console.ForegroundColor = c0;
    }
    var timedOut = false;
    engine.LineReceived += line =>
    {
        creationDiagnostics?.Record(line);
        if (line.Text.Contains("worldcreate:", StringComparison.OrdinalIgnoreCase) &&
            line.Text.Contains("timed out", StringComparison.OrdinalIgnoreCase)) timedOut = true;
        var c = LogClassifier.Classify(line.Text);
        log.WriteLine($"{line.At:HH:mm:ss.fff} {line.Stream,-6} {c.Category,-10} {line.Text}");
        if (line.Text.Contains("SERVING", StringComparison.Ordinal)) serving.TrySetResult();
        if (stall.Observe(line.Text, line.At) is { } warning) Warn(warning);
        if (quietEngine && c.Category is LogCategory.Engine) return;
        var prev = Console.ForegroundColor;
        Console.ForegroundColor = c.Category switch
        {
            LogCategory.Error => ConsoleColor.Red,
            LogCategory.Warning => ConsoleColor.Yellow,
            LogCategory.Milestone => ConsoleColor.Green,
            LogCategory.ModuleLoad => ConsoleColor.Cyan,
            LogCategory.Server => ConsoleColor.White,
            LogCategory.Coop => ConsoleColor.Magenta,
            LogCategory.Tool => ConsoleColor.Green,
            _ => ConsoleColor.DarkGray,
        };
        Console.WriteLine($"{c.Category,-10} {line.Text}");
        Console.ForegroundColor = prev;
    };

    Console.CancelKeyPress += (_, e) => { e.Cancel = true; _ = engine.StopAsync(TimeSpan.FromSeconds(15)); };

    // Observe() only fires on a line; a run that has gone entirely silent needs the clock polled as well.
    using var stallPoll = new Timer(_ => { if (stall.Check(DateTimeOffset.Now) is { } w) Warn(w); }, null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));

    if (stopAfter > 0)
    {
        _ = Task.Run(async () =>
        {
            var completed = await Task.WhenAny(serving.Task, Task.Delay(TimeSpan.FromSeconds(stopAfter)));
            var reason = completed == serving.Task ? "serving reached" : "timeout reached";
            await Task.Delay(TimeSpan.FromSeconds(5));
            creationDiagnostics?.RecordEvent($"launcher-stop-after reason={reason} seconds={stopAfter}");
            Console.WriteLine($"[ModderLords] auto-stop: {reason}; sending 'stop' over stdin");
            await engine.StopAsync(TimeSpan.FromSeconds(30));
        });
    }
    else
    {
        _ = Task.Run(async () =>
        {
            while (engine.IsRunning)
            {
                var input = Console.ReadLine();
                if (input is null) break;
                if (input.Equals("quit", StringComparison.OrdinalIgnoreCase)) { await engine.StopAsync(TimeSpan.FromSeconds(15)); break; }
                try { await engine.SendCommandAsync(input); } catch (Exception ex) { Console.WriteLine("[ModderLords] send failed: " + ex.Message); }
            }
        });
    }

    var code = await engine.Exited;
    var uptime = DateTimeOffset.Now - engine.StartedAt;
    var loadFailure = code is 0 or WorldCreationRun.CreatedExitCode || serving.Task.IsCompleted ? null
        : ServerLoadFailure.Read(engine.ProcessId, engine.StartedAt, selections);
    var explained = loadFailure?.Describe() ?? ExitCodeExplainer.Explain(code);
    creationDiagnostics?.Complete(code, timedOut, File.Exists(Path.Combine(plan.Paths.SavesDir, (creationDiagnostics?.SaveName ?? "") + ".sav")));
    Console.WriteLine($"[ModderLords] engine exit code {code} after {uptime:hh\\:mm\\:ss}. {explained}");
    log.WriteLine($"[ModderLords] exit {code}: {explained}");
    return code;
    }
}

static Dictionary<string, string> ParseArgs(string[] a)
{
    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < a.Length; i++)
    {
        if (a[i].StartsWith("--"))
        {
            var key = a[i][2..];
            if (i + 1 >= a.Length || a[i + 1].StartsWith("--")) { d[key] = "true"; continue; }
            // --suite may be given more than once; keeping only the last one ran less than was asked, without a word.
            var value = a[++i];
            d[key] = key.Equals("suite", StringComparison.OrdinalIgnoreCase) && d.TryGetValue(key, out var before) ? before + "," + value : value;
        }
        else if (!d.ContainsKey("cmd")) d["cmd"] = a[i];
    }
    return d;
}
