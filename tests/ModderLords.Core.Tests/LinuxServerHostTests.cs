using System.Threading.Channels;
using ModderLords.Coop.Launch;
using ModderLords.Remote;

namespace ModderLords.Core.Tests;

/// <summary><see cref="LinuxServerHost"/> against a fake box: the Host tab's view of a server on Linux.</summary>
public class LinuxServerHostTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    /// <summary>A box with one unit. The test feeds log lines; a run ends with <see cref="Exit"/>.</summary>
    private sealed class FakeBox : IRemoteServerControl
    {
        public readonly object Gate = new();
        public bool Active;
        public int Pid = 4242;
        public int? Code;
        public readonly List<string> Log = [];
        public readonly List<string> Sent = [];
        public readonly List<int> TailSkips = [];
        public int Starts;
        public bool FailNextTail;
        public long CpuTicks;
        private Channel<bool> _wake = Channel.CreateUnbounded<bool>();

        public void Print(params string[] lines) { lock (Gate) Log.AddRange(lines); _wake.Writer.TryWrite(true); }
        public void Exit(int code) { lock (Gate) { Active = false; Code = code; } _wake.Writer.TryWrite(true); }
        public void DropConnection() { FailNextTail = true; _wake.Writer.TryWrite(true); }

        public volatile bool Unreachable;
        public bool IsActive() { if (Unreachable) throw new IOException("no route to host"); lock (Gate) return Active; }
        public void Start() { lock (Gate) { Active = true; Starts++; Code = null; } }
        public Func<FakeBox, Task>? StopHook;
        public Task StopAsync(TimeSpan graceful) { if (StopHook is { } hook) return hook(this); Print("stopping"); Exit(0); return Task.CompletedTask; }
        public bool Send(string command) { lock (Gate) { if (!Active) return false; Sent.Add(command); return true; } }
        public int? MainPid() { lock (Gate) return Active ? Pid : null; }
        public int? ExitCode() { lock (Gate) return Code; }
        public RemoteProcessSample? Sample(int pid) => new(TimeSpan.FromSeconds(Interlocked.Add(ref CpuTicks, 1)), 512L * 1024 * 1024);
        public int ProcessorCount() => 4;

        public async Task TailAsync(int pid, int skipLines, Action<string> line, CancellationToken cancel)
        {
            lock (Gate) TailSkips.Add(skipLines);
            var next = skipLines;
            while (true)
            {
                string[] fresh;
                bool done;
                lock (Gate)
                {
                    fresh = Log.Skip(next).ToArray();
                    done = !Active;
                }
                foreach (var l in fresh) line(l);
                next += fresh.Length;
                if (done) return;
                if (FailNextTail) { FailNextTail = false; throw new IOException("connection reset"); }
                await _wake.Reader.ReadAsync(cancel);
            }
        }

        public void Dispose() { }
    }

    private static LaunchPlan Plan() => new() { Paths = ServerPaths.Create(Path.GetTempPath()), ModuleIds = ["Native"] };

    private static LinuxServerHost Host(FakeBox box) =>
        new(box, sampleInterval: TimeSpan.FromMilliseconds(20), retryDelay: TimeSpan.FromMilliseconds(10));

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("condition not met");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Leaving_ends_the_wait_and_sends_the_machine_nothing()
    {
        var box = new FakeBox { Active = true };
        var stops = 0;
        box.StopHook = _ => { stops++; return Task.CompletedTask; };
        var host = Host(box);
        var lines = 0;
        host.LineReceived += _ => Interlocked.Increment(ref lines);
        Assert.True(await host.AttachAsync());
        box.Print("one");
        await Until(() => lines == 1);

        host.Leave();
        host.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Exited.WaitAsync(Wait));
        Assert.False(host.IsRunning);
        Assert.True(box.Active);
        Assert.Equal(0, stops);
        Assert.Empty(box.Sent);

        // The next one picks the same run up from its start.
        using var again = Host(box);
        var text = new List<string>();
        again.LineReceived += l => { lock (text) text.Add(l.Text); };
        Assert.True(await again.AttachAsync());
        await Until(() => { lock (text) return text.Contains("one"); });
        Assert.Equal(0, box.Starts);
    }

    [Fact]
    public async Task Says_when_the_machine_cannot_be_reached_and_when_it_is_back()
    {
        var box = new FakeBox { Active = true };
        using var host = Host(box);
        var said = new List<bool>();
        host.ConnectionChanged += c => { lock (said) said.Add(c); };
        Assert.True(await host.AttachAsync());
        box.Unreachable = true;
        box.DropConnection();
        await Until(() => { lock (said) return said.Count == 1; });
        await Task.Delay(50);
        box.Unreachable = false;
        await Until(() => { lock (said) return said.Count == 2; });
        Assert.Equal([false, true], said);
        Assert.True(host.IsRunning);
    }

    [Fact]
    public async Task Lines_from_the_log_reach_listeners_and_the_exit_code_is_reported()
    {
        var box = new FakeBox();
        using var host = Host(box);
        var lines = new List<string>();
        host.LineReceived += l => { lock (lines) lines.Add(l.Text); };

        await host.StartAsync(Plan());
        Assert.True(host.IsRunning);
        Assert.Equal(4242, host.ProcessId);
        box.Print("loading", "SERVING - coop server up");
        await Until(() => { lock (lines) return lines.Count == 2; });

        box.Exit(11);
        Assert.Equal(11, await host.Exited.WaitAsync(Wait));
        Assert.False(host.IsRunning);
        Assert.Equal(["loading", "SERVING - coop server up"], lines);
    }

    [Fact]
    public async Task A_dropped_log_connection_resumes_after_the_last_line()
    {
        var box = new FakeBox();
        using var host = Host(box);
        var lines = new List<string>();
        host.LineReceived += l => { lock (lines) lines.Add(l.Text); };
        await host.StartAsync(Plan());

        box.Print("one", "two");
        await Until(() => { lock (lines) return lines.Count >= 2; });
        box.DropConnection();
        await Until(() => { lock (box.Gate) return box.TailSkips.Count == 2; });
        box.Print("three");
        await Until(() => { lock (lines) return lines.Contains("three"); });

        Assert.Equal([0, 2], box.TailSkips);
        lock (lines) Assert.Equal(["one", "two", "three"], lines.Where(l => !l.StartsWith("[ModderLords]")));
        Assert.Contains(lines, l => l.StartsWith("[ModderLords] lost the connection"));
        box.Exit(0);
        await host.Exited.WaitAsync(Wait);
    }

    [Fact]
    public async Task A_stop_still_waiting_on_the_unit_when_the_host_is_closed_ends_with_the_exit_code()
    {
        var box = new FakeBox();
        var host = Host(box);
        await host.StartAsync(Plan());
        // As the app does: the process exits, the app closes the host, and the stop's next look at the unit fails.
        box.StopHook = async b =>
        {
            b.Exit(0);
            await host.Exited.WaitAsync(Wait);
            host.Dispose();
            throw new ObjectDisposedException("Renci.SshNet.SshClient");
        };
        Assert.Equal(0, await host.StopAsync(TimeSpan.FromSeconds(1)).WaitAsync(Wait));
    }

    [Fact]
    public async Task Commands_go_to_the_console_and_are_refused_once_it_has_stopped()
    {
        var box = new FakeBox();
        using var host = Host(box);
        await host.StartAsync(Plan());
        await host.SendCommandAsync("modderlords.time play");
        Assert.Equal(["modderlords.time play"], box.Sent);

        Assert.Equal(0, await host.StopAsync(TimeSpan.FromSeconds(1)).WaitAsync(Wait));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.SendCommandAsync("stop"));
    }

    [Fact]
    public async Task Start_refuses_a_server_that_is_already_running_and_attach_picks_it_up()
    {
        var box = new FakeBox { Active = true };
        box.Print("SERVING - coop server up");
        using (var starting = Host(box))
            await Assert.ThrowsAsync<InvalidOperationException>(() => starting.StartAsync(Plan()));
        Assert.Equal(0, box.Starts);

        using var attached = Host(box);
        var lines = new List<string>();
        attached.LineReceived += l => { lock (lines) lines.Add(l.Text); };
        Assert.True(await attached.AttachAsync());
        await Until(() => { lock (lines) return lines.Count == 1; });   // this run's log from its first line
        Assert.True(attached.IsRunning);
        box.Exit(0);
        await attached.Exited.WaitAsync(Wait);

        using var nothing = Host(new FakeBox());
        Assert.False(await nothing.AttachAsync());
        Assert.False(nothing.IsRunning);
    }

    [Fact]
    public async Task Lines_read_before_anyone_listens_go_to_the_first_listener_in_order()
    {
        var box = new FakeBox { Active = true };
        box.Print("one", "two", "SERVING - coop server up");
        using var host = Host(box);
        Assert.True(await host.AttachAsync());
        await Until(() => { lock (box.Gate) return box.TailSkips.Count == 1; });
        await Task.Delay(100);   // the replay has been read, and no one listens yet

        var first = new List<string>();
        host.LineReceived += l => { lock (first) first.Add(l.Text); };
        var second = new List<string>();
        host.LineReceived += l => { lock (second) second.Add(l.Text); };
        box.Print("four");
        await Until(() => { lock (first) return first.Count == 4; });

        Assert.Equal(["one", "two", "SERVING - coop server up", "four"], first);
        await Until(() => { lock (second) return second.Count == 1; });
        Assert.Equal(["four"], second);
        box.Exit(0);
        await host.Exited.WaitAsync(Wait);
    }

    [Fact]
    public async Task The_prepare_step_runs_with_the_plan_before_the_unit_starts()
    {
        var box = new FakeBox();
        LaunchPlan? seen = null;
        var startsWhenPrepared = -1;
        using var host = new LinuxServerHost(box, (plan, _) => { seen = plan; startsWhenPrepared = box.Starts; return Task.CompletedTask; });
        var plan = Plan();
        await host.StartAsync(plan);
        Assert.Same(plan, seen);
        Assert.Equal(0, startsWhenPrepared);
        Assert.Equal(1, box.Starts);
        box.Exit(0);
        await host.Exited.WaitAsync(Wait);
    }

    [Fact]
    public async Task Samples_turn_cpu_time_into_a_share_of_the_machine()
    {
        var box = new FakeBox();
        using var host = Host(box);
        var samples = new List<ModderLords.Core.Perf.ResourceSample>();
        host.SampleReady += s => { lock (samples) samples.Add(s); };
        await host.StartAsync(Plan());
        await Until(() => { lock (samples) return samples.Count >= 2; });
        lock (samples)
        {
            Assert.All(samples, s => Assert.Equal(512L * 1024 * 1024, s.WorkingSetBytes));
            Assert.All(samples, s => Assert.True(s.CpuPercent > 0));
        }
        box.Exit(0);
        await host.Exited.WaitAsync(Wait);
    }

    [Fact]
    public void Systemd_exit_status_and_proc_counters_are_read()
    {
        Assert.Equal(0, SshServerControl.ParseExitCode("ExecMainCode=1\nExecMainStatus=0\n"));
        Assert.Equal(11, SshServerControl.ParseExitCode("ExecMainCode=1\nExecMainStatus=11\n"));
        Assert.Equal(128 + 9, SshServerControl.ParseExitCode("ExecMainCode=2\nExecMainStatus=9\n"));
        Assert.Null(SshServerControl.ParseExitCode(""));
        Assert.Equal(1234, SshServerControl.ParseMainPid("1234\n"));
        Assert.Null(SshServerControl.ParseMainPid("0\n"));

        // /proc/PID/stat from field 3 on: state ppid pgrp session tty tpgid flags minflt cminflt majflt cmajflt utime stime ...
        var sample = SshServerControl.ParseSample("S 1 2 3 0 -1 4194560 100 0 5 0 250 50 0 0 20 0 30 0\nVmRSS:\t  2048 kB\n", 100);
        Assert.NotNull(sample);
        Assert.Equal(TimeSpan.FromSeconds(3), sample!.Cpu);
        Assert.Equal(2048L * 1024, sample.RssBytes);
        Assert.Null(SshServerControl.ParseSample("", 100));
    }

    [Fact]
    public void The_tail_waits_for_this_runs_log_and_ends_with_the_process()
    {
        var command = SshServerControl.TailCommand(4242, "/var/lib/modderlords/linux-test/server.log", 7);
        Assert.Contains("readlink /proc/4242/fd/1", command);
        Assert.Contains("tail -n +8 -F --pid=4242 '/var/lib/modderlords/linux-test/server.log'", command);
    }
}
