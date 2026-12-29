using ModderLords.Coop.Launch;
using ModderLords.Core.Profiles;
using ModderLords.Remote;

/// <summary>
/// remote add|setup|start|stop|status|logs|send|live: the Coop server on a Linux machine, over SSH.
///   remote add NAME --host H [--port 22] [--user root] [--identity KEYFILE] [--yes]
///   remote setup NAME --profile P [--accept-eula] [--skip-provision]
///   remote start|stop|status NAME --profile P
///   remote logs NAME --profile P [--follow] [--lines N]
///   remote send NAME --profile P --command "TEXT"
///   remote live NAME --profile P --server ID --revision N [--notice "TEXT"] [--new-key] [--endpoint URL] | --off
/// </summary>
internal static class RemoteCommands
{
    public const string Usage =
        "          remote add NAME --host H [--port 22] [--user root] [--identity KEYFILE] [--yes]   (asks for the password once, installs ModderLords' SSH key)\n" +
        "          remote setup NAME --profile P [--accept-eula] [--skip-provision]   (Coop server for a profile on a Linux machine)\n" +
        "          remote start|stop|status NAME --profile P | remote logs NAME --profile P [--follow] | remote send NAME --profile P --command TEXT\n" +
        "          remote servers [NAME]   (what is on that machine, or on every machine added here)\n" +
        "          remote live NAME --profile P --server ID --revision N [--notice TEXT] [--new-key] [--endpoint URL] | --off   (a Live Server: the machine sends its own reports and crash logs)";

    public static async Task<int> RunAsync(string[] args, Dictionary<string, string> opts)
    {
        var words = Positionals(args);
        var action = words.ElementAtOrDefault(0);
        var name = words.ElementAtOrDefault(1) ?? opts.GetValueOrDefault("name");
        if (action == "servers") return Servers(name);
        if (action is null || name is null) { Console.Error.WriteLine("commands:\n" + Usage); return 2; }
        try
        {
            return action switch
            {
                "add" => Add(name, opts),
                "setup" => await SetupAsync(name, opts),
                "start" => WithServer(name, opts, (setup, layout, _) => Report(setup.Start(layout), $"started {layout.Unit}")),
                "stop" => await WithServerAsync(name, opts, async (setup, layout, _) => { await setup.StopAsync(layout, TimeSpan.FromSeconds(60)); Console.WriteLine("stopped"); return 0; }),
                "status" => WithServer(name, opts, Status),
                "logs" => await WithServerAsync(name, opts, (_, layout, shell) =>
                    Logs(layout, shell, opts.ContainsKey("follow"), int.TryParse(opts.GetValueOrDefault("lines"), out var n) ? n : 40)),
                "send" => WithServer(name, opts, (setup, layout, _) => Report(setup.Send(layout, opts.GetValueOrDefault("command") ?? throw new ArgumentException("send needs --command TEXT")), "sent")),
                "live" => WithServer(name, opts, (setup, layout, _) => Live(setup, layout, opts)),
                _ => Fail("unknown remote command: " + action + "\n" + Usage),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine("[remote] " + ex.Message);
            return 1;
        }
    }

    /// <summary>The words after "remote" that are not option names or values.</summary>
    private static List<string> Positionals(string[] args)
    {
        var words = new List<string>();
        var rest = args.SkipWhile(a => a != "remote").Skip(1).ToArray();
        for (var i = 0; i < rest.Length; i++)
        {
            if (rest[i].StartsWith("--")) { if (i + 1 < rest.Length && !rest[i + 1].StartsWith("--")) i++; continue; }
            words.Add(rest[i]);
        }
        return words;
    }

    private static int Add(string name, Dictionary<string, string> opts)
    {
        var address = opts.GetValueOrDefault("host") ?? throw new ArgumentException("add needs --host ADDRESS");
        var port = int.TryParse(opts.GetValueOrDefault("port"), out var p) ? p : 22;
        var user = opts.GetValueOrDefault("user") ?? "root";
        var identity = opts.GetValueOrDefault("identity");
        string? password = null;
        if (identity is null) password = ReadSecret($"Password for {user}@{address} (used once, never stored): ");
        var assumeYes = opts.ContainsKey("yes");
        using var shell = RemoteShell.ConnectFirstTime(name, address, port, user, password, identity, fingerprint =>
        {
            Console.WriteLine($"The machine's SSH key is SHA256:{fingerprint}");
            if (assumeYes) return true;
            Console.Write("Is this the machine you mean? Type yes to trust it: ");
            return string.Equals(Console.ReadLine()?.Trim(), "yes", StringComparison.OrdinalIgnoreCase);
        });
        RemoteHosts.Save(new RemoteHost(name, address, port, user, shell.HostKeySha256));
        var who = shell.Run("uname -srm; . /etc/os-release 2>/dev/null && echo \"$PRETTY_NAME\"");
        Console.WriteLine($"added {name} ({user}@{address}); ModderLords' key is installed, so the password is not needed again");
        Console.Write(who.Output);
        return 0;
    }

    private static async Task<int> SetupAsync(string name, Dictionary<string, string> opts)
    {
        var host = RemoteHosts.Find(name) ?? throw new ArgumentException($"no remote host named {name}; add it first: remote add {name} --host ADDRESS");
        var profile = LoadProfile(opts);
        profile.Server.RemoteHost = host.Name;   // in memory only: no Steam there, so its visibility must not hold the join port
        var layout = RemoteLayout.For(profile.Name);
        using var shell = RemoteShell.Connect(host);
        var setup = new LinuxServerSetup(shell, line => Console.WriteLine("[remote] " + line));

        if (RemoteServerList.Conflict(RemoteServerList.Read(shell), profile.Name, profile.Server.JoinPort, ProfileStore.Exists) is { } conflict)
            throw new InvalidOperationException(conflict.SameFolder
                ? $"{name} keeps the server of the profile \"{conflict.Other.Name}\" in the folder \"{profile.Name}\" would use; rename one of the two profiles"
                : $"{name} already runs \"{conflict.Other.Name}\" on join port {profile.Server.JoinPort}; {conflict.FreeJoinPort} is free");

        if (!opts.ContainsKey("skip-provision"))
        {
            var stock = await setup.ProvisionAsync();
            Console.WriteLine($"[remote] TaleWorlds' Linux server {stock ?? "(version unknown)"} is installed");
        }

        Console.WriteLine("[remote] preparing the profile on this PC, as a Windows launch would");
        await CompatCommands.DownloadChosenAsync(profile);
        var prepared = LaunchSession.Prepare(profile);
        foreach (var m in prepared.Messages) Console.WriteLine("[ModderLords] " + m);
        var hook = HookSetup.LocateHook() ?? throw new InvalidOperationException("ModderLords.Hook.dll is missing next to the CLI");

        await setup.UploadCoopAsync(prepared.Paths, hook);
        var modIds = await setup.UploadModsAsync(prepared);
        var spec = RemoteLaunchSpec.From(prepared.Plan, layout, modIds, acceptEula: opts.ContainsKey("accept-eula"));
        foreach (var d in spec.Dropped) Console.WriteLine($"[remote] not used on Linux: {d}");
        await setup.InstallAsync(layout, profile.Name, spec, modIds, prepared, profile.Server.JoinPort);
        if (!opts.ContainsKey("accept-eula"))
            Console.WriteLine("[remote] Coop's server terms are not accepted yet: read EULA.md and LICENSE.txt in the Coop server package, then run setup again with --accept-eula");
        Console.WriteLine($"[remote] ready: remote start {name} --profile \"{profile.Name}\"; players join {host.Address}:{profile.Server.JoinPort} (Direct IP)");
        return 0;
    }

    private static int WithServer(string name, Dictionary<string, string> opts, Func<LinuxServerSetup, RemoteLayout, RemoteShell, int> act) =>
        WithServerAsync(name, opts, (s, l, sh) => Task.FromResult(act(s, l, sh))).GetAwaiter().GetResult();

    private static async Task<int> WithServerAsync(string name, Dictionary<string, string> opts, Func<LinuxServerSetup, RemoteLayout, RemoteShell, Task<int>> act)
    {
        var host = RemoteHosts.Find(name) ?? throw new ArgumentException($"no remote host named {name}");
        var layout = RemoteLayout.For(opts.GetValueOrDefault("profile") ?? throw new ArgumentException("needs --profile NAME"));
        using var shell = RemoteShell.Connect(host);
        return await act(new LinuxServerSetup(shell, line => Console.WriteLine("[remote] " + line)), layout, shell);
    }

    /// <summary>
    /// Makes the server a Live Server (docs/LIVE-SERVERS.md), or gives it a new revision. The report server's key is asked
    /// for the first time (or with --new-key) and kept on the machine only, never on the command line.
    /// </summary>
    private static int Live(LinuxServerSetup setup, RemoteLayout layout, Dictionary<string, string> opts)
    {
        if (opts.ContainsKey("off"))
        {
            setup.SetNotLive(layout);
            Console.WriteLine("[remote] no longer a Live Server: the machine sends nothing");
            return 0;
        }
        var server = opts.GetValueOrDefault("server") ?? throw new ArgumentException("live needs --server ID (such as lab-rat-1)");
        if (!int.TryParse(opts.GetValueOrDefault("revision"), out var revision)) throw new ArgumentException("live needs --revision N");
        var endpoint = opts.GetValueOrDefault("endpoint");
        if (endpoint is not null && ModderLords.Core.Compat.CompatIntakeClient.Parse(endpoint) is null) throw new ArgumentException("--endpoint must be an https address");
        string? key = null;
        if (opts.ContainsKey("new-key") || endpoint is not null || !setup.IsLive(layout))
        {
            key = ReadSecret("The report server's Live Server key (its LIVE_SERVER_KEY secret; kept on the machine only): ").Trim();
            if (key.Length == 0) throw new ArgumentException("no key was given; nothing was changed");
        }
        setup.SetLive(layout, new ModderLords.Core.Reports.LiveServerMark(server, revision), key, endpoint, opts.GetValueOrDefault("notice"));
        Console.WriteLine($"[remote] Live Server {server}, revision {revision}: the machine reports each run, sends the logs after a crash, and says every 2 minutes whether the server is up");
        return 0;
    }

    private static int Servers(string? name)
    {
        var hosts = name is null ? RemoteHosts.All() : RemoteHosts.Find(name) is { } one ? [one] : [];
        if (hosts.Count == 0) return Fail(name is null ? "no Linux machine was added on this PC" : $"no remote host named {name}");
        var failed = 0;
        foreach (var host in hosts)
        {
            Console.WriteLine($"{host.Name} ({host.Describe()})");
            try
            {
                foreach (var s in RemoteServerList.Read(host))
                    Console.WriteLine($"  {s.Name,-32} {(s.Serving ? "up" + (s.Players is { } n ? $", {n} playing" : "") : s.Running ? "starting" : "stopped"),-18} port {s.JoinPort?.ToString() ?? "?"}{(s.Live ? "  Live Server" : "")}");
            }
            catch (Exception ex) { Console.WriteLine("  could not be reached: " + ex.Message); failed = 1; }
        }
        return failed;
    }

    private static int Status(LinuxServerSetup setup, RemoteLayout layout, RemoteShell shell)
    {
        var state = shell.Run($"systemctl is-active {layout.Unit}").Output.Trim();
        Console.WriteLine($"{layout.Unit}: {state}");
        var serving = shell.Run($"grep -a -c 'SERVING' {RemoteShell.Quote(layout.Log)} 2>/dev/null").Output.Trim();
        if (state == "active") Console.WriteLine(serving is "0" or "" ? "not serving yet" : "serving");
        var usage = shell.Run($"pid=$(systemctl show -p MainPID --value {layout.Unit}); [ \"$pid\" != 0 ] && ps -o %cpu=,rss= -p $pid");
        if (usage.Ok && usage.Output.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var cpu, var rss])
            Console.WriteLine($"cpu {cpu}%, memory {long.Parse(rss) / 1024} MB");
        return 0;
    }

    private static async Task<int> Logs(RemoteLayout layout, RemoteShell shell, bool follow, int lines)
    {
        var command = follow ? $"tail -n {lines} -F {RemoteShell.Quote(layout.Log)}" : $"tail -n {lines} {RemoteShell.Quote(layout.Log)}";
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
        try { await shell.RunStreamingAsync(command, Console.WriteLine, cancel.Token); }
        catch (OperationCanceledException) { }
        return 0;
    }

    private static Profile LoadProfile(Dictionary<string, string> opts)
    {
        var name = opts.GetValueOrDefault("profile") ?? throw new ArgumentException("needs --profile NAME");
        return ProfileStore.Load(name) ?? throw new ArgumentException("no profile named " + name);
    }

    private static int Report(RemoteResult result, string ok)
    {
        if (result.Ok) { Console.WriteLine(ok); return 0; }
        Console.Error.WriteLine((result.Error.Length > 0 ? result.Error : result.Output).Trim());
        return 1;
    }

    private static int Fail(string message) { Console.Error.WriteLine(message); return 2; }

    private static string ReadSecret(string prompt)
    {
        Console.Write(prompt);
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        var chars = new List<char>();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (chars.Count > 0) chars.RemoveAt(chars.Count - 1); continue; }
            chars.Add(key.KeyChar);
        }
        Console.WriteLine();
        return new string(chars.ToArray());
    }
}
