using ConflictStudio.Core;
using System.Security.Cryptography;

namespace ConflictStudio.Core.Tests;

[TestClass]
public sealed class ArchiveOrderTests
{
    [TestMethod]
    public void ScanUsesFilenameOrderWhenModlistDoesNotExist()
    {
        using ArchiveDirectory directory = new();
        directory.Write("zeta.archive", "zeta");
        directory.Write("Alpha.archive", "alpha");

        ArchiveOrderObservation observation = ArchiveOrderScanner.Scan("standard", directory.Path);

        CollectionAssert.AreEqual(Alphabetical, observation.EffectiveOrder);
        Assert.IsNull(observation.OrderFileSha256);
    }

    [TestMethod]
    public void ScanUsesACompleteModlistOrder()
    {
        using ArchiveDirectory directory = new();
        directory.Write("zeta.archive", "zeta");
        directory.Write("Alpha.archive", "alpha");
        directory.Write("modlist.txt", "zeta.archive\r\nAlpha.archive\r\n");

        ArchiveOrderObservation observation = ArchiveOrderScanner.Scan("standard", directory.Path);

        CollectionAssert.AreEqual(Explicit, observation.EffectiveOrder);
        Assert.IsNotNull(observation.OrderFileSha256);
    }

    [TestMethod]
    public void PreviewRejectsAnOrderThatOmitsAnArchive()
    {
        ArchiveOrderObservation observation = new("standard", @"C:\\fixture", null, [Fingerprint("Alpha.archive", 'a'), Fingerprint("zeta.archive", 'b')], Alphabetical);

        ArchiveOrderException exception = Assert.ThrowsExactly<ArchiveOrderException>(() => ArchiveOrderPlanner.CreatePreview(observation, ["zeta.archive"]));

        StringAssert.Contains(exception.Message, "exactly once");
    }

    [TestMethod]
    public void ApplyBacksUpAndReplacesAnUnchangedOrderFile()
    {
        using ArchiveDirectory directory = new();
        directory.Write("Alpha.archive", "alpha");
        directory.Write("zeta.archive", "zeta");
        directory.Write("modlist.txt", "Alpha.archive\r\nzeta.archive\r\n");
        ArchiveOrderObservation observation = ArchiveOrderScanner.Scan("standard", directory.Path);
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, Explicit);

        ArchiveOrderApplyResult result = new ArchiveOrderWriter(() => new DateTimeOffset(2026, 8, 25, 16, 0, 0, TimeSpan.Zero), NoProcesses).Apply(preview);

        Assert.IsTrue(result.Verified);
        Assert.IsTrue(File.Exists(result.BackupPath!));
        Assert.AreEqual("zeta.archive\r\nAlpha.archive\r\n", File.ReadAllText(System.IO.Path.Combine(directory.Path, "modlist.txt")));
    }

    [TestMethod]
    public void ApplyReordersArchiveSlotsWithoutRemovingManagerOwnedLines()
    {
        using ArchiveDirectory directory = new();
        directory.Write("Alpha.archive", "alpha");
        directory.Write("zeta.archive", "zeta");
        directory.Write("modlist.txt", "Alpha.archive\r\nshared.archive.xl\r\nzeta.archive\r\n");
        ArchiveOrderObservation observation = ArchiveOrderScanner.Scan("standard", directory.Path);
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, Explicit);

        new ArchiveOrderWriter(() => DateTimeOffset.UtcNow, NoProcesses).Apply(preview);

        CollectionAssert.AreEqual(Alphabetical, observation.EffectiveOrder);
        Assert.AreEqual("zeta.archive\r\nshared.archive.xl\r\nAlpha.archive\r\n", File.ReadAllText(Path.Combine(directory.Path, "modlist.txt")));
    }

    [TestMethod]
    public void ManagedObservationIgnoresNonArchiveManagerLines()
    {
        using ArchiveDirectory directory = new();
        directory.Write("Alpha.archive", "alpha");
        directory.Write("zeta.archive", "zeta");
        directory.Write("modlist.txt", "zeta.archive\r\nhelper.archive.xl\r\nAlpha.archive\r\n");
        string alphaPath = Path.Combine(directory.Path, "Alpha.archive");
        string zetaPath = Path.Combine(directory.Path, "zeta.archive");
        string orderPath = Path.Combine(directory.Path, "modlist.txt");
        Mo2ArchiveProfile profile = new("Standard", "profile.txt", [new Mo2Archive("Alpha", "Alpha.archive", alphaPath, 5, Fingerprint("Alpha.archive", 'a').Sha256), new Mo2Archive("Zeta", "zeta.archive", zetaPath, 4, Fingerprint("zeta.archive", 'b').Sha256)], Alphabetical);

        ArchiveOrderObservation observation = ManagedArchiveOrderObserver.Observe(profile, new Mo2ArchiveWriteTarget(orderPath));

        CollectionAssert.AreEqual(Explicit, observation.EffectiveOrder);
    }

    [TestMethod]
    public void ReadOnlyObservationKeepsTheScannedOrderWhenTheManagedFileIsIncomplete()
    {
        using ArchiveDirectory directory = new();
        directory.Write("Alpha.archive", "alpha");
        directory.Write("zeta.archive", "zeta");
        directory.Write("modlist.txt", "Alpha.archive\r\n");
        string alphaPath = Path.Combine(directory.Path, "Alpha.archive");
        string zetaPath = Path.Combine(directory.Path, "zeta.archive");
        string orderPath = Path.Combine(directory.Path, "modlist.txt");
        Mo2ArchiveProfile profile = new("Standard", "profile.txt", [new Mo2Archive("Alpha", "Alpha.archive", alphaPath, 5, Fingerprint("Alpha.archive", 'a').Sha256), new Mo2Archive("Zeta", "zeta.archive", zetaPath, 4, Fingerprint("zeta.archive", 'b').Sha256)], Alphabetical);

        ArchiveOrderObservation observation = ManagedArchiveOrderObserver.Observe(profile, new Mo2ArchiveWriteTarget(orderPath, "Vortex", ModManagerKind.Vortex, WriteBlockedReason: "Incomplete order"), true);

        CollectionAssert.AreEqual(Alphabetical, observation.EffectiveOrder);
    }

    [TestMethod]
    public void ManagedApplyRemovesStaleArchivesAndPreservesManagerOwnedLines()
    {
        using ArchiveDirectory directory = new();
        directory.Write("Alpha.archive", "alpha");
        directory.Write("zeta.archive", "zeta");
        directory.Write("modlist.txt", "Alpha.archive\r\nstale.archive\r\nhelper.archive.xl\r\nzeta.archive\r\n");
        string alphaPath = Path.Combine(directory.Path, "Alpha.archive");
        string zetaPath = Path.Combine(directory.Path, "zeta.archive");
        string orderPath = Path.Combine(directory.Path, "modlist.txt");
        Mo2ArchiveProfile profile = new("Standard", "profile.txt", [new Mo2Archive("Alpha", "Alpha.archive", alphaPath, 5, Fingerprint("Alpha.archive", 'a').Sha256), new Mo2Archive("Zeta", "zeta.archive", zetaPath, 4, Fingerprint("zeta.archive", 'b').Sha256)], Alphabetical);
        ArchiveOrderObservation observation = ManagedArchiveOrderObserver.Observe(profile, new Mo2ArchiveWriteTarget(orderPath));
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, Explicit);

        new ArchiveOrderWriter(() => DateTimeOffset.UtcNow, NoProcesses).Apply(preview);

        Assert.AreEqual("zeta.archive\r\nAlpha.archive\r\nhelper.archive.xl\r\n", File.ReadAllText(orderPath));
    }

    [TestMethod]
    [DataRow("archive-order.txt", ModManagerKind.Mo2, true)]
    [DataRow("archive-order/modlist.txt", ModManagerKind.Mo2, true)]
    [DataRow("legacy-order/modlist.txt", ModManagerKind.Mo2, false)]
    [DataRow("archive-order/modlist.txt", ModManagerKind.Vortex, false)]
    public void ManagedApplyPreservesInactiveArchivesOnlyInTheMo2ProfilesOwnOrder(string targetRelativePath, ModManagerKind managerKind, bool preserveInactive)
    {
        using ArchiveWorkspaceFixture fixture = new();
        string target = Path.Combine(Path.GetDirectoryName(fixture.Profile)!, targetRelativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "Beta.archive\nDisabled.archive\nAlpha.archive\n");
        Mo2ArchiveProfile profile = Mo2ArchiveProfileScanner.ScanInstance(fixture.Root, fixture.Profile);
        Mo2ArchiveWriteTarget destination = new(target, ManagerKind: managerKind);
        if (targetRelativePath == "legacy-order/modlist.txt")
        {
            Assert.IsNotNull(ManagedArchiveOrderObserver.Observe(profile, destination).WriteBlockedReason);
            profile = profile with { OrderEvidence = null };
        }
        ArchiveOrderObservation observation = ManagedArchiveOrderObserver.Observe(profile, destination);
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, ["Alpha.archive", "Beta.archive"]);

        new ArchiveOrderWriter(() => DateTimeOffset.UtcNow, NoProcesses).Apply(preview);

        Assert.AreEqual(preserveInactive, observation.PreserveInactiveArchives);
        Assert.AreEqual(preserveInactive ? "Alpha.archive\r\nDisabled.archive\r\nBeta.archive\r\n" : "Alpha.archive\r\nBeta.archive\r\n", File.ReadAllText(target));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MigrationRejectsAnInheritedOrderChangedBeforeCommit(bool changeDuringCommit)
    {
        using ArchiveWorkspaceFixture fixture = new();
        string legacyPath = Path.Combine(Path.GetDirectoryName(fixture.Profile)!, "archive-order", "modlist.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        File.WriteAllText(legacyPath, "Beta.archive\nDisabled.archive\nAlpha.archive\n");
        Mo2ArchiveProfile profile = Mo2ArchiveProfileScanner.ScanInstance(fixture.Root, fixture.Profile);
        Mo2ArchiveWriteTarget target = Mo2ArchiveWriteTargetResolver.Resolve(fixture.Root, profile.OrderEvidence);
        ArchiveOrderObservation observation = ManagedArchiveOrderObserver.Observe(profile, target);
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, ["Alpha.archive", "Beta.archive"]);
        ArchiveOrderWriter writer = new(() => DateTimeOffset.UtcNow, NoProcesses);
        if (!changeDuringCommit) File.AppendAllText(legacyPath, "# concurrent edit\n");

        Assert.Throws<ProfileInputChangedException>(() => writer.Apply(preview, observation.Archives, () =>
        {
            if (changeDuringCommit) File.AppendAllText(legacyPath, "# concurrent edit\n");
            return observation.Archives;
        }));

        Assert.IsNull(observation.OrderFileSha256);
        Assert.AreEqual("archive-order.txt", observation.OrderFileName);
        Assert.IsFalse(File.Exists(target.ModlistPath));
        Assert.IsFalse(Directory.Exists(fixture.BackupDirectory));
        StringAssert.Contains(File.ReadAllText(legacyPath), "concurrent edit");
    }

    [TestMethod]
    public void CanonicalProfileBackupUsesItsOwnDirectoryAndNeverOverwritesAnExistingBackup()
    {
        using ArchiveWorkspaceFixture fixture = new();
        string targetPath = Mo2ProfileArchiveOrder.Resolve(fixture.Root, fixture.Profile);
        byte[] original = System.Text.Encoding.UTF8.GetBytes("Beta.archive\nAlpha.archive\n");
        File.WriteAllBytes(targetPath, original);
        DateTimeOffset timestamp = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);
        string backupPath = Path.Combine(fixture.BackupDirectory, "archive-order.txt.20261028120000000.bak");
        Directory.CreateDirectory(fixture.BackupDirectory);
        File.WriteAllText(backupPath, "existing backup");
        Mo2ArchiveProfile profile = Mo2ArchiveProfileScanner.ScanInstance(fixture.Root, fixture.Profile);
        ArchiveOrderObservation observation = ManagedArchiveOrderObserver.Observe(profile, Mo2ArchiveWriteTargetResolver.ResolveProfile(fixture.Root, fixture.Profile));
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, ["Alpha.archive", "Beta.archive"]);

        Assert.Throws<ArchiveOrderException>(() => new ArchiveOrderWriter(() => timestamp, NoProcesses).Apply(preview));

        CollectionAssert.AreEqual(original, File.ReadAllBytes(targetPath));
        Assert.AreEqual("existing backup", File.ReadAllText(backupPath));
        Assert.AreEqual(0, Directory.GetFiles(Path.GetDirectoryName(targetPath)!, "*.bak").Length);
    }

    [TestMethod]
    public void ApplyCreatesAMissingManagedTargetDirectory()
    {
        using ArchiveDirectory directory = new();
        string targetDirectory = System.IO.Path.Combine(directory.Path, "overwrite", "archive", "pc", "mod");
        ArchiveOrderObservation observation = new("standard", targetDirectory, null, [Fingerprint("Alpha.archive", 'a'), Fingerprint("zeta.archive", 'b')], Alphabetical);
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, Explicit);

        ArchiveOrderApplyResult result = new ArchiveOrderWriter(() => new DateTimeOffset(2026, 8, 25, 16, 0, 0, TimeSpan.Zero), NoProcesses).Apply(preview);

        Assert.IsTrue(result.Verified);
        Assert.IsTrue(File.Exists(System.IO.Path.Combine(targetDirectory, "modlist.txt")));
    }

    [TestMethod]
    public void ApplyRejectsWhileTheGameIsRunning()
    {
        using ArchiveDirectory directory = new();
        ArchiveOrderObservation observation = new("standard", directory.Path, null, [Fingerprint("Alpha.archive", 'a'), Fingerprint("zeta.archive", 'b')], Alphabetical);
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, Explicit);
        ArchiveOrderWriter writer = new(() => DateTimeOffset.UtcNow, () => ["Cyberpunk2077"]);

        ArchiveOrderException exception = Assert.ThrowsExactly<ArchiveOrderException>(() => writer.Apply(preview));

        StringAssert.Contains(exception.Message, "running");
    }

    [TestMethod]
    public void ApplyRechecksTheGameProcessAfterOwningTheOrderLock()
    {
        using ArchiveDirectory directory = new();
        ArchiveOrderObservation observation = new("standard", directory.Path, null, [Fingerprint("Alpha.archive", 'a'), Fingerprint("zeta.archive", 'b')], Alphabetical);
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, Explicit);
        int checks = 0;
        ArchiveOrderWriter writer = new(() => DateTimeOffset.UtcNow, () => ++checks == 1 ? [] : ["Cyberpunk2077"]);

        ArchiveOrderException exception = Assert.ThrowsExactly<ArchiveOrderException>(() => writer.Apply(preview));

        StringAssert.Contains(exception.Message, "running");
        Assert.IsFalse(File.Exists(Path.Combine(directory.Path, "modlist.txt")));
    }

    [TestMethod]
    public void ApplyAllowsModOrganizerToRemainOpen()
    {
        using ArchiveDirectory directory = new();
        ArchiveOrderObservation observation = new("standard", directory.Path, null, [Fingerprint("Alpha.archive", 'a'), Fingerprint("zeta.archive", 'b')], Alphabetical);
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, Explicit);
        ArchiveOrderWriter writer = new(() => DateTimeOffset.UtcNow, () => ["ModOrganizer"]);

        ArchiveOrderApplyResult result = writer.Apply(preview);

        Assert.IsTrue(result.Verified);
        Assert.AreEqual("zeta.archive\r\nAlpha.archive\r\n", File.ReadAllText(Path.Combine(directory.Path, "modlist.txt")));
    }

    [TestMethod]
    public void UndoRejectsWhileTheGameIsRunning()
    {
        using ArchiveDirectory directory = new();
        directory.Write("Alpha.archive", "alpha");
        directory.Write("zeta.archive", "zeta");
        directory.Write("modlist.txt", "Alpha.archive\r\nzeta.archive\r\n");
        bool gameRunning = false;
        ArchiveOrderObservation observation = ArchiveOrderScanner.Scan("standard", directory.Path);
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, Explicit);
        ArchiveOrderWriter writer = new(() => DateTimeOffset.UtcNow, () => gameRunning ? ["Cyberpunk2077"] : []);
        ArchiveOrderApplyResult result = writer.Apply(preview);
        gameRunning = true;

        Assert.ThrowsExactly<ArchiveOrderException>(() => writer.RestorePrevious(result, Path.Combine(directory.Path, "modlist.txt")));
        Assert.AreEqual("zeta.archive\r\nAlpha.archive\r\n", File.ReadAllText(Path.Combine(directory.Path, "modlist.txt")));
    }

    [TestMethod]
    public void UndoRejectsWhileAnotherProcessOwnsTheOrderLock()
    {
        using ArchiveDirectory directory = new();
        string orderPath = Path.Combine(directory.Path, "modlist.txt");
        directory.Write("modlist.txt", "zeta.archive\r\nAlpha.archive\r\n");
        string backupPath = orderPath + ".bak";
        File.WriteAllText(backupPath, "Alpha.archive\r\nzeta.archive\r\n");
        ArchiveOrderApplyResult result = new(backupPath, true, true, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(orderPath))));
        using FileStream operationLock = new(orderPath + ".conflictstudio.lock", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

        Assert.ThrowsExactly<ArchiveOrderException>(() => new ArchiveOrderWriter(() => DateTimeOffset.UtcNow, NoProcesses).RestorePrevious(result, orderPath));
        Assert.AreEqual("zeta.archive\r\nAlpha.archive\r\n", File.ReadAllText(orderPath));
    }

    [TestMethod]
    public void FailedPostWriteVerificationRestoresThePreviousBytes()
    {
        using ArchiveDirectory directory = new();
        directory.Write("Alpha.archive", "alpha");
        directory.Write("zeta.archive", "zeta");
        string orderPath = Path.Combine(directory.Path, "modlist.txt");
        directory.Write("modlist.txt", "Alpha.archive\r\nzeta.archive\r\n");
        byte[] before = File.ReadAllBytes(orderPath);
        ArchiveOrderObservation observation = ArchiveOrderScanner.Scan("standard", directory.Path);
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, Explicit);
        int orderReads = 0;
        ArchiveOrderWriter writer = new(() => DateTimeOffset.UtcNow, NoProcesses, path => string.Equals(path, orderPath, StringComparison.OrdinalIgnoreCase) && ++orderReads >= 2 ? [0xFF] : File.ReadAllBytes(path));

        ArchiveOrderException exception = Assert.ThrowsExactly<ArchiveOrderException>(() => writer.Apply(preview));

        StringAssert.Contains(exception.Message, "concurrent edit was preserved");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(orderPath));
    }

    [TestMethod]
    public void ApplyRejectsAnUnverifiedBackupBeforeReplacingTheOrder()
    {
        using ArchiveDirectory directory = new();
        directory.Write("Alpha.archive", "alpha");
        directory.Write("zeta.archive", "zeta");
        string orderPath = Path.Combine(directory.Path, "modlist.txt");
        directory.Write("modlist.txt", "Alpha.archive\r\nzeta.archive\r\n");
        byte[] before = File.ReadAllBytes(orderPath);
        ArchiveOrderObservation observation = ArchiveOrderScanner.Scan("standard", directory.Path);
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, Explicit);
        ArchiveOrderWriter writer = new(() => DateTimeOffset.UtcNow, NoProcesses, path => path.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ? [0xFF] : File.ReadAllBytes(path));

        ArchiveOrderException exception = Assert.ThrowsExactly<ArchiveOrderException>(() => writer.Apply(preview));

        StringAssert.Contains(exception.Message, "backup");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(orderPath));
    }

    [TestMethod]
    public void VerificationFailureDoesNotOverwriteAConcurrentPostWriteEdit()
    {
        using ArchiveDirectory directory = new();
        directory.Write("Alpha.archive", "alpha");
        directory.Write("zeta.archive", "zeta");
        string orderPath = Path.Combine(directory.Path, "modlist.txt");
        directory.Write("modlist.txt", "Alpha.archive\r\nzeta.archive\r\n");
        ArchiveOrderObservation observation = ArchiveOrderScanner.Scan("standard", directory.Path);
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, Explicit);
        int orderReads = 0;
        ArchiveOrderWriter writer = new(() => DateTimeOffset.UtcNow, NoProcesses, path =>
        {
            if (!string.Equals(path, orderPath, StringComparison.OrdinalIgnoreCase) || ++orderReads == 1) return File.ReadAllBytes(path);
            File.WriteAllText(orderPath, "concurrent.archive\r\n");
            return [0xFF];
        });

        ArchiveOrderException exception = Assert.ThrowsExactly<ArchiveOrderException>(() => writer.Apply(preview));

        StringAssert.Contains(exception.Message, "concurrent edit was preserved");
        Assert.AreEqual("concurrent.archive\r\n", File.ReadAllText(orderPath));
    }

    [TestMethod]
    public void ApplyRejectsWhenTheArchiveInventoryChangedAfterPreview()
    {
        using ArchiveDirectory directory = new();
        ArchiveFingerprint[] observed = [Fingerprint("Alpha.archive", 'a'), Fingerprint("zeta.archive", 'b')];
        ArchiveOrderObservation observation = new("standard", directory.Path, null, observed, Alphabetical);
        ArchiveOrderPreview preview = ArchiveOrderPlanner.CreatePreview(observation, Explicit);
        ArchiveFingerprint[] changed = [Fingerprint("Alpha.archive", 'c'), Fingerprint("zeta.archive", 'b')];
        ArchiveOrderWriter writer = new(() => DateTimeOffset.UtcNow, NoProcesses);

        ArchiveOrderException exception = Assert.ThrowsExactly<ArchiveOrderException>(() => writer.Apply(preview, changed));

        StringAssert.Contains(exception.Message, "inventory changed");
    }

    private static readonly string[] Alphabetical = ["Alpha.archive", "zeta.archive"];

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ProfileOrderRemovalRevalidatesTheInheritedSourceAndAnyNewHigherPriorityFile(bool higherPriority)
    {
        using ArchiveWorkspaceFixture fixture = new();
        Mo2ArchiveWriteTarget target = Mo2ArchiveWriteTargetResolver.ResolveProfile(fixture.Root, fixture.Profile);
        File.WriteAllText(target.ModlistPath, "Alpha.archive\nBeta.archive\n");
        var profile = Mo2ArchiveProfileScanner.ScanInstance(fixture.Root, fixture.Profile);
        var inherited = profile.OrderEvidence!.InheritedOrder!;
        Assert.AreEqual(fixture.Seed, inherited.Evidence.SourcePath);
        var observation = ManagedArchiveOrderObserver.Observe(profile, target);
        var remove = ArchiveOrderPlanner.CreatePreview(observation, inherited.Order) with { RemoveOverride = true };
        var writer = new ArchiveOrderWriter(() => DateTimeOffset.UtcNow, NoProcesses);
        Assert.Throws<ProfileInputChangedException>(() => writer.Apply(remove, observation.Archives, () =>
        {
            if (higherPriority)
            {
                string overwrite = Directory.CreateDirectory(Path.Combine(fixture.Root, "overwrite", "archive", "pc", "mod")).FullName;
                File.Copy(fixture.Seed, Path.Combine(overwrite, "modlist.txt"));
            }
            else File.AppendAllText(fixture.Seed, "New.archive\n");
            return observation.Archives;
        }));
        Assert.AreEqual("Alpha.archive\nBeta.archive\n", File.ReadAllText(target.ModlistPath));
    }

    [TestMethod]
    public void UndoOfPinnedInheritedProfileOrderRefusesAChangedSource()
    {
        using ArchiveWorkspaceFixture fixture = new();
        var profile = Mo2ArchiveProfileScanner.ScanInstance(fixture.Root, fixture.Profile);
        Mo2ArchiveWriteTarget target = Mo2ArchiveWriteTargetResolver.ResolveProfile(fixture.Root, fixture.Profile);
        var observation = ManagedArchiveOrderObserver.Observe(profile, target);
        var writer = new ArchiveOrderWriter(() => DateTimeOffset.UtcNow, NoProcesses);
        var result = writer.Apply(ArchiveOrderPlanner.CreatePreview(observation, profile.EffectiveOrder));
        byte[] saved = File.ReadAllBytes(target.ModlistPath);
        File.WriteAllText(fixture.Seed, "Alpha.archive\nBeta.archive\n");
        Assert.Throws<ProfileInputChangedException>(() => writer.RestorePrevious(result, target.ModlistPath));
        CollectionAssert.AreEqual(saved, File.ReadAllBytes(target.ModlistPath));
        Assert.AreEqual("Alpha.archive\nBeta.archive\n", File.ReadAllText(fixture.Seed));
    }

    [TestMethod]
    public void ManualDefaultCanBePinnedAndRemovedWithoutLosingTheOriginalBytes()
    {
        using ArchiveDirectory game = new();
        string root = Directory.CreateDirectory(Path.Combine(game.Path, "archive", "pc", "mod")).FullName;
        string orderPath = Path.Combine(root, "modlist.txt");
        File.WriteAllText(Path.Combine(root, "A.archive"), "archive");
        Mo2ArchiveWriteTarget target = new(orderPath, "Game directory", ModManagerKind.Manual);
        var writer = new ArchiveOrderWriter(() => DateTimeOffset.UtcNow, NoProcesses);
        var original = ManualArchiveProfileScanner.Scan(game.Path);
        Assert.AreEqual(ArchiveOrderEvidenceKind.FilenameFallback, original.OrderEvidence!.Kind);
        Assert.IsFalse(File.Exists(orderPath));
        var observation = ManagedArchiveOrderObserver.Observe(original, target);
        var pin = ArchiveOrderPlanner.CreatePreview(observation, observation.EffectiveOrder);
        var result = writer.Apply(pin);
        Assert.IsFalse(result.TargetPreviouslyExisted);
        Assert.AreEqual("A.archive\r\n", File.ReadAllText(orderPath));
        writer.RestorePrevious(result, orderPath);
        Assert.IsFalse(File.Exists(orderPath));
        byte[] raw = "\uFEFF# mention B.archive\na.archive\n"u8.ToArray();
        File.WriteAllBytes(orderPath, raw);
        var profile = ManualArchiveProfileScanner.Scan(game.Path);
        Assert.AreEqual("A.archive", profile.EffectiveOrder.Single());
        Assert.IsEmpty(profile.OrderEvidence!.IgnoredEntries);
        var beforeRemoval = ManagedArchiveOrderObserver.Observe(profile, target);
        var remove = ArchiveOrderPlanner.CreatePreview(beforeRemoval, profile.OrderEvidence.InheritedOrder!.Order) with { RemoveOverride = true };
        var removed = writer.Apply(remove);
        Assert.IsTrue(removed.RemovedOverride);
        Assert.IsFalse(File.Exists(orderPath));
        CollectionAssert.AreEqual(raw, File.ReadAllBytes(removed.BackupPath!));
        Assert.AreEqual(ArchiveOrderEvidenceKind.FilenameFallback, ManualArchiveProfileScanner.Scan(game.Path).OrderEvidence!.Kind);
        writer.RestorePrevious(removed, orderPath);
        CollectionAssert.AreEqual(raw, File.ReadAllBytes(orderPath));
    }

    [TestMethod]
    [DataRow("external")]
    [DataRow("backup")]
    [DataRow("during")]
    public void RestoreRemovedOrderRefusesConcurrentChanges(string phase)
    {
        using ArchiveDirectory order = new();
        order.Write("A.archive", "content");
        order.Write("modlist.txt", "A.archive\n");
        string path = Path.Combine(order.Path, "modlist.txt");
        var observation = ArchiveOrderScanner.Scan("manual", order.Path);
        var writer = new ArchiveOrderWriter(() => DateTimeOffset.UtcNow, NoProcesses);
        var result = writer.Apply(ArchiveOrderPlanner.CreatePreview(observation, observation.EffectiveOrder) with { RemoveOverride = true });
        if (phase == "external") File.WriteAllText(path, "outside edit");
        if (phase == "backup") File.WriteAllText(result.BackupPath!, "backup changed");
        Assert.Throws<ArchiveOrderException>(() => writer.RestorePrevious(result, path, () =>
        {
            if (phase == "during") File.WriteAllText(path, "outside edit");
        }));
        if (phase == "backup") Assert.IsFalse(File.Exists(path));
        else Assert.AreEqual("outside edit", File.ReadAllText(path));
    }

    [TestMethod]
    public void LegacyParsingDistinguishesNativeOrderIncompleteListsAndInvalidInputs()
    {
        using ArchiveDirectory game = new();
        string path = Path.Combine(game.Path, "modlist.txt");
        string[] names = ["z.archive", "2.archive", "10.archive", "A.archive", "#first.archive"];
        var native = LegacyArchiveOrder.Resolve(names, "Game directory", path, null);
        Assert.AreEqual("#first.archive,10.archive,2.archive,A.archive,z.archive", string.Join(',', native.Order));
        Assert.IsEmpty(native.Evidence.UnlistedArchives);
        var partial = LegacyArchiveOrder.Resolve(names, "Game directory", path, "\uFEFFz.archive\n#first.archive\na.archive\nmissing.archive\nother.xl\n"u8.ToArray());
        Assert.AreEqual("z.archive,#first.archive,A.archive,10.archive,2.archive", string.Join(',', partial.Order));
        Assert.AreEqual("10.archive,2.archive", string.Join(',', partial.Evidence.UnlistedArchives));
        Assert.AreEqual("missing.archive", partial.Evidence.IgnoredEntries.Single());
        var duplicate = LegacyArchiveOrder.Resolve(names, "Game directory", path, "A.archive\na.archive\n"u8.ToArray());
        Assert.AreEqual(ArchiveOrderEvidenceKind.Unresolved, duplicate.Evidence.Kind);
        Assert.IsTrue(duplicate.Evidence.IsRepairableLegacyOrder);
        foreach (byte[] content in new byte[][] { [], "absent.archive\n"u8.ToArray() })
        {
            var empty = LegacyArchiveOrder.Resolve(names, "Game directory", path, content);
            CollectionAssert.AreEqual(native.Order, empty.Order);
            Assert.AreEqual(path, empty.Evidence.SourcePath);
            Assert.AreEqual(0, empty.Evidence.AbsentSources.Length);
        }
        foreach (byte[] content in new byte[][] { [0xFF], [0], "../A.archive"u8.ToArray() })
        {
            var invalid = LegacyArchiveOrder.Resolve(names, "Game directory", path, content);
            Assert.AreEqual(ArchiveOrderEvidenceKind.Unresolved, invalid.Evidence.Kind);
            Assert.IsFalse(invalid.Evidence.IsRepairableLegacyOrder);
        }
    }

    [TestMethod]
    public void UnreadableOrderDoesNotPreventViewingManualArchivesOrPermitWriting()
    {
        using ArchiveDirectory game = new();
        string root = Directory.CreateDirectory(Path.Combine(game.Path, "archive", "pc", "mod")).FullName;
        string orderPath = Path.Combine(root, "modlist.txt");
        File.WriteAllText(Path.Combine(root, "A.archive"), "archive");
        File.WriteAllText(orderPath, "A.archive\n");
        using FileStream locked = File.Open(orderPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var profile = ManualArchiveProfileScanner.Scan(game.Path);
        Assert.AreEqual(ArchiveOrderEvidenceKind.Unresolved, profile.OrderEvidence!.Kind);
        var observation = ManagedArchiveOrderObserver.Observe(profile, new Mo2ArchiveWriteTarget(orderPath, "Game directory", ModManagerKind.Manual));
        Assert.AreEqual("A.archive", observation.EffectiveOrder.Single());
        Assert.IsNotNull(observation.WriteBlockedReason);
        locked.Dispose();
        Assert.Throws<ArchiveOrderException>(() => new ArchiveOrderWriter(() => DateTimeOffset.UtcNow, NoProcesses)
            .Apply(ArchiveOrderPlanner.CreatePreview(observation, observation.EffectiveOrder)));
        Assert.AreEqual("A.archive\n", File.ReadAllText(orderPath));
    }

    [TestMethod]
    public void ObservationDoesNotReplaceTheScannedOrderWithACurrentDestination()
    {
        using ArchiveDirectory game = new();
        string root = Directory.CreateDirectory(Path.Combine(game.Path, "archive", "pc", "mod")).FullName;
        string orderPath = Path.Combine(root, "modlist.txt");
        foreach (string name in Alphabetical) File.WriteAllText(Path.Combine(root, name), name);
        File.WriteAllLines(orderPath, Explicit);
        var profile = ManualArchiveProfileScanner.Scan(game.Path);
        File.WriteAllLines(orderPath, Alphabetical);
        var observation = ManagedArchiveOrderObserver.Observe(profile, new Mo2ArchiveWriteTarget(orderPath, "Game directory", ModManagerKind.Manual));
        CollectionAssert.AreEqual(Explicit, observation.EffectiveOrder);
        Assert.IsNotNull(observation.WriteBlockedReason);
        Assert.Throws<ArchiveOrderException>(() => new ArchiveOrderWriter(() => DateTimeOffset.UtcNow, NoProcesses)
            .Apply(ArchiveOrderPlanner.CreatePreview(observation, Explicit)));
        CollectionAssert.AreEqual(Alphabetical, File.ReadAllLines(orderPath));
    }
    private static readonly string[] Explicit = ["zeta.archive", "Alpha.archive"];

    private static IReadOnlyList<string> NoProcesses() => [];

    private static ArchiveFingerprint Fingerprint(string name, char hash) => new(name, 1, new string(hash, 64));

    private sealed class ArchiveDirectory : IDisposable
    {
        public ArchiveDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "conflict-studio-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Write(string name, string contents) => File.WriteAllText(System.IO.Path.Combine(Path, name), contents);

        public void Dispose() => Directory.Delete(Path, true);
    }
}
