namespace ModderLords.Core.ThankYou;

/// <summary>
/// The commissions board (<c>worker/commissions</c>): the public page where players ask for a mod to be made to work in
/// Coop and donate toward its patch. The app only links to it: the bottom bar, a flag on Mods tab rows that do not work
/// in Coop yet, and each suggestion on the Thank you tab.
/// </summary>
public static class CommissionsBoard
{
    public const string Url = "https://modderlords-commissions.modderlords.workers.dev/";

    /// <summary>
    /// The board opened at one mod: <c>?mod=NAME&amp;link=PAGE</c>. If the mod is on the board its card comes first,
    /// otherwise the request form is filled in. Only a Nexus Mods or Steam Workshop page is ever sent as the link, in
    /// its plain form, so nothing from this PC (a folder, a private link) goes into the address.
    /// </summary>
    public static string ForMod(string? name, string? link)
    {
        var parts = new List<string>();
        if (ModSuggestionLink.CleanName(name) is { } n) parts.Add("mod=" + Uri.EscapeDataString(n));
        if (ModSuggestionLink.Parse(link) is { } l) parts.Add("link=" + Uri.EscapeDataString(l.Url));
        return parts.Count == 0 ? Url : Url + "?" + string.Join("&", parts);
    }
}
