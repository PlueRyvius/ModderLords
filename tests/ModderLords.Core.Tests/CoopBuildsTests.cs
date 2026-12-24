using ModderLords.CompatSync;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>Which of the two Coop adapters is loaded, judged by where Coop's message types are.</summary>
public sealed class CoopBuildsTests
{
    private static Func<string, string, bool> Coop(string assembly, string ns, params string[] without) =>
        (a, t) => a == assembly && CoopBuilds.MessageTypes.Except(without).Any(m => t == ns + "." + m);

    [Fact]
    public void Coop_0_1_9_gets_the_adapter_built_against_Common()
    {
        var pick = CoopBuilds.Pick(Coop("Common", "Common.Messaging"));
        Assert.Equal("ModderLords.CompatSync.Coop.dll", pick.Adapter);
        Assert.Equal(("Common", "Common.Messaging"), (pick.Assembly, pick.Namespace));
        Assert.Empty(pick.Missing);
    }

    [Fact]
    public void A_Coop_with_its_API_gets_the_adapter_built_against_that()
    {
        var pick = CoopBuilds.Pick(Coop("Coop.Api", "Coop.Api.Messaging"));
        Assert.Equal("ModderLords.CompatSync.CoopApi.dll", pick.Adapter);
        Assert.Equal(("Coop.Api", "Coop.Api.Messaging"), (pick.Assembly, pick.Namespace));
        Assert.Empty(pick.Missing);
    }

    [Fact]
    public void A_Coop_neither_fits_gets_no_adapter_and_says_what_is_missing()
    {
        var pick = CoopBuilds.Pick(Coop("Coop.Api", "Coop.Api.Messaging", "IEvent"));
        Assert.Null(pick.Adapter);
        Assert.Equal("Coop.Api", pick.Assembly);
        Assert.Equal(["IEvent"], pick.Missing);
        Assert.Null(CoopBuilds.Pick((_, _) => false).Adapter);
    }

    /// <summary>Until all of Coop is in the process a missing type means "not yet", and after that it is a real problem to log.</summary>
    [Fact]
    public void Coop_counts_as_loaded_only_with_all_its_assemblies()
    {
        Assert.False(CoopBuilds.CoopLoaded(_ => false));
        Assert.False(CoopBuilds.CoopLoaded(a => a != "GameInterface"));
        Assert.True(CoopBuilds.CoopLoaded(_ => true));
    }
}
