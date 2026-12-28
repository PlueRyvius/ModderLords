using System.Text;
using System.Text.RegularExpressions;
using ModderLords.Coop.Launch;
using ModderLords.Coop.Linux;
using ModderLords.Coop.Live;

namespace ModderLords.Remote;

/// <summary>Where things live on a Linux host. One server folder and one data folder per profile.</summary>
public sealed record RemoteLayout(string Profile)
{
    public const string Root = "/opt/modderlords";
    public const string CoopUpload = Root + "/upload/coop";
    public const string ModsUpload = Root + "/upload/mods";
    public const string StartScript = Root + "/start.sh";
    public const string RestartScript = Root + "/restart.sh";
    public const string BackupScript = Root + "/backup.sh";
    public const string StopScript = Root + "/stop.sh";
    public const string FinishScript = Root + "/finish.sh";
    public const string ReportScript = Root + "/report.sh";
    /// <summary>The program that sends a Live Server's reports, run by <see cref="ReportScript"/>.</summary>
    public const string Reporter = Root + "/reporter";
    public const string User = "bannerlord";

    public string Server => $"{Root}/servers/{Profile}";
    /// <summary>The server folder this one replaced, kept until this one serves (assemble.sh).</summary>
    public string PreviousServer => Server + ".old";
    /// <summary>The launch files and mod list that go with <see cref="PreviousServer"/>.</summary>
    public string PreviousLaunch => Data + "/previous";
    public string Bin => $"{Server}/{LinuxServerLayout.BinDir}";
    public string Data => $"/var/lib/modderlords/{Profile}";
    public string Log => $"{Data}/server.log";
    public string Console => $"{Data}/console.in";
    public string Unit => $"modderlords-coop@{Profile}.service";
    /// <summary>The timer that restarts the server on schedule; its interval is a drop-in in <see cref="RestartTimerDropIn"/>.</summary>
    public string RestartTimer => $"modderlords-restart@{Profile}.timer";
    public string RestartTimerDropIn => $"/etc/systemd/system/{RestartTimer}.d";
    /// <summary>The live settings folder the server's compat module polls (MODDERLORDS_LIVE_DIR), mirrored to this PC.</summary>
    public string Live => $"{Data}/live";
    /// <summary>The server's ban list; the server reads it from its user folder (BANNERLORD_USER_DIR, which is Data).</summary>
    public string Bans => $"{Data}/{ModderLords.Coop.Admin.BanStore.RelativePath}";

    /// <summary>The worlds the server hosts (its Game Saves).</summary>
    public string Saves => $"{Data}/Game Saves";
    /// <summary>Names the save backup.sh copies: the one this profile hosts.</summary>
    public string SaveNameFile => $"{Data}/save.name";
    /// <summary>The profile this server is for, by its full name: the folder has only a short form of it.</summary>
    public string ProfileNameFile => $"{Data}/profile.name";
    /// <summary>The save backups of one world, as backup.sh names them (see SaveBackups for the Windows side).</summary>
    public string BackupsFor(string saveName) => $"{Data}/ModderLords/save-backups/{saveName}";
    public string BackupTimer => $"modderlords-backup@{Profile}.timer";

    /// <summary>What the server runs, for its reports (<see cref="ModderLords.Core.Reports.ServerRunInfo"/>).</summary>
    public string RunInfo => $"{Data}/run-info.json";
    /// <summary>A Live Server's name and revision, for its reports. No secret in it.</summary>
    public string LiveServerFile => $"{Data}/live-server.json";
    /// <summary>What each player is told when they reach the map.</summary>
    public string JoinNotice => $"{Data}/join-notice.txt";
    /// <summary>What makes this a Live Server: its key and where to report. Root's alone; the server cannot read it.</summary>
    public string LiveKey => $"{LiveKeyDir}/{Profile}.json";
    public const string LiveKeyDir = "/etc/modderlords/live";
    public string ReportTimer => $"modderlords-report@{Profile}.timer";
    public string ReportService => $"modderlords-report@{Profile}.service";

    public static RemoteLayout For(string profileName) => new(RemoteHosts.Slug(profileName));
}

/// <summary>The server's command line and environment on Linux, made from the plan a Windows launch would use.</summary>
public sealed record RemoteLaunchSpec(
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    IReadOnlyList<string> Dropped)
{
    public const string HookFile = HookSetup.HookFileName;

    /// <summary>
    /// The same server as <paramref name="plan"/>, laid out per <paramref name="layout"/>. Paths are rebuilt for the
    /// box; the Steam visibility switch goes (TaleWorlds' Linux server has no Steam library, so players join by
    /// address); anything else that names a folder on this PC is left out and listed in <see cref="Dropped"/>.
    /// </summary>
    public static RemoteLaunchSpec From(LaunchPlan plan, RemoteLayout layout, IReadOnlyList<string> modIds, bool acceptEula)
    {
        var args = plan.Arguments().ToList();
        args[0] = LinuxServerLayout.StarterDll;
        var visibility = args.IndexOf("/coopvisibility");
        if (visibility >= 0) args.RemoveRange(visibility, Math.Min(2, args.Count - visibility));
        if (args.Any(a => a.Contains('\n') || a.Contains('\r')))
            throw new ArgumentException("A launch argument contains a line break (the server password?); the Linux launcher takes one argument per line.");

        var dropped = new List<string>();
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DOTNET_ROOT"] = layout.Bin + "/dotnet",
            ["DOTNET_MULTILEVEL_LOOKUP"] = "0",
            ["LD_LIBRARY_PATH"] = layout.Bin,
            ["BANNERLORD_USER_DIR"] = layout.Data,
            ["COOP_DATA_DIR"] = layout.Data + "/CoopData",
        };
        var source = plan.Environment();
        foreach (var (key, value) in source)
        {
            if (env.ContainsKey(key)) continue;
            switch (key)
            {
                case "DOTNET_STARTUP_HOOKS":
                    env[key] = layout.Bin + "/" + HookFile;
                    env[HookSetup.SearchDirsVariable] = string.Join(";", SearchDirs(layout, modIds));
                    env[HookSetup.SidecarVariable] = layout.Data + "/logs/hook.log";
                    break;
                case HookSetup.SearchDirsVariable or HookSetup.SidecarVariable:
                    break; // rebuilt with the hook above
                case HookSetup.DesktopDirVariable:
                    dropped.Add(key); // the game's desktop framework is not on the box
                    break;
                case LiveProtocol.EnvVar:
                    env[key] = layout.Live; // mirrored to the folder on this PC (RemoteLiveSync)
                    break;
                default:
                    if (LooksLikeLocalPath(value)) dropped.Add(key);
                    else env[key] = value;
                    break;
            }
        }
        if (acceptEula) env[CoopEulaVariable] = "true";
        return new RemoteLaunchSpec(args, env, dropped);
    }

    private const string CoopEulaVariable = "DS_ACCEPT_EULA";

    /// <summary>
    /// Where the hook looks for assemblies: Coop's own bins first (their Harmony wins), then each mod's. The server keeps
    /// Coop in the folder "Coop" whatever its id, as <see cref="HookSetup.SearchDirs"/> has it.
    /// </summary>
    public static IEnumerable<string> SearchDirs(RemoteLayout layout, IEnumerable<string> modIds)
    {
        foreach (var id in new[] { "Coop", "DedicatedServer.Windows", "SandBox" }.Concat(modIds).Distinct(StringComparer.OrdinalIgnoreCase))
            yield return $"{layout.Server}/Modules/{id}/bin/Win64_Shipping_Server";
    }

    private static bool LooksLikeLocalPath(string value) => Regex.IsMatch(value, @"(^|[;=])[A-Za-z]:[\\/]") || value.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>launch.env for systemd's EnvironmentFile: KEY="value", with backslashes and quotes escaped.</summary>
    public string EnvironmentFile()
    {
        var sb = new StringBuilder();
        foreach (var (key, value) in Environment.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            sb.Append(key).Append("=\"").Append(value.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\"\n");
        return sb.ToString();
    }

    /// <summary>launch.args: one argument per line, read by start.sh.</summary>
    public string ArgumentsFile() => string.Join("\n", Arguments) + "\n";
}
