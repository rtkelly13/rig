using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rig.Core.Factory;

/// <summary>The ledger payload for one <see cref="WorkEvent"/>. The host stores the text and folds it back through <see cref="WorkMachine.Step"/>.</summary>
public static class WorkEvents
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Writes <paramref name="happened"/> as one JSON object. The <c>kind</c> field names the event.</summary>
    /// <param name="happened">The event.</param>
    /// <returns>The payload a <c>factory_events</c> row stores.</returns>
    public static string Write(WorkEvent happened)
    {
        ArgumentNullException.ThrowIfNull(happened);
        return JsonSerializer.Serialize(happened, Options);
    }

    /// <summary>Reads a payload <see cref="Write"/> produced.</summary>
    /// <param name="payload">The stored JSON.</param>
    /// <returns>The event.</returns>
    /// <exception cref="InvalidDataException">The payload is empty or not one of the known events.</exception>
    public static WorkEvent Read(string payload)
    {
        ArgumentException.ThrowIfNullOrEmpty(payload);
        try
        {
            return JsonSerializer.Deserialize<WorkEvent>(payload, Options)
                ?? throw new InvalidDataException("A factory event payload was empty.");
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new InvalidDataException("A factory event payload could not be read.", exception);
        }
    }
}
