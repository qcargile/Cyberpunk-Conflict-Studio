using System.Text.RegularExpressions;

namespace ConflictStudio.Core;

public static class Mo2ProfileArchiveOrder
{
    public static bool MappingEnabled(string instanceRoot) => MappingBlockedReason(instanceRoot) is null;

    internal static string? MappingBlockedReason(string instanceRoot) => MappingStatus(Mo2InstancePathResolver.Resolve(instanceRoot)).Reason;

    internal static (string? Reason, bool Unknown) MappingStatus(Mo2InstancePaths paths)
    {
        if (paths.EnforcesArchiveOrder) return ("Disable 'enforce archive load order' in MO2's Cyberpunk plugin before using a profile archive order.", false);
        Dictionary<string, string> settings = ReadPersistence(Path.Combine(paths.Root, "ModOrganizer.ini"));
        if (!PluginEnabled(settings, "Chrome & Blood Archives")) return ("Enable Chrome & Blood Archives in MO2 before saving a profile archive order.", false);
        if (!PluginEnabled(settings, "Python Proxy")) return ("Enable Python Proxy in MO2 before saving a profile archive order.", false);
        string? application = ApplicationDirectory(paths.Root);
        if (application is null) return ("Studio could not verify the MO2 application for this instance. Start MO2 with the intended profile, then scan again.", true);
        if (!File.Exists(Path.Combine(application, "plugins", "chrome_blood_archives", "__init__.py"))) return ("Install Chrome & Blood Archives in this MO2 installation before saving a profile archive order.", false);
        return (null, false);
    }

    private static string? ApplicationDirectory(string root)
    {
        if (File.Exists(Path.Combine(root, "ModOrganizer.exe")) || File.Exists(Path.Combine(root, "portable.txt"))) return root;
        string path = Path.Combine(root, "logs", "mo_interface.log");
        if (File.Exists(path))
        {
            try
            {
                using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using StreamReader reader = new(stream);
                string? application = null;
                for (int line = 0; line < 32 && reader.ReadLine() is { } text; line++)
                {
                    Match launch = Regex.Match(text, @"\] starting Mod Organizer version \S+ revision .*? in (.+), usvfs: ", RegexOptions.CultureInvariant);
                    if (launch.Success) application = launch.Groups[1].Value;
                    Match data = Regex.Match(text, @"\] data path: (.+)$", RegexOptions.CultureInvariant);
                    if (data.Success && application is [_, ':', ..] && Path.IsPathFullyQualified(application)
                        && Path.IsPathFullyQualified(data.Groups[1].Value)
                        && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(data.Groups[1].Value)), root, StringComparison.OrdinalIgnoreCase)
                        && File.Exists(Path.Combine(application, "ModOrganizer.exe"))) return Path.GetFullPath(application);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        if (string.Equals(Path.GetFileName(Path.GetDirectoryName(root)), "ModOrganizer", StringComparison.OrdinalIgnoreCase)) return null;
        return root;
    }

    public static string Resolve(string instanceRoot, string profileModlistPath)
    {
        Mo2InstancePaths paths = Mo2InstancePathResolver.Resolve(instanceRoot);
        string profile = Path.GetFullPath(profileModlistPath);
        Mo2ProfileDiscovery.RequireMembership(paths, profile);
        string target = Path.Combine(Path.GetDirectoryName(profile)!, "archive-order.txt");
        RequireNoRedirect(target);
        return target;
    }

    internal static string? Find(string instanceRoot, string profileModlistPath)
    {
        Mo2InstancePaths paths = Mo2InstancePathResolver.Resolve(instanceRoot);
        string profile = Path.GetFullPath(profileModlistPath);
        string? directory = Path.GetDirectoryName(profile);
        return string.Equals(Path.GetFileName(profile), "modlist.txt", StringComparison.OrdinalIgnoreCase)
            && directory is not null
            && string.Equals(Path.GetDirectoryName(directory), Path.TrimEndingDirectorySeparator(paths.ProfilesRoot), StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(directory, "archive-order.txt") : null;
    }

    internal static string? ResolveOverride(string instanceRoot, string path)
    {
        string full = Path.GetFullPath(path);
        string? orderDirectory = Path.GetDirectoryName(full);
        string? profileDirectory = string.Equals(Path.GetFileName(full), "archive-order.txt", StringComparison.OrdinalIgnoreCase) ? orderDirectory
            : string.Equals(Path.GetFileName(orderDirectory), "archive-order", StringComparison.OrdinalIgnoreCase) && string.Equals(Path.GetFileName(full), "modlist.txt", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(orderDirectory) : null;
        if (profileDirectory is null) return null;
        string? expected = Find(instanceRoot, Path.Combine(profileDirectory, "modlist.txt"));
        return expected is null ? null : Resolve(instanceRoot, Path.Combine(profileDirectory, "modlist.txt"));
    }

    internal static bool IsProfilePath(string profileModlistPath, string orderPath)
    {
        string profile = Path.GetFullPath(profileModlistPath);
        string directory = Path.GetDirectoryName(profile)!;
        string full = Path.GetFullPath(orderPath);
        return string.Equals(Path.GetFileName(profile), "modlist.txt", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(full, Path.Combine(directory, "archive-order.txt"), StringComparison.OrdinalIgnoreCase)
                || string.Equals(full, Path.Combine(directory, "archive-order", "modlist.txt"), StringComparison.OrdinalIgnoreCase));
    }

    internal static void RequireNoRedirect(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new ArchiveOrderException("The profile archive-order path passes through a filesystem redirect. Use a regular profile directory before saving.");
    }

    private static Dictionary<string, string> ReadPersistence(string path)
    {
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return values;
        bool persistence = false;
        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                persistence = string.Equals(line[1..^1], "PluginPersistance", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            int separator = line.IndexOf('=');
            if (!persistence || separator < 0) continue;
            string key = Uri.UnescapeDataString(line[..separator].Trim()).Replace('\\', '/');
            values[key] = line[(separator + 1)..].Trim().Trim('"');
        }
        return values;
    }

    private static bool PluginEnabled(Dictionary<string, string> settings, string name)
        => !settings.TryGetValue(name + "/enabled", out string? value) || value.Length > 0 && value != "0" && !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
}
