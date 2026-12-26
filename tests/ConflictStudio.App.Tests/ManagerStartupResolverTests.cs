using ConflictStudio.App;
using ConflictStudio.Core;
using System.IO;

namespace ConflictStudio.App.Tests;

[TestClass]
public sealed class ManagerStartupResolverTests
{
    [TestMethod]
    public void MissingProfileDoesNotConsumeAnotherSelector()
    {
        foreach (string[] arguments in new[] { new[] { "app.exe", "--profile" }, ["app.exe", "--profile", "--root", "C:\\MO2"] })
        {
            ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => ApplicationLaunchOptions.Parse(arguments));
            StringAssert.Contains(error.Message, "--manager mo2 --profile current");
        }
    }

    [TestMethod]
    public void PastedIniAndLaunchUseTheConfiguredUtf8ProfileAndRejectOtherInstances()
    {
        string root = Directory.CreateTempSubdirectory("studio-instance-").FullName;
        try
        {
            string first = Path.Combine(root, "AppData", "Local", "ModOrganizer", "Cyberpunk");
            string other = Path.Combine(root, "Portable");
            foreach (string instance in new[] { first, other })
            {
                Directory.CreateDirectory(Path.Combine(instance, "data", "mods", "Alpha"));
                foreach (string name in new[] { "Other", "Café" })
                {
                    string folder = Directory.CreateDirectory(Path.Combine(instance, "data", "custom", name)).FullName;
                    File.WriteAllText(Path.Combine(folder, "modlist.txt"), "+Alpha\n");
                }
                File.WriteAllText(Path.Combine(instance, "ModOrganizer.ini"), """
                    selected_profile=@ByteArray(Caf\xc3\xa9)
                    base_directory="data"
                    profiles_directory=%BASE_DIR%/custom
                    Cyberpunk%202077%20Support%20Plugin\reverse_archive_load_order=true
                    """);
            }
            string ini = Path.Combine(first, "ModOrganizer.ini");
            Mo2ProfileWorkspaceViewModel workspace = new();
            workspace.Discover(ini);
            Mo2Profile current = workspace.SelectedProfile!;
            Assert.AreEqual("Café", current.Name);
            Assert.IsTrue(Mo2InstancePathResolver.Resolve(first).ReversesArchiveOrder);
            ManagerStartupSelection? selection = ManagerStartupResolver.ResolveMo2(new("mo2", ini, "current", null), other, Path.Combine(other, "app.exe"), new(other, "Other"));
            Assert.AreEqual(first, selection?.Root);
            Assert.AreEqual(current.Name, selection?.ProfileName);
            Assert.AreEqual(current.Name, Mo2ArchiveProfileScanner.ScanInstance(ini, current.ModlistPath).ProfileName);
            Assert.ThrowsExactly<ArchiveOrderException>(() => ProfileScanCoordinator.Scan(other, current, DateTimeOffset.UtcNow));
            Assert.ThrowsExactly<ArchiveOrderException>(() => ProfileScanCoordinator.Scan(first, current with { Name = "Other" }, DateTimeOffset.UtcNow));
            Assert.ThrowsExactly<ArchiveOrderException>(() => Mo2ArchiveProfileScanner.ScanInstance(other, current.ModlistPath));
            Assert.ThrowsExactly<ArchiveOrderException>(() => Mo2ArchiveWriteTargetResolver.ResolveProfile(other, current.ModlistPath));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void ExplicitInvalidMo2RootDoesNotFallThroughToWorkingDirectory()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-startup-explicit-invalid-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "profiles", "Current"));
            File.WriteAllText(Path.Combine(root, "profiles", "Current", "modlist.txt"), string.Empty);
            File.WriteAllText(Path.Combine(root, "ModOrganizer.ini"), "selected_profile=@ByteArray(Current)\n");
            ApplicationLaunchOptions options = ApplicationLaunchOptions.Parse(["app.exe", "--manager", "mo2", "--root", Path.Combine(root, "missing")]);

            ManagerStartupSelection? selection = ManagerStartupResolver.ResolveMo2(options, root, Path.Combine(root, "tools", "app.exe"), null);

            Assert.IsNull(selection);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ResolveDoesNotGuessBetweenMultipleMo2ProfilesWithoutSelectionEvidence()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-startup-ambiguous-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "profiles", "Alpha"));
            Directory.CreateDirectory(Path.Combine(root, "profiles", "Beta"));
            File.WriteAllText(Path.Combine(root, "profiles", "Alpha", "modlist.txt"), string.Empty);
            File.WriteAllText(Path.Combine(root, "profiles", "Beta", "modlist.txt"), string.Empty);
            File.WriteAllText(Path.Combine(root, "ModOrganizer.ini"), string.Empty);

            ManagerStartupSelection? selection = ManagerStartupResolver.ResolveMo2(ApplicationLaunchOptions.Parse(["app.exe"]), root, Path.Combine(root, "tools", "app.exe"), null);

            Assert.IsNull(selection);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ResolveRejectsExecutablePlacementUnderTheResolvedMo2ModsRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-startup-under-mods-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "profiles", "Current"));
            Directory.CreateDirectory(Path.Combine(root, "mods", "Conflict Studio"));
            File.WriteAllText(Path.Combine(root, "profiles", "Current", "modlist.txt"), string.Empty);
            File.WriteAllText(Path.Combine(root, "ModOrganizer.ini"), "selected_profile=@ByteArray(Current)\n");

            InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(() => ManagerStartupResolver.ResolveMo2(ApplicationLaunchOptions.Parse(["app.exe"]), root, Path.Combine(root, "mods", "Conflict Studio", "app.exe"), null));

            StringAssert.Contains(exception.Message, "mods directory");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ExplicitVortexLaunchReportsAMissingBridgeContext()
    {
        string path = Path.Combine(Path.GetTempPath(), "conflict-studio-missing-vortex-" + Guid.NewGuid().ToString("N"), "context.json");
        ApplicationLaunchOptions options = ApplicationLaunchOptions.Parse(["app.exe", "--manager", "vortex", "--vortex-context", path]);

        FileNotFoundException exception = Assert.ThrowsExactly<FileNotFoundException>(() => ManagerStartupResolver.ResolveVortex(options, path));

        StringAssert.Contains(exception.Message, "Vortex profile information");
    }

    [TestMethod]
    public void ParseAcceptsMO2RootAndCurrentProfileArguments()
    {
        ApplicationLaunchOptions options = ApplicationLaunchOptions.Parse(["ConflictStudio.exe", "--manager", "mo2", "--root", "D:\\MO2", "--profile", "current"]);

        Assert.AreEqual("mo2", options.Manager);
        Assert.AreEqual("D:\\MO2", options.Root);
        Assert.AreEqual("current", options.Profile);
    }

    [TestMethod]
    public void ResolveUsesDetectedSelectedProfileBeforeSavedProfile()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-startup-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "profiles", "Current"));
            Directory.CreateDirectory(Path.Combine(root, "profiles", "Old"));
            File.WriteAllText(Path.Combine(root, "profiles", "Current", "modlist.txt"), string.Empty);
            File.WriteAllText(Path.Combine(root, "profiles", "Old", "modlist.txt"), string.Empty);
            File.WriteAllText(Path.Combine(root, "ModOrganizer.ini"), "selected_profile=@ByteArray(Current)\n");
            WorkspacePreference preference = new(root, "Old");

            ManagerStartupSelection? selection = ManagerStartupResolver.ResolveMo2(ApplicationLaunchOptions.Parse(["app.exe"]), root, Path.Combine(root, "tools", "app.exe"), preference);

            Assert.IsNotNull(selection);
            Assert.AreEqual(Path.GetFullPath(root), selection.Root);
            Assert.AreEqual("Current", selection.ProfileName);
            Assert.AreEqual(Mo2LaunchEvidence.WorkingDirectory, selection.Evidence);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ResolveUsesExplicitNamedProfileInsteadOfCurrentProfile()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-startup-explicit-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "profiles", "Current"));
            Directory.CreateDirectory(Path.Combine(root, "profiles", "Authoring"));
            File.WriteAllText(Path.Combine(root, "profiles", "Current", "modlist.txt"), string.Empty);
            File.WriteAllText(Path.Combine(root, "profiles", "Authoring", "modlist.txt"), string.Empty);
            File.WriteAllText(Path.Combine(root, "ModOrganizer.ini"), "selected_profile=@ByteArray(Current)\n");
            ApplicationLaunchOptions options = ApplicationLaunchOptions.Parse(["app.exe", "--manager", "mo2", "--root", root, "--profile", "Authoring"]);

            ManagerStartupSelection? selection = ManagerStartupResolver.ResolveMo2(options, "C:\\game", "C:\\tool\\app.exe", null);

            Assert.IsNotNull(selection);
            Assert.AreEqual("Authoring", selection.ProfileName);
            Assert.AreEqual(Mo2LaunchEvidence.ExplicitRoot, selection.Evidence);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ResolveVortexUsesExplicitBridgeContextRegardlessOfExecutableLocation()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-startup-" + Guid.NewGuid().ToString("N"));
        try
        {
            string game = Path.Combine(root, "game");
            string staging = Path.Combine(root, "staging");
            Directory.CreateDirectory(game);
            Directory.CreateDirectory(staging);
            string contextPath = Path.Combine(root, "context.json");
            VortexManagerContext pending = new(1, string.Empty, DateTimeOffset.UtcNow, "profile", "Vortex Profile", game, staging, true, [], [], [], null);
            VortexManagerContext context = pending with { ContextId = VortexManagerContextStore.ComputeContextId(pending) };
            File.WriteAllText(contextPath, System.Text.Json.JsonSerializer.Serialize(context));
            ApplicationLaunchOptions options = ApplicationLaunchOptions.Parse(["app.exe", "--manager", "vortex", "--vortex-context", contextPath]);

            ManagerStartupSelection? selection = ManagerStartupResolver.ResolveVortex(options, Path.Combine(root, "missing.json"));

            Assert.IsNotNull(selection);
            Assert.AreEqual(ModManagerKind.Vortex, selection.ManagerKind);
            Assert.AreEqual("Vortex Profile", selection.ProfileName);
            Assert.AreEqual(Path.GetFullPath(contextPath), selection.ContextPath);
            Assert.AreEqual(Path.GetFullPath(game), selection.Root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ResolveManualUsesAnExplicitCyberpunkInstallation()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-manual-startup-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "archive", "pc", "content"));
            ApplicationLaunchOptions options = ApplicationLaunchOptions.Parse(["app.exe", "--manager", "manual", "--root", root]);

            ManagerStartupSelection? selection = ManagerStartupResolver.ResolveManual(options, null);

            Assert.IsNotNull(selection);
            Assert.AreEqual(ModManagerKind.Manual, selection.ManagerKind);
            Assert.AreEqual(Path.GetFullPath(root), selection.Root);
            Assert.AreEqual("Deployed game", selection.ProfileName);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
