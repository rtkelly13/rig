using Rig.Core.Processes;
using Rig.Core.Vault;

namespace Rig.Cli.Rendering;

/// <summary>
/// Shared client-wiring and status rendering for HTTP MCP commands (<c>rig web mcp</c> and
/// <c>rig vault knowledge-server</c>).
/// </summary>
internal static class McpClientRendering
{
    /// <summary>Formats a Claude MCP registration as <c>&lt;prefix&gt;&lt;transport|absent&gt; [target]</c>.</summary>
    public static string Describe(Registration have, string prefix = "") =>
        $"{prefix}{have.Transport ?? "absent"} {have.Target ?? string.Empty}".TrimEnd();

    /// <summary>The configured non-Claude MCP clients currently present on PATH.</summary>
    public static IEnumerable<(KnowledgeClient Client, string Path)> ClientsOnPath(
        IReadOnlyList<KnowledgeClient> clients,
        Func<string, string?> which) =>
        clients
            .Select(c => (Client: c, Path: which(c.Program)))
            .Where(c => c.Path is not null)
            .Select(c => (c.Client, c.Path!));

    /// <summary>
    /// Checks each installed non-Claude client, writes its status line (<c>already &lt;stateLabel&gt;</c> or
    /// <c>not &lt;stateLabel&gt;</c>), and returns the <c>mcp add</c> requests needed for unconnected clients.
    /// </summary>
    public static async Task<List<ProcRequest>> PlanClientsAsync(
        KnowledgeClients checker,
        IReadOnlyList<KnowledgeClient> clients,
        Func<string, string?> which,
        string stateLabel,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        var requests = new List<ProcRequest>();
        foreach (var (client, path) in ClientsOnPath(clients, which))
        {
            var connected = await checker.SharedAsync(client, path, cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"{client.Program}: {(connected ? $"already {stateLabel}" : $"not {stateLabel}")}", cancellationToken).ConfigureAwait(false);
            if (!connected)
            {
                requests.Add(new ProcRequest(client.Command(path)));
            }
        }

        return requests;
    }

    /// <summary>
    /// Prints a connect command plan and, when <paramref name="apply"/> is true, executes each command in order.
    /// Returns 0 on success or dry run, and 1 when a command fails.
    /// </summary>
    public static async Task<int> ExecuteConnectPlanAsync(
        IProc proc,
        IReadOnlyList<ProcRequest> requests,
        bool apply,
        TimeSpan timeout,
        string allConnectedMessage,
        string appliedMessage,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (requests.Count == 0)
        {
            await output.WriteLineAsync(allConnectedMessage, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        foreach (var request in requests)
        {
            var cd = request.WorkingDirectory is { } cwd ? $"(in {cwd}) " : string.Empty;
            await output.WriteLineAsync($"  {cd}{string.Join(' ', request.Argv)}", cancellationToken).ConfigureAwait(false);
        }

        if (!apply)
        {
            await output.WriteLineAsync("dry run: pass --apply to run these", cancellationToken).ConfigureAwait(false);
            return 0;
        }

        foreach (var request in requests)
        {
            var ran = await proc.RunAsync(request with { Timeout = timeout }, cancellationToken).ConfigureAwait(false);
            if (ran.Code != 0)
            {
                var why = ran.Err.Trim() is { Length: > 0 } err ? err : ran.Out.Trim();
                await error.WriteLineAsync($"{Path.GetFileName(request.Argv[0])} {string.Join(' ', request.Argv.Skip(1))} failed: {why}", cancellationToken).ConfigureAwait(false);
                return 1;
            }
        }

        await output.WriteLineAsync(appliedMessage, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Checks each installed non-Claude client and returns its status rows.</summary>
    public static async Task<(string Name, bool Ok, string Detail)[]> ClientStatusRowsAsync(
        KnowledgeClients checker,
        IReadOnlyList<KnowledgeClient> clients,
        Func<string, string?> which,
        string mcpUrl,
        string missingLabel,
        CancellationToken cancellationToken) =>
        await Task.WhenAll(ClientsOnPath(clients, which).Select(async c =>
        {
            var connected = await checker.SharedAsync(c.Client, c.Path, cancellationToken).ConfigureAwait(false);
            return ($"{c.Client.Program} entry", connected, connected ? mcpUrl : missingLabel);
        })).ConfigureAwait(false);

    /// <summary>Writes the formatted status table rows (<c>ok  </c> / <c>fail</c>).</summary>
    public static async Task WriteStatusRowsAsync(
        IEnumerable<(string Name, bool Ok, string Detail)> rows,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        foreach (var (name, ok, detail) in rows)
        {
            await output.WriteLineAsync($"{(ok ? "ok  " : "fail")} {name,-15} {detail}", cancellationToken).ConfigureAwait(false);
        }
    }
}
