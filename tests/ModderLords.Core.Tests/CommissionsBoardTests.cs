using ModderLords.Core.ThankYou;
using Xunit;

namespace ModderLords.Core.Tests;

public class CommissionsBoardTests
{
    private const string Board = CommissionsBoard.Url;

    [Fact]
    public void A_mod_is_sent_by_name_and_its_plain_page()
    {
        Assert.Equal(Board + "?mod=Banner%20Kings&link=" + Uri.EscapeDataString("https://www.nexusmods.com/mountandblade2bannerlord/mods/3826"),
            CommissionsBoard.ForMod("Banner Kings", "https://nexusmods.com/games/mountandblade2bannerlord/mods/3826?tab=files"));
        Assert.Equal(Board + "?mod=Diplomacy&link=" + Uri.EscapeDataString("https://steamcommunity.com/sharedfiles/filedetails/?id=2859188632"),
            CommissionsBoard.ForMod("Diplomacy", "https://steamcommunity.com/sharedfiles/filedetails/?id=2859188632"));
    }

    [Theory]
    [InlineData(@"C:\Users\someone\mods\thing.zip")]
    [InlineData("https://drive.google.com/private-file")]
    [InlineData(null)]
    public void Only_a_Nexus_or_Workshop_page_is_ever_sent(string? link) =>
        Assert.Equal(Board + "?mod=My%20Mod", CommissionsBoard.ForMod("My Mod", link));

    [Fact]
    public void Nothing_usable_opens_the_board_itself() => Assert.Equal(Board, CommissionsBoard.ForMod(" ", null));
}
