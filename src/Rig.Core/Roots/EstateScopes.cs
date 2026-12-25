using Rig.Core.Config;
using Rig.Core.Text;

namespace Rig.Core.Roots;

/// <summary>
/// The personal estate's scope, tracked in <c>config/estate-scopes.json</c>: the GitHub accounts whose repositories
/// are cloned straight into <c>personal/</c>, and the GitHub orgs whose repositories sit in a sibling folder of
/// <c>personal/</c> named for the org.
/// </summary>
/// <param name="Owners">GitHub accounts whose repositories are cloned into <c>personal/</c>.</param>
/// <param name="Orgs">GitHub orgs whose repositories sit in <c>&lt;code root&gt;/&lt;org&gt;</c>, spelled as the folder is.</param>
public sealed record EstateScopes(IReadOnlyList<string> Owners, IReadOnlyList<string> Orgs)
{
    /// <summary>The file under a rig checkout's <c>config/</c>.</summary>
    public const string FileName = "estate-scopes.json";

    /// <summary>
    /// The scopes in <paramref name="overlayPath"/> when it exists, else those in <paramref name="path"/>: who the estate
    /// belongs to is one answer, not two lists added together. With no overlay a missing file is no scopes. With one,
    /// scopes in neither file are an error, because an estate read without them puts every org's repos in the wrong folder.
    /// </summary>
    /// <exception cref="InvalidDataException">There is an overlay, but neither file exists.</exception>
    public static EstateScopes Load(string path, string? overlayPath = null)
    {
        if (overlayPath is not null && JsonFile.ReadIfPresent(overlayPath) is { } own)
        {
            return Parse(own, overlayPath);
        }

        return JsonFile.ReadIfPresent(path) is { } text
            ? Parse(text, path)
            : overlayPath is null
                ? new([], [])
                : throw new InvalidDataException($"{overlayPath}: missing, so whose repos the estate holds is unknown");
    }

    private static EstateScopes Parse(string text, string path)
    {
        var config = ConfigLoader.Parse(text, path, EstateConfigJsonContext.Default.EstateScopesConfig);
        return new(Names(config.Personal?.Owners, path), Names(config.Personal?.Orgs, path));
    }

    /// <summary>The scopes kept beside a project list, or beside <paramref name="overlayRegistryFile"/> when that folder has its own.</summary>
    public static EstateScopes Beside(string registryFile, string? overlayRegistryFile) =>
        Load(Sibling(registryFile), overlayRegistryFile is null ? null : Sibling(overlayRegistryFile));

    /// <summary>The org folders beside <paramref name="personalDir"/>, whether or not they exist yet.</summary>
    public IReadOnlyList<string> OrgDirs(string personalDir) =>
        [.. Orgs.Select(org => Path.Join(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(personalDir)), org))];

    /// <summary>Every folder whose children are personal clones: <paramref name="personalDir"/>, then each org folder.</summary>
    public IReadOnlyList<string> RepoParentDirs(string personalDir) => [personalDir, .. OrgDirs(personalDir)];

    /// <summary>The org folder for a GitHub <paramref name="owner"/> (any case), spelled as the folder is; null when it is not an estate org.</summary>
    public string? OrgFolder(string owner) => Orgs.FirstOrDefault(org => string.Equals(org, owner, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A managed project's location relative to the estate root, with forward slashes: <c>../&lt;org&gt;/&lt;name&gt;</c>
    /// for a repo an estate org owns, else <c>&lt;name&gt;</c>.
    /// </summary>
    /// <param name="name">The project's folder name.</param>
    /// <param name="repo">Its declared remote.</param>
    public string ProjectRelPath(string name, string repo) => OrgFolderOf(repo) is { } org ? $"../{org}/{name}" : name;

    /// <summary>The folder a managed project is expected to be cloned into, beside or under <paramref name="estateDir"/>.</summary>
    /// <param name="estateDir">The personal estate folder.</param>
    /// <param name="name">The project's folder name.</param>
    /// <param name="repo">Its declared remote.</param>
    public string ProjectDir(string estateDir, string name, string repo) =>
        OrgFolderOf(repo) is { } org ? Path.Join(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(estateDir)), org, name) : Path.Join(estateDir, name);

    /// <summary>The org folder a repo belongs in, or null when it belongs in the estate root.</summary>
    /// <param name="repo">A declared remote; anything not on GitHub belongs in the estate root.</param>
    public string? OrgFolderOf(string repo) => RepoSlug.FromRemote(repo) is { } slug ? OrgFolder(slug.Owner) : null;

    private static string Sibling(string registryFile) => Path.Join(Path.GetDirectoryName(registryFile), FileName);

    // The source generator leaves an absent list at null; a null element is a mistake to report, not to drop.
    private static string[] Names(IReadOnlyList<string>? names, string path) =>
        names is null
            ? []
            : [.. names.Select(name => name ?? throw new ConfigLoadException(ConfigLoadError.Schema, $"{path}: a scope name is null.", path))];
}
