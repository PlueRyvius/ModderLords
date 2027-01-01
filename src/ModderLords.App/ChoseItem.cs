using ModderLords.App.Controls;
using ModderLords.App.Localization;
using ModderLords.Core.Support;

namespace ModderLords.App;

/// <summary>
/// One line of "What ModderLords chose for you" in I have a problem: a choice from the decision record that took
/// something away, named for the player (<see cref="What"/>) with its reason (<see cref="Why"/>).
/// </summary>
internal sealed record ChoseItem(string What, string Why, string Key)
{
    /// <summary>The notable choices, newest first.</summary>
    public static IReadOnlyList<ChoseItem> Notable(IEnumerable<Decision> latest) =>
        latest.Where(DecisionRecord.IsNotable).OrderByDescending(d => d.AtUtc)
            .Select(d => new ChoseItem(Name(d), WhyLink.Text(d), d.Key)).ToList();

    /// <summary>What the choice was about, in words: "Diplomacy on the server", "Starting the server".</summary>
    public static string Name(Decision d)
    {
        var key = d.Key;
        string After(string prefix) => key[prefix.Length..];
        return key switch
        {
            _ when key.StartsWith("server.mod.", StringComparison.OrdinalIgnoreCase) => Loc.F("{0} on the server ({1})", After("server.mod."), Loc.T(d.Outcome)),
            _ when key.StartsWith("server.copy.", StringComparison.OrdinalIgnoreCase) => Loc.F("{0} for the server ({1})", After("server.copy."), Loc.T(d.Outcome)),
            _ when key.StartsWith("client.copy.", StringComparison.OrdinalIgnoreCase) => Loc.F("{0} in your game ({1})", After("client.copy."), Loc.T(d.Outcome)),
            "server.launch" => Loc.T("Starting the server"),
            "server.launch.warnings" => Loc.T("Warnings when the server started"),
            "server.preflight" => Loc.T("Checks before starting the server"),
            "server.package" => Loc.T("Which Coop server runs"),
            "server.gameplaySettings.added" => Loc.T("The server's gameplay settings"),
            "server.join" => Loc.T("A player joining"),
            "host.launch.saveWarSails" => Loc.T("War Sails and the save"),
            "host.launch.coopTerms" => Loc.T("Coop's terms"),
            "host.newWorld.warSails" => Loc.T("War Sails in a new world"),
            "host.newWorld.create" => Loc.T("Creating a new world"),
            "client.game" => Loc.T("Your game folder"),
            "client.baseModules" => Loc.T("Your game's own modules"),
            "client.coop" => Loc.T("Which Coop your game loads"),
            "client.matchesServer" => Loc.T("Your mods and the server's"),
            _ => key,
        };
    }
}
