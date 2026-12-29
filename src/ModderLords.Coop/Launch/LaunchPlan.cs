using System.Diagnostics;
using System.Text;

using ModderLords.Core.Compat;
using ModderLords.Core.Config;
using ModderLords.Core.Export;
using ModderLords.Core.Launch;
using ModderLords.Core.Logs;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Perf;
using ModderLords.Core.Profiles;
using ModderLords.Core.Saves;
using ModderLords.Coop.Compat;
using ModderLords.Coop.Config;
using ModderLords.Coop.Launch;
using ModderLords.Coop.Live;
using ModderLords.Coop.Saves;

namespace ModderLords.Coop.Launch;

/// <summary>
/// Everything needed to start the headless engine the way the official host does, with our module list.
/// Verified contract (2026-09-02): cwd = engine\bin\Win64_Shipping_Server;
/// engine\dotnet\dotnet.exe TaleWorlds.Starter.DotNetCore.dll _MODULES_*A*B*_MODULES_ /dedicatedcustomserver PORT REGION 0
/// env DOTNET_ROOT, DOTNET_MULTILEVEL_LOOKUP=0, BANNERLORD_USER_DIR, COOP_DATA_DIR.
/// </summary>
public sealed class LaunchPlan
{
    /// <summary>Fallback only; the real ids come from LoadOrder.Compute (the Coop folder may carry id "CoopNightly").</summary>
    public static readonly string[] StockModuleOrder = ["Native", "SandBoxCore", "SandBox", "CoopNightly", "DedicatedServer.Windows"];

    public required ServerPaths Paths { get; init; }
    public required IReadOnlyList<string> ModuleIds { get; init; }
    public int EnginePort { get; init; } = 7210;
    public string Region { get; init; } = "EU";
    /// <summary>Save to auto-load. Null = whatever server-config.json says.</summary>
    public string? SaveName { get; init; }
    /// <summary>
    /// Leave the save and password to server-config.json instead of passing /coopsave and /cooppassword. Needed for a
    /// join port of the host's own: /coopsave puts Coop's server in its "in-game Host" mode, which listens on UDP 4200
    /// whatever the file says (seen on Coop v0.1.9, 2026-12-25). <see cref="Config.ServerConfig.Write"/> must have
    /// written the same save, port and password.
    /// </summary>
    public bool ServeFromConfigFile { get; init; }
    public string? Password { get; init; }
    public ServerVisibility? Visibility { get; init; }
    public IReadOnlyDictionary<string, string> ExtraEnvironment { get; init; } = new Dictionary<string, string>();

    /// <summary>This plan with one more environment variable (the test harness's switch reaches the server this way).</summary>
    public LaunchPlan WithEnvironment(string name, string value) => new()
    {
        Paths = Paths,
        ModuleIds = ModuleIds,
        EnginePort = EnginePort,
        Region = Region,
        SaveName = SaveName,
        ServeFromConfigFile = ServeFromConfigFile,
        Password = Password,
        Visibility = Visibility,
        ExtraEnvironment = new Dictionary<string, string>(ExtraEnvironment, StringComparer.OrdinalIgnoreCase) { [name] = value },
    };

    public string ModuleToken =>"_MODULES_" + string.Concat(ModuleIds.Select(id => "*" + id)) + "*_MODULES_";

    public IReadOnlyList<string> Arguments()
    {
        var args = new List<string> { "TaleWorlds.Starter.DotNetCore.dll", ModuleToken, "/dedicatedcustomserver", EnginePort.ToString(), Region, "0" };
        if (SaveName is not null && !ServeFromConfigFile) { args.Add("/coopsave"); args.Add(SaveName); }
        if (!string.IsNullOrEmpty(Password) && !ServeFromConfigFile) { args.Add("/cooppassword"); args.Add(Password); }
        if (Visibility is { } v)
        {
            args.Add("/coopvisibility");
            args.Add(v switch { ServerVisibility.Public => "public", ServerVisibility.FriendsOnly => "friends_only", _ => "none" });
        }
        return args;
    }

    public IReadOnlyDictionary<string, string> Environment()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DOTNET_ROOT"] = Path.Combine(Paths.EngineRoot, "dotnet"),
            ["DOTNET_MULTILEVEL_LOOKUP"] = "0",
            ["BANNERLORD_USER_DIR"] = Paths.DataDir,
            ["COOP_DATA_DIR"] = Paths.CoopDataDir,
        };
        foreach (var kv in ExtraEnvironment) env[kv.Key] = kv.Value;
        return env;
    }

    public ProcessStartInfo ToStartInfo()
    {
        var psi = new ProcessStartInfo
        {
            FileName = Paths.DotnetExe,
            WorkingDirectory = Paths.ServerBin,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in Arguments()) psi.ArgumentList.Add(a);
        foreach (var kv in Environment()) psi.Environment[kv.Key] = kv.Value;
        return psi;
    }

    /// <summary>Human-readable, password redacted.</summary>
    public string Describe()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"cwd : {Paths.ServerBin}");
        sb.AppendLine($"exe : {Paths.DotnetExe}");
        sb.Append("args: ");
        var args = Arguments();
        for (int i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (i > 0 && args[i - 1] == "/cooppassword") a = "****";
            sb.Append(a.Contains(' ') ? $"\"{a}\" " : a + " ");
        }
        sb.AppendLine();
        var planned = Environment();
        foreach (var kv in planned) sb.AppendLine($"env : {kv.Key}={kv.Value}");

        // The server also inherits this process's environment, and that is where a MODDERLORDS_* diagnostic switch
        // comes from. Not logging them cost a whole debugging round: a run appeared to have a spike enabled because
        // the operator had set it, while the launcher that actually started the server was an older instance that
        // never saw it. What is inherited is as much a part of how a run was configured as what is passed.
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
        {
            var name = entry.Key as string;
            if (name is null || !name.StartsWith("MODDERLORDS_", StringComparison.OrdinalIgnoreCase)) continue;
            if (planned.ContainsKey(name)) continue;   // already listed above, with the value actually being passed
            sb.AppendLine($"env : {name}={entry.Value} (inherited)");
        }
        if (FirstChanceSwitchOn(planned))
            sb.AppendLine($"note: {FirstChanceVariable}=1 is set, so the server prints every exception thrown, including the ones its code catches and handles "
                + "(lines marked \"first-chance\"). They are not failures. Remove the variable unless you are hunting a crash that leaves no other trace.");
        return sb.ToString();
    }

    /// <summary>The startup hook's diagnostic firehose (ModderLords.Hook). Easy to leave set after a debugging session.</summary>
    public const string FirstChanceVariable = "MODDERLORDS_HOOK_FIRSTCHANCE";

    private static bool FirstChanceSwitchOn(IReadOnlyDictionary<string, string> planned) =>
        (planned.TryGetValue(FirstChanceVariable, out var passed) ? passed : System.Environment.GetEnvironmentVariable(FirstChanceVariable)) == "1";
}
