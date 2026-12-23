using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Rig.Core.Chrome;
using Rig.Core.Chrome.MacOS;
using Rig.Web.Ops;

namespace Rig.Web;

/// <summary>
/// Chrome tab triage routes under <c>/api/triage/tabs</c>.
/// </summary>
/// <remarks>
/// | route | answer |
/// |---|---|
/// | <c>GET /api/triage/tabs</c> | <see cref="TabTriageAnswer"/> from SQLite |
/// | <c>POST /api/triage/tabs/refresh</c> | <see cref="TabTriageAnswer"/> after reading live Chrome, History, Bookmarks, Vault and GitHub |
/// | <c>POST /api/triage/tabs/clean</c> | <see cref="TabTriageAnswer"/> after previewing or closing easy/idle-recoverable tabs |
/// | <c>POST /api/triage/tabs/action</c> | <see cref="TabTriageAnswer"/> after applying a decision (close, keep, snooze, vault_queue, vault_queue_and_close, drop, resume) |
/// | <c>POST /api/triage/tabs/export</c> | <see cref="TabTriageAnswer"/> with the generated <c>vault-triage</c> TSV ledger |
/// </remarks>
internal static class TabTriageRoutes
{
    private const string Prefix = "/api/triage/tabs";

    /// <summary>Maps the Chrome tab triage endpoints onto <paramref name="routes"/>.</summary>
    public static void Map(IEndpointRouteBuilder routes, TabTriageService service)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(service);

        routes.MapGet(Prefix, Handler(context => OpsJson.Run(() =>
        {
            var idleMinutes = OpsJson.IntParam(context, "idle_minutes", 60, 0, 43200);
            var snapshot = service.ReadSnapshot(idleMinutes);
            return Task.FromResult(OpsJson.Ok(context, ToAnswer(snapshot, service)));
        })));

        routes.MapPost($"{Prefix}/refresh", Handler(context => OpsJson.Run(async () =>
        {
            var body = await OpsJson.BodyAsync(context).ConfigureAwait(false);
            var request = OpsJson.Read<TabRefreshRequest>(body);
            var idleMinutes = ValidateIdle(request.IdleMinutes ?? 60);
            try
            {
                var snapshot = await service.RefreshAsync(
                    new TabTriageOptions(request.Profile, request.GitHub ?? true, idleMinutes),
                    context.RequestAborted).ConfigureAwait(false);
                var notice = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Refreshed {snapshot.Summary.OpenTabs} open Chrome tabs ({snapshot.Summary.AutoCloseCount} easy to close, {snapshot.Summary.VaultCandidateCount} vault candidates).");
                return OpsJson.Ok(context, ToAnswer(snapshot, service, notice: notice));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ChromeReadException or ChromeMacException)
            {
                throw new OpsRequestException(StatusCodes.Status503ServiceUnavailable, ex.Message);
            }
        })));

        routes.MapPost($"{Prefix}/clean", Handler(context => OpsJson.Run(async () =>
        {
            var body = await OpsJson.BodyAsync(context).ConfigureAwait(false);
            var request = OpsJson.Read<TabCleanRequest>(body);
            var idleMinutes = ValidateIdle(request.IdleMinutes ?? 60);
            var apply = request.Apply ?? true;
            var onlyKeys = request.TabKeys is { Count: > 0 }
                ? request.TabKeys.ToHashSet(StringComparer.Ordinal)
                : null;
            try
            {
                var result = await service.CleanAsync(
                    new TabTriageOptions(request.Profile, request.GitHub ?? true, idleMinutes, request.IncludeStaleReview ?? false),
                    apply: apply,
                    onlyTabKeys: onlyKeys,
                    cancellationToken: context.RequestAborted).ConfigureAwait(false);
                var snapshot = service.ReadSnapshot(idleMinutes);
                var errors = result.Outcomes
                    .Where(outcome => !outcome.Closed)
                    .Select(outcome => $"{outcome.Planned.Item.Label}: {outcome.Detail}")
                    .ToList();
                var notice = apply
                    ? string.Create(CultureInfo.InvariantCulture, $"Closed {result.ClosedCount} of {result.Plan.AutoCloses.Count} easy/recoverable tabs.")
                    : string.Create(CultureInfo.InvariantCulture, $"Dry run: {result.Plan.AutoCloses.Count} tabs would close.");
                return OpsJson.Ok(context, ToAnswer(snapshot, service, notice: notice, closedCount: result.ClosedCount, closeErrors: errors));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ChromeReadException or ChromeMacException)
            {
                throw new OpsRequestException(StatusCodes.Status503ServiceUnavailable, ex.Message);
            }
        })));

        routes.MapPost($"{Prefix}/action", Handler(context => OpsJson.Run(async () =>
        {
            var body = await OpsJson.BodyAsync(context).ConfigureAwait(false);
            var request = OpsJson.Read<TabActionRequest>(body);
            if (request.TabKeys is null || request.TabKeys.Count == 0)
            {
                throw new OpsRequestException(StatusCodes.Status400BadRequest, "tab_keys must contain at least one tab key");
            }

            if (string.IsNullOrWhiteSpace(request.Action))
            {
                throw new OpsRequestException(StatusCodes.Status400BadRequest, "action is required");
            }

            var idleMinutes = ValidateIdle(request.IdleMinutes ?? 60);
            TabActionResult result;
            try
            {
                result = service.ApplyAction(
                    request.TabKeys,
                    request.Action,
                    request.Note ?? string.Empty,
                    forceProtected: request.ForceProtected ?? false,
                    idleThresholdMinutes: idleMinutes);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ChromeReadException or ChromeMacException)
            {
                throw new OpsRequestException(StatusCodes.Status503ServiceUnavailable, ex.Message);
            }

            string? ledgerTsv = null;
            if (result.LedgerPath is not null && File.Exists(result.LedgerPath))
            {
                ledgerTsv = await File.ReadAllTextAsync(result.LedgerPath, context.RequestAborted).ConfigureAwait(false);
            }

            var notice = result.LedgerPath is not null
                ? string.Create(CultureInfo.InvariantCulture, $"Updated {result.UpdatedCount} tab(s), closed {result.ClosedCount}, exported {result.LedgerRowCount} queued link(s) to vault ledger.")
                : string.Create(CultureInfo.InvariantCulture, $"Updated {result.UpdatedCount} tab(s), closed {result.ClosedCount}.");
            return OpsJson.Ok(context, ToAnswer(
                result.Snapshot,
                service,
                notice: notice,
                closedCount: result.ClosedCount,
                closeErrors: result.CloseErrors,
                ledgerTsv: ledgerTsv));
        })));

        routes.MapPost($"{Prefix}/export", Handler(context => OpsJson.Run(async () =>
        {
            var body = await OpsJson.BodyAsync(context).ConfigureAwait(false);
            var request = OpsJson.Read<TabExportRequest>(body);
            var idleMinutes = ValidateIdle(request.IdleMinutes ?? 60);
            var snapshot = service.ReadSnapshot(idleMinutes);
            var published = service.PublishFeed(snapshot.Tabs, queuedOnly: request.QueuedOnly ?? false);
            var tsv = File.Exists(published.LedgerPath)
                ? await File.ReadAllTextAsync(published.LedgerPath, context.RequestAborted).ConfigureAwait(false)
                : string.Empty;
            var notice = string.Create(
                CultureInfo.InvariantCulture,
                $"Published {published.SnapshotCount} candidate(s) to {published.Directory} ({published.EventsAppended} new outbox event(s)).");
            return OpsJson.Ok(context, ToAnswer(snapshot, service, notice: notice, ledgerTsv: tsv));
        })));

        routes.MapPost($"{Prefix}/apply", Handler(context => OpsJson.Run(async () =>
        {
            var body = await OpsJson.BodyAsync(context).ConfigureAwait(false);
            var document = TabTriagePlanCodec.Parse(body);
            var dryRun = OpsJson.Flag(context, "dry_run");
            var forceProtected = OpsJson.Flag(context, "force_protected");
            try
            {
                var result = await service.ApplyPlanAsync(
                    document,
                    dryRun: dryRun,
                    forceProtected: forceProtected,
                    cancellationToken: context.RequestAborted).ConfigureAwait(false);
                return OpsJson.Ok(context, result);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ChromeReadException or ChromeMacException)
            {
                throw new OpsRequestException(StatusCodes.Status503ServiceUnavailable, ex.Message);
            }
        })));
    }

    private static int ValidateIdle(int minutes) =>
        minutes is >= 0 and <= 43200
            ? minutes
            : throw new OpsRequestException(StatusCodes.Status400BadRequest, "idle_minutes must be between 0 and 43200");

    private static TabTriageAnswer ToAnswer(
        TabTriageSnapshot snapshot,
        TabTriageService service,
        string? notice = null,
        int closedCount = 0,
        IReadOnlyList<string>? closeErrors = null,
        string? ledgerTsv = null) =>
        new(
            Tabs: [.. snapshot.Tabs.Select(tab => TabTriageItemDto.From(tab, snapshot.EventsByKey.GetValueOrDefault(tab.TabKey) ?? []))],
            Summary: snapshot.Summary,
            LastRefreshedAt: snapshot.LastRefreshedAt,
            LedgerPath: service.LedgerPath,
            FeedDir: service.FeedDirectory,
            OutboxPath: service.OutboxPath,
            SnapshotPath: service.SnapshotPath,
            ChromeAvailable: service.ChromeAvailable,
            Notice: notice,
            ClosedCount: closedCount,
            CloseErrors: closeErrors ?? [],
            LedgerTsv: ledgerTsv);

    private static Delegate Handler(Func<HttpContext, Task<IResult>> handler) => handler;
}

/// <summary>Request payload for <c>POST /api/triage/tabs/refresh</c>.</summary>
public sealed record TabRefreshRequest(bool? GitHub = null, int? IdleMinutes = null, string? Profile = null);

/// <summary>Request payload for <c>POST /api/triage/tabs/clean</c>.</summary>
public sealed record TabCleanRequest(
    bool? Apply = null,
    int? IdleMinutes = null,
    bool? IncludeStaleReview = null,
    bool? GitHub = null,
    string? Profile = null,
    IReadOnlyList<string>? TabKeys = null);

/// <summary>Request payload for <c>POST /api/triage/tabs/action</c>.</summary>
public sealed record TabActionRequest(
    IReadOnlyList<string> TabKeys,
    string Action,
    string? Note = null,
    bool? ForceProtected = null,
    int? IdleMinutes = null);

/// <summary>Request payload for <c>POST /api/triage/tabs/export</c>.</summary>
public sealed record TabExportRequest(bool? QueuedOnly = null, int? IdleMinutes = null);

/// <summary>JSON representation of a triaged Chrome tab for the web SPA.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "JSON wire DTO preserving raw Chrome tab URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "JSON wire DTO preserving raw Chrome tab URL text.")]
public sealed record TabTriageItemDto(
    string TabKey,
    string Profile,
    long WindowHandle,
    int WindowNumber,
    int TabIndex,
    string Url,
    string NormalizedUrl,
    string Title,
    string TabGroup,
    bool Pinned,
    bool Audible,
    bool Loaded,
    bool Selected,
    bool Minimized,
    double MemoryMb,
    string FirstSeenAt,
    string LastSeenAt,
    string? LastActiveAt,
    string? LastVisitAt,
    int VisitCount,
    bool OpenNow,
    string Category,
    string Bucket,
    string Disposition,
    string Reason,
    string? VaultNote,
    string? BookmarkFolder,
    bool Starred,
    string? SuggestedFolder,
    int IdleMinutes,
    int OpenMinutes,
    string IdleSource,
    int Score,
    IReadOnlyList<string> Signals,
    IReadOnlyList<TabTriageEvent> Events)
{
    /// <summary>Projects a domain <see cref="TriagedTab"/> and its events into the wire DTO.</summary>
    public static TabTriageItemDto From(TriagedTab tab, IReadOnlyList<TabTriageEvent> events)
    {
        ArgumentNullException.ThrowIfNull(tab);
        return new(
            tab.TabKey,
            tab.Profile,
            tab.WindowHandle,
            tab.WindowNumber,
            tab.TabIndex,
            tab.Url,
            tab.NormalizedUrl,
            tab.Title,
            tab.TabGroup,
            tab.Pinned,
            tab.Audible,
            tab.Loaded,
            tab.Selected,
            tab.Minimized,
            tab.MemoryMb,
            tab.FirstSeenAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            tab.LastSeenAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            tab.LastActiveAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            tab.LastVisitAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            tab.VisitCount,
            tab.OpenNow,
            tab.Category,
            tab.Bucket,
            tab.Disposition,
            tab.Reason,
            tab.VaultNote,
            tab.BookmarkFolder,
            tab.Starred,
            tab.SuggestedFolder,
            tab.IdleMinutes,
            tab.OpenMinutes,
            tab.IdleSource,
            tab.Score,
            tab.Signals,
            events);
    }
}

/// <summary>Response envelope for every <c>/api/triage/tabs</c> route.</summary>
public sealed record TabTriageAnswer(
    IReadOnlyList<TabTriageItemDto> Tabs,
    TabTriageSummary Summary,
    string? LastRefreshedAt,
    string LedgerPath,
    string FeedDir,
    string OutboxPath,
    string SnapshotPath,
    bool ChromeAvailable,
    string? Notice,
    int ClosedCount,
    IReadOnlyList<string> CloseErrors,
    string? LedgerTsv);
