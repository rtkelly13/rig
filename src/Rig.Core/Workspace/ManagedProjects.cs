using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Config;
using Rig.Core.Text;

namespace Rig.Core.Workspace;

/// <summary>A project declared in <c>config/managed-projects.json</c>, or retired in the archive file beside it.</summary>
/// <param name="Name">The clone's folder name.</param>
/// <param name="Repo">Its remote, such as <c>git@github.com:owner/name.git</c>, or <c>local/…</c> for one with no remote.</param>
/// <param name="Description">What it is.</param>
/// <param name="Domain">Its domain, for the estate router table.</param>
/// <param name="Stack">Its tech stack, for the estate router table.</param>
/// <param name="Branch">Its primary branch, when it is not the default.</param>
/// <param name="Enabled">False for a retired project, whose clone is kept as an archive.</param>
/// <param name="OrcaGroup">The Orca group it is shown in.</param>
/// <param name="ForkOf">The <c>owner/name</c> it is a GitHub fork of; shown only, never managed.</param>
public sealed record ManagedRepoSpec(
    string Name,
    string Repo,
    string Description = "",
    string Domain = "",
    string Stack = "",
    string? Branch = null,
    bool Enabled = true,
    string? OrcaGroup = null,
    string? ForkOf = null);

/// <summary>Reads the managed-project registry.</summary>
public static class ManagedProjects
{
    /// <summary>The registry's file name under a rig checkout's <c>config/</c>.</summary>
    public const string FileName = "managed-projects.json";

    /// <summary>The retired projects' file, beside the registry.</summary>
    public const string ArchivedFileName = "archived-projects.json";

    /// <summary>
    /// The registry rig reads: <paramref name="checkout"/>'s, else the one under <paramref name="workingDirectory"/>,
    /// as the checkout config chose.
    /// </summary>
    public static string RegistryFile(string checkout, string workingDirectory)
    {
        var candidate = Path.Join(checkout, "config", FileName);
        return File.Exists(candidate) ? candidate : Path.Join(workingDirectory, "config", FileName);
    }

    /// <summary>
    /// Every project in <paramref name="path"/>, then every retired one in the archive file beside it, disabled so their
    /// clones stay retained archives and are never offered for cleanup. Those in <paramref name="overlayPath"/> and the
    /// archive beside it are laid over them by name, so an overlay can also retire a project or bring one back. A missing
    /// or malformed checkout file has no projects, and an entry with a field of the wrong type is skipped.
    /// </summary>
    /// <exception cref="InvalidDataException">The overlay's list or an entry in it is malformed.</exception>
    public static IReadOnlyList<ManagedRepoSpec> Load(string path, string? overlayPath = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Layer(Decode(path, retired: false), File.Exists(path) ? Decode(ArchiveBeside(path), retired: true) : [], overlayPath);
    }

    /// <summary>
    /// <see cref="Load"/> for a command that deletes or rewrites what the list does not name: nothing in the list may be
    /// missing or skipped, so a missing list, any malformed entry and an empty result all throw.
    /// </summary>
    /// <exception cref="InvalidDataException">The list cannot be trusted to be whole.</exception>
    public static IReadOnlyList<ManagedRepoSpec> LoadWhole(string path, string? overlayPath = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (new[] { path, overlayPath }.FirstOrDefault(file => file is not null && !File.Exists(file)) is { } absent)
        {
            throw new InvalidDataException($"{absent}: missing, so the projects it should list are unknown");
        }

        var specs = Layer(DecodeStrictly(path, retired: false), DecodeStrictly(ArchiveBeside(path), retired: true), overlayPath);
        return specs.Count > 0
            ? specs
            : throw new InvalidDataException($"{path}: no managed projects are declared here{(overlayPath is null ? string.Empty : $" or in {overlayPath}")}");
    }

    private static string ArchiveBeside(string path) => Path.Join(Path.GetDirectoryName(path), ArchivedFileName);

    private static IReadOnlyList<ManagedRepoSpec> Layer(IReadOnlyList<ManagedRepoSpec> active, IReadOnlyList<ManagedRepoSpec> retired, string? overlayPath)
    {
        if (overlayPath is null)
        {
            return [.. active, .. retired];
        }

        var overActive = DecodeStrictly(overlayPath, retired: false);
        var overRetired = DecodeStrictly(ArchiveBeside(overlayPath), retired: true);
        return
        [
            .. ConfigLayers.ReplaceByName(ConfigLayers.WithoutNamed(active, overRetired, Name), overActive, Name),
            .. ConfigLayers.ReplaceByName(ConfigLayers.WithoutNamed(retired, overActive, Name), overRetired, Name),
        ];
    }

    private static string Name(ManagedRepoSpec spec) => spec.Name;

    // Entries are decoded one at a time: a misshapen entry is skipped rather than losing the whole registry, which is
    // what the earlier reader did. The typed entry still comes from the source-generated context, so unknown keys such
    // as vercel or ports are ignored without reflection.
    private static IReadOnlyList<ManagedRepoSpec> Decode(string path, bool retired)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("projects", out var projects)
                && projects.ValueKind == JsonValueKind.Array
                    ? [.. projects.EnumerateArray().Select(element => Entry(element, retired)).OfType<ManagedRepoSpec>()]
                    : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    // The same file with nothing passed over. Only a missing file is no projects.
    private static IReadOnlyList<ManagedRepoSpec> DecodeStrictly(string path, bool retired)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        if (JsonFile.Parse(path) is not JsonObject root)
        {
            throw new InvalidDataException($"{path}: $: expected an object");
        }

        return root["projects"] is JsonArray projects
            ? [.. projects.Select(node => Whole(node, retired, path))]
            : throw new InvalidDataException($"{path}: $.projects: expected a list, found {JsonProblem.Describe(root["projects"])}");
    }

    // The fields no project can be managed without.
    private static readonly string[] Identity = ["name", "repo"];

    private static ManagedRepoSpec Whole(JsonNode? node, bool retired, string path)
    {
        if (node is not JsonObject entry)
        {
            throw new InvalidDataException($"{path}: {node?.GetPath() ?? "$.projects"}: expected an object, found {JsonProblem.Describe(node)}");
        }

        var unusable = Identity.FirstOrDefault(key => string.IsNullOrWhiteSpace(JsonShape.AsText(entry[key])));
        if (unusable is not null)
        {
            throw new InvalidDataException($"{path}: {entry.GetPath()}.{unusable}: expected text, found {JsonProblem.Describe(entry[unusable])}");
        }

        return Entry(JsonElement.Parse(entry.ToJsonString()), retired)
            ?? throw new InvalidDataException($"{path}: {entry.GetPath()} ({JsonShape.AsText(entry["name"])}): a field has the wrong type");
    }

    private static ManagedRepoSpec? Entry(JsonElement element, bool retired)
    {
        ManagedProjectEntry? entry;
        try
        {
            entry = element.Deserialize(EstateConfigJsonContext.Default.ManagedProjectEntry);
        }
        catch (JsonException)
        {
            return null;
        }

        if (entry is null)
        {
            return null;
        }

        // The source generator leaves an absent property at its type's default, so an absent flag is not true and an
        // absent string is not "", and a flag of any other kind (including null) is the misshapen entry it always was.
        var enabled = entry.Enabled.ValueKind switch
        {
            JsonValueKind.Undefined => true,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => (bool?)null,
        };
        return enabled is { } on
            ? new(
                Text(entry.Name),
                Text(entry.Repo),
                Text(entry.Description),
                Text(entry.Domain),
                Text(entry.Stack),
                entry.Branch,
                on && !retired,
                entry.Orca is { } orca ? Text(orca.Group) : null,
                entry.ForkOf)
            : null;
    }

    private static string Text(string? value) => value ?? string.Empty;
}
