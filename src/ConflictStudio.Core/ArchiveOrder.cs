using System.Security.Cryptography;
using System.Diagnostics;

namespace ConflictStudio.Core;

public sealed record ArchiveFingerprint(string Name, long Size, string Sha256);

public sealed record ArchiveOrderObservation(string ProfileId, string DirectoryPath, string? OrderFileSha256, ArchiveFingerprint[] Archives, string[] EffectiveOrder, bool PreserveInactiveArchives = false)
{
    public string OrderFileName { get; internal init; } = "modlist.txt";
    internal string? BackupDirectoryPath { get; init; }
    internal ProfileInputSnapshot? InheritedOrder { get; init; }
    internal ArchiveOrderEvidence? Evidence { get; init; }
    public string? WriteBlockedReason { get; init; }
}

public sealed record ArchiveOrderPreview(ArchiveOrderObservation Observation, string[] ProposedOrder, string[] ChangedArchives)
{
    public bool RemoveOverride { get; init; }
}

public interface IArchiveOrderWriter
{
    ArchiveOrderApplyResult Apply(ArchiveOrderPreview preview, IReadOnlyList<ArchiveFingerprint> currentArchives);
    void RestorePrevious(ArchiveOrderApplyResult result, string targetPath);
}

public static class ArchiveOrderScanner
{
    public static ArchiveOrderObservation Scan(string profileId, string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        string directory = Path.GetFullPath(directoryPath);
        if (!Directory.Exists(directory)) throw new ArchiveOrderException("The archive directory does not exist.");

        ArchiveFingerprint[] archives = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
            .Where(path => string.Equals(Path.GetExtension(path), ".archive", StringComparison.OrdinalIgnoreCase))
            .Select(Fingerprint)
            .OrderBy(value => value.Name, StringComparer.Ordinal)
            .ToArray();
        string orderPath = Path.Combine(directory, "modlist.txt");
        byte[]? bytes = LegacyArchiveOrder.Read(orderPath);
        var (order, evidence) = LegacyArchiveOrder.Resolve(archives.Select(archive => archive.Name).ToArray(), "Game directory", orderPath, bytes);
        return new ArchiveOrderObservation(profileId, directory, bytes is null ? null : Hash(bytes), archives, order)
        {
            Evidence = evidence,
            WriteBlockedReason = evidence.Kind == ArchiveOrderEvidenceKind.Unresolved && !evidence.IsRepairableLegacyOrder ? evidence.Message : null
        };
    }

    private static ArchiveFingerprint Fingerprint(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return new ArchiveFingerprint(Path.GetFileName(path), stream.Length, Convert.ToHexStringLower(SHA256.HashData(stream)));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

public static class ArchiveOrderPlanner
{
    public static string[] CreateRepairOrder(IReadOnlyList<string> discovered, IReadOnlyList<string> current)
    {
        ArgumentNullException.ThrowIfNull(discovered);
        ArgumentNullException.ThrowIfNull(current);
        HashSet<string> active = discovered.ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> included = new(StringComparer.OrdinalIgnoreCase);
        List<string> repaired = current.Where(value => active.Contains(value) && included.Add(value)).ToList();
        repaired.AddRange(discovered.Where(included.Add));
        return repaired.ToArray();
    }

    public static ArchiveOrderPreview CreatePreview(ArchiveOrderObservation observation, IReadOnlyList<string> proposedOrder)
    {
        ArgumentNullException.ThrowIfNull(observation);
        ArgumentNullException.ThrowIfNull(proposedOrder);
        string[] proposed = proposedOrder.ToArray();
        RequireComplete(observation.Archives, proposed);
        string[] changed = observation.EffectiveOrder.Where((name, index) => !string.Equals(name, proposed[index], StringComparison.OrdinalIgnoreCase)).ToArray();
        return new ArchiveOrderPreview(observation, proposed, changed);
    }

    internal static void RequireComplete(IReadOnlyList<ArchiveFingerprint> archives, IReadOnlyList<string> order)
    {
        if (archives.Count != order.Count) throw new ArchiveOrderException("The archive order must include every discovered archive exactly once.");
        HashSet<string> expected = archives.Select(value => value.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> actual = new(StringComparer.OrdinalIgnoreCase);
        foreach (string name in order)
        {
            if (string.IsNullOrWhiteSpace(name) || !expected.Contains(name) || !actual.Add(name)) throw new ArchiveOrderException("The archive order must include every discovered archive exactly once.");
        }
    }
}

public static class ArchiveOrderText
{
    public static string[] ArchiveEntries(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.Select(value => value.TrimStart('\uFEFF').Trim()).Where(IsArchive).ToArray();
    }

    internal static bool IsArchive(string value)
        => value.EndsWith(".archive", StringComparison.OrdinalIgnoreCase);

    public static byte[] Merge(byte[]? existing, IReadOnlyList<string> proposedOrder, bool preserveInactiveArchives = false)
    {
        ArgumentNullException.ThrowIfNull(proposedOrder);
        if (existing is null) return System.Text.Encoding.UTF8.GetBytes(string.Join("\r\n", proposedOrder) + "\r\n");
        string[] lines = System.Text.Encoding.UTF8.GetString(existing).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(value => value.TrimStart('\uFEFF').Trim()).Where(value => value.Length > 0).ToArray();
        Queue<string> archives = new(proposedOrder);
        HashSet<string> active = proposedOrder.ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? inactive = preserveInactiveArchives ? new(StringComparer.OrdinalIgnoreCase) : null;
        List<string> merged = [];
        foreach (string line in lines)
        {
            if (IsArchive(line) && (active.Contains(line) || !IsComment(line)))
            {
                if (preserveInactiveArchives && !active.Contains(line))
                {
                    if (inactive!.Add(line)) merged.Add(line);
                }
                else if (archives.Count > 0) merged.Add(archives.Dequeue());
            }
            else
            {
                merged.Add(line);
            }
        }
        merged.AddRange(archives);
        return System.Text.Encoding.UTF8.GetBytes(string.Join("\r\n", merged) + "\r\n");
    }

    internal static bool IsComment(string value) => value.StartsWith('#') || value.StartsWith(';') || value.StartsWith("//", StringComparison.Ordinal);
}

public static class ManagedArchiveOrderObserver
{
    public static ArchiveOrderObservation Observe(Mo2ArchiveProfile profile, Mo2ArchiveWriteTarget target, bool allowIncompleteOrder = false)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(target);
        ArchiveFingerprint[] archives = profile.Archives.Select(value => new ArchiveFingerprint(value.ArchiveName, value.Size, value.Sha256)).ToArray();
        string path = Path.GetFullPath(target.ModlistPath);
        bool preserveInactiveArchives = target.ManagerKind == ModManagerKind.Mo2 && Mo2ProfileArchiveOrder.IsProfilePath(profile.ProfileModlistPath, path);
        bool canonical = preserveInactiveArchives && string.Equals(Path.GetFileName(path), "archive-order.txt", StringComparison.OrdinalIgnoreCase);
        ArchiveOrderEvidence? evidence = profile.OrderEvidence;
        string[] order = profile.EffectiveOrder;
        string? blocked = target.WriteBlockedReason;
        string? hash = null;
        ProfileInputSnapshot? inheritedOrder = null;
        if (evidence is { Kind: ArchiveOrderEvidenceKind.Unresolved, IsRepairableLegacyOrder: false }) blocked ??= evidence.Message;
        if (blocked is null)
        {
            try
            {
                byte[]? bytes = LegacyArchiveOrder.Read(path);
                hash = bytes is null ? null : Convert.ToHexStringLower(SHA256.HashData(bytes));
                if (evidence is null && bytes is not null)
                {
                    var parsed = LegacyArchiveOrder.Resolve(archives.Select(value => value.Name).ToArray(), target.Provider, path, bytes);
                    if (parsed.Evidence.Kind == ArchiveOrderEvidenceKind.Unresolved && !parsed.Evidence.IsRepairableLegacyOrder)
                        blocked = parsed.Evidence.Message;
                    else if (parsed.Evidence.MissingEntries.Length == 0 && parsed.Evidence.DuplicateEntries.Length == 0) order = parsed.Order;
                    else if (!allowIncompleteOrder) throw new ArchiveOrderException("The archive order must include every discovered archive exactly once.");
                    evidence = parsed.Evidence;
                }
                else if (evidence is not null)
                {
                    if (evidence.AbsentSources.Contains(path, StringComparer.OrdinalIgnoreCase) && bytes is not null)
                        blocked = "An archive order appeared after the scan. Scan again before saving.";
                    if (evidence.SourcePath is string sourcePath)
                    {
                        if (string.Equals(Path.GetFullPath(sourcePath), path, StringComparison.OrdinalIgnoreCase))
                        {
                            if (evidence.SourceFingerprints.TryGetValue(path, out string? expected) && hash != expected)
                                blocked = "The active archive order changed after the scan. Scan again before saving.";
                        }
                        else if (bytes is null)
                        {
                            inheritedOrder = ProfileInputGuard.Capture(sourcePath);
                            if (!evidence.SourceFingerprints.TryGetValue(inheritedOrder.Path, out string? expected) || inheritedOrder.Sha256 != expected)
                                blocked = "The inherited archive order changed after the scan. Scan again before saving.";
                        }
                        else blocked = "The archive order destination no longer matches the active source. Scan again before saving.";
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                blocked = $"The archive order could not be inspected. Scan again before saving. {ex.Message}";
            }
        }
        return new ArchiveOrderObservation(profile.ProfileName, Path.GetDirectoryName(path)!, hash, archives, order, preserveInactiveArchives)
        {
            OrderFileName = Path.GetFileName(path),
            BackupDirectoryPath = canonical ? Path.Combine(Path.GetDirectoryName(path)!, "archive-order", "backups") : null,
            InheritedOrder = inheritedOrder,
            Evidence = evidence,
            WriteBlockedReason = blocked
        };
    }
}

public sealed class ArchiveOrderWriter : IArchiveOrderWriter
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<IReadOnlyList<string>> _runningProcesses;
    private readonly Func<string, byte[]> _readAllBytes;

    public ArchiveOrderWriter(Func<DateTimeOffset> clock) : this(clock, RunningProcesses) { }

    public ArchiveOrderWriter(Func<DateTimeOffset> clock, Func<IReadOnlyList<string>> runningProcesses) : this(clock, runningProcesses, File.ReadAllBytes) { }

    public ArchiveOrderWriter(Func<DateTimeOffset> clock, Func<IReadOnlyList<string>> runningProcesses, Func<string, byte[]> readAllBytes)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _runningProcesses = runningProcesses ?? throw new ArgumentNullException(nameof(runningProcesses));
        _readAllBytes = readAllBytes ?? throw new ArgumentNullException(nameof(readAllBytes));
    }

    public ArchiveOrderApplyResult Apply(ArchiveOrderPreview preview) => Apply(preview, preview.Observation.Archives);

    public ArchiveOrderApplyResult Apply(ArchiveOrderPreview preview, IReadOnlyList<ArchiveFingerprint> currentArchives)
        => Apply(preview, currentArchives, () => currentArchives);

    public ArchiveOrderApplyResult Apply(ArchiveOrderPreview preview, IReadOnlyList<ArchiveFingerprint> currentArchives, Func<IReadOnlyList<ArchiveFingerprint>> currentArchivesAtCommit)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(currentArchives);
        ArgumentNullException.ThrowIfNull(currentArchivesAtCommit);
        if (preview.Observation.WriteBlockedReason is { } blocked) throw new ArchiveOrderException(blocked);
        ArchiveOrderPlanner.RequireComplete(preview.Observation.Archives, preview.ProposedOrder);
        if (!SameInventory(preview.Observation.Archives, currentArchives)) throw new ArchiveOrderException("The archive inventory changed after the preview. Scan again before applying.");
        EnsureGameNotRunning();
        string orderPath = Path.Combine(preview.Observation.DirectoryPath, preview.Observation.OrderFileName);
        if (preview.Observation.PreserveInactiveArchives) Mo2ProfileArchiveOrder.RequireNoRedirect(orderPath);
        Directory.CreateDirectory(preview.Observation.DirectoryPath);
        string operationLockPath = orderPath + ".conflictstudio.lock";
        using FileStream operationLock = AcquireOperationLock(operationLockPath);
        EnsureGameNotRunning();
        byte[]? existing = File.Exists(orderPath) ? _readAllBytes(orderPath) : null;
        string? currentHash = existing is null ? null : Hash(existing);
        if (!string.Equals(currentHash, preview.Observation.OrderFileSha256, StringComparison.Ordinal)) throw new ArchiveOrderException("The archive order file changed after the scan.");

        ProfileInputSnapshot? inheritedOrder = preview.Observation.InheritedOrder;
        ArchiveOrderEvidence? source = preview.Observation.Evidence;
        ArchiveOrderFallback? fallback = preview.RemoveOverride ? source?.InheritedOrder : null;
        if (preview.RemoveOverride && (existing is null || fallback is null || fallback.Evidence.Kind == ArchiveOrderEvidenceKind.Unresolved
            || !string.Equals(source?.SourcePath, orderPath, StringComparison.OrdinalIgnoreCase)
            || !preview.ProposedOrder.SequenceEqual(fallback.Order, StringComparer.OrdinalIgnoreCase)))
            throw new ArchiveOrderException("The selected order cannot be removed without a verified default or inherited order. Scan again.");
        RequireOtherSources(source, orderPath);
        RequireOtherSources(fallback?.Evidence, orderPath);
        string? backupPath = existing is null ? null : Backup(orderPath, existing, preview.Observation.BackupDirectoryPath);
        byte[]? expected = preview.RemoveOverride ? null : ArchiveOrderText.Merge(existing ?? inheritedOrder?.Content, preview.ProposedOrder, preview.Observation.PreserveInactiveArchives);
        string temporary = orderPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool replaced = false;
        try
        {
            if (expected is not null)
            {
                using FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
                stream.Write(expected);
                stream.Flush(true);
            }
            IReadOnlyList<ArchiveFingerprint> commitArchives = currentArchivesAtCommit();
            if (!SameInventory(preview.Observation.Archives, commitArchives)) throw new ArchiveOrderException("The archive inventory changed during archive-order preparation. Scan again before applying.");
            EnsureGameNotRunning();
            byte[]? commitOrder = File.Exists(orderPath) ? _readAllBytes(orderPath) : null;
            string? commitOrderHash = commitOrder is null ? null : Hash(commitOrder);
            if (!string.Equals(commitOrderHash, currentHash, StringComparison.Ordinal)) throw new ArchiveOrderException("The archive order file changed during archive-order preparation. The concurrent edit was preserved.");
            if (preview.Observation.PreserveInactiveArchives) Mo2ProfileArchiveOrder.RequireNoRedirect(orderPath);
            if (inheritedOrder is not null)
            {
                Mo2ProfileArchiveOrder.RequireNoRedirect(inheritedOrder.Path);
            }
            RequireOtherSources(source, orderPath);
            RequireOtherSources(fallback?.Evidence, orderPath);
            if (expected is null) File.Delete(orderPath);
            else File.Move(temporary, orderPath, existing is not null);
            replaced = true;
            bool verified = expected is null ? LegacyArchiveOrder.Read(orderPath) is null : _readAllBytes(orderPath).AsSpan().SequenceEqual(expected);
            if (!verified) throw new ArchiveOrderException("The archive order file did not verify after writing.");
            RequireOtherSources(fallback?.Evidence, orderPath);
            return new ArchiveOrderApplyResult(backupPath, true, existing is not null, expected is null ? string.Empty : Hash(expected))
            {
                InheritedOrder = inheritedOrder,
                RemovedOverride = preview.RemoveOverride,
                BackupSha256 = currentHash,
                ReturnEvidence = preview.RemoveOverride ? fallback?.Evidence : existing is null ? source : null,
                SavedInventory = currentArchives.ToArray(),
                TargetPath = orderPath
            };
        }
        catch (Exception exception) when (replaced)
        {
            byte[]? current = File.Exists(orderPath) ? File.ReadAllBytes(orderPath) : null;
            if (expected is null ? current is not null : current is null || !current.AsSpan().SequenceEqual(expected)) throw new ArchiveOrderException($"Archive order verification failed and the file changed during verification; automatic rollback was not attempted: {exception.Message}");
            try
            {
                if (existing is null) File.Delete(orderPath);
                else
                {
                    File.WriteAllBytes(temporary, existing);
                    File.Move(temporary, orderPath, expected is not null);
                }
                byte[]? restored = File.Exists(orderPath) ? File.ReadAllBytes(orderPath) : null;
                bool restoredExactly = existing is null ? restored is null : restored is not null && restored.AsSpan().SequenceEqual(existing);
                if (!restoredExactly) throw new IOException("The previous archive order did not verify after rollback.");
            }
            catch (Exception rollbackException) when (rollbackException is IOException or UnauthorizedAccessException)
            {
                throw new ArchiveOrderException($"Archive order verification failed: {exception.Message} Automatic rollback also failed: {rollbackException.Message}");
            }
            throw new ArchiveOrderException($"Archive order verification failed and the previous file was restored: {exception.Message}");
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public void RestorePrevious(ArchiveOrderApplyResult result, string targetPath)
        => RestorePrevious(result, targetPath, null);

    public void RestorePrevious(ArchiveOrderApplyResult result, string targetPath, Action? authorizeCommit)
    {
        EnsureGameNotRunning();
        string fullTargetPath = Path.GetFullPath(targetPath);
        if (result.TargetPath is not null && !string.Equals(result.TargetPath, fullTargetPath, StringComparison.OrdinalIgnoreCase)) throw new ArchiveOrderException("The archive order destination changed. Scan again before restoring.");
        bool canonicalProfileOrder = string.Equals(Path.GetFileName(fullTargetPath), "archive-order.txt", StringComparison.OrdinalIgnoreCase);
        if (canonicalProfileOrder)
        {
            Mo2ProfileArchiveOrder.RequireNoRedirect(fullTargetPath);
            if (result.BackupPath is not null) Mo2ProfileArchiveOrder.RequireNoRedirect(result.BackupPath);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(fullTargetPath)!);
        using FileStream operationLock = AcquireOperationLock(fullTargetPath + ".conflictstudio.lock");
        EnsureGameNotRunning();
        ArchiveOrderRollback.RestorePrevious(result, targetPath, () =>
        {
            authorizeCommit?.Invoke();
            EnsureGameNotRunning();
            if (canonicalProfileOrder) Mo2ProfileArchiveOrder.RequireNoRedirect(fullTargetPath);
            RequireOtherSources(result.ReturnEvidence, fullTargetPath);
            if (result.InheritedOrder is not null) Mo2ProfileArchiveOrder.RequireNoRedirect(result.InheritedOrder.Path);
        });
    }

    private static void RequireOtherSources(ArchiveOrderEvidence? evidence, string target)
    {
        if (evidence is null) return;
        foreach (string absent in evidence.AbsentSources)
            if (!string.Equals(absent, target, StringComparison.OrdinalIgnoreCase)) ProfileInputGuard.RequireStillAbsent(absent);
        foreach ((string path, string expected) in evidence.SourceFingerprints)
        {
            if (string.Equals(path, target, StringComparison.OrdinalIgnoreCase)) continue;
            byte[]? bytes = LegacyArchiveOrder.Read(path);
            if (bytes is null || Hash(bytes) != expected)
                throw new ProfileInputChangedException("The inherited archive order changed. Scan again and review the new order before proceeding.");
        }
    }

    private void EnsureGameNotRunning()
    {
        string? running = _runningProcesses().FirstOrDefault(name => string.Equals(name, "Cyberpunk2077", StringComparison.OrdinalIgnoreCase));
        if (running is not null) throw new ArchiveOrderException($"Archive order cannot be written while {running} is running.");
    }

    private static FileStream AcquireOperationLock(string path)
    {
        try { return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException) { throw new ArchiveOrderException("Another archive order operation is already in progress."); }
    }

    private string Backup(string orderPath, byte[] bytes, string? directoryPath)
    {
        string backupBase = directoryPath is null ? orderPath : Path.Combine(directoryPath, Path.GetFileName(orderPath));
        string path = backupBase + "." + _clock().ToUniversalTime().ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture) + ".bak";
        if (directoryPath is not null)
        {
            Mo2ProfileArchiveOrder.RequireNoRedirect(path);
            Directory.CreateDirectory(directoryPath);
        }
        if (File.Exists(path)) throw new ArchiveOrderException("The archive order backup path already exists.");
        using (FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        if (!_readAllBytes(path).AsSpan().SequenceEqual(bytes))
        {
            File.Delete(path);
            throw new ArchiveOrderException("The archive order backup did not verify after writing.");
        }
        return path;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal static bool SameInventory(ArchiveFingerprint[] observed, IReadOnlyList<ArchiveFingerprint> current)
    {
        if (observed.Length != current.Count) return false;
        Dictionary<string, ArchiveFingerprint> values = current.ToDictionary(value => value.Name, StringComparer.OrdinalIgnoreCase);
        return observed.All(value => values.TryGetValue(value.Name, out ArchiveFingerprint? now) && now.Size == value.Size && string.Equals(now.Sha256, value.Sha256, StringComparison.Ordinal));
    }

    private static IReadOnlyList<string> RunningProcesses() => Process.GetProcesses().Select(process => process.ProcessName).ToArray();
}

public sealed record ArchiveOrderApplyResult(string? BackupPath, bool Verified, bool TargetPreviouslyExisted, string WrittenSha256)
{
    public bool RemovedOverride { get; init; }
    internal string? TargetPath { get; init; }
    internal string? BackupSha256 { get; init; }
    internal ArchiveOrderEvidence? ReturnEvidence { get; init; }
    internal ArchiveFingerprint[]? SavedInventory { get; init; }

    public void RequireUndoInputs(IReadOnlyList<ArchiveFingerprint> current, ArchiveOrderEvidence? active)
    {
        if (SavedInventory is not null && !ArchiveOrderWriter.SameInventory(SavedInventory, current))
            throw new ArchiveOrderException("The active archives changed since this order was saved. Scan again and review the order before making changes.");
        if (TargetPreviouslyExisted || ReturnEvidence?.Mo2ProfilePath is null) return;
        var prior = ReturnEvidence with
        {
            AbsentSources = ReturnEvidence.AbsentSources.Where(path => !string.Equals(path, TargetPath, StringComparison.OrdinalIgnoreCase)).ToArray()
        };
        if (!LegacyArchiveOrder.SameSource(prior, active?.InheritedOrder?.Evidence))
            throw new ArchiveOrderException("The inherited order changed. Scan again and preview the current inherited order before removing this override.");
    }
    internal ProfileInputSnapshot? InheritedOrder { get; init; }
}

public sealed class ArchiveOrderException(string message) : Exception(message);
