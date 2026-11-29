using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ModderLords.CompatSync;

namespace ModderLords.Testing;

/// <summary>
/// Which on-screen messages count as errors for <c>game.noErrors</c> (docs/INGAME-TEST-HARNESS.md, decision 25): a
/// default set, plus patterns a suite or mod declares (<c>"errorPatterns"</c>). TaleWorlds-free, so it is unit-tested.
/// </summary>
internal static class ErrorPatterns
{
    /// <summary>
    /// Words a mod's own error message carries. Whole words, any case: "failed", not "unfailing". Vanilla shows none of
    /// these during play; its asserts go to the error log, which is kept as evidence instead. A count of none is not an
    /// error: "Rehydrated 4 item(s), 0 failed", "no errors".
    /// </summary>
    public const string Default = NotNone + @"\b(error|errors|exception|failed|failure|crash|crashed)\b";

    /// <summary>
    /// Put in front of a pattern's error word: skips it when "0", "no" or "zero" stands just before it. A suite's own
    /// patterns can use it the same way, e.g. <c>\[MSmith\].*(?&lt;!\b(?:0|no|zero)\s)\b(failed|error)</c>.
    /// </summary>
    public const string NotNone = @"(?<!\b(?:0|no|zero)\s)";

    /// <summary>The default pattern plus <paramref name="extra"/>: a JSON array of patterns, or one pattern, or empty.</summary>
    public static IReadOnlyList<Regex> From(string extra)
    {
        var list = new List<Regex> { new Regex(Default, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) };
        foreach (var pattern in Parse(extra))
            list.Add(new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        return list;
    }

    internal static IEnumerable<string> Parse(string extra)
    {
        var text = (extra ?? "").Trim();
        if (text.Length == 0) return Enumerable.Empty<string>();
        if (text.StartsWith("[", StringComparison.Ordinal) && MiniJson.Parse(text) is List<object?> items)
            return items.Select(i => i as string ?? "").Where(s => s.Length > 0).ToList();
        return new[] { text };
    }

    /// <summary>
    /// Messages a test run causes itself, never counted: the run closes each game without the mod's own clean exit, so
    /// a mod that checks for that on start says so on the next launch. TAOM 2.0.41's bug-report offer ("TAOM: the last
    /// game ended unexpectedly ... after a crash") is one.
    /// </summary>
    public static readonly IReadOnlyList<Regex> CausedByTheRun = new[]
    {
        new Regex(@"^pop-up: TAOM: the last game ended unexpectedly", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
    };

    /// <summary>The lines among <paramref name="seen"/> that match any pattern, in order, leaving out those the run caused.</summary>
    public static List<string> Matches(IEnumerable<string> seen, IReadOnlyList<Regex> patterns) =>
        seen.Where(line => patterns.Any(p => p.IsMatch(line)) && !CausedByTheRun.Any(c => c.IsMatch(Message(line)))).ToList();

    /// <summary>
    /// The lines among <paramref name="seen"/> that match any pattern, leaving out those the run caused and those that
    /// match a pattern in <paramref name="except"/> (a JSON array, one pattern, or empty): messages a suite causes on
    /// purpose, such as the refusal its own mismatch step expects. Every suite's <c>errorPatterns</c> reach every check
    /// in a run, so a pattern one suite fails on can be what another suite expects to see.
    /// </summary>
    public static List<string> Matches(IEnumerable<string> seen, IReadOnlyList<Regex> patterns, string except)
    {
        var expected = Parse(except).Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).ToList();
        return Matches(seen, patterns).Where(line => !expected.Any(e => e.IsMatch(Message(line)))).ToList();
    }

    /// <summary>A kept line without its time stamp ("17:04:23 pop-up: ..." → "pop-up: ...").</summary>
    private static string Message(string line) =>
        Regex.Match(line, @"^\d{1,2}:\d{2}:\d{2}\s+") is { Success: true } stamp ? line.Substring(stamp.Length) : line;
}
