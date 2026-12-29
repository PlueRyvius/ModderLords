using System;
using System.Collections.Generic;

namespace ModderLords.CompatSync;

/// <summary>The server the launcher asked this game to join: <c>/modderlords-join host:port escaped-name</c>.</summary>
public sealed class JoinRequest
{
    /// <summary>Kept in step with JoinOnLaunch.Flag in ModderLords.Core.</summary>
    public const string Flag = "/modderlords-join";

    public string Host { get; }
    public int Port { get; }
    public string Name { get; }

    private JoinRequest(string host, int port, string name) { Host = host; Port = port; Name = name; }

    /// <summary>Null when the flag is not there or what follows it is not host:port.</summary>
    public static JoinRequest? From(IList<string>? args)
    {
        if (args == null) return null;
        for (var i = 0; i + 1 < args.Count; i++)
        {
            if (!string.Equals(args[i], Flag, StringComparison.OrdinalIgnoreCase)) continue;
            var address = args[i + 1];
            var colon = address.LastIndexOf(':');
            if (colon <= 0 || !int.TryParse(address.Substring(colon + 1), out var port) || port < 1 || port > 65535) return null;
            var host = address.Substring(0, colon);
            var name = i + 2 < args.Count && !args[i + 2].StartsWith("/", StringComparison.Ordinal) ? Uri.UnescapeDataString(args[i + 2]) : host;
            return new JoinRequest(host, port, name);
        }
        return null;
    }
}

/// <summary>
/// When to join: once, when the main menu has been up with no question open for a moment. Coop and other mods ask
/// theirs there (crash reports, for one), one after another, and those are the player's to answer. A player who goes
/// somewhere else from the menu first has chosen something else, so it is dropped.
/// </summary>
public sealed class JoinTiming
{
    public const float Quiet = 1.5f;
    private float _quiet;
    private bool _seenMenu;
    public bool Done { get; private set; }

    /// <returns>True on the one tick to join.</returns>
    public bool Tick(float dt, bool atMenu, bool questionOpen)
    {
        if (Done) return false;
        if (!atMenu) { Done = _seenMenu; return false; }
        _seenMenu = true;
        if (questionOpen) { _quiet = 0f; return false; }
        _quiet += dt;
        return Done = _quiet >= Quiet;
    }
}
