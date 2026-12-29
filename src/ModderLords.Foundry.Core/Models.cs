namespace ModderLords.Foundry;

/// <summary>Where a new mod is in the process. The order is the order on screen.</summary>
public enum Step { Intake, Map, Review, Decide, Build, Prove, Ship }

public enum Attention { None, Working, NeedsYou, OnHold, Declined, Approved, Failed }

public enum SupportLevel { Supported, BestEffort, Retired }

public sealed record Decision(DateTimeOffset At, string What, string Note);

/// <summary>The commit of our own module's repository that a map or a second pass read.</summary>
public sealed record OursRead(string Commit, DateTimeOffset At);

/// <summary>One mod's status.json. Everything needed to carry on with it in a later session.</summary>
public sealed class ModStatus
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    /// <summary>The version the files in <c>previous</c> are, once a new version has been taken in. See <see cref="Versions"/>.</summary>
    public string PreviousVersion { get; set; } = "";
    public string Source { get; set; } = "";
    /// <summary>The mod's Nexus or Workshop page, which is how the donation board knows the mod. Empty: matched by name.</summary>
    public string Page { get; set; } = "";
    /// <summary>The source folder of our own separate Coop module for this mod; empty when there is none. Requests
    /// name it, to be read and never changed. Not <see cref="ShippedMod.Folder"/>, which is a built module.</summary>
    public string OursFolder { get; set; } = "";
    /// <summary>The GitHub repository our own module's source is in, as "owner/name"; empty when it is not read from
    /// one. It comes before <see cref="OursFolder"/>: the Foundry fetches its own copy before every map and second
    /// pass, so the code read is never an old one. See <see cref="OursCopy"/>.</summary>
    public string OursRepo { get; set; } = "";
    /// <summary>The branch to read. Empty: the repository's default branch.</summary>
    public string OursBranch { get; set; } = "";
    /// <summary>The module's folder inside the repository, with forward slashes. Empty: the whole repository.</summary>
    public string OursPath { get; set; } = "";
    /// <summary>The commit of <see cref="OursRepo"/> the last map or second pass read, and when it finished.</summary>
    public OursRead? OursRead { get; set; }
    /// <summary>True once the maintainer has answered, so "none" differs from "never asked".</summary>
    public bool OursAsked { get; set; }
    /// <summary>When its board text or feature list last went to the board.</summary>
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.Now;
    public Step Step { get; set; }
    public Attention Attention { get; set; }
    public string Note { get; set; } = "";
    /// <summary>SHA-256 of each of the mod's DLLs at intake, by file name.</summary>
    public Dictionary<string, string> Files { get; set; } = [];
    /// <summary>Where its DLLs don't match the game, and the version they were checked against (empty: not checked).</summary>
    public List<string> GameProblems { get; set; } = [];
    public string CheckedGame { get; set; } = "";
    public List<Decision> Decisions { get; set; } = [];
}

/// <summary>A shipped mod on the Maintenance tab.</summary>
public sealed class ShippedMod
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The module folder to read; empty means the game's Modules folder.</summary>
    public string Folder { get; set; } = "";
    public SupportLevel Support { get; set; } = SupportLevel.Supported;
    /// <summary>The Coop version this mod last passed an in-game test on. Set by hand, never by the code check.</summary>
    public string TestedCoop { get; set; } = "";
    public DateTimeOffset? TestedAt { get; set; }
}

/// <summary>One thing the mod does, matched to a pattern.</summary>
public sealed class MapRow
{
    /// <summary>"R1", "R2"… Given by the app, kept for the row's life and never given to another row.</summary>
    public string Id { get; set; } = "";
    public string What { get; set; } = "";
    public string Pattern { get; set; } = "";
    /// <summary>Type and method in the mod's code.</summary>
    public string Where { get; set; } = "";
    public string State { get; set; } = "";
    public string Fix { get; set; } = "";
    public string Test { get; set; } = "";
    /// <summary>The background parts this row accounts for: "B4", or a run such as "B4-B9".</summary>
    public List<string> Covers { get; set; } = [];
    /// <summary>True when the second pass found it.</summary>
    public bool FromReview { get; set; }
    /// <summary>What our own module does about it, by reading: "", "built" or "partly".</summary>
    public string Ours { get; set; } = "";
    public string OursNote { get; set; } = "";
    /// <summary>"minor", "normal" or "major"; empty means normal. Recorded, not counted yet.</summary>
    public string Weight { get; set; } = "";
    /// <summary>The in-game test suites that cover this row. Kept by id when the mod is mapped again.</summary>
    public List<string> Suites { get; set; } = [];
}

/// <summary>Background parts that were read and need no row, with the reason.</summary>
public sealed class Cleared
{
    public List<string> Parts { get; set; } = [];
    public string Why { get; set; } = "";
}

/// <summary>assessment.json: what Claude hands back from the mapping step.</summary>
public sealed class Assessment
{
    public string Summary { get; set; } = "";
    /// <summary>record-only, small, medium, large or huge.</summary>
    public string Size { get; set; } = "";
    /// <summary>go, hold or no.</summary>
    public string Recommendation { get; set; } = "";
    public string Why { get; set; } = "";
    public string Permission { get; set; } = "";
    public string Upkeep { get; set; } = "";
    public List<string> Risks { get; set; } = [];
    public List<string> Questions { get; set; } = [];
    public List<MapRow> Rows { get; set; } = [];
    /// <summary>An answer for each of <see cref="Areas.All"/>, by id.</summary>
    public Dictionary<string, string> Areas { get; set; } = [];
    public List<Cleared> Clear { get; set; } = [];
    /// <summary>The highest row number ever given in this table, so a dropped row's id is not given again.</summary>
    public int LastId { get; set; }
    /// <summary>What the chat says it did with each source file. Its own report; nothing checks it. A second pass's
    /// list is merged in, and only ever raises a file. Empty in a table from before this was asked. See <see cref="Foundry.Reading"/>.</summary>
    public List<ReadEntry> Reading { get; set; } = [];
}

/// <summary>A change to one row: in review.json's corrections, or a line of fill.json.</summary>
public sealed class Correction
{
    /// <summary>The row's id. Empty: the row is found by <see cref="Where"/>, as before rows had ids.</summary>
    public string Id { get; set; } = "";
    public string Where { get; set; } = "";
    public string Pattern { get; set; } = "";
    public string Why { get; set; } = "";
    /// <summary>The row's current "what", needed only when several rows share its place in the code.</summary>
    public string Row { get; set; } = "";
    /// <summary>Replacements for the row's own text. Empty keeps what the row says.</summary>
    public string What { get; set; } = "";
    public string State { get; set; } = "";
    public string Fix { get; set; } = "";
    public string Test { get; set; } = "";
    /// <summary>Background parts to add to the row.</summary>
    public List<string> Covers { get; set; } = [];
    /// <summary>Replacements for the row's fields of the same names. Empty keeps the row's.</summary>
    public string Ours { get; set; } = "";
    public string OursNote { get; set; } = "";
    public string Weight { get; set; } = "";
}

/// <summary>review.json: what the independent second pass hands back.</summary>
public sealed class Review
{
    public string Notes { get; set; } = "";
    public List<MapRow> Missing { get; set; } = [];
    public List<Correction> Corrections { get; set; } = [];
    /// <summary>The headline after the second pass. Empty fields, and null lists, keep the first table's.</summary>
    public string Summary { get; set; } = "";
    public string Size { get; set; } = "";
    public string Recommendation { get; set; } = "";
    public string Why { get; set; } = "";
    public List<string>? Risks { get; set; }
    public List<string>? Questions { get; set; }
    /// <summary>Only the area answers that change, and parts the first table left out.</summary>
    public Dictionary<string, string> Areas { get; set; } = [];
    public List<Cleared> Clear { get; set; } = [];
    /// <summary>What the second pass says it did with each source file. Merged into the table's list, upward only.</summary>
    public List<ReadEntry> Reading { get; set; } = [];
}

public sealed class JobRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Mod { get; set; } = "";
    public string What { get; set; } = "";
    /// <summary>The request's kind, one of <see cref="RequestKind"/>. Empty in records from before kinds were kept.</summary>
    public string Kind { get; set; } = "";
    /// <summary>The commit of our own module's repository that was fetched for this request. Empty: none was.</summary>
    public string OursCommit { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? EndedAt { get; set; }
    public string Outcome { get; set; } = "Running";
    public string Detail { get; set; } = "";
}
