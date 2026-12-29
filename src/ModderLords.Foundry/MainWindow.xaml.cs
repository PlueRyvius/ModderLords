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

    /// <summary>Takes in a newer download of the open mod. The window says what happens to the files there now
    /// before anything is chosen.</summary>
    private async void NewVersion_Click(object sender, RoutedEventArgs e)
    {
        if (Vm.Mod is not { } mod) return;
        if (new NewVersionDialog(this, mod.Title, mod.Status.Version, Vm.NewVersionNote, mod.Status.Source).Ask() is { } input) await Vm.NewVersionAsync(input);
    }

    /// <summary>Asked when a mod is added. Null: not answered, so it is asked again later.</summary>
    public OursChoice? AskOurs(string mod) => new OursDialog(this, mod, new(), asking: true, ChooseOurs).Ask();

    private string? ChooseOurs(Window owner)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the source folder of our own Coop module for this mod" };
        if (Vm.Mod is { HasOursFolder: true } mod && Directory.Exists(mod.Status.OursFolder)) dialog.InitialDirectory = mod.Status.OursFolder;
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    private void SetOursRepo_Click(object sender, RoutedEventArgs e)
    {
        if (Vm.Mod is { } mod && new OursDialog(this, mod.Title, OursChoice.Of(mod.Status), asking: false, ChooseOurs).Ask() is { } choice) Vm.SetOurs(choice);
    }
    private void ChooseOurs_Click(object sender, RoutedEventArgs e) { if (ChooseOurs(this) is { } folder) Vm.SetOurs(new OursChoice(Folder: folder)); }
    private void ClearOurs_Click(object sender, RoutedEventArgs e) => Vm.SetOurs(new OursChoice());

    private void ChooseHistory_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the folder that holds the in-game results (history.jsonl)" };
        if (Directory.Exists(Vm.HistoryFolder)) dialog.InitialDirectory = Vm.HistoryFolder;
        if (dialog.ShowDialog(this) == true) Vm.SetHistoryFolder(dialog.FolderName);
    }
    private void DefaultHistory_Click(object sender, RoutedEventArgs e) => Vm.SetHistoryFolder("");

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
