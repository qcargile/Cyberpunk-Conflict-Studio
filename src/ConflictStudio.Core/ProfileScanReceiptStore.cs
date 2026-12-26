using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ConflictStudio.Core;

public static class ProfileScanReceiptStore
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, WriteIndented = true };

    private static readonly JsonSerializerOptions Compact = new(Options) { WriteIndented = false };

    public static void Write(string path, ProfileScanReceipt receipt, bool overwrite = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Validate(receipt);
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        string temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan))
            {
                if (fullPath.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase))
                {
                    using GZipStream compressed = new(stream, CompressionLevel.Fastest, leaveOpen: true);
                    JsonSerializer.Serialize(compressed, receipt, Compact);
                }
                else JsonSerializer.Serialize(stream, receipt, Options);
                stream.Flush(true);
            }
            File.Move(temporary, fullPath, overwrite);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static ProfileScanReceipt Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            using FileStream stream = File.OpenRead(path);
            if (path.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase))
            {
                using GZipStream compressed = new(stream, CompressionMode.Decompress);
                ProfileScanReceipt current = JsonSerializer.Deserialize<ProfileScanReceipt>(compressed, Compact) ?? throw new ProfileScanReceiptException("The profile scan receipt is empty.");
                Validate(current);
                return current;
            }
            using StreamReader legacy = new(stream);
            JsonNode document = JsonNode.Parse(legacy.ReadToEnd()) ?? throw new ProfileScanReceiptException("The profile scan receipt is empty.");
            if (document["schemaVersion"]?.GetValue<int>() == 1) MigrateSchemaOne(document);
            MigrateArchiveXlFailureKinds(document);
            ProfileScanReceipt receipt = document.Deserialize<ProfileScanReceipt>(Options) ?? throw new ProfileScanReceiptException("The profile scan receipt is empty.");
            Validate(receipt);
            return receipt;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or InvalidDataException)
        {
            throw new ProfileScanReceiptException("The profile scan receipt is invalid.", exception);
        }
    }

    private static void Validate(ProfileScanReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.SchemaVersion != 2 || receipt.ScannedAtUtc.Offset != TimeSpan.Zero || string.IsNullOrWhiteSpace(receipt.ProfileName)) throw new ProfileScanReceiptException("The profile scan receipt has an unsupported header.");
        if (receipt.ActiveProviders is null || receipt.ArchiveOrder is null || receipt.ArchiveFailures is null || receipt.ResourceConflicts is null || receipt.VirtualFileShadows is null || receipt.InteractionFindings is null || receipt.RedScriptFlows is null || receipt.SharedStateWrites is null || receipt.LuaCallbacks is null || receipt.TweakOverlaps is null || receipt.ArchiveXlChains is null || receipt.ArchiveXlFailures is null) throw new ProfileScanReceiptException("The profile scan receipt is incomplete.");
    }

    private static void MigrateSchemaOne(JsonNode document)
    {
        document["schemaVersion"] = 2;
        if (document["archiveSummaries"] is not JsonArray summaries) return;
        foreach (JsonObject summary in summaries.OfType<JsonObject>())
        {
            foreach (string collection in new[] { "winning", "losing", "redundant", "unresolved", "unique" })
            {
                if (summary[collection] is not JsonArray outcomes) continue;
                foreach (JsonObject outcome in outcomes.OfType<JsonObject>())
                {
                    if (!outcome.Remove("payloadSha1", out JsonNode? value)) continue;
                    outcome["payloadFingerprint"] = value?.GetValue<string>() == "da39a3ee5e6b4b0d3255bfef95601890afd80709" ? null : value;
                }
            }
        }
    }

    private static void MigrateArchiveXlFailureKinds(JsonNode document)
    {
        if (document["archiveXlFailures"] is not JsonArray failures) return;
        foreach (JsonObject failure in failures.OfType<JsonObject>())
        {
            if (failure.ContainsKey("kind")) continue;
            string message = failure["message"]?.GetValue<string>() ?? string.Empty;
            ArchiveXlFailureKind kind = message.StartsWith("Unsupported ArchiveXL ", StringComparison.Ordinal)
                ? ArchiveXlFailureKind.Coverage
                : message.StartsWith("ArchiveXL ", StringComparison.Ordinal)
                    ? ArchiveXlFailureKind.Malformed
                    : ArchiveXlFailureKind.Operational;
            failure["kind"] = (int)kind;
        }
    }
}

public sealed class ProfileScanReceiptException(string message, Exception? innerException = null) : Exception(message, innerException);
