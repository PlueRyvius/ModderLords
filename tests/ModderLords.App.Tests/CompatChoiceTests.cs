using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ModderLords.App.Controls;
using ModderLords.App.ViewModels;
using ModderLords.Core.Compat;
using ModderLords.Core.Profiles;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>Compat files on the Server tab.</summary>
public class CompatChoiceTests
{
    private const string Id = "ModderLords.Compat";

    private static CompatReleasesFile Index(params (string Version, bool Test, string? Withdrawn)[] releases) => new()
    {
        Releases = releases.Select(r => new CompatRelease { Module = Id, Version = r.Version, MinModderLords = "1.0.0", Test = r.Test, Withdrawn = r.Withdrawn }).ToList(),
    };

    private static CompatChoice Choice(Profile p, CompatReleasesFile index, Action? changed = null) => new(p, Id, index, changed ?? (() => { }));

    [Fact]
    public void Offers_the_shipped_one_the_newest_and_every_version_that_can_be_used_newest_first()
    {
        var c = Choice(new Profile(), Index(("v900.0.9", false, null), ("v900.0.10", false, null), ("v900.0.11", true, null), ("v900.0.12", false, "crashes")));
        Assert.Equal(["", "newest", "v900.0.11", "v900.0.10", "v900.0.9"], c.Options.Select(o => o.Value));
        Assert.Equal("", c.Value);
        Assert.Contains("v900.0.10", c.Options[1].Label);
        Assert.Contains("test build", c.Options[2].Label);
    }

    [Fact]
    public void Picking_one_is_kept_in_the_profile_and_the_default_leaves_nothing_there()
    {
        var p = new Profile();
        var changes = 0;
        var c = Choice(p, Index(("v900.0.9", false, null)), () => changes++);
        c.Value = "v900.0.9";
        Assert.Equal("v900.0.9", p.CompatVersionOf(Id));
        c.Value = null!;   // the list being replaced under the box
        Assert.Equal("v900.0.9", c.Value);
        c.Value = "";
        Assert.Null(p.CompatVersions);
        Assert.Equal(2, changes);
    }

    [Theory]
    [InlineData("v900.0.12", "withdrawn")]
    [InlineData("v900.0.50", "not available")]
    public void A_choice_that_is_no_longer_offered_still_shows(string version, string says)
    {
        var p = new Profile();
        p.UseCompatVersion(Id, version);
        var c = Choice(p, Index(("v900.0.12", false, "crashes")));
        Assert.Equal(version, c.Value);
        Assert.Contains(says, Assert.Single(c.Options, o => o.Value == version).Label);
    }

    private sealed record Rows(IReadOnlyList<CompatChoice> CompatChoices);

    /// <summary>Laid out off screen, never shown, so the test does not take the desktop.</summary>
    [Fact]
    public void The_box_shows_the_profiles_choice_and_picking_another_reaches_the_profile() => Sta(() =>
    {
        var p = new Profile();
        p.UseCompatVersion(Id, "newest");
        var panel = new CompatFilesPanel { DataContext = new Rows([Choice(p, Index(("v900.0.9", false, null), ("v900.0.10", false, null)))]) };
        Layout(panel);
        var box = Assert.Single(Descendants<ComboBox>(panel));
        Assert.Equal("newest", box.SelectedValue);
        if (Environment.GetEnvironmentVariable("MODDERLORDS_SNAPSHOT_DIR") is { Length: > 0 } dir) Snapshot(panel, Path.Combine(dir, "compat-files-panel.png"));
        box.SelectedIndex = 3;
        Assert.Equal("v900.0.9", p.CompatVersionOf(Id));
        panel.DataContext = new Rows([]);   // another profile opens: this one keeps its choice
        Layout(panel);
        Assert.Equal("v900.0.9", p.CompatVersionOf(Id));
    });

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    private const int Width = 560, Height = 190;

    private static void Layout(FrameworkElement root)
    {
        root.Measure(new Size(Width, Height));
        root.Arrange(new Rect(0, 0, Width, Height));
        root.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        root.UpdateLayout();
    }

    private static void Snapshot(FrameworkElement root, string path)
    {
        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen()) dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height));
        bitmap.Render(background);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(45)), "UI test did not finish");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
