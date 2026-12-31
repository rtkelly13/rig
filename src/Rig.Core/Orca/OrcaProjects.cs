using System.Text.Json.Nodes;
using Rig.Core.Text;

namespace Rig.Core.Orca;

/// <summary>A registered project, as <c>repo.list</c> reports it.</summary>
/// <param name="Id">Orca's id for the project.</param>
/// <param name="Path">The project's main checkout.</param>
/// <param name="DisplayName">The name Orca shows; empty when none was set.</param>
/// <param name="GroupId">The project group it sits in; null at the top level.</param>
/// <param name="CanonicalKey">The origin remote as Orca keys it, e.g. <c>github.com/owner/name</c>.</param>
public sealed record OrcaProject(string Id, string Path, string DisplayName = "", string? GroupId = null, string? CanonicalKey = null);

/// <summary>A project group, as <c>projectGroup.list</c> reports it.</summary>
/// <param name="Id">Orca's id for the group.</param>
/// <param name="Name">The group's name.</param>
/// <param name="ParentId">The group it sits in; null at the top level.</param>
/// <param name="ParentPath">The folder a folder-scan group was made from; null for one made by hand.</param>
public sealed record OrcaGroup(string Id, string Name, string? ParentId = null, string? ParentPath = null);

/// <summary>A folder workspace, as <c>folderWorkspace.list</c> reports it. It lives in a group, and goes with it.</summary>
/// <param name="Id">Orca's id for the folder workspace.</param>
/// <param name="GroupId">The group it lives in.</param>
public sealed record OrcaFolderWorkspace(string Id, string? GroupId = null);

/// <summary>A workspace, as <c>worktree.list</c> reports it: a project's main checkout or a linked worktree.</summary>
/// <param name="Id">Orca's id for the worktree.</param>
/// <param name="Path">The worktree's folder.</param>
/// <param name="RepoId">The project it belongs to.</param>
/// <param name="Branch"><c>refs/heads/&lt;name&gt;</c>, or null when HEAD is detached.</param>
/// <param name="IsMain">It is the project's main checkout.</param>
/// <param name="DisplayName">The name Orca shows.</param>
/// <param name="LastActivityMs">Milliseconds since the epoch.</param>
public sealed record OrcaWorktree(
    string Id,
    string Path,
    string RepoId = "",
    string? Branch = null,
    bool IsMain = false,
    string? DisplayName = null,
    double? LastActivityMs = null);

/// <summary>What <c>worktree.ps</c> reports running in one worktree.</summary>
/// <param name="WorktreeId">The worktree.</param>
/// <param name="AgentStates">Each agent pane's state: <c>working</c>, <c>blocked</c>, <c>waiting</c> or <c>done</c>.</param>
public sealed record OrcaActivity(string WorktreeId, IReadOnlyList<string?> AgentStates);

/// <summary>
/// The project, group and worktree methods of Orca's runtime. A
/// field of the wrong type shows up as <see cref="OrcaUnavailableException"/> naming the JSON path, never as a guess.
/// </summary>
public static class OrcaProjects
{
    /// <summary>Every registered project.</summary>
    public static async Task<IReadOnlyList<OrcaProject>> ProjectsAsync(this OrcaRuntime runtime, CancellationToken cancellationToken = default) =>
        Read(await Call(runtime, "repo.list", null, cancellationToken).ConfigureAwait(false), "repo.list", result => List(result, "repos", Project));

    /// <summary>Every project group.</summary>
    public static async Task<IReadOnlyList<OrcaGroup>> GroupsAsync(this OrcaRuntime runtime, CancellationToken cancellationToken = default) =>
        Read(await Call(runtime, "projectGroup.list", null, cancellationToken).ConfigureAwait(false), "projectGroup.list", result => OptionalList(result, "groups", Group));

    /// <summary>Every folder workspace.</summary>
    public static async Task<IReadOnlyList<OrcaFolderWorkspace>> FolderWorkspacesAsync(this OrcaRuntime runtime, CancellationToken cancellationToken = default) =>
        Read(
            await Call(runtime, "folderWorkspace.list", null, cancellationToken).ConfigureAwait(false),
            "folderWorkspace.list",
            result => OptionalList(result, "folderWorkspaces", raw => new OrcaFolderWorkspace(Required(raw, "id"), OrcaJson.String(raw, "projectGroupId"))));

    /// <summary>Registers the checkout at <paramref name="path"/>.</summary>
    public static async Task<OrcaProject> AddProjectAsync(this OrcaRuntime runtime, string path, CancellationToken cancellationToken = default) =>
        Read(
            await Call(runtime, "repo.add", new JsonObject { ["path"] = path }, cancellationToken).ConfigureAwait(false),
            "repo.add",
            result => Project(OrcaJson.Object(result, "repo") ?? throw OrcaJson.Reject(JsonProblem.Missing(result, "repo", "an object"))));

    /// <summary>Creates a group named <paramref name="name"/> inside <paramref name="parentId"/>, or at the top level for null.</summary>
    public static async Task<OrcaGroup> CreateGroupAsync(this OrcaRuntime runtime, string name, string? parentId, CancellationToken cancellationToken = default) =>
        Read(
            await Call(runtime, "projectGroup.create", new JsonObject { ["name"] = name, ["parentGroupId"] = parentId }, cancellationToken).ConfigureAwait(false),
            "projectGroup.create",
            result => Group(OrcaJson.Object(result, "group") ?? throw OrcaJson.Reject(JsonProblem.Missing(result, "group", "an object"))));

    /// <summary>Unregisters a project. Orca stops its terminals and deletes no files.</summary>
    public static async Task RemoveProjectAsync(this OrcaRuntime runtime, string projectId, CancellationToken cancellationToken = default) =>
        _ = Read(
            await Call(runtime, "repo.rm", new JsonObject { ["repo"] = $"id:{projectId}" }, cancellationToken).ConfigureAwait(false),
            "repo.rm",
            result => OrcaJson.Bool(result, "removed") ?? false);

    /// <summary>Deletes a group and its subgroups; Orca moves their projects to the top level and drops their folder workspaces.</summary>
    public static async Task<bool> DeleteGroupAsync(this OrcaRuntime runtime, string groupId, CancellationToken cancellationToken = default) =>
        Read(
            await Call(runtime, "projectGroup.delete", new JsonObject { ["groupId"] = groupId }, cancellationToken).ConfigureAwait(false),
            "projectGroup.delete",
            result => OrcaJson.Bool(result, "deleted") ?? false);

    /// <summary>Moves a project into a group, or to the top level for null. It lands last in its new place.</summary>
    public static async Task<OrcaProject> MoveProjectAsync(this OrcaRuntime runtime, string projectId, string? groupId, CancellationToken cancellationToken = default) =>
        Read(
            await Call(runtime, "projectGroup.moveProject", new JsonObject { ["repo"] = $"id:{projectId}", ["groupId"] = groupId }, cancellationToken).ConfigureAwait(false),
            "projectGroup.moveProject",
            result => Project(OrcaJson.Object(result, "repo") ?? throw OrcaJson.Reject(JsonProblem.Missing(result, "repo", "an object"))));

    /// <summary>Every worktree of every project, main checkouts included.</summary>
    public static async Task<IReadOnlyList<OrcaWorktree>> WorktreesAsync(this OrcaRuntime runtime, CancellationToken cancellationToken = default) =>
        Read(await Call(runtime, "worktree.list", new JsonObject(), cancellationToken).ConfigureAwait(false), "worktree.list", result => List(result, "worktrees", Worktree));

    /// <summary>The default row cap passed to <c>worktree.ps</c> so large estates are not truncated at Orca's 200-row default.</summary>
    public const int DefaultActivityLimit = 1000;

    /// <summary>Terminals and agents per worktree. Throws rather than answer from a truncated list.</summary>
    public static async Task<IReadOnlyList<OrcaActivity>> ActivityAsync(this OrcaRuntime runtime, CancellationToken cancellationToken = default)
    {
        var (truncated, totalCount, activity) = await ReadActivityAsync(runtime, DefaultActivityLimit, cancellationToken).ConfigureAwait(false);
        if (truncated == true && totalCount is > DefaultActivityLimit and <= int.MaxValue)
        {
            (truncated, _, activity) = await ReadActivityAsync(runtime, (int)totalCount.Value, cancellationToken).ConfigureAwait(false);
        }

        return truncated == true
            ? throw new OrcaUnavailableException("Orca truncated worktree.ps; refusing to judge worktrees it did not report")
            : activity;
    }

    private static async Task<(bool? Truncated, long? TotalCount, IReadOnlyList<OrcaActivity> Activity)> ReadActivityAsync(
        OrcaRuntime runtime,
        int limit,
        CancellationToken cancellationToken)
    {
        var result = await Call(runtime, "worktree.ps", new JsonObject { ["limit"] = limit }, cancellationToken).ConfigureAwait(false);
        return Read(result, "worktree.ps", reply => (
            OrcaJson.Bool(reply, "truncated"),
            OrcaJson.Integer(reply, "totalCount"),
            List(reply, "worktrees", Activity)));
    }

    /// <summary>
    /// Removes a worktree the way Orca's own delete does; true when Orca says it is gone. Orca stops its terminals and
    /// runs <c>git worktree remove</c> without force, so a dirty tree is refused, and deletes the branch unless git calls
    /// it unmerged. False means Orca accepted the request but has not finished it, so check <see cref="WorktreesAsync"/>.
    /// </summary>
    public static Task<bool> RemoveWorktreeAsync(this OrcaRuntime runtime, string worktreeId, CancellationToken cancellationToken = default) =>
        runtime.RemoveWorktreeAsync(worktreeId, force: false, cancellationToken);

    /// <summary>
    /// Removes a worktree through Orca; with <paramref name="force"/>, tells Orca to pass <c>--force</c> to
    /// <c>git worktree remove</c> (for a dirty tree whose work has already been pushed to a shelf).
    /// </summary>
    public static async Task<bool> RemoveWorktreeAsync(this OrcaRuntime runtime, string worktreeId, bool force, CancellationToken cancellationToken = default)
    {
        var parameters = new JsonObject { ["worktree"] = $"id:{worktreeId}" };
        if (force)
        {
            parameters["force"] = true;
        }

        return Read(
            await Call(runtime, "worktree.rm", parameters, cancellationToken).ConfigureAwait(false),
            "worktree.rm",
            result => OrcaJson.Bool(result, "removed") ?? false);
    }

    private static Task<JsonNode?> Call(OrcaRuntime runtime, string method, JsonObject? parameters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return runtime.CallAsync(method, parameters, cancellationToken);
    }

    private static T Read<T>(JsonNode? result, string method, Func<JsonObject, T> decode)
    {
        try
        {
            return decode(result as JsonObject ?? throw OrcaJson.Reject(JsonProblem.Expected("$", "an object", JsonProblem.Describe(result))));
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or FormatException)
        {
            throw new OrcaUnavailableException($"Orca answered {method} in a shape rig does not know: {e.Message}", e);
        }
    }

    // A missing list is a shape rig does not know, not an empty one: an empty worktree.ps would read every worktree as idle.
    private static List<T> List<T>(JsonObject parent, string key, Func<JsonObject, T> item) =>
        [.. OrcaJson.Objects(OrcaJson.Array(parent, key) ?? throw OrcaJson.Reject(JsonProblem.Missing(parent, key, "a list"))).Select(item)];

    // Project groups and folder workspaces, which an older Orca may not report at all.
    private static List<T> OptionalList<T>(JsonObject parent, string key, Func<JsonObject, T> item) =>
        parent.ContainsKey(key) ? List(parent, key, item) : [];

    private static OrcaProject Project(JsonObject raw) => new(
        Required(raw, "id"),
        Required(raw, "path"),
        OrcaJson.String(raw, "displayName") ?? string.Empty,
        OrcaJson.String(raw, "projectGroupId"),
        OrcaJson.Object(raw, "gitRemoteIdentity") is { } remote ? OrcaJson.String(remote, "canonicalKey") : null);

    private static OrcaGroup Group(JsonObject raw) => new(Required(raw, "id"), Required(raw, "name"), OrcaJson.String(raw, "parentGroupId"), OrcaJson.String(raw, "parentPath"));

    private static OrcaWorktree Worktree(JsonObject raw) => new(
        Required(raw, "id"),
        Required(raw, "path"),
        OrcaJson.String(raw, "repoId") ?? string.Empty,
        OrcaJson.String(raw, "branch"),
        OrcaJson.Bool(raw, "isMainWorktree") ?? false,
        OrcaJson.String(raw, "displayName"),
        OrcaJson.Number(raw, "lastActivityAt"));

    private static OrcaActivity Activity(JsonObject raw)
    {
        // Agents that are present but unreadable fail the call: read as none, a busy worktree would look idle.
        var agents = OrcaJson.Array(raw, "agents");
        IReadOnlyList<string?> states = agents is null
            ? []
            : [.. OrcaJson.Objects(agents).Select(agent => OrcaJson.String(agent, "state"))];
        return new OrcaActivity(Required(raw, "worktreeId"), states);
    }

    private static string Required(JsonObject raw, string key) => OrcaJson.Required(raw, key);
}
