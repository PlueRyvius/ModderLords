namespace ModderLords.Coop.Launch;

/// <summary>
/// Coop's dedicated server will not start until its host accepts Coop's terms (its <c>EULA.md</c> and <c>LICENSE.txt</c>).
/// It asks on the console, and a server ModderLords starts has no console to ask on, so the server stops with exit
/// code 6 instead. The Host tab then shows the host both documents in full; only once they have read to the end of
/// each and said they agree is the next launch started with <see cref="AcceptVariable"/>, Coop's own switch, so Coop
/// records the acceptance itself. ModderLords never accepts for anyone, and never writes Coop's acceptance file.
/// </summary>
public static class CoopEula
{
    /// <summary>Coop's switch for accepting its terms on a server started without a console.</summary>
    public const string AcceptVariable = "DS_ACCEPT_EULA";

    /// <summary>The exit code Coop's server uses when its terms have not been accepted.</summary>
    public const int ExitCode = 6;

    /// <summary>The documents to show, in this order, as the server package ships them.</summary>
    public static readonly string[] DocumentNames = ["EULA.md", "LICENSE.txt"];

    /// <summary>True for the line Coop's server writes when it stops because its terms have not been accepted.</summary>
    public static bool IsRefusalLine(string line) =>
        line.Contains("EULA acceptance required", StringComparison.OrdinalIgnoreCase);

    public sealed record Document(string Name, string Path, string Text);

    /// <summary>
    /// Both documents from the server package at <paramref name="dedicatedServerRoot"/>, or null when either is
    /// missing or cannot be read: a host must never be asked to accept terms they cannot see.
    /// </summary>
    public static IReadOnlyList<Document>? ReadTerms(string dedicatedServerRoot)
    {
        var documents = new List<Document>();
        foreach (var name in DocumentNames)
        {
            var path = System.IO.Path.Combine(dedicatedServerRoot, name);
            try
            {
                var text = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(text)) return null;
                documents.Add(new Document(name, path, text));
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
        return documents;
    }

    /// <summary><paramref name="prepared"/> started with Coop's acceptance switch, world creation included.</summary>
    public static LaunchSession.Prepared Accepting(LaunchSession.Prepared prepared) =>
        prepared with { Plan = prepared.Plan.WithEnvironment(AcceptVariable, "true") };
}
