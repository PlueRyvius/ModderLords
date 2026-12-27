using System.Collections.Concurrent;
using System.Diagnostics;

namespace ModderLords.Core.Launch;

/// <summary>
/// One of several Coop test runs going at once on this PC (the CLI's <c>test-lanes</c>), named by an environment
/// variable that the lane's server and games inherit. A lane has a data folder, server view, Coop data folder, ports and
/// logs of its own, looks only at the processes it started, and leaves the files every game shares to the process that
/// started the lanes.
/// </summary>
public static class TestLane
{
    public const string Variable = "MODDERLORDS_TEST_LANE";
    private static readonly ConcurrentDictionary<int, byte> Owned = new();

    /// <summary>1 and up in a lane; 0 in every other process.</summary>
    public static int Number { get; } = int.TryParse(Environment.GetEnvironmentVariable(Variable), out var n) && n is > 0 and < 10 ? n : 0;
    public static bool Active => Number > 0;
    /// <summary>What a lane adds to the names of files games share: "-lane2"; empty outside a lane.</summary>
    public static string Suffix => Active ? "-lane" + Number : "";

    /// <summary>The UDP port players of a lane's server join; Coop's own is 4200.</summary>
    public static int JoinPort(int lane) => 4200 + 10 * lane;
    /// <summary>The engine port of a lane's server; the engine's own is 7210.</summary>
    public static int EnginePort(int lane) => 7210 + 10 * lane;
    /// <summary>A lane's data folder, in ModderLords' own.</summary>
    public static string RootUnder(string root, int lane) => Path.Combine(root, "lanes", lane.ToString());

    /// <summary>Notes a process this lane started.</summary>
    public static void Own(int pid) { if (Active) Owned[pid] = 0; }
    /// <summary>Whether a process is this lane's; every process is, outside a lane.</summary>
    public static bool Owns(int pid) => !Active || Owned.ContainsKey(pid);
    internal static bool OwnGameRunning(IEnumerable<string> names) =>
        names.SelectMany(Process.GetProcessesByName).Any(p => Owned.ContainsKey(p.Id));

    /// <summary>How long a starting game keeps the gate: it reads the shader cache's module list 1.6 s in on an idle PC.</summary>
    private static readonly TimeSpan GateHeld = TimeSpan.FromSeconds(20);

    /// <summary>
    /// In a lane, starts a game while no other lane is starting one. Each start writes its own mods into the engine's one
    /// shader_mapping.bin (<see cref="ShaderCacheMapping"/>); a second lane's list written before the first game has read
    /// the file would stop that game at a prompt. Outside a lane it just starts the game.
    /// </summary>
    public static Process StartGame(Func<Process> start)
    {
        if (!Active) return start();
        var gate = EnterGate(Path.Combine(Path.GetDirectoryName(Profiles.ProfileStore.RootDir)!, "game-start.lock"), TimeSpan.FromMinutes(3));
        try
        {
            var game = start();
            Own(game.Id);
            _ = Task.Delay(GateHeld).ContinueWith(_ => gate?.Dispose(), TaskScheduler.Default);
            return game;
        }
        catch { gate?.Dispose(); throw; }
    }

    /// <summary>
    /// Waits until no other process holds the file, then holds it. Windows lets go of it when the holder ends, however
    /// it ends. Null when the wait ran out: a start that may meet the prompt is better than none.
    /// </summary>
    internal static IDisposable? EnterGate(string file, TimeSpan wait)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        for (var clock = Stopwatch.StartNew(); ; Thread.Sleep(250))
        {
            try { return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (clock.Elapsed < wait) { }
            catch (IOException) { return null; }
        }
    }
}
