using System.Text.Json;
using Rig.Core.Config;
using Rig.Core.Roots;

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
    public const string ArchivedFileName = OverlayRegistry.ArchivedFileName;

    /// <summary>
    /// Where <paramref name="checkout"/> would keep a project list of its own. rig ships none: the projects are this
    /// machine's configuration, in the overlay.
    /// </summary>
    public static string RegistryFile(string checkout) => Path.Join(checkout, "config", FileName);

    /// <summary>
    /// The project list in <paramref name="overlay"/>, to lay over <paramref name="registryFile"/>; null when there is
    /// no overlay. One of the two has to exist, so a machine that was never told where its projects are listed is told
    /// that, and not that it has none.
    /// </summary>
    /// <exception cref="InvalidDataException">There is no project list, or the overlay was asked for but cannot be used.</exception>
    public static string? OverlayFile(ConfigOverlay? overlay, string registryFile)
    {
        ArgumentNullException.ThrowIfNull(registryFile);
        var own = overlay?.FileFor(FileName);
        return File.Exists(registryFile) || File.Exists(own)
            ? own
            : throw new InvalidDataException(own is null
                ? $"No project list: set config_dir in ~/.rig/machine.json, or {ConfigOverlay.EnvironmentVariable}, to the folder holding {FileName}"
                : $"{own}: missing, so the projects it should list are unknown");
    }

    /// <summary>
    /// Every project in <paramref name="path"/>, then every retired one in the archive file beside it, disabled so their
    /// clones stay retained archives and are never offered for cleanup. Those in <paramref name="overlayPath"/> and the
    /// archive beside it are laid over them by name, so an overlay can also retire a project or bring one back. A missing
    /// or malformed checkout file has no projects, and an entry in it with a field of the wrong type is skipped.
    /// </summary>
    /// <exception cref="InvalidDataException">The overlay's list or an entry in it is malformed.</exception>
    public static IReadOnlyList<ManagedRepoSpec> Load(string path, string? overlayPath = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Layer(Decode(path, retired: false), File.Exists(path) ? Decode(OverlayRegistry.ArchiveBeside(path), retired: true) : [], overlayPath);
    }

    /// <summary>
    /// <see cref="Load"/> for a command that deletes or rewrites what the list does not name: nothing in the list may be
    /// missing or skipped, so a missing list, any malformed entry and an empty result all throw. The checkout's own list
    /// may be missing when there is an overlay's.
    /// </summary>
    /// <exception cref="InvalidDataException">The list cannot be trusted to be whole.</exception>
    public static IReadOnlyList<ManagedRepoSpec> LoadWhole(string path, string? overlayPath = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        if ((overlayPath ?? path) is var needed && !File.Exists(needed))
        {
            throw new InvalidDataException($"{needed}: missing, so the projects it should list are unknown");
        }

        var specs = Layer(DecodeStrictly(path, retired: false), DecodeStrictly(OverlayRegistry.ArchiveBeside(path), retired: true), overlayPath);
        return specs.Count > 0
            ? specs
            : throw new InvalidDataException($"{path}: no managed projects are declared here{(overlayPath is null ? string.Empty : $" or in {overlayPath}")}");
    }

    private static IReadOnlyList<ManagedRepoSpec> Layer(IReadOnlyList<ManagedRepoSpec> active, IReadOnlyList<ManagedRepoSpec> retired, string? overlayPath)
    {
        var overlay = OverlayRegistry.Read(overlayPath);
        return
        [
            .. overlay.OverActive(active, spec => spec.Name, entry => Whole(entry, retired: false)),
            .. overlay.OverRetired(retired, spec => spec.Name, entry => Whole(entry, retired: true)),
        ];
    }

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
    private static IReadOnlyList<ManagedRepoSpec> DecodeStrictly(string path, bool retired) =>
        [.. OverlayRegistry.Entries(path).Select(entry => Whole(entry, retired))];

    private static ManagedRepoSpec Whole(RegistryEntry entry, bool retired) =>
        Entry(JsonElement.Parse(entry.Json.ToJsonString()), retired) ?? throw new InvalidDataException($"{entry.Where}: a field has the wrong type");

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
