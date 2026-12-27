namespace ModderLords.Core.Support;

/// <summary>The app's decision record is the app's; the shared code writes to it, and here that goes nowhere.</summary>
internal static class DecisionRecord
{
    public static void Allowed(string key, bool allowed, string reason, params (string, object?)[] inputs) { }
}
