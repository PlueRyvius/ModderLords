using System.Text.Json;
using ModderLords.Core.Reports;

namespace ModderLords.Core.Tests;

/// <summary>
/// Reports from the player's side: the player's own game crashing (GameSessionReport), and the hosted server refusing a
/// player whose mods differ (JoinRefusalWatch). As with the server's reports, what matters is what is NOT in them.
/// </summary>
public sealed class PlayerReportTests
{
    private static readonly ReportVersions Versions = new("1.14.0", "v0.1.8", "v1.3.4");
    private static readonly ReportedMod[] Mods = [new("Native", "v1.3.4"), new("Coop", "v0.1.8"), new("Diplomacy", "v1.2.13")];

    private static string Readable(ServerReport r) =>
        JsonSerializer.Serialize(r, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    // The watchdog's log once someone answered the crash dialog, and the end of the game's own log, as the engine writes
    // them: a user path, a machine name, a save and a hero in the text around the exception.
    private const string Watchdog = """
        Crash occurred at 2026-12-01 21:04:11 on DESKTOP-ANDYPC
        ExceptionCode: 0xE0434352
        Parameter-0: 0x80131513
        Dump written to C:\ProgramData\Mount and Blade II Bannerlord\crashes\2026-12-01_21.04.11\dump.dmp
        """;

    private static readonly string[] GameLog =
    [
        @"[21:03:58.120] Loading save 'Andy_Kingdom' from C:\Users\AndyH\Documents\Mount and Blade II Bannerlord\Game Saves\Andy_Kingdom.sav",
        "[21:04:10.500] Hero 'Lord Andy of Vlandia' entered Pravend",
        "[21:04:11.001] System.MissingMethodException: Method not found: 'Void TaleWorlds.Hero.Old(Andy)'.",
        @"[21:04:11.001]    at Diplomacy.Patches.HeroPatch.Postfix(Hero hero) in C:\Users\AndyH\src\Diplomacy\HeroPatch.cs:line 12",
        "[21:04:11.001]    at TaleWorlds.CampaignSystem.Hero.ChangeState(CharacterStates state)",
        "[21:04:11.002] Crash handler started",
    ];

    [Fact]
    public void A_game_crash_names_the_exception_and_methods_and_nothing_personal()
    {
        var r = GameSessionReport.Build(unchecked((int)0xE0434352), TimeSpan.FromMinutes(42), Watchdog, GameLog, Versions, Mods)!;

        Assert.Equal(ServerReport.GameCrash, r.Kind);
        Assert.True(r.CanTakeLogs);
        Assert.Equal("MissingMethodException", r.Reason);
        Assert.Equal("System.MissingMethodException", r.Signature!.Type);
        Assert.Equal(["Diplomacy.Patches.HeroPatch.Postfix(Hero hero)", "TaleWorlds.CampaignSystem.Hero.ChangeState(CharacterStates state)"], r.Signature.Frames);
        Assert.Equal(42 * 60, r.SessionSeconds);
        Assert.Equal(["Native", "Coop", "Diplomacy"], r.Mods.Select(m => m.Id));
        Assert.Null(r.PeakPlayers);
        Assert.Null(r.Mismatches);

        var json = Readable(r);
        foreach (var personal in new[] { "Andy", "andy", "Users", "DESKTOP", "Vlandia", "Pravend", "Kingdom", ".sav", ".cs", "line 12", "C:", "\\", "dump", "Method not found" })
            Assert.DoesNotContain(personal, json);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(["exitCode", "kind", "mods", "reason", "schema", "sessionSeconds", "signature", "versions"], doc.RootElement.EnumerateObject().Select(p => p.Name).Order());
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]                              // ended in Task Manager
    [InlineData(-1, false)]                             // killed
    [InlineData(unchecked((int)0xC000013A), false)]     // Ctrl+C
    [InlineData(unchecked((int)0xC0000005), true)]      // access violation
    [InlineData(unchecked((int)0xC00000FD), true)]      // stack overflow
    [InlineData(unchecked((int)0xE0434352), true)]      // .NET exception
    public void Only_an_exception_exit_is_a_crash_without_the_watchdog(int exitCode, bool crashed)
    {
        var r = GameSessionReport.Build(exitCode, TimeSpan.FromMinutes(1), null, null, Versions, Mods);
        Assert.Equal(crashed, r is not null);
        if (r is not null)
        {
            Assert.Equal("exit 0x" + exitCode.ToString("X8"), r.Reason);
            Assert.Null(r.Signature);
        }
    }

    [Fact]
    public void The_watchdog_saying_so_is_a_crash_whatever_the_exit_code()
    {
        var r = GameSessionReport.Build(0, TimeSpan.Zero, "Crash occurred\nExceptionCode: 0xC0000005", null, Versions, Mods)!;
        Assert.Equal("native exception 0xC0000005", r.Reason);
        Assert.Null(GameSessionReport.Build(0, TimeSpan.Zero, "Watchdog started, nothing to see", null, Versions, Mods));
    }

    // Coop's server warning for a refused join, as its log renders it: the peer's address, display names, one with an
    // apostrophe, and Coop itself, which the join check treats apart.
    private const string Refused =
        "[21:10:03 WRN] Join validation denied for peer 3 (203.0.113.42:51234): ModuleValidation; client build \"0.1.8+abc\", server build \"0.1.8+abc\"; " +
        "\"To join the server the module 'Diplomacy' (Bannerlord.Diplomacy) with version 'v1.2.13' is required. | " +
        "Wrong version of module 'Improved Garrisons' (ImprovedGarrisons) detected. Server uses 'v1.0.5', client uses 'v1.0.4'. | " +
        "Server does not support module 'Andy's Tweaks' (AndyTweaks). | Server does not support module 'Coop'. | " +
        "To join the server the module 'TAOM' with version 'v3.0' is required.\"";

    [Fact]
    public void A_refused_join_says_which_mods_differ_and_nothing_about_the_player()
    {
        var found = JoinRefusalWatch.Observe(Refused)!;
        Assert.Equal(
            [new ReportedMismatch("Bannerlord.Diplomacy", "v1.2.13", null), new ReportedMismatch("TAOM", "v3.0", null),
             new ReportedMismatch("ImprovedGarrisons", "v1.0.5", "v1.0.4"), new ReportedMismatch("AndyTweaks", null, null)],
            found);

        var r = JoinRefusalWatch.Report(found, TimeSpan.FromHours(2), Versions, Mods);
        Assert.Equal(ServerReport.JoinRefused, r.Kind);
        Assert.False(r.CanTakeLogs);
        Assert.Equal("module validation", r.Reason);
        Assert.Null(r.Signature);
        Assert.Equal(0, r.ExitCode);
        Assert.Equal(7200, r.SessionSeconds);
        var json = Readable(r);
        foreach (var personal in new[] { "203.0.113.42", "51234", "peer", "Improved Garrisons", "abc" })
            Assert.DoesNotContain(personal, json);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(["exitCode", "kind", "mismatches", "mods", "reason", "schema", "sessionSeconds", "signature", "versions"], doc.RootElement.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(["client", "id", "server"], doc.RootElement.GetProperty("mismatches")[0].EnumerateObject().Select(p => p.Name).Order());
    }

    [Theory]
    [InlineData("[21:10:03 WRN] Join validation denied for peer 3 (1.2.3.4:5): BuildMismatch; client build a, server build b; Incompatible co-op mod build.")]
    [InlineData("[21:10:03 WRN] Join validation denied 4 times for peer 3 (1.2.3.4:5) on one connection")]
    [InlineData("[21:10:03 INF] To join the server the module 'Diplomacy' with version 'v1' is required.")]
    [InlineData("[21:10:03 WRN] Join validation denied for peer 3 (1.2.3.4:5): ModuleValidation; client build a, server build b; Server does not support module 'Coop'.")]
    public void Other_lines_and_refusals_are_not_reported(string line) => Assert.Null(JoinRefusalWatch.Observe(line));

    /// <summary>The lists matched, so every wording ModderLords knew was absent and the refusal passed unseen.</summary>
    [Fact]
    public void A_refusal_over_a_mods_own_types_names_the_mod_and_keeps_no_address()
    {
        const string line = "[Coop] Join validation denied for peer 0 (\"203.0.113.42:52563\"): ModuleValidation; client build \"0.1.9+67\", server build \"0.1.9+67\"; " +
            "\"This client syncs kingdom decision type 'BellumCivile.DefensivePactJoinDecision', but the server does not. Use the same compat mods as the server. | " +
            "This client syncs kingdom decision type 'BellumCivile.MandateReformDecision', but the server does not. Use the same compat mods as the server. | " +
            "This client syncs kingdom decision type 'BellumCivile.PrivyCouncilAppointmentDecision', but the server doe...(+191)\"";
        Assert.Null(JoinRefusalWatch.Observe(line));
        var refusal = JoinRefusalWatch.ObserveAny(line)!;
        Assert.Equal("ModuleValidation", refusal.Kind);
        Assert.Equal(["BellumCivile"], refusal.CodeRoots);
        Assert.Empty(refusal.Mismatches);
        Assert.StartsWith("This client syncs", refusal.Reason);
        Assert.DoesNotContain("203.0.113.42", refusal.Reason);
        Assert.Equal(refusal.Key, JoinRefusalWatch.ObserveAny(line.Replace("peer 0", "peer 1"))!.Key);
    }

    [Fact]
    public void Every_refusal_is_seen_whatever_Coop_says()
    {
        var listed = JoinRefusalWatch.ObserveAny(Refused)!;
        Assert.Equal(JoinRefusalWatch.Observe(Refused), listed.Mismatches);
        var build = JoinRefusalWatch.ObserveAny("[21:10:03 WRN] Join validation denied for peer 3 (1.2.3.4:5): BuildMismatch; client build a, server build b; Incompatible co-op mod build.")!;
        Assert.Equal("BuildMismatch", build.Kind);
        Assert.Null(build.Reason);
        var unknown = JoinRefusalWatch.ObserveAny("[21:10:03 WRN] Join validation denied for peer 3 (1.2.3.4:5): ModuleValidation; client build a, server build b; Something new from 1.2.3.4:5.")!;
        Assert.Empty(unknown.CodeRoots);
        Assert.Equal("Something new from [address].", unknown.Reason);
        Assert.Null(JoinRefusalWatch.ObserveAny("[21:10:03 WRN] Join validation denied 4 times for peer 3 (1.2.3.4:5) on one connection"));
        Assert.Null(JoinRefusalWatch.ObserveAny("[21:10:03 INF] SERVING"));
    }

    [Fact]
    public void Only_modules_ModderLords_installs_count_as_its_own()
    {
        var found = JoinRefusalWatch.FromModderLords([
            new ReportedMismatch("ModderLords.Compat", "v0.1.67", "v0.1.66"), new ReportedMismatch("BetterTime", "v1", "v2"),
            new ReportedMismatch("bellumcivile.coopcompat", "v1", null)]);
        Assert.Equal(["ModderLords.Compat", "bellumcivile.coopcompat"], found.Select(f => f.Id));
        Assert.Equal("ModderLords.Compat (server v0.1.67, player v0.1.66)", JoinRefusalWatch.Describe(found[0]));
    }

    [Fact]
    public void The_same_differences_in_another_order_are_one_key()
    {
        var a = new[] { new ReportedMismatch("A", "1", "2"), new ReportedMismatch("B", null, null) };
        Assert.Equal(JoinRefusalWatch.Key(a), JoinRefusalWatch.Key(a.Reverse()));
        Assert.NotEqual(JoinRefusalWatch.Key(a), JoinRefusalWatch.Key([new ReportedMismatch("A", "1", "3")]));
    }
}
