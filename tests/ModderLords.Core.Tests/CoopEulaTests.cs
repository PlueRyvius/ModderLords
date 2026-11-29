using ModderLords.Coop.Launch;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>
/// Coop's server terms (<see cref="CoopEula"/>): the host is shown Coop's own documents, never asked to accept terms
/// that cannot be read, and only a launch they accepted carries Coop's acceptance switch.
/// </summary>
public class CoopEulaTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-eula-" + Guid.NewGuid().ToString("N"));

    public CoopEulaTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void Coops_refusal_line_is_recognised() =>
        Assert.True(CoopEula.IsRefusalLine("[DedicatedServer] EULA acceptance required; server will not start (exit 6)."));

    [Fact]
    public void An_ordinary_line_is_not_a_refusal() =>
        Assert.False(CoopEula.IsRefusalLine("[DedicatedServer] pulse: players=0"));

    [Fact]
    public void Both_documents_are_read_in_full_and_in_order()
    {
        var eula = "# EULA\n" + string.Concat(Enumerable.Repeat("A long clause.\n", 500));
        File.WriteAllText(Path.Combine(_root, "EULA.md"), eula);
        File.WriteAllText(Path.Combine(_root, "LICENSE.txt"), "License text");

        var documents = CoopEula.ReadTerms(_root);

        Assert.NotNull(documents);
        Assert.Equal(["EULA.md", "LICENSE.txt"], documents!.Select(d => d.Name));
        Assert.Equal(eula, documents[0].Text);
    }

    [Theory]
    [InlineData("EULA.md")]
    [InlineData("LICENSE.txt")]
    public void Terms_that_cannot_all_be_read_are_never_offered(string missing)
    {
        foreach (var name in CoopEula.DocumentNames.Where(n => n != missing))
            File.WriteAllText(Path.Combine(_root, name), "text");

        Assert.Null(CoopEula.ReadTerms(_root));
    }

    [Fact]
    public void An_empty_document_is_not_offered()
    {
        File.WriteAllText(Path.Combine(_root, "EULA.md"), "  ");
        File.WriteAllText(Path.Combine(_root, "LICENSE.txt"), "text");

        Assert.Null(CoopEula.ReadTerms(_root));
    }

    [Fact]
    public void Only_an_accepted_launch_carries_Coops_switch_and_keeps_its_other_settings()
    {
        var plan = new LaunchPlan { Paths = ServerPaths.Create(_root), ModuleIds = ["Native"] }.WithEnvironment("MODDERLORDS_X", "1");

        Assert.False(plan.Environment().ContainsKey(CoopEula.AcceptVariable));
        var accepted = plan.WithEnvironment(CoopEula.AcceptVariable, "true").Environment();
        Assert.Equal("true", accepted[CoopEula.AcceptVariable]);
        Assert.Equal("1", accepted["MODDERLORDS_X"]);
    }
}
