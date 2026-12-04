using System.Windows;
using ModderLords.App.ViewModels;

namespace ModderLords.App;

/// <summary>The preview of a drop: what each file is, and for mods which to install and where. Nothing is written here.</summary>
public partial class DropPreviewWindow : Window
{
    public DropPreviewWindow(DropPreviewViewModel model)
    {
        InitializeComponent();
        DataContext = model;
    }

    private void Install_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
