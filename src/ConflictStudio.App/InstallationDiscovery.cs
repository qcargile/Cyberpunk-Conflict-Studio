using ConflictStudio.Core;
using Microsoft.Win32;
using System.IO;

namespace ConflictStudio.App;

internal sealed record InstallationCandidate(ModManagerKind Manager, string Root, string Name, string Detail);

internal static class InstallationDiscovery
{
    public static InstallationCandidate[] Find(string workingDirectory, string executable, string instanceDirectory, string defaultContext, WorkspacePreference? saved, string? installedGame, CancellationToken token)
    {
        List<InstallationCandidate> choices = [];
        HashSet<string> roots = new(StringComparer.OrdinalIgnoreCase);
        void Add(InstallationCandidate choice)
        {
            if (roots.Add($"{choice.Manager}|{choice.Root}")) choices.Add(choice);
        }

        void Probe(Action check)
        {
            token.ThrowIfCancellationRequested();
            try { check(); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { }
        }

        void Game(string? location)
        {
            if (string.IsNullOrWhiteSpace(location)) return;
            ManagerStartupSelection? game = ManagerStartupResolver.ResolveManual(new("manual", location, null, null), null);
            if (game is not null) Add(new(ModManagerKind.Manual, game.Root, "Cyberpunk 2077", "Deployed files only. Use your manager for mod ownership."));
        }

        void Mo2(string? location)
        {
            if (string.IsNullOrWhiteSpace(location)) return;
            string directory = Mo2InstancePathResolver.InstanceDirectory(location);
            string ini = Path.Combine(directory, "ModOrganizer.ini");
            if (!File.Exists(ini)) return;
            string? game = File.ReadLines(ini).FirstOrDefault(line => line.StartsWith("gameName=", StringComparison.OrdinalIgnoreCase));
            if (game is not null && !string.Equals(game["gameName=".Length..].Trim().Trim('"'), "Cyberpunk 2077", StringComparison.OrdinalIgnoreCase)) return;
            Mo2InstancePaths paths = Mo2InstancePathResolver.Resolve(directory);
            if (Directory.Exists(paths.ProfilesRoot))
            {
                string detail = paths.SelectedProfile is null ? "Choose a profile" : $"Current profile · {paths.SelectedProfile}";
                Add(new(ModManagerKind.Mo2, paths.Root, Path.GetFileName(paths.Root), detail));
            }
            Game(paths.GameRoot);
        }

        void Vortex(string? location)
        {
            if (string.IsNullOrWhiteSpace(location) || !File.Exists(location)) return;
            Add(new(ModManagerKind.Vortex, Path.GetFullPath(location), "Vortex", "Connect to refresh the active Cyberpunk profile."));
        }

        Probe(() => Mo2(Mo2LaunchContextResolver.TryResolve(workingDirectory, executable)?.Root));
        Probe(() =>
        {
            if (saved?.ManagerKind == ModManagerKind.Mo2) Mo2(saved.Mo2Root);
            if (saved?.ManagerKind == ModManagerKind.Manual) Game(saved.Mo2Root);
            if (saved?.ManagerKind == ModManagerKind.Vortex) Vortex(saved.ContextPath);
        });
        Probe(() =>
        {
            if (!Directory.Exists(instanceDirectory)) return;
            foreach (string path in Directory.EnumerateDirectories(instanceDirectory)) Probe(() => Mo2(path));
        });
        Probe(() => Vortex(defaultContext));
        Probe(() => Game(workingDirectory));
        Probe(() => Game(installedGame));
        return choices.ToArray();
    }

    public static string? SteamGameDirectory()
    {
        try { return Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1091500", "InstallLocation", null) as string; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }
}
