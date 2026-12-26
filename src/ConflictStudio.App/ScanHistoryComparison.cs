using ConflictStudio.Core;

namespace ConflictStudio.App;

public enum ScanHistoryChangeKind { New, Changed, NoLongerDetected, Unchanged }

public sealed record ScanHistoryEntry(ScanHistoryChangeKind ChangeKind, ConflictSurface Surface, string Target, ConflictWorkItem? Before, ConflictWorkItem? After)
{
    public string ChangeLabel => ChangeKind switch
    {
        ScanHistoryChangeKind.New => "New",
        ScanHistoryChangeKind.Changed when WinnerChanged => "Winner changed",
        ScanHistoryChangeKind.Changed => "Changed",
        ScanHistoryChangeKind.NoLongerDetected => "No longer detected",
        _ => "Unchanged"
    };

    public string Status => ChangeKind switch
    {
        ScanHistoryChangeKind.New => "Detected in current scan",
        ScanHistoryChangeKind.Changed => "Recorded evidence changed",
        ScanHistoryChangeKind.NoLongerDetected => "No longer detected",
        _ => "Unchanged"
    };

    public bool CanOpenCurrent => After is not null;
    public bool WinnerChanged => Before is { Winner: not null } && After is { Winner: not null }
        && (!string.Equals(Before.Winner, After.Winner, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Before.WinnerProvider, After.WinnerProvider, StringComparison.OrdinalIgnoreCase));
    public string SurfaceLabel => (After ?? Before)?.SurfaceLabel ?? string.Empty;
    public string ProviderSummary => WinnerChanged ? $"{Supplier(Before!)}  →  {Supplier(After!)}" : (After ?? Before)?.ProviderSummary ?? string.Empty;

    internal static string Supplier(ConflictWorkItem item)
        => item.WinnerProvider is { } provider && !string.Equals(provider, item.Winner, StringComparison.OrdinalIgnoreCase)
            ? $"{provider} ({item.Winner})" : item.Winner ?? "Unknown";
}

internal sealed record HistoryInspection(string ChangeLabel, string SurfaceLabel, string Target, string ProviderSummary, string BeforeText, string AfterText,
    string? Archive = null, string? Provider = null, ConflictWorkItem? Finding = null, ulong? ResourceHash = null)
{
    internal static IEnumerable<HistoryInspection> Winners(ScanHistoryEntry[] entries, ProfileScanReceipt previous, ProfileScanReceipt current, VirtualFileShadowChange[] shadows)
    {
        foreach (var entry in entries)
        {
            if (entry.Surface == ConflictSurface.VirtualFile || !entry.WinnerChanged) continue;
            var before = entry.Before!;
            var after = entry.After!;
            yield return new(entry.ChangeLabel, entry.SurfaceLabel, entry.Target, entry.ProviderSummary,
                $"{ScanHistoryEntry.Supplier(before)}{Environment.NewLine}{before.Summary}", $"{ScanHistoryEntry.Supplier(after)}{Environment.NewLine}{after.Summary}",
                Finding: after, ResourceHash: after.ResourceHash);
        }
        foreach (var row in ChangedCompetition(entries, previous, false)) yield return row;
        foreach (var row in ChangedCompetition(entries, current, true)) yield return row;
        if (shadows.Length == 0) yield break;
        Dictionary<string, ConflictWorkItem> byPath = new(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry.After is not { Surface: ConflictSurface.VirtualFile } finding) continue;
            foreach (string path in finding.RelatedTargets) byPath[path] = finding;
        }
        foreach (var change in shadows)
        {
            string before = change.Before.WinnerProvider;
            string after = change.After.WinnerProvider;
            if (string.IsNullOrWhiteSpace(before) || string.IsNullOrWhiteSpace(after) || string.Equals(before, after, StringComparison.OrdinalIgnoreCase)) continue;
            string path = change.After.RelativePath;
            if (!byPath.TryGetValue(path, out var finding)) continue;
            yield return new("Winner changed", finding.SurfaceLabel, path, $"{before}  →  {after}",
                $"{before} supplied {change.Before.RelativePath}.", $"{after} supplies {path}.", Finding: finding);
        }
    }

    private static IEnumerable<HistoryInspection> ChangedCompetition(ScanHistoryEntry[] entries, ProfileScanReceipt single, bool nowSingle)
    {
        if (single.ArchiveSummaries is not { Length: > 0 } summaries) yield break;
        var shared = entries.Where(entry => entry.ChangeKind == (nowSingle ? ScanHistoryChangeKind.NoLongerDetected : ScanHistoryChangeKind.New))
            .Select(entry => nowSingle ? entry.Before : entry.After)
            .Where(item => item is { ResourceHash: not null, Winner: not null })
            .ToDictionary(item => item!.ResourceHash!.Value, item => item!);
        if (shared.Count == 0) yield break;
        foreach (var archive in summaries)
        foreach (var resource in archive.Unique)
        {
            if (!shared.TryGetValue(resource.ResourceHash, out var other) || other.WinnerProvider is null) continue;
            if (string.Equals(archive.ArchiveName, other.Winner, StringComparison.OrdinalIgnoreCase)
                && string.Equals(archive.Provider, other.WinnerProvider, StringComparison.OrdinalIgnoreCase)) continue;
            string sole = $"{archive.Provider} ({archive.ArchiveName})";
            string winner = ScanHistoryEntry.Supplier(other);
            string only = $"{sole} was the only recorded supplier.";
            string multiple = $"{winner}{Environment.NewLine}{other.Summary}";
            yield return new("Winner changed", other.SurfaceLabel, nowSingle ? resource.DisplayName : other.Target, nowSingle ? $"{winner}  →  {sole}" : $"{sole}  →  {winner}",
                nowSingle ? multiple : only, nowSingle ? only : multiple, nowSingle ? archive.ArchiveName : other.Winner,
                nowSingle ? archive.Provider : other.WinnerProvider, ResourceHash: resource.ResourceHash);
        }
    }

    internal static IEnumerable<HistoryInspection> Providers(ProfileScanReceipt prior, ProfileScanReceipt active)
    {
        var previous = prior.ActiveProviders;
        var current = active.ActiveProviders;
        foreach (string name in current.Except(previous, StringComparer.OrdinalIgnoreCase))
            yield return new("Newly detected", "Mod or provider", name, name, "Not recorded as active.", "Recorded as active. Open this mod to inspect its files and findings.", Provider: name);
        foreach (string name in previous.Except(current, StringComparer.OrdinalIgnoreCase))
            yield return new("No longer detected", "Mod or provider", name, name, "Recorded as active.", "Missing from this scan. Check profile selection and coverage before assuming the mod was removed.");
    }

    internal static IEnumerable<HistoryInspection> Unlisted(ProfileScanReceipt current, ProfileScanReceipt? previous)
    {
        if (current.ArchiveOrderEvidence is not { UnlistedArchives.Length: > 0 } order) yield break;
        var prior = previous?.ArchiveOrder.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var providers = (current.ArchiveSummaries ?? []).ToDictionary(value => value.ArchiveName, value => value.Provider, StringComparer.OrdinalIgnoreCase);
        foreach (string name in order.UnlistedArchives)
        {
            bool added = prior is not null && !prior.Contains(name);
            yield return new(added ? "New and unlisted" : "Unlisted", "Archive", name, providers.GetValueOrDefault(name) ?? "",
                prior is null ? "No comparison available." : added ? "Not recorded in the earlier scan." : "Already present in the earlier scan.",
                "The current archive list omits this file. Inspect its placement before saving a new order.", Archive: name);
        }
    }

    internal static IEnumerable<HistoryInspection> Expired(IEnumerable<ConflictWorkItem> items)
    {
        foreach (var item in items)
        {
            if (item.PreviousReview is not { } review || !item.IsCodeCase) continue;
            yield return new("Review expired", item.SurfaceLabel, item.Target, item.ProviderSummary, $"Previously reviewed for {string.Join(", ", review.Providers)}.",
                $"{item.PreviousReviewReason}{Environment.NewLine}{item.Summary}", Finding: item);
        }
    }
}

public sealed record ScanHistoryComparison(ProfileScanReceipt Previous, ProfileScanReceipt Current, ScanHistoryEntry[] Entries, string ToolVersionNotice, string AnalysisNotice, string CoverageNotice)
{
    internal HistoryInspection[] WinnerChanges { get; private init; } = [];
    internal HistoryInspection[] ProviderChanges { get; } = HistoryInspection.Providers(Previous, Current).ToArray();
    internal int ChangeCount { get; } = Entries.Count(entry => entry.ChangeKind != ScanHistoryChangeKind.Unchanged);
    public bool AnalysisMayHaveChanged => string.IsNullOrWhiteSpace(Previous.AnalysisVersion) || string.IsNullOrWhiteSpace(Current.AnalysisVersion) || !string.Equals(Previous.AnalysisVersion, Current.AnalysisVersion, StringComparison.Ordinal);

    public static ScanHistoryComparison Create(ProfileScanReceipt previous, ProfileScanReceipt current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        ProfileScanDrift drift = ProfileScanDriftAnalyzer.Compare(previous, current);
        ConflictWorkItem[] before = ConflictWorkQueueBuilder.Build(previous, []);
        ConflictWorkItem[] after = ConflictWorkQueueBuilder.Build(current, []);
        IEnumerable<ScanHistoryEntry> changedEntries = drift.NewWorkItems.Select(value => Entry(ScanHistoryChangeKind.New, null, value))
            .Concat(drift.ChangedWorkItems.Select(value => Entry(ScanHistoryChangeKind.Changed, value.Before, value.After)))
            .Concat(drift.RemovedWorkItems.Select(value => Entry(ScanHistoryChangeKind.NoLongerDetected, value, null)));
        ScanHistoryEntry[] entries = changedEntries.Concat(UnchangedItems(before, after, drift))
            .OrderBy(value => value.ChangeKind)
            .ThenBy(value => value.Surface)
            .ThenBy(value => value.Target, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new ScanHistoryComparison(previous, current, entries, VersionNotice("Tool", previous.ToolVersion, current.ToolVersion, false), VersionNotice("Analyzer", previous.AnalysisVersion, current.AnalysisVersion, true), CoverageNoticeFor(previous, current))
        {
            WinnerChanges = HistoryInspection.Winners(entries, previous, current, drift.ChangedVirtualShadows).ToArray()
        };
    }

    private static IEnumerable<ScanHistoryEntry> UnchangedItems(ConflictWorkItem[] before, ConflictWorkItem[] after, ProfileScanDrift drift)
    {
        Dictionary<string, Queue<ConflictWorkItem>> remainingBefore = before.GroupBy(EvidenceIdentity, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => new Queue<ConflictWorkItem>(group), StringComparer.OrdinalIgnoreCase);
        foreach (ConflictWorkItem removed in drift.RemovedWorkItems) Dequeue(remainingBefore, EvidenceIdentity(removed));
        foreach (ConflictWorkItemChange changed in drift.ChangedWorkItems) Dequeue(remainingBefore, EvidenceIdentity(changed.Before));
        Dictionary<string, int> changedAfter = drift.NewWorkItems.Concat(drift.ChangedWorkItems.Select(value => value.After)).GroupBy(EvidenceIdentity, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        foreach (ConflictWorkItem current in after)
        {
            string identity = EvidenceIdentity(current);
            if (changedAfter.TryGetValue(identity, out int count) && count > 0)
            {
                changedAfter[identity] = count - 1;
                continue;
            }
            if (remainingBefore.TryGetValue(identity, out Queue<ConflictWorkItem>? candidates) && candidates.Count > 0) yield return Entry(ScanHistoryChangeKind.Unchanged, candidates.Dequeue(), current);
        }
    }

    private static ScanHistoryEntry Entry(ScanHistoryChangeKind kind, ConflictWorkItem? before, ConflictWorkItem? after)
    {
        ConflictWorkItem identity = after ?? before!;
        return new ScanHistoryEntry(kind, identity.Surface, identity.Target, before, after);
    }

    private static string EvidenceIdentity(ConflictWorkItem item) => item.Surface + "\0" + item.ResourceHash + "\0" + item.Target + "\0" + item.EvidenceSha256;

    private static void Dequeue(Dictionary<string, Queue<ConflictWorkItem>> values, string identity)
    {
        if (values.TryGetValue(identity, out Queue<ConflictWorkItem>? matches) && matches.Count > 0) matches.Dequeue();
    }

    private static string VersionNotice(string name, string? previous, string? current, bool analysis)
    {
        string boundary = analysis ? " Differences may include analyzer changes and are not attributed to installed mods." : string.Empty;
        if (string.IsNullOrWhiteSpace(previous) || string.IsNullOrWhiteSpace(current)) return $"{name} version was not recorded for one or both scans.{boundary}";
        if (!string.Equals(previous, current, StringComparison.Ordinal)) return $"{name} version changed from {previous} to {current}.{boundary}";
        return $"{name} version {current} was used for both scans.";
    }

    private static string CoverageNoticeFor(ProfileScanReceipt previous, ProfileScanReceipt current)
    {
        string before = CoverageSignature(previous);
        string after = CoverageSignature(current);
        string prefix = string.Equals(before, after, StringComparison.Ordinal) ? "Recorded coverage counts and read issues are unchanged." : "Recorded coverage counts or read issues changed between scans.";
        return $"{prefix} Before: {CoverageSummary(previous)}. Current: {CoverageSummary(current)}.";
    }

    private static string CoverageSignature(ProfileScanReceipt receipt)
    {
        CodeCoverageReceipt? coverage = receipt.CodeCoverage;
        string archiveFailures = string.Join(";", receipt.ArchiveFailures.Select(value => value.Provider + "\0" + value.ArchiveName).Order(StringComparer.OrdinalIgnoreCase));
        string archiveXlFailures = string.Join(";", receipt.ArchiveXlFailures.Select(value => value.Provider + "\0" + value.FilePath).Order(StringComparer.OrdinalIgnoreCase));
        string sourceFailures = string.Join(";", (receipt.SourceFailures ?? []).Select(value => value.Provider + "\0" + value.FilePath + "\0" + value.Surface).Order(StringComparer.OrdinalIgnoreCase));
        return string.Join("|", receipt.ArchiveFailures.Length, archiveFailures, receipt.ArchiveXlFailures.Length, archiveXlFailures, receipt.SourceFailures?.Length ?? 0, sourceFailures, coverage?.UnsupportedTweakFiles ?? -1, coverage?.UnreadableInputs ?? -1, coverage?.LiteralCallbacks ?? -1, coverage?.DynamicCallbacks ?? -1, coverage is null ? "not-recorded" : string.Join(";", coverage.Sources.Select(value => value.Surface + ":" + value.AnalyzedFiles).Order(StringComparer.OrdinalIgnoreCase)));
    }

    private static string CoverageSummary(ProfileScanReceipt receipt)
    {
        CodeCoverageReceipt? coverage = receipt.CodeCoverage;
        if (coverage is null) return $"code coverage not recorded; archive failures={receipt.ArchiveFailures.Length}; ArchiveXL failures={receipt.ArchiveXlFailures.Length}; source failures={receipt.SourceFailures?.Length ?? 0}";
        return $"analyzed={string.Join(", ", coverage.Sources.Select(value => value.Surface + " " + value.AnalyzedFiles))}; unsupported={coverage.UnsupportedTweakFiles}; unreadable={coverage.UnreadableInputs}; dynamic={coverage.DynamicCallbacks}; archive failures={receipt.ArchiveFailures.Length}; ArchiveXL failures={receipt.ArchiveXlFailures.Length}; source failures={receipt.SourceFailures?.Length ?? 0}";
    }
}
