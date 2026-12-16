using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ModderLords.App.ViewModels;
using ModderLords.Coop.Launch;
using ModderLords.Core.Profiles;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>
/// The New world box's side list of mods: what it lists, and that a long list scrolls on its own instead of making the
/// box taller. Laid out off screen, never shown, so the test does not take the desktop.
/// </summary>
public class NewWorldWindowTests
{
    private static NewWorldChoices.Current Current(int mods, bool generate) => new(
        "world_test", mods, IsTaom: false, GenerateWithMods: generate, WarSailsOn: false, BuildCanRunWarSails: true,
        HasWarSailsTemplate: true, DifficultyPreset: "Bannerlord",
        WorldMods: Enumerable.Range(1, mods).Select(i => new NewWorldChoices.WorldMod($"Test mod {i}", i == 3)).ToList());

    private static NewWorldWindow Window(NewWorldChoices.Current current) => new(current, _ => false,
        [new GameplayPresetChoice("Bannerlord", "Bannerlord")], "Difficulty summary.", [ServerVisibility.Public, ServerVisibility.None]);

    [Fact]
    public void A_long_mod_list_scrolls_beside_the_settings_without_making_the_box_taller() => Sta(() =>
    {
        var window = Window(Current(60, generate: true));
        var root = (FrameworkElement)window.Content;
        Layout(root);
        var settings = (ScrollViewer)window.FindName("SettingsScroll");
        var list = (ScrollViewer)window.FindName("ModsScroll");
        var items = (ItemsControl)window.FindName("ModsList");

        Assert.Equal("In this world (60)", ((TextBlock)window.FindName("ModsHeading")).Text);
        Assert.Equal(60, items.Items.Count);
        Assert.Equal("Test mod 3 (dependency only)", ((NewWorldWindow.ModLine)items.Items[2]).Text);
        Assert.True(((NewWorldWindow.ModLine)items.Items[2]).Muted);
        // The column is as tall as the settings, and the list inside it scrolls.
        Assert.Equal(settings.ActualHeight, ((FrameworkElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(list))).ActualHeight, 1);
        Assert.True(list.ScrollableHeight > 0, "60 mods should need a scroll bar");

        Snapshot(root, "new-world-mods-60.png");
        window.Close();
    });

    [Fact]
    public void Unticking_make_the_world_with_your_mods_empties_the_list() => Sta(() =>
    {
        var window = Window(Current(5, generate: true));
        var root = (FrameworkElement)window.Content;
        ((CheckBox)window.FindName("GenerateBox")).IsChecked = false;
        Layout(root);

        Assert.Equal("In this world (0)", ((TextBlock)window.FindName("ModsHeading")).Text);
        Assert.StartsWith("None: this is Coop's vanilla world.", ((TextBlock)window.FindName("ModsNote")).Text);
        Assert.Equal(Visibility.Collapsed, ((ScrollViewer)window.FindName("ModsScroll")).Visibility);

        Snapshot(root, "new-world-mods-off.png");
        window.Close();
    });

    private const double Width = 840, Height = 700;

    private static void Layout(FrameworkElement root)
    {
        root.Measure(new Size(Width - 32, Height));
        root.Arrange(new Rect(0, 0, Width - 32, Height));
        root.UpdateLayout();
        // The column's height is bound to the settings' ActualHeight, which settles after a second pass.
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        root.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    }

    /// <summary>With MODDERLORDS_SNAPSHOT_DIR set, saves the laid-out box for a look by eye.</summary>
    private static void Snapshot(FrameworkElement root, string name)
    {
        if (Environment.GetEnvironmentVariable("MODDERLORDS_SNAPSHOT_DIR") is not { Length: > 0 } dir) return;
        var (w, h) = ((int)root.ActualWidth, (int)root.ActualHeight);
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen()) dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
        bitmap.Render(background);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(dir, name));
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
