using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ModderLords.CompatSync;

namespace ModderLords.Testing;

/// <summary>
/// Wires the test agent into the game: created at submodule load when the launcher's test switch is present
/// (<see cref="TestRunSwitch"/>), ticked every frame. Without the switch nothing here does anything.
/// </summary>
internal static class TestHost
{
    private static TestAgent? _agent;

    /// <summary>
    /// <see cref="TestRunSwitch.TestPlayerIdSlot"/> of this game's switch: N for client:N with N of 2 or more, else 0.
    /// Only then does the submodule install TestPlayerId.
    /// </summary>
    internal static int TestPlayerIdSlot { get; private set; }

    private static bool _modulesLoaded;
    private static bool _isServer;
    private static DateTime _nextJoinArm;

    /// <summary>From OnBeforeInitialModuleScreenSetAsRoot: every module's OnSubModuleLoad, Coop's included, has run.</summary>
    internal static void ModulesLoaded()
    {
        _modulesLoaded = true;
        if (_agent != null && !_isServer) SkipIntroVideo();
    }

    /// <summary>
    /// The TaleWorlds logo video plays once, from Module.SetInitialModuleScreenAsRootScreen, unless the module's private
    /// _splashScreenPlayed is already set (or a debugger is attached); there is no launch option for it. That method
    /// calls every submodule's OnBeforeInitialModuleScreenSetAsRoot just before it looks, so setting the flag from there
    /// takes a test run straight to the main menu. Every ModderLords launch already moves the video aside
    /// (ModderLords.Core.Launch.IntroVideo); this is for a test run where that could not be done.
    /// </summary>
    private static void SkipIntroVideo()
    {
        try
        {
            var module = TaleWorlds.MountAndBlade.Module.CurrentModule;
            var played = typeof(TaleWorlds.MountAndBlade.Module).GetField("_splashScreenPlayed",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (module == null || played == null) { Log.Info("TEST MODE: could not find the intro video's flag; the video plays"); return; }
            if ((bool)played.GetValue(module)) return;
            played.SetValue(module, true);
            Log.Info("TEST MODE: intro video skipped");
        }
        catch (Exception ex) { Log.Info("TEST MODE: could not skip the intro video: " + ex.GetBaseException().Message); }
    }

    internal static void Init()
    {
        var isServer = _isServer = Directory.GetCurrentDirectory().EndsWith("Win64_Shipping_Server", StringComparison.OrdinalIgnoreCase);
        var runSwitch = TestRunSwitch.From(Environment.GetCommandLineArgs(), Environment.GetEnvironmentVariable(TestRunSwitch.Variable), isServer);
        if (runSwitch == null) return;
        if ((runSwitch.Side == "server") != isServer)
        {
            Log.Warn($"TEST MODE refused: the switch says {runSwitch.Side}, but this game is the {(isServer ? "server" : "player's game")}");
            return;
        }
        BuiltInSteps.Register();
        TestPlayerIdSlot = runSwitch.TestPlayerIdSlot;
        _agent = new TestAgent(runSwitch, Log.Info, TakeScreenshot, Versions,
            id => TaleWorlds.ModuleManager.ModuleHelper.GetActiveModules().Any(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));
        // Info, not a warning: the smoke test counts warnings while joining as failures.
        Log.Info($"TEST MODE: this game was started for a ModderLords test run ({runSwitch.Side}); test steps may change the world");
    }

    /// <summary>
    /// From the submodule's constructor, before any module loads: in a test run, start watching Coop's logger, which
    /// must be seen before Coop's own load sets it up. Otherwise only reads the command line and environment.
    /// </summary>
    internal static void Construct()
    {
        var isServer = Directory.GetCurrentDirectory().EndsWith("Win64_Shipping_Server", StringComparison.OrdinalIgnoreCase);
        var runSwitch = TestRunSwitch.From(Environment.GetCommandLineArgs(), Environment.GetEnvironmentVariable(TestRunSwitch.Variable), isServer);
        if (runSwitch == null) return;
        // Coop's own log is empty in every run (built before Coop sets it up), so a copy is written into the run folder.
        CoopWatch.WatchLogger(Path.Combine(runSwitch.Folder, "coop-" + runSwitch.Side.Replace(':', '-') + ".log"));
        // On-screen errors from the start: a mod's load failure shows before the agent's first tick.
        ErrorSteps.Arm(DateTime.UtcNow);
    }

    internal static void Tick()
    {
        if (_agent == null) return;
        if (_agent.Ended && _agent.Next is { } next) HandOver(next);
        if (_agent.Ended) return;
        // A mod's behaviour listens from the campaign's load; so does the probe, before any player joins.
        if (_isServer) CreationSteps.Probe();
        // The join signal exists on a player's game only. Arm it once every module has loaded: Coop's broker builds Coop's
        // logger when first touched, and touching it before Coop's own load sets up its log empties Coop's log (run 5,
        // where this ran on the server before Coop loaded).
        // Once a second, not every frame: when a Coop update renamed the signal, each try scans every loaded assembly.
        var now = DateTime.UtcNow;
        ErrorSteps.Arm(now);
        if (_modulesLoaded && !_isServer && CoopWatch.JoinUnavailable != null && CoopWatch.JoinReadyAt == null && now >= _nextJoinArm)
        {
            _nextJoinArm = now.AddSeconds(1);
            CoopWatch.ArmJoin();
        }
        _agent.Tick(now);
        VideoSteps.Tick();
    }

    /// <summary>
    /// The launcher moved this game on to the next suite's run folder (a Coop run that keeps one player's game across
    /// suites): a new agent there, and the messages seen so far forgotten, so the next suite's game.noErrors sees its
    /// own. Coop's log copy stays in the first run's folder.
    /// </summary>
    private static void HandOver(TestRunSwitch next)
    {
        ErrorSteps.Forget();
        _agent = new TestAgent(next, Log.Info, TakeScreenshot, Versions,
            id => TaleWorlds.ModuleManager.ModuleHelper.GetActiveModules().Any(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));
        Log.Info($"TEST MODE: this game now runs the test run in {next.Folder}");
    }

    private static bool TakeScreenshot(string path)
    {
        TaleWorlds.Engine.Utilities.TakeScreenshot(path);
        return true;
    }

    /// <summary>The Version in the SubModule.xml at <paramref name="relative"/> from the assembly's folder.</summary>
    private static string? ModuleVersion(System.Reflection.Assembly assembly, string relative)
    {
        try
        {
            var xml = Path.Combine(Path.GetDirectoryName(assembly.Location)!, relative, "SubModule.xml");
            // Native writes <Version value = "v1.4.8"/>, with spaces around the '='.
            var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(xml), "<Version\\s+value\\s*=\\s*[\"']([^\"']+)[\"']");
            return match.Success ? match.Groups[1].Value : null;
        }
        catch { return null; }
    }

    private static IDictionary<string, string> Versions()
    {
        // Read from the modules' SubModule.xml: the assemblies' own versions say 1.0.0.0, and the server has no
        // parameters file to read the game's version from.
        var versions = new Dictionary<string, string> { ["modderlords"] = SyncSubModule.Version };
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var name = assembly.GetName().Name;
            if (name == "TaleWorlds.CampaignSystem") versions["game"] = ModuleVersion(assembly, Path.Combine("..", "..", "Modules", "Native")) ?? "";
            if (name == "Coop.Core") versions["coop"] = ModuleVersion(assembly, Path.Combine("..", "..")) ?? "";
        }
        return versions;
    }
}
