using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ModderLords.App.Controls;
using ModderLords.App.ViewModels;
using ModderLords.Coop.Live;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>
/// The Host tab's mod presets: a button per preset the server reports, usable only while the server runs. Laid out
/// off screen, never shown, so the test does not take the desktop.
/// </summary>
public class HostPresetsPanelTests
{
    private static LiveSettingsDocument Doc() => new()
    {
        WrittenAt = DateTime.UtcNow,
        Presets =
        {
            new LivePresetSet
            {
                Id = "Retinues:Retinues.Settings.HostPresets",
                DisplayName = "Retinues",
                Names = { "Default", "Freeform", "Realistic" },
            },
        },
    };

    [Fact]
    public void Reported_presets_show_as_buttons_that_wait_for_a_running_server() => Sta(() =>
    {
        var vm = new LiveSettingsViewModel { Confirm = _ => throw new InvalidOperationException("no prompt offline") };
        typeof(LiveSettingsViewModel).GetMethod("Merge", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(vm, new object[] { Doc(), true });

        var set = Assert.Single(vm.HostPresetSets);
        Assert.Equal("Retinues", set.DisplayName);
        Assert.Equal(new[] { "Default", "Freeform", "Realistic" }, set.Presets.Select(p => p.Name));
        Assert.All(set.Presets, p => Assert.False(vm.ApplyPresetCommand.CanExecute(p)));   // no server: nothing to send to

        // The same document again keeps the rows (no flicker on every settings.json rewrite).
        typeof(LiveSettingsViewModel).GetMethod("Merge", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(vm, new object[] { Doc(), true });
        Assert.Same(set, Assert.Single(vm.HostPresetSets));

        var panel = new HostPresetsPanel { DataContext = vm };
        Layout(panel);
        var buttons = Descendants<Button>(panel).ToList();
        Assert.Equal(new[] { "Default", "Freeform", "Realistic" }, buttons.Select(b => b.Content as string));

        vm.HostPresetsReport = "Applied the Freeform preset: 41 setting(s) changed.";
        Layout(panel);
        if (Environment.GetEnvironmentVariable("MODDERLORDS_SNAPSHOT_DIR") is { Length: > 0 } dir)
            Snapshot(panel, Path.Combine(dir, "host-presets-panel.png"));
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

    private const int Width = 520, Height = 170;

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
