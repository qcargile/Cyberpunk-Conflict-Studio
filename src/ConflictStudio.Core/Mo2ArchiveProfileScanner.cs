using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ConflictStudio.Core;

public sealed record Mo2Archive(string Provider, string ArchiveName, string PhysicalPath, long Size, string Sha256, [property: JsonIgnore] FingerprintSource FingerprintSource = FingerprintSource.Fresh, string? LogicalProvider = null);

public enum ArchiveOrderEvidenceKind { ManagedModlist, FilenameFallback, Unresolved }

public enum ArchiveOrderProblemLane { None, Legacy, Redmod, Combined }

public sealed record Mo2ArchivePriority(string[] Providers, string[] ProposedOrder, string? LaunchOrder);

public sealed record ArchiveOrderEvidence(ArchiveOrderEvidenceKind Kind, string? Provider, string? SourcePath, string Message)
{
    [JsonIgnore]
    public Mo2ArchivePriority? Mo2Priority { get; init; }
    [JsonIgnore]
    public string? Mo2ProfilePath { get; init; }
    [JsonIgnore]
    public string? Mo2MappingNotice { get; init; }
    [JsonIgnore]
    public bool? UsesMo2ProfileMapping { get; init; }
    [JsonIgnore]
    public string[] ShadowedSources { get; init; } = [];
    [JsonIgnore]
    public string[] InactiveSources { get; init; } = [];
    [JsonIgnore]
    public ArchiveOrderFallback? InheritedOrder { get; init; }
    [JsonIgnore]
    public bool RequiresVortexRefresh { get; init; }
    public string[] SourcePaths { get; init; } = SourcePath is null ? [] : [SourcePath];
    public string[] IgnoredEntries { get; init; } = [];
    public bool PreserveInactiveArchives { get; init; }
    public string[] MissingEntries { get; init; } = [];
    public string[] UnlistedArchives { get; init; } = [];
    public string[] DuplicateEntries { get; init; } = [];
    public Dictionary<string, string> SourceFingerprints { get; init; } = [];
    public string[] AbsentSources { get; init; } = [];
    public ArchiveOrderProblemLane ProblemLane { get; init; }
    public ArchiveOrderProblemLane IncompleteArchiveLane { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyOrderIssue { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RedmodOrderUnreadable { get; init; }
    [JsonIgnore]
    public bool IsRedmodOrder => ProblemLane == ArchiveOrderProblemLane.Redmod;
    [JsonIgnore]
    public bool IsRepairableLegacyOrder => Kind == ArchiveOrderEvidenceKind.Unresolved
        && ProblemLane == ArchiveOrderProblemLane.Legacy
        && IncompleteArchiveLane == ArchiveOrderProblemLane.None
        && SourcePath is not null
        && SourceFingerprints.Count > 0
        && (MissingEntries.Length > 0 || DuplicateEntries.Length > 0);
}

public sealed record Mo2ArchiveProfile(string ProfileName, string ProfileModlistPath, Mo2Archive[] Archives, string[] EffectiveOrder, ArchiveOrderEvidence? OrderEvidence = null)
{
    public SourceAnalysisFailure[] Failures { get; init; } = [];
}

public static class Mo2ArchiveProfileScanner
{
    private const int ArchiveFingerprintParallelism = 4;
    private static readonly ConcurrentDictionary<string, CachedFingerprint> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Mo2ArchiveProfile Scan(string modsRoot, string profileModlistPath, string? fingerprintCachePath = null, bool forceFingerprint = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsRoot);
        string mo2Root = Directory.GetParent(Path.GetFullPath(modsRoot))?.FullName ?? throw new DirectoryNotFoundException("The MO2 root could not be resolved.");
        return ScanPaths(Mo2InstancePathResolver.Resolve(mo2Root), modsRoot, profileModlistPath, fingerprintCachePath, forceFingerprint, ArchiveFingerprintParallelism, FileSha256.Fingerprint, cancellationToken);
    }

    public static Mo2ArchiveProfile ScanInstance(string mo2Root, string profileModlistPath, string? fingerprintCachePath = null, bool forceFingerprint = false, CancellationToken cancellationToken = default)
    {
        Mo2InstancePaths paths = ResolveInstance(mo2Root, profileModlistPath);
        return ScanPaths(paths, paths.ModsRoot, profileModlistPath, fingerprintCachePath, forceFingerprint, ArchiveFingerprintParallelism, FileSha256.Fingerprint, cancellationToken);
    }

    public static Mo2ArchiveProfile ScanInstance(string mo2Root, string profileModlistPath, IReadOnlyList<Mo2ActiveProvider> activeProviders, string? fingerprintCachePath = null, bool forceFingerprint = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(activeProviders);
        Mo2InstancePaths paths = ResolveInstance(mo2Root, profileModlistPath);
        return ScanPaths(paths, paths.ModsRoot, profileModlistPath, fingerprintCachePath, forceFingerprint, ArchiveFingerprintParallelism, FileSha256.Fingerprint, cancellationToken, activeProviders);
    }

    public static Mo2ArchiveProfile ScanInstance(string mo2Root, string profileModlistPath, IReadOnlyList<Mo2ActiveProvider> activeProviders, string? fingerprintCachePath, bool forceFingerprint, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(activeProviders);
        Mo2InstancePaths paths = ResolveInstance(mo2Root, profileModlistPath);
        return ScanPaths(paths, paths.ModsRoot, profileModlistPath, fingerprintCachePath, forceFingerprint, ArchiveFingerprintParallelism, FileSha256.Fingerprint, cancellationToken, activeProviders, progress);
    }

    internal static Mo2ArchiveProfile ScanInstance(string mo2Root, string profileModlistPath, IReadOnlyList<Mo2ActiveProvider> activeProviders, string? fingerprintCachePath, bool forceFingerprint, IProgress<ScanProgress>? progress, int maximumParallelism, Func<string, Action<long>?, CancellationToken, FileSha256Result> fingerprintFile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(activeProviders);
        ArgumentNullException.ThrowIfNull(fingerprintFile);
        Mo2InstancePaths paths = ResolveInstance(mo2Root, profileModlistPath);
        return ScanPaths(paths, paths.ModsRoot, profileModlistPath, fingerprintCachePath, forceFingerprint, maximumParallelism, fingerprintFile, cancellationToken, activeProviders, progress);
    }

    private static Mo2InstancePaths ResolveInstance(string mo2Root, string profileModlistPath)
    {
        Mo2InstancePaths paths = Mo2InstancePathResolver.Resolve(mo2Root);
        Mo2ProfileDiscovery.RequireMembership(paths, profileModlistPath);
        return paths;
    }

    private static Mo2ArchiveProfile ScanPaths(Mo2InstancePaths paths, string modsRoot, string profileModlistPath, string? fingerprintCachePath, bool forceFingerprint, int maximumParallelism, Func<string, Action<long>?, CancellationToken, FileSha256Result> fingerprintFile, CancellationToken cancellationToken, IReadOnlyList<Mo2ActiveProvider>? activeProviders = null, IProgress<ScanProgress>? progress = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumParallelism, 1);
        Dictionary<string, CachedFingerprint> persistent = Load(fingerprintCachePath);
        bool cacheChanged = false;
        List<SourceAnalysisFailure> failures = [];
        List<ProviderArchivePaths> sources = [];
        List<(string Provider, string Directory)> providerDirectories = [("Overwrite", Path.Combine(paths.OverwriteRoot, "archive", "pc", "mod"))];
        activeProviders ??= Mo2ProfileReader.ReadActiveProviderEntries(profileModlistPath);
        providerDirectories.AddRange(activeProviders.Select(value => (value.Name, Path.Combine(modsRoot, value.Name, "archive", "pc", "mod"))));
        if (paths.GameRoot is not null) providerDirectories.Add(("Game directory", Path.Combine(paths.GameRoot, "archive", "pc", "mod")));
        for (int index = 0; index < providerDirectories.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (string provider, string directory) = providerDirectories[index];
            progress?.Report(new ScanProgress("deployment · finding archives", index, providerDirectories.Count, provider));
            DiscoverProvider(sources, provider, directory, failures, cancellationToken);
            progress?.Report(new ScanProgress("deployment · finding archives", index + 1, providerDirectories.Count, provider));
        }
        ArchiveFingerprintWork[] work = sources.SelectMany((source, sourceIndex) => source.Paths.Select(path => new ArchiveFingerprintWork(sourceIndex, source.Provider, path))).ToArray();
        FingerprintResult?[] results = new FingerprintResult?[work.Length];
        SourceAnalysisFailure?[] fingerprintFailures = new SourceAnalysisFailure?[work.Length];
        ArchiveFingerprintProgress fingerprintProgress = new(progress, work.Select(value => value.Path).ToArray());
        Parallel.For(0, work.Length, new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = maximumParallelism }, index =>
        {
            ArchiveFingerprintWork item = work[index];
            try
            {
                fingerprintProgress.Start(item.Path);
                FingerprintResult result = Fingerprint(item.Provider, item.Path, persistent, forceFingerprint, value => fingerprintProgress.Read(item.Path, value), fingerprintFile, cancellationToken);
                results[index] = result;
                fingerprintProgress.Complete(item.Path, result.Archive.Size);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                fingerprintFailures[index] = new SourceAnalysisFailure(item.Provider, item.Path, "Archive fingerprint", exception.Message);
                fingerprintProgress.Skip(item.Path);
            }
        });
        failures.AddRange(fingerprintFailures.Where(value => value is not null).Cast<SourceAnalysisFailure>());
        for (int index = 0; index < work.Length; index++)
        {
            if (results[index]?.FreshFingerprint is not CachedFingerprint fresh) continue;
            persistent[work[index].Path] = fresh;
            cacheChanged = true;
        }
        List<Mo2Archive>[] providerArchives = sources.Select(_ => new List<Mo2Archive>()).ToArray();
        for (int index = 0; index < work.Length; index++)
        {
            if (results[index] is not null) providerArchives[work[index].SourceIndex].Add(results[index]!.Archive);
        }
        List<ProviderArchives> providers = sources.Select((source, sourceIndex) => new ProviderArchives(source.Provider, source.Directory, providerArchives[sourceIndex].ToArray())).ToList();

        Dictionary<string, Mo2Archive> effective = new(StringComparer.OrdinalIgnoreCase);
        foreach (ProviderArchives provider in providers) foreach (Mo2Archive archive in provider.Archives) effective.TryAdd(archive.ArchiveName, archive);
        Mo2Archive[] filenameOrdered = effective.Values.OrderBy(value => value.ArchiveName, StringComparer.Ordinal).ToArray();
        string? profileOrderPath = Mo2ProfileArchiveOrder.Find(paths.Root, profileModlistPath);
        (string? mappingBlocked, bool mappingUnknown) = Mo2ProfileArchiveOrder.MappingStatus(paths);
        List<OrderCandidate> orderProviders = [];
        string[] profileOrders = profileOrderPath is null ? [] : [profileOrderPath, Path.Combine(Path.GetDirectoryName(profileOrderPath)!, "archive-order", "modlist.txt")];
        if (mappingBlocked is null) orderProviders.AddRange(profileOrders.Select(path => new OrderCandidate("Profile archive order", path)));
        orderProviders.AddRange(providerDirectories.Select(item => new OrderCandidate(item.Provider, Path.Combine(item.Directory, "modlist.txt"))));
        string[] discovered = filenameOrdered.Select(archive => archive.ArchiveName).ToArray();
        (string[] order, ArchiveOrderEvidence evidence) = ResolveOrder(orderProviders, discovered, failures);
        string[] inactive = mappingBlocked is null ? [] : profileOrders.Where(File.Exists).ToArray();
        if (mappingUnknown && inactive.Length > 0)
            evidence = evidence with { Kind = ArchiveOrderEvidenceKind.Unresolved, Message = mappingBlocked!, ProblemLane = ArchiveOrderProblemLane.Legacy, MissingEntries = [], DuplicateEntries = [] };
        bool ownsSource = !paths.EnforcesArchiveOrder && string.Equals(orderProviders[0].Path, evidence.SourcePath, StringComparison.OrdinalIgnoreCase);
        ArchiveOrderFallback? inherited = null;
        if (ownsSource && evidence.Kind != ArchiveOrderEvidenceKind.Unresolved)
        {
            (string[] inheritedOrder, ArchiveOrderEvidence inheritedEvidence) = ResolveOrder(orderProviders.Skip(1).ToArray(), discovered, null);
            inherited = new ArchiveOrderFallback(inheritedOrder, inheritedEvidence);
        }
        Dictionary<string, Mo2Archive> byName = filenameOrdered.ToDictionary(value => value.ArchiveName, StringComparer.OrdinalIgnoreCase);
        Mo2Archive[] ordered = order.Select(value => byName[value]).ToArray();
        if (failures.Any(value => value.Surface is "Archive enumeration" or "Archive fingerprint")) evidence = Unresolved(evidence, "At least one active legacy archive could not be fingerprinted, so the archive set is incomplete.");
        evidence = evidence with
        {
            Mo2ProfilePath = profileOrderPath is null ? null : Path.GetFullPath(profileModlistPath),
            UsesMo2ProfileMapping = profileOrderPath is not null && mappingBlocked is null,
            Mo2MappingNotice = inactive.Length > 0 || mappingUnknown ? mappingBlocked : null,
            InactiveSources = inactive,
            InheritedOrder = evidence.Kind == ArchiveOrderEvidenceKind.Unresolved ? null : inherited,
            PreserveInactiveArchives = mappingBlocked is null && profileOrderPath is not null && evidence.SourcePath is not null && Mo2ProfileArchiveOrder.IsProfilePath(profileModlistPath, evidence.SourcePath),
            Mo2Priority = DescribePriority(paths, activeProviders, providerDirectories, providers, ordered)
        };
        if (cacheChanged && fingerprintCachePath is not null)
        {
            try
            {
                Save(fingerprintCachePath, persistent);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failures.Add(new SourceAnalysisFailure("Fingerprint cache", fingerprintCachePath, "Fingerprint cache", exception.Message));
            }
        }
        return new Mo2ArchiveProfile(Path.GetFileName(Path.GetDirectoryName(profileModlistPath)!), profileModlistPath, ordered, order, evidence) { Failures = failures.ToArray() };
    }

    private static Mo2ArchivePriority DescribePriority(Mo2InstancePaths paths, IReadOnlyList<Mo2ActiveProvider> active, List<(string Provider, string Directory)> directories, List<ProviderArchives> providers, Mo2Archive[] ordered)
    {
        var byDirectory = providers.ToLookup(provider => provider.Directory, StringComparer.OrdinalIgnoreCase);
        var winners = ordered.ToDictionary(archive => archive.ArchiveName, StringComparer.OrdinalIgnoreCase);
        var positions = ordered.Select((archive, index) => (archive.ArchiveName, index)).ToDictionary(pair => pair.ArchiveName, pair => pair.index, StringComparer.OrdinalIgnoreCase);
        List<string> rows = [];
        List<string> proposed = [];
        List<string> launch = [];
        int managedFiles = 0;
        for (int index = 0; index < directories.Count; index++)
        {
            (string provider, string directory) = directories[index];
            bool managed = index > 0 && index <= active.Count;
            Mo2Archive[] members = byDirectory[directory].SelectMany(value => value.Archives).ToArray();
            if (!managed && members.Length == 0) continue;
            string label = managed ? $"{active[index - 1].Priority} · {provider}" : provider;
            string[] names = members.Select(archive => winners[archive.ArchiveName] == archive ? archive.ArchiveName : $"{archive.ArchiveName} (supplied by {winners[archive.ArchiveName].Provider})").ToArray();
            rows.Add(label + " — " + (names.Length == 0 ? "no legacy archives found" : string.Join(", ", names)));
            proposed.AddRange(members.Where(archive => winners[archive.ArchiveName] == archive).OrderBy(archive => positions[archive.ArchiveName]).Select(archive => archive.ArchiveName));
            if (paths.EnforcesArchiveOrder && managed && names.Length > 0)
            {
                managedFiles += members.Length;
                launch.Add(provider + " — " + string.Join(", ", members.Select(archive => archive.ArchiveName)));
            }
        }
        if (!paths.ReversesArchiveOrder) launch.Reverse();
        string? prediction = !paths.EnforcesArchiveOrder ? null : managedFiles < 2
            ? "Fewer than two managed archives were found. MO2's Cyberpunk plugin normally removes a nonempty order list during launch preparation. Verify the resulting filename order in MO2."
            : $"MO2 prepares the list at launch ({(paths.ReversesArchiveOrder ? "highest" : "lowest")} priority first). Expected groups follow. The plugin lists managed files only, including duplicate names. Order inside each group requires verification.\n" + string.Join("\n", launch);
        return new Mo2ArchivePriority(rows.ToArray(), proposed.ToArray(), prediction);
    }

    private static void DiscoverProvider(List<ProviderArchivePaths> sources, string provider, string directory, List<SourceAnalysisFailure> failures, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directory)) return;
        try
        {
            List<string> paths = [];
            foreach (string path in Directory.EnumerateFiles(directory, "*.archive", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                paths.Add(path);
            }
            paths.Sort((left, right) => StringComparer.Ordinal.Compare(Path.GetFileName(left), Path.GetFileName(right)));
            sources.Add(new ProviderArchivePaths(provider, directory, paths.ToArray()));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            failures.Add(new SourceAnalysisFailure(provider, directory, "Archive enumeration", exception.Message));
            sources.Add(new ProviderArchivePaths(provider, directory, []));
        }
    }

    private static ArchiveOrderEvidence Unresolved(ArchiveOrderEvidence evidence, string message)
        => new(ArchiveOrderEvidenceKind.Unresolved, evidence.Provider, evidence.SourcePath, message)
        {
            SourcePaths = evidence.SourcePaths,
            IgnoredEntries = evidence.IgnoredEntries,
            MissingEntries = evidence.MissingEntries,
            UnlistedArchives = evidence.UnlistedArchives,
            DuplicateEntries = evidence.DuplicateEntries,
            SourceFingerprints = evidence.SourceFingerprints,
            AbsentSources = evidence.AbsentSources,
            ProblemLane = ArchiveOrderProblemLane.Legacy,
            IncompleteArchiveLane = ArchiveOrderProblemLane.Legacy
        };

    private sealed record OrderCandidate(string Provider, string Path);

    private static (string[] Order, ArchiveOrderEvidence Evidence) ResolveOrder(IReadOnlyList<OrderCandidate> candidates, string[] discovered, List<SourceAnalysisFailure>? failures)
    {
        List<string> absent = [];
        for (int index = 0; index < candidates.Count; index++)
        {
            OrderCandidate candidate = candidates[index];
            string path = Path.GetFullPath(candidate.Path);
            try
            {
                byte[]? bytes = (int)new FileInfo(path).Attributes == -1 ? null : LegacyArchiveOrder.Read(path);
                if (bytes is null)
                {
                    absent.Add(path);
                    continue;
                }
                var resolved = LegacyArchiveOrder.Resolve(discovered, candidate.Provider, path, bytes);
                return (resolved.Order, resolved.Evidence with
                {
                    AbsentSources = absent.ToArray(),
                    ShadowedSources = candidates.Skip(index + 1).Select(item => item.Path).Where(File.Exists).ToArray(),
                    InheritedOrder = null
                });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failures?.Add(new SourceAnalysisFailure(candidate.Provider, path, "Archive order", exception.Message));
                return (discovered, new ArchiveOrderEvidence(ArchiveOrderEvidenceKind.Unresolved, candidate.Provider, path, "The active archive order file could not be read. Close programs locking it or check file access, then scan again.") { AbsentSources = absent.ToArray(), ProblemLane = ArchiveOrderProblemLane.Legacy });
            }
        }
        return (discovered, new ArchiveOrderEvidence(ArchiveOrderEvidenceKind.FilenameFallback, null, null, "No active archive modlist.txt exists. Cyberpunk uses filename order.") { AbsentSources = absent.ToArray() });
    }

    private static FingerprintResult Fingerprint(string provider, string path, IReadOnlyDictionary<string, CachedFingerprint> persistent, bool forceFingerprint, Action<long> progress, Func<string, Action<long>?, CancellationToken, FileSha256Result> fingerprintFile, CancellationToken cancellationToken)
    {
        FileInfo file = new(path);
        if (!forceFingerprint && Cache.TryGetValue(path, out CachedFingerprint? cached) && cached.Size == file.Length && cached.LastWriteUtc == file.LastWriteTimeUtc) return new FingerprintResult(new Mo2Archive(provider, Path.GetFileName(path), path, cached.Size, cached.Sha256, FingerprintSource.MemoryCache));
        if (!forceFingerprint && persistent.TryGetValue(path, out cached) && cached is not null && cached.Size == file.Length && cached.LastWriteUtc == file.LastWriteTimeUtc && IsSha256(cached.Sha256))
        {
            Cache[path] = cached;
            return new FingerprintResult(new Mo2Archive(provider, Path.GetFileName(path), path, cached.Size, cached.Sha256, FingerprintSource.PersistentCache));
        }
        FileSha256Result fingerprint = fingerprintFile(path, progress, cancellationToken);
        cached = new CachedFingerprint(fingerprint.Length, fingerprint.LastWriteTimeUtc, fingerprint.Sha256);
        Cache[path] = cached;
        return new FingerprintResult(new Mo2Archive(provider, Path.GetFileName(path), path, fingerprint.Length, fingerprint.Sha256), cached);
    }

    private static Dictionary<string, CachedFingerprint> Load(string? path)
    {
        if (path is null || !File.Exists(path)) return new Dictionary<string, CachedFingerprint>(StringComparer.OrdinalIgnoreCase);
        try
        {
            CacheDocument? document = JsonSerializer.Deserialize<CacheDocument>(File.ReadAllText(path));
            return document?.SchemaVersion == 1 && document.Entries is not null ? new Dictionary<string, CachedFingerprint>(document.Entries, StringComparer.OrdinalIgnoreCase) : new Dictionary<string, CachedFingerprint>(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Dictionary<string, CachedFingerprint>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void Save(string path, Dictionary<string, CachedFingerprint> entries)
    {
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        string temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(new CacheDocument(1, entries)));
            File.Move(temporary, fullPath, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static bool IsSha256(string? value) => value is { Length: 64 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private sealed record ProviderArchives(string Provider, string Directory, Mo2Archive[] Archives);
    private sealed record ProviderArchivePaths(string Provider, string Directory, string[] Paths);
    private sealed record ArchiveFingerprintWork(int SourceIndex, string Provider, string Path);
    private sealed record FingerprintResult(Mo2Archive Archive, CachedFingerprint? FreshFingerprint = null);
    private sealed record CachedFingerprint(long Size, DateTime LastWriteUtc, string Sha256);
    private sealed record CacheDocument(int SchemaVersion, Dictionary<string, CachedFingerprint> Entries);

}
