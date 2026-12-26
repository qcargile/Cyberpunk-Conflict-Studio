using System.Text;
using System.Text.RegularExpressions;

namespace ConflictStudio.Core;

public sealed record Mo2InstancePaths(string Root, string ModsRoot, string ProfilesRoot, string OverwriteRoot, string? GameRoot, string? SelectedProfile = null, bool EnforcesArchiveOrder = false, bool ReversesArchiveOrder = false);

public static class Mo2InstancePathResolver
{
    public static Mo2InstancePaths Resolve(string mo2Root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mo2Root);
        string root = InstanceDirectory(mo2Root);
        string iniPath = Path.Combine(root, "ModOrganizer.ini");
        Dictionary<string, string> values = File.Exists(iniPath) ? Values(File.ReadAllText(iniPath)) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string baseRoot = ResolveValue(root, root, values.GetValueOrDefault("base_directory"));
        string mods = ResolveValue(root, baseRoot, values.GetValueOrDefault("mod_directory") ?? values.GetValueOrDefault("mods_directory") ?? "mods");
        string profiles = ResolveValue(root, baseRoot, values.GetValueOrDefault("profiles_directory") ?? "profiles");
        string overwrite = ResolveValue(root, baseRoot, values.GetValueOrDefault("overwrite_directory") ?? "overwrite");
        string? game = values.TryGetValue("gamePath", out string? gameValue) ? ResolveValue(root, baseRoot, gameValue) : null;
        bool enforcesArchiveOrder = bool.TryParse(values.GetValueOrDefault("Cyberpunk%202077%20Support%20Plugin\\enforce_archive_load_order"), out bool enforced) && enforced;
        bool reversesArchiveOrder = bool.TryParse(values.GetValueOrDefault("Cyberpunk%202077%20Support%20Plugin\\reverse_archive_load_order"), out bool reversed) && reversed;
        return new Mo2InstancePaths(root, mods, profiles, overwrite, game, values.GetValueOrDefault("selected_profile"), enforcesArchiveOrder, reversesArchiveOrder);
    }

    public static string InstanceDirectory(string location)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location.Trim().Trim('"')));
        return string.Equals(Path.GetFileName(path), "ModOrganizer.ini", StringComparison.OrdinalIgnoreCase) && File.Exists(path)
            ? Path.GetDirectoryName(path)! : path;
    }

    private static Dictionary<string, string> Values(string text)
    {
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Regex.Matches(text, "(?m)^(?<key>selected_profile|base_directory|mod_directory|mods_directory|profiles_directory|overwrite_directory|gamePath|Cyberpunk%202077%20Support%20Plugin\\\\(?:enforce|reverse)_archive_load_order)=(?<value>.+)$"))
        {
            string value = Unwrap(match.Groups["value"].Value.Trim());
            if (value.Length > 0) values[match.Groups["key"].Value] = value;
        }
        return values;
    }

    private static string Unwrap(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
        if (!value.StartsWith("@ByteArray(", StringComparison.Ordinal) || !value.EndsWith(')')) return value.Replace("\\\\", "\\", StringComparison.Ordinal);
        return Regex.Replace(value[11..^1], @"\\\\|(?:\\x[\da-fA-F]{1,2})+", match =>
        {
            if (match.Value == "\\\\") return "\\";
            byte[] bytes = match.Value.Split("\\x", StringSplitOptions.RemoveEmptyEntries).Select(hex => Convert.ToByte(hex, 16)).ToArray();
            return Encoding.UTF8.GetString(bytes);
        });
    }

    private static string ResolveValue(string instanceRoot, string baseRoot, string? value)
    {
        string expanded = (value ?? instanceRoot).Replace("%BASE_DIR%", baseRoot, StringComparison.OrdinalIgnoreCase);
        return Path.GetFullPath(Path.IsPathRooted(expanded) ? expanded : Path.Combine(baseRoot, expanded));
    }
}
