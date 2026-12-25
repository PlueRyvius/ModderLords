using ModderLords.App.Localization;
using ModderLords.Core.Support;

namespace ModderLords.App;

/// <summary>
/// <see cref="LaunchComparison"/> in the player's language and clock: when it last worked, then each change. Shown at
/// the top of I have a problem and in the Console after a crash or a refused join.
/// </summary>
internal static class SinceItWorked
{
    /// <summary>The Console shows this many changes; the window and the report show them all.</summary>
    public const int ConsoleMax = 8;

    /// <summary>Null when the newest launch worked, or none before it did.</summary>
    public static IReadOnlyList<string>? Lines(string kind) =>
        LaunchComparison.For(LaunchHistory.Load(), kind) is { } since ? Lines(since) : null;

    internal static IReadOnlyList<string> Lines(LaunchComparison since)
    {
        var when = since.Worked.StartedUtc.ToLocalTime().ToString("g");
        var first = since.Latest.Kind == LaunchRecord.Server
            ? Loc.F("The server you started on {0} worked: a player reached the map. Since then:", when)
            : Loc.F("The game you started on {0} closed normally. Since then:", when);
        return since.Changes.Count == 0
            ? [first, Loc.T("Nothing ModderLords keeps track of has changed. Look at the save, the other players' games, or this PC.")]
            : [first, .. since.Changes.Select(c => Loc.F(c.Format, c.Args))];
    }

    public static IEnumerable<string> ForConsole(IReadOnlyList<string> lines)
    {
        yield return "[ModderLords] " + lines[0];
        foreach (var l in lines.Skip(1).Take(ConsoleMax)) yield return "[ModderLords]   " + l;
        if (lines.Count - 1 > ConsoleMax) yield return "[ModderLords]   " + Loc.F("…and {0} more, in I have a problem.", lines.Count - 1 - ConsoleMax);
    }
}
