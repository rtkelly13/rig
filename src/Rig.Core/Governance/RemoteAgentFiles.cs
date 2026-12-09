using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Processes;
using Rig.Core.Text;

namespace Rig.Core.Governance;

/// <summary>One redundant agent file on a repository's default branch.</summary>
/// <param name="Repo">The repository, <c>owner/name</c>.</param>
/// <param name="Path">The file, or the folder for a folder entry.</param>
/// <param name="Archived">Whether the repository is archived: reported, never gated.</param>
public sealed record RemoteAgentFile(string Repo, string Path, bool Archived)
{
    /// <summary>The row the <c>--json</c> report prints.</summary>
    public JsonObject ToJson() => new() { ["repo"] = Repo, ["path"] = Path, ["archived"] = Archived };
}

/// <summary>
/// What the GitHub sweep found, and what it could not read: each owner whose repositories could not be listed and each
/// repository whose tree could not be read, so the audit fails rather than claiming coverage it does not have.
/// </summary>
/// <param name="Findings">Redundant files, sorted by repository then path.</param>
/// <param name="Unread">Owners and repositories that could not be read.</param>
public sealed record RemoteSweep(IReadOnlyList<RemoteAgentFile> Findings, IReadOnlyList<string> Unread)
{
    /// <summary>A sweep that did not run.</summary>
    public static RemoteSweep None { get; } = new([], []);
}

/// <summary>
/// Sweeps the default branch of every repository the estate's owners own for agent files that shadow
/// <c>AGENTS.md</c>, over the GitHub API, so a repository with no local clone is covered too.
/// </summary>
/// <param name="proc">Runs <c>gh</c>.</param>
public sealed class RemoteAgentFiles(IProc proc)
{
    /// <summary>Instruction files removed before the bespoke list existed, still swept for.</summary>
    public static readonly IReadOnlyList<string> LegacyInstructionFiles = ["CLAUDE.md"];

    private static readonly TimeSpan GhTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The paths among <paramref name="paths"/> a tool reads instead of <c>AGENTS.md</c>. A folder entry matches any file
    /// beneath it and is reported once, by its name.
    /// </summary>
    public static IReadOnlyList<string> FindRedundant(IEnumerable<string> paths)
    {
        var present = paths.ToHashSet(StringComparer.Ordinal);
        var found = LegacyInstructionFiles.Where(present.Contains).ToList();
        foreach (var relative in BespokeAgentFiles.Defaults)
        {
            if (relative.EndsWith('/', StringComparison.Ordinal))
            {
                var stripped = relative.TrimEnd('/');
                if (present.Any(path => path.StartsWith(stripped + "/", StringComparison.Ordinal)))
                {
                    found.Add(stripped);
                }
            }
            else if (present.Contains(relative))
            {
                found.Add(relative);
            }
        }

        return found;
    }

    /// <summary>
    /// Every redundant agent file on the default branch of every repository <paramref name="owners"/> own. A fork's
    /// files are upstream's, so a fork is skipped unless <paramref name="isRegistered"/> says a policy names it.
    /// </summary>
    public async Task<RemoteSweep> SweepAsync(IReadOnlyList<string> owners, Func<string, bool> isRegistered, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owners);
        ArgumentNullException.ThrowIfNull(isRegistered);
        // One owner, then one repository, at a time: each is a GitHub call.
        var swept = await owners.ToAsyncEnumerable()
            .SelectMany<string, Swept>(async (owner, token) => await SweepOwnerAsync(owner, isRegistered, token).ConfigureAwait(false))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return new(
            [.. swept.SelectMany(s => s.Findings).OrderBy(f => f.Repo, StringComparer.Ordinal).ThenBy(f => f.Path, StringComparer.Ordinal)],
            [.. swept.Select(s => s.Unread).OfType<string>()]);
    }

    // One owner's repositories, each swept; an owner whose list cannot be read is one unread entry.
    private async Task<IReadOnlyList<Swept>> SweepOwnerAsync(string owner, Func<string, bool> isRegistered, CancellationToken cancellationToken)
    {
        var repos = await ListOwnerReposAsync(owner, cancellationToken).ConfigureAwait(false);
        if (repos is null)
        {
            return [new Swept([], owner)];
        }

        return await repos
            .Where(repo => !(repo.IsFork && !isRegistered(repo.NameWithOwner)) && repo.Branch.Length > 0)
            .ToAsyncEnumerable()
            .Select<OwnerRepo, Swept>(async (repo, token) => await SweepRepoAsync(repo, token).ConfigureAwait(false))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    // One repository's redundant files, or the repository as unread when its tree cannot be read.
    private async Task<Swept> SweepRepoAsync(OwnerRepo repo, CancellationToken cancellationToken)
    {
        var paths = await DefaultBranchPathsAsync(repo.NameWithOwner, repo.Branch, cancellationToken).ConfigureAwait(false);
        return paths is null
            ? new Swept([], repo.NameWithOwner)
            : new Swept([.. FindRedundant(paths).Select(path => new RemoteAgentFile(repo.NameWithOwner, path, repo.IsArchived))], null);
    }

    private async Task<List<OwnerRepo>?> ListOwnerReposAsync(string owner, CancellationToken cancellationToken)
    {
        if (await GhJsonAsync(["repo", "list", owner, "--limit", "200", "--json", "nameWithOwner,isArchived,isFork,defaultBranchRef"], cancellationToken).ConfigureAwait(false) is not JsonArray rows)
        {
            return null;
        }

        var repos = new List<OwnerRepo>();
        foreach (var row in rows)
        {
            if (row is not JsonObject repo || JsonShape.AsText(repo["nameWithOwner"]) is not { } name
                || Flag(repo, "isArchived") is not { } archived || Flag(repo, "isFork") is not { } fork)
            {
                return null;
            }

            var branch = string.Empty;
            switch (repo["defaultBranchRef"])
            {
                case null:
                    break;
                case JsonObject reference when !reference.ContainsKey("name"):
                    break;
                case JsonObject reference when JsonShape.AsText(reference["name"]) is { } named:
                    branch = named;
                    break;
                default:
                    return null;
            }

            repos.Add(new(name, archived, fork, branch));
        }

        return repos;
    }

    private async Task<HashSet<string>?> DefaultBranchPathsAsync(string repo, string branch, CancellationToken cancellationToken)
    {
        if (await GhJsonAsync(["api", $"repos/{repo}/git/trees/{branch}?recursive=1"], cancellationToken).ConfigureAwait(false) is not JsonObject tree)
        {
            return null;
        }

        var paths = new HashSet<string>(StringComparer.Ordinal);
        if (!tree.ContainsKey("tree"))
        {
            return paths;
        }

        if (JsonShape.Field(tree, "tree") is not { } entries || JsonShape.AsArray(entries) is not { } array)
        {
            return null;
        }

        foreach (var entry in array)
        {
            if (entry is not JsonObject item)
            {
                return null;
            }

            if (JsonShape.Field(item, "path") is not { } value)
            {
                continue;
            }

            if (JsonShape.AsText(value) is not { } path)
            {
                return null;
            }

            if (path.Length > 0)
            {
                paths.Add(path);
            }
        }

        return paths;
    }

    // gh's stdout decoded, or null when it fails, prints nothing, or prints something that is not JSON.
    private async Task<JsonNode?> GhJsonAsync(IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        var ran = await proc.RunAsync(new ProcRequest(["gh", .. args]) { Timeout = GhTimeout }, cancellationToken).ConfigureAwait(false);
        if (!ran.Ok || string.IsNullOrWhiteSpace(ran.Out))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(ran.Out);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A boolean field, false when absent; null when present but not a boolean.
    private static bool? Flag(JsonObject node, string name) =>
        !node.ContainsKey(name) ? false : JsonShape.FieldBool(node, name);

    private sealed record OwnerRepo(string NameWithOwner, bool IsArchived, bool IsFork, string Branch);

    // What sweeping one owner or repository found, and the owner or repository whose listing could not be read.
    private sealed record Swept(IReadOnlyList<RemoteAgentFile> Findings, string? Unread);
}
