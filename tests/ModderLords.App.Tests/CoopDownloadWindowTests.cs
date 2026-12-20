using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ModderLords.Core.CoopDownload;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>
/// The Coop download box's tick boxes: each package can be left out, the server folder only shows with the server,
/// and Yes needs at least one. Built off screen, never shown, so the test does not take the desktop.
/// </summary>
public class CoopDownloadWindowTests
{
    private static readonly CoopManifest Manifest = new("v0.1.8", new Version(0, 1, 8),
        new CoopPackage("Coop.zip", 12L << 20, "00", "https://example.invalid/client"),
        new CoopPackage("Server.7z", 2560L << 20, "00", "https://example.invalid/server"));

    private static CoopDownloadWindow Window(CoopOffer offer) =>
        new(Manifest, offer, @"C:\Games\Bannerlord", "v1.5.7", @"C:\Coop Server", _ => null);

    [Fact]
    public void Both_parts_start_ticked_and_Yes_needs_at_least_one() => Sta(() =>
    {
        var window = Window(new CoopOffer(CoopOfferKind.FirstInstall, true, true));
        var boxes = ((StackPanel)window.FindName("Packages")).Children.OfType<CheckBox>().ToList();
        var yes = (Button)window.FindName("YesButton");
        var folder = (FrameworkElement)window.FindName("ServerFolderPanel");

        Assert.Equal(2, boxes.Count);
        Assert.True(window.WantsClient && window.WantsServer);
        Assert.True(yes.IsEnabled);
        Assert.Equal(Visibility.Visible, folder.Visibility);

        Snapshot(window, "coop-download-both.png");
        boxes[1].IsChecked = false;
        Snapshot(window, "coop-download-module-only.png");
        Assert.True(window.WantsClient);
        Assert.False(window.WantsServer);
        Assert.Equal("Download Coop?", ((TextBlock)window.FindName("Question")).Text);
        Assert.True(yes.IsEnabled);
        Assert.Equal(Visibility.Collapsed, folder.Visibility);

        boxes[0].IsChecked = false;
        Assert.False(yes.IsEnabled);

        boxes[1].IsChecked = true;
        Assert.True(yes.IsEnabled);
        Assert.Equal(Visibility.Visible, folder.Visibility);
        window.Close();
    });

    [Fact]
    public void A_server_only_offer_has_one_box() => Sta(() =>
    {
        var window = Window(new CoopOffer(CoopOfferKind.Update, false, true, null, "v0.1.7"));
        var boxes = ((StackPanel)window.FindName("Packages")).Children.OfType<CheckBox>().ToList();

        Assert.Single(boxes);
        Assert.False(window.WantsClient);
        Assert.True(window.WantsServer);
        window.Close();
    });

    [Fact]
    public void Updates_offering_a_skipped_server_asks_for_the_server() => Sta(() =>
    {
        var window = Window(new CoopOffer(CoopOfferKind.AddServer, false, true));
        Assert.Equal("Download the Coop dedicated server?", ((TextBlock)window.FindName("Question")).Text);
        // No "game module is not included" note: the player already has it.
        Assert.Single(((StackPanel)window.FindName("Packages")).Children.OfType<FrameworkElement>());
        window.Close();
    });

    /// <summary>With MODDERLORDS_SNAPSHOT_DIR set, saves the box drawn with the app's light theme, for a look by eye.</summary>
    private static void Snapshot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("MODDERLORDS_SNAPSHOT_DIR") is not { Length: > 0 } dir) return;
        foreach (var theme in new[] { "Light", "Shared", "Brand" })
            window.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/ModderLords;component/Themes/{theme}.xaml"),
            });
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(608, double.PositiveInfinity));
        root.Arrange(new Rect(0, 0, 608, root.DesiredSize.Height));
        root.UpdateLayout();
        var (w, h) = ((int)root.ActualWidth, (int)root.ActualHeight);
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen()) dc.DrawRectangle((Brush?)window.TryFindResource("WindowBackground") ?? Brushes.White, null, new Rect(0, 0, w, h));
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
