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

    /// <summary>Asked when a mod is added. Null: not answered, so it is asked again later.</summary>
    public string? AskOurs(string mod)
    {
        var answer = MessageBox.Show(this, $"Do we already have a Coop module of our own for {mod}, as a separate module?\n\n"
            + "Yes: choose the folder its source is in. Claude reads it, and never changes it, to say what is built already.\n"
            + "No: the mod is assessed on its own. A fork of the mod itself counts as No.\n\nYou can change this on the mod's Summary tab.",
            "Our own module", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch { MessageBoxResult.No => "", MessageBoxResult.Yes => ChooseOurs(), _ => null };
    }

    private string? ChooseOurs()
    {
        var dialog = new OpenFolderDialog { Title = "Choose the source folder of our own Coop module for this mod" };
        if (Vm.Mod is { HasOursFolder: true } mod && Directory.Exists(mod.Status.OursFolder)) dialog.InitialDirectory = mod.Status.OursFolder;
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private void ChooseOurs_Click(object sender, RoutedEventArgs e) { if (ChooseOurs() is { } folder) Vm.SetOurs(folder); }
    private void ClearOurs_Click(object sender, RoutedEventArgs e) => Vm.SetOurs("");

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
