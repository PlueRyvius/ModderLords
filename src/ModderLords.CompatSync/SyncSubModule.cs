using System;
using System.IO;
using System.Linq;
using System.Reflection;
using TaleWorlds.MountAndBlade;

namespace ModderLords.CompatSync;

/// <summary>
/// Client + server half of root compatibility (Layer 2a: settings sync). This assembly is the submodule the engine
/// loads and it references nothing of Coop's. The Coop-touching code lives in an adapter DLL next to it, built once for
/// each shape of Coop (<see cref="CoopBuilds"/>) and loaded by hand once Coop's assemblies are present. Coop then
/// discovers the handlers in that assembly by namespace and constructs them when a session starts.
/// </summary>
public sealed class SyncSubModule : MBSubModuleBase
{
    /// <summary>
    /// This module's version as its SubModule.xml declares it (bin\&lt;platform&gt;\ -> module root). It used to be a
    /// hand-kept constant, which stopped at 0.1.31 while the module moved on and made support logs misleading.
    /// </summary>
    public static string Version => s_version ??= ReadModuleVersion();
    private static string? s_version;

    private static string ReadModuleVersion()
    {
        try
        {
            var bin = System.IO.Path.GetDirectoryName(typeof(SyncSubModule).Assembly.Location) ?? "";
            var xml = System.IO.Path.Combine(bin, "..", "..", "SubModule.xml");
            var match = System.Text.RegularExpressions.Regex.Match(System.IO.File.ReadAllText(xml), "<Version value=\"v?([^\"]+)\"");
            return match.Success ? match.Groups[1].Value : "unknown";
        }
        catch { return "unknown"; }
    }

    private float _sinceTick;
    private float _sinceVerify;
    private float _sinceRelay;
    private bool _adapterTried;
    private MethodInfo? _adapterTick;
    private MethodInfo? _adapterRelayTick;
    private MethodInfo? _adapterVerify;
    private MethodInfo? _adapterTraceFlush;

    protected override void OnSubModuleUnloaded()
    {
        base.OnSubModuleUnloaded();
        TraceFlush("final ");
    }

    /// <summary>Writes the ground-truth trace counters, if the recipe traces anything. Logs once per flush that wrote something.</summary>
    private void TraceFlush(string what = "")
    {
        if (_adapterTraceFlush is null) return;
        try { if (_adapterTraceFlush.Invoke(null, null) is int n && n > 0) Log.Info($"trace: {what}flush wrote {n} method(s)"); }
        catch (Exception ex) { Log.Warn("trace flush failed: " + ex.GetBaseException().Message); }
    }

    private MethodInfo? _beforeCampaign;
    protected override void OnGameStart(TaleWorlds.Core.Game game, TaleWorlds.Core.IGameStarter gameStarterObject)
    {
        base.OnGameStart(game, gameStarterObject);
        TryLoadAdapter();
        if (_beforeCampaign == null && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MODDERLORDS_OPERATION_PLAN")))
            throw new InvalidOperationException("Required operation plan cannot activate: Coop adapter unavailable.");
        _beforeCampaign?.Invoke(null, null);
    }

    public SyncSubModule()
    {
        // Nothing thrown from a submodule's constructor may escape either.
        try { ModderLords.Testing.TestHost.Construct(); }
        catch { }
    }

    protected override void OnSubModuleLoad()
    {
        base.OnSubModuleLoad();
        // Nothing thrown from here may escape: the engine has no catch around submodule load and dies with 0xE0434352.
        try { Log.Info($"v{Version} loaded; settings sources: {SettingsSources.Summary()}; waiting for Coop"); }
        catch (Exception ex) { Log.Warn("load-time probe failed: " + ex); }
        try { SettingsHints.Load(); }
        catch (Exception ex) { Log.Warn("settings hints failed: " + ex.GetBaseException().Message); }
        try { LiveSettings.Init(); }
        catch (Exception ex) { Log.Warn("live settings init failed: " + ex.GetBaseException().Message); }
        try { JoinRefusalNotice.Arm(); }
        catch (Exception ex) { Log.Warn("join refusal note failed to arm: " + ex.GetBaseException().Message); }
        try { ModderLords.Testing.TestHost.Init(); }
        catch (Exception ex) { Log.Warn("test run setup failed: " + ex.GetBaseException().Message); }
    }

    /// <summary>Every module is loaded by now, so Coop's assemblies are present when Coop is enabled.</summary>
    protected override void OnBeforeInitialModuleScreenSetAsRoot()
    {
        base.OnBeforeInitialModuleScreenSetAsRoot();
        ModderLords.Testing.TestHost.ModulesLoaded();
        TryLoadAdapter();
    }

    protected override void OnApplicationTick(float dt)
    {
        base.OnApplicationTick(dt);
        // Inert unless the launcher started this game for a test run (ModderLords.Testing.TestHost).
        ModderLords.Testing.TestHost.Tick();
        _sinceTick += dt;
        _sinceVerify += dt;
        _sinceRelay += dt;
        // Relayed player actions go out soon after the control settles, not on the 3 s settings tick.
        if (_sinceRelay >= 0.25f && _adapterRelayTick is not null)
        {
            _sinceRelay = 0f;
            try { _adapterRelayTick.Invoke(null, null); }
            catch (Exception ex) { Log.Warn("relay tick failed: " + ex.GetBaseException().Message); }
        }
        if (_sinceTick >= 3f)
        {
            _sinceTick = 0f;
            // Discover lazily created settings objects (both sides), then host-side live edits, then the adapter tick
            // broadcasts anything that changed and re-applies snapshots that arrived before their object existed.
            try { CampaignWatch.Tick(); SettingsSources.Refresh(); }
            catch (Exception ex) { Log.Warn("settings discovery failed: " + ex.GetBaseException().Message); }
            // Off unless MODDERLORDS_TERRAIN_PROBE is set, and it disarms itself on the first tick when it is not.
            Diagnostics.TerrainProbe.Tick(Log.Info, Log.Warn);
            LiveSettings.Poll();
            if (_adapterTick is null) { TryLoadAdapter(); }
            else try { _adapterTick.Invoke(null, null); }
                 catch (Exception ex) { Log.Warn("settings broadcast tick failed: " + ex.GetBaseException().Message); }
        }
        // Every 30 s, print the verification counter so a solo join shows server counts vs a client's zeros.
        if (_sinceVerify >= 30f && _adapterVerify is not null)
        {
            _sinceVerify = 0f;
            try { if (_adapterVerify.Invoke(null, null) is string s) Log.Info(s); }
            catch (Exception ex) { Log.Warn("verification summary failed: " + ex.GetBaseException().Message); }
            TraceFlush();
        }
    }

    private void TryLoadAdapter()
    {
        if (_adapterTried) return;
        try
        {
            if (!CoopProbe.Present)
            {
                // Single player, or Coop not loaded yet (it is normally last in the order): try again on the next tick.
                if (!CoopProbe.CoopLoaded) return;
                _adapterTried = true;
                Log.Warn("co-op support is OFF (settings sync, admin tools and per-mod support): this ModderLords does not fit the "
                    + $"installed Coop{CoopProbe.VersionText}. Update ModderLords. " + CoopProbe.Report);
                return;
            }
            _adapterTried = true;
            var dir = Path.GetDirectoryName(typeof(SyncSubModule).Assembly.Location) ?? ".";
            var adapterFile = CoopProbe.Messages.Adapter!;
            var path = Path.Combine(dir, adapterFile);
            if (!File.Exists(path)) { Log.Warn($"co-op support is OFF: {adapterFile}, the part for the installed Coop{CoopProbe.VersionText}, is missing next to the submodule. Reinstall or update ModderLords."); return; }
            var asm = Assembly.LoadFrom(path);
            var bridge = asm.GetType("ModderLords.CompatSync.Coop.Bridge", throwOnError: false);
            _adapterTick = bridge?.GetMethod("Tick", BindingFlags.Public | BindingFlags.Static);
            _adapterRelayTick = bridge?.GetMethod("RelayTick", BindingFlags.Public | BindingFlags.Static);
            _adapterVerify = bridge?.GetMethod("VerificationSummary", BindingFlags.Public | BindingFlags.Static);
            _adapterTraceFlush = bridge?.GetMethod("TraceFlush", BindingFlags.Public | BindingFlags.Static);
            _beforeCampaign = bridge?.GetMethod("BeforeCampaign", BindingFlags.Public | BindingFlags.Static);
            bridge?.GetMethod("InitializeOperations", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
            // Before any campaign loads: a stored menu is reopened the moment a save finishes loading.
            try { if (bridge?.GetMethod("InstallLoadGuards", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null) is string guards) Log.Info(guards); }
            catch (Exception ex) { Log.Warn("load guards failed to install: " + ex.GetBaseException().Message); }
            // Test runs only, and only for client:2 and up (TestRunSwitch.TestPlayerIdSlot): a second player's game on this
            // PC joins as a player of its own. Without that switch TestPlayerId is never touched and nothing is patched.
            if (ModderLords.Testing.TestHost.TestPlayerIdSlot > 0)
            {
                try { if (bridge?.GetMethod("InstallTestPlayerId", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, new object[] { ModderLords.Testing.TestHost.TestPlayerIdSlot }) is string id) Log.Info(id); }
                catch (Exception ex) { Log.Warn("TEST MODE: the test player id failed to install: " + ex.GetBaseException().Message); }
            }
            var typeCount = asm.GetTypes().Length;   // forces the type load now, inside our try, not in some other mod's scan
            Log.Info($"coop adapter loaded ({adapterFile}, {typeCount} types){CoopProbe.VersionText}; handlers will arm when a session starts");
        }
        catch (Exception ex)
        {
            _adapterTried = true;
            Log.Warn("coop adapter failed to load, settings sync disabled: " + ex.GetBaseException().Message);
        }
    }
}

/// <summary>Console (the server launcher captures it) plus a file under Documents\Mount and Blade II Bannerlord\Configs\ModLogs (the only place a client can look).</summary>
public static class Log
{
    private const string Prefix = "[ModderLords.Compat] ";
    private static readonly object Gate = new object();
    private static string? _file;
    private static bool _fileTried;

    public static void Info(string msg) => Write(Prefix + msg);
    public static void Warn(string msg) => Write(Prefix + "WARNING " + msg);

    /// <summary>A sidecar file next to this side's log: ModLogs\{prefix}{client|server}{suffix}. Null when the folder cannot be made.</summary>
    public static string? SideFilePath(string prefix, string suffix)
    {
        try
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var dir = Path.Combine(docs, "Mount and Blade II Bannerlord", "Configs", "ModLogs");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, prefix + Side + suffix);
        }
        catch { return null; }
    }

    private static string? _side;

    /// <summary>
    /// "server" or "client"; in a test run with more than one player's game on this PC, client:N (N ≥ 2) is "client-N",
    /// so each game writes its own log instead of emptying the first one's.
    /// </summary>
    private static string Side => _side ??= ResolveSide();

    private static string ResolveSide()
    {
        if (Directory.GetCurrentDirectory().EndsWith("Win64_Shipping_Server", StringComparison.OrdinalIgnoreCase)) return "server";
        try
        {
            var slot = ModderLords.Testing.TestRunSwitch.From(Environment.GetCommandLineArgs(), null, isServer: false)?.ClientSlot ?? 0;
            return slot >= 2 ? "client-" + slot : "client";
        }
        catch { return "client"; }
    }

    /// <summary>The last lines written, oldest first, for the test step game.sawLog.</summary>
    private static readonly System.Collections.Generic.Queue<string> Recent = new System.Collections.Generic.Queue<string>();

    /// <summary>The first of the last 2000 lines that contains <paramref name="text"/> (case ignored), or null.</summary>
    public static string? FindRecent(string text)
    {
        lock (Gate)
            foreach (var l in Recent)
                if (l.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) return l;
        return null;
    }

    private static void Write(string line)
    {
        Console.WriteLine(line);
        lock (Gate)
        {
            Recent.Enqueue(line);
            while (Recent.Count > 2000) Recent.Dequeue();
        }
        try
        {
            lock (Gate)
            {
                if (!_fileTried)
                {
                    _fileTried = true;
                    var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                    var dir = Path.Combine(docs, "Mount and Blade II Bannerlord", "Configs", "ModLogs");
                    Directory.CreateDirectory(dir);
                    _file = Path.Combine(dir, "ModderLords.Compat-" + Side + ".log");
                    File.WriteAllText(_file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} log started (pid {System.Diagnostics.Process.GetCurrentProcess().Id}){Environment.NewLine}");
                }
                if (_file != null) File.AppendAllText(_file, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

/// <summary>
/// By-name probe of the Coop members the adapter uses, evaluated before the adapter assembly is loaded. A Coop update
/// that moves a member makes the feature report "disabled" instead of throwing inside the engine.
/// </summary>
public static class CoopProbe
{
    private static bool? _present;

    /// <summary>Which adapter build fits this Coop, and where its message types are. Judged again until Coop is loaded.</summary>
    public static CoopBuilds.Choice Messages { get { Ensure(); return _messages!; } }
    private static CoopBuilds.Choice? _messages;

    /// <summary>Whether Coop's assemblies are in the process at all: false in single player and before Coop has loaded.</summary>
    public static bool CoopLoaded => CoopBuilds.CoopLoaded(n => Loaded(n) != null);

    /// <summary>One of the message types ("IMessageBroker", "MessagePayload`1") wherever this Coop has it, or null.</summary>
    public static Type? MessageType(string name) => Loaded(Messages.Assembly)?.GetType(Messages.Namespace + "." + name, false);

    /// <summary>" (Coop 0.1.9)" for a log line; empty when it cannot be read.</summary>
    public static string VersionText
    {
        get
        {
            try
            {
                var v = Loaded("Common")?.GetType("Common.ModInformation", false)?.GetProperty("Version", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null);
                return v == null ? "" : $" (Coop {v})";
            }
            catch { return ""; }
        }
    }

    private static Assembly? Loaded(string name) =>
        AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => !a.IsDynamic && a.GetName().Name == name);
    private static string _report = "";

    public static bool Present { get { Ensure(); return _present == true; } }
    public static string Report { get { Ensure(); return _report; } }

    private static void Ensure()
    {
        var missing = new System.Collections.Generic.List<string>();
        Type? Find(string asm, string name) => Loaded(asm)?.GetType(name, false);
        // Coop.Api.dll is loaded only when something first needs it. The broker class stayed in Common.dll and implements
        // an interface from Coop.Api.dll, so asking for its interfaces loads it, and "not there" then means just that.
        try { Find("Common", "Common.Messaging.MessageBroker")?.GetInterfaces(); }
        catch { }
        _messages = CoopBuilds.Pick((asm, name) => Find(asm, name) != null);
        missing.AddRange(_messages.Missing.Select(t => _messages.Namespace + "." + t));
        var network = Find("Common", "Common.Network.INetwork");
        var peer = Find("LiteNetLib", "LiteNetLib.NetPeer");
        var modInfo = Find("Common", "Common.ModInformation");
        var campaignReady = Find("GameInterface", "GameInterface.Services.GameState.Messages.CampaignReady");
        if (network == null) missing.Add("INetwork");
        else
        {
            // GetMethod(name) throws AmbiguousMatchException on overloads; enumerate instead.
            var methods = network.GetMethods();
            if (!methods.Any(m => m.Name == "SendAll")) missing.Add("INetwork.SendAll");
            if (!methods.Any(m => m.Name == "Send")) missing.Add("INetwork.Send");
        }
        if (peer == null) missing.Add("NetPeer");
        if (modInfo?.GetProperty("IsServer") == null) missing.Add("ModInformation.IsServer");
        if (campaignReady == null) missing.Add("CampaignReady");
        // Not cached while Coop is absent: it may simply not be loaded yet.
        _present = missing.Count == 0;
        _report = missing.Count == 0 ? "all seams present" : "missing: " + string.Join(", ", missing);
    }
}
