using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Text;

namespace Rig.Core.Config;

/// <summary>One project in a list read by <see cref="OverlayRegistry.Entries"/>.</summary>
/// <param name="File">The file it is in.</param>
/// <param name="Name">Its name, never blank.</param>
/// <param name="Json">Everything the file says about it.</param>
public sealed record RegistryEntry(string File, string Name, JsonObject Json)
{
    /// <summary>The file and the entry's place in it, to start an error with.</summary>
    public string Where => $"{File}: {Json.GetPath()}";
}

/// <summary>
/// The overlay's project lists, which every reader of the checkout's lists lays over them by the same rules: an entry
/// replaces the checkout's whole entry of that name, and naming a project in one list takes it out of the other.
/// </summary>
/// <remarks>
/// Only a file that is not there says nothing. One that cannot be read, or holds an entry that is not a project, is an
/// error, because leaving it out would make the projects it declares look unknown.
/// </remarks>
/// <param name="Active">The entries in the overlay's project list.</param>
/// <param name="Retired">The entries in the archive file beside it.</param>
public sealed record OverlayRegistry(IReadOnlyList<RegistryEntry> Active, IReadOnlyList<RegistryEntry> Retired)
{
    /// <summary>The retired projects' file, beside a project list.</summary>
    public const string ArchivedFileName = "archived-projects.json";

    // The fields no project can be managed without.
    private static readonly string[] Identity = ["name", "repo"];

    // A key given twice has no one answer, so it is refused rather than settled by position.
    private static readonly JsonDocumentOptions OneAnswer = new() { AllowDuplicateProperties = false };

    /// <summary>The lists at <paramref name="path"/> and beside it; both empty when it is null.</summary>
    /// <exception cref="InvalidDataException">A list, or an entry in one, is unreadable or malformed.</exception>
    public static OverlayRegistry Read(string? path) =>
        path is null ? new([], []) : new(Entries(path), Entries(ArchiveBeside(path)));

    /// <summary>The archive file beside the project list at <paramref name="path"/>.</summary>
    public static string ArchiveBeside(string path) => Path.Join(Path.GetDirectoryName(path), ArchivedFileName);

    /// <summary>Every project in <paramref name="path"/>, none when there is no such file, with nothing passed over.</summary>
    /// <exception cref="InvalidDataException">The list or an entry in it is unreadable or malformed.</exception>
    public static IReadOnlyList<RegistryEntry> Entries(string path)
    {
        if (JsonFile.ReadIfPresent(path) is not { } text)
        {
            return [];
        }

        var root = JsonFile.Decode(text, path, OneAnswer);
        if (root is not JsonObject top)
        {
            throw new InvalidDataException($"{path}: $: expected an object, found {JsonProblem.Describe(root)}");
        }

        return top["projects"] is JsonArray projects
            ? [.. projects.Select((node, index) => Entry(node, path, $"$.projects[{index}]"))]
            : throw new InvalidDataException($"{path}: $.projects: expected a list, found {JsonProblem.Describe(top["projects"])}");
    }

    /// <summary>
    /// The checkout's projects as <paramref name="read"/> reads them, or none when it has no list at
    /// <paramref name="path"/> and the overlay has one at <paramref name="overlayPath"/>. With neither,
    /// <paramref name="read"/> still runs, so a missing list is whatever its reader makes of it.
    /// </summary>
    /// <param name="path">The checkout's project list.</param>
    /// <param name="overlayPath">The overlay's project list; null when there is no overlay.</param>
    /// <param name="read">Reads the checkout's projects.</param>
    public static IReadOnlyList<T> Declared<T>(string path, string? overlayPath, Func<IReadOnlyList<T>> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return !File.Exists(path) && File.Exists(overlayPath) ? [] : read();
    }

    /// <summary><paramref name="declared"/>, the checkout's active projects, with the overlay laid over them.</summary>
    /// <param name="declared">The checkout's active projects.</param>
    /// <param name="name">A project's name.</param>
    /// <param name="read">Reads an overlay entry as the checkout's are read.</param>
    public IReadOnlyList<T> OverActive<T>(IReadOnlyList<T> declared, Func<T, string> name, Func<RegistryEntry, T> read) =>
        Over(declared, Active, Retired, name, read);

    /// <summary><paramref name="declared"/>, the checkout's retired projects, with the overlay laid over them.</summary>
    /// <param name="declared">The checkout's retired projects.</param>
    /// <param name="name">A project's name.</param>
    /// <param name="read">Reads an overlay entry as the checkout's are read.</param>
    public IReadOnlyList<T> OverRetired<T>(IReadOnlyList<T> declared, Func<T, string> name, Func<RegistryEntry, T> read) =>
        Over(declared, Retired, Active, name, read);

    private static IReadOnlyList<T> Over<T>(
        IReadOnlyList<T> declared,
        IReadOnlyList<RegistryEntry> replacing,
        IReadOnlyList<RegistryEntry> removing,
        Func<T, string> name,
        Func<RegistryEntry, T> read)
    {
        ArgumentNullException.ThrowIfNull(declared);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(read);
        var gone = removing.Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ConfigLayers.ReplaceByName([.. declared.Where(item => !gone.Contains(name(item)))], [.. replacing.Select(read)], name);
    }

    private static RegistryEntry Entry(JsonNode? node, string path, string place)
    {
        if (node is not JsonObject entry)
        {
            throw new InvalidDataException($"{path}: {place}: expected an object, found {JsonProblem.Describe(node)}");
        }

        if (Identity.FirstOrDefault(key => string.IsNullOrWhiteSpace(JsonShape.AsText(entry[key]))) is { } unusable)
        {
            throw new InvalidDataException($"{path}: {place}.{unusable}: expected text, found {JsonProblem.Describe(entry[unusable])}");
        }

        if (entry.ContainsKey("enabled") && JsonShape.AsBool(entry["enabled"]) is null)
        {
            throw new InvalidDataException($"{path}: {place}.enabled: expected true or false, found {JsonProblem.Describe(entry["enabled"])}");
        }

        try
        {
            _ = entry.Deserialize(EstateConfigJsonContext.Default.ManagedProjectEntry);
        }
        catch (JsonException e)
        {
            var field = e.Path is { Length: > 1 } inner ? inner[1..] : string.Empty;
            throw new InvalidDataException($"{path}: {place}{field}: the value has the wrong type", e);
        }

        return new(path, JsonShape.AsText(entry["name"])!, entry);
    }
}
