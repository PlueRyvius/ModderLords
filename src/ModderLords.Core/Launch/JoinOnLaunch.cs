using ModderLords.Core.Profiles;

namespace ModderLords.Core.Launch;

/// <summary>
/// Joining a Live Server without typing its address: the game is started with the address on its command line, and
/// ModderLords.Compat (JoinOnLaunch there) joins from the main menu, as Coop's own Direct IP button does. Coop's
/// <c>/autoconnect</c> is not used: it rewrites the player's engine_config.txt (<see cref="Smoke.EngineConfigGuard"/>).
/// </summary>
public static class JoinOnLaunch
{
    /// <summary>Followed by host:port and the server's name, escaped. Kept in step with JoinRequest.Flag in ModderLords.CompatSync.</summary>
    public const string Flag = "/modderlords-join";
    public const int DefaultPort = 4200;
    /// <summary>The first ModderLords.Compat that reads <see cref="Flag"/>. An older one ignores it.</summary>
    public static readonly Version FirstCompat = new(0, 1, 71);

    /// <summary>
    /// Whether starting the game for this server also joins it: its ModderLords.Compat has to know how, and a server
    /// with a password still has to be joined by hand, since the password goes in on Coop's own screen.
    /// </summary>
    public static bool Works(LiveServer server) => !server.Password
        && server.Mods.FirstOrDefault(m => m.Id.Equals("ModderLords.Compat", StringComparison.OrdinalIgnoreCase)) is { } compat
        && Version.TryParse(compat.Version.TrimStart('v', 'V'), out var version) && version >= FirstCompat;

    /// <summary>What to add to the game's command line for this profile; empty unless it belongs to a listed Live Server.</summary>
    public static IReadOnlyList<string> Arguments(Profile profile) =>
        LiveServers.For(profile) is { } server && Works(server) ? Arguments(server) : [];

    internal static IReadOnlyList<string> Arguments(LiveServer server) =>
        [Flag, server.Address.Contains(':') ? server.Address : $"{server.Address}:{DefaultPort}", Uri.EscapeDataString(server.Name)];
}
