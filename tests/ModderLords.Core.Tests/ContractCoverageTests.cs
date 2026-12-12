using System.Collections.Immutable;
using Bannerlord.ModuleManager;
using ModderLords.Analysis;
using ModderLords.Core.Compat;
using ModderLords.Core.Modules;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>
/// The contract lines under the Compat tooltip: where a mod's Coop support comes from, whether that provider is on
/// this PC, and whether a pinned file differs from the copy here.
/// </summary>
public sealed class ContractCoverageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-contracts-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    /// <summary>A mod on disk whose client bin holds the given files.</summary>
    private DiscoveredModule Mod(string id, params (string Name, string Text)[] clientFiles)
    {
        var folder = Path.Combine(_root, id);
        var bin = Path.Combine(folder, "bin", "Win64_Shipping_Client");
        Directory.CreateDirectory(bin);
        foreach (var (name, text) in clientFiles) File.WriteAllText(Path.Combine(bin, name), text);
        return new(id, "v1.0.0", folder, ModuleSourceKind.Workshop, new ModuleInfoExtended { Id = id, Name = id });
    }

    private string Hash(string text)
    {
        var p = Path.Combine(_root, "hash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        File.WriteAllText(p, text);
        return AnalysisJson.FileHash(p);
    }

    private static OperationContract Contract(string module, string operation, string provider, ImmutableArray<RequiredFingerprint> requires,
        bool suppressed = false, bool validated = false) =>
        new($"{module}.{operation}", "1", module, operation, provider, AuthorityDomain.Campaign, "", [], "", "", requires, [],
            suppressed, validated, validated);

    [Fact]
    public void An_external_provider_is_named_and_said_to_be_missing_when_it_is_not_installed()
    {
        var garrisons = Mod("ImprovedGarrisons", ("ImprovedGarrisons.dll", "ig"));
        var contract = Contract("ImprovedGarrisons", "Garrison management", "CoopModPatch",
            [new("ImprovedGarrisons", "ImprovedGarrisons.dll", Hash("ig"), ExecutionSide.Client, Strict: false)]);

        var missing = ContractCoverage.Describe(garrisons, _ => null, [contract]);
        Assert.Equal(["Garrison management: Coop support comes from CoopModPatch (CoopModPatch is not installed)."], missing);

        var patch = Mod("CoopModPatch");
        var present = ContractCoverage.Describe(garrisons, id => id == "CoopModPatch" ? patch : null, [contract]);
        Assert.Equal(["Garrison management: Coop support comes from CoopModPatch."], present);
    }

    [Fact]
    public void A_pinned_file_that_differs_is_named_by_module()
    {
        var patch = Mod("CoopModPatch", ("Adapter.ImprovedGarrisons.dll", "this PC's adapter"));
        var garrisons = Mod("ImprovedGarrisons", ("ImprovedGarrisons.dll", "ig"));
        var contract = Contract("ImprovedGarrisons", "Garrison management", "CoopModPatch",
        [
            new("ImprovedGarrisons", "ImprovedGarrisons.dll", Hash("an older build"), ExecutionSide.Client, Strict: false),
            new("CoopModPatch", "Adapter.ImprovedGarrisons.dll", Hash("the tested adapter"), ExecutionSide.Client, Strict: true),
        ]);

        var line = Assert.Single(ContractCoverage.Describe(garrisons, id => id == "CoopModPatch" ? patch : null, [contract]));

        // Only the strictly pinned file counts: ImprovedGarrisons.dll differs too, but it is not pinned.
        Assert.EndsWith("It was made for another version of CoopModPatch, so it may not apply to yours.", line);
        Assert.DoesNotContain("ImprovedGarrisons,", line);
    }

    [Fact]
    public void A_matching_pinned_file_and_the_server_bin_fallback_say_nothing_about_versions()
    {
        var bellum = Mod("BellumCivile", ("BellumCivile.dll", "bellum"));
        var contract = Contract("BellumCivile", "Player actions", "ModderLords",
        [
            new("BellumCivile", "BellumCivile.dll", Hash("bellum"), ExecutionSide.Client),
            new("BellumCivile", "BellumCivile.dll", Hash("bellum"), ExecutionSide.Server), // no server bin: the client one is read
        ]);

        Assert.Equal(["Player actions: Coop support in ModderLords, still being tested and not active."],
            ContractCoverage.Describe(bellum, _ => null, [contract]));
        Assert.Equal(["Player actions: Coop support built into ModderLords."],
            ContractCoverage.Describe(bellum, _ => null, [contract with { OfflineValidated = true, RuntimeValidated = true }]));
    }

    [Fact]
    public void A_suppressed_feature_and_an_uncovered_mod()
    {
        var taom = Mod("TAOM");
        var camp = Contract("TAOM", "Make Camp", "TAOM.CoopCompat", [], suppressed: true);

        Assert.Equal(["Make Camp: TAOM.CoopCompat turns this feature off under Coop (TAOM.CoopCompat is not installed)."],
            ContractCoverage.Describe(taom, _ => null, [camp]));
        Assert.Empty(ContractCoverage.Describe(Mod("Calm"), _ => null, [camp]));
    }

    [Fact]
    public void The_bundled_contracts_read_and_cover_the_mods_they_name()
    {
        var lines = ContractCoverage.Describe(Mod("TAOM"), _ => null);

        Assert.Contains(lines, l => l.StartsWith("Career choices and switching: Coop support comes from TAOM.CoopCompat"));
        Assert.Contains(lines, l => l.StartsWith("Make Camp: TAOM.CoopCompat turns this feature off under Coop"));
    }
}
