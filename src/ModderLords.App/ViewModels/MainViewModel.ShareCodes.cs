using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModderLords.App.Localization;
using ModderLords.Core.Export;
using ModderLords.Core.Logs;

namespace ModderLords.App.ViewModels;

/// <summary>
/// Share codes (Share tab): Get share code sends the list Export would write to ModderLords' worker and shows a short
/// code; Open a code fetches a list by its code and goes on as Import does. See <see cref="SharedListClient"/>.
/// </summary>
public partial class MainViewModel
{
    /// <summary>The code the last Get share code gave, shown with a Copy button; null until then.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShareCode))]
    private string? _shareCode;

    public bool HasShareCode => ShareCode is not null;

    /// <summary>What the user typed into Open a code.</summary>
    [ObservableProperty] private string _codeToOpen = "";

    /// <summary>The HTTP client share codes use. A test seam.</summary>
    public Func<HttpClient> ShareCodeHttp { get; set; } = () => new HttpClient { Timeout = SharedListClient.Timeout + TimeSpan.FromSeconds(5) };

    [RelayCommand]
    private async Task GetShareCode()
    {
        if (SharedListClient.Endpoint is not { } endpoint)
        {
            Status = Loc.F("Share codes are turned off on this PC ({0}).", SharedListClient.EndpointVariable);
            return;
        }
        if (CurrentExport() is not { } list)
        {
            Status = Loc.T("There is no mod list to share yet; wait for the mods to be read.");
            return;
        }
        Status = Loc.T("Getting a share code…");
        using var http = ShareCodeHttp();
        var result = await SharedListClient.ShareAsync(http, endpoint, list);
        if (!result.Ok)
        {
            Status = Loc.F("Could not get a share code: {0}", result.Message);
            return;
        }
        ShareCode = result.Code;
        var address = result.AddressLeftOut ? null : list.ServerAddress;
        Log(LogCategory.Tool, $"[ModderLords] shared the mod list as {result.Code} ({list.Mods.Count} mods)"
            + (address is null ? "" : $" with the server address {address}")
            + (result.AddressLeftOut ? "; the share server does not take a server address yet, so it was left out" : ""));
        Status = Loc.F("Share code {0}. Players type it into Open a code. It lasts until 90 days after it was last used.", result.Code!)
            + (address is null ? "" : Loc.F(" It also tells them to join {0} with Direct IP.", address));
    }

    [RelayCommand]
    private void CopyShareCode()
    {
        if (ShareCode is null) return;
        try { Clipboard.SetText(ShareCode); Status = Loc.F("Copied {0}", ShareCode); }
        catch (System.Runtime.InteropServices.ExternalException) { Status = Loc.T("The clipboard is busy; try again."); }
    }

    [RelayCommand]
    private async Task OpenShareCode()
    {
        if (SharedListClient.NormalizeCode(CodeToOpen) is not { } code)
        {
            Status = Loc.T("That is not a share code. They look like ML-7KQ2XD.");
            return;
        }
        if (SharedListClient.Endpoint is not { } endpoint)
        {
            Status = Loc.F("Share codes are turned off on this PC ({0}).", SharedListClient.EndpointVariable);
            return;
        }
        Status = Loc.F("Opening {0}…", code);
        using var http = ShareCodeHttp();
        var result = await SharedListClient.GetAsync(http, endpoint, code);
        if (!result.Ok || result.List is null)
        {
            Status = Loc.F("Could not open {0}: {1}", code, result.Message);
            return;
        }
        CodeToOpen = "";
        ImportListFrom(result.List, Loc.F("share code {0}", code));
    }
}
