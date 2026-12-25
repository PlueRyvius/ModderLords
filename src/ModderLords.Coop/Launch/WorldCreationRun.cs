using ModderLords.Coop.Config;
using ModderLords.Coop.Saves;
using ModderLords.Core.Profiles;

namespace ModderLords.Coop.Launch;

/// <summary>
/// A creation pass that ran and left no usable world. Its message is for the host; the rest is what an automatic
/// report needs. <see cref="TimedOut"/>: the launcher stopped it at the time limit, so its exit code means nothing.
/// </summary>
public sealed class WorldCreationFailedException(int exitCode, bool timedOut, TimeSpan ran, ServerLoadFailure? loadFailure)
    : InvalidOperationException(WorldCreationRun.FailureMessage(exitCode, loadFailure))
{
    public int ExitCode { get; } = exitCode;
    public bool TimedOut { get; } = timedOut;
    public TimeSpan Ran { get; } = ran;
    public ServerLoadFailure? LoadFailure { get; } = loadFailure;
}

/// <summary>
/// The creation pass a launch runs before hosting, when its campaign has to be generated with the profile's mods
/// loaded (TAOM always; any other mod set when the profile asks for it): the decision, then one engine run that
/// generates the save and exits. Shared by the Host tab and the in-game test harness's Coop runs, so both make a
/// world the same way. Failure throws <see cref="InvalidOperationException"/> with the reason
/// (<see cref="WorldCreationFailedException"/> when the engine ended without a world).
/// </summary>
public static class WorldCreationRun
{
    /// <summary>The exit code of a creation pass that generated and saved the world.</summary>
    public const int CreatedExitCode = 11;

    /// <summary>What the caller shows while the pass runs. Every member is optional.</summary>
    public sealed class Hooks
    {
        /// <summary>The creation process started (the Host tab keeps it to stop, and starts its progress).</summary>
        public Action<EngineProcess>? Started { get; init; }
        /// <summary>Every line the creation process prints, on the output thread.</summary>
        public Action<EngineLine>? Line { get; init; }
        /// <summary>Exit code, whether the watchdog stopped it, whether the save was written.</summary>
        public Action<int, bool, bool>? Finished { get; init; }
    }

    /// <summary>
    /// Whether <paramref name="profile"/>'s world is one ModderLords generates when its save is missing: TAOM with its
    /// complete recipe, or any other mod set with the Host tab's tick box.
    /// </summary>
    public static bool Generates(Profile profile)
    {
        var ids = profile.EnabledMods.Select(m => m.Id).ToList();
        return TaomLaunchPolicy.IsTaom(ids) ? TaomLaunchPolicy.HasCompleteRecipe(ids) : profile.GenerateWorldWithActiveMods;
    }

    /// <summary>
    /// Whether launching <paramref name="profile"/> must first generate its campaign. A named save that exists is a
    /// campaign to load, and nothing is generated over it. An empty save name gets <paramref name="newSaveName"/>
    /// (written into <paramref name="profile"/>; the caller decides whether to keep it). False also when TAOM's recipe
    /// is incomplete: Prepare then says what is missing.
    /// </summary>
    public static bool Needed(Profile profile, Func<string, bool> saveExists, Func<bool, string> newSaveName, Action<string> say)
    {
        var ids = profile.EnabledMods.Select(m => m.Id).ToList();
        var isTaom = TaomLaunchPolicy.IsTaom(ids);
        if (!isTaom && !profile.GenerateWorldWithActiveMods) return false;
        var named = !string.IsNullOrWhiteSpace(profile.SaveName);
        if (!named) profile.SaveName = newSaveName(isTaom);
        if (saveExists(profile.SaveName))
        {
            if (profile.GenerateWorldWithActiveMods || !named) say($"loading the existing save '{profile.SaveName}'; no world is being generated");
            return false;
        }
        if (!named) say($"no save was selected; creating '{profile.SaveName}' automatically");
        return !isTaom || TaomLaunchPolicy.HasCompleteRecipe(ids);
    }

    /// <summary>
    /// Runs the creation pass for <paramref name="prepared"/> (a plan prepared with world creation allowed) and waits
    /// for <paramref name="saveName"/> to be written. Diagnostics go to <paramref name="logDir"/>. On return the save
    /// exists; prepare again (without creation) to serve it.
    /// </summary>
    public static async Task RunAsync(LaunchSession.Prepared prepared, string saveName, ServerSettings server, string logDir,
        Action<string> say, Hooks? hooks = null, CancellationToken cancel = default)
    {
        var standIn = StandInName();
        ServerConfig.Write(prepared.Paths, standIn, server);
        try { await RunCreationAsync(prepared, saveName, logDir, say, hooks, cancel); }
        finally { RemoveStandIn(prepared.Paths, standIn); }
    }

    /// <summary>
    /// The save the creation pass names in server-config.json: a scratch name, never an existing campaign. A stale
    /// name could make the official host load an older campaign before the creation hook gets control. No name makes
    /// Coop fall back to its autosave 'saveauto1' and compare that save's War Sails with the server's, so a War Sails
    /// world could not be made beside an older saveauto1 (exit code 9, 2026-12-16). The new save's own name won't do
    /// either: Coop makes a save it cannot find from its template (the War Sails one when War Sails is on) before the
    /// hook takes over, and the creation hook then refuses to overwrite it. So Coop gets this name, makes its copy
    /// here, and the copy is deleted after the pass (<see cref="RemoveStandIn"/>).
    /// </summary>
    public static string StandInName() => "modderlords-creating-" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>Deletes the stand-in save Coop made for the creation pass, and its session file.</summary>
    public static void RemoveStandIn(ServerPaths paths, string standIn)
    {
        var save = SavePreparer.SavePath(paths, standIn);
        foreach (var file in new[] { save, SavePreparer.SessionPath(save) })
            try { if (File.Exists(file)) File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What a creation pass that made no world says, with the mod that stopped it when the engine's log names one.</summary>
    public static string FailureMessage(int code, ServerLoadFailure? failure) =>
        $"World creation stopped with exit code {code}; no usable save was written." + (failure is null ? "" : " " + failure.Describe());

    private static async Task RunCreationAsync(LaunchSession.Prepared prepared, string saveName, string logDir,
        Action<string> say, Hooks? hooks, CancellationToken cancel)
    {
        var creationPlan = LaunchSession.CreateWorldPlan(prepared, saveName);
        using var diagnostics = CreationDiagnostics.Start(logDir, creationPlan, saveName);
        say($"world creation diagnostics -> {diagnostics.ManifestPath}");
        // A creation pass that is not creating anything looks exactly like a healthy server, because that is what it
        // becomes: on 2026-09-19 a profile with Server guards off set the creation variables, loaded no module that
        // reads them, and quietly served a template world for the full 15-minute budget before the watchdog killed it
        // under a connected player. These two lines are the engine saying "I am serving", which a creation pass never
        // legitimately does - a definitive signal rather than a timing guess, since heavy mods can take many minutes to
        // reach the arming hook.
        var servingInsteadOfCreating = false;
        using var creation = EngineProcess.Start(creationPlan);
        diagnostics.Attach(creation.ProcessId);
        hooks?.Started?.Invoke(creation);
        creation.LineReceived += line =>
        {
            diagnostics.Record(line);
            hooks?.Line?.Invoke(line);
            if (!servingInsteadOfCreating &&
                (line.Text.Contains("[DedicatedServer] pulse:", StringComparison.OrdinalIgnoreCase) ||
                 line.Text.Contains("player entered the campaign", StringComparison.OrdinalIgnoreCase)))
                servingInsteadOfCreating = true;
        };
        // The compat module normally exits at the same deadline. Keep a launcher-side watchdog as well so a native
        // hang cannot leave a half-started creation process behind indefinitely.
        var exit = creation.Exited;
        var watchdog = Task.Delay(TimeSpan.FromSeconds(LaunchSession.DefaultCreateWorldTimeoutSeconds + 30), cancel);
        // Polled rather than awaited on the flag: the flag is set from the output thread, and the point is to stop
        // within seconds of the engine revealing itself, not to wait out the 15-minute budget first.
        var served = Task.Run(async () =>
        {
            while (!servingInsteadOfCreating && !exit.IsCompleted && !cancel.IsCancellationRequested)
                await Task.Delay(250);
            return servingInsteadOfCreating;
        });
        var completed = await Task.WhenAny(exit, watchdog, served);
        if (completed == served && servingInsteadOfCreating && !exit.IsCompleted)
        {
            diagnostics.RecordEvent("creation-process-began-serving; no world was being created; stopping");
            say("the creation pass started serving instead of generating a world: " +
                $"nothing in the module list acted on the creation request. Check that {LaunchSession.CompatModuleId} is loaded.");
            await creation.StopAsync(TimeSpan.FromSeconds(20));
            throw new InvalidOperationException(
                "World creation did not start: the engine began hosting instead. The compat module " +
                $"({LaunchSession.CompatModuleId}) is what performs world creation, so it has to be loaded for this to work.");
        }
        var timedOut = completed != exit;
        var code = timedOut ? await creation.StopAsync(TimeSpan.FromSeconds(20)) : await exit;
        if (timedOut)
        {
            diagnostics.RecordEvent(cancel.IsCancellationRequested
                ? "cancelled; process-stop-requested"
                : $"launcher-watchdog timeout seconds={LaunchSession.DefaultCreateWorldTimeoutSeconds + 30}; process-stop-requested");
            say(cancel.IsCancellationRequested
                ? "world creation was cancelled; the creation process was stopped"
                : "world creation exceeded its 15-minute limit; the creation process was stopped");
        }
        var saveExists = SavePreparer.Exists(prepared.Paths, saveName);
        diagnostics.Complete(code, timedOut, saveExists);
        hooks?.Finished?.Invoke(code, timedOut, saveExists);
        cancel.ThrowIfCancellationRequested();
        if (code != CreatedExitCode || !saveExists)
        {
            // A mod that throws while loading ends the engine before it can print why; only its own log names the mod.
            var failure = timedOut ? null : ServerLoadFailure.Read(creation.ProcessId, creation.StartedAt, prepared.Selections);
            throw new WorldCreationFailedException(code, timedOut, DateTimeOffset.Now - creation.StartedAt, failure);
        }
    }
}
