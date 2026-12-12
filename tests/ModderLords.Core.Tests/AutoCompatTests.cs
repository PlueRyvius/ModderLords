using Bannerlord.ModuleManager;
using ModderLords.Core.Compat;
using ModderLords.Core.Compat.Authority;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Profiles;
using ModderLords.Core.Reports;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>
/// The launcher's own verdict for a mod nobody has recorded. It has to stay conservative: "Likely works" only for
/// data-only mods and for code mods every signal clears, Unknown with the reason for everything else, and a curated
/// record always wins.
/// </summary>
public sealed class AutoCompatTests
{
    private static DiscoveredModule DataOnly(string id = "Armory") =>
        new(id, "v1.0.0", @"X\" + id, ModuleSourceKind.Workshop, new ModuleInfoExtended { Id = id, Name = id });

    private static DiscoveredModule Code(string id = "Gameplay", bool clientOnlyTags = false)
    {
        var tags = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (clientOnlyTags) tags["DedicatedServerType"] = ["none"];
        return new(id, "v1.0.0", @"X\" + id, ModuleSourceKind.Workshop, new ModuleInfoExtended
        {
            Id = id, Name = id,
            SubModules = [new SubModuleInfoExtended { Name = id, DLLName = id + ".dll", SubModuleClassType = id + ".Sub", Tags = tags }],
        });
    }

    private static ScanResult Scan(ServerVerdict verdict, IReadOnlyList<string>? ui = null, IReadOnlyList<string>? guarded = null) =>
        new("Gameplay", verdict, ui ?? [], [], guarded ?? [], [], [], [], [], false);

    private static AuthorityReport Report(params AuthorityVerdict[] verdicts) => new()
    {
        ModuleId = "Gameplay",
        Roots = verdicts.Select((v, i) => new RootVerdict(new AuthorityRoot($"Gameplay.Behavior::M{i}", RootTrigger.Simulation, ""), v, "", [], false)).ToList(),
    };

    private static readonly AutoCompatSignals Nothing = new(null, null, null, null);

    [Fact]
    public void A_data_only_mod_likely_works()
    {
        var result = AutoCompat.Judge(DataOnly(), Nothing);

        Assert.True(result.LikelyWorks);
        Assert.Contains(result.Reasons, r => r.StartsWith("Data only"));
    }

    [Fact]
    public void A_crash_note_keeps_even_a_data_only_mod_unknown()
    {
        var result = AutoCompat.Judge(DataOnly(), Nothing with { Crash = new CrashModNote(3, 5, "TaleWorlds.Engine") });

        Assert.False(result.LikelyWorks);
        Assert.Contains(result.Reasons, r => r.Contains("Crashed in 3 mod sets") && r.Contains("TaleWorlds.Engine"));
    }

    [Fact]
    public void A_server_safe_code_mod_whose_entry_points_need_nothing_likely_works()
    {
        var signals = new AutoCompatSignals(Scan(ServerVerdict.ServerSafe), [], Report(AuthorityVerdict.Local, AuthorityVerdict.AlreadyHandled, AuthorityVerdict.Both), null);

        Assert.True(AutoCompat.NeedsAuthority(Code(), signals with { Authority = null }));
        var result = AutoCompat.Judge(Code(), signals);
        Assert.True(result.LikelyWorks);
        Assert.Contains(result.Reasons, r => r.StartsWith("Server-safe"));
    }

    [Fact]
    public void A_server_safe_code_mod_that_was_not_classified_stays_unknown()
    {
        var result = AutoCompat.Judge(Code(), new AutoCompatSignals(Scan(ServerVerdict.ServerSafe), [], null, null));

        Assert.False(result.LikelyWorks);
        Assert.Contains(result.Reasons, r => r.Contains("not classified"));
    }

    [Theory]
    [InlineData(AuthorityVerdict.NeedsRelay)]
    [InlineData(AuthorityVerdict.PlayerStateUnsynced)]
    [InlineData(AuthorityVerdict.ServerOnly)]
    [InlineData(AuthorityVerdict.NeedsStateSync)]
    [InlineData(AuthorityVerdict.LeakingPostfix)]
    [InlineData(AuthorityVerdict.Review)]
    public void Any_entry_point_that_needs_Coop_work_keeps_a_code_mod_unknown(AuthorityVerdict verdict)
    {
        var result = AutoCompat.Judge(Code(), new AutoCompatSignals(Scan(ServerVerdict.ServerSafe), [], Report(AuthorityVerdict.Local, verdict), null));

        Assert.False(result.LikelyWorks);
        Assert.Contains(result.Reasons, r => r.Contains(verdict + " 1"));
    }

    [Fact]
    public void An_unanalysable_mod_stays_unknown()
    {
        var report = new AuthorityReport { ModuleId = "Gameplay", NotAnalysable = true, Notes = { "obfuscated" } };
        var result = AutoCompat.Judge(Code(), new AutoCompatSignals(Scan(ServerVerdict.ServerSafe), [], report, null));

        Assert.False(result.LikelyWorks);
        Assert.Contains(result.Reasons, r => r.Contains("obfuscated"));
    }

    [Fact]
    public void Guarded_and_needs_review_mods_stay_unknown_without_running_the_classifier()
    {
        var guarded = new AutoCompatSignals(Scan(ServerVerdict.Guarded, guarded: ["InformationManager.ShowInquiry"]), [], null, null);
        var review = new AutoCompatSignals(Scan(ServerVerdict.NeedsReview, ui: ["TaleWorlds.MountAndBlade.View"]), [], null, null);

        Assert.False(AutoCompat.NeedsAuthority(Code(), guarded));
        Assert.False(AutoCompat.NeedsAuthority(Code(), review));
        Assert.Contains(AutoCompat.Judge(Code(), guarded).Reasons, r => r.StartsWith("Guarded") && r.Contains("ShowInquiry"));
        Assert.Contains(AutoCompat.Judge(Code(), review).Reasons, r => r.StartsWith("Needs review") && r.Contains("TaleWorlds.MountAndBlade.View"));
    }

    [Fact]
    public void Client_only_tags_and_missing_server_classes_keep_a_code_mod_unknown()
    {
        var clean = Report();
        var tagged = AutoCompat.Judge(Code(clientOnlyTags: true), new AutoCompatSignals(Scan(ServerVerdict.ServerSafe), [], clean, null));
        var missing = AutoCompat.Judge(Code(), new AutoCompatSignals(Scan(ServerVerdict.ServerSafe), ["Gameplay.ServerSub"], clean, null));

        Assert.False(tagged.LikelyWorks);
        Assert.Contains(tagged.Reasons, r => r.Contains("client-only"));
        Assert.False(missing.LikelyWorks);
        Assert.Contains(missing.Reasons, r => r.Contains("Gameplay.ServerSub"));
    }

    [Fact]
    public void A_code_mod_still_being_scanned_is_unknown()
    {
        var result = AutoCompat.Judge(Code(), Nothing);

        Assert.False(result.LikelyWorks);
        Assert.Contains("Not scanned yet.", result.Reasons);
    }

    [Fact]
    public void A_curated_record_always_wins_over_the_auto_verdict()
    {
        var likely = new AutoCompatResult(true, ["Data only"]);
        var curated = new CompatBadge(CompatVerdict.Broken, false, CompatSource.Bundled, new CompatRecord { Id = "Armory", Verdict = CompatVerdict.Broken });

        Assert.Same(curated, CompatBadge.WithAuto(curated, likely));

        var shown = CompatBadge.WithAuto(CompatBadge.None, likely);
        Assert.Equal(CompatSource.Auto, shown.Source);
        Assert.Equal(CompatVerdict.Unknown, shown.Verdict); // no record says Works
        Assert.True(shown.LikelyWorks);
        Assert.Null(shown.Record);

        Assert.Same(CompatBadge.None, CompatBadge.WithAuto(CompatBadge.None, null));
        Assert.False(CompatBadge.WithAuto(CompatBadge.None, new AutoCompatResult(false, ["x"])).LikelyWorks);
    }

    [Fact]
    public void A_submitted_record_carries_the_automatic_folder_list_only_where_nothing_else_decides()
    {
        string[] auto = ["GUI", "EmAssetPackages"];

        Assert.Equal(["EmAssetPackages", "GUI"], ModSettings.From(new ProfileMod { Id = "Armory" }, null, auto).ServerExcludedFolders);
        Assert.Empty(ModSettings.From(new ProfileMod { Id = "Armory", ServerExcludedFolders = [] }, null, auto).ServerExcludedFolders);
        Assert.Empty(ModSettings.From(new ProfileMod { Id = "Armory" }, new CompatRecord { Id = "Armory" }, auto).ServerExcludedFolders);
    }
}
