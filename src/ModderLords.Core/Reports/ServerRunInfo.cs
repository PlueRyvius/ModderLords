using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModderLords.Core.Reports;

/// <summary>
/// What a server on a Linux machine runs (run-info.json there), written when it is set up, so its reports can say so
/// while ModderLords is closed.
/// </summary>
public sealed record ServerRunInfo(
    [property: JsonPropertyName("versions")] ReportVersions Versions,
    [property: JsonPropertyName("mods")] IReadOnlyList<ReportedMod> Mods)
{
    /// <summary>
    /// A fingerprint of each mod's files by id, to tell two builds of one version apart (Update server). Stays on the machine:
    /// reports carry <see cref="Mods"/> only.
    /// </summary>
    [JsonPropertyName("builds"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? Builds { get; init; }

    public string ToJson() => JsonSerializer.Serialize(this);

    /// <summary>Null when the text is not one.</summary>
    public static ServerRunInfo? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<ServerRunInfo>(json) is { Versions: not null, Mods: not null } info ? info : null; }
        catch (JsonException) { return null; }
    }
}
