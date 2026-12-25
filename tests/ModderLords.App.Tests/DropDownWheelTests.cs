using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Bannerlord.ModuleManager;
using ModderLords.App.ViewModels;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>
/// The mouse wheel over a closed drop-down. WPF moves a focused one to its next entry, so scrolling the Mods tab after
/// picking a role could turn "Server + Client" into "Client only" without anyone choosing it.
/// </summary>
public sealed class DropDownWheelTests
{
    [Fact]
    public void Scrolling_over_a_role_does_not_change_it()
    {
        Controls.DropDownWheel.Register();   // what App.OnStartup does
        OnSta(() =>
        {
            var rows = new ObservableCollection<ModRow>(Enumerable.Range(0, 60).Select(i => Row($"Mod{i}")));
            var row = rows[0];
            var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, ItemsSource = rows };
            grid.Columns.Add(new DataGridComboBoxColumn
            {
                SelectedValueBinding = new Binding("RoleChoice") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                DisplayMemberPath = "Label", SelectedValuePath = "Choice", ItemsSource = ModRow.RoleChoicesFor(false),
            });
            var window = new Window { Content = grid, Left = -4000, Top = -4000, Width = 400, Height = 300, ShowInTaskbar = false, ShowActivated = false };
            window.Show();
            try
            {
                Pump();
                grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[0]);
                grid.BeginEdit();
                Pump();
                var box = Find<ComboBox>(grid) ?? throw new InvalidOperationException("no drop-down in the cell");
                Keyboard.Focus(box);
                Assert.True(box.IsKeyboardFocusWithin, "the drop-down needs the focus for this to mean anything");

                box.IsDropDownOpen = true;
                Pump();
                box.SelectedValue = RoleChoice.ClientOnly;   // picking one still works
                Assert.Equal(ServerRole.DependencyOnly, row.Role);
                box.IsDropDownOpen = false;
                row.Role = ServerRole.Run;
                Pump();

                var list = Find<ScrollViewer>(grid)!;
                Assert.Equal(0, list.VerticalOffset);
                Wheel(box, -120);
                Assert.Equal(ServerRole.Run, row.Role);
                Assert.True(list.VerticalOffset > 0, "the list still scrolls");
            }
            finally { window.Close(); }
        });
    }

    private static ModRow Row(string id) => new()
    {
        Module = new DiscoveredModule(id, "v1.0.0", "", ModuleSourceKind.Custom, new ModuleInfoExtended { Id = id, Name = id }),
        Enabled = true, Role = ServerRole.Run,
    };

    /// <summary>What WPF does with a real wheel turn: the tunnelling event, then the bubbling one unless it was handled.</summary>
    private static void Wheel(UIElement on, int delta)
    {
        var preview = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
        on.RaiseEvent(preview);
        if (!preview.Handled) on.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.MouseWheelEvent });
        Pump();
    }

    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) return hit;
            if (Find<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void OnSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
