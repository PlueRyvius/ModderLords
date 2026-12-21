using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ModderLords.Core.Export;
using ModderLords.Core.Overlay;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>
/// A shared list from a host on a Linux server says where to join it; a list without an address shows no such line.
/// Laid out off screen, never shown, so the test does not take the desktop.
/// </summary>
public class ImportListWindowTests
{
    private static readonly ModListFile List = new()
    {
        Name = "weekend",
        Coop = new ModListFile.CoopRef("Coop", "v0.1.8"),
        Mods = [new ModListFile.ModEntry("Bannerlord.Harmony", "v2.4.2", null, ServerRole.Run, false),
                new ModListFile.ModEntry("Coop", "v0.1.8", null, ServerRole.Run, false)],
    };

    [Fact]
    public void The_hosts_address_is_shown_when_the_list_has_one() => Sta(() =>
    {
        var window = new ImportListWindow(List with { ServerAddress = "203.0.113.7:4200" }, "share code ML-7KQ2XD", []);
        var root = (FrameworkElement)window.Content;
        Layout(root);
        Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("ServerRow")).Visibility);
        Assert.Equal("203.0.113.7:4200", ((TextBox)window.FindName("ServerAddress")).Text);
        if (Environment.GetEnvironmentVariable("MODDERLORDS_SNAPSHOT_DIR") is { Length: > 0 } dir)
            Snapshot(root, Path.Combine(dir, "import-list-window-address.png"));
        window.Close();

        var plain = new ImportListWindow(List, "share code ML-7KQ2XD", []);
        Assert.Equal(Visibility.Collapsed, ((FrameworkElement)plain.FindName("ServerRow")).Visibility);
        plain.Close();
    });

    private static void Layout(FrameworkElement root)
    {
        root.Measure(new Size(680, 520));
        root.Arrange(new Rect(0, 0, 680, 520));
        root.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    }

    private static void Snapshot(FrameworkElement root, string path)
    {
        var bitmap = new RenderTargetBitmap(680, 520, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen()) dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 680, 520));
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
