using System.Diagnostics;
using ModderLords.Coop.Launch;
using ModderLords.Core.Launch;
using ModderLords.Core.Profiles;
using ModderLords.Core.Testing;

namespace ModderLords.Coop.Testing;

/// <summary>
/// Several Coop test runs at once on this PC, each a server and its game with a profile of its own (the CLI's
/// <c>test-lanes</c>; docs/INGAME-TEST-HARNESS.md, "Several runs at once"). A lane is the CLI's <c>test</c> again, with
/// <see cref="TestLane.Variable"/> set. This process owns what every game shares: the game's settings files and the
/// hidden intro video.
/// </summary>
public static class TestLanes
{
    /// <summary>Between two lanes' starts, so they do not install the players' module at the same moment.</summary>
    private static readonly TimeSpan Apart = TimeSpan.FromSeconds(10);
    /// <summary>How long a cancelled lane may take to close its game and server before it is ended.</summary>
    private static readonly TimeSpan Closing = TimeSpan.FromSeconds(90);

    /// <summary>Coop's record, in a server's data folder, that its host accepted the terms.</summary>
    private const string AcceptedTerms = "eula.txt";

    /// <param name="cliExe">The CLI to run each lane with.</param>
    /// <returns>0 when every lane passed; else the highest exit code.</returns>
    public static async Task<int> RunAsync(string cliExe, IEnumerable<string> lines, Action<string> say, CancellationToken cancel)
    {
        if (TestLanePlan.Parse(lines, out var lanes) is { } wrong) { say("[lanes] " + wrong); return 2; }
        if (ClientLauncher.AnyClientRunning()) { say("[lanes] Bannerlord is already running; close it first."); return 2; }
        var root = ProfileStore.MainRootDir;
        for (var i = 0; i < lanes.Count; i++)
        {
            var name = TestLanePlan.Value(lanes[i], "--profile")!;
            if (ProfileStore.Load(name) is null) { say($"[lanes] lane {i + 1}: profile not found: {name}"); return 2; }
        }
        var hostDir = Path.Combine(ServerPaths.DefaultCoopDataDir(), "DedicatedServer");
        var missing = MissingTerms(root, lanes.Count);
        if (missing.Count > 0)
        {
            foreach (var line in TermsNote(missing, hostDir)) say("[lanes] " + line);
            return 2;
        }
        for (var i = 0; i < lanes.Count; i++)
        {
            var lane = TestLane.RootUnder(root, i + 1);
            TestLanePlan.Prepare(root, lane, TestLanePlan.Value(lanes[i], "--profile")!);
            var modConfig = Path.Combine(ServerPaths.DefaultCoopDataDir(), "mod-config.json");
            if (File.Exists(modConfig)) File.Copy(modConfig, Path.Combine(CoopData(lane), "mod-config.json"), overwrite: true);
            foreach (var note in TestRunRetention.Prune(Path.Combine(lane, "tests"), DateTimeOffset.Now)) say($"[lanes] lane {i + 1}: {note}");
        }

        var settings = TestRunGameSettings.Apply(TestRunGameSettings.DefaultConfigsDir, out var applied);
        foreach (var note in applied) say("[lanes] " + note);
        var clock = Stopwatch.StartNew();
        try
        {
            var running = lanes.Select((args, i) => Lane(i + 1, args)).ToList();
            var codes = await Task.WhenAll(running);
            say($"[lanes] done in {clock.Elapsed:hh\\:mm\\:ss}: {string.Join(", ", codes.Select((c, i) => $"lane {i + 1} ({TestLanePlan.Value(lanes[i], "--profile")}) {(c == 0 ? "PASS" : $"exit {c}")}"))}");
            return cancel.IsCancellationRequested ? Math.Max(1, codes.Max()) : codes.Max();
        }
        finally
        {
            // A game just closed can still be listed for a moment.
            for (var i = 0; i < 20 && ClientLauncher.AnyClientRunning(); i++) await Task.Delay(500, CancellationToken.None);
            foreach (var note in settings.Restore()) say("[lanes] " + note);
            if (!ClientLauncher.AnyClientRunning()) IntroVideo.RestoreAll();
        }

        async Task<int> Lane(int number, IReadOnlyList<string> args)
        {
            try { await Task.Delay(Apart * (number - 1), cancel); } catch (OperationCanceledException) { return 1; }
            var log = Path.Combine(TestLane.RootUnder(root, number), "lane.log");
            using var writer = TextWriter.Synchronized(new StreamWriter(log) { AutoFlush = true });
            var psi = new ProcessStartInfo(cliExe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("test");
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment[TestLane.Variable] = number.ToString();
            using var process = new Process { StartInfo = psi };
            void Take(string? text)
            {
                if (text is null) return;
                writer.WriteLine($"{DateTime.Now:HH:mm:ss} {text}");
                if (Headline(text)) say($"[lane {number}] {text.Trim()}");
            }
            process.OutputDataReceived += (_, e) => Take(e.Data);
            process.ErrorDataReceived += (_, e) => Take(e.Data);
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            say($"[lanes] lane {number} started: {string.Join(' ', args)} -> {log}");
            try { await process.WaitForExitAsync(cancel); }
            catch (OperationCanceledException)
            {
                // Ctrl+C reaches the lane too, and it closes its game and server itself.
                using var patience = new CancellationTokenSource(Closing);
                try { await process.WaitForExitAsync(patience.Token); }
                catch (OperationCanceledException)
                {
                    say($"[lanes] lane {number} did not close by itself; ending it");
                    try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    await process.WaitForExitAsync(CancellationToken.None);
                }
            }
            say($"[lanes] {clock.Elapsed:hh\\:mm\\:ss} lane {number} {(process.ExitCode == 0 ? "PASS" : $"exit {process.ExitCode}")}");
            return process.ExitCode;
        }
    }

    /// <summary>The lines of a lane's output worth showing beside the others'; all of it is in the lane's log.</summary>
    public static bool Headline(string line) =>
        line.StartsWith("[ModderLords] launch ", StringComparison.Ordinal) || line.StartsWith("  suites:", StringComparison.Ordinal)
        || line.StartsWith("  [FAIL", StringComparison.Ordinal) || line.StartsWith("  [NONE", StringComparison.Ordinal)
        || line.Contains("did not pass", StringComparison.Ordinal);

    private static string CoopData(string laneRoot) => Directory.CreateDirectory(Path.Combine(laneRoot, "CoopData")).FullName;

    /// <summary>The server data folders of the lanes whose host has not accepted Coop's terms there yet.</summary>
    public static IReadOnlyList<string> MissingTerms(string root, int lanes) =>
        Enumerable.Range(1, lanes).Select(n => Path.Combine(TestLane.RootUnder(root, n), "CoopData", "DedicatedServer"))
            .Where(d => !File.Exists(Path.Combine(d, AcceptedTerms))).ToList();

    /// <summary>
    /// What to do about them. ModderLords never writes Coop's acceptance (<see cref="CoopEula"/>), so it does not copy
    /// the host's own either: that is the host's to do, once for each lane.
    /// </summary>
    private static IEnumerable<string> TermsNote(IReadOnlyList<string> missing, string hostDir)
    {
        yield return $"Coop's server needs its terms (EULA.md and LICENSE.txt in the server package) accepted in each lane's own data folder, once. Not yet in: {string.Join(", ", missing)}";
        var own = Path.Combine(hostDir, AcceptedTerms);
        yield return File.Exists(own)
            ? $"You accepted them for this PC's server: {own}. If you agree for these too, copy that file into each folder:"
            : "Host once from the app, which shows them to you to read and accept; then copy the record Coop makes into each folder:";
        foreach (var folder in missing) yield return $"  New-Item -ItemType Directory -Force '{folder}' | Out-Null; Copy-Item '{own}' '{folder}'";
    }
}
