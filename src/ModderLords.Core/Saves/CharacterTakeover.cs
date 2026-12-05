using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModderLords.Core.Saves;

/// <summary>
/// A request that one player take over a hosted single-player save's own character instead of making a new one.
///
/// Importing a save only records who that player is, in &lt;save&gt;.takeover.json beside it: the save's hero, party and
/// clan cannot be read from outside the game. The server's ModderLords module reads the request when it loads the
/// world (its path travels in <see cref="Variable"/>), moves the save's main party into a party of the hero's own
/// before Coop removes it, and adds the player to Coop's list. Once Coop's session file lists that player the request
/// has done its work.
/// </summary>
public sealed record CharacterTakeover(
    [property: JsonPropertyName("controllerId")] string ControllerId,
    [property: JsonPropertyName("platformName")] string? PlatformName = null)
{
    /// <summary>The environment variable a server launch names the request file in.</summary>
    public const string Variable = "MODDERLORDS_CHARACTER_TAKEOVER";

    public static string PathFor(string savePath) => Path.ChangeExtension(savePath, ".takeover.json");

    /// <summary>A player id as Coop keys players: the platform's account id, digits only on Steam.</summary>
    public static bool IsValidId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 32 && id.All(char.IsAsciiDigit);

    public void Write(string savePath)
    {
        if (!IsValidId(ControllerId)) throw new ArgumentException($"'{ControllerId}' is not a player id (a Steam ID is 17 digits).");
        File.WriteAllText(PathFor(savePath), JsonSerializer.Serialize(this));
    }

    /// <summary>The request beside a save, or null when there is none or it cannot be read.</summary>
    public static CharacterTakeover? Read(string savePath)
    {
        try
        {
            var path = PathFor(savePath);
            if (!File.Exists(path)) return null;
            var request = JsonSerializer.Deserialize<CharacterTakeover>(File.ReadAllText(path));
            return request is not null && IsValidId(request.ControllerId) ? request : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The request beside a save that has not yet taken effect: Coop's session file does not list that player. An
    /// unreadable session file counts as not listing them; the server module checks again and does nothing twice.
    /// </summary>
    public static CharacterTakeover? Pending(string savePath)
    {
        var request = Read(savePath);
        return request is null || SessionLists(Path.ChangeExtension(savePath, ".json"), request.ControllerId) ? null : request;
    }

    private static bool SessionLists(string sessionPath, string controllerId)
    {
        try
        {
            if (!File.Exists(sessionPath)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(sessionPath));
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("Players", out var players) && players.ValueKind == JsonValueKind.Array
                && players.EnumerateArray().Any(p => p.ValueKind == JsonValueKind.Object
                    && p.TryGetProperty("ControllerId", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() == controllerId);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return false; }
    }
}
