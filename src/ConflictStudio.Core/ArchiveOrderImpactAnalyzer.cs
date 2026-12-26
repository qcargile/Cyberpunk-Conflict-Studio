namespace ConflictStudio.Core;

public sealed record ArchiveWinnerDelta(ulong ResourceHash, string DisplayName, string BeforeWinner, string AfterWinner);

public static class ArchiveOrderImpactAnalyzer
{
    public static ArchiveWinnerDelta[] Analyze(IReadOnlyList<ResourceProvider> providers, IReadOnlyList<string> beforeOrder, IReadOnlyList<string> afterOrder, IReadOnlyList<string>? unlistedArchives = null, IReadOnlyList<string>? unreadableArchives = null, IReadOnlyList<string>? proposedUnlisted = null, ArchiveOrderProblemLane priorLane = ArchiveOrderProblemLane.None)
    {
        ArgumentNullException.ThrowIfNull(providers);
        Dictionary<string, int> before = Positions(beforeOrder);
        Dictionary<string, int> after = Positions(afterOrder);
        HashSet<string> unlisted = (unlistedArchives ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> listed = (proposedUnlisted ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsCompared(string name) => before.ContainsKey(name) && after.ContainsKey(name);
        RdarArchiveFailure[] failures = (unreadableArchives ?? []).Where(IsCompared).Select(name => new RdarArchiveFailure("", name, "")).ToArray();
        return providers.Where(value => IsCompared(value.ArchiveName)).GroupBy(value => value.ResourceHash)
            .Where(group => group.Select(value => value.ArchiveName).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .Select(group => Create(group.Key, group.ToArray(), before, after, unlisted, listed, failures, priorLane))
            .Where(value => value.BeforeWinner != value.AfterWinner)
            .OrderBy(value => value.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static ArchiveWinnerDelta Create(ulong hash, ResourceProvider[] providers, Dictionary<string, int> before, Dictionary<string, int> after, HashSet<string> unlisted, HashSet<string> listed, RdarArchiveFailure[] failures, ArchiveOrderProblemLane priorLane)
    {
        ResourceProvider beforeWinner = providers.OrderBy(value => before.TryGetValue(value.ArchiveName, out int position) ? position : int.MaxValue).First();
        ResourceProvider afterWinner = providers.OrderBy(value => after.TryGetValue(value.ArchiveName, out int position) ? position : int.MaxValue).First();
        string display = providers.Select(value => value.ResourcePath).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? $"resource hash {hash}";
        bool beforeUnknown = (priorLane != ArchiveOrderProblemLane.None || unlisted.Count > 0 || failures.Length > 0) && ArchiveUncertainty.Crosses(providers, before, failures, priorLane, ArchiveOrderProblemLane.None, unlisted);
        bool afterUnknown = (listed.Count > 0 || failures.Length > 0) && ArchiveUncertainty.Crosses(providers, after, failures, ArchiveOrderProblemLane.None, ArchiveOrderProblemLane.None, listed);
        return new ArchiveWinnerDelta(hash, display, beforeUnknown ? "Unresolved" : beforeWinner.ArchiveName, afterUnknown ? "Unresolved" : afterWinner.ArchiveName);
    }

    private static Dictionary<string, int> Positions(IReadOnlyList<string> order) => order.Select((name, index) => new { name, index }).ToDictionary(value => value.name, value => value.index, StringComparer.OrdinalIgnoreCase);
}
