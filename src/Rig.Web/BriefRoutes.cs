using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Rig.Core.Bots;
using Rig.Core.Text;
using OpsJson = Rig.Web.Ops.OpsJson;

namespace Rig.Web;

/// <summary>Request body for <c>POST /api/ops/brief/feedback</c>.</summary>
public sealed record BriefFeedbackRequest(
    [property: JsonPropertyName("cluster_id")] string ClusterId,
    [property: JsonPropertyName("verdict")] string Verdict,
    [property: JsonPropertyName("note")] string? Note = null);

/// <summary>
/// Operations endpoints for the capped Daily Top-5 bot escalation brief and Tricorder Accept/Reject feedback.
/// </summary>
public static class BriefRoutes
{
    private const string BriefPath = "/api/ops/brief";
    private const string FeedbackPath = "/api/ops/brief/feedback";

    /// <summary>Maps the brief and feedback routes onto <paramref name="routes"/>.</summary>
    public static void Map(IEndpointRouteBuilder routes, WebHostSettings settings, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(settings);
        var time = clock ?? TimeProvider.System;

        routes.MapGet(BriefPath, Handler(context => OpsJson.Run(() =>
        {
            var max = ParseMax(context);
            var view = new BriefStore(settings.DbPath).BuildDailyBrief(max);
            context.Response.Headers.CacheControl = "no-store";
            return Task.FromResult(Results.Text(
                JsonSerializer.Serialize(view, JsonOutputOptions.SnakeCaseCompact),
                "application/json; charset=utf-8"));
        })));

        routes.MapPost(FeedbackPath, Handler(context => OpsJson.Run(async () =>
        {
            var body = await OpsJson.BodyAsync(context).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
            {
                return OpsJson.Error(StatusCodes.Status400BadRequest, "A JSON request body is required");
            }

            var request = OpsJson.Read<BriefFeedbackRequest>(body);
            if (string.IsNullOrWhiteSpace(request.ClusterId))
            {
                return OpsJson.Error(StatusCodes.Status400BadRequest, "`cluster_id` is required");
            }

            if (!Enum.TryParse<FeedbackVerdict>(request.Verdict, ignoreCase: true, out var verdict))
            {
                return OpsJson.Error(StatusCodes.Status400BadRequest, "`verdict` must be accept, reject, or snooze");
            }

            new BriefStore(settings.DbPath).RecordFeedback(request.ClusterId, verdict, request.Note ?? string.Empty, time);
            context.Response.Headers.CacheControl = "no-store";
            return Results.Text(
                JsonSerializer.Serialize(new { status = "recorded", cluster_id = request.ClusterId, verdict = verdict.ToString() }, JsonOutputOptions.SnakeCaseCompact),
                "application/json; charset=utf-8");
        })));
    }

    private static int ParseMax(HttpContext context)
    {
        if (!context.Request.Query.TryGetValue("max", out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return 5;
        }

        if (!int.TryParse(raw, CultureInfo.InvariantCulture, out var parsed) || parsed is < 1 or > 50)
        {
            throw new ArgumentException("`max` must be an integer between 1 and 50", nameof(context));
        }

        return parsed;
    }

    private static Delegate Handler(Func<HttpContext, Task<IResult>> handler) => handler;
}
