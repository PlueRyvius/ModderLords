using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;

namespace ModderLords.CompatSync;

/// <summary>
/// Client only, and only when the launcher named a server (<see cref="JoinRequest"/>): joins it from the main menu, and
/// adds a "Join (name)" entry there for the next time, after a failed connection or a visit. The join itself is the
/// message Coop's own Direct IP button sends (Bridge.Join in the Coop adapter), so Coop's checks, its Connecting
/// window with Cancel and its refusals are all as usual.
/// </summary>
internal static class JoinOnLaunch
{
    private static JoinRequest? _request;
    private static readonly JoinTiming Timing = new JoinTiming();
    private static MethodInfo? _join;
    private static bool _inMenu;
    private static bool _saidWaiting;
    private static Task<IPAddress?>? _lookup;

    internal static void Init()
    {
        if (Directory.GetCurrentDirectory().EndsWith("Win64_Shipping_Server", StringComparison.OrdinalIgnoreCase)) return;
        _request = JoinRequest.From(Environment.GetCommandLineArgs());
        if (_request != null) Log.Info($"join on launch: {_request.Name}, once the main menu is up");
    }

    /// <summary>The Coop adapter is loaded. Before the main menu is made, or its entry only shows the next time.</summary>
    internal static void Ready(MethodInfo? join)
    {
        if (_request == null || join == null || _join != null) return;
        _join = join;
        AddToMenu();
    }

    private static void AddToMenu()
    {
        if (_inMenu) return;
        _inMenu = true;
        // On its own, so a game version with another constructor costs the entry and not the join.
        try { AddOption(_request!.Name); }
        catch (Exception ex) { Log.Warn("join on launch: no main menu entry: " + ex.GetBaseException().Message); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AddOption(string name) =>
        TaleWorlds.MountAndBlade.Module.CurrentModule.AddInitialStateOption(new InitialStateOption("ModderLordsJoin", new TextObject("Join " + name.Replace("{", "").Replace("}", "")), 9992,
            Join, () => new ValueTuple<bool, TextObject>(false, new TextObject(""))));

    internal static void Tick(float dt)
    {
        if (_request == null || _join == null) return;
        if (_lookup is { IsCompleted: true } done)
        {
            _lookup = null;
            Send(done);
        }
        if (Timing.Done) return;
        var question = InformationManager.IsAnyInquiryActive();
        if (question && !_saidWaiting && AtMenu)
        {
            _saidWaiting = true;
            Log.Info("join on launch: waiting for the player to answer what the main menu asks");
        }
        if (Timing.Tick(dt, AtMenu, question)) Join();
    }

    private static bool AtMenu => GameStateManager.Current?.ActiveState is InitialState;

    private static void Join()
    {
        if (_lookup != null) return;
        var host = _request!.Host;
        Log.Info("join on launch: joining " + _request.Name);
        // Off the game's thread: a name that does not resolve takes seconds.
        _lookup = Task.Run(() => IPAddress.TryParse(host, out var ip) ? ip
            : Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork));
    }

    private static void Send(Task<IPAddress?> lookup)
    {
        if (!AtMenu) return;
        try
        {
            if (lookup.Exception != null) throw lookup.Exception;
            if (lookup.Result == null) throw new InvalidOperationException("no address found");
            _join!.Invoke(null, new object[] { lookup.Result, _request!.Port });
        }
        catch (Exception ex)
        {
            Log.Warn("join on launch: " + ex.GetBaseException().Message);
            InformationManager.DisplayMessage(new InformationMessage($"ModderLords could not join {_request!.Name}: {ex.GetBaseException().Message}"));
        }
    }
}
