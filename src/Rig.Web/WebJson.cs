using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Rig.Web;

/// <summary>
/// JSON with snake_case keys and nulls kept. The React app in <c>web/</c> declares the same
/// shapes in TypeScript, so a renamed key here is a broken page there.
/// </summary>
internal static class WebJson
{
    /// <summary>The serializer options every route uses.</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    /// <summary>The media type of every JSON answer.</summary>
    public const string ContentType = "application/json; charset=utf-8";

    /// <summary><paramref name="value"/> as JSON, readable only from the dashboard's own origin.</summary>
    public static IResult Answer<T>(T value, int? statusCode = null) =>
        Results.Text(JsonSerializer.Serialize(value, Options), ContentType, statusCode: statusCode);

    /// <summary>
    /// <paramref name="value"/> as JSON, readable from any origin (<c>Access-Control-Allow-Origin: *</c>). For answers that
    /// say nothing about the estate's repositories; everything else uses <see cref="Answer"/>.
    /// </summary>
    public static IResult Open<T>(HttpContext context, T value)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Response.Headers.AccessControlAllowOrigin = "*";
        return Answer(value);
    }
}
