using System.Globalization;
using System.Text.Json;

namespace ModderLords.Core.ThankYou;

/// <summary>The people who donated to ModderLords, shown on the Thank you tab in this order.</summary>
public static class Donors
{
    /// <summary>To thank a new donor, add their name on its own line at the end.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        "ANT",
        "Chugga",
    ];
}

/// <summary>Claude tokens spent on one part of the work: ModderLords itself, or one mod made to work with Coop.</summary>
public sealed record ClaudeTokenGroup
{
    public string Name { get; init; } = "";
    public int Sessions { get; init; }
    public long Input { get; init; }
    public long Output { get; init; }
    public long CacheRead { get; init; }
    public long CacheCreation { get; init; }
    public long Total { get; init; }
}

/// <summary>
/// The Thank you tab's token counts. Written by <c>tools\ThankYouTokens\Count-ClaudeTokens.ps1</c> from the Claude Code
/// transcripts on a maintainer's PC, and embedded as <c>claude-tokens.json</c>, since users' PCs have no transcripts.
/// </summary>
public sealed record ClaudeTokenCounts
{
    /// <summary>The day of the newest transcript counted, yyyy-MM-dd.</summary>
    public string AsOf { get; init; } = "";

    /// <summary>True when the count covers only some of the PCs the work was done on, so the real totals are higher.</summary>
    public bool Partial { get; init; }

    public int Sessions { get; init; }
    public IReadOnlyList<ClaudeTokenGroup> Groups { get; init; } = [];

    public const string ResourceName = "ModderLords.Core.claude-tokens.json";

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static ClaudeTokenCounts Parse(string json) => JsonSerializer.Deserialize<ClaudeTokenCounts>(json, Options) ?? new ClaudeTokenCounts();

    /// <summary>The counts shipped with this build.</summary>
    public static ClaudeTokenCounts Bundled()
    {
        using var stream = typeof(ClaudeTokenCounts).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(ResourceName + " is not embedded in this build.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    public long GrandTotal => Groups.Sum(g => g.Total);
    public long GrandOutput => Groups.Sum(g => g.Output);

    /// <summary>A token count people can read at a glance: 950, 12.3K, 4.5M, 2.48B (three significant figures).</summary>
    public static string Format(long tokens)
    {
        if (tokens < 1_000) return tokens.ToString(CultureInfo.InvariantCulture);
        (double value, string suffix) = tokens switch
        {
            >= 1_000_000_000_000 => (tokens / 1e12, "T"),
            >= 1_000_000_000 => (tokens / 1e9, "B"),
            >= 1_000_000 => (tokens / 1e6, "M"),
            _ => (tokens / 1e3, "K"),
        };
        string format = value >= 100 ? "0" : value >= 10 ? "0.0" : "0.00";
        // 999.96K rounds to "1000K": say 1.00M instead.
        string text = value.ToString(format, CultureInfo.InvariantCulture);
        if (text == "1000" && suffix != "T") return Format((long)Math.Round(value) * (suffix == "K" ? 1_000 : suffix == "M" ? 1_000_000 : 1_000_000_000));
        return text + suffix;
    }
}
