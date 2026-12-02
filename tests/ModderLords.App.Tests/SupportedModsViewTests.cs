using System.Collections.ObjectModel;
using ModderLords.App.Controls;
using ModderLords.App.ViewModels;
using ModderLords.Core.Compat;
using Xunit;

namespace ModderLords.App.Tests;

public sealed class SupportedModsViewTests
{
    [Theory]
    [InlineData(1200, 2)]
    [InlineData(890, 2)]   // two columns of 440 plus a 10 gap
    [InlineData(889, 1)]
    [InlineData(300, 1)]   // narrower than one column still gets one
    [InlineData(double.PositiveInfinity, 1)]
    public void Columns_drop_to_one_when_two_would_be_too_narrow(double width, int expected) =>
        Assert.Equal(expected, ColumnsPanel.ColumnsFor(width, max: 2, minWidth: 440, spacing: 10));

    [Theory]
    [InlineData(false, new[] { 0, 1, 0, 1, 0 })]   // cards: across, then down
    [InlineData(true, new[] { 0, 0, 0, 1, 1 })]    // a list: down the first column, then the second
    public void Children_go_across_or_down(bool fillColumnsFirst, int[] expected) =>
        Assert.Equal(expected, Enumerable.Range(0, 5).Select(i => ColumnsPanel.ColumnOf(i, 5, 2, fillColumnsFirst)).ToArray());

    private static SupportedModsViewModel Vm() => new(new ObservableCollection<ModRow>(), new SupportedModList
    {
        Mods =
        [
            new SupportedMod { Name = "Alpha", ModuleIds = ["AlphaMod"], Status = "Works", Summary = "Trade routes." },
            new SupportedMod { Name = "Beta", ModuleIds = ["BetaMod"], Status = "Settings", Limits = ["No sieges."] },
            new SupportedMod { Name = "Gamma", ModuleIds = ["GammaMod"], Status = "Partial" },
            new SupportedMod { Name = "Delta", ModuleIds = ["DeltaMod"], Status = "Broken" },
        ],
    });

    private static string[] Shown(SupportedModsViewModel vm) => vm.View.Cast<SupportedModRow>().Select(r => r.Name).ToArray();

    [Fact]
    public void Search_matches_names_ids_and_card_text()
    {
        var vm = Vm();
        Assert.Equal(4, Shown(vm).Length);
        Assert.False(vm.IsFiltered);

        vm.Search = "gammamod";
        Assert.Equal(["Gamma"], Shown(vm));
        vm.Search = "sieges";
        Assert.Equal(["Beta"], Shown(vm));
        vm.Search = "trade";
        Assert.Equal(["Alpha"], Shown(vm));
        Assert.True(vm.IsFiltered);
        Assert.Equal(1, vm.ShownCount);

        vm.Search = "nothing like this";
        Assert.True(vm.NothingMatches);
    }

    [Fact]
    public void Works_filter_includes_works_with_settings_sync()
    {
        var vm = Vm();
        vm.Verdict = vm.Verdicts[1];
        Assert.Equal(["Alpha", "Beta"], Shown(vm));
        vm.Verdict = vm.Verdicts[3];
        Assert.Equal(["Delta"], Shown(vm));
    }

    [Fact]
    public void Installed_only_hides_mods_not_on_this_PC()
    {
        var vm = Vm();
        vm.InstalledOnly = true;
        Assert.Empty(Shown(vm));
        Assert.True(vm.NothingMatches);
    }
}
