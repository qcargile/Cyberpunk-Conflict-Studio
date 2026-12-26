namespace ConflictStudio.Core;

public static class ManualArchiveProfileScanner
{
    public static Mo2ArchiveProfile Scan(string gameRoot, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameRoot);
        string root = Path.GetFullPath(gameRoot);
        string archiveRoot = Path.Combine(root, "archive", "pc", "mod");
        string orderPath = Path.Combine(archiveRoot, "modlist.txt");
        List<SourceAnalysisFailure> failures = [];
        string[] archivePaths;
        try
        {
            archivePaths = Directory.EnumerateFiles(archiveRoot, "*.archive", SearchOption.TopDirectoryOnly).OrderBy(Path.GetFileName, StringComparer.Ordinal).ToArray();
        }
        catch (DirectoryNotFoundException)
        {
            return new Mo2ArchiveProfile("Deployed game", orderPath, [], [], new ArchiveOrderEvidence(ArchiveOrderEvidenceKind.FilenameFallback, "Game directory", null, "No deployed legacy archive folder exists. Cyberpunk has no legacy archive order to manage.") { AbsentSources = [orderPath] });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            archivePaths = [];
            failures.Add(new SourceAnalysisFailure("Game directory", archiveRoot, "Archive enumeration", exception.Message));
        }
        List<Mo2Archive> readable = [];
        foreach (string path in archivePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                FileSha256Result fingerprint = FileSha256.Fingerprint(path, cancellationToken: cancellationToken);
                readable.Add(new Mo2Archive("Game directory", Path.GetFileName(path), path, fingerprint.Length, fingerprint.Sha256));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failures.Add(new SourceAnalysisFailure("Game directory", path, "Archive fingerprint", exception.Message));
            }
        }
        Mo2Archive[] archives = readable.ToArray();
        string[] discovered = archives.Select(value => value.ArchiveName).ToArray();
        try
        {
            var (order, evidence) = LegacyArchiveOrder.Resolve(discovered, "Game directory", orderPath, LegacyArchiveOrder.Read(orderPath));
            return Profile(archives, order, orderPath, evidence, failures);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            failures.Add(new SourceAnalysisFailure("Game directory", orderPath, "Archive order", exception.Message));
            ArchiveOrderEvidence unreadable = new(ArchiveOrderEvidenceKind.Unresolved, "Game directory", orderPath, "The deployed archive order file could not be read. Close programs locking modlist.txt or check file access, then scan again.") { ProblemLane = ArchiveOrderProblemLane.Legacy };
            return Profile(archives, discovered, orderPath, unreadable, failures);
        }
    }

    private static Mo2ArchiveProfile Profile(Mo2Archive[] archives, string[] order, string orderPath, ArchiveOrderEvidence evidence, List<SourceAnalysisFailure> failures)
    {
        if (failures.Any(value => value.Surface is "Archive enumeration" or "Archive fingerprint")) evidence = new ArchiveOrderEvidence(ArchiveOrderEvidenceKind.Unresolved, evidence.Provider, evidence.SourcePath, "At least one deployed legacy archive could not be fingerprinted, so the archive set is incomplete.") { SourcePaths = evidence.SourcePaths, IgnoredEntries = evidence.IgnoredEntries, MissingEntries = evidence.MissingEntries, UnlistedArchives = evidence.UnlistedArchives, DuplicateEntries = evidence.DuplicateEntries, SourceFingerprints = evidence.SourceFingerprints, AbsentSources = evidence.AbsentSources, ProblemLane = ArchiveOrderProblemLane.Legacy, IncompleteArchiveLane = ArchiveOrderProblemLane.Legacy };
        return new Mo2ArchiveProfile("Deployed game", orderPath, archives, order, evidence) { Failures = failures.ToArray() };
    }
}
