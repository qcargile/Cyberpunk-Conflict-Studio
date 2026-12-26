using ConflictStudio.Core;
using System.IO;

namespace ConflictStudio.App;

public sealed class Mo2ProfileWorkspaceViewModel
{
    public IReadOnlyList<Mo2Profile> Profiles { get; private set; } = [];
    public Mo2Profile? SelectedProfile { get; private set; }

    public string? Root { get; private set; }
    public string? RequestedProfile { get; private set; }

    public void Discover(string mo2Root)
        => Discover(Mo2InstancePathResolver.Resolve(mo2Root), Environment.ProcessPath!, null, null);

    internal void Discover(Mo2InstancePaths paths, string executablePath, string? profile, WorkspacePreference? preference)
    {
        string relative = Path.GetRelativePath(paths.ModsRoot, Path.GetDirectoryName(Path.GetFullPath(executablePath))!);
        if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Conflict Studio cannot run from the resolved MO2 mods directory. Install it as an MO2 tool outside mods.");
        Profiles = Mo2ProfileDiscovery.Discover(paths.Root);
        Root = paths.Root;
        RequestedProfile = profile is not null && !string.Equals(profile, "current", StringComparison.OrdinalIgnoreCase) ? profile : paths.SelectedProfile;
        if (RequestedProfile is null && preference?.ManagerKind == ModManagerKind.Mo2
            && string.Equals(Mo2InstancePathResolver.InstanceDirectory(preference.Mo2Root), paths.Root, StringComparison.OrdinalIgnoreCase))
            RequestedProfile = preference.ProfileName;
        SelectedProfile = RequestedProfile is null
            ? Profiles.Count == 1 ? Profiles[0] : null
            : Profiles.FirstOrDefault(value => string.Equals(value.Name, RequestedProfile, StringComparison.OrdinalIgnoreCase));
    }
}
