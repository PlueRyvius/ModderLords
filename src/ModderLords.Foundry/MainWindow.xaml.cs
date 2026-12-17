using System.Windows;
using Microsoft.Win32;

namespace ModderLords.Foundry.App;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();
    private MainViewModel Vm => (MainViewModel)DataContext;

    private void Theme_Click(object sender, RoutedEventArgs e) => Vm.ToggleTheme();

    private async void ChooseFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose a mod download", Filter = "Mod archives|*.zip;*.7z;*.rar" };
        if (dialog.ShowDialog(this) == true) await Vm.AddPathAsync(dialog.FileName);
    }

    private async void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a mod folder" };
        if (dialog.ShowDialog(this) == true) await Vm.AddPathAsync(dialog.FolderName);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            foreach (var path in paths) await Vm.AddPathAsync(path);
    }
}
