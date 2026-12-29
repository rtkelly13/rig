using System.Net.Http.Headers;
using System.Text.Json;

namespace Rig.Core.Exploration;

/// <summary>
/// HTTP client that performs a single-roundtrip bidirectional exploration DB sync against a peer
/// <c>rig-web</c> instance's <c>POST /api/ops/explore/sync</c> endpoint.
/// </summary>
public sealed class ExplorationSyncClient
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false,
    };

    private readonly HttpClient _http;
    private readonly TimeProvider _clock;

    /// <summary>Creates a sync client backed by <paramref name="http"/> (owned by the caller).</summary>
    public ExplorationSyncClient(HttpClient http, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        _http = http;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Exports local exploration state, posts it to <paramref name="peerUrl"/><c>/api/ops/explore/sync</c>, merges
    /// the peer's post-merge payload into <paramref name="store"/>, and records telemetry in
    /// <c>exploration_sync_state</c>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="peerUrl"/> is not a valid HTTP(S) peer base URL.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Peer base URL text validated by ExplorationVocabulary.")]
    public Task<ExplorationSyncResult> SyncAsync(
        ExplorationStore store,
        string peerUrl,
        CancellationToken cancellationToken = default) =>
        SyncAsync(store, peerUrl, recordState: true, onlyIfPeerMatches: false, cancellationToken);

    /// <summary>
    /// Exports local exploration state, posts it to <paramref name="peerUrl"/><c>/api/ops/explore/sync</c>, merges
    /// the peer's post-merge payload into <paramref name="store"/>, and optionally records telemetry in
    /// <c>exploration_sync_state</c>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="peerUrl"/> is not a valid HTTP(S) peer base URL.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Peer base URL text validated by ExplorationVocabulary.")]
    public Task<ExplorationSyncResult> SyncAsync(
        ExplorationStore store,
        string peerUrl,
        bool recordState,
        CancellationToken cancellationToken = default) =>
        SyncAsync(store, peerUrl, recordState, onlyIfPeerMatches: false, cancellationToken);

    /// <summary>
    /// Exports local exploration state, posts it to <paramref name="peerUrl"/><c>/api/ops/explore/sync</c>, merges
    /// the peer's post-merge payload into <paramref name="store"/>, and optionally records telemetry in
    /// <c>exploration_sync_state</c>. When <paramref name="onlyIfPeerMatches"/> is true (or when the peer was already
    /// saved before the request began), telemetry is only recorded if the saved peer still matches after the HTTP call.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="peerUrl"/> is not a valid HTTP(S) peer base URL.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Peer base URL text validated by ExplorationVocabulary.")]
    public async Task<ExplorationSyncResult> SyncAsync(
        ExplorationStore store,
        string peerUrl,
        bool recordState,
        bool onlyIfPeerMatches,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var normalizedPeer = ExplorationVocabulary.NormalizePeerUrl(peerUrl);
        var requireMatch = onlyIfPeerMatches
            || string.Equals(store.GetSyncState().PeerUrl, normalizedPeer, StringComparison.Ordinal);
        var endpoint = new Uri($"{normalizedPeer}/api/ops/explore/sync", UriKind.Absolute);
        var localPayload = store.ExportSyncPayload();
        var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(localPayload, Json);

        try
        {
            using var content = new ByteArrayContent(bodyBytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = content };
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var detail = ExtractErrorMessage(responseBody)
                    ?? $"Peer returned HTTP {(int)response.StatusCode} {response.ReasonPhrase}".Trim();
                return RecordFailure(store, normalizedPeer, detail, recordState, requireMatch);
            }

            var exchange = JsonSerializer.Deserialize<ExplorationSyncExchange>(responseBody, Json);
            if (exchange?.Payload is null)
            {
                return RecordFailure(store, normalizedPeer, "Peer returned an empty sync payload.", recordState, requireMatch);
            }

            var localStats = store.MergeSyncPayload(exchange.Payload);
            var syncedAt = ExplorationSchedule.FormatUtc(_clock.GetUtcNow());
            if (recordState)
            {
                _ = store.RecordSyncResult(normalizedPeer, "ok", null, onlyIfPeerMatches: requireMatch);
            }

            return new ExplorationSyncResult(
                PeerUrl: normalizedPeer,
                Status: "ok",
                SyncedAt: syncedAt,
                LocalStats: localStats,
                RemoteStats: exchange.Stats,
                Error: null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException or ArgumentException)
        {
            var message = failure is TaskCanceledException ? "Peer sync request timed out." : failure.Message;
            return RecordFailure(store, normalizedPeer, message, recordState, requireMatch);
        }
    }

    private ExplorationSyncResult RecordFailure(ExplorationStore store, string normalizedPeer, string errorMessage, bool recordState, bool requireMatch)
    {
        var nowIso = ExplorationSchedule.FormatUtc(_clock.GetUtcNow());
        if (recordState)
        {
            _ = store.RecordSyncResult(normalizedPeer, "error", errorMessage, onlyIfPeerMatches: requireMatch);
        }

        return new ExplorationSyncResult(
            PeerUrl: normalizedPeer,
            Status: "error",
            SyncedAt: nowIso,
            LocalStats: ExplorationSyncMergeStats.Zero,
            RemoteStats: null,
            Error: errorMessage);
    }

    private static string? ExtractErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var errorProp)
                && errorProp.ValueKind == JsonValueKind.String)
            {
                var text = errorProp.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }
        }
        catch (JsonException)
        {
            // Non-JSON error response; fall back to HTTP status line.
        }

        return null;
    }
}
