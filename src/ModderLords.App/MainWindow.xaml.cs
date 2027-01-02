using System.Linq;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ModderLords.App.ViewModels;
using ModderLords.Core.Profiles;
using ModderLords.Core.Reports;
using ModderLords.Core.Support;
using ModderLords.App.Localization;

namespace ModderLords.App;

public partial class MainWindow : Window
{
    private readonly StopServerThenClose _stopThenClose;
    private readonly UiState _ui;
    /// <summary>Set while the saved state is being applied, so restoring a tab or a theme is not written straight
    /// back as if the user had chosen it.</summary>
    private bool _restoring;

    public MainWindow()
    {
        InitializeComponent();
        _stopThenClose = new StopServerThenClose(this);
        // The version comes from Directory.Build.props, so a local build shows the real number rather than 1.0.0.
        // Debug builds say so: a screenshot from an unreleased build should never look like a release.
        var v = typeof(MainWindow).Assembly.GetName().Version;
        if (v is not null) Title += $"  v{v.Major}.{v.Minor}.{v.Build}";
#if DEBUG
        Title += " (dev build)";
#endif
        _ui = UiStateStore.Load();
        RestoreGeometry();
        RestoreTheme();
        RestoreLanguage();

        // The mode decides which half of the app is even constructed, so it is settled before the first scan.
        // Everyone is a host now: the mode button is hidden and the first-run question is not asked, so a saved
        // Player mode would be a mode with no way out of it. It is overridden here rather than honoured.
        if (_ui.Mode != AppMode.Host)
        {
            _ui.Mode = AppMode.Host;
            UiStateStore.Save(_ui);
        }
        // Ctrl+P opens the Profiles window from anywhere in the main window.
        InputBindings.Add(new KeyBinding(ViewModel.OpenProfilesCommand, Key.P, ModifierKeys.Control));
        // F1 opens the help at the tab in front.
        InputBindings.Add(new KeyBinding(new CommunityToolkit.Mvvm.Input.RelayCommand(() => ShowHelp(CurrentTabName())), Key.F1, ModifierKeys.None));
        ViewModel.ExperimentalCompat = _ui.ExperimentalCompat;
        ViewModel.AreYouCool = _ui.AreYouCool;
        ViewModel.AutoSubscribeWorkshop = _ui.AutoSubscribeWorkshop;
        ViewModel.AlwaysSubscribeCoop = _ui.AlwaysSubscribeCoop;
        ViewModel.SendServerReports = _ui.SendServerReports;
        ViewModel.Supported.GeneralExpanded = !_ui.SupportedGeneralCollapsed;
        ViewModel.Supported.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SupportedModsViewModel.GeneralExpanded)) return;
            _ui.SupportedGeneralCollapsed = !ViewModel.Supported.GeneralExpanded;
            UiStateStore.Save(_ui);
        };
        ViewModel.ApplyMode(AppMode.Host);
        ViewModel.Host?.ContinueLastSave();
        _baseTitle = Title;
        ViewModel.Update = new UpdateViewModel(ViewModel, _ui);
        if (App.UpdatedFrom is { } from)
            ViewModel.Status = $"Updated to {ModderLords.Core.Updates.UpdateChecker.Format(UpdateViewModel.Running)} from {from}.";
        // After the first frame: the check is a network call, and the window must never wait on the network to appear.
        ContentRendered += async (_, _) =>
        {
            ShowProfileProblem();
            await ViewModel.EnsureClientModuleAtStartupAsync();
            if (App.PlayAfterStart) ViewModel.PlayAfterUpdate();
            try { if (ViewModel.Update is { } update) await update.CheckOnStartupAsync(); }
            catch (Exception) { }
            // After ModderLords' own update: Coop and its dedicated server for a PC without them, or a newer Coop release.
            try { if (await CoopDownloadOffer.CheckAsync(ViewModel, _ui, userAsked: false) is { } coop) ViewModel.Status = coop; }
            catch (Exception ex) { ViewModel.Log(ModderLords.Core.Logs.LogCategory.Tool, "[ModderLords] Coop release check skipped: " + ex.Message); }
            // Last, and on its own: nothing waits on it, and a failure here must not cost the update check above.
            try { await ViewModel.DownloadCompatDbAtStartupAsync(); }
            catch (Exception) { }
            // The week's public crash counts for the Mods tab's advisory notes; quiet whatever happens.
            try { await ViewModel.RefreshCrashStatsAsync(); }
            catch (Exception) { }
        };
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        AttachHost();
        UpdateModeButton();
        RestoreSelectedTab();
        var servers = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        servers.Tick += (_, _) => RefreshServersInView();
        servers.Start();
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    /// <summary>Says once why a profile did not open. Posted, not shown inline: the update check must not wait on it.</summary>
    private void ShowProfileProblem()
    {
        if (ViewModel.ProfileProblem is not { } problem) return;
        ViewModel.ProfileProblem = null;
        ViewModel.Status = problem;
        Dispatcher.BeginInvoke(() => MessageBox.Show(this, problem, "ModderLords", MessageBoxButton.OK, MessageBoxImage.Information));
    }

    // ---- mode ------------------------------------------------------------------------------------------

    /// <summary>The title without the unsaved-changes marker, so the marker can be added and taken away.</summary>
    private string _baseTitle = "";

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsDirty)) Title = ViewModel.IsDirty ? "* " + _baseTitle : _baseTitle;
        if (e.PropertyName == nameof(MainViewModel.Host)) AttachHost();
        if (e.PropertyName == nameof(MainViewModel.ProfileProblem) && IsLoaded) ShowProfileProblem();
        if (e.PropertyName == nameof(MainViewModel.RoleChoices)) ApplyRoleChoices();
        if (e.PropertyName == nameof(MainViewModel.ExperimentalCompat))
        {
            ApplyModeToColumns(ViewModel.Mode == AppMode.Host);
            _ui.ExperimentalCompat = ViewModel.ExperimentalCompat;
            UiStateStore.Save(_ui);
        }
        if (e.PropertyName == nameof(MainViewModel.AreYouCool))
        {
            _ui.AreYouCool = ViewModel.AreYouCool;
            UiStateStore.Save(_ui);
        }
        if (e.PropertyName == nameof(MainViewModel.AutoSubscribeWorkshop))
        {
            _ui.AutoSubscribeWorkshop = ViewModel.AutoSubscribeWorkshop;
            UiStateStore.Save(_ui);
        }
        if (e.PropertyName == nameof(MainViewModel.AlwaysSubscribeCoop))
        {
            _ui.AlwaysSubscribeCoop = ViewModel.AlwaysSubscribeCoop;
            UiStateStore.Save(_ui);
        }
        if (e.PropertyName == nameof(MainViewModel.SendServerReports))
        {
            _ui.SendServerReports = ViewModel.SendServerReports;
            UiStateStore.Save(_ui);
        }
        if (e.PropertyName != nameof(MainViewModel.Mode)) return;
        UpdateModeButton();
        _ui.Mode = ViewModel.Mode;
        UiStateStore.Save(_ui);
        // The tabs either side of a switch are different, so land on the first one that is actually visible
        // rather than leaving the selection on a tab that has just been collapsed.
        if (Tabs.SelectedItem is TabItem { Visibility: not Visibility.Visible } or null)
            Tabs.SelectedItem = Tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Visibility == Visibility.Visible);
    }

    /// <summary>
    /// One click, no restart - that was the requirement. Switching to Host builds the host view model the first
    /// time; switching back to Player only hides it, because a running server must survive the trip.
    /// </summary>
    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Mode == AppMode.Host && ViewModel.Host is { } host)
        {
            if (!host.MayLeave(out _))
            {
                MessageBox.Show(Loc.T("Stop the server before switching to Player mode."), "ModderLords",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            host.Leave();
        }
        ViewModel.Mode = ViewModel.Mode == AppMode.Player ? AppMode.Host : AppMode.Player;
    }

    /// <summary>
    /// Hides the dedicated-server columns of the mod grid in Player mode. DataGrid columns are not part of the
    /// visual tree, so they inherit no DataContext and Visibility cannot simply be bound the way it is on the
    /// buttons beside them; they are toggled by name instead.
    /// </summary>
    private void ApplyModeToColumns(bool host)
    {
        var v = host ? Visibility.Visible : Visibility.Collapsed;
        foreach (var c in new System.Windows.Controls.DataGridColumn[] { RoleColumn, CompatColumn, BinsColumn, NotesColumn })
            c.Visibility = v;
        // Experimental compatibility (Server tab, Advanced) owns these; hidden unless it is on.
        var x = host && ViewModel.ExperimentalCompat ? Visibility.Visible : Visibility.Collapsed;
        foreach (var c in new System.Windows.Controls.DataGridColumn[] { ServerOnlyColumn, BehavioursColumn })
            c.Visibility = x;
        ApplyRoleChoices();
    }

    /// <summary>
    /// Gives the Role column the choices the view model offers right now. Set here for the same reason the columns
    /// are hidden by name above: a column has no DataContext to bind through. The view model raises RoleChoices at
    /// the moment it is safe to swap the list (see MainViewModel.ShowExperimentalCompatChanged), so no cell is ever
    /// left showing a choice the list does not hold.
    /// </summary>
    private void ApplyRoleChoices()
    {
        if (!ReferenceEquals(RoleColumn.ItemsSource, ViewModel.RoleChoices)) RoleColumn.ItemsSource = ViewModel.RoleChoices;
    }

    private void UpdateModeButton()
    {
        var host = ViewModel.Mode == AppMode.Host;
        ApplyModeToColumns(host);
        ModeButton.Content = host ? "Host mode" : "Player mode";
        ModeButton.ToolTip = host
            ? "Hosting a dedicated coop server. Click to go back to Player mode, which is just the mod loader."
            : "Launching your own game with your mods. Click to switch to Host mode and run a coop server.";
    }

    /// <summary>The console lives on the host view model, so its scroll wiring is (re)attached when that is built.</summary>
    private void AttachHost()
    {
        if (ViewModel.Host is not { } host) return;
        // Auto-scroll means auto-scroll: the tick follows the tail wherever you are, and unticking is how you stop
        // it to read something. It used to also require you to already be at the bottom, so scrolling up silently
        // disabled it and ticking the box while scrolled up appeared to do nothing at all.
        host.ConsoleFlushed += () =>
        {
            if (host.AutoScroll) FindScrollViewer(ConsoleList)?.ScrollToEnd();
        };
        // Ticking the box jumps to the bottom straight away, rather than waiting for the server to say something.
        host.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HostViewModel.AutoScroll) && host.AutoScroll)
                Dispatcher.BeginInvoke(() => FindScrollViewer(ConsoleList)?.ScrollToEnd());
        };
    }

    // ---- dragging the mod order -------------------------------------------------------------------------

    private Point _dragStart;
    private ModRow? _dragRow;
    private InsertionAdorner? _insertion;

    /// <summary>
    /// Remembers where a press landed, so a click that turns into a drag can be told from one that does not. The
    /// row is captured here rather than on move because by then the grid may have changed the selection.
    /// </summary>
    private void ModsGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        _dragRow = RowUnder(e.OriginalSource as DependencyObject)?.Item as ModRow;
        // The game's own modules are placed by the engine, so there is nothing to drag.
        if (_dragRow is { IsGameModule: true }) _dragRow = null;
        // A press on the enabled tick or the role dropdown is an edit, not a drag; those handle themselves.
        if (e.OriginalSource is DependencyObject d && (FindAncestor<System.Windows.Controls.Primitives.ToggleButton>(d) is not null
                                                       || FindAncestor<System.Windows.Controls.ComboBox>(d) is not null))
            _dragRow = null;
    }

    private void ModsGrid_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragRow is null) return;
        var delta = e.GetPosition(null) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var row = _dragRow;
        _dragRow = null;
        try { DragDrop.DoDragDrop(ModsGrid, row, DragDropEffects.Move); }
        finally { HideInsertion(); }
    }

    /// <summary>
    /// Shows where the drop will land. The line is clamped to the dragged row's band, so dragging a mod up past
    /// the game's modules parks the line at the top of the mods rather than refusing - you can see the limit
    /// instead of guessing at it.
    /// </summary>
    private void ModsGrid_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(typeof(ModRow)) is not ModRow dragged) { e.Effects = DragDropEffects.None; HideInsertion(); return; }
        e.Effects = DragDropEffects.Move;
        var at = InsertionIndex(dragged, e);
        ShowInsertionAt(at);
    }

    private void ModsGrid_Drop(object sender, DragEventArgs e)
    {
        HideInsertion();
        if (e.Data.GetData(typeof(ModRow)) is not ModRow dragged) return;
        var vm = ViewModel;
        if (vm.TryMoveTo(dragged, InsertionIndex(dragged, e))) vm.SelectedMod = dragged;
    }

    private void ModsGrid_DragLeave(object sender, DragEventArgs e) => HideInsertion();

    /// <summary>
    /// The gap the row would be inserted into, clamped to its band. Which gap depends on whether the pointer is in
    /// the upper or lower half of the row under it, so the line lands where the eye expects; past the last row it
    /// is the end of the list.
    /// </summary>
    private int InsertionIndex(ModRow dragged, DragEventArgs e)
    {
        var vm = ViewModel;
        var (bandStart, bandEnd) = vm.BandRange(dragged.Band);
        int at;
        if (RowUnder(e.OriginalSource as DependencyObject) is { Item: ModRow target } row)
        {
            var p = e.GetPosition(row);
            at = vm.Mods.IndexOf(target) + (p.Y > row.ActualHeight / 2 ? 1 : 0);
        }
        else
        {
            // Not over a row: below the last one means the end of the list, above the first means the start.
            var p = e.GetPosition(ModsGrid);
            at = p.Y <= 0 ? 0 : vm.Mods.Count;
        }
        return Math.Clamp(at, bandStart, bandEnd);
    }

    private void ShowInsertionAt(int index)
    {
        var layer = AdornerLayer.GetAdornerLayer(ModsGrid);
        if (layer is null) return;
        if (_insertion is null)
        {
            var brush = TryFindResource("LogTool") as Brush ?? SystemColors.HighlightBrush;
            _insertion = new InsertionAdorner(ModsGrid, brush);
            layer.Add(_insertion);
        }
        // The gap sits at the top of the row at `index`, or the bottom of the last row when it is past the end.
        double y;
        if (RowAt(index) is { } r) y = r.TranslatePoint(new Point(0, 0), ModsGrid).Y;
        else if (RowAt(index - 1) is { } prev) y = prev.TranslatePoint(new Point(0, prev.ActualHeight), ModsGrid).Y;
        else return;
        _insertion.MoveTo(y, ModsGrid.ActualWidth);
    }

    private void HideInsertion()
    {
        if (_insertion is null) return;
        AdornerLayer.GetAdornerLayer(ModsGrid)?.Remove(_insertion);
        _insertion = null;
    }

    private System.Windows.Controls.DataGridRow? RowAt(int index)
    {
        if (index < 0 || index >= ModsGrid.Items.Count) return null;
        return ModsGrid.ItemContainerGenerator.ContainerFromIndex(index) as System.Windows.Controls.DataGridRow;
    }

    private static System.Windows.Controls.DataGridRow? RowUnder(DependencyObject? d) =>
        d is null ? null : FindAncestor<System.Windows.Controls.DataGridRow>(d);

    private static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T t) return t;
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    // ---- remembered UI state ----------------------------------------------------------------------------

    /// <summary>
    /// Restores the window where it was, but only when it would still be on a screen. A monitor unplugged since the
    /// last run is the case this guards: applying saved coordinates blindly puts the app somewhere invisible, and
    /// the user has no way to get it back.
    /// </summary>
    private void RestoreGeometry()
    {
        if (_ui.GeometryFitsIn(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                               SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight,
                               MinWidth, MinHeight))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = _ui.WindowLeft!.Value;
            Top = _ui.WindowTop!.Value;
            Width = _ui.WindowWidth!.Value;
            Height = _ui.WindowHeight!.Value;
            // GeometryFitsIn only guarantees the title bar is reachable. A saved size taller than the screen - a
            // different monitor, a changed resolution or scaling - otherwise pushes the status bar and the command
            // box off the bottom, with no sign anything is missing.
            var work = SystemParameters.WorkArea;
            if (new Rect(Left, Top, Width, Height).IntersectsWith(work))
            {
                if (Height > work.Height) Height = work.Height;
                if (Width > work.Width) Width = work.Width;
                if (Top + Height > work.Bottom) Top = Math.Max(work.Top, work.Bottom - Height);
                if (Left + Width > work.Right) Left = Math.Max(work.Left, work.Right - Width);
            }
        }
        if (_ui.WindowMaximized) WindowState = WindowState.Maximized;
    }

    private void SaveGeometry()
    {
        // RestoreBounds is the un-maximised rectangle; Left/Top/Width/Height read as the maximised one, which would
        // restore to a window that cannot be un-maximised back to anything sensible.
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (r.Width > 0 && r.Height > 0)
        {
            _ui.WindowLeft = r.Left; _ui.WindowTop = r.Top;
            _ui.WindowWidth = r.Width; _ui.WindowHeight = r.Height;
        }
        _ui.WindowMaximized = WindowState == WindowState.Maximized;
    }

    private void RestoreTheme()
    {
        _restoring = true;
        _theme = _ui.Theme == nameof(AppTheme.Dark) ? AppTheme.Dark : AppTheme.Light;
        App.ApplyTheme(_theme);
        ThemeButton.Content = Loc.T(_theme == AppTheme.Light ? "Dark" : "Light");
        _restoring = false;
    }

    /// <summary>
    /// Always opens on the first visible tab, which is Mods. Reopening on the last tab used meant a host who closed
    /// the app on Console started on an empty console, with the mod list a click away.
    /// </summary>
    private void RestoreSelectedTab()
    {
        _restoring = true;
        Tabs.SelectedItem = Tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Visibility == Visibility.Visible);
        _restoring = false;
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoring || !ReferenceEquals(e.OriginalSource, Tabs)) return;
        if (Tabs.SelectedItem is not TabItem { Header: string header }) return;
        _ui.SelectedTab = header;
        if (header == Loc.T("Live Servers")) _ = ViewModel.Live.Refresh();
        // Mods may have been ticked since: a mod's co-op compat module gets a row there.
        if (header == Loc.T("Server")) ViewModel.Host?.RefreshCompatChoices();
        if (header == Loc.T("Host")) RefreshServersInView();
        UiStateStore.Save(_ui);
    }

    /// <summary>Your servers on the Host tab, read again while somebody is looking at it: when the tab opens, then every 30 seconds.</summary>
    private void RefreshServersInView()
    {
        if (WindowState != WindowState.Minimized && ViewModel.Host is { ShowYourServers: true } host && Tabs.SelectedItem is TabItem { Header: string header } && header == Loc.T("Host"))
            _ = host.RefreshServers();
    }

    // ---- theme -----------------------------------------------------------------------------------------

    // The theme lives on the App's merged dictionaries, not on this window.
    private AppTheme _theme = AppTheme.Light;

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        _theme = _theme == AppTheme.Light ? AppTheme.Dark : AppTheme.Light;
        App.ApplyTheme(_theme);
        ThemeButton.Content = Loc.T(_theme == AppTheme.Light ? "Dark" : "Light");
        if (_restoring) return;
        _ui.Theme = _theme.ToString();
        UiStateStore.Save(_ui);
    }

    // ---- language --------------------------------------------------------------------------------------

    private void RestoreLanguage()
    {
        _restoring = true;
        foreach (var (code, name) in Loc.Languages)
            LanguageBox.Items.Add(new ComboBoxItem { Content = code is null ? $"{Loc.T(name)} ({SystemLanguageName()})" : name, Tag = code });
        LanguageBox.SelectedIndex = Math.Max(0, Array.FindIndex(Loc.Languages, l => l.Code == _ui.Language));
        _restoring = false;
    }

    /// <summary>What "System default" would pick on this PC, so the entry says what it means.</summary>
    private static string SystemLanguageName()
    {
        var code = Loc.Resolve(null);
        return Array.Find(Loc.Languages, l => l.Code == code).Name ?? code;
    }

    private void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoring || LanguageBox.SelectedItem is not ComboBoxItem item) return;
        var code = item.Tag as string;
        if (code == _ui.Language) return;
        _ui.Language = code;
        UiStateStore.Save(_ui);
        // Shown in both languages: whoever picked it may not read the current one.
        MessageBox.Show(this, "Restart ModderLords to switch the language.\n\u91cd\u65b0\u542f\u52a8 ModderLords \u4ee5\u5207\u6362\u8bed\u8a00\u3002", "ModderLords",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void ReportProblem_Click(object sender, RoutedEventArgs e) => await ShowSupportReportAsync();

    // ---- help ------------------------------------------------------------------------------------------

    private HelpWindow? _help;

    private void Help_Click(object sender, RoutedEventArgs e) => ShowHelp(CurrentTabName());

    /// <summary>Opens the help window, or brings it forward, at the article about <paramref name="tab"/>.</summary>
    public void ShowHelp(string? tab)
    {
        if (_help is null)
        {
            _help = new HelpWindow(Help.HelpLibrary.Embedded, GoToTab, async () => await ShowSupportReportAsync()) { Owner = this };
            _help.Closed += (_, _) => _help = null;
            _help.Show();
        }
        else
        {
            if (_help.WindowState == WindowState.Minimized) _help.WindowState = WindowState.Normal;
            _help.Activate();
            _help.FocusSearch();
        }
        _help.ShowArticle(Help.HelpLibrary.Embedded.ForTab(tab));
    }

    /// <summary>The English header of the tab in front: headers are translated, the help's tab names are not.</summary>
    private string? CurrentTabName() =>
        Tabs.SelectedItem is TabItem { Header: string header } ? Help.HelpLibrary.TabNames.FirstOrDefault(n => Loc.T(n) == header) : null;

    internal bool GoToTab(string english)
    {
        var tab = Tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Header is string h && h == Loc.T(english));
        if (tab is null || tab.Visibility != Visibility.Visible || !tab.IsEnabled) return false;
        Tabs.SelectedItem = tab;
        Activate();
        return true;
    }

    /// <summary>Also called by the global UI-exception handler, so an error can lead straight to the same reviewed,
    /// user-initiated workflow. The bundle is built off the UI thread; capturing the current bound state is not.</summary>
    /// <summary>I have a problem's "Turn off": unticks every ticked copy of the mod and saves the profile.</summary>
    private bool DisableModFromTriage(string moduleId)
    {
        var rows = ViewModel.Mods.Where(r => r.Enabled && r.Id.Equals(moduleId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (rows.Count == 0) return false;
        foreach (var row in rows) row.Enabled = false;
        ViewModel.SaveProfileCommand.Execute(null);
        ViewModel.Status = Loc.F("{0} turned off by I have a problem.", moduleId);
        return true;
    }

    /// <summary>The save to host when its name box got the focus. Typing is logged once, on leaving, not per key.</summary>
    private (string Profile, string? Save)? _saveBeforeTyping;

    private void SaveName_GotKeyboardFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e) =>
        _saveBeforeTyping = (ViewModel.Profile.Name, ViewModel.Profile.SaveName);

    private void SaveName_LostKeyboardFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (_saveBeforeTyping is { } was && was.Profile == ViewModel.Profile.Name)
            ProfileChangeLog.SaveChosen(was.Profile, "Save to host box", was.Save, ViewModel.Profile.SaveName);
        _saveBeforeTyping = null;
    }

    public async Task ShowSupportReportAsync()
    {
        SupportReportContext context;
        try { context = SupportReportService.Capture(ViewModel); }
        catch (Exception ex)
        {
            MessageBox.Show(this, Loc.T("Could not inspect the current diagnostics: ") + ex.Message, Loc.T("I have a problem"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var review = new SupportReportWindow(context, SupportUpload.Available, DisableModFromTriage, ViewModel.IsHost) { Owner = this };
        if (review.ShowDialog() != true) return;
        if (review.SendChosen)
        {
            await SendSupportReportAsync(context);
            return;
        }
        // SaveBox is a WPF control and must only be read on the dispatcher thread. Capture its plain-data value
        // before moving the expensive module fingerprinting and request construction to the worker thread.
        var selectedSave = review.SelectedSave.Save;

        var previousCursor = Cursor;
        SupportBundleResult result;
        try
        {
            Cursor = Cursors.Wait;
            IsEnabled = false;
            ViewModel.Status = "Creating redacted support bundle…";
            var request = await Task.Run(() => context.BuildRequest(selectedSave));
            result = await SupportBundleBuilder.CreateAsync(request);
            ViewModel.Status = $"Support bundle created: {result.DiagnosticPath}";
        }
        catch (Exception ex)
        {
            ViewModel.Status = "Support bundle: " + ex.Message;
            MessageBox.Show(this, ex.Message, Loc.T("Could not create support bundle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        finally
        {
            IsEnabled = true;
            Cursor = previousCursor;
        }

        if (result.Warnings.Count > 0)
            MessageBox.Show(this, Loc.T("The diagnostics bundle was created with these notes:\n\n") +
                string.Join("\n", result.Warnings.Select(w => "• " + w)) +
                Loc.T("\n\nClick OK to open the GitHub report form and show the bundle in Explorer."),
                Loc.T("Support bundle created"), MessageBoxButton.OK, MessageBoxImage.Information);
        try { SupportDestination.Open(result, new WindowsSupportDestinationLauncher()); }
        catch (Exception ex)
        {
            MessageBox.Show(this, Loc.T("The bundle was created, but Windows could not open GitHub or Explorer.\n\n") +
                result.DiagnosticPath + "\n\n" + ex.Message, Loc.T("Support bundle created"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// I have a problem's Send: the same redacted bundle, without a save, uploaded on its own. The player gets the id
    /// to quote in a GitHub issue, on the clipboard too, and can open the issue form from here.
    /// </summary>
    private async Task SendSupportReportAsync(SupportReportContext context)
    {
        var previousCursor = Cursor;
        BundleUploadResult upload;
        SupportBundleResult? bundle;
        try
        {
            Cursor = Cursors.Wait;
            IsEnabled = false;
            ViewModel.Status = Loc.T("Sending the redacted support bundle…");
            (upload, bundle) = await SupportUpload.BuildAndSendAsync(context, null);
        }
        catch (Exception ex)
        {
            ViewModel.Status = "Support bundle: " + ex.Message;
            MessageBox.Show(this, ex.Message, Loc.T("Could not send the support bundle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        finally
        {
            IsEnabled = true;
            Cursor = previousCursor;
        }

        if (!upload.Sent || upload.Id is not { } id)
        {
            ViewModel.Status = Loc.F("The support bundle was not sent: {0}", upload.Message);
            MessageBox.Show(this, Loc.F("The support bundle was not sent: {0}", upload.Message) +
                (bundle is null ? "" : Loc.T("\n\nIt was saved on this PC; you can attach it to a GitHub issue instead:\n") + bundle.DiagnosticPath),
                Loc.T("Could not send the support bundle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ViewModel.Status = Loc.F("Support bundle sent, id {0}", id);
        try { Clipboard.SetText(id); } catch (System.Runtime.InteropServices.COMException) { }
        var open = MessageBox.Show(this,
            Loc.F("Sent. Its id is {0} (copied to the clipboard). Quote it in a GitHub issue so the maintainer can find it; only the maintainer can read it, and it is deleted after 30 days.\n\nOpen the GitHub report form now?", id),
            Loc.T("Support bundle sent"), MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (open != MessageBoxResult.Yes) return;
        try { new WindowsSupportDestinationLauncher().OpenIssueForm(SupportReportService.IssueUrl); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Loc.T("Could not open the link"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    // ---- the rest --------------------------------------------------------------------------------------

    private static System.Windows.Controls.ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is System.Windows.Controls.ScrollViewer sv) return sv;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindScrollViewer(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        return null;
    }

    // A WPF Hyperlink raises this instead of navigating; without UseShellExecute nothing opens.
    /// <summary>The bottom bar's commissions board button.</summary>
    private void CommissionsBoard_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ModderLords.Core.ThankYou.CommissionsBoard.Url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Could not open the link"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void Hyperlink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Could not open the link"), MessageBoxButton.OK, MessageBoxImage.Warning); }
        e.Handled = true;
    }

    /// <summary>
    /// The profile button's quick-switch menu (docs/PROFILE-MANAGER.md, decision 2): pinned profiles, recent ones,
    /// then Manage profiles…. Built when opened, so it always shows the profiles on disk now.
    /// </summary>
    private void ProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var (pinned, recent) = ViewModel.QuickSwitchLists();
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = ProfileButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Section(string title, IReadOnlyList<string> names)
        {
            if (names.Count == 0) return;
            menu.Items.Add(new System.Windows.Controls.MenuItem { Header = title, IsEnabled = false });
            foreach (var name in names)
            {
                var item = new System.Windows.Controls.MenuItem { Header = name, IsChecked = name.Equals(ViewModel.Profile.Name, StringComparison.OrdinalIgnoreCase) };
                item.Click += (_, _) =>
                {
                    if (!ViewModel.SwitchTo(name, out var why) && why is not null) ViewModel.Status = why;
                };
                menu.Items.Add(item);
            }
        }
        Section(Loc.T("Pinned"), pinned);
        Section(Loc.T("Recent"), recent);
        // Until a few are pinned or recent, the other profiles are listed too: switching must never need the window.
        // Past that, they wait in a submenu.
        const int ShortList = 6, OthersShown = 8;
        var others = ProfileStore.List().Where(n => !pinned.Contains(n, StringComparer.OrdinalIgnoreCase) && !recent.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        var shown = pinned.Count + recent.Count < ShortList ? others.Take(OthersShown).ToList() : [];
        Section(Loc.T("Profiles"), shown);
        var rest = others.Skip(shown.Count).ToList();
        if (rest.Count > 0)
        {
            var more = new System.Windows.Controls.MenuItem { Header = shown.Count > 0 ? Loc.T("More profiles") : Loc.T("All profiles") };
            foreach (var name in rest)
            {
                var item = new System.Windows.Controls.MenuItem { Header = name };
                item.Click += (_, _) =>
                {
                    if (!ViewModel.SwitchTo(name, out var why) && why is not null) ViewModel.Status = why;
                };
                more.Items.Add(item);
            }
            menu.Items.Add(more);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new System.Windows.Controls.Separator());
        menu.Items.Add(new System.Windows.Controls.MenuItem { Header = Loc.T("Manage profiles…"), InputGestureText = "Ctrl+P", Command = ViewModel.OpenProfilesCommand });
        menu.IsOpen = true;
    }

    /// <summary>
    /// Ctrl+C over the console copies the selected rows. Handled here rather than by a command because the selection
    /// lives on the ListBox, and ListBox.SelectedItems is not a bindable dependency property.
    /// </summary>
    private void ConsoleList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            CopySelectedConsoleLines();
            e.Handled = true;
        }
    }

    private void ConsoleCopySelected_Click(object sender, RoutedEventArgs e) => CopySelectedConsoleLines();

    private void ConsoleSelectAll_Click(object sender, RoutedEventArgs e) => ConsoleList.SelectAll();

    /// <summary>
    /// Copies in the order the console shows, not the order the rows happened to be clicked: a pasted excerpt whose
    /// lines are out of sequence is worse than useless for reading a launch back.
    /// </summary>
    private void CopySelectedConsoleLines()
    {
        if (ViewModel.Host is not { } host) return;
        var selected = ConsoleList.SelectedItems.Cast<ConsoleLine>().ToHashSet();
        if (selected.Count == 0) { host.CopyShownCommand.Execute(null); return; }

        var text = string.Join(Environment.NewLine,
            host.ConsoleView.Cast<ConsoleLine>().Where(selected.Contains).Select(HostViewModel.Format));
        if (host.TrySetClipboard(text))
            host.CommandStatus = $"Copied {selected.Count} selected line(s) to the clipboard.";
    }

    private void Command_KeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel.Host is not { } host) return;
        if (e.Key == Key.Enter && host.SendCommandCommand.CanExecute(null)) host.SendCommandCommand.Execute(null);
    }

    /// <summary>
    /// A right-click does not select a DataGrid row by default, so the context menu would act on whatever row was
    /// selected before - which is rarely the one under the pointer.
    /// </summary>
    private void ModsGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (RowUnder(e.OriginalSource as DependencyObject) is { Item: ModRow row }) ViewModel.SelectedMod = row;
    }

    private void ModsGrid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || ViewModel.SelectedMod is not { CanRemove: true }) return;
        ViewModel.RemoveModCommand.Execute(null);
        e.Handled = true;
    }

    // ---- files dropped on the window ------------------------------------------------------------------------------
    // Preview events, so a file drag is taken here before the mod list's own row dragging (which refuses anything
    // that is not a row) can turn it away. Row drags inside the list are not files and pass straight through.

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = ViewModel.IsHandlingDrop ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
        DropOverlay.Visibility = Visibility.Visible;
    }

    private void Window_PreviewDragLeave(object sender, DragEventArgs e)
    {
        // Always hide. Moving between child elements raises a leave followed at once by an enter and an over, which
        // show it again before anything is drawn. A position check would keep it up when the drag is cancelled (Esc)
        // or moves onto a window lying over this one, such as Profiles, since the pointer is still inside our bounds.
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    private async void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Handled = true;
        await ViewModel.DropFilesAsync(paths);
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_stopThenClose.HoldsOff(e)) return;
        SaveGeometry();
        UiStateStore.Save(_ui);
        if (_stopThenClose.Confirmed) return;
        // Unsaved list edits first: once the server question below is answered the window closes for real.
        if (!ViewModel.ResolveUnsavedChanges()) { e.Cancel = true; return; }
        if (ViewModel.Host is not { IsRunning: true } host) return;
        // A server on a Linux machine is meant to outlive ModderLords; it reconnects when ModderLords opens again.
        if (host.ServerKeepsRunning) { host.LeaveServerRunning(); return; }
        CloseAfterStoppingServer(host, e);
    }

    private async void CloseAfterStoppingServer(HostViewModel host, CancelEventArgs e) =>
        await _stopThenClose.RunAsync(e,
            () => MessageBox.Show(Loc.T("The server is running. Stop it and close?"), "ModderLords", MessageBoxButton.YesNo) == MessageBoxResult.Yes,
            host.OnClosingAsync);
}
