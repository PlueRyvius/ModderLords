using System.Runtime.CompilerServices;
using HarmonyLib;
using ModderLords.Compat;

namespace ModderLords.Core.Tests;

// The server's guard for a looter party entering a hideout (issue #647). The ordering tests use real Harmony with a
// guard prefix of the same shape and priority as HideoutCountGuard's, next to a mod's prefix like Bellum Civile's.
public sealed class HideoutCountPolicyTests : IDisposable
{
    private readonly Harmony _guard = new("ModderLords.Tests.HideoutGuard");
    private readonly Harmony _mod = new("ModderLords.Tests.HideoutMod");
    private static readonly Dictionary<string, int> Counts = new();
    private static int _originalRuns;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Changed(string party, string? oldHideout)
    {
        _originalRuns++;
        if (oldHideout is null) throw new NullReferenceException();
    }

    public static bool GuardPrefix(string? __1, bool __runOriginal)
    {
        if (!HideoutCountPolicy.ShouldHandle(__runOriginal, __1)) return __runOriginal;
        HideoutCountPolicy.Move(Counts, "village", "hideout");
        return false;
    }

    public static bool ModPrefix(string party) => !party.StartsWith("bellum_highwaymen_", StringComparison.Ordinal);

    public HideoutCountPolicyTests()
    {
        Counts.Clear();
        Counts["village"] = 1;
        _originalRuns = 0;
    }

    public void Dispose()
    {
        _guard.UnpatchAll(_guard.Id);
        _mod.UnpatchAll(_mod.Id);
    }

    private void Patch(bool guardFirst)
    {
        var target = typeof(HideoutCountPolicyTests).GetMethod(nameof(Changed));
        void Guard() => _guard.Patch(target, prefix: new HarmonyMethod(typeof(HideoutCountPolicyTests), nameof(GuardPrefix)) { priority = Priority.Last });
        void Mod() => _mod.Patch(target, prefix: new HarmonyMethod(typeof(HideoutCountPolicyTests), nameof(ModPrefix)));
        if (guardFirst) { Guard(); Mod(); } else { Mod(); Guard(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APartyAnotherModSkippedIsNotCounted(bool guardFirst)
    {
        Patch(guardFirst);
        Changed("bellum_highwaymen_town_1", null);
        Assert.Equal(0, _originalRuns);
        Assert.Equal(new Dictionary<string, int> { ["village"] = 1 }, Counts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APartyWithNoOldHideoutIsCountedInsteadOfThrowing(bool guardFirst)
    {
        Patch(guardFirst);
        Changed("looters_1", null);
        Assert.Equal(0, _originalRuns);
        Assert.Equal(new Dictionary<string, int> { ["village"] = 0, ["hideout"] = 1 }, Counts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APartyWithAnOldHideoutIsLeftToTheGame(bool guardFirst)
    {
        Patch(guardFirst);
        Changed("looters_1", "old");
        Assert.Equal(1, _originalRuns);
        Assert.Equal(new Dictionary<string, int> { ["village"] = 1 }, Counts);
    }

    [Fact]
    public void AnUnknownOldHomeStillCountsTheNewOne()
    {
        HideoutCountPolicy.Move(Counts, null, "hideout");
        Assert.Equal(new Dictionary<string, int> { ["village"] = 1, ["hideout"] = 1 }, Counts);
    }

    [Fact]
    public void NoNewHomeChangesNothing()
    {
        HideoutCountPolicy.Move(Counts, "village", null);
        Assert.Equal(new Dictionary<string, int> { ["village"] = 1 }, Counts);
    }

    [Fact]
    public void EachPartyIsLoggedOnceAndTheLogIsCapped()
    {
        var policy = new HideoutCountPolicy();
        Assert.True(policy.ShouldLog("looters_1"));
        Assert.False(policy.ShouldLog("looters_1"));
        for (var i = 2; i <= HideoutCountPolicy.MaxLogged; i++) Assert.True(policy.ShouldLog("looters_" + i));
        Assert.False(policy.ShouldLog("one_too_many"));
    }
}
