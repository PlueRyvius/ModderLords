using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ModderLords.Core.Compat;
using ModderLords.Core.Export;
using ModderLords.Core.Saves;

namespace ModderLords.Core.Profiles;

/// <summary>
/// The next live-servers.json, made from what a Live Server is about to run. ModderLords only writes the file: putting it
/// on GitHub is the maintainer's own step, after joining the updated server once.
/// </summary>
public static class LiveServerList
{
    public sealed record Next(string Json, IReadOnlyList<string> Problems);

    /// <param name="Id">The server's name as its machine has it (<c>remote live --server</c>).</param>
    /// <param name="Changes">What this revision changed, for the card. Empty keeps none.</param>
    /// <param name="Address">Where players join, for a server that is not on the list yet.</param>
    /// <param name="Rebuilt">Mods that change without a new version, so the release on the list is no longer theirs.</param>
    /// <param name="Downloaded">Mods whose copy came from ModderLords' own store, so not from the Workshop.</param>
    public sealed record Update(string Id, int Revision, DateOnly Date, IReadOnlyList<string> Changes, string Address, string? Game, bool WarSails, bool Password,
        IReadOnlySet<string> Downloaded, IReadOnlySet<string> Rebuilt);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// The whole list with this server's entry brought up to date, or added. What a person wrote on the card stays;
    /// what the server runs is replaced. <see cref="Next.Problems"/> says what has to be filled in by hand.
    /// </summary>
    public static Next Make(IReadOnlyList<LiveServer> current, Update update, ModListFile mods, IReadOnlyList<VerifiedMod> knownReleases)
    {
        var problems = new List<string>();
        var old = current.FirstOrDefault(s => s.Id == LiveServers.IdPrefix + update.Id);
        var date = update.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var entry = new LiveServer
        {
            Id = LiveServers.IdPrefix + update.Id,
            Name = old?.Name ?? update.Id,
            Description = old?.Description ?? "",
            Address = old?.Address ?? update.Address,
            Game = update.Game ?? old?.Game ?? "",
            WorldStarted = old?.WorldStarted ?? date,
            WarSails = update.WarSails,
            Password = update.Password,
            Revision = update.Revision,
            RevisionDate = date,
            Changes = update.Changes.ToList(),
            TryThis = old?.TryThis ?? [],
            Verifications = old?.Verifications ?? [],
            Mods = mods.Mods.Select(m => ModFor(m, old, update, knownReleases, problems)).ToList(),
        };
        if (old is null) problems.Add($"{update.Id} was not on the list: check its name, description, address and the date its world started");
        var file = new LiveServersFile { Servers = current.Select(s => s.Id == entry.Id ? entry : s).ToList() };
        if (old is null) file.Servers.Add(entry);

        var node = JsonSerializer.SerializeToNode(file, Json)!.AsObject();
        foreach (var server in node["servers"]!.AsArray().Select(n => n!.AsObject()))
        {
            server["id"] = server["id"]!.GetValue<string>()[LiveServers.IdPrefix.Length..];
            foreach (var empty in server.Where(p => p.Value is JsonArray { Count: 0 } && p.Key != "mods").Select(p => p.Key).ToList()) server.Remove(empty);
        }
        var text = node.ToJsonString(Json) + "\n";
        try { LiveServers.Parse(text); }
        catch (InvalidDataException ex) { problems.Add("ModderLords would refuse this list: " + ex.Message); }
        return new(text, problems);
    }

    private static VerifiedMod ModFor(ModListFile.ModEntry m, LiveServer? old, Update update, IReadOnlyList<VerifiedMod> knownReleases, List<string> problems)
    {
        if (LiveServers.IsCompatModule(m.Id)) return new VerifiedMod { Id = m.Id, Version = m.Version };
        var before = old?.Mods.FirstOrDefault(o => o.Id.Equals(m.Id, StringComparison.OrdinalIgnoreCase));
        if (before is not null && !update.Rebuilt.Contains(m.Id) && SaveHeaderReader.VersionsEqual(before.Version, m.Version)) return before;
        if (knownReleases.FirstOrDefault(k => k.GitHub is not null && !k.NamesABuild && k.Id.Equals(m.Id, StringComparison.OrdinalIgnoreCase) && SaveHeaderReader.VersionsEqual(k.Version, m.Version)) is { } known)
            return new VerifiedMod { Id = m.Id, Version = m.Version, GitHub = known.GitHub, WorkshopId = known.WorkshopId, WorkshopVersion = known.WorkshopVersion };
        if (!update.Downloaded.Contains(m.Id) && m.Source is { } link && Regex.Match(link, @"[?&]id=(\d+)") is { Success: true } id && ulong.TryParse(id.Groups[1].Value, out var item))
            return new VerifiedMod { Id = m.Id, Version = m.Version, WorkshopId = item };
        if (before?.Page is { } page) return new VerifiedMod { Id = m.Id, Version = m.Version, Page = page };
        problems.Add($"say where players get {m.Id} {m.Version}: its GitHub release with the zip's SHA-256, its Workshop item or its Nexus page");
        return new VerifiedMod { Id = m.Id, Version = m.Version };
    }
}
