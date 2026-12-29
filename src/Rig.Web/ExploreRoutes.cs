using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Rig.Core.Exploration;
using Rig.Web.Ops;

namespace Rig.Web;

/// <summary>
/// Online exploration routes under <c>/api/ops/explore</c>.
/// </summary>
/// <remarks>
/// | route | answer |
/// |---|---|
/// | <c>GET /api/ops/explore</c> | <see cref="ExploreSnapshotAnswer"/> (<c>{sources, urls, stats}</c>) |
/// | <c>POST /api/ops/explore/sources</c> | <see cref="ExploreSourceDto"/> after creating or updating a source |
/// | <c>POST /api/ops/explore/sources/toggle</c> | <see cref="ExploreSourceDto"/> after enabling or disabling a source |
/// | <c>POST /api/ops/explore/sources/reset-due</c> | <see cref="ExploreSourceDto"/> after clearing <c>next_check_at</c> |
/// | <c>POST /api/ops/explore/sources/delete</c> | <see cref="ExploreDeleteAnswer"/> after deleting a source |
/// | <c>POST /api/ops/explore/sources/seed</c> | <see cref="SeedResult"/> after idempotently seeding defaults |
/// | <c>POST /api/ops/explore/urls/policy</c> | <see cref="ExploredUrl"/> after updating a URL's recheck policy, verdict, or reason |
/// </remarks>
internal static class ExploreRoutes
{
    private const string Prefix = "/api/ops/explore";

    /// <summary>Maps the exploration endpoints onto <paramref name="routes"/>.</summary>
    public static void Map(IEndpointRouteBuilder routes, ExplorationStore store, string catalogPath, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrEmpty(catalogPath);
        var time = clock ?? TimeProvider.System;

        routes.MapGet(Prefix, Handler(context => OpsJson.Run(() =>
        {
            var query = OpsJson.Param(context, "q");
            var policy = OpsJson.Param(context, "policy");
            var enabled = ParseOptionalBool(context, "enabled");
            var limit = OpsJson.IntParam(context, "limit", 200, 1, 1000);
            var snapshot = store.GetSnapshot(query, policy, enabled, limit);
            var now = time.GetUtcNow();
            var answer = new ExploreSnapshotAnswer(
                Sources: [.. snapshot.Sources.Select(source => ExploreSourceDto.From(source, now))],
                Urls: snapshot.Urls,
                Stats: snapshot.Stats);
            return Task.FromResult(OpsJson.Ok(context, answer));
        })));

        routes.MapPost($"{Prefix}/sources", Handler(context => OpsJson.Run(async () =>
        {
            var body = await OpsJson.BodyAsync(context).ConfigureAwait(false);
            var request = OpsJson.Read<ExploreSourceRequest>(body);
            var saved = store.UpsertSource(new ExplorationSourceInput(
                Id: request.Id,
                Name: request.Name,
                Url: request.Url,
                Kind: request.Kind,
                Cadence: request.Cadence,
                ScheduleCron: request.ScheduleCron,
                Timezone: request.Timezone,
                Priority: request.Priority,
                MaxItems: request.MaxItems,
                Enabled: request.Enabled ?? true,
                Topics: request.Topics,
                Notes: request.Notes,
                ResetDue: request.ResetDue ?? false));
            return OpsJson.Ok(context, ExploreSourceDto.From(saved, time.GetUtcNow()));
        })));

        routes.MapPost($"{Prefix}/sources/toggle", Handler(context => OpsJson.Run(async () =>
        {
            var body = await OpsJson.BodyAsync(context).ConfigureAwait(false);
            var request = OpsJson.Read<ExploreToggleRequest>(body);
            if (string.IsNullOrWhiteSpace(request.Id))
            {
                throw new OpsRequestException(StatusCodes.Status400BadRequest, "id is required");
            }

            var updated = store.SetSourceEnabled(request.Id, request.Enabled)
                ?? throw new OpsRequestException(StatusCodes.Status404NotFound, $"Unknown exploration source: {request.Id}");
            return OpsJson.Ok(context, ExploreSourceDto.From(updated, time.GetUtcNow()));
        })));

        routes.MapPost($"{Prefix}/sources/reset-due", Handler(context => OpsJson.Run(async () =>
        {
            var body = await OpsJson.BodyAsync(context).ConfigureAwait(false);
            var request = OpsJson.Read<ExploreIdRequest>(body);
            if (string.IsNullOrWhiteSpace(request.Id))
            {
                throw new OpsRequestException(StatusCodes.Status400BadRequest, "id is required");
            }

            var updated = store.ResetSourceDue(request.Id)
                ?? throw new OpsRequestException(StatusCodes.Status404NotFound, $"Unknown exploration source: {request.Id}");
            return OpsJson.Ok(context, ExploreSourceDto.From(updated, time.GetUtcNow()));
        })));

        routes.MapPost($"{Prefix}/sources/delete", Handler(context => OpsJson.Run(async () =>
        {
            var body = await OpsJson.BodyAsync(context).ConfigureAwait(false);
            var request = OpsJson.Read<ExploreIdRequest>(body);
            if (string.IsNullOrWhiteSpace(request.Id))
            {
                throw new OpsRequestException(StatusCodes.Status400BadRequest, "id is required");
            }

            var deleted = store.DeleteSource(request.Id);
            if (!deleted)
            {
                throw new OpsRequestException(StatusCodes.Status404NotFound, $"Unknown exploration source: {request.Id}");
            }

            return OpsJson.Ok(context, new ExploreDeleteAnswer(request.Id.Trim().ToLowerInvariant(), true));
        })));

        routes.MapPost($"{Prefix}/sources/seed", Handler(context => OpsJson.Run(async () =>
        {
            _ = await OpsJson.BodyAsync(context).ConfigureAwait(false);
            var entries = ExplorationCatalog.Load(catalogPath);
            var result = store.SeedSources(entries);
            return OpsJson.Ok(context, result);
        })));

        routes.MapPost($"{Prefix}/urls/policy", Handler(context => OpsJson.Run(async () =>
        {
            var body = await OpsJson.BodyAsync(context).ConfigureAwait(false);
            var request = OpsJson.Read<ExploreUrlPolicyRequest>(body);
            if (string.IsNullOrWhiteSpace(request.NormalizedUrl))
            {
                throw new OpsRequestException(StatusCodes.Status400BadRequest, "normalized_url is required");
            }

            var updated = store.UpdateUrlPolicy(
                request.NormalizedUrl,
                recheckPolicy: request.RecheckPolicy,
                verdict: request.Verdict,
                updateVerdict: request.Verdict is not null,
                reason: request.Reason,
                updateReason: request.Reason is not null)
                ?? throw new OpsRequestException(StatusCodes.Status404NotFound, $"Unknown tracked URL: {request.NormalizedUrl}");
            return OpsJson.Ok(context, updated);
        })));

        routes.Map($"{Prefix}/{{**rest}}", Handler(context =>
            Task.FromResult(OpsJson.Error(StatusCodes.Status404NotFound, $"No explore endpoint at {context.Request.Path}"))));
    }

    private static bool? ParseOptionalBool(HttpContext context, string name)
    {
        var raw = OpsJson.Param(context, name);
        if (raw is null)
        {
            return null;
        }

        return raw.ToLowerInvariant() switch
        {
            "true" or "1" or "yes" => true,
            "false" or "0" or "no" => false,
            _ => throw new OpsRequestException(StatusCodes.Status400BadRequest, $"`{name}` must be true or false"),
        };
    }

    private static Delegate Handler(Func<HttpContext, Task<IResult>> handler) => handler;
}

/// <summary>Request payload for <c>POST /api/ops/explore/sources</c>.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "JSON wire DTO carrying raw URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "JSON wire DTO carrying raw URL text.")]
public sealed record ExploreSourceRequest(
    string Name,
    string Url,
    string Kind,
    string Cadence,
    string? Id = null,
    string? ScheduleCron = null,
    string? Timezone = null,
    string? Priority = null,
    int? MaxItems = null,
    bool? Enabled = null,
    string? Topics = null,
    string? Notes = null,
    bool? ResetDue = null);

/// <summary>Request payload for <c>POST /api/ops/explore/sources/toggle</c>.</summary>
public sealed record ExploreToggleRequest(string Id, bool Enabled);

/// <summary>Request payload carrying a single source identifier.</summary>
public sealed record ExploreIdRequest(string Id);

/// <summary>Request payload for <c>POST /api/ops/explore/urls/policy</c>.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "JSON wire DTO carrying URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "JSON wire DTO carrying URL text.")]
public sealed record ExploreUrlPolicyRequest(
    string NormalizedUrl,
    string? RecheckPolicy = null,
    string? Verdict = null,
    string? Reason = null);

/// <summary>Response payload for <c>POST /api/ops/explore/sources/delete</c>.</summary>
public sealed record ExploreDeleteAnswer(string Id, bool Deleted);

/// <summary>JSON representation of an exploration source including live due status.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "JSON wire DTO carrying URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "JSON wire DTO carrying URL text.")]
public sealed record ExploreSourceDto(
    string Id,
    string Name,
    string Url,
    string Kind,
    string Cadence,
    string? ScheduleCron,
    string Timezone,
    string Priority,
    int MaxItems,
    bool Enabled,
    bool IsDue,
    string Topics,
    string Notes,
    string? LastCheckedAt,
    string? NextCheckAt,
    string UpdatedAt)
{
    /// <summary>Projects a stored <see cref="ExplorationSource"/> into its wire DTO.</summary>
    public static ExploreSourceDto From(ExplorationSource source, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new(
            source.Id,
            source.Name,
            source.Url,
            source.Kind,
            source.Cadence,
            source.ScheduleCron,
            source.Timezone,
            source.Priority,
            source.MaxItems,
            source.Enabled,
            ExplorationSchedule.IsSourceDue(source, nowUtc),
            source.Topics,
            source.Notes,
            source.LastCheckedAt,
            source.NextCheckAt,
            source.UpdatedAt);
    }
}

/// <summary>Response envelope for <c>GET /api/ops/explore</c>.</summary>
public sealed record ExploreSnapshotAnswer(
    IReadOnlyList<ExploreSourceDto> Sources,
    IReadOnlyList<ExploredUrl> Urls,
    ExplorationStats Stats);
