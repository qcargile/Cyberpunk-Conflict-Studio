using ConflictStudio.Core;

namespace ConflictStudio.App;

internal enum PairResult { Higher, Lower, Identical, Unknown }

internal sealed record SharedFile(ulong Hash, string Name, PairResult Result, string Winner, string? ScannedWinner)
{
    public string Comparison => Result switch
    {
        PairResult.Higher => "Above",
        PairResult.Lower => "Below",
        PairResult.Identical => "Identical",
        _ => "Unknown"
    };

    public string Identity => $"{Name}\nResource {Hash}";
}

internal sealed record ArchiveCompetitor(string Archive, string Provider, SharedFile[] Files, bool UnlistedPair)
{
    public int Higher { get; } = Files.Count(file => file.Result == PairResult.Higher);
    public int Lower { get; } = Files.Count(file => file.Result == PairResult.Lower);
    public int Identical { get; } = Files.Count(file => file.Result == PairResult.Identical);
    public int Unknown { get; } = Files.Count(file => file.Result == PairResult.Unknown);
    public string Totals => $"{Higher:N0} above · {Lower:N0} below · {Identical:N0} identical · {Unknown:N0} unknown";
}

internal sealed class ArchiveCompetition
{
    private readonly Dictionary<ulong, ResourceConflict> _resources = [];
    private readonly Dictionary<string, List<ResourceConflict>> _byArchive = new(StringComparer.OrdinalIgnoreCase);

    public ArchiveCompetition(IEnumerable<ResourceConflict> resources)
    {
        foreach (var file in resources)
        {
            if (!_resources.TryAdd(file.ResourceHash, file)) continue;
            foreach (var provider in file.Providers)
            {
                if (!_byArchive.TryGetValue(provider.ArchiveName, out var list))
                    _byArchive.Add(provider.ArchiveName, list = []);
                if (list.Count == 0 || list[^1] != file) list.Add(file);
            }
        }
    }

    public ResourceConflict? Find(ulong hash) => _resources.GetValueOrDefault(hash);

    public bool HasFiles(string archive) => _byArchive.ContainsKey(archive);

    public IReadOnlyList<ResourceConflict> Files(string archive) =>
        _byArchive.TryGetValue(archive, out var files) ? files : [];

    public ArchiveCompetitor[] Compare(string archive, IReadOnlyList<ResourceConflict> effective, IReadOnlyList<string> unlistedArchives)
    {
        var unlisted = unlistedArchives.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool UnlistedPair(string other) => ArchiveRelationshipProjection.UnlistedRelationshipIsUnresolved(archive, other, unlisted);
        Dictionary<string, (string Owner, List<SharedFile> Files)> competitors = new(StringComparer.OrdinalIgnoreCase);
        foreach (var file in effective)
        {
            int selected = Array.FindIndex(file.Providers, p => p.ArchiveName.Equals(archive, StringComparison.OrdinalIgnoreCase));
            if (selected < 0) continue;
            var source = file.Providers[selected];
            string? prior = Find(file.ResourceHash)?.EngineWinnerArchive;
            for (int i = 0; i < file.Providers.Length; i++)
            {
                var other = file.Providers[i];
                if (source.ArchiveName.Equals(other.ArchiveName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!competitors.TryGetValue(other.ArchiveName, out var row))
                {
                    row = (other.Provider, []);
                    competitors.Add(other.ArchiveName, row);
                }
                if (row.Files.Count > 0 && row.Files[^1].Hash == file.ResourceHash) continue;
                var relation = ResourcePayloadIdentity.Compare(source, other);
                var result = relation == ArchivePayloadRelation.Identical ? PairResult.Identical
                    : relation != ArchivePayloadRelation.Different || file.Kind == ResourceConflictKind.Unresolved || UnlistedPair(other.ArchiveName)
                    || RedmodArchiveIdentity.IsAmbiguousProvider(source, file.Providers)
                    || RedmodArchiveIdentity.IsAmbiguousProvider(other, file.Providers) ? PairResult.Unknown
                    : selected < i ? PairResult.Higher : PairResult.Lower;
                row.Files.Add(new SharedFile(file.ResourceHash, file.DisplayName, result, file.EngineWinnerArchive, prior));
            }
        }
        return competitors.Select(pair => new ArchiveCompetitor(pair.Key, pair.Value.Owner, pair.Value.Files.ToArray(), UnlistedPair(pair.Key)))
            .OrderByDescending(row => row.Files.Length).ThenBy(row => row.Archive, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
