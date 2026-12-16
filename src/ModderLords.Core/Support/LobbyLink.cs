using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ModderLords.Core.Support;

/// <summary>
/// Ties a player's report to the host's: Coop logs the Steam lobby on both sides ("Steam lobby N created" on the
/// server, "Joined session Steam lobby N" in the player's game), so both bundles can carry the same short code without
/// anyone typing it. The lobby id itself is redacted from the logs like other Steam ids; only a hash of it is kept.
/// A lobby lasts one server run, so the code links reports from the same run. Joins by address log no lobby.
/// </summary>
public static class LobbyLink
{
    public const string ArchiveName = "server-session.txt";

    private static readonly Regex Created = new(@"\bSteam lobby (\d{6,20}) created\b", RegexOptions.Compiled);
    private static readonly Regex Joined = new(@"\bJoined session Steam lobby (\d{6,20})\b", RegexOptions.Compiled);

    /// <summary>The last lobby a server log says it created, or null.</summary>
    public static string? HostedLobby(string logText) => Last(Created, logText);

    /// <summary>The last lobby a player's Coop_client.log says it joined, or null.</summary>
    public static string? JoinedLobby(string logText) => Last(Joined, logText);

    /// <summary>The short code for a lobby: the same on every PC, and not the lobby id.</summary>
    public static string Code(string lobbyId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("modderlords-lobby:" + lobbyId.Trim()));
        return Convert.ToHexStringLower(hash)[..12];
    }

    /// <summary>
    /// The text of server-session.txt, or null when neither side logged a lobby. <paramref name="serverLogs"/> and
    /// <paramref name="clientLogs"/> are read newest first; the first lobby found on each side wins.
    /// </summary>
    public static string? Describe(IEnumerable<string> serverLogs, IEnumerable<string> clientLogs)
    {
        var hosted = FirstFound(serverLogs, Created);
        var joined = FirstFound(clientLogs, Joined);
        if (hosted is null && joined is null) return null;
        var sb = new StringBuilder();
        if (hosted is not null) sb.Append("hosted: ").Append(Code(hosted)).Append('\n');
        if (joined is not null) sb.Append("joined: ").Append(Code(joined)).Append('\n');
        return sb.ToString();
    }

    /// <summary>Line by line, since a server log can be large: the last match in the first file that has one.</summary>
    private static string? FirstFound(IEnumerable<string> paths, Regex regex)
    {
        foreach (var path in paths)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                string? id = null;
                while (reader.ReadLine() is { } line)
                    if (line.Contains("Steam lobby", StringComparison.Ordinal) && regex.Match(line) is { Success: true } m)
                        id = m.Groups[1].Value;
                if (id is not null) return id;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }

    private static string? Last(Regex regex, string text)
    {
        string? id = null;
        foreach (Match m in regex.Matches(text)) id = m.Groups[1].Value;
        return id;
    }
}
