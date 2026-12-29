using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ModderLords.Foundry.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "ModderLords Foundry", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };
        var vm = new MainViewModel(new FoundryStore());
        ApplyTheme(vm.Dark);
        var window = new MainWindow { DataContext = vm };
        var i = Array.IndexOf(e.Args, "--snapshot");
        if (i >= 0 && i + 1 < e.Args.Length) { await SnapshotAsync(window, vm, e.Args[i + 1], e.Args); Shutdown(); return; }
        vm.AskOurs = window.AskOurs;   // never set for --snapshot, so no question can appear there
        vm.WatchOurs = true;           // nor this, so a snapshot asks GitHub nothing
        window.Show();
        vm.Start();
    }

    public static void ApplyTheme(bool dark) => Current.Resources.MergedDictionaries[0] =
        new ResourceDictionary { Source = new Uri($"Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative) };

    /// <summary>Saves a picture of every tab with the window off screen, so the UI can be checked without taking over the desktop.
    /// --check runs the Coop check first; --mod-tab &lt;n&gt; opens that tab of the mod's page (0 Summary, 1 Status, 2 Table, 3 Board text, 4 Faults); --row &lt;id&gt; selects that row on the Table tab, so its pane shows; --height &lt;n&gt; makes the window that tall, to see the foot of a long tab; --assess &lt;path&gt; adds a mod and waits for Claude to assess it.</summary>
    private static async Task SnapshotAsync(MainWindow window, MainViewModel vm, string folder, string[] args)
    {
        Directory.CreateDirectory(folder);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20000;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        var height = Array.IndexOf(args, "--height");
        if (height >= 0 && height + 1 < args.Length && double.TryParse(args[height + 1], out var tall)) window.Height = tall;
        window.Show();
        // Only against a folder of bare repositories on this PC: a snapshot never asks GitHub anything.
        vm.WatchOurs = Environment.GetEnvironmentVariable("MODDERLORDS_OURS_REMOTE") is { Length: > 0 };
        vm.Start();
        if (args.Contains("--check")) await vm.CheckAllAsync(Installs.Coop);
        if (args.Contains("--light") && vm.Dark) ApplyTheme(false);
        var add = Array.IndexOf(args, "--assess");
        if (add >= 0 && add + 1 < args.Length)
        {
            await vm.AddPathAsync(args[add + 1]);
            vm.Assess.Execute(null);
            while (vm.Mod is { Status.Attention: Attention.Working }) await Task.Delay(1000);
        }
        var modTab = Array.IndexOf(args, "--mod-tab");
        if (modTab >= 0 && modTab + 1 < args.Length && int.TryParse(args[modTab + 1], out var open)) vm.ModTab = open;
        var row = Array.IndexOf(args, "--row");
        if (row >= 0 && row + 1 < args.Length) vm.Mod?.SelectRow(args[row + 1]);
        for (var tab = 0; tab < window.Tabs.Items.Count; tab++)
        {
            window.Tabs.SelectedIndex = tab;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(300);
            var content = (FrameworkElement)window.Content;
            var dpi = VisualTreeHelper.GetDpi(window);
            var picture = new RenderTargetBitmap((int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            var background = new DrawingVisual();
            using (var d = background.RenderOpen()) d.DrawRectangle(window.Background, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
            picture.Render(background);
            picture.Render(content);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
            using var file = File.Create(Path.Combine(folder, $"{tab + 1}-{((TabItem)window.Tabs.Items[tab]).Tag}.png"));
            png.Save(file);
        }
    }
}
