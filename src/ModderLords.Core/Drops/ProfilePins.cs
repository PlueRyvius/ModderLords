using ModderLords.Core.Profiles;

namespace ModderLords.Core.Drops;

/// <summary>
/// Adds installed drops to a profile: each module pinned (<see cref="ProfileMod.SourcePath"/>) to the store copy just
/// installed, and on. A mod the profile already names keeps its place in the load order and its settings; only its
/// pin moves. A new one goes at the end with the role the compatibility database gives it.
/// </summary>
public static class ProfilePins
{
    /// <summary>Returns the ids that were new to the profile.</summary>
    public static IReadOnlyList<string> Apply(Profile profile, IEnumerable<InstalledModule> installed)
    {
        var added = new List<string>();
        foreach (var m in installed)
        {
            var existing = profile.Mods.FirstOrDefault(p => p.Id.Equals(m.Id, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                existing.SourcePath = m.Folder;
                existing.Enabled = true;
                continue;
            }
            profile.Mods.Add(new ProfileMod { Id = m.Id, SourcePath = m.Folder, Enabled = true, Role = Profile.DefaultRoleFor(m.Id) });
            added.Add(m.Id);
        }
        return added;
    }
}
