using ConflictStudio.Core;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ConflictStudio.App;

public sealed record ProfileScanReceiptHistory(ProfileScanReceipt? Receipt, string? PreservedInvalidPath, bool InvalidHistory)
{
    public bool CanReplaceLatest => !InvalidHistory || PreservedInvalidPath is not null;

    public static ProfileScanReceiptHistory ReadOrPreserveInvalid(string latestPath, string preservedPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(latestPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(preservedPath);
        try
        {
            return new ProfileScanReceiptHistory(ProfileScanReceiptStore.Read(latestPath), null, false);
        }
        catch (Exception exception) when (exception is ProfileScanReceiptException or IOException or UnauthorizedAccessException)
        {
            return PreserveIncompatible(latestPath, preservedPath);
        }
    }

    public static ProfileScanReceiptHistory PreserveIncompatible(string latestPath, string preservedPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(latestPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(preservedPath);
        try
        {
            return new ProfileScanReceiptHistory(null, PreserveWithoutOverwrite(latestPath, Path.GetFullPath(preservedPath)), true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ProfileScanReceiptHistory(null, null, true);
        }
    }

    public static Exception? TryPersist(Action persist)
    {
        ArgumentNullException.ThrowIfNull(persist);
        try
        {
            persist();
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return exception;
        }
    }

    private static string? PreserveWithoutOverwrite(string latestPath, string requestedPath)
    {
        string directory = Path.GetDirectoryName(requestedPath)!;
        string name = Path.GetFileNameWithoutExtension(requestedPath);
        string extension = Path.GetExtension(requestedPath);
        Directory.CreateDirectory(directory);
        for (int index = 0; index < 1000; index++)
        {
            string candidate = index == 0 ? requestedPath : Path.Combine(directory, $"{name}-{index}{extension}");
            try
            {
                File.Move(latestPath, candidate, false);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate)) { continue; }
        }
        return null;
    }
}

public sealed record ProfileScanReceiptPersistenceResult(ProfileScanDrift? Drift, bool InvalidHistory, bool IncompatibleHistory, string? PreservedInvalidPath, string TimestampedScanPath, bool LatestReplaced, ProfileScanReceipt? PreviousReceipt = null, string? CleanupWarning = null);

public static class ProfileScanReceiptPersistence
{
    private static readonly string[] DriftFields = typeof(ProfileScanDrift).GetProperties().Select(field => field.Name).ToArray();
    private const string Stamp = "yyyyMMddTHHmmssfffffffZ";
    private const string LegacyStamp = "yyyyMMddTHHmmssfffZ";

    public static ProfileScanReceiptPersistenceResult Save(string directory, ProfileScanReceipt receipt, Func<string, string, ProfileScanReceiptHistory>? readHistory = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(receipt);
        cancellationToken.ThrowIfCancellationRequested();
        string fullDirectory = Path.GetFullPath(directory);
        string mutexIdentity = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fullDirectory.TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant())));
        using Mutex mutex = new(false, "Local\\CyberpunkConflictStudio-ReceiptHistory-" + mutexIdentity);
        bool ownsMutex = false;
        try
        {
            try
            {
                if (cancellationToken.CanBeCanceled)
                {
                    int result = WaitHandle.WaitAny([mutex, cancellationToken.WaitHandle], TimeSpan.FromSeconds(30));
                    if (result == 1) throw new OperationCanceledException(cancellationToken);
                    ownsMutex = result == 0;
                }
                else ownsMutex = mutex.WaitOne(TimeSpan.FromSeconds(30));
            }
            catch (AbandonedMutexException) { ownsMutex = true; }
            if (!ownsMutex) throw new IOException("Another scan is saving this profile's history. Try again after it finishes.");
            cancellationToken.ThrowIfCancellationRequested();
            return SaveLocked(fullDirectory, receipt, readHistory);
        }
        finally
        {
            if (ownsMutex) mutex.ReleaseMutex();
        }
    }

    private static ProfileScanReceiptPersistenceResult SaveLocked(string fullDirectory, ProfileScanReceipt receipt, Func<string, string, ProfileScanReceiptHistory>? readHistory)
    {
        string latestPath = Path.Combine(fullDirectory, "latest.json");
        string stamp = receipt.ScannedAtUtc.ToString(Stamp, System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
        string timestampedPath = Path.Combine(fullDirectory, "scan-" + stamp + ".json.gz");
        ProfileScanReceiptStore.Write(timestampedPath, receipt, overwrite: false);

        ProfileScanReceiptHistory legacy = new(null, null, false);
        bool incompatible = false;
        string? warning = null;
        List<(DateTimeOffset Date, string Path)> scans = [(receipt.ScannedAtUtc, timestampedPath)];
        if (File.Exists(latestPath))
        {
            string preservedPath = Path.Combine(fullDirectory, "invalid-latest-" + stamp + ".json");
            legacy = (readHistory ?? ProfileScanReceiptHistory.ReadOrPreserveInvalid)(latestPath, preservedPath);
            if (legacy.Receipt is { } latest && !SameProfile(latest, receipt))
            {
                incompatible = true;
                legacy = ProfileScanReceiptHistory.PreserveIncompatible(latestPath, preservedPath);
            }
        }

        ProfileScanReceipt? previous = null;
        ProfileScanDrift? drift = null;
        bool IncludeComparable(ProfileScanReceipt candidate, string path)
        {
            ProfileScanDrift comparison;
            try { comparison = ProfileScanDriftAnalyzer.Compare(candidate, receipt); }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NullReferenceException or IndexOutOfRangeException or KeyNotFoundException)
            {
                warning ??= $"Kept {Path.GetFileName(path)} because its scan data could not be compared. {exception.Message}";
                return false;
            }
            scans.Add((candidate.ScannedAtUtc, path));
            if (previous is null || candidate.ScannedAtUtc > previous.ScannedAtUtc)
            {
                previous = candidate;
                drift = comparison;
            }
            return true;
        }
        bool usableLatest = legacy.Receipt is not null && IncludeComparable(legacy.Receipt, latestPath);
        foreach (string path in Directory.EnumerateFiles(fullDirectory, "scan-*.json*"))
        {
            if (path == timestampedPath || !TryDate(path, "scan-", out DateTimeOffset date)) continue;
            try
            {
                ProfileScanReceipt candidate = ProfileScanReceiptStore.Read(path);
                if (!SameProfile(candidate, receipt) || !MatchesStamp(candidate.ScannedAtUtc, date, path)) continue;
                if (usableLatest && legacy.Receipt?.ScannedAtUtc == candidate.ScannedAtUtc && SameBytes(latestPath, path))
                {
                    File.Delete(path);
                    continue;
                }
                IncludeComparable(candidate, path);
            }
            catch (Exception exception) when (exception is ProfileScanReceiptException or IOException or UnauthorizedAccessException)
            {
                warning ??= $"Kept {Path.GetFileName(path)}. {exception.Message}";
            }
        }

        bool replaceLatest = legacy.CanReplaceLatest && (previous is null || previous.ScannedAtUtc <= receipt.ScannedAtUtc);
        if (!replaceLatest)
        {
            previous = null;
            drift = null;
        }
        RemoveOlder(scans, ref warning);
        if (drift is not null)
        {
            try
            {
                string driftPath = Path.Combine(fullDirectory, "drift-" + stamp + ".json");
                string temporary = driftPath + ".tmp";
                try
                {
                    using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        JsonSerializer.Serialize(stream, drift);
                        stream.Flush(true);
                    }
                    File.Move(temporary, driftPath);
                }
                finally { File.Delete(temporary); }
                RetainDrifts(fullDirectory, ref warning);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                warning ??= "Could not update scan differences. " + exception.Message;
            }
        }
        return new ProfileScanReceiptPersistenceResult(drift, legacy.InvalidHistory, incompatible, legacy.PreservedInvalidPath, timestampedPath, replaceLatest, previous, warning);
    }

    private static bool SameProfile(ProfileScanReceipt candidate, ProfileScanReceipt receipt)
        => candidate.ManagerKind == receipt.ManagerKind && candidate.ProfileName == receipt.ProfileName
            && !string.IsNullOrWhiteSpace(candidate.InstallationId) && candidate.InstallationId == receipt.InstallationId;

    private static bool SameBytes(string left, string right)
    {
        using FileStream first = File.OpenRead(left);
        using FileStream second = File.OpenRead(right);
        return first.Length == second.Length && SHA256.HashData(first).AsSpan().SequenceEqual(SHA256.HashData(second));
    }

    private static bool MatchesStamp(DateTimeOffset timestamp, DateTimeOffset date, string path)
        => path.EndsWith(".gz", StringComparison.Ordinal) ? timestamp == date : timestamp.AddTicks(-(timestamp.Ticks % TimeSpan.TicksPerMillisecond)) == date;

    private static bool TryDate(string path, string prefix, out DateTimeOffset date)
    {
        date = default;
        string name = Path.GetFileName(path);
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return false;
        bool compressed = name.EndsWith(".json.gz", StringComparison.Ordinal);
        if (!compressed && !name.EndsWith(".json", StringComparison.Ordinal)) return false;
        string stem = name[prefix.Length..^(compressed ? 8 : 5)];
        int separator = stem.IndexOf('-');
        if (separator >= 0 && !Guid.TryParseExact(stem[(separator + 1)..], "N", out _)) return false;
        if (prefix == "scan-" && compressed != (separator >= 0)) return false;
        return DateTimeOffset.TryParseExact(separator < 0 ? stem : stem[..separator], separator < 0 ? LegacyStamp : Stamp,
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out date);
    }

    private static void RemoveOlder(List<(DateTimeOffset Date, string Path)> scans, ref string? warning)
    {
        foreach (var obsolete in scans.OrderByDescending(scan => scan.Date).Skip(2))
        {
            try { File.Delete(obsolete.Path); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                warning ??= $"Could not remove {Path.GetFileName(obsolete.Path)}. {exception.Message}";
            }
        }
    }

    private static void RetainDrifts(string directory, ref string? warning)
    {
        List<(DateTimeOffset Date, string Path)> drifts = [];
        foreach (string path in Directory.EnumerateFiles(directory, "drift-*.json"))
        {
            if (!TryDate(path, "drift-", out DateTimeOffset date)) continue;
            try
            {
                using FileStream stream = File.OpenRead(path);
                using JsonDocument document = JsonDocument.Parse(stream);
                JsonElement root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.EnumerateObject().Count() == DriftFields.Length &&
                    DriftFields.All(field => root.TryGetProperty(field, out JsonElement value) && value.ValueKind == JsonValueKind.Array))
                    drifts.Add((date, path));
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                warning ??= $"Kept {Path.GetFileName(path)}. {exception.Message}";
            }
        }
        RemoveOlder(drifts, ref warning);
    }
}
