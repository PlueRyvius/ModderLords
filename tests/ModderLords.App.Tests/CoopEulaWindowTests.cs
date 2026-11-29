using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ModderLords.Coop.Launch;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>
/// The Coop terms window accepts nothing until the host has scrolled every document to its end and ticked the box
/// themselves. Laid out off screen, never shown, so the test does not take the desktop.
/// </summary>
public class CoopEulaWindowTests
{
    private static readonly CoopEula.Document LongEula =
        new("EULA.md", @"C:\server\EULA.md", "# EULA\n" + string.Concat(Enumerable.Range(1, 400).Select(i => $"Clause {i}. Terms text.\n")));
    private static readonly CoopEula.Document ShortLicense = new("LICENSE.txt", @"C:\server\LICENSE.txt", "License text.");

    [Fact]
    public void Nothing_can_be_accepted_until_both_documents_are_read_to_the_end_and_the_box_is_ticked() => Sta(() =>
    {
        var window = new CoopEulaWindow([LongEula, ShortLicense]);
        var root = (FrameworkElement)window.Content;
        var tabs = (TabControl)window.FindName("Documents");
        var agree = (CheckBox)window.FindName("AgreeBox");
        var accept = (Button)window.FindName("AcceptButton");
        Layout(root);

        // Opened on the long EULA at its top: nothing unlocked, and the box cannot be ticked.
        Assert.False(agree.IsEnabled);
        Assert.False(accept.IsEnabled);
        Assert.Equal(LongEula.Text, ((TextBox)((TabItem)tabs.Items[0]).Content).Text);

        // Read the EULA to its end: the license is still unread.
        ((TextBox)((TabItem)tabs.Items[0]).Content).ScrollToEnd();
        Layout(root);
        Assert.False(agree.IsEnabled);

        // Open the license (short enough to be read once shown): the box unlocks, Accept still waits for it.
        tabs.SelectedIndex = 1;
        Layout(root);
        Assert.True(agree.IsEnabled);
        Assert.False(accept.IsEnabled);

        agree.IsChecked = true;
        Assert.True(accept.IsEnabled);
        agree.IsChecked = false;
        Assert.False(accept.IsEnabled);

        if (Environment.GetEnvironmentVariable("MODDERLORDS_SNAPSHOT_DIR") is { Length: > 0 } dir)
        {
            tabs.SelectedIndex = 0;
            ((TextBox)((TabItem)tabs.Items[0]).Content).ScrollToHome();
            Layout(root);
            Snapshot(root, Path.Combine(dir, "coop-eula-window.png"));
        }
        window.Close();
    });

    private static void Layout(FrameworkElement root)
    {
        root.Measure(new Size(728, 688));
        root.Arrange(new Rect(0, 0, 728, 688));
        root.UpdateLayout();
        // ScrollChanged is raised from the layout pass's queue; let it run.
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        root.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    }

    private static void Snapshot(FrameworkElement root, string path)
    {
        var bitmap = new RenderTargetBitmap(728, 688, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen()) dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 728, 688));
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
