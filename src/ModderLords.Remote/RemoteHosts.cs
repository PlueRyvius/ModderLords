using System.Text.Json;
using ModderLords.Core.Profiles;

namespace ModderLords.Remote;

/// <summary>
/// A Linux machine ModderLords hosts on. <see cref="HostKeySha256"/> is the SSH host key's fingerprint as first seen
/// (trust on first use); a different key later is refused, because that is what a machine in the middle looks like.
/// No password is ever kept: it is used once, to install <see cref="RemoteKeys"/>' key, and forgotten.
/// </summary>
public sealed record RemoteHost(string Name, string Address, int Port, string User, string HostKeySha256)
{
    public string Describe() => $"{User}@{Address}" + (Port == 22 ? "" : ":" + Port);
}

/// <summary>The remote hosts this PC knows, in remote\hosts.json under the ModderLords data folder.</summary>
public static class RemoteHosts
{
    public static string Dir => Path.Combine(ProfileStore.RootDir, "remote");
    private static string FilePath => Path.Combine(Dir, "hosts.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static IReadOnlyList<RemoteHost> All()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<List<RemoteHost>>(File.ReadAllText(FilePath), Json) ?? []
                : [];
        }
        catch (JsonException) { return []; }
    }

    public static RemoteHost? Find(string nameOrAddress) =>
        All().FirstOrDefault(h => h.Name.Equals(nameOrAddress, StringComparison.OrdinalIgnoreCase))
        ?? All().FirstOrDefault(h => h.Address.Equals(nameOrAddress, StringComparison.OrdinalIgnoreCase));

    public static void Save(RemoteHost host)
    {
        var list = All().Where(h => !h.Name.Equals(host.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        list.Add(host);
        Directory.CreateDirectory(Dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(list.OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ToList(), Json));
    }

    /// <summary>A name safe for file names and systemd instance names: letters, digits and '-'.</summary>
    public static string Slug(string name)
    {
        var chars = name.Trim().ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray();
        var slug = string.Join("-", new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length == 0 ? "default" : slug.Length > 40 ? slug[..40].TrimEnd('-') : slug;
    }
}
