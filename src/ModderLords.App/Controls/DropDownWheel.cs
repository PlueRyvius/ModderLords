using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ModderLords.App.Controls;

/// <summary>
/// Keeps the mouse wheel from changing a closed drop-down. WPF moves a focused one to its next entry, and a drop-down
/// keeps the focus after a choice, so scrolling the Mods tab could turn a mod's role from "Server + Client" into
/// "Client only" unnoticed. The wheel now scrolls whatever the drop-down sits in; an open list scrolls as before.
/// </summary>
internal static class DropDownWheel
{
    private static int _registered;

    /// <summary>Covers every drop-down in the app. Called once at startup; more calls do nothing.</summary>
    public static void Register()
    {
        if (Interlocked.Exchange(ref _registered, 1) == 1) return;
        EventManager.RegisterClassHandler(typeof(ComboBox), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnWheel));
    }

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ComboBox { IsDropDownOpen: false } box) return;
        e.Handled = true;
        if (VisualTreeHelper.GetParent(box) is UIElement parent)
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = box });
    }
}
