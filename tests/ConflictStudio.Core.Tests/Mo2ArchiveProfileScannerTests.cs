using ConflictStudio.Core;
using System.IO;

namespace ConflictStudio.Core.Tests;

[TestClass]
public sealed class Mo2ArchiveProfileScannerTests
{
    private static readonly string[] ExpectedOrder = ["Alpha.archive", "Beta.archive"];
    private static readonly string[] ExpectedTopologyOrder = ["Alpha.archive", "Manual.archive", "Overwrite.archive"];
    private static readonly string[] ManagedOrder = ["Beta.archive", "Alpha.archive"];
    private static readonly string[] UnlistedAlpha = ["Alpha.archive"];

    [TestMethod]
    public void ScanUsesFilenameOrderWhenNoArchiveModlistExists()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-profile-archives-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            WriteArchive(root, "Alpha", "Alpha.archive", "alpha");
            WriteArchive(root, "Beta", "Beta.archive", "beta");
            string profile = Path.Combine(root, "modlist.txt");
            File.WriteAllText(profile, "+Beta\n-Disabled\n+Alpha\n");

            Mo2ArchiveProfile archiveProfile = Mo2ArchiveProfileScanner.Scan(root, profile);

            CollectionAssert.AreEqual(ExpectedOrder, archiveProfile.EffectiveOrder);
            Assert.AreEqual(ArchiveOrderEvidenceKind.FilenameFallback, archiveProfile.OrderEvidence!.Kind);
            CollectionAssert.AreEqual(ManagedOrder, archiveProfile.OrderEvidence.Mo2Priority!.ProposedOrder);
            Assert.AreEqual("2 · Beta — Beta.archive", archiveProfile.OrderEvidence.Mo2Priority.Providers[0]);
            Assert.IsNull(archiveProfile.OrderEvidence.Mo2Priority.LaunchOrder);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PriorityPreviewPreservesCustomOrderAndSeparatesPluginLaunchGroups(bool reverse)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string mods = Path.Combine(root, "mods");
            WriteArchive(mods, "Alpha", "Alpha.archive", "alpha");
            WriteArchive(mods, "Alpha", "Beta.archive", "shadowed");
            WriteArchive(mods, "Beta", "Beta.archive", "beta");
            WriteArchive(mods, "Beta", "Gamma.archive", "gamma");
            string list = Path.Combine(mods, "Beta", "archive", "pc", "mod", "modlist.txt");
            const string custom = "Alpha.archive\nGamma.archive\nBeta.archive\n";
            File.WriteAllText(list, custom);
            File.WriteAllText(Path.Combine(root, "ModOrganizer.ini"), $"Cyberpunk%202077%20Support%20Plugin\\enforce_archive_load_order=true\nCyberpunk%202077%20Support%20Plugin\\reverse_archive_load_order={reverse}\n");
            string profile = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "profiles", "Main")).FullName, "modlist.txt");
            File.WriteAllText(profile, "+Beta\n+Alpha\n");
            Mo2ArchiveProfile scan = Mo2ArchiveProfileScanner.ScanInstance(root, profile);
            Mo2ArchivePriority priority = scan.OrderEvidence!.Mo2Priority!;
            CollectionAssert.AreEqual(custom.Split('\n', StringSplitOptions.RemoveEmptyEntries), scan.EffectiveOrder);
            Assert.AreEqual("Gamma.archive,Beta.archive,Alpha.archive", string.Join(',', priority.ProposedOrder));
            StringAssert.Contains(priority.Providers[1], "Beta.archive (supplied by Beta)");
            StringAssert.StartsWith(priority.LaunchOrder!.Split('\n')[1], reverse ? "Beta —" : "Alpha —");
            Assert.IsNotNull(Mo2ArchiveWriteTargetResolver.Resolve(root, scan.OrderEvidence).WriteBlockedReason);
            Assert.AreEqual(custom, File.ReadAllText(list));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ScanIncludesOverwriteAndManualArchivesInFilenameOrder()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-profile-topology-" + Guid.NewGuid().ToString("N"));
        string modsRoot = Path.Combine(root, "mods");
        string gameRoot = Path.Combine(root, "game");
        try
        {
            WriteArchive(modsRoot, "Alpha", "Alpha.archive", "alpha");
            string overwrite = Path.Combine(root, "overwrite", "archive", "pc", "mod");
            Directory.CreateDirectory(overwrite);
            File.WriteAllText(Path.Combine(overwrite, "Overwrite.archive"), "overwrite");
            string manual = Path.Combine(gameRoot, "archive", "pc", "mod");
            Directory.CreateDirectory(manual);
            File.WriteAllText(Path.Combine(manual, "Manual.archive"), "manual");
            File.WriteAllText(Path.Combine(root, "ModOrganizer.ini"), $"[General]\ngamePath=@ByteArray({gameRoot.Replace("\\", "\\\\", StringComparison.Ordinal)})\n[Plugins]\nCyberpunk%202077%20Support%20Plugin\\reverse_archive_load_order=true\n");
            string profile = Path.Combine(root, "profiles", "Standard", "modlist.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(profile)!);
            File.WriteAllText(profile, "+Alpha\n");

            Mo2ArchiveProfile result = Mo2ArchiveProfileScanner.Scan(modsRoot, profile);

            CollectionAssert.AreEqual(ExpectedTopologyOrder, result.EffectiveOrder);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ScanUsesTheHighestPriorityVirtualArchiveModlist()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-profile-managed-order-" + Guid.NewGuid().ToString("N"));
        string modsRoot = Path.Combine(root, "mods");
        try
        {
            WriteArchive(modsRoot, "High", "Alpha.archive", "alpha");
            WriteArchive(modsRoot, "Low", "Beta.archive", "beta");
            string orderRoot = Path.Combine(modsRoot, "High", "archive", "pc", "mod");
            File.WriteAllLines(Path.Combine(orderRoot, "modlist.txt"), ManagedOrder);
            string profile = Path.Combine(root, "profiles", "Standard", "modlist.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(profile)!);
            File.WriteAllText(profile, "+High\n+Low\n");

            Mo2ArchiveProfile result = Mo2ArchiveProfileScanner.ScanInstance(root, profile);

            CollectionAssert.AreEqual(ManagedOrder, result.EffectiveOrder);
            Assert.AreEqual(ArchiveOrderEvidenceKind.ManagedModlist, result.OrderEvidence!.Kind);
            Assert.AreEqual("High", result.OrderEvidence.Provider);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ScanIgnoresInactiveEntriesInAnOtherwiseCompleteManagedOrder()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-profile-inactive-order-" + Guid.NewGuid().ToString("N"));
        string modsRoot = Path.Combine(root, "mods");
        try
        {
            WriteArchive(modsRoot, "High", "Alpha.archive", "alpha");
            WriteArchive(modsRoot, "Low", "Beta.archive", "beta");
            string orderRoot = Path.Combine(modsRoot, "High", "archive", "pc", "mod");
            File.WriteAllLines(Path.Combine(orderRoot, "modlist.txt"), ["Beta.archive", "Inactive.archive", "Alpha.archive"]);
            string profile = Path.Combine(root, "profiles", "Standard", "modlist.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(profile)!);
            File.WriteAllText(profile, "+High\n+Low\n");

            Mo2ArchiveProfile result = Mo2ArchiveProfileScanner.ScanInstance(root, profile);

            CollectionAssert.AreEqual(ManagedOrder, result.EffectiveOrder);
            Assert.AreEqual(ArchiveOrderEvidenceKind.ManagedModlist, result.OrderEvidence!.Kind);
            string[] ignored = ["Inactive.archive"];
            CollectionAssert.AreEqual(ignored, result.OrderEvidence.IgnoredEntries);
            Assert.IsTrue(result.OrderEvidence.Message.Contains("inactive", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ScanUsesListedThenUnlistedOrderForAPartialManagedList()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-profile-partial-order-" + Guid.NewGuid().ToString("N"));
        string modsRoot = Path.Combine(root, "mods");
        try
        {
            WriteArchive(modsRoot, "High", "Alpha.archive", "alpha");
            WriteArchive(modsRoot, "Low", "Beta.archive", "beta");
            string orderRoot = Path.Combine(modsRoot, "High", "archive", "pc", "mod");
            File.WriteAllText(Path.Combine(orderRoot, "modlist.txt"), "Beta.archive\n");
            string profile = Path.Combine(root, "profiles", "Standard", "modlist.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(profile)!);
            File.WriteAllText(profile, "+High\n+Low\n");

            Mo2ArchiveProfile result = Mo2ArchiveProfileScanner.ScanInstance(root, profile);

            CollectionAssert.AreEqual(ManagedOrder, result.EffectiveOrder);
            Assert.AreEqual(ArchiveOrderEvidenceKind.ManagedModlist, result.OrderEvidence!.Kind);
            CollectionAssert.AreEqual(UnlistedAlpha, result.OrderEvidence.UnlistedArchives);
            CollectionAssert.AreEqual(UnlistedAlpha, result.OrderEvidence.MissingEntries);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ScanNamesActiveArchivesMissingFromManagedOrder()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-profile-missing-order-" + Guid.NewGuid().ToString("N"));
        string modsRoot = Path.Combine(root, "mods");
        try
        {
            WriteArchive(modsRoot, "High", "Alpha.archive", "alpha");
            WriteArchive(modsRoot, "Low", "Beta.archive", "beta");
            string orderRoot = Path.Combine(modsRoot, "High", "archive", "pc", "mod");
            File.WriteAllLines(Path.Combine(orderRoot, "modlist.txt"), ["Beta.archive", "Beta.archive"]);
            string profile = Path.Combine(root, "profiles", "Standard", "modlist.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(profile)!);
            File.WriteAllText(profile, "+High\n+Low\n");

            Mo2ArchiveProfile result = Mo2ArchiveProfileScanner.ScanInstance(root, profile);

            Assert.AreEqual(ArchiveOrderEvidenceKind.Unresolved, result.OrderEvidence!.Kind);
            string[] repaired = ["Beta.archive", "Alpha.archive"];
            string[] missing = ["Alpha.archive"];
            string[] duplicates = ["Beta.archive"];
            CollectionAssert.AreEqual(repaired, result.EffectiveOrder);
            CollectionAssert.AreEqual(missing, result.OrderEvidence.MissingEntries);
            CollectionAssert.AreEqual(duplicates, result.OrderEvidence.DuplicateEntries);
            Assert.IsTrue(result.OrderEvidence.Message.Contains("Beta.archive", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ScanUsesTheFirstProviderForSameNameArchiveVfsCollisions()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-profile-vfs-" + Guid.NewGuid().ToString("N"));
        try
        {
            WriteArchive(root, "High", "Shared.archive", "high");
            WriteArchive(root, "Low", "Shared.archive", "low!");
            string profile = Path.Combine(root, "modlist.txt");
            File.WriteAllText(profile, "+High\n+Low\n");

            Mo2ArchiveProfile result = Mo2ArchiveProfileScanner.Scan(root, profile);

            Assert.AreEqual("High", result.Archives.Single().Provider);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ScanPersistsAndReusesUnchangedArchiveFingerprints()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-profile-cache-" + Guid.NewGuid().ToString("N"));
        string cache = Path.Combine(root, "cache", "fingerprints.json");
        Directory.CreateDirectory(root);
        try
        {
            WriteArchive(root, "Alpha", "Alpha.archive", "alpha");
            string profile = Path.Combine(root, "modlist.txt");
            File.WriteAllText(profile, "+Alpha\n");

            Mo2ArchiveProfile first = Mo2ArchiveProfileScanner.Scan(root, profile, cache);
            Mo2ArchiveProfile second = Mo2ArchiveProfileScanner.Scan(root, profile, cache);

            Assert.IsTrue(File.Exists(cache));
            Assert.AreEqual(first.Archives.Single().Sha256, second.Archives.Single().Sha256);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ForcedScanIgnoresAnOtherwiseValidCacheEntry()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-profile-fresh-" + Guid.NewGuid().ToString("N"));
        string cache = Path.Combine(root, "cache", "fingerprints.json");
        Directory.CreateDirectory(root);
        try
        {
            WriteArchive(root, "Alpha", "Alpha.archive", "alpha");
            string profile = Path.Combine(root, "modlist.txt");
            File.WriteAllText(profile, "+Alpha\n");
            Mo2ArchiveProfileScanner.Scan(root, profile, cache);
            string archive = Path.Combine(root, "Alpha", "archive", "pc", "mod", "Alpha.archive");
            DateTime originalWriteTime = File.GetLastWriteTimeUtc(archive);
            File.WriteAllText(archive, "omega");
            File.SetLastWriteTimeUtc(archive, originalWriteTime);

            Mo2ArchiveProfile cached = Mo2ArchiveProfileScanner.Scan(root, profile, cache);
            Mo2ArchiveProfile fresh = Mo2ArchiveProfileScanner.Scan(root, profile, cache, true);

            Assert.AreNotEqual(cached.Archives.Single().Sha256, fresh.Archives.Single().Sha256);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ScanIdentifiesAPersistentFingerprint()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-profile-persistent-source-" + Guid.NewGuid().ToString("N"));
        string cache = Path.Combine(root, "cache", "fingerprints.json");
        Directory.CreateDirectory(root);
        try
        {
            WriteArchive(root, "Alpha", "Alpha.archive", "alpha");
            string profile = Path.Combine(root, "modlist.txt");
            File.WriteAllText(profile, "+Alpha\n");
            string archive = Path.Combine(root, "Alpha", "archive", "pc", "mod", "Alpha.archive");
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            object document = new
            {
                SchemaVersion = 1,
                Entries = new Dictionary<string, object>
                {
                    [archive] = new { Size = new FileInfo(archive).Length, LastWriteUtc = File.GetLastWriteTimeUtc(archive), Sha256 = new string('a', 64) }
                }
            };
            File.WriteAllText(cache, System.Text.Json.JsonSerializer.Serialize(document));

            Mo2ArchiveProfile result = Mo2ArchiveProfileScanner.Scan(root, profile, cache);

            Assert.AreEqual(FingerprintSource.PersistentCache, result.Archives.Single().FingerprintSource);
            Assert.AreEqual(new string('a', 64), result.Archives.Single().Sha256);
            ProfileFileSnapshot snapshot = ProfileInputGuard.CaptureFile(archive, result.Archives.Single().Sha256, result.Archives.Single().FingerprintSource);
            Assert.ThrowsExactly<CachedFingerprintMismatchException>(() => ProfileInputGuard.RequireUnchanged(snapshot));

            Mo2ArchiveProfile refreshed = Mo2ArchiveProfileScanner.Scan(root, profile, cache, true);
            string currentHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(archive)));
            Assert.AreEqual(FingerprintSource.Fresh, refreshed.Archives.Single().FingerprintSource);
            Assert.AreEqual(currentHash, refreshed.Archives.Single().Sha256);
            StringAssert.Contains(File.ReadAllText(cache), currentHash, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void WriteArchive(string root, string provider, string name, string text)
    {
        string directory = Path.Combine(root, provider, "archive", "pc", "mod");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name), text);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DamagedFingerprintEntryIsRecomputed(bool missingHash)
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-cache-recovery-" + Guid.NewGuid().ToString("N"));
        try
        {
            WriteArchive(root, "Alpha", "Alpha.archive", "alpha");
            string archive = Path.Combine(root, "Alpha", "archive", "pc", "mod", "Alpha.archive");
            string profile = Path.Combine(root, "modlist.txt");
            File.WriteAllText(profile, "+Alpha\n");
            string cache = Path.Combine(root, "cache.json");
            object? entry = missingHash ? new { Size = new FileInfo(archive).Length, LastWriteUtc = File.GetLastWriteTimeUtc(archive) } : null;
            File.WriteAllText(cache, System.Text.Json.JsonSerializer.Serialize(new { SchemaVersion = 1, Entries = new Dictionary<string, object?> { [archive] = entry } }));

            Mo2Archive result = Mo2ArchiveProfileScanner.Scan(root, profile, cache).Archives.Single();

            Assert.AreEqual(FingerprintSource.Fresh, result.FingerprintSource);
            Assert.AreEqual(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(archive))), result.Sha256);
            StringAssert.Contains(File.ReadAllText(cache), result.Sha256);
        }
        finally { Directory.Delete(root, true); }
    }
}
