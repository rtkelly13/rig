using System.CommandLine;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Rig.Cli.Web;
using Rig.Core.Processes;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;
using Rig.Web;

namespace Rig.Cli.Tests.Web;

/// <summary><c>rig web</c>: the host on the asked port, answering every route itself, plus <c>web mcp connect/status</c>.</summary>
public sealed class WebCommandTests : IDisposable
{
    private const string RigMcpUrl = "http://127.0.0.1:8092/api/mcp";
    private const string ClaudeConnected = """{"mcpServers": {"rig-ops": {"type": "http", "url": "http://127.0.0.1:8092/api/mcp"}}}""";

    private readonly TempDir _dir = new();
    private readonly SignalWriter _output = new("Rig Web Dashboard running at");
    private readonly SignalWriter _error = new("could not open a browser");
    private readonly List<Uri> _opened = [];
    private readonly FakeProc _proc = new();
    private readonly Dictionary<string, string> _onPath = new(StringComparer.Ordinal);
    private Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send =
        (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

    [Fact]
    public async Task Serves_until_stopped_and_answers_the_c4_viewer_from_the_checkout()
    {
        using var stop = new CancellationTokenSource();
        string? status = null;
        string? viewer = null;
        Directory.CreateDirectory(Path.Join(_dir.Path, "src", "Rig.Web", "C4", "static"));
        await File.WriteAllTextAsync(Path.Join(_dir.Path, "src", "Rig.Web", "C4", "static", "index.html"), "<title>C4</title>", TestContext.Current.CancellationToken);

        var code = await RunAsync(["web", "--port", "0"], stop, async page =>
        {
            using var client = new HttpClient();
            status = await client.GetStringAsync(new Uri(page, "/api/status"));
            viewer = await client.GetStringAsync(new Uri(page, "/c4/"));
        });

        Assert.Equal(0, code);
        Assert.Contains("\"environment\": \"PROD\"", status, StringComparison.Ordinal);
        Assert.Equal("<title>C4</title>", viewer);
        Assert.StartsWith("[PROD MODE] Rig Web Dashboard running at http://127.0.0.1:", _output.ToString(), StringComparison.Ordinal);
        Assert.Single(_opened);
    }

    [Fact]
    public async Task Preview_shows_in_the_banner()
    {
        using var stop = new CancellationTokenSource();

        var code = await RunAsync(["web", "--port", "0", "--preview"], stop, _ => Task.CompletedTask);

        Assert.Equal(0, code);
        Assert.StartsWith("[PREVIEW MODE]", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_open_opens_nothing()
    {
        using var stop = new CancellationTokenSource();

        var code = await RunAsync(["web", "--port", "0", "--no-open"], stop, _ => Task.CompletedTask);

        Assert.Equal(0, code);
        Assert.Empty(_opened);
    }

    [Fact]
    public async Task A_browser_that_will_not_open_is_reported_and_the_host_still_serves()
    {
        using var stop = new CancellationTokenSource();

        var code = await RunAsync(["web", "--port", "0"], stop, _ => throw new System.ComponentModel.Win32Exception("no browser"));

        Assert.Equal(0, code);
        Assert.Contains("rig web: could not open a browser: no browser", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("Stopping server...", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_taken_port_is_exit_2()
    {
        using var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        var port = ((IPEndPoint)taken.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();

        var code = await RunAsync(["web", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--no-open"], stop, _ => Task.CompletedTask);

        Assert.Equal(2, code);
        Assert.Contains($"could not listen on 127.0.0.1:{port}", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mcp_connect_dry_run_and_apply_wire_installed_clients()
    {
        var home = _dir.Folder("home");
        await File.WriteAllTextAsync(Path.Join(home, ".claude.json"), """{"mcpServers": {"rig-ops": {"command": "rig"}}}""", TestContext.Current.CancellationToken);
        _onPath["claude"] = "/bin/claude";
        _onPath["codex"] = "/bin/codex";
        _onPath["opencode"] = "/bin/opencode";
        _onPath["agy"] = "/bin/agy";
        _proc.Answer(new Ran(1, string.Empty, "not found"), "/bin/codex", "mcp", "get");
        var agyConfig = Path.Join(home, ".gemini", "config", "mcp_config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(agyConfig)!);
        await File.WriteAllTextAsync(agyConfig, $$$$"""{"mcpServers": {"rig-ops": {"serverUrl": "{{{{RigMcpUrl}}}}"}}}""", TestContext.Current.CancellationToken);

        Assert.Equal(0, await RunMcpAsync(home, "web", "mcp", "connect"));
        var dryOut = _output.ToString().ReplaceLineEndings("\n");
        Assert.Contains("claude: now stdio rig", dryOut, StringComparison.Ordinal);
        Assert.Contains("/bin/claude mcp remove --scope user rig-ops", dryOut, StringComparison.Ordinal);
        Assert.Contains($"/bin/claude mcp add --scope user --transport http rig-ops {RigMcpUrl}", dryOut, StringComparison.Ordinal);
        Assert.Contains($"/bin/codex mcp add rig-ops --url {RigMcpUrl}", dryOut, StringComparison.Ordinal);
        Assert.Contains($"/bin/opencode mcp add rig-ops --url {RigMcpUrl} --global", dryOut, StringComparison.Ordinal);
        Assert.Contains("agy: already connected", dryOut, StringComparison.Ordinal);
        Assert.Contains("dry run: pass --apply to run these", dryOut, StringComparison.Ordinal);

        _output.GetStringBuilder().Clear();
        _proc.Answer(new Ran(0, string.Empty, string.Empty), "/bin/claude");
        _proc.Answer(new Ran(0, string.Empty, string.Empty), "/bin/codex", "mcp", "add");
        _proc.Answer(new Ran(0, string.Empty, string.Empty), "/bin/opencode");

        Assert.Equal(0, await RunMcpAsync(home, "web", "mcp", "connect", "--apply"));
        Assert.Contains($"connected; new sessions use {RigMcpUrl}", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mcp_connect_reports_already_connected_skips_missing_claude_and_handles_failures()
    {
        var home = _dir.Folder("home-ok");
        await File.WriteAllTextAsync(Path.Join(home, ".claude.json"), ClaudeConnected, TestContext.Current.CancellationToken);

        Assert.Equal(0, await RunMcpAsync(home, "web", "mcp", "connect", "--apply"));
        Assert.Contains("claude: already connected", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains($"all connected: {RigMcpUrl}", _output.ToString(), StringComparison.Ordinal);

        var homeNoClaude = _dir.Folder("home-no-claude");
        _output.GetStringBuilder().Clear();
        Assert.Equal(0, await RunMcpAsync(homeNoClaude, "web", "mcp", "connect"));
        Assert.Contains("claude: not on PATH (skipped)", _output.ToString(), StringComparison.Ordinal);

        _onPath["agy"] = "/bin/agy";
        _proc.Answer(new Ran(2, string.Empty, "boom"), "/bin/agy");
        Assert.Equal(1, await RunMcpAsync(home, "web", "mcp", "connect", "--apply"));
        Assert.Contains($"agy mcp add --type http rig-ops {RigMcpUrl} failed: boom", _error.ToString(), StringComparison.Ordinal);

        _error.GetStringBuilder().Clear();
        _proc.Answer(new Ran(2, "stdout failure", "  "), "/bin/agy");
        Assert.Equal(1, await RunMcpAsync(home, "web", "mcp", "connect", "--apply"));
        Assert.Contains($"agy mcp add --type http rig-ops {RigMcpUrl} failed: stdout failure", _error.ToString(), StringComparison.Ordinal);

        Assert.Equal(2, await RunMcpAsync(home, "web", "mcp", "connect", "--url", "not-a-url"));
        Assert.Contains("invalid HTTP URL", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mcp_status_checks_health_and_client_entries()
    {
        var home = _dir.Folder("home-status");
        await File.WriteAllTextAsync(Path.Join(home, ".claude.json"), ClaudeConnected, TestContext.Current.CancellationToken);
        _onPath["codex"] = "/bin/codex";
        _proc.Answer(new Ran(0, $$$"""{"enabled": true, "transport": {"type": "streamable_http", "url": "{{{RigMcpUrl}}}"}}""", string.Empty), "/bin/codex");

        Assert.Equal(0, await RunMcpAsync(home, "web", "mcp", "status"));
        var okOut = _output.ToString().ReplaceLineEndings("\n");
        Assert.Contains("ok   health          http://127.0.0.1:8092/api/status", okOut, StringComparison.Ordinal);
        Assert.Contains($"ok   claude entry    http {RigMcpUrl}", okOut, StringComparison.Ordinal);
        Assert.Contains($"ok   codex entry     {RigMcpUrl}", okOut, StringComparison.Ordinal);

        _output.GetStringBuilder().Clear();
        _send = (_, _) => throw new HttpRequestException("refused");
        _proc.Answer(new Ran(1, string.Empty, "missing"), "/bin/codex");
        Assert.Equal(1, await RunMcpAsync(home, "web", "mcp", "status"));
        var failOut = _output.ToString().ReplaceLineEndings("\n");
        Assert.Contains("fail health", failOut, StringComparison.Ordinal);
        Assert.Contains("fail codex entry     not connected", failOut, StringComparison.Ordinal);
        Assert.Contains("fix: `rig tools install mcp`, then `rig web mcp connect --apply`", failOut, StringComparison.Ordinal);

        _output.GetStringBuilder().Clear();
        _send = (_, _) => Task.FromCanceled<HttpResponseMessage>(new CancellationToken(canceled: true));
        Assert.Equal(1, await RunMcpAsync(home, "web", "mcp", "status"));
        Assert.Contains("fail health", _output.ToString(), StringComparison.Ordinal);

        Assert.Equal(2, await RunMcpAsync(home, "web", "mcp", "status", "--url", "ftp://127.0.0.1/mcp"));
    }

    public void Dispose()
    {
        _output.Dispose();
        _error.Dispose();
        _dir.Dispose();
    }

    private async Task<int> RunMcpAsync(string home, params string[] args)
    {
        using var handler = new DelegateHandler((r, ct) => _send(r, ct));
        using var http = new HttpMessageInvoker(handler);
        var command = new WebCommand(
            new WebPlaces(_dir.Path, Path.Join(_dir.Path, "managed-projects.json"), _dir.Path, Path.Join(_dir.Path, "rig.db"), _dir.Path),
            _ => { },
            _output,
            _error,
            environment: _ => null,
            proc: _proc,
            which: name => _onPath.GetValueOrDefault(name),
            http: http,
            home: home,
            estateRoot: Path.Join(home, "code", "personal"));
        var root = new RootCommand { command.Build() };
        return await root.Parse(args).InvokeAsync(new InvocationConfiguration { Output = _output, Error = _error }, TestContext.Current.CancellationToken);
    }

    // Runs the command; once the host is up, `opened` sees its address and then the run is stopped. When `opened`
    // throws, the run stops only after rig web has reported it: the token is forwarded, so a stop first would skip it.
    private async Task<int> RunAsync(string[] args, CancellationTokenSource stop, Func<Uri, Task> opened)
    {
        var command = new WebCommand(
            new WebPlaces(_dir.Path, Path.Join(_dir.Path, "managed-projects.json"), _dir.Path, Path.Join(_dir.Path, "rig.db"), _dir.Path),
            page =>
            {
                _opened.Add(page);
                try
                {
                    opened(page).GetAwaiter().GetResult();
                }
                catch
                {
                    _error.Seen = stop.Cancel;
                    throw;
                }

                stop.Cancel();
            },
            _output,
            _error);
        var root = new RootCommand { command.Build() };
        // Without a browser to open, the banner is the sign the host is serving; the long timeout only guards a hang.
        _output.Seen = args.Contains("--no-open") ? stop.Cancel : null;
        stop.CancelAfter(TimeSpan.FromMinutes(1));

        return await root.Parse(args).InvokeAsync(new InvocationConfiguration { Output = _output, Error = _error }, stop.Token);
    }

    // Captures what is written and calls Seen once a line containing the marker is written.
    private sealed class SignalWriter(string marker) : StringWriter
    {
        public Action? Seen { get; set; }

        public override async Task WriteLineAsync(string? value)
        {
            await base.WriteLineAsync(value);
            if (value?.Contains(marker, StringComparison.Ordinal) == true)
            {
                Seen?.Invoke();
            }
        }

        public override async Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            await base.WriteLineAsync(buffer, cancellationToken);
            if (buffer.Span.Contains(marker, StringComparison.Ordinal))
            {
                Seen?.Invoke();
            }
        }
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
