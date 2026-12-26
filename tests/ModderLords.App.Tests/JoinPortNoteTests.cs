using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ModderLords.App.Controls;
using ModderLords.Core.Profiles;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>
/// The Server tab says when the server will not use the join port typed there. Laid out off screen, never shown, so
/// the test does not take the desktop.
/// </summary>
public class JoinPortNoteTests
{
    private sealed record Host(Profile Profile, bool IsRemote);

    [Fact]
    public void The_note_follows_the_other_fields_on_the_tab() => Sta(() =>
    {
        var host = new Host(new Profile { Server = { JoinPort = 4277 } }, false);
        var note = new JoinPortNote();
        var visibility = new ComboBox { ItemsSource = Enum.GetValues<ServerVisibility>() };
        visibility.SetBinding(ComboBox.SelectedItemProperty, new Binding("Profile.Server.Visibility") { Mode = BindingMode.TwoWay });
        var panel = new StackPanel { DataContext = host, Children = { note, visibility } };
        Layout(panel);
        var text = (TextBlock)note.FindName("Note");
        Assert.Equal(Visibility.Collapsed, text.Visibility);

        visibility.SelectedItem = ServerVisibility.FriendsOnly;
        Layout(panel);
        Assert.Equal(ServerVisibility.FriendsOnly, host.Profile.Server.Visibility);
        Assert.Equal(Visibility.Visible, text.Visibility);
        Assert.Contains("UDP 4200", text.Text);
        if (Environment.GetEnvironmentVariable("MODDERLORDS_SNAPSHOT_DIR") is { Length: > 0 } dir)
            Snapshot(panel, Path.Combine(dir, "join-port-note.png"));

        visibility.SelectedItem = ServerVisibility.Public;
        Layout(panel);
        Assert.Equal(Visibility.Collapsed, text.Visibility);
    });

    [Fact]
    public void A_server_on_another_machine_has_no_note() => Sta(() =>
    {
        var note = new JoinPortNote { DataContext = new Host(new Profile { Server = { JoinPort = 4277, Visibility = ServerVisibility.None } }, true) };
        Layout(note);
        Assert.Equal(Visibility.Collapsed, ((TextBlock)note.FindName("Note")).Visibility);
    });

    private const int Width = 520, Height = 60;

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
