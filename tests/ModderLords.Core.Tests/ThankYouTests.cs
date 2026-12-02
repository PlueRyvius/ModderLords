using ModderLords.Core.ThankYou;
using Xunit;

namespace ModderLords.Core.Tests;

public class ThankYouTests
{
    [Theory]
    [InlineData(0L, "0")]
    [InlineData(950L, "950")]
    [InlineData(12_345L, "12.3K")]
    [InlineData(999_960L, "1.00M")]
    [InlineData(4_512_000L, "4.51M")]
    [InlineData(23_267_705L, "23.3M")]
    [InlineData(850_074_847L, "850M")]
    [InlineData(2_480_606_913L, "2.48B")]
    public void Format_is_three_significant_figures(long tokens, string expected) =>
        Assert.Equal(expected, ClaudeTokenCounts.Format(tokens));

    [Fact]
    public void Bundled_counts_load_and_add_up()
    {
        var counts = ClaudeTokenCounts.Bundled();
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", counts.AsOf);
        Assert.Equal("ModderLords", counts.Groups[0].Name);
        foreach (var g in counts.Groups)
            Assert.Equal(g.Input + g.Output + g.CacheRead + g.CacheCreation, g.Total);
        Assert.Equal(counts.Sessions, counts.Groups.Sum(g => g.Sessions));
    }

    [Fact]
    public void Donors_are_listed_in_order() => Assert.Equal(["ANT", "Chugga"], Donors.All);
}
