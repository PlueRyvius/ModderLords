using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace ModderLords.Core.Support;

/// <summary>Best-effort redaction for human-readable support material. Structured configuration is also projected
/// into secret-free DTOs before reaching this pass; the regexes are the second line of defence for arbitrary logs.</summary>
public sealed class SupportRedactor
{
    private static readonly Regex SecretAssignment = new(
        @"(?ix)(?<key>password|passwd|pwd|token|secret|credential|api[_-]?key|access[_-]?key|authorization|cookie|webhook)(?<separator>\s*[\""']?\s*[:=]\s*[\""']?)(?<value>[^\s,;}\""']+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex WebhookUrl = new(@"(?i)https?://[^\s/]+/api/webhooks/[^\s\""']+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex AuthorizationHeader = new(@"(?im)(?<key>authorization\s*[:=]\s*)(?:bearer\s+)?[^\r\n,;}]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SteamId = new(@"\b7656119\d{10}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    // A version number has the same shape as an address: v2.0.0.16, e1.8.0.0, Version=1.0.0.0. A number joined to a
    // letter, or straight after the word version, is left alone so a report still says which release someone has.
    private static readonly Regex Ipv4 = new(@"(?<![\w.])(?<!(?i:version)[\s=:]{1,3})(?:25[0-5]|2[0-4]\d|1?\d?\d)(?:\.(?:25[0-5]|2[0-4]\d|1?\d?\d)){3}(?![\d.])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    // At least three colon-separated groups, so ordinary log timestamps such as 12:34:56 survive.
    private static readonly Regex ColonAddress = new(@"(?i)(?<![\w:])[0-9a-f:]{3,}(?![\w:])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    // The second line of every game log: "Computer: NAME User: NAME". Exact-value replacement skips names shorter
    // than four characters, so a PC called ARC with a user called A went out in full. The line's shape is fixed.
    private static readonly Regex EngineIdentity = new(@"(?m)(?<a>\bComputer:[ \t]*)(?<pc>[^\r\n]*?)(?<b>[ \t]+User:[ \t]*)(?<user>[^\r\n]*)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly IReadOnlyList<KeyValuePair<string, string>> _paths;
    private readonly IReadOnlyList<string> _secrets;

    public SupportRedactor(IReadOnlyDictionary<string, string> pathTokens, IReadOnlyList<string> knownSecrets)
    {
        _paths = pathTokens.Where(kv => !string.IsNullOrWhiteSpace(kv.Key))
            .OrderByDescending(kv => kv.Key.Length).ToList();
        // Replacing a one-character password as plain text would corrupt almost every word in the bundle. Short
        // values are still removed by the structured projection and key/value regex; exact-value replacement is
        // reserved for strings distinctive enough to match safely.
        _secrets = knownSecrets.Where(s => !string.IsNullOrWhiteSpace(s) && s.Length >= 4)
            .Distinct(StringComparer.Ordinal).OrderByDescending(s => s.Length).ToList();
    }

    /// <summary>
    /// Takes out passwords, keys and webhook addresses only: <paramref name="known"/> values as they are, and anything
    /// written as "password: x" or the like. Names, Steam ids and addresses stay. For a Live Server's own logs, whose
    /// players were told they are kept (docs/LIVE-SERVERS.md); everything a player or an ordinary host sends goes
    /// through <see cref="Redact"/>.
    /// </summary>
    public static string RedactSecrets(string text, IEnumerable<string> known)
    {
        foreach (var secret in known) if (secret.Length >= 4) text = text.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
        return SecretPatterns(text);
    }

    private static string SecretPatterns(string text)
    {
        text = WebhookUrl.Replace(text, "[REDACTED-WEBHOOK]");
        text = AuthorizationHeader.Replace(text, m => m.Groups["key"].Value + "[REDACTED]");
        return SecretAssignment.Replace(text, m => m.Groups["key"].Value + m.Groups["separator"].Value + "[REDACTED]");
    }

    public string Redact(string text)
    {
        foreach (var secret in _secrets) text = text.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
        foreach (var pair in _paths)
        {
            var path = pair.Key.TrimEnd('\\', '/');
            text = text.Replace(path, pair.Value, StringComparison.OrdinalIgnoreCase);
            // JSON string escaping doubles Windows separators; structured diagnostics pass through this redactor
            // after serialization as an additional defence.
            text = text.Replace(path.Replace("\\", "\\\\"), pair.Value, StringComparison.OrdinalIgnoreCase);
        }
        text = EngineIdentity.Replace(text, m => m.Groups["a"].Value + "[REDACTED]" + m.Groups["b"].Value + "[REDACTED]");
        text = SecretPatterns(text);
        text = SteamId.Replace(text, "[REDACTED-STEAM-ID]");
        text = Ipv4.Replace(text, "[REDACTED-IP]");
        text = ColonAddress.Replace(text, m =>
            IPAddress.TryParse(m.Value, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6
                ? "[REDACTED-IP]"
                : m.Value);
        return text;
    }
}
