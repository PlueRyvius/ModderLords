using ModderLords.App.Localization;
using ModderLords.Core.Compat;
using ModderLords.Core.Profiles;

namespace ModderLords.App.ViewModels;

/// <summary>
/// One row under Compat files on the Server tab: which version of one of ModderLords' modules the profile uses
/// (<see cref="Profile.CompatVersions"/>). The one that came with ModderLords is the default, not the newest: players who
/// start the game outside ModderLords cannot follow a release and would be refused.
/// </summary>
public sealed class CompatChoice
{
    /// <summary><see cref="Value"/> is "" for the one that came with ModderLords, "newest", or a version.</summary>
    public sealed record Option(string Label, string Value);

    private readonly Profile _profile;
    private readonly Action _changed;

    public CompatChoice(Profile profile, string module, CompatReleasesFile index, Action changed)
    {
        (_profile, Module, _changed) = (profile, module, changed);
        var app = CompatReleases.Running;
        var bundled = CompatReleaseStore.Bundled(module)?.Version;
        var newest = CompatReleaseStore.NewestFor(module, index)?.Version ?? bundled;
        Options.Add(new(bundled is null ? Loc.T("The one that came with ModderLords") : Loc.F("The one that came with ModderLords ({0})", bundled), ""));
        Options.Add(new(newest is null ? Loc.T("Newest") : Loc.F("Newest (now {0})", newest), CompatReleaseStore.Newest));
        foreach (var r in index.Releases.Where(r => r.Module == module && r.Problem(app) is null)
                     .OrderByDescending(r => r.Version, Comparer<string>.Create(Core.Saves.SaveHeaderReader.CompareVersions)))
            Options.Add(new(r.Test ? Loc.F("{0} (test build)", r.Version) : r.Version, r.Version));
        // A choice that is no longer offered stays visible, so the host sees what the profile is on.
        if (Value.Length > 0 && Options.All(o => o.Value != Value))
        {
            var known = index.Find(module, Value);
            if (known is not null && Options.FirstOrDefault(o => o.Value == known.Version) is not null) _profile.UseCompatVersion(module, known.Version);
            else Options.Add(new(known?.Withdrawn is null ? Loc.F("{0} (not available)", Value) : Loc.F("{0} (withdrawn)", Value), Value));
        }
    }

    public string Module { get; }
    public List<Option> Options { get; } = [];

    public string Value
    {
        get => _profile.CompatVersionOf(Module) ?? "";
        set
        {
            // WPF writes null while the list is being replaced.
            if (value is null || value == Value) return;
            _profile.UseCompatVersion(Module, value);
            _changed();
        }
    }
}
