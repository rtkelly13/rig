using Rig.Core.Processes;
using Rig.Core.Tests.Fakes;
using Rig.Core.Vault;

namespace Rig.Core.Tests.Vault;

/// <summary>
/// How <see cref="KnowledgeClients"/> reads whether Codex, OpenCode and Antigravity use the shared server. The shapes are
/// what each CLI's own <c>mcp add</c> wrote in a throwaway home (codex 0.x, opencode 2.3.2, agy 1.5.20).
/// </summary>
public sealed class KnowledgeClientsTests : IDisposable
{
    private readonly TempDir temp = new();
    private readonly FakeProc proc = new();

    public void Dispose() => temp.Dispose();

    [Theory]
    [InlineData("""{"enabled": true, "transport": {"type": "streamable_http", "url": "http://127.0.0.1:47311/mcp"}}""", true)]
    [InlineData("""{"transport": {"type": "streamable_http", "url": "http://127.0.0.1:47311/mcp"}}""", true)]
    [InlineData("""{"enabled": false, "transport": {"type": "streamable_http", "url": "http://127.0.0.1:47311/mcp"}}""", false)]
    [InlineData("""{"enabled": true, "transport": {"type": "stdio", "command": "ok"}}""", false)]
    [InlineData("""{"enabled": true, "transport": {"type": "streamable_http", "url": "http://127.0.0.1:9/mcp"}}""", false)]
    [InlineData("", false)]
    [InlineData("not json", false)]
    [InlineData("""{"transport": "x"}""", false)]
    public void Codex_is_shared_with_an_enabled_streamable_http_entry(string json, bool shared) =>
        Assert.Equal(shared, KnowledgeClients.CodexShared(json));

    [Theory]
    [InlineData("""{"mcp": {"servers": {"open-knowledge": {"type": "remote", "url": "http://127.0.0.1:47311/mcp"}}}}""", true)]
    [InlineData("""
        {
          // opencode keeps comments
          "mcp": {"open-knowledge": {"type": "remote", "url": "http://127.0.0.1:47311/mcp", "enabled": true,},},
        }
        """, true)]
    [InlineData("""{"mcp": {"servers": {"open-knowledge": {"type": "remote", "url": "http://127.0.0.1:47311/mcp", "enabled": false}}}}""", false)]
    [InlineData("""{"mcp": {"open-knowledge": {"type": "local", "command": ["ok", "mcp"]}}}""", false)]
    [InlineData("""{"mcp": {}}""", false)]
    [InlineData("""{"mcp": "x"}""", false)]
    [InlineData("""{"mcp": {"servers": ["x"]}}""", false)]
    [InlineData("""{"mcp": {"servers": {"open-knowledge": "x"}}}""", false)]
    [InlineData("", false)]
    public void Opencode_is_shared_with_an_enabled_remote_entry_in_either_layout(string text, bool shared) =>
        Assert.Equal(shared, KnowledgeClients.OpencodeShared(text));

    [Theory]
    [InlineData("""{"mcpServers": {"open-knowledge": {"disabled": false, "serverUrl": "http://127.0.0.1:47311/mcp"}}}""", true)]
    [InlineData("""{"mcpServers": {"open-knowledge": {"url": "http://127.0.0.1:47311/mcp"}}}""", true)]
    [InlineData("""{"mcpServers": {"open-knowledge": {"disabled": true, "serverUrl": "http://127.0.0.1:47311/mcp"}}}""", false)]
    [InlineData("""{"mcpServers": {"open-knowledge": {"command": "ok"}}}""", false)]
    [InlineData("""{"mcpServers": "x"}""", false)]
    [InlineData("""{"mcpServers": {"open-knowledge": ["x"]}}""", false)]
    [InlineData("", false)]
    public void Antigravity_is_shared_with_an_entry_that_is_not_disabled(string text, bool shared) =>
        Assert.Equal(shared, KnowledgeClients.AntigravityShared(text));

    [Fact]
    public async Task Each_client_is_read_from_where_it_keeps_its_entry()
    {
        var home = temp.Folder("home");
        var clients = new KnowledgeClients(proc, home);
        var (codex, opencode, agy) = (KnowledgeClient.All[0], KnowledgeClient.All[1], KnowledgeClient.All[2]);
        var token = TestContext.Current.CancellationToken;

        Assert.False(await clients.SharedAsync(codex, "/bin/codex", token));
        Assert.False(await clients.SharedAsync(opencode, "/bin/opencode", token));
        Assert.False(await clients.SharedAsync(agy, "/bin/agy", token));

        proc.Answer(new Ran(0, """{"transport": {"type": "streamable_http", "url": "http://127.0.0.1:47311/mcp"}}""", string.Empty), "/bin/codex");
        Write(Path.Join(home, ".config", "opencode", "opencode.json"), """{"mcp": {"servers": {"open-knowledge": {"type": "remote", "url": "http://127.0.0.1:47311/mcp"}}}}""");
        Write(clients.AntigravityConfig, """{"mcpServers": {"open-knowledge": {"serverUrl": "http://127.0.0.1:47311/mcp"}}}""");

        Assert.True(await clients.SharedAsync(codex, "/bin/codex", token));
        Assert.True(await clients.SharedAsync(opencode, "/bin/opencode", token));
        Assert.True(await clients.SharedAsync(agy, "/bin/agy", token));
        Assert.All(proc.Requests, r => Assert.Equal(["/bin/codex", "mcp", "get", "open-knowledge", "--json"], r.Argv));
        Assert.All(proc.Requests, r => Assert.Equal(KnowledgeClients.ReadTimeout, r.Timeout));
    }

    [Fact]
    public async Task An_unknown_client_is_refused()
    {
        var clients = new KnowledgeClients(proc, temp.Path);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => clients.SharedAsync(new KnowledgeClient("pi", []), "/bin/pi", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_client_command_runs_its_add_through_the_program_found_on_path() =>
        Assert.Equal(["/x/agy", "mcp", "add", "--type", "http", "open-knowledge", "http://127.0.0.1:47311/mcp"], KnowledgeClient.All[2].Command("/x/agy"));

    [Fact]
    public async Task Parameterized_clients_target_arbitrary_server_name_and_mcp_url()
    {
        const string server = "rig-ops";
        const string url = "http://127.0.0.1:8092/api/mcp";
        var home = temp.Folder("rig-home");
        var clients = new KnowledgeClients(proc, home, server, url);
        var all = KnowledgeClient.For(server, url);
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(["/bin/codex", "mcp", "add", server, "--url", url], all[0].Command("/bin/codex"));
        Assert.Equal(["/bin/opencode", "mcp", "add", server, "--url", url, "--global"], all[1].Command("/bin/opencode"));
        Assert.Equal(["/bin/agy", "mcp", "add", "--type", "http", server, url], all[2].Command("/bin/agy"));

        proc.Answer(new Ran(0, """{"transport": {"type": "streamable_http", "url": "http://127.0.0.1:8092/api/mcp"}}""", string.Empty), "/bin/codex");
        Write(Path.Join(home, ".config", "opencode", "opencode.json"), """{"mcp": {"servers": {"rig-ops": {"type": "remote", "url": "http://127.0.0.1:8092/api/mcp"}}}}""");
        Write(clients.AntigravityConfig, """{"mcpServers": {"rig-ops": {"serverUrl": "http://127.0.0.1:8092/api/mcp"}}}""");

        Assert.True(await clients.SharedAsync(all[0], "/bin/codex", token));
        Assert.True(await clients.SharedAsync(all[1], "/bin/opencode", token));
        Assert.True(await clients.SharedAsync(all[2], "/bin/agy", token));
        Assert.Equal(["/bin/codex", "mcp", "get", server, "--json"], Assert.Single(proc.Requests).Argv);
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
