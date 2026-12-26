using ConflictStudio.Core;
using System.Globalization;

namespace ConflictStudio.App;

internal readonly record struct WinnerPair(string Before, string After);

internal sealed record WinnerGroup(WinnerPair? Pair, string Label)
{
    public override string ToString() => Label;
}

internal sealed record WinnerChangeInfo(WinnerPair Pair, ArchivePayloadRelation Content)
{
    public string ContentLabel => Content switch
    {
        ArchivePayloadRelation.Different => "Different",
        ArchivePayloadRelation.Identical => "Identical",
        _ => "Unknown"
    };
}

internal sealed class WinnerChangeView
{
    private readonly Dictionary<ulong, WinnerChangeInfo> _details;

    public WinnerChangeView(IReadOnlyList<ArchiveWinnerDelta> changes, Func<ulong, ResourceConflict?> resource)
    {
        Changes = changes;
        _details = new(changes.Count);
        Dictionary<WinnerPair, int> pairs = [];
        int different = 0;
        int identical = 0;
        int uncertain = 0;
        foreach (var change in changes)
        {
            var conflict = resource(change.ResourceHash);
            ResourceProvider? before = Supplier(conflict, change.BeforeWinner);
            ResourceProvider? after = Supplier(conflict, change.AfterWinner);
            var pair = new WinnerPair(before?.Provider ?? change.BeforeWinner, after?.Provider ?? change.AfterWinner);
            var content = before is null || after is null ? ArchivePayloadRelation.Unknown : ResourcePayloadIdentity.Compare(before, after);
            _details.Add(change.ResourceHash, new WinnerChangeInfo(pair, content));
            if (change.BeforeWinner == "Unresolved" || change.AfterWinner == "Unresolved") uncertain++;
            if (content == ArchivePayloadRelation.Different) different++;
            if (content == ArchivePayloadRelation.Identical) identical++;
            pairs[pair] = pairs.GetValueOrDefault(pair) + 1;
        }
        Groups = [new(null, "All suppliers"), .. pairs.OrderByDescending(entry => entry.Value)
            .ThenBy(entry => entry.Key.Before, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Key.After, StringComparer.OrdinalIgnoreCase)
            .Select(entry => new WinnerGroup(entry.Key, $"{entry.Value:N0} · {entry.Key.Before} → {entry.Key.After}"))];
        string unresolved = uncertain == 0 ? "" : $" · {uncertain:N0} uncertain";
        int known = changes.Count - uncertain;
        string changed = known == 1 ? "1 file changes supplier" : $"{known:N0} files change supplier";
        Summary = $"{changed}{unresolved}. Content · {different:N0} different · {identical:N0} identical · {changes.Count - different - identical:N0} unknown";
    }

    public IReadOnlyList<ArchiveWinnerDelta> Changes { get; }
    public WinnerGroup[] Groups { get; }
    public string Summary { get; }
    public WinnerChangeInfo this[ulong hash] => _details[hash];

    private static ResourceProvider? Supplier(ResourceConflict? conflict, string archive)
    {
        if (conflict is null || archive == "Unresolved") return null;
        ResourceProvider? matched = null;
        foreach (ResourceProvider candidate in conflict.Providers)
        {
            if (!candidate.ArchiveName.Equals(archive, StringComparison.OrdinalIgnoreCase)) continue;
            if (matched is not null || RedmodArchiveIdentity.IsAmbiguousProvider(candidate, conflict.Providers)) return null;
            matched = candidate;
        }
        return matched;
    }

    public IReadOnlyList<ArchiveWinnerDelta> Filter(string query, WinnerPair? pair)
    {
        query = query.Trim();
        if (query.Length == 0 && pair is null) return Changes;
        bool hex = query.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        bool number = ulong.TryParse(hex ? query.AsSpan(2) : query, hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out ulong hash);
        return Changes.Where(change =>
        {
            var info = _details[change.ResourceHash];
            if (pair.HasValue && pair.Value != info.Pair) return false;
            return query.Length == 0 || (number && change.ResourceHash == hash)
                || change.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || change.BeforeWinner.Contains(query, StringComparison.OrdinalIgnoreCase)
                || change.AfterWinner.Contains(query, StringComparison.OrdinalIgnoreCase)
                || info.Pair.Before.Contains(query, StringComparison.OrdinalIgnoreCase)
                || info.Pair.After.Contains(query, StringComparison.OrdinalIgnoreCase)
                || info.ContentLabel.Contains(query, StringComparison.OrdinalIgnoreCase);
        }).ToArray();
    }
}
