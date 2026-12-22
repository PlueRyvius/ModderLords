using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModderLords.App.Localization;
using ModderLords.Core.ThankYou;

namespace ModderLords.App;

/// <summary>
/// The Thank you tab's "Suggest a mod" list: players suggest a mod to make work with Coop by its Nexus Mods or Steam
/// Workshop page, and vote. The list lives on ModderLords' worker (<see cref="ModSuggestionsClient"/>); nothing is
/// fetched until the tab is first shown.
/// </summary>
public sealed partial class ModSuggestionsViewModel : ObservableObject
{
    private static readonly HttpClient Http = new();
    private readonly Uri? _endpoint;
    private bool _loaded;

    public ModSuggestionsViewModel(Uri? endpoint) => _endpoint = endpoint;

    public ObservableCollection<SuggestionRow> Rows { get; } = [];

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SuggestCommand))] private string _link = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SuggestCommand))] private string _name = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SuggestCommand), nameof(RefreshCommand), nameof(ToggleVoteCommand))] private bool _busy;

    /// <summary>What is wrong with the link, as the player types it; empty when it is fine or still empty.</summary>
    public string LinkHint => string.IsNullOrWhiteSpace(Link) || ModSuggestionLink.Parse(Link) is not null
        ? "" : Loc.T("Paste the mod's page on Nexus Mods (Bannerlord) or the Steam Workshop.");

    partial void OnLinkChanged(string value) => OnPropertyChanged(nameof(LinkHint));

    /// <summary>The first time the tab is shown.</summary>
    public async Task EnsureLoadedAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await Refresh();
    }

    private bool CanSend => !Busy && _endpoint is not null;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task Refresh()
    {
        if (_endpoint is null) { Status = Loc.T("Suggestions are not available in this build."); return; }
        Busy = true;
        Status = Loc.T("Loading suggestions…");
        var result = await ModSuggestionsClient.ListAsync(Http, _endpoint);
        Busy = false;
        if (!result.Ok) { Status = Loc.F("Couldn't load suggestions: {0}.", result.Message); return; }
        Rows.Clear();
        foreach (var s in result.Suggestions) Rows.Add(new SuggestionRow(s));
        IsEmpty = Rows.Count == 0;
        Status = "";
    }

    private bool CanSuggest => CanSend && ModSuggestionLink.Parse(Link) is not null && ModSuggestionLink.CleanName(Name) is not null;

    [RelayCommand(CanExecute = nameof(CanSuggest))]
    private async Task Suggest()
    {
        Busy = true;
        Status = Loc.T("Sending…");
        var result = await ModSuggestionsClient.SuggestAsync(Http, _endpoint!, ModSuggestionLink.CleanName(Name)!, Link.Trim());
        Busy = false;
        if (!result.Ok || result.Suggestion is not { } s) { Status = Loc.F("Not sent: {0}.", result.Message); return; }
        Upsert(s);
        Status = result.Existed
            ? Loc.F("{0} was already suggested, so it got your vote.", s.Name)
            : Loc.F("Thanks! {0} is on the list with your vote.", s.Name);
        Link = "";
        Name = "";
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task ToggleVote(SuggestionRow? row)
    {
        if (row is null) return;
        Busy = true;
        var result = await ModSuggestionsClient.VoteAsync(Http, _endpoint!, row.Id, vote: !row.Voted);
        Busy = false;
        if (!result.Ok || result.Suggestion is not { } s) { Status = Loc.F("Vote not counted: {0}.", result.Message); return; }
        Upsert(s);
        Status = "";
    }

    /// <summary>Puts the suggestion in the list with its new count, keeping most votes first.</summary>
    private void Upsert(ModSuggestion s)
    {
        if (Rows.FirstOrDefault(r => r.Id == s.Id) is { } old) Rows.Remove(old);
        var row = new SuggestionRow(s);
        int at = 0;
        while (at < Rows.Count && (Rows[at].Votes > row.Votes || (Rows[at].Votes == row.Votes && Rows[at].Id < row.Id))) at++;
        Rows.Insert(at, row);
        IsEmpty = false;
    }

    /// <summary>The commissions board, where donations fund the patches these votes ask for.</summary>
    public string BoardUrl => CommissionsBoard.Url;

    [RelayCommand]
    private static void OpenBoard() => Browse(CommissionsBoard.Url);

    /// <summary>"Donate toward it": the board at this mod, so its card comes first or the request form is filled in.</summary>
    [RelayCommand]
    private static void OpenOnBoard(SuggestionRow? row)
    {
        if (row is not null) Browse(CommissionsBoard.ForMod(row.Name, row.Url));
    }

    private static void Browse(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception) { /* no browser: nothing useful to do */ }
    }

    [RelayCommand]
    private static void Open(SuggestionRow? row)
    {
        // Only the two sites a suggestion can be on, rebuilt from the id, so a bad reply can't open anything else.
        if (row is null || ModSuggestionLink.Parse(row.Url) is not { } link) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link.Url) { UseShellExecute = true }); }
        catch (Exception) { /* no browser: nothing useful to do */ }
    }
}

public sealed class SuggestionRow(ModSuggestion s)
{
    public long Id => s.Id;
    public string Name => s.Name;
    public string Url => s.Url;
    public int Votes => s.Votes;
    public bool Voted => s.Voted;
    public string Site => s.Site == "steam" ? Loc.T("Steam Workshop") : Loc.T("Nexus Mods");
    public string VoteLabel => s.Voted ? Loc.T("Voted") : Loc.T("Vote");
    public string VoteTip => s.Voted ? Loc.T("Take your vote back") : Loc.T("Vote for this mod");
}
