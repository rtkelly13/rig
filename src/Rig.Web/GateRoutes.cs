using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Rig.Core.Memory;

namespace Rig.Web;

/// <summary>
/// The build gate's endpoints: the Claude Code hook asks before every shell command and waits while every build slot is
/// taken (<see cref="BuildGate"/>).
/// </summary>
/// <remarks>
/// | route | answer |
/// |---|---|
/// | <c>POST /api/gate/build</c> | <see cref="GateAnswer"/> for a <see cref="GateRequest"/>; 400 for a body that is not one |
/// | <c>GET /api/gate</c> | <see cref="GateAnswer"/>: what holds the slots now |
///
/// Unlike the host's own endpoints these send no <c>Access-Control-Allow-Origin</c>, and the POST takes JSON only, so a
/// web page cannot take a slot.
/// </remarks>
internal static class GateRoutes
{
    private static readonly JsonSerializerOptions Options = new(WebJson.Options)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    /// <summary>Maps the gate's endpoints onto <paramref name="routes"/>.</summary>
    public static void Map(IEndpointRouteBuilder routes, BuildGate gate)
    {
        routes.MapGet("/api/gate", () => Json(gate.Status()));
        routes.MapPost("/api/gate/build", async (HttpContext context) =>
        {
            if (!context.Request.HasJsonContentType())
            {
                return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            }

            GateRequest? request;
            try
            {
                request = await context.Request.ReadFromJsonAsync<GateRequest>(Options, context.RequestAborted).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                request = null;
            }

            return request is { Ticket.Length: > 0, Session: not null, Command: not null }
                ? Json(gate.Ask(request))
                : Results.BadRequest();
        });
    }

    private static IResult Json(GateAnswer answer) => Results.Text(JsonSerializer.Serialize(answer, Options), WebJson.ContentType);
}
