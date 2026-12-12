using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Rig.Core.Storage;
using Rig.Core.Text;

namespace Rig.Core.Tools;

/// <summary>Metadata saved beside a local read-only SQLite replica.</summary>
public sealed record ReplicaMetadata(string Source, string ETag, string SyncedAt, long Bytes);

/// <summary>Outcome of pulling a remote SQLite snapshot into a local read-only replica and optional backup folder.</summary>
public sealed record ReplicaPullResult(
    bool Updated,
    string ReplicaPath,
    string ETag,
    string SyncedAt,
    long Bytes,
    string? BackupCopyPath);

/// <summary>
/// Pulls an <c>ETag</c>-gated gzipped online SQLite snapshot from a remote <c>rig web</c> server, verifies
/// <c>PRAGMA integrity_check</c>, atomically updates the local read-only replica, and optionally writes a pruned
/// snapshot copy into Personal Google Drive (ADR 0029).
/// </summary>
public static class ReplicaSync
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Companion metadata path stored beside <paramref name="replicaPath"/>.</summary>
    public static string MetadataPath(string replicaPath) => replicaPath + ".meta.json";

    /// <summary>Reads saved replica metadata, or null when no replica has been pulled yet.</summary>
    public static ReplicaMetadata? ReadMetadata(string replicaPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(replicaPath);
        var path = MetadataPath(replicaPath);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ReplicaMetadata>(File.ReadAllText(path, Encoding.UTF8), JsonOutputOptions.SnakeCaseIndented);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Pulls the latest snapshot from <paramref name="snapshotUri"/> into <paramref name="replicaPath"/>.</summary>
    public static async Task<ReplicaPullResult> PullAsync(
        HttpClient http,
        Uri snapshotUri,
        string replicaPath,
        string? backupDirectory,
        TimeProvider clock,
        int maxBackups = 10,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(snapshotUri);
        ArgumentException.ThrowIfNullOrEmpty(replicaPath);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBackups);

        var existing = ReadMetadata(replicaPath);
        using var request = new HttpRequestMessage(HttpMethod.Get, snapshotUri);
        if (existing is not null && File.Exists(replicaPath) && !string.IsNullOrWhiteSpace(existing.ETag))
        {
            _ = request.Headers.TryAddWithoutValidation("If-None-Match", existing.ETag);
        }

        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        if (response.StatusCode == HttpStatusCode.NotModified && existing is not null)
        {
            return new ReplicaPullResult(false, replicaPath, existing.ETag, existing.SyncedAt, existing.Bytes, null);
        }

        _ = response.EnsureSuccessStatusCode();

        var etag = response.Headers.ETag?.Tag
            ?? (response.Headers.TryGetValues("ETag", out var values) ? values.FirstOrDefault() : null)
            ?? string.Empty;

        var fullReplica = Path.GetFullPath(replicaPath);
        var parent = Path.GetDirectoryName(fullReplica)!;
        _ = Directory.CreateDirectory(parent);

        var staging = Path.Join(parent, $".replica-staging-{Guid.NewGuid():N}.db");
        try
        {
            var payload = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var isGzip = payload.Length >= 2 && payload[0] == 0x1F && payload[1] == 0x8B;
            if (isGzip)
            {
                using var input = new MemoryStream(payload);
                using var gzip = new GZipStream(input, CompressionMode.Decompress);
                using var output = File.Create(staging);
                await gzip.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await File.WriteAllBytesAsync(staging, payload, cancellationToken).ConfigureAwait(false);
            }

            if (!RigDatabase.VerifyIntegrity(staging))
            {
                throw new InvalidDataException($"Downloaded snapshot from {snapshotUri} failed SQLite integrity_check.");
            }

            var bytes = new FileInfo(staging).Length;
            File.Move(staging, fullReplica, overwrite: true);

            var meta = new ReplicaMetadata(snapshotUri.ToString(), etag, now, bytes);
            await File.WriteAllTextAsync(
                MetadataPath(fullReplica),
                JsonSerializer.Serialize(meta, JsonOutputOptions.SnakeCaseIndented) + "\n",
                Utf8NoBom,
                cancellationToken).ConfigureAwait(false);

            string? backupCopy = null;
            if (!string.IsNullOrWhiteSpace(backupDirectory))
            {
                backupCopy = WriteBackupCopy(fullReplica, backupDirectory, clock, maxBackups);
            }

            return new ReplicaPullResult(true, fullReplica, etag, now, bytes, backupCopy);
        }
        finally
        {
            if (File.Exists(staging))
            {
                File.Delete(staging);
            }
        }
    }

    private static string WriteBackupCopy(string verifiedReplicaPath, string backupDirectory, TimeProvider clock, int maxBackups)
    {
        _ = Directory.CreateDirectory(backupDirectory);
        var stamp = clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH-mm-ss.fff'Z'", CultureInfo.InvariantCulture);
        var destination = Path.Join(backupDirectory, $"rig_remote_{stamp}.db");
        var staging = destination + ".tmp";
        File.Copy(verifiedReplicaPath, staging, overwrite: true);
        File.Move(staging, destination, overwrite: true);

        var copies = Directory.GetFiles(backupDirectory, "rig_remote_*.db")
            .OrderBy(static f => File.GetLastWriteTimeUtc(f))
            .ThenBy(static f => f, StringComparer.Ordinal)
            .ToArray();
        foreach (var old in copies.Take(Math.Max(0, copies.Length - maxBackups)))
        {
            File.Delete(old);
        }

        return destination;
    }
}
