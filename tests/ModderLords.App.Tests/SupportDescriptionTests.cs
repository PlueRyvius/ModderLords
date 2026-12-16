using ModderLords.App;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>What the player types under "Describe what happened" goes into the bundle as description.txt.</summary>
public sealed class SupportDescriptionTests
{
    [Fact]
    public void A_description_becomes_a_required_first_priority_file()
    {
        var text = Assert.Single(SupportReportContext.DescriptionText("  Something weird happened with party names.\n"));

        Assert.Equal("description.txt", text.ArchiveName);
        Assert.Equal("Something weird happened with party names.\n", text.Text);
        Assert.True(text.Required);
        Assert.Equal(100, text.Priority);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n ")]
    public void No_description_adds_no_file(string? description) =>
        Assert.Empty(SupportReportContext.DescriptionText(description));

    [Fact]
    public void A_very_long_description_is_trimmed()
    {
        var text = Assert.Single(SupportReportContext.DescriptionText(new string('x', 10_000)));
        Assert.Equal(SupportReportContext.MaxDescriptionLength + 1, text.Text.Length);
    }
}
