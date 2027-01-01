using ModderLords.CompatSync.Coop.Fourberie;

namespace ModderLords.Core.Tests;

public sealed class FourberieSnapshotTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly DateTime Start = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ReadersSeeTheOldValueUntilTheNewOneIsComplete()
    {
        FbSnapshot<List<int>> snapshot = null!;
        var old = new List<int> { 1 };
        List<int>? seen = null;
        snapshot = new FbSnapshot<List<int>>(old, () =>
        {
            var next = new List<int> { 2 };
            var reader = new Thread(() => seen = snapshot.Now);   // another thread, half way through a build
            reader.Start();
            reader.Join();
            next.Add(3);
            return next;
        });
        snapshot.Refresh(Start, Second);
        Assert.Same(old, seen);
        Assert.Equal(new[] { 1 }, old);
        Assert.Equal(new[] { 2, 3 }, snapshot.Now);
    }

    [Fact]
    public void RebuildsAtMostOncePerAgeAndAFailedBuildKeepsTheLastValue()
    {
        var builds = 0;
        var snapshot = new FbSnapshot<string>("empty", () => ++builds == 2 ? throw new InvalidOperationException() : "build " + builds);
        snapshot.Refresh(Start, Second);
        snapshot.Refresh(Start.AddMilliseconds(900), Second);
        Assert.Equal((1, "build 1"), (builds, snapshot.Now));
        Assert.Throws<InvalidOperationException>(() => snapshot.Refresh(Start.AddSeconds(1), Second));
        Assert.Equal("build 1", snapshot.Now);
        snapshot.Refresh(Start.AddSeconds(2), Second);
        Assert.Equal("build 3", snapshot.Now);
    }

    [Fact]
    public void FollowersAreACopyOfEveryPlayersList()
    {
        var alice = new List<string> { "looters_1" };
        var bob = new List<string?> { "looters_2", null };
        var followers = FbFollowerRules.Copy<string>(new object?[] { alice, null, bob });
        alice.Clear();   // the book goes on changing; the copy does not
        Assert.Equal(new[] { "looters_1", "looters_2" }, followers.OrderBy(f => f, StringComparer.Ordinal));
    }

    [Fact]
    public void HordeCallAddsSpeedOnLandOnly()
    {
        Assert.Equal(2f, FbFollowerRules.SpeedBonus(atSea: false));
        Assert.Equal(0f, FbFollowerRules.SpeedBonus(atSea: true));
    }
}
