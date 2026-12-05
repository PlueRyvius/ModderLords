using System.Text.RegularExpressions;
using ModderLords.Core.Launch;

namespace ModderLords.Core.Saves;

/// <summary>A Steam account that has signed in on this PC: its id and the name other players see.</summary>
public sealed record SteamAccount(string Id, string Name, bool MostRecent)
{
    public override string ToString() => Name.Length == 0 ? Id : $"{Name} ({Id})";
}

/// <summary>
/// Reads Steam's config\loginusers.vdf so a host can pick who takes over a save's character without looking up an
/// id. Only the id, the display name and the most-recent flag are read; the sign-in name is left alone.
/// </summary>
public static class SteamAccounts
{
    private static readonly Regex Block = new("\"(?<id>7656\\d{13})\"\\s*\\{(?<body>[^{}]*)\\}", RegexOptions.Compiled);
    private static readonly Regex Pair = new("\"(?<key>[^\"]+)\"\\s+\"(?<value>(?:\\\\.|[^\"\\\\])*)\"", RegexOptions.Compiled);

    public static IReadOnlyList<SteamAccount> Parse(string loginUsers)
    {
        var found = new List<SteamAccount>();
        foreach (Match block in Block.Matches(loginUsers))
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match pair in Pair.Matches(block.Groups["body"].Value))
                values[pair.Groups["key"].Value] = pair.Groups["value"].Value.Replace("\\\"", "\"").Replace("\\\\", "\\");
            found.Add(new SteamAccount(block.Groups["id"].Value, values.GetValueOrDefault("PersonaName", ""),
                values.GetValueOrDefault("MostRecent") == "1"));
        }
        return found.OrderByDescending(a => a.MostRecent).ToList();
    }

    /// <summary>This PC's accounts, the most recently used first; empty when Steam's list cannot be found.</summary>
    public static IReadOnlyList<SteamAccount> OnThisPc()
    {
        foreach (var root in GamePaths.SteamLibraries())
        {
            try
            {
                var path = Path.Combine(root, "config", "loginusers.vdf");
                if (!File.Exists(path)) continue;
                var accounts = Parse(File.ReadAllText(path));
                if (accounts.Count > 0) return accounts;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return [];
    }
}
