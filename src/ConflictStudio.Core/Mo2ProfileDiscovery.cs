namespace ConflictStudio.Core;

public sealed record Mo2Profile(string Name, string ModlistPath)
{
    public override string ToString() => Name;
}

public static class Mo2ProfileDiscovery
{
    public static Mo2Profile[] Discover(string mo2Root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mo2Root);
        string profilesRoot = Mo2InstancePathResolver.Resolve(mo2Root).ProfilesRoot;
        if (!Directory.Exists(profilesRoot)) throw new DirectoryNotFoundException($"The MO2 profiles directory does not exist at {profilesRoot}. Choose the instance folder containing ModOrganizer.ini or check MO2 Settings > Paths.");
        return Directory.EnumerateDirectories(profilesRoot)
            .Select(path => new Mo2Profile(Path.GetFileName(path), Path.Combine(path, "modlist.txt")))
            .Where(profile => File.Exists(profile.ModlistPath))
            .OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static void RequireMembership(Mo2InstancePaths paths, string modlistPath, string? profileName = null)
    {
        string profile = Path.GetFullPath(modlistPath);
        string? directory = Path.GetDirectoryName(profile);
        if (directory is null || !string.Equals(Path.GetFileName(profile), "modlist.txt", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetDirectoryName(directory), Path.TrimEndingDirectorySeparator(paths.ProfilesRoot), StringComparison.OrdinalIgnoreCase)
            || profileName is not null && !string.Equals(Path.GetFileName(directory), profileName, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(profile))
            throw new ArchiveOrderException("Choose an existing profile inside this MO2 instance's configured profiles directory.");
    }
}
