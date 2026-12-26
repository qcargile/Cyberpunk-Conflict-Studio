using System.Security.Cryptography;

namespace ConflictStudio.Core;

public static class ArchiveOrderBackupRestorer
{
    public static void Restore(string backupPath, string targetPath, string expectedCurrentSha256, Action? authorizeCommit = null, string? backupSha256 = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedCurrentSha256);
        RestoreVerified(backupPath, targetPath, expectedCurrentSha256, authorizeCommit, backupSha256);
    }

    internal static void RestoreVerified(string backupPath, string targetPath, string? expectedCurrentSha256, Action? authorizeCommit, string? backupSha256)
    {
        if (!File.Exists(backupPath)) throw new ArchiveOrderException("The archive order backup is missing.");
        RequireCurrent(targetPath, expectedCurrentSha256);
        byte[] backup = File.ReadAllBytes(backupPath);
        if (backupSha256 is not null && Convert.ToHexStringLower(SHA256.HashData(backup)) != backupSha256)
            throw new ArchiveOrderException("The archive order backup changed. The current order was preserved.");
        string temporary = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(backup);
                stream.Flush(true);
            }
            authorizeCommit?.Invoke();
            RequireCurrent(targetPath, expectedCurrentSha256);
            File.Move(temporary, targetPath, expectedCurrentSha256 is not null);
            if (!File.ReadAllBytes(targetPath).AsSpan().SequenceEqual(backup)) throw new ArchiveOrderException("The restored archive order did not verify.");
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal static void RequireCurrent(string targetPath, string? expectedCurrentSha256)
    {
        byte[]? current = LegacyArchiveOrder.Read(targetPath);
        string? actual = current is null ? null : Convert.ToHexStringLower(SHA256.HashData(current));
        if (!string.Equals(actual, expectedCurrentSha256, StringComparison.Ordinal))
            throw new ArchiveOrderException("The current archive order changed after the backup was created. The concurrent edit was preserved.");
    }
}

public static class ArchiveOrderRollback
{
    public static void RestorePrevious(ArchiveOrderApplyResult result, string targetPath, Action? authorizeCommit = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        if (result.RemovedOverride)
        {
            if (!result.TargetPreviouslyExisted || result.BackupPath is null || result.BackupSha256 is null) throw new ArchiveOrderException("The removed archive order has no verified backup.");
            ArchiveOrderBackupRestorer.RestoreVerified(result.BackupPath, targetPath, null, authorizeCommit, result.BackupSha256);
            return;
        }
        if (!File.Exists(targetPath)) throw new ArchiveOrderException("The written archive order is missing; automatic rollback cannot prove the current state.");
        string currentHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(targetPath)));
        if (!string.Equals(currentHash, result.WrittenSha256, StringComparison.Ordinal)) throw new ArchiveOrderException("The written archive order changed before automatic rollback.");
        if (result.TargetPreviouslyExisted)
        {
            if (result.BackupPath is null) throw new ArchiveOrderException("The previous archive order backup is missing.");
            ArchiveOrderBackupRestorer.Restore(result.BackupPath, targetPath, result.WrittenSha256, authorizeCommit, result.BackupSha256);
            return;
        }
        authorizeCommit?.Invoke();
        ArchiveOrderBackupRestorer.RequireCurrent(targetPath, result.WrittenSha256);
        File.Delete(targetPath);
        if (File.Exists(targetPath)) throw new ArchiveOrderException("The newly created archive order could not be removed during rollback.");
    }
}
