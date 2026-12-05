using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ModderLords.App.Localization;

namespace ModderLords.App.Help;

/// <summary>The Help window's state: the search box, the list it gives, and the article being read.</summary>
public sealed partial class HelpViewModel : ObservableObject
{
    public HelpLibrary Library { get; }

    public HelpViewModel(HelpLibrary library)
    {
        Library = library;
        Requery();
    }

    public ObservableCollection<HelpResult> Results { get; } = [];

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private HelpResult? _selected;

    /// <summary>The search words, for highlighting.</summary>
    public string[] Terms { get; private set; } = [];

    public bool IsSearching => Terms.Length > 0;
    public bool NothingFound => IsSearching && Results.Count == 0;

    public string CountText => IsSearching
        ? Loc.F("{0} of {1} topics", Results.Count, Library.Articles.Count)
        : Loc.F("{0} topics", Library.Articles.Count);

    partial void OnQueryChanged(string value) => Requery();

    private void Requery()
    {
        var keep = Selected?.Article;
        Terms = HelpLibrary.Terms(Query);
        Results.Clear();
        foreach (var r in Library.Search(Query)) Results.Add(r);
        // While searching, the best match is shown at once; with the box cleared, the article being read stays.
        Selected = IsSearching
            ? Results.FirstOrDefault()
            : Results.FirstOrDefault(r => r.Article == keep) ?? Results.FirstOrDefault();
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(NothingFound));
        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>Shows an article: from the list if it is in it, else clears the search so it is.</summary>
    public void Show(HelpArticle article)
    {
        var row = Results.FirstOrDefault(r => r.Article == article);
        if (row is null)
        {
            Query = "";
            row = Results.FirstOrDefault(r => r.Article == article);
        }
        Selected = row;
    }
}
