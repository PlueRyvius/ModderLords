using System.Globalization;

namespace ModderLords.Remote;

/// <summary>
/// A server set up on a Linux machine. <paramref name="ProfileName"/> is null for one set up before the machine kept
/// it. <paramref name="Running"/> is also true while it starts, stops, or waits to start again after a crash.
/// </summary>
/// <param name="Serving">The world is loaded and players can join.</param>
/// <param name="Players">How many were on when the server last said so; null before it has.</param>
/// <param name="Live">It is one of ModderLords' Live Servers (docs/LIVE-SERVERS.md).</param>
public sealed record RemoteServer(string Slug, string? ProfileName, bool Running, int? JoinPort, bool Serving = false, int? Players = null, bool Live = false)
{
    /// <summary>What to call it: its profile's name, or the short one its folder has.</summary>
    public string Name => ProfileName ?? Slug;
}

/// <summary>Why a server cannot be launched on a machine as it is: <paramref name="Other"/> is in the way.</summary>
/// <param name="SameFolder">Its folder is the one this profile would use; otherwise it runs on the same join port.</param>
/// <param name="FreeJoinPort">The next join port no server on the machine is set to.</param>
public sealed record ServerConflict(RemoteServer Other, bool SameFolder, int FreeJoinPort);

/// <summary>The servers on a Linux machine, read with one command. Only reads: nothing there is started or changed.</summary>
public static class RemoteServerList
{
    /// <summary>
    /// A block of lines per server folder. assemble.sh's .old and .new folders are not servers. LAST is the newest sign of
    /// life in this run's log: Coop's line once the world is up, or the pulse it writes every few seconds, which has the
    /// number of players. Only the end of the log is read, as it can be large.
    /// </summary>
    internal static readonly string Command =
        $"for d in {RemoteLayout.Root}/servers/*/; do n=$(basename \"$d\"); case \"$n\" in *.old|*.new|'*') continue;; esac; " +
        "v=/var/lib/modderlords/$n; echo \"SERVER $n\"; " +
        "echo \"STATE $(systemctl show -p ActiveState --value \"modderlords-coop@$n.service\")\"; " +
        "echo \"NAME $(head -n 1 \"$v/profile.name\" 2>/dev/null)\"; " +
        "echo \"PORT $(sed -n 's/^ *\"port\" *: *\\([0-9][0-9]*\\).*/\\1/p' \"$v/server-config.json\" 2>/dev/null | head -n 1)\"; " +
        "[ -f \"$v/live-server.json\" ] && echo LIVE yes; " +
        "echo \"LAST $(tail -c 200000 \"$v/server.log\" 2>/dev/null | grep -aoE 'SERVING|pulse: .* players=[0-9]+' | tail -n 1 | sed 's/.* players=/players=/')\"; done";

    public static IReadOnlyList<RemoteServer> Read(RemoteShell shell)
    {
        var result = shell.Run(Command, TimeSpan.FromSeconds(30));
        return result.Ok ? Parse(result.Output) : throw new InvalidOperationException("Could not list the machine's servers: " + result.Error.Trim());
    }

    public static IReadOnlyList<RemoteServer> Read(RemoteHost host)
    {
        using var shell = RemoteShell.Connect(host);
        return Read(shell);
    }

    /// <summary>Lines before the first SERVER (a machine that prints a greeting) and unknown ones are ignored.</summary>
    internal static IReadOnlyList<RemoteServer> Parse(string output)
    {
        var list = new List<RemoteServer>();
        var active = false;
        foreach (var raw in output.Split('\n'))
        {
            var parts = raw.Trim().Split(' ', 2);
            var value = parts.Length == 2 ? parts[1].Trim() : "";
            if (parts[0] == "SERVER") { if (value.Length > 0) list.Add(new RemoteServer(value, null, false, null)); continue; }
            if (list.Count == 0) continue;
            if (parts[0] == "STATE") active = value == "active";
            list[^1] = parts[0] switch
            {
                "STATE" => list[^1] with { Running = value is not ("" or "inactive" or "failed") },
                "NAME" => list[^1] with { ProfileName = value.Length > 0 ? value : null },
                "PORT" => list[^1] with { JoinPort = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : null },
                "LIVE" => list[^1] with { Live = true },
                // The log of a stopped or crashed server still ends with these.
                "LAST" when active && value.Length > 0 => list[^1] with
                {
                    Serving = true,
                    Players = value.StartsWith("players=", StringComparison.Ordinal) && int.TryParse(value["players=".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null,
                },
                _ => list[^1],
            };
        }
        return list;
    }

    /// <summary>
    /// The server in the folder this profile uses, unless it is another profile's (<see cref="RemoteHosts.Slug"/> gives
    /// "Lab Rat 1" and "lab-rat-1" the same folder). Another name counts as another profile only while this PC still has
    /// a profile with it: otherwise it is this one, renamed since.
    /// </summary>
    public static RemoteServer? Mine(IReadOnlyList<RemoteServer> servers, string profileName, Func<string, bool> profileExists) =>
        InFolder(servers, profileName) is { } s && !IsOthers(s, profileName, profileExists) ? s : null;

    /// <summary>
    /// What is in the way of launching this profile's server: another profile's server in its folder, which the launch
    /// would replace, or another running one on its join port. The engine port is not compared: a Linux server does not
    /// open it.
    /// </summary>
    public static ServerConflict? Conflict(IReadOnlyList<RemoteServer> servers, string profileName, int joinPort, Func<string, bool> profileExists)
    {
        var folder = InFolder(servers, profileName);
        var other = folder is not null && IsOthers(folder, profileName, profileExists) ? folder
            : servers.FirstOrDefault(s => s != folder && s.Running && s.JoinPort == joinPort);
        if (other is null) return null;
        var free = joinPort;
        while (free < 65535 && servers.Any(s => s.JoinPort == free)) free++;
        return new ServerConflict(other, ReferenceEquals(other, folder), free);
    }

    private static RemoteServer? InFolder(IReadOnlyList<RemoteServer> servers, string profileName)
    {
        var slug = RemoteHosts.Slug(profileName);
        return servers.FirstOrDefault(s => s.Slug == slug);
    }

    private static bool IsOthers(RemoteServer server, string profileName, Func<string, bool> profileExists) =>
        server.ProfileName is { } owner && !owner.Equals(profileName, StringComparison.OrdinalIgnoreCase) && profileExists(owner);
}
