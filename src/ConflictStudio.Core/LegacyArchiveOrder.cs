using System.Security.Cryptography;
using System.Text;

namespace ConflictStudio.Core;

public sealed record ArchiveOrderFallback(string[] Order, ArchiveOrderEvidence Evidence);

public static class LegacyArchiveOrder
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static byte[]? Read(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    public static (string[] Order, ArchiveOrderEvidence Evidence) Resolve(string[] discovered, string provider, string path, byte[]? bytes)
    {
        string[] names = discovered.Order(StringComparer.Ordinal).ToArray();
        string fullPath = Path.GetFullPath(path);
        ArchiveOrderEvidence native = new(ArchiveOrderEvidenceKind.FilenameFallback, provider, null, "No active archive modlist.txt exists. Cyberpunk uses filename order.")
        {
            AbsentSources = [fullPath]
        };
        if (bytes is null) return (names, native);
        Dictionary<string, string> fingerprints = new(StringComparer.OrdinalIgnoreCase) { [fullPath] = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
        string[] lines;
        try
        {
            string text = StrictUtf8.GetString(bytes);
            if (text.Contains('\0')) return Invalid();
            lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.TrimStart('\uFEFF').Trim()).Where(line => line.Length != 0).ToArray();
        }
        catch (DecoderFallbackException) { return Invalid(); }

        var active = names.ToDictionary(name => name, StringComparer.OrdinalIgnoreCase);
        List<string> order = [];
        HashSet<string> listed = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> inactive = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> duplicate = new(StringComparer.OrdinalIgnoreCase);
        int other = 0;
        foreach (string line in lines)
        {
            if (!ArchiveOrderText.IsArchive(line) || ArchiveOrderText.IsComment(line) && !active.ContainsKey(line))
            {
                other++;
                continue;
            }
            if (line.AsSpan().IndexOfAny(InvalidNameChars) >= 0 || line.Length == ".archive".Length) return Invalid();
            if (!active.TryGetValue(line, out string? filename)) inactive.Add(line);
            else if (!listed.Add(filename)) duplicate.Add(filename);
            else order.Add(filename);
        }

        string[] missing = names.Where(name => !listed.Contains(name)).ToArray();
        bool invalid = duplicate.Count != 0;
        string message = invalid
            ? $"Duplicate active archives in the order: {string.Join(", ", duplicate)}. Review the proposed repair before saving."
            : order.Count == 0
                ? "The order file contains no active archive names. Filename order is the expected fallback."
                : $"Archive order comes from {provider}. The first archive supplying a file wins.";
        if (order.Count != 0 && missing.Length != 0) message += $" Unlisted archives follow listed archives. Their relative order is uncertain: {string.Join(", ", missing)}.";
        if (inactive.Count != 0) message += $" Ignored inactive entries: {string.Join(", ", inactive)}.";
        if (other > 0) message += $" Other lines preserved on save: {other:N0}.";
        order.AddRange(missing);
        return (order.ToArray(), new ArchiveOrderEvidence(invalid ? ArchiveOrderEvidenceKind.Unresolved : ArchiveOrderEvidenceKind.ManagedModlist, provider, fullPath, message)
        {
            SourceFingerprints = fingerprints,
            MissingEntries = missing,
            UnlistedArchives = invalid ? [] : missing,
            IgnoredEntries = inactive.ToArray(),
            DuplicateEntries = duplicate.ToArray(),
            ProblemLane = invalid ? ArchiveOrderProblemLane.Legacy : ArchiveOrderProblemLane.None,
            InheritedOrder = new ArchiveOrderFallback(names, native)
        });

        (string[], ArchiveOrderEvidence) Invalid() => (names, new ArchiveOrderEvidence(ArchiveOrderEvidenceKind.Unresolved, provider, fullPath,
            "The archive order file contains invalid text or paths. Use UTF-8 with one archive filename per line, then scan again.")
        {
            SourceFingerprints = fingerprints,
            ProblemLane = ArchiveOrderProblemLane.Legacy
        });
    }

    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    public static bool SameSource(ArchiveOrderEvidence? expected, ArchiveOrderEvidence? actual)
    {
        if (expected is null || actual is null) return expected == actual;
        return expected.Kind == actual.Kind
            && string.Equals(expected.Provider, actual.Provider, StringComparison.OrdinalIgnoreCase)
            && string.Equals(expected.SourcePath, actual.SourcePath, StringComparison.OrdinalIgnoreCase)
            && expected.SourceFingerprints.Count == actual.SourceFingerprints.Count
            && expected.SourceFingerprints.All(pair => actual.SourceFingerprints.TryGetValue(pair.Key, out string? hash) && hash == pair.Value)
            && expected.AbsentSources.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(actual.AbsentSources);
    }
}
