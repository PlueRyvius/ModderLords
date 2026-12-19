using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;

namespace ModderLords.Testing;

/// <summary>
/// Filming a model or an effect in a real game: <c>video.record</c> (or <c>video.start</c> and a later
/// <c>video.wait</c>) records the game window to an MP4 with ffmpeg, and <c>hero.equip</c>, <c>mission.immortal</c> and
/// <c>camera.set</c> frame the shot. The camera and immortal settings are armed, not one-off: they hold, every frame, in
/// whatever mission is up (or the next one), so a suite sets them before a step that fights a battle (battle.fight)
/// and they apply inside it. ffmpeg is not shipped: it must be on PATH or installed by winget (Gyan.FFmpeg).
/// </summary>
internal static class VideoSteps
{
    internal static void Register()
    {
        InGameTests.Register("video.record", StepSide.Client, Record);
        InGameTests.Register("video.start", StepSide.Client, Start);
        InGameTests.Register("video.wait", StepSide.Client, Wait);
        InGameTests.Register("camera.set", StepSide.Client, CameraSet);
        InGameTests.Register("mission.immortal", StepSide.Client, Immortal);
        InGameTests.Register("hero.equip", StepSide.Server, Equip);
    }

    // ---- the rig: every frame, on the main thread (TestHost.Tick) ---------------------------------------------------

    private sealed class CameraShot
    {
        public float Angle, Distance, Height, Rise, Fov, OrbitSeconds;
        public float? Heading; // the world heading the shot started from, fixed once the agent is first seen
        public DateTime Since;
    }

    private static CameraShot? _shot;
    private static bool _cameraSet;
    private static bool _immortal;
    private static TaleWorlds.Engine.Camera? _camera;
    private static TaleWorlds.Engine.GameEntity? _cameraEntity;
    private static TaleWorlds.Engine.Scene? _cameraScene;
    private static Mission? _mission;
    /// <summary>When the current mission (with the player's agent) was first seen, in UTC ticks; 0 when there is none.
    /// Read by the recording threads.</summary>
    private static long _missionSince;

    internal static void Tick()
    {
        try
        {
            var mission = Mission.Current;
            var agent = mission?.MainAgent;
            if (mission == null || agent == null || !agent.IsActive())
            {
                if (mission == null) { _mission = null; _cameraEntity = null; _cameraScene = null; _cameraSet = false; if (_shot != null) _shot.Heading = null; }
                Interlocked.Exchange(ref _missionSince, 0);
                return;
            }
            if (mission != _mission) { _mission = mission; _cameraSet = false; if (_shot != null) _shot.Heading = null; }
            if (Interlocked.Read(ref _missionSince) == 0) Interlocked.Exchange(ref _missionSince, DateTime.UtcNow.Ticks);
            if (_immortal && agent.CurrentMortalityState != Agent.MortalityState.Invulnerable)
                agent.SetMortalityState(Agent.MortalityState.Invulnerable);
            if (_shot != null) Aim(mission, agent, _shot);
            else if (_cameraSet) { SetCustomCamera(null); _cameraSet = false; }
        }
        catch (Exception ex)
        {
            // A broken camera must not break the run: drop the shot, keep the game.
            _shot = null;
            ModderLords.CompatSync.Log.Info("video: the camera rig stopped: " + ex.Message);
        }
    }

    private static void Aim(Mission mission, Agent agent, CameraShot shot)
    {
        if (shot.Heading == null)
        {
            var look = agent.LookDirection;
            shot.Heading = (float)Math.Atan2(look.y, look.x) + shot.Angle * (float)Math.PI / 180f;
            shot.Since = DateTime.UtcNow;
        }
        var heading = shot.Heading.Value;
        if (shot.OrbitSeconds > 0)
            heading += (float)((DateTime.UtcNow - shot.Since).TotalSeconds / shot.OrbitSeconds * 2 * Math.PI);
        // On a horse the body sits about 1.3 m higher: aiming at the ground-level height framed the horse, not the rider.
        var at = agent.Position + new Vec3(0f, 0f, shot.Height + (agent.HasMount ? 1.3f : 0f));
        var eye = at + new Vec3((float)Math.Cos(heading) * shot.Distance, (float)Math.Sin(heading) * shot.Distance, shot.Rise);
        _camera ??= TaleWorlds.Engine.Camera.CreateCamera();
        _camera.SetFovVertical(shot.Fov, 16f / 9f, 0.05f, 2000f);
        _camera.LookAt(eye, at, Vec3.Up);
        // The screen copies a custom camera's lens but takes its position only from an entity the camera sits on
        // (MissionScreen.CheckForUpdateCamera; the side camera of smithing.yumiBattle found this).
        if (_cameraEntity == null || _cameraScene != mission.Scene)
        {
            _cameraEntity = TaleWorlds.Engine.GameEntity.CreateEmpty(mission.Scene, false, false, false);
            _cameraScene = mission.Scene;
        }
        _cameraEntity.SetGlobalFrame(_camera.Frame);
        _camera.Entity = _cameraEntity;
        _cameraSet = SetCustomCamera(_camera);
    }

    /// <summary>MissionScreen.CustomCamera (the View assembly) by reflection, on the top screen; false without one.</summary>
    private static bool SetCustomCamera(TaleWorlds.Engine.Camera? camera)
    {
        var screens = Type.GetType("TaleWorlds.ScreenSystem.ScreenManager, TaleWorlds.ScreenSystem");
        var screen = screens?.GetProperty("TopScreen", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        var custom = screen?.GetType().GetProperty("CustomCamera");
        if (custom == null) return false;
        if (!ReferenceEquals(custom.GetValue(screen), camera)) custom.SetValue(screen, camera);
        return true;
    }

    // ---- camera.set, mission.immortal -------------------------------------------------------------------------------

    /// <summary>
    /// Points the battle camera at the player's agent, from now on in every mission until <c>off</c>: <c>angle</c>
    /// degrees round from where the agent faces when the shot starts (0 in front, 90 at its side; default 30),
    /// <c>distance</c> m out (4), looking at <c>height</c> m up its body (1.2; 1.3 m more on a horse) from <c>rise</c> m above that (0.6),
    /// vertical <c>fov</c> in radians (0.9). <c>orbitSeconds</c> turns the camera once round the agent in that time
    /// (0, the default, holds still). It follows the agent as it moves. <c>off</c> true gives the player's camera back.
    /// </summary>
    private static IEnumerable<StepWait?> CameraSet(StepContext ctx)
    {
        if (ctx.Arg("off", "false") == "true")
        {
            _shot = null;
            ctx.Report("value", "off");
            yield break;
        }
        _shot = new CameraShot
        {
            Angle = Float(ctx, "angle", 30f),
            Distance = Float(ctx, "distance", 4f),
            Height = Float(ctx, "height", 1.2f),
            Rise = Float(ctx, "rise", 0.6f),
            Fov = Float(ctx, "fov", 0.9f),
            OrbitSeconds = Float(ctx, "orbitSeconds", 0f),
        };
        ctx.Assert(_shot.Distance > 0.1f, "distance must be more than 0.1 m");
        ctx.Report("value", Mission.Current != null ? "set" : "armed for the next mission");
        yield break;
    }

    /// <summary>The player's agent cannot be hurt, from now on in every mission, until <c>on</c> false.</summary>
    private static IEnumerable<StepWait?> Immortal(StepContext ctx)
    {
        _immortal = ctx.Arg("on", "true") != "false";
        if (!_immortal && Mission.Current?.MainAgent is { } agent && agent.IsActive())
            agent.SetMortalityState(Agent.MortalityState.Mortal);
        ctx.Report("value", _immortal);
        yield break;
    }

    private static float Float(StepContext ctx, string name, float fallback)
    {
        if (!ctx.HasArg(name)) return fallback;
        return float.TryParse(ctx.Arg(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var f)
            ? f : throw new StepFailedException($"argument '{name}' is not a number: {ctx.Arg(name)}");
    }

    // ---- hero.equip -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Server: puts items <c>items</c> (ids, separated by spaces or commas) on the battle gear of hero <c>heroName</c>
    /// (default the main hero), each in the slot its type takes: armor in its own slot, a horse and harness in theirs,
    /// weapons, shields and ammo in the first weapon slot this step has not filled yet. <c>onFoot</c> true
    /// empties the horse and harness slots, so the hero fights on foot. Reports <c>value</c>, the
    /// slots filled ("Head=nf_helmet, ...").
    /// </summary>
    private static IEnumerable<StepWait?> Equip(StepContext ctx)
    {
        yield return ctx.Until(() => Campaign.Current != null, "the campaign");
        Hero hero;
        if (ctx.HasArg("heroName"))
            hero = Hero.AllAliveHeroes.FirstOrDefault(h => HeroNames.Is(h, ctx.Arg("heroName")))
                   ?? throw new StepFailedException($"there is no living hero named {ctx.Arg("heroName")}");
        else hero = Hero.MainHero ?? throw new StepFailedException("there is no main hero");
        var ids = ctx.Arg("items", "").Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
        var onFoot = ctx.Arg("onFoot", "false") == "true";
        ctx.Assert(ids.Length > 0 || onFoot, "the plan names no items");
        var equipment = hero.BattleEquipment;
        var filled = new List<string>();
        if (onFoot)
        {
            // No horse, so the hero starts the battle on foot.
            equipment[EquipmentIndex.Horse] = EquipmentElement.Invalid;
            equipment[EquipmentIndex.HorseHarness] = EquipmentElement.Invalid;
            filled.Add("Horse=none, HorseHarness=none");
        }
        var weapon = (int)EquipmentIndex.Weapon0;
        foreach (var id in ids)
        {
            var item = MBObjectManager.Instance.GetObject<ItemObject>(id) ?? throw new StepFailedException($"there is no item {id}");
            EquipmentIndex slot;
            switch (item.ItemType)
            {
                case ItemObject.ItemTypeEnum.HeadArmor: slot = EquipmentIndex.Head; break;
                case ItemObject.ItemTypeEnum.BodyArmor: slot = EquipmentIndex.Body; break;
                case ItemObject.ItemTypeEnum.LegArmor: slot = EquipmentIndex.Leg; break;
                case ItemObject.ItemTypeEnum.HandArmor: slot = EquipmentIndex.Gloves; break;
                case ItemObject.ItemTypeEnum.Cape: slot = EquipmentIndex.Cape; break;
                case ItemObject.ItemTypeEnum.Horse: slot = EquipmentIndex.Horse; break;
                case ItemObject.ItemTypeEnum.HorseHarness: slot = EquipmentIndex.HorseHarness; break;
                default:
                    ctx.Assert(item.WeaponComponent != null, $"{id} is a {item.ItemType}, which has no slot on battle gear");
                    ctx.Assert(weapon <= (int)EquipmentIndex.Weapon3, $"more than four weapons: no slot left for {id}");
                    slot = (EquipmentIndex)weapon++;
                    break;
            }
            equipment[slot] = new EquipmentElement(item);
            filled.Add($"{slot}={id}");
        }
        ctx.Log($"{hero.Name}: " + string.Join(", ", filled));
        ctx.Report("value", string.Join(", ", filled));
    }

    // ---- video.record, video.start, video.wait ----------------------------------------------------------------------

    private sealed class Recording
    {
        public string Name = "", Clip = "", Sheet = "", Folder = "";
        public volatile bool Done;
        public string? Error;
        public int Attempts;
        public readonly StringBuilder Log = new StringBuilder();
        public Thread? Thread;
    }

    private static readonly Dictionary<string, Recording> Recordings = new Dictionary<string, Recording>(StringComparer.Ordinal);

    /// <summary><c>video.start</c> then <c>video.wait</c>, in one step: the run waits while it records.</summary>
    private static IEnumerable<StepWait?> Record(StepContext ctx)
    {
        foreach (var wait in Start(ctx)) yield return wait;
        foreach (var wait in Wait(ctx)) yield return wait;
    }

    /// <summary>
    /// Starts recording the game window to <c>evidence\video\&lt;name&gt;.mp4</c> in the run folder, in the background,
    /// and passes at once; <c>video.wait</c> with the same <c>name</c> waits for the clip. <c>seconds</c> long (10) at
    /// <c>fps</c> frames a second (30). With <c>inMission</c> true it waits for a mission with the player's agent
    /// first (a battle that a later step starts), and <c>afterSeconds</c> more (2) once there. <c>sheetEvery</c> (0, off)
    /// also writes <c>&lt;name&gt;-sheet.png</c>, one still every that many seconds in a grid, to check the clip without
    /// watching it. <c>ffmpeg</c> gives ffmpeg.exe's path. While it records, console windows are minimized and the
    /// game window is shown above the others (without the focus), then put back.
    /// </summary>
    private static IEnumerable<StepWait?> Start(StepContext ctx)
    {
        var name = ctx.Arg("name", "clip");
        ctx.Assert(name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0, $"'{name}' is not a file name");
        lock (Recordings)
            ctx.Assert(!Recordings.TryGetValue(name, out var old) || old.Done, $"a recording named {name} is still going");
        var ffmpeg = ctx.HasArg("ffmpeg") ? ctx.Arg("ffmpeg") : FindFfmpeg();
        ctx.Assert(ffmpeg != null && File.Exists(ffmpeg),
            ffmpeg == null
                ? "ffmpeg.exe was not found on PATH or in %LOCALAPPDATA%\\Microsoft\\WinGet\\Links; install it (winget install Gyan.FFmpeg) or pass its path as 'ffmpeg'"
                : $"there is no ffmpeg at {ffmpeg}");
        var window = GameWindow();
        ctx.Assert(window != IntPtr.Zero, "this game has no window to record (a dedicated server cannot be filmed)");
        var seconds = Float(ctx, "seconds", 10f);
        var fps = ctx.ArgInt("fps", 30);
        var sheetEvery = Float(ctx, "sheetEvery", 0f);
        ctx.Assert(seconds > 0 && seconds <= 600, "seconds must be between 0 and 600");
        ctx.Assert(fps > 0 && fps <= 60, "fps must be between 1 and 60");
        var folder = Path.Combine(string.IsNullOrEmpty(ctx.RunFolder) ? Path.GetTempPath() : ctx.RunFolder, "evidence", "video");
        Directory.CreateDirectory(folder);
        var rec = new Recording
        {
            Name = name, Folder = folder,
            Clip = Path.Combine(folder, name + ".mp4"),
            Sheet = sheetEvery > 0 ? Path.Combine(folder, name + "-sheet.png") : "",
        };
        foreach (var path in new[] { rec.Clip, rec.Sheet }.Where(p => p.Length > 0 && File.Exists(p))) File.Delete(path);
        var inMission = ctx.Arg("inMission", "false") == "true";
        var after = TimeSpan.FromSeconds(Float(ctx, "afterSeconds", inMission ? 2f : 0f));
        var missionWait = TimeSpan.FromSeconds(ctx.ArgInt("missionWaitSeconds", 600));
        rec.Thread = new Thread(() => RunRecording(rec, ffmpeg!, window, seconds, fps, sheetEvery, inMission, after, missionWait))
            { IsBackground = true, Name = "ModderLords video " + name };
        lock (Recordings) Recordings[name] = rec;
        rec.Thread.Start();
        ctx.Log($"recording {name}: {seconds} s at {fps} fps with {ffmpeg}" + (inMission ? ", once a mission is up" : ""));
        ctx.Report("value", rec.Clip);
        yield break;
    }

    /// <summary>
    /// Waits for recording <c>name</c> (default "clip") to finish, up to <c>waitSeconds</c> (default 900, the step's
    /// own timeout permitting), and fails when there is no clip. Reports <c>value</c> (the clip's path), <c>sheet</c>,
    /// <c>attempts</c> and <c>bytes</c>; ffmpeg's output goes in the evidence as <c>ffmpeg-&lt;name&gt;.txt</c>.
    /// </summary>
    private static IEnumerable<StepWait?> Wait(StepContext ctx)
    {
        var name = ctx.Arg("name", "clip");
        Recording? rec;
        lock (Recordings) Recordings.TryGetValue(name, out rec);
        ctx.Assert(rec != null, $"no recording named {name} was started in this game (video.start)");
        yield return ctx.Until(() => rec!.Done, $"recording {name}", TimeSpan.FromSeconds(ctx.ArgInt("waitSeconds", 900)));
        string log;
        lock (rec!.Log) log = rec.Log.ToString();
        ctx.Dump("ffmpeg-" + name, log);
        ctx.Report("attempts", rec.Attempts);
        ctx.Assert(rec.Error == null, $"recording {name} failed: {rec.Error}");
        var bytes = new FileInfo(rec.Clip).Length;
        ctx.Log($"clip: {rec.Clip} ({bytes / 1024} KiB, {rec.Attempts} attempt(s))");
        if (rec.Sheet.Length > 0) ctx.Log(File.Exists(rec.Sheet) ? "contact sheet: " + rec.Sheet : "no contact sheet: see ffmpeg-" + name);
        ctx.Report("bytes", bytes);
        ctx.Report("sheet", File.Exists(rec.Sheet) ? rec.Sheet : "");
        ctx.Report("value", rec.Clip);
    }

    /// <summary>ffmpeg.exe on PATH, or where winget links it.</summary>
    internal static string? FindFfmpeg()
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (local.Length > 0) dirs.Add(Path.Combine(local, "Microsoft", "WinGet", "Links"));
        foreach (var dir in dirs)
        {
            try
            {
                var path = Path.Combine(dir.Trim().Trim('"'), "ffmpeg.exe");
                if (File.Exists(path)) return path;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    // ---- the recording thread ---------------------------------------------------------------------------------------

    private static void RunRecording(Recording rec, string ffmpeg, IntPtr window, float seconds, int fps, float sheetEvery,
        bool inMission, TimeSpan after, TimeSpan missionWait)
    {
        try
        {
            if (inMission)
            {
                var deadline = DateTime.UtcNow + missionWait;
                while (Interlocked.Read(ref _missionSince) == 0)
                {
                    if (DateTime.UtcNow > deadline) throw new InvalidOperationException($"no mission came within {missionWait.TotalSeconds:F0} s");
                    Thread.Sleep(200);
                }
                Note(rec, "mission up");
            }
            if (after > TimeSpan.Zero) Thread.Sleep(after);
            Capture(rec, ffmpeg, window, seconds, fps);
            if (sheetEvery > 0) ContactSheet(rec, ffmpeg, seconds, sheetEvery);
        }
        catch (Exception ex) { rec.Error = ex.Message; Note(rec, "error: " + ex); }
        finally
        {
            // Beside the clip as well, so it is there even when no video.wait ran.
            try { lock (rec.Log) File.WriteAllText(Path.Combine(rec.Folder, rec.Name + "-ffmpeg.txt"), rec.Log.ToString()); } catch { }
            rec.Done = true;
        }
    }

    private static void Capture(Recording rec, string ffmpeg, IntPtr window, float seconds, int fps)
    {
        var consoles = MinimizeConsoles();
        Note(rec, $"minimized {consoles} console window(s)");
        var wasIconic = IsIconic(window);
        // Shown above every other window, without the focus (the harness pushes the game back when it takes the focus):
        // the CLI's console and the Steam store covered the game in the first films (2026-12).
        if (wasIconic) Note(rec, Restore(window));
        SetWindowPos(window, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        try
        {
            Thread.Sleep(500); // a frame or two drawn at the new place
            // The launcher minimizes the game again if it ever takes the focus (--minimized): wait for a real client area.
            for (var i = 0; i < 20 && (IsIconic(window) || !HasArea(window)); i++) { Note(rec, Restore(window)); Thread.Sleep(500); }
            Note(rec, Covering(window));
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(60, seconds * 2));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                rec.Attempts++;
                // The window's client area on the desktop, in even sizes for x264. gdigrab's title= capture of the
                // game's DirectX window gave black frames; the desktop region works.
                ClientArea(window, out var x, out var y, out var w, out var h);
                if (w < 64 || h < 64) throw new InvalidOperationException($"the game window's client area is {w}x{h}");
                var args = string.Format(CultureInfo.InvariantCulture,
                    "-y -hide_banner -loglevel error -f gdigrab -draw_mouse 0 -framerate {0} -offset_x {1} -offset_y {2} -video_size {3}x{4} -t {5} -i desktop " +
                    "-c:v libx264 -preset veryfast -crf 20 -pix_fmt yuv420p -movflags +faststart \"{6}\"",
                    fps, x, y, w, h, seconds, rec.Clip);
                Note(rec, $"attempt {rec.Attempts}: {w}x{h} at {x},{y}");
                // While ffmpeg records, a window that opens later (a Steam pop-up, a console) would be filmed over the
                // game: the game is put back on top every quarter second, and each such window is logged once.
                var (code, output) = RunFfmpeg(ffmpeg, args, TimeSpan.FromSeconds(seconds + 60), () =>
                {
                    SetWindowPos(window, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    var over = Covering(window);
                    if (over != NoCover && seen.Add(over)) Note(rec, over);
                });
                if (output.Length > 0) Note(rec, output.TrimEnd());
                if (code == 0 && File.Exists(rec.Clip) && new FileInfo(rec.Clip).Length > 10_000) return;
                // "Failed to capture image (error 5)": Windows refuses the capture while nothing is drawn, e.g. a
                // remote desktop session that is minimized. It passes once something draws again.
                if (DateTime.UtcNow > deadline)
                    throw new InvalidOperationException($"ffmpeg gave no clip in {rec.Attempts} attempt(s): " + LastLine(output, code));
                Thread.Sleep(1000);
            }
        }
        finally
        {
            SetWindowPos(window, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            if (wasIconic) ShowWindow(window, SW_MINIMIZE);
        }

        static void ClientArea(IntPtr window, out int x, out int y, out int w, out int h)
        {
            GetClientRect(window, out var r);
            var p = new POINT();
            ClientToScreen(window, ref p);
            x = p.X; y = p.Y;
            w = (r.Right - r.Left) & ~1;
            h = (r.Bottom - r.Top) & ~1;
        }
    }

    /// <summary>One frame every <paramref name="every"/> seconds, 320 px wide, four to a row.</summary>
    private static void ContactSheet(Recording rec, string ffmpeg, float seconds, float every)
    {
        var frames = Math.Max(1, (int)Math.Ceiling(seconds / every));
        var columns = Math.Min(4, frames);
        var rows = (frames + columns - 1) / columns;
        var args = string.Format(CultureInfo.InvariantCulture,
            "-y -hide_banner -loglevel error -i \"{0}\" -vf \"fps=1/{1},scale=320:-2,tile={2}x{3}:padding=4\" -frames:v 1 \"{4}\"",
            rec.Clip, every, columns, rows, rec.Sheet);
        var (code, output) = RunFfmpeg(ffmpeg, args, TimeSpan.FromSeconds(120));
        Note(rec, $"contact sheet: exit {code}" + (output.Length > 0 ? "\n" + output.TrimEnd() : ""));
    }

    private static (int code, string output) RunFfmpeg(string ffmpeg, string args, TimeSpan timeout, Action? whileRunning = null)
    {
        var info = new ProcessStartInfo(ffmpeg, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        using var process = Process.Start(info)!;
        var output = new StringBuilder();
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        var until = DateTime.UtcNow + timeout;
        while (!process.WaitForExit(250) && DateTime.UtcNow < until)
        {
            try { whileRunning?.Invoke(); } catch { }
        }
        if (!process.HasExited)
        {
            try { process.Kill(); } catch { }
            lock (output) output.AppendLine("(killed: ffmpeg ran past " + timeout.TotalSeconds + " s)");
            return (-1, output.ToString());
        }
        process.WaitForExit();
        lock (output) return (process.ExitCode, output.ToString());
    }

    private static string LastLine(string output, int code)
    {
        var line = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return line ?? $"exit code {code}";
    }

    private static void Note(Recording rec, string line)
    {
        lock (rec.Log) rec.Log.AppendLine(DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + line);
    }

    // ---- windows ----------------------------------------------------------------------------------------------------

    private static IntPtr GameWindow()
    {
        try { return Process.GetCurrentProcess().MainWindowHandle; }
        catch { return IntPtr.Zero; }
    }

    /// <summary>Minimizes every console and Windows Terminal window (the CLI's own among them).</summary>
    private static int MinimizeConsoles()
    {
        var n = 0;
        foreach (var cls in new[] { "ConsoleWindowClass", "CASCADIA_HOSTING_WINDOW_CLASS" })
        {
            var w = IntPtr.Zero;
            while ((w = FindWindowEx(IntPtr.Zero, w, cls, null)) != IntPtr.Zero)
            {
                if (IsWindowVisible(w) && !IsIconic(w)) { ShowWindow(w, SW_MINIMIZE); n++; }
            }
        }
        return n;
    }

    /// <summary>Shows a minimized game window again without the focus; the stronger ways only when the gentle one did not.</summary>
    private static string Restore(IntPtr window)
    {
        if (!IsIconic(window)) return "the game window is shown";
        ShowWindowAsync(window, SW_SHOWNOACTIVATE);
        Thread.Sleep(300);
        if (!IsIconic(window)) return "restored the game window without the focus";
        var placement = new WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
        GetWindowPlacement(window, ref placement);
        placement.showCmd = SW_SHOWNOACTIVATE;
        SetWindowPlacement(window, ref placement);
        Thread.Sleep(300);
        if (!IsIconic(window)) return "restored the game window by its placement";
        ShowWindowAsync(window, SW_RESTORE);
        Thread.Sleep(300);
        return IsIconic(window) ? "the game window stays minimized" : "restored the game window (it may have taken the focus)";
    }

    private static bool HasArea(IntPtr window)
    {
        GetClientRect(window, out var r);
        return r.Right - r.Left >= 64 && r.Bottom - r.Top >= 64;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT { public int length, flags, showCmd; public POINT minPosition, maxPosition; public RECT normalPosition; }
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr window, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr window, ref WINDOWPLACEMENT placement);
    private const int SW_RESTORE = 9;

    /// <summary>
    /// The visible windows of other processes above the game in the Z order that overlap its client area, which would
    /// be filmed instead of the game; logged in ffmpeg-<name>. A black box over the
    /// top left of the first films came from such a window (2026-12).
    /// </summary>
    private static string Covering(IntPtr game)
    {
        GetWindowRect(game, out var g);
        GetWindowThreadProcessId(game, out var own);
        var lines = new List<string>();
        for (var w = GetWindow(game, GW_HWNDPREV); w != IntPtr.Zero; w = GetWindow(w, GW_HWNDPREV))
        {
            if (!IsWindowVisible(w) || IsIconic(w)) continue;
            GetWindowRect(w, out var r);
            if (r.Right <= g.Left || r.Left >= g.Right || r.Bottom <= g.Top || r.Top >= g.Bottom) continue;
            GetWindowThreadProcessId(w, out var pid);
            if (pid == own) continue;
            var cls = new StringBuilder(256); GetClassName(w, cls, cls.Capacity);
            var title = new StringBuilder(256); GetWindowText(w, title, title.Capacity);
            string process;
            try { process = Process.GetProcessById((int)pid).ProcessName; } catch { process = "pid " + pid; }
            var cloaked = DwmGetWindowAttribute(w, DWMWA_CLOAKED, out int c, 4) == 0 && c != 0;
            if (cloaked) continue;
            lines.Add($"above the game: {process} [{cls}] \"{title}\" at {r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top}");
        }
        return lines.Count == 0 ? NoCover : string.Join("\n", lines);
    }

    private const string NoCover = "no other window over the game";

    private const uint GW_HWNDPREV = 3;
    private const int DWMWA_CLOAKED = 14;
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    private const int SW_MINIMIZE = 6, SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;
    private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1), HWND_NOTOPMOST = new IntPtr(-2);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref POINT point);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string cls, string? title);
}
