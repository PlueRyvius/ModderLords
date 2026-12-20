using ModderLords.Coop.Launch;
using ModderLords.Core.Perf;

namespace ModderLords.Core.Tests;

/// <summary>The Host tab's other parts reach the server only through <see cref="ServerHostRelay"/> and <see cref="IServerHost"/>.</summary>
public class ServerHostRelayTests
{
    private sealed class FakeServerHost : IServerHost
    {
        private readonly TaskCompletionSource<int> _exit = new();
        public List<string> Sent { get; } = [];
        public event Action<EngineLine>? LineReceived;
        public event Action<ResourceSample>? SampleReady;
        public Task StartAsync(LaunchPlan plan) { IsRunning = true; StartedAt = DateTimeOffset.Now; return Task.CompletedTask; }
        public DateTimeOffset StartedAt { get; private set; }
        public int? ProcessId => null;
        public Task<int> Exited => _exit.Task;
        public bool IsRunning { get; private set; }
        public Task SendCommandAsync(string command) { Sent.Add(command); return Task.CompletedTask; }
        public Task<int> StopAsync(TimeSpan graceful) { Exit(0); return Exited; }
        public void Print(string text) => LineReceived?.Invoke(new EngineLine(DateTimeOffset.Now, OutputStream.Stdout, text));
        public void Sample(double cpu) => SampleReady?.Invoke(new ResourceSample(DateTimeOffset.Now, cpu, 1));
        public void Exit(int code) { IsRunning = false; _exit.TrySetResult(code); }
        public void Dispose() { }
    }

    [Fact]
    public void Lines_from_the_attached_server_reach_every_observer()
    {
        var relay = new ServerHostRelay();
        var host = new FakeServerHost();
        var first = new List<string>();
        var second = new List<string>();
        relay.LineObserved += first.Add;
        relay.LineObserved += second.Add;

        host.Print("before attach");
        relay.Attach(host);
        host.Print("SERVING");
        relay.Detach();
        host.Print("after detach");

        Assert.Equal(["SERVING"], first);
        Assert.Equal(["SERVING"], second);
    }

    [Fact]
    public async Task Commands_go_to_the_current_server_and_are_refused_without_one()
    {
        var relay = new ServerHostRelay();
        await Assert.ThrowsAsync<InvalidOperationException>(() => relay.SendCommandAsync("stop"));

        var old = new FakeServerHost();
        var current = new FakeServerHost();
        relay.Attach(old);
        relay.Attach(current);   // a restart: the new server replaces the old
        await relay.SendCommandAsync("modderlords.time play");
        old.Print("stale");

        Assert.Empty(old.Sent);
        Assert.Equal(["modderlords.time play"], current.Sent);
    }

    [Fact]
    public async Task Exit_is_reported_with_its_code()
    {
        var relay = new ServerHostRelay();
        var host = new FakeServerHost();
        var codes = new List<int>();
        relay.Exited += codes.Add;
        relay.Attach(host);
        await host.StartAsync(null!);   // the fake never reads the plan

        var code = await host.StopAsync(TimeSpan.FromSeconds(1));
        relay.ReportExit(code);

        Assert.False(host.IsRunning);
        Assert.Equal([0], codes);
    }

    [Fact]
    public void Samples_come_from_the_host()
    {
        IServerHost host = new FakeServerHost();
        var seen = new List<double>();
        host.SampleReady += s => seen.Add(s.CpuPercent);
        ((FakeServerHost)host).Sample(12.5);
        Assert.Equal([12.5], seen);
    }
}
