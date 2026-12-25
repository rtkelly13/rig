using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rig.Core.Text;

/// <summary>JSON files read into a <see cref="JsonNode"/>.</summary>
public static class JsonFile
{
    /// <summary>The JSON in <paramref name="path"/>; malformed JSON is an <see cref="InvalidDataException"/> naming the file. A missing or unreadable file still throws its own exception.</summary>
    public static JsonNode? Parse(string path) => Decode(File.ReadAllText(path), path);

    /// <summary>The JSON in <paramref name="text"/>, read from <paramref name="path"/>; malformed JSON is an <see cref="InvalidDataException"/> naming the file.</summary>
    public static JsonNode? Decode(string text, string path, JsonDocumentOptions options = default)
    {
        try
        {
            return JsonNode.Parse(text, documentOptions: options);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }
    }

    /// <summary>
    /// The text of <paramref name="path"/>, or null when it names nothing or there is no such file. A file that is there but
    /// cannot be read is an <see cref="InvalidDataException"/> naming it, so it is never mistaken for one nobody wrote.
    /// </summary>
    public static string? ReadIfPresent(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"{path}: the file cannot be read: {e.Message}", e);
        }
    }

    /// <summary>The JSON in <paramref name="path"/>, or null when the file is missing, unreadable or malformed.</summary>
    public static JsonNode? TryParse(string path)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }
}
