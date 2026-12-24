using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Policy;
using Rig.Core.Processes;
using Rig.Core.Storage;

namespace Rig.Core.Vault;

/// <summary>
/// One agent CLI besides Claude Code that can use a shared HTTP MCP server. Each has its own <c>mcp add</c>, which
/// adds or replaces the user-level entry, so connecting is one command whatever was there before.
/// </summary>
/// <param name="Program">The program on PATH, which also names the client in output.</param>
/// <param name="Add">The arguments after the program that point its user-level entry at the shared server.</param>
public sealed record KnowledgeClient(string Program, IReadOnlyList<string> Add)
{
    /// <summary>Codex, OpenCode and Antigravity (<c>agy</c>) configured for the legacy OpenKnowledge server.</summary>
    public static IReadOnlyList<KnowledgeClient> All { get; } = For(KnowledgeServer.ServerName, KnowledgeServer.McpUrl());

    /// <summary>Codex, OpenCode and Antigravity (<c>agy</c>) configured for <paramref name="serverName"/> at <paramref name="endpoint"/>.</summary>
    public static IReadOnlyList<KnowledgeClient> For(string serverName, string endpoint)
    {
        ArgumentException.ThrowIfNullOrEmpty(serverName);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);
        return
        [
            new("codex", ["mcp", "add", serverName, "--url", endpoint]),
            new("opencode", ["mcp", "add", serverName, "--url", endpoint, "--global"]),
            new("agy", ["mcp", "add", "--type", "http", serverName, endpoint]),
        ];
    }

    /// <summary>The full command line, run through the program at <paramref name="path"/>.</summary>
    public IReadOnlyList<string> Command(string path) => [path, .. Add];
}

/// <summary>Whether each <see cref="KnowledgeClient"/>'s user-level entry points at a shared HTTP MCP server.</summary>
/// <param name="proc">Runs <c>codex mcp get</c>; Codex's TOML is read through Codex, which owns it.</param>
/// <param name="home">The user's home folder, holding OpenCode's and Antigravity's config files.</param>
/// <param name="serverName">The MCP server registration name (defaults to <see cref="KnowledgeServer.ServerName"/>).</param>
/// <param name="endpoint">The target HTTP MCP endpoint (defaults to <see cref="KnowledgeServer.McpUrl"/>).</param>
public sealed class KnowledgeClients(IProc proc, string home, string serverName = KnowledgeServer.ServerName, string? endpoint = null)
{
    // Both OpenCode and Antigravity accept comments and trailing commas in their config files.
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly string _endpoint = endpoint ?? KnowledgeServer.McpUrl();

    /// <summary>How long <c>codex mcp get</c> may take.</summary>
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Antigravity's user-level MCP config, the path <c>agy mcp add</c> writes.</summary>
    public string AntigravityConfig => Path.Join(home, ".gemini", "config", "mcp_config.json");

    /// <summary>Whether <paramref name="client"/>, run from <paramref name="path"/>, already uses the shared server.</summary>
    public async Task<bool> SharedAsync(KnowledgeClient client, string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return client.Program switch
        {
            "codex" => CodexShared(await CodexEntryAsync(path, cancellationToken).ConfigureAwait(false), _endpoint),
            "opencode" => OpencodeShared(FileGuard.Try(() => File.ReadAllText(NativeProjection.OpencodeConfig(home)), string.Empty), serverName, _endpoint),
            "agy" => AntigravityShared(FileGuard.Try(() => File.ReadAllText(AntigravityConfig), string.Empty), serverName, _endpoint),
            _ => throw new ArgumentOutOfRangeException(nameof(client), client.Program, "not a known client"),
        };
    }

    /// <summary>
    /// Whether <c>codex mcp get &lt;server&gt; --json</c> printed an enabled streamable HTTP entry for <paramref name="endpoint"/>.
    /// </summary>
    public static bool CodexShared(string json, string? endpoint = null)
    {
        var expected = endpoint ?? KnowledgeServer.McpUrl();
        var entry = Parse(json);
        var transport = Child(entry, "transport");
        return Child(entry, "enabled")?.GetValueKind() != JsonValueKind.False
            && Text(Child(transport, "type")) == "streamable_http"
            && Text(Child(transport, "url")) == expected;
    }

    /// <summary>
    /// Whether OpenCode's config text holds an enabled remote entry for <paramref name="serverName"/> at
    /// <paramref name="endpoint"/>: under <c>mcp.servers</c>, where <c>opencode mcp add</c> writes, or else directly
    /// under <c>mcp</c>, the older layout.
    /// </summary>
    public static bool OpencodeShared(string text, string serverName = KnowledgeServer.ServerName, string? endpoint = null)
    {
        var expected = endpoint ?? KnowledgeServer.McpUrl();
        var mcp = Child(Parse(text), "mcp");
        var entry = Child(Child(mcp, "servers"), serverName) ?? Child(mcp, serverName);
        return Child(entry, "enabled")?.GetValueKind() != JsonValueKind.False
            && Text(Child(entry, "type")) == "remote"
            && Text(Child(entry, "url")) == expected;
    }

    /// <summary>
    /// Whether Antigravity's config text holds an entry for <paramref name="serverName"/> at <paramref name="endpoint"/>
    /// that is not disabled, given as <c>url</c> or the older <c>serverUrl</c> that <c>agy mcp add</c> still writes.
    /// </summary>
    public static bool AntigravityShared(string text, string serverName = KnowledgeServer.ServerName, string? endpoint = null)
    {
        var expected = endpoint ?? KnowledgeServer.McpUrl();
        var entry = Child(Child(Parse(text), "mcpServers"), serverName);
        return Child(entry, "disabled")?.GetValueKind() != JsonValueKind.True
            && (Text(Child(entry, "url")) ?? Text(Child(entry, "serverUrl"))) == expected;
    }

    // What codex prints for the entry; empty when it has none or cannot be asked.
    private async Task<string> CodexEntryAsync(string path, CancellationToken cancellationToken)
    {
        var request = new ProcRequest([path, "mcp", "get", serverName, "--json"]) { Timeout = ReadTimeout };
        var ran = await proc.RunAsync(request, cancellationToken).ConfigureAwait(false);
        return ran.Code == 0 ? ran.Out : string.Empty;
    }

    // The JSON object in text, or null when it is not one.
    private static JsonObject? Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text, documentOptions: Lenient) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A property of an object, or null when the node is anything else: indexing a string or array by name throws.
    private static JsonNode? Child(JsonNode? node, string name) => (node as JsonObject)?[name];

    // A string value, or null for anything else.
    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
