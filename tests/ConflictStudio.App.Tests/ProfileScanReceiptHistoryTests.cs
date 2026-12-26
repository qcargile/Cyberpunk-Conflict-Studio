using ConflictStudio.App;
using ConflictStudio.Core;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ConflictStudio.App.Tests;

[TestClass]
public sealed class ProfileScanReceiptHistoryTests
{
    [TestMethod]
    public void InvalidLatestReceiptIsPreservedWithoutBlockingTheFreshScan()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-receipt-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string latest = Path.Combine(root, "latest.json");
        string preserved = Path.Combine(root, "invalid-latest.json");
        File.WriteAllText(latest, "{\"schemaVersion\":2,\"staleField\":true}");

        try
        {
            ProfileScanReceiptHistory result = ProfileScanReceiptHistory.ReadOrPreserveInvalid(latest, preserved);

            Assert.IsNull(result.Receipt);
            Assert.IsTrue(result.InvalidHistory);
            Assert.IsTrue(result.CanReplaceLatest);
            Assert.AreEqual(preserved, result.PreservedInvalidPath);
            Assert.IsFalse(File.Exists(latest));
            Assert.IsTrue(File.Exists(preserved));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void WrongSchemaValueTypeIsPreservedWithoutBlockingTheFreshScan()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-receipt-schema-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string latest = Path.Combine(root, "latest.json");
        string preserved = Path.Combine(root, "invalid-latest.json");
        File.WriteAllText(latest, "{\"schemaVersion\":\"two\"}");
        try
        {
            ProfileScanReceiptHistory result = ProfileScanReceiptHistory.ReadOrPreserveInvalid(latest, preserved);

            Assert.IsTrue(result.InvalidHistory);
            Assert.AreEqual(preserved, result.PreservedInvalidPath);
            Assert.IsFalse(File.Exists(latest));
            Assert.IsTrue(File.Exists(preserved));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ExistingPreservedReceiptIsNeverOverwritten()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-receipt-collision-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string latest = Path.Combine(root, "latest.json");
        string preserved = Path.Combine(root, "invalid-latest.json");
        File.WriteAllText(latest, "invalid new history");
        File.WriteAllText(preserved, "existing preserved history");

        try
        {
            ProfileScanReceiptHistory result = ProfileScanReceiptHistory.ReadOrPreserveInvalid(latest, preserved);

            Assert.AreEqual("existing preserved history", File.ReadAllText(preserved));
            Assert.IsNotNull(result.PreservedInvalidPath);
            Assert.AreNotEqual(preserved, result.PreservedInvalidPath);
            Assert.AreEqual("invalid new history", File.ReadAllText(result.PreservedInvalidPath!));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void PreservationFailureDoesNotThrowOrDeleteTheInvalidLatestReceipt()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-receipt-io-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string latest = Path.Combine(root, "latest.json");
        string blockedParent = Path.Combine(root, "blocked");
        File.WriteAllText(latest, "invalid history");
        File.WriteAllText(blockedParent, "not a directory");

        try
        {
            ProfileScanReceiptHistory result = ProfileScanReceiptHistory.ReadOrPreserveInvalid(latest, Path.Combine(blockedParent, "invalid-latest.json"));

            Assert.IsTrue(result.InvalidHistory);
            Assert.IsNull(result.PreservedInvalidPath);
            Assert.IsFalse(result.CanReplaceLatest);
            Assert.IsTrue(File.Exists(latest));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void PersistenceIoFailureIsReturnedWithoutInvalidatingTheFreshScan()
    {
        Exception? result = ProfileScanReceiptHistory.TryPersist(() => throw new IOException("locked"));

        Assert.IsInstanceOfType<IOException>(result);
    }

    [TestMethod]
    public void InvalidFreshReceiptIsNeverSuppressedAsAHistoryIoFailure()
    {
        Assert.Throws<ConflictStudio.Core.ProfileScanReceiptException>(() => ProfileScanReceiptHistory.TryPersist(() => throw new ConflictStudio.Core.ProfileScanReceiptException("invalid fresh receipt")));
    }

    [TestMethod]
    public void PersistenceWritesTimestampedScanWithoutReplacingUnpreservedInvalidLatest()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-receipt-transaction-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string latest = Path.Combine(root, "latest.json");
        File.WriteAllText(latest, "unreadable historical receipt");
        ProfileScanReceipt receipt = Receipt();

        try
        {
            ProfileScanReceiptPersistenceResult result = ProfileScanReceiptPersistence.Save(root, receipt, (_, _) => new ProfileScanReceiptHistory(null, null, true));

            Assert.IsTrue(File.Exists(result.TimestampedScanPath));
            Assert.IsFalse(result.LatestReplaced);
            Assert.AreEqual("unreadable historical receipt", File.ReadAllText(latest));
            Assert.AreEqual(receipt.ScannedAtUtc, ProfileScanReceiptStore.Read(result.TimestampedScanPath).ScannedAtUtc);
            Assert.IsNull(result.PreviousReceipt);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void InvalidFreshReceiptFailsBeforeHistoricalStateIsReadOrMutated()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-invalid-fresh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string latest = Path.Combine(root, "latest.json");
        ProfileScanReceipt valid = Receipt();
        ProfileScanReceiptStore.Write(latest, valid);
        byte[] latestBefore = File.ReadAllBytes(latest);
        ProfileScanReceipt invalid = valid with { ResourceConflicts = null! };
        bool historyRead = false;

        try
        {
            Assert.Throws<ProfileScanReceiptException>(() => ProfileScanReceiptPersistence.Save(root, invalid, (_, _) =>
            {
                historyRead = true;
                return new ProfileScanReceiptHistory(valid, null, false);
            }));

            Assert.IsFalse(historyRead);
            CollectionAssert.AreEqual(latestBefore, File.ReadAllBytes(latest));
            Assert.AreEqual(1, Directory.EnumerateFiles(root).Count());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ReadableHistoryWithoutInstallationIdentityIsPreservedBeforeLatestIsReplaced()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-incompatible-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string latest = Path.Combine(root, "latest.json");
        ProfileScanReceipt previous = Receipt();
        ProfileScanReceipt current = Receipt() with { ScannedAtUtc = new DateTimeOffset(2026, 8, 28, 13, 0, 0, TimeSpan.Zero), InstallationId = "installation" };
        ProfileScanReceiptStore.Write(latest, previous);

        try
        {
            ProfileScanReceiptPersistenceResult result = ProfileScanReceiptPersistence.Save(root, current);

            Assert.IsTrue(result.InvalidHistory);
            Assert.IsTrue(result.IncompatibleHistory);
            Assert.IsNotNull(result.PreservedInvalidPath);
            Assert.IsTrue(result.LatestReplaced);
            Assert.AreEqual(previous.ScannedAtUtc, ProfileScanReceiptStore.Read(result.PreservedInvalidPath!).ScannedAtUtc);
            Assert.AreEqual(current.ScannedAtUtc, ProfileScanReceiptStore.Read(result.TimestampedScanPath).ScannedAtUtc);
            Assert.IsNull(result.Drift);
            Assert.IsNull(result.PreviousReceipt);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void PersistenceReturnsTheCompatiblePreviousReceipt()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-previous-receipt-" + Guid.NewGuid().ToString("N"));
        ProfileScanReceipt previous = Receipt() with { InstallationId = "installation" };
        ProfileScanReceipt current = previous with { ScannedAtUtc = previous.ScannedAtUtc.AddMinutes(1) };
        try
        {
            ProfileScanReceiptPersistence.Save(root, previous);

            ProfileScanReceiptPersistenceResult result = ProfileScanReceiptPersistence.Save(root, current);

            Assert.AreEqual(previous.ScannedAtUtc, result.PreviousReceipt?.ScannedAtUtc);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void OlderCompletedScanDoesNotReplaceTheNewerLatestReceipt()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-out-of-order-receipt-" + Guid.NewGuid().ToString("N"));
        ProfileScanReceipt older = Receipt() with { InstallationId = "installation" };
        ProfileScanReceipt newer = older with { ScannedAtUtc = older.ScannedAtUtc.AddMinutes(1) };
        try
        {
            var saved = ProfileScanReceiptPersistence.Save(root, newer);

            ProfileScanReceiptPersistenceResult result = ProfileScanReceiptPersistence.Save(root, older);

            Assert.IsFalse(result.LatestReplaced);
            Assert.IsNull(result.PreviousReceipt);
            Assert.AreEqual(newer.ScannedAtUtc, ProfileScanReceiptStore.Read(saved.TimestampedScanPath).ScannedAtUtc);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void QueuedSaveCanBeCanceledWithoutWritingOrBlockingTheNextSave()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-canceled-history-save-" + Guid.NewGuid().ToString("N"));
        string fullRoot = Path.GetFullPath(root);
        string mutexIdentity = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fullRoot.TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant())));
        using Mutex holder = new(false, "Local\\CyberpunkConflictStudio-ReceiptHistory-" + mutexIdentity);
        using CancellationTokenSource cancellation = new();
        using ManualResetEventSlim started = new();
        Exception? failure = null;
        ProfileScanReceipt stale = Receipt() with { InstallationId = "installation" };
        Thread queued = new(() =>
        {
            started.Set();
            try { ProfileScanReceiptPersistence.Save(root, stale, cancellationToken: cancellation.Token); }
            catch (Exception exception) { failure = exception; }
        }) { IsBackground = true };
        bool ownsMutex = false;
        try
        {
            ownsMutex = holder.WaitOne(TimeSpan.FromSeconds(2));
            Assert.IsTrue(ownsMutex);
            queued.Start();
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(2)));
            Assert.IsTrue(SpinWait.SpinUntil(() => (queued.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(2)));

            cancellation.Cancel();

            Assert.IsTrue(queued.Join(TimeSpan.FromSeconds(2)));
            Assert.IsInstanceOfType<OperationCanceledException>(failure);
            Assert.IsFalse(Directory.Exists(root));
            holder.ReleaseMutex();
            ownsMutex = false;

            ProfileScanReceiptPersistenceResult recovered = ProfileScanReceiptPersistence.Save(root, stale);

            Assert.IsTrue(recovered.LatestReplaced);
            Assert.AreEqual(stale.ScannedAtUtc, ProfileScanReceiptStore.Read(recovered.TimestampedScanPath).ScannedAtUtc);
        }
        finally
        {
            cancellation.Cancel();
            if (queued.IsAlive) queued.Join(TimeSpan.FromSeconds(2));
            if (ownsMutex) holder.ReleaseMutex();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void PersistenceRetainsOnlyTheTwoNewestScansAndDrifts()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-retention-" + Guid.NewGuid().ToString("N"));
        try
        {
            for (int index = 0; index < 5; index++)
            {
                ProfileScanReceipt receipt = Receipt() with { ScannedAtUtc = new DateTimeOffset(2026, 8, 28, 12, index, 0, TimeSpan.Zero), InstallationId = "installation" };
                ProfileScanReceiptPersistence.Save(root, receipt);
            }

            Assert.AreEqual(2, Directory.EnumerateFiles(root, "scan-*.json.gz").Count());
            Assert.AreEqual(2, Directory.EnumerateFiles(root, "drift-*.json").Count());
            Assert.IsFalse(File.Exists(Path.Combine(root, "latest.json")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void LegacyReceiptIsComparedOnceAndRotatesOutWithoutDeletingExports()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-legacy-" + Guid.NewGuid().ToString("N"));
        ProfileScanReceipt initial = Receipt() with { InstallationId = "installation" };
        string latest = Path.Combine(root, "latest.json");
        string duplicate = Path.Combine(root, "scan-20260828T120000000Z.json");
        try
        {
            ProfileScanReceiptStore.Write(latest, initial);
            File.Copy(latest, duplicate);
            File.WriteAllText(Path.Combine(root, "scan-export.json"), "unrelated");
            File.WriteAllText(Path.Combine(root, "drift-20260828T110000000Z.json"), "{}");
            ProfileScanReceiptStore.Write(Path.Combine(root, "scan-20260828T110000000Z.json"), initial with { ProfileName = "Different", ScannedAtUtc = initial.ScannedAtUtc.AddHours(-1) });
            var first = ProfileScanReceiptPersistence.Save(root, initial with { ScannedAtUtc = initial.ScannedAtUtc.AddTicks(1) });
            Assert.AreEqual(initial.ScannedAtUtc, first.PreviousReceipt?.ScannedAtUtc);
            Assert.IsFalse(File.Exists(duplicate));
            Assert.IsTrue(File.Exists(latest));
            var second = ProfileScanReceiptPersistence.Save(root, initial with { ScannedAtUtc = initial.ScannedAtUtc.AddTicks(2) });
            Assert.AreEqual(initial.ScannedAtUtc.AddTicks(1), second.PreviousReceipt?.ScannedAtUtc);
            Assert.IsFalse(File.Exists(latest));
            Assert.AreEqual(2, Directory.EnumerateFiles(root, "scan-*.json.gz").Count());
            Assert.AreEqual("unrelated", File.ReadAllText(Path.Combine(root, "scan-export.json")));
            Assert.AreEqual("{}", File.ReadAllText(Path.Combine(root, "drift-20260828T110000000Z.json")));
            Assert.IsTrue(File.Exists(Path.Combine(root, "scan-20260828T110000000Z.json")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public void DamagedNewestScanFallsBackToLastValidReceiptAndReportsRecovery()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-damaged-" + Guid.NewGuid().ToString("N"));
        ProfileScanReceipt initial = Receipt() with { InstallationId = "installation" };
        try
        {
            ProfileScanReceiptPersistence.Save(root, initial);
            var damaged = ProfileScanReceiptPersistence.Save(root, initial with { ScannedAtUtc = initial.ScannedAtUtc.AddMinutes(1) });
            File.WriteAllText(damaged.TimestampedScanPath, "damaged");
            File.WriteAllText(damaged.TimestampedScanPath + ".tmp", "unfinished");
            var recovered = ProfileScanReceiptPersistence.Save(root, initial with { ScannedAtUtc = initial.ScannedAtUtc.AddMinutes(2) });
            Assert.AreEqual(initial.ScannedAtUtc, recovered.PreviousReceipt?.ScannedAtUtc);
            Assert.IsNotNull(recovered.CleanupWarning);
            Assert.AreEqual("damaged", File.ReadAllText(damaged.TimestampedScanPath));
            Assert.AreEqual("unfinished", File.ReadAllText(damaged.TimestampedScanPath + ".tmp"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public void ParseableDamageDoesNotDisplaceThePreviousUsableScan()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            ProfileScanReceipt initial = Receipt() with { InstallationId = "installation" };
            var first = ProfileScanReceiptPersistence.Save(root, initial);
            var damaged = ProfileScanReceiptPersistence.Save(root, initial with { ScannedAtUtc = initial.ScannedAtUtc.AddMinutes(1) });
            using (FileStream stream = File.Create(damaged.TimestampedScanPath))
            using (var compressed = new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionMode.Compress))
                System.Text.Json.JsonSerializer.Serialize(compressed, initial with { ScannedAtUtc = initial.ScannedAtUtc.AddMinutes(1), ResourceConflicts = [null!] }, System.Text.Json.JsonSerializerOptions.Web);
            var recovered = ProfileScanReceiptPersistence.Save(root, initial with { ScannedAtUtc = initial.ScannedAtUtc.AddMinutes(2) });
            Assert.AreEqual(initial.ScannedAtUtc, recovered.PreviousReceipt?.ScannedAtUtc);
            Assert.IsNotNull(recovered.Drift);
            Assert.IsNotNull(recovered.CleanupWarning);
            Assert.IsTrue(File.Exists(first.TimestampedScanPath));
            Assert.IsTrue(File.Exists(damaged.TimestampedScanPath));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void LockedOldScanIsReportedWithoutLosingTheComparisonAndRetriedOnSave()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-locked-" + Guid.NewGuid().ToString("N"));
        ProfileScanReceipt initial = Receipt() with { InstallationId = "installation" };
        try
        {
            var old = ProfileScanReceiptPersistence.Save(root, initial);
            var second = initial with { ScannedAtUtc = initial.ScannedAtUtc.AddMinutes(1) };
            ProfileScanReceiptPersistence.Save(root, second);
            using (FileStream locked = File.OpenRead(old.TimestampedScanPath))
            {
                var result = ProfileScanReceiptPersistence.Save(root, initial with { ScannedAtUtc = initial.ScannedAtUtc.AddMinutes(2) });
                Assert.AreEqual(second.ScannedAtUtc, result.PreviousReceipt?.ScannedAtUtc);
                Assert.IsNotNull(result.CleanupWarning);
                Assert.IsTrue(File.Exists(old.TimestampedScanPath));
            }
            var retry = ProfileScanReceiptPersistence.Save(root, initial with { ScannedAtUtc = initial.ScannedAtUtc.AddMinutes(3) });
            Assert.IsNull(retry.CleanupWarning);
            Assert.IsFalse(File.Exists(old.TimestampedScanPath));
            Assert.AreEqual(2, Directory.EnumerateFiles(root, "scan-*.json.gz").Count());
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static ProfileScanReceipt Receipt() => new(2, "Profile", new DateTimeOffset(2026, 8, 28, 12, 0, 0, TimeSpan.Zero), [], [], [], [], [], [], [], [], [], [], [], [], []);
}
