using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ModderLords.Foundry.App;

/// <summary>Where our own Coop module for a mod is read from. Asking, after a mod is added, it offers a repository, a
/// local folder or none; from the Summary tab's Set repository… it takes the repository alone. Nothing is fetched
/// here: the names are only checked for what git can be given.</summary>
public sealed class OursDialog : Window
{
    private readonly TextBox _repo = new(), _branch = new(), _path = new();
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private OursChoice? _answer;

    public OursDialog(Window owner, string mod, OursChoice now, bool asking, Func<Window, string?> chooseFolder)
    {
        Owner = owner;
        Title = "Our own module";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBackground");
        SetResourceReference(ForegroundProperty, "Foreground");
        _problem.SetResourceReference(TextBlock.BackgroundProperty, "WarningBackground");
        _problem.Padding = new(8, 4, 8, 4);
        (_repo.Text, _branch.Text, _path.Text) = (now.Repo, now.Branch, now.Path);

        var page = new StackPanel { Margin = new(16) };
        page.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = asking
                ? $"Do we already have a Coop module of our own for {mod}, as a separate module?\n\n"
                  + "If its source is on GitHub, fill in the repository below. The Foundry fetches it before every Assess, so Claude always reads the newest code. Claude reads it and never changes it.\n\n"
                  + "A local folder is for work that is not pushed yet; nothing keeps it up to date. A fork of the mod itself counts as none.\n\n"
                  + "You can change this on the mod's Summary tab."
                : $"The GitHub repository the source of our own Coop module for {mod} is in. The Foundry keeps its own copy and fetches it before every Assess. It uses the git on this PC and never asks for a sign-in, so a private repository must already work with git here.",
        });
        Field(page, "Repository", "owner/name, or its https://github.com address", _repo);
        Field(page, "Branch", "leave empty for the repository's default branch", _branch);
        Field(page, "Folder inside the repository", "the module's own folder, such as src/OurModule; leave empty for the whole repository", _path);
        page.Children.Add(_problem);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0) };
        buttons.Children.Add(Button(asking ? "Use this repository" : "OK", UseRepo, isDefault: true));
        if (asking)
        {
            buttons.Children.Add(Button("Choose a local folder…", () => { if (chooseFolder(this) is { } folder) Close(new OursChoice(Folder: folder)); }));
            buttons.Children.Add(Button("We have none", () => Close(new OursChoice())));
        }
        buttons.Children.Add(Button(asking ? "Ask me later" : "Cancel", () => Close(null), isCancel: true));
        page.Children.Add(buttons);
        Content = page;
        Loaded += (_, _) => _repo.Focus();
    }

    /// <summary>Shows the dialog. Null: closed without an answer.</summary>
    public OursChoice? Ask() { ShowDialog(); return _answer; }

    private void Close(OursChoice? answer) { _answer = answer; Close(); }

    private void UseRepo()
    {
        try
        {
            var choice = new OursChoice(_repo.Text, _branch.Text, _path.Text);
            if (choice.Repo.Trim().Length == 0) throw new OursCopyException("Fill in the repository first.");
            Close(choice.Checked());
        }
        catch (OursCopyException ex) { _problem.Text = ex.Message; _problem.Visibility = Visibility.Visible; }
    }

    private static void Field(Panel page, string name, string hint, TextBox box)
    {
        page.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.Bold, Margin = new(0, 12, 0, 2) });
        AutomationProperties.SetName(box, name);
        box.Padding = new(4, 3, 4, 3);
        page.Children.Add(box);
        var note = new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 0) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "MutedForeground");
        page.Children.Add(note);
    }

    private static Button Button(string text, Action run, bool isDefault = false, bool isCancel = false)
    {
        var button = new Button { Content = text, Padding = new(12, 4, 12, 4), Margin = new(6, 0, 0, 0), IsDefault = isDefault, IsCancel = isCancel };
        button.Click += (_, _) => run();
        return button;
    }
}
