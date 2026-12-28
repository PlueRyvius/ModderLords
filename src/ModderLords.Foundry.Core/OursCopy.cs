using System.ComponentModel;
using System.Text.RegularExpressions;

namespace ModderLords.Foundry;

/// <summary>Why our own module could not be fetched, in words fit to show as they are.</summary>
public sealed class OursCopyException(string message) : Exception(message);

/// <summary>The Foundry's own copy of the repository our Coop module for a mod is in, kept under
/// <c>ours\&lt;mod id&gt;</c> in the Foundry's folder. A folder on disk goes stale without anyone noticing; this copy
/// is fetched before every map and second pass. It runs the user's own git, which never prompts here: a repository
/// that git cannot already reach fails with a message. The app handles no sign-in.</summary>
public sealed partial class OursCopy(FoundryStore store, string? remoteBase = null, string? git = null)
{
    public const string GitHub = "https://github.com/";
    /// <summary>Where repositories are fetched from. The tests point it at a folder of bare repositories.</summary>
    private readonly string _base = remoteBase ?? GitHub;
    private readonly string _git = git ?? "git";
    public TimeSpan FetchTimeout { get; init; } = TimeSpan.FromMinutes(3);
    public TimeSpan CheckTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Git may not ask for anything: not at a terminal, not in a window, not through a helper program.</summary>
    private static readonly Dictionary<string, string> Quiet = new()
    {
        ["GIT_TERMINAL_PROMPT"] = "0", ["GCM_INTERACTIVE"] = "never", ["GIT_ASKPASS"] = "echo", ["SSH_ASKPASS"] = "echo",
        ["LC_ALL"] = "C",   // so git's messages are the English ones Explain reads
    };

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9_][A-Za-z0-9._-]{0,99}$")]
    private static partial Regex RepoName();
    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9._/-]{0,199}$")]
    private static partial Regex BranchName();
    [GeneratedRegex(@"^[A-Za-z0-9_.][A-Za-z0-9._ -]{0,99}$")]
    private static partial Regex PathPart();

    /// <summary>"owner/name" from that, or from the repository's https GitHub address. Empty stays empty.</summary>
    public static string Repo(string? text)
    {
        var s = (text ?? "").Trim();
        if (s.Length == 0) return "";
        foreach (var start in new[] { "https://github.com/", "https://www.github.com/", "github.com/" })
            if (s.StartsWith(start, StringComparison.OrdinalIgnoreCase)) { s = s[start.Length..]; break; }
        s = s.TrimEnd('/');
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        if (!RepoName().IsMatch(s) || s.Contains("..") || s.EndsWith('.'))
            throw new OursCopyException("The repository must be written owner/name, or as its https://github.com/owner/name address.");
        return s;
    }

    /// <summary>A branch name that is safe to hand to git. Empty, the repository's default branch, stays empty.</summary>
    public static string Branch(string? text)
    {
        var s = (text ?? "").Trim();
        if (s.Length == 0) return "";
        if (!BranchName().IsMatch(s) || s.Contains("..") || s.Contains("//") || s.EndsWith('/') || s.EndsWith('.') || s.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
            throw new OursCopyException("The branch name may hold only letters, digits, and . _ - /, and must start with a letter, a digit or _.");
        return s;
    }

    /// <summary>A folder inside the repository, with forward slashes and none at either end. Empty, the whole
    /// repository, stays empty.</summary>
    public static string Folder(string? text)
    {
        var parts = (text ?? "").Trim().Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
            if (!PathPart().IsMatch(part) || part.EndsWith(' ') || part.EndsWith('.') || part.StartsWith(".."))
                throw new OursCopyException("The folder inside the repository may hold only letters, digits, spaces, and . _ -, with / between folder names. It cannot go up with \"..\".");
        return string.Join('/', parts);
    }

    /// <summary>The one answer to "where is our own module for this mod": the fetched copy when a repository is set,
    /// else the local folder, else empty. Nothing is checked or fetched here.</summary>
    public static string Source(FoundryStore store, ModStatus mod)
    {
        if (string.IsNullOrWhiteSpace(mod.OursRepo)) return (mod.OursFolder ?? "").Trim();
        var path = Folder(mod.OursPath);
        return path.Length == 0 ? store.OursDir(mod.Id) : Path.Combine(store.OursDir(mod.Id), path.Replace('/', Path.DirectorySeparatorChar));
    }

    private string Remote(string repo) => _base + repo + ".git";
    private static string Ref(string branch) => branch.Length == 0 ? "HEAD" : "refs/heads/" + branch;

    /// <summary>Brings the copy to the tip of the mod's branch and returns the commit it is now at. The first call
    /// makes the copy: one commit deep, file contents fetched only for <see cref="ModStatus.OursPath"/>, and only that
    /// folder on disk. An empty path keeps the whole repository.</summary>
    public async Task<string> FetchAsync(ModStatus mod, CancellationToken ct = default)
    {
        var (repo, branch, path) = (Repo(mod.OursRepo), Branch(mod.OursBranch), Folder(mod.OursPath));
        if (repo.Length == 0) throw new OursCopyException("No repository is set for our own module.");
        var dir = store.OursDir(mod.Id);
        Directory.CreateDirectory(dir);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(FetchTimeout);
        var where = new Asked(repo, branch, path, FetchTimeout);

        if (!Directory.Exists(Path.Combine(dir, ".git"))) await Run(where, limit.Token, "init", "--quiet", dir);
        await Run(where, limit.Token, "-C", dir, "config", "remote.origin.url", Remote(repo));
        // No pattern file is read as "everything", so the fetch's checkout cannot bring the whole repository first.
        if (path.Length == 0) await Run(where, limit.Token, "-C", dir, "sparse-checkout", "disable");
        else await Run(where, limit.Token, "-C", dir, "sparse-checkout", "set", "--no-cone", "--", "/" + path + "/");
        await Run(where, limit.Token, "-C", dir, "fetch", "--quiet", "--depth", "1", "--filter=blob:none", "--no-tags", "--", "origin", Ref(branch));
        await Run(where, limit.Token, "-C", dir, "checkout", "--quiet", "--force", "--detach", "FETCH_HEAD");
        var commit = (await Run(where, limit.Token, "-C", dir, "rev-parse", "HEAD")).Trim();
        if (path.Length > 0 && !Directory.Exists(Source(store, mod)))
            throw new OursCopyException($"{repo} has no folder {path}{(branch.Length > 0 ? " on branch " + branch : "")}. Check the folder set for our own module.");
        return commit;
    }

    /// <summary>The commit the mod's branch is at on the remote, without fetching anything. Cheap enough to ask often.</summary>
    public async Task<string> RemoteHeadAsync(ModStatus mod, CancellationToken ct = default)
    {
        var (repo, branch) = (Repo(mod.OursRepo), Branch(mod.OursBranch));
        if (repo.Length == 0) throw new OursCopyException("No repository is set for our own module.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CheckTimeout);
        var where = new Asked(repo, branch, "", CheckTimeout);
        var output = await Run(where, limit.Token, "ls-remote", "--", Remote(repo), Ref(branch));
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        var commit = line.Split('\t', ' ')[0];
        if (commit.Length < 40) throw new OursCopyException(branch.Length > 0 ? $"{repo} has no branch named {branch}." : $"{repo} has no commits yet.");
        return commit;
    }

    private sealed record Asked(string Repo, string Branch, string Path, TimeSpan Limit);

    private async Task<string> Run(Asked asked, CancellationToken ct, params string[] args)
    {
        ProcessResult result;
        // credential.interactive is Git Credential Manager's own switch; core.askPass would otherwise outrank the environment.
        string[] all = ["-c", "credential.interactive=false", "-c", "core.askPass=echo", .. args];
        try { result = await Processes.RunAsync(_git, all, ct: ct, environment: Quiet); }
        catch (Win32Exception) { throw new OursCopyException("Git was not found on this PC. Install Git for Windows, then try again."); }
        catch (OperationCanceledException) { throw new OursCopyException($"Git did not finish within {asked.Limit.TotalSeconds:0} seconds and was stopped. Check the connection, then try again."); }
        if (result.ExitCode == 0) return result.Output;
        throw new OursCopyException(Explain(asked, result.Error));
    }

    /// <summary>Git's own words, turned into what went wrong and what to check.</summary>
    private static string Explain(Asked asked, string error)
    {
        bool Says(params string[] any) => any.Any(a => error.Contains(a, StringComparison.OrdinalIgnoreCase));
        if (Says("couldn't find remote ref", "could not find remote branch", "no such ref"))
            return asked.Branch.Length > 0 ? $"{asked.Repo} has no branch named {asked.Branch}." : $"{asked.Repo} has no commits yet.";
        if (Says("repository not found", "does not appear to be a git repository", "could not read username", "authentication failed", "terminal prompts disabled",
                "permission denied", "returned error: 403", "returned error: 404", "does not exist"))
            return $"The repository {asked.Repo} was not found, or git on this PC has no access to it. Check the name. For a private repository, sign git in to GitHub first: the Foundry never asks for a sign-in.";
        if (Says("could not resolve host", "failed to connect", "unable to access", "connection timed out", "could not connect"))
            return $"GitHub could not be reached to fetch {asked.Repo}. Check the connection, then try again.";
        var last = error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "it gave no reason";
        return $"Git could not fetch {asked.Repo}: {last}";
    }
}
