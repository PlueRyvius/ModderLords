using System.Text.RegularExpressions;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>
/// Coop's message broker holds each subscriber by a weak reference to its target object and drops one whose target is
/// gone. A static method has no target, so a static handler is dropped at its first message and never runs: the away
/// summary, gold-gift notices, announcements, revive and parent changes all hit this. A method that takes a
/// MessagePayload exists only to be subscribed, so none in the compat module may be static. Checked on the source,
/// since this project does not load Coop's assemblies.
/// </summary>
public sealed class CoopSubscriberTests
{
    private static readonly Regex Handler = new(@"\b(?<static>static\s+)?(?:async\s+)?void\s+(?<name>\w+)\s*\(\s*MessagePayload<", RegexOptions.Compiled);

    [Fact]
    public void No_message_handler_in_the_compat_module_is_static()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ModderLords.slnx"))) dir = dir.Parent;
        Assert.True(dir is not null, "could not find the repository root from " + AppContext.BaseDirectory);
        var source = Path.Combine(dir!.FullName, "src", "ModderLords.CompatSync.Coop");

        var handlers = new List<string>();
        var statics = new List<string>();
        foreach (var file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;
            foreach (Match m in Handler.Matches(File.ReadAllText(file)))
            {
                var name = Path.GetFileName(file) + ": " + m.Groups["name"].Value;
                handlers.Add(name);
                if (m.Groups["static"].Success) statics.Add(name);
            }
        }

        Assert.Contains("GiveGold.cs: HandleNotice", handlers);
        Assert.Contains("AwaySummaryHandlers.cs: HandleSummary", handlers);
        Assert.Empty(statics);
    }

    /// <summary>
    /// Coop builds a handler only on the side its namespace names (Coop.Core.Server.* or Coop.Core.Client.*). The gold
    /// gift's server handler sat in the client namespace, so it was never built on the server.
    /// </summary>
    [Fact]
    public void Each_handler_is_in_its_sides_namespace()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ModderLords.slnx"))) dir = dir.Parent;
        Assert.True(dir is not null, "could not find the repository root from " + AppContext.BaseDirectory);
        var source = Path.Combine(dir!.FullName, "src", "ModderLords.CompatSync.Coop");
        var token = new Regex(@"^\s*namespace\s+(?<ns>[\w.]+)|\bclass\s+(?<cls>\w+(?:Server|Client)Handler)\b", RegexOptions.Multiline);

        var wrong = new List<string>();
        var seen = 0;
        foreach (var file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;
            var ns = "";
            foreach (Match m in token.Matches(File.ReadAllText(file)))
            {
                if (m.Groups["ns"].Success) { ns = m.Groups["ns"].Value; continue; }
                var cls = m.Groups["cls"].Value;
                seen++;
                var side = cls.EndsWith("ServerHandler", StringComparison.Ordinal) ? "Coop.Core.Server." : "Coop.Core.Client.";
                if (!ns.StartsWith(side, StringComparison.Ordinal)) wrong.Add($"{Path.GetFileName(file)}: {cls} is in {ns}");
            }
        }

        Assert.True(seen > 10, $"found only {seen} handlers");
        Assert.Empty(wrong);
    }
}
