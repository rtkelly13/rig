using System.Text.Json;
using Rig.Core.Text;

namespace Rig.Core.Exploration;

/// <summary>Loads the default exploration sources catalog from <c>config/exploration-sources.json</c>.</summary>
public static class ExplorationCatalog
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    /// <summary>Reads and validates a seed catalog file.</summary>
    /// <exception cref="FileNotFoundException">The catalog file does not exist.</exception>
    /// <exception cref="JsonInputException">The JSON does not match the catalog shape.</exception>
    public static IReadOnlyList<ExplorationSourceInput> Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Exploration sources catalog not found: {path}", path);
        }

        var raw = File.ReadAllText(path);
        var document = JsonProblem.Run(path, () =>
            JsonSerializer.Deserialize<CatalogDocument>(raw, Options)
            ?? throw JsonProblem.Expected("$", "an object", "null"));

        return
        [
            .. document.Sources.Select(entry => new ExplorationSourceInput(
                Id: entry.Id,
                Name: entry.Name,
                Url: entry.Url,
                Kind: entry.Kind,
                Cadence: entry.Cadence,
                ScheduleCron: entry.ScheduleCron,
                Timezone: entry.Timezone,
                Priority: entry.Priority,
                MaxItems: entry.MaxItems,
                Enabled: entry.Enabled ?? true,
                Topics: entry.Topics,
                Notes: entry.Notes,
                MachineUrl: entry.MachineUrl)),
        ];
    }

    private sealed record CatalogDocument(IReadOnlyList<CatalogEntry> Sources);

    private sealed record CatalogEntry(
        string Id,
        string Name,
        string Url,
        string Kind,
        string Cadence,
        string? ScheduleCron = null,
        string? Timezone = null,
        string? Priority = null,
        int? MaxItems = null,
        bool? Enabled = null,
        string? Topics = null,
        string? Notes = null,
        string? MachineUrl = null);
}
