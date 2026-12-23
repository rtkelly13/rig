#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using System.Net;
using Rig.Core;
using Rig.Core.Layout;
using Rig.Core.Processes;
using Rig.Core.Skills;
using Rig.Core.Storage;
using Rig.Core.Vault;
using Rig.Web;
using Rig.Web.Mcp;

namespace Rig.Cli.Web;

/// <summary>Where <c>rig web</c> finds what it serves.</summary>
/// <param name="Checkout">The rig checkout: the frontend under <c>src/Rig.Web/templates</c>, the C4 viewer under <c>src/Rig.Web/C4/static</c> and the brand images under <c>assets</c>.</param>
/// <param name="RegistryFile">The managed-projects registry the estate cards are read from.</param>
/// <param name="WorkingDirectory">The folder rig was run from.</param>
/// <param name="DbPath">The shared SQLite database.</param>
/// <param name="CodeRoot">The code root whose <c>personal/</c> checkouts the estate graph reads.</param>
internal sealed record WebPlaces(string Checkout, string RegistryFile, string WorkingDirectory, string DbPath, string CodeRoot)
{
    /// <summary>The built frontend.</summary>
    public string TemplatesDir => Path.Join(Checkout, "src", "Rig.Web", "templates");

    /// <summary>The C4 viewer's page and static files.</summary>
    public string C4StaticDir => Path.Join(Checkout, "src", "Rig.Web", "C4", "static");

    /// <summary>The sample C4 bundle the viewer opens first; the source checkout ships it, a runtime copy may not.</summary>
    public string C4SampleBundle => Path.Join(Checkout, "experiments", "c4-okf", "rig");

    /// <summary>The brand images served under <c>/media/assets/</c>.</summary>
    public string AssetsRoot => Path.Join(Checkout, "assets");

    /// <summary>This checkout's own trace files, one of the roots telemetry reads.</summary>
    public string TracesDir => Path.Join(Checkout, "temp", "traces", "sdk");

    /// <summary>The triage queue's Markdown projection, beside the registry's checkout rather than in it.</summary>
    public string QueuePath =>
        Path.Join(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(RegistryFile))) ?? WorkingDirectory, "temp", "triage", "queue.md");
}

/// <summary>
/// <c>rig web</c>: runs the dashboard and native MCP server. The ASP.NET host owns the port and answers every route.
/// The service and database subcommands (<c>install</c>, <c>ensure</c>, <c>uninstall</c>, <c>backup</c>, <c>migrate</c>,
/// <c>db-status</c>) are aliases for <c>rig tools</c>; <c>mcp</c> serves the ops and skill-discovery tools over stdio
/// and manages HTTP MCP client registrations via <c>connect</c> and <c>status</c>.
/// Exit codes: 0 stopped, 2 could not listen.
/// </summary>
/// <param name="places">What it serves.</param>
/// <param name="openBrowser">Opens a page in the browser.</param>
/// <param name="output">Where the banner goes.</param>
/// <param name="error">Where problems go.</param>
/// <param name="ops">The data behind the MCP tools; null builds this machine's real sources.</param>
/// <param name="aliases">The <c>install</c>, <c>ensure</c>, <c>uninstall</c>, <c>backup</c>, <c>migrate</c> and <c>db-status</c> subcommands that forward to <c>rig tools</c>.</param>
/// <param name="environment">Reads an environment variable (such as <c>RIG_SKILLS_DIRS</c>); null reads the process environment.</param>
/// <param name="proc">Runs agent CLI <c>mcp</c> commands for <c>web mcp connect</c> and <c>status</c>.</param>
/// <param name="which">Finds an agent CLI on PATH.</param>
/// <param name="http">Probes the HTTP MCP host's <c>/api/status</c> endpoint.</param>
/// <param name="home">The user's home folder; null uses the current user profile.</param>
/// <param name="estateRoot">The personal estate folder; null uses <see cref="EstateLayout.Current"/>.</param>
internal sealed class WebCommand(
    WebPlaces places,
    Action<Uri> openBrowser,
    TextWriter output,
    TextWriter error,
    RigOps? ops = null,
    IReadOnlyList<Command>? aliases = null,
    Func<string, string?>? environment = null,
    IProc? proc = null,
    Func<string, string?>? which = null,
    HttpMessageInvoker? http = null,
    string? home = null,
    string? estateRoot = null)
{
    /// <summary>How long each <c>mcp</c> CLI call in <c>web mcp connect</c> may take.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(60);

    /// <summary>How long the <c>/api/status</c> health probe waits.</summary>
    public static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(2);

    private readonly Lazy<RigOps> _ops = new(() => ops ?? RigOps.Default());
    private readonly Func<string, string?> _environment = environment ?? Environment.GetEnvironmentVariable;
    private readonly Func<string, string?> _which = which ?? ProgramPath.Find;

    /// <summary>The <c>rig web</c> command.</summary>
    public Command Build()
    {
        var port = new Option<int>("--port", "-p") { Description = "Port to bind the web server to.", DefaultValueFactory = _ => WebHostSettings.ProductionPort };
        var host = new Option<string>("--host") { Description = "Host address to bind to.", DefaultValueFactory = _ => "127.0.0.1" };
        var open = new Option<bool>("--open") { Description = "Open in browser on launch (the default).", DefaultValueFactory = _ => true };
        var noOpen = new Option<bool>("--no-open") { Description = "Do not open the browser." };
        var preview = new Option<bool>("--preview") { Description = "Run as preview environment (defaults to port 8091)." };
        var skillsDir = new Option<string[]>("--skills-dir")
        {
            Description = $"Skill library folder to serve over MCP (repeatable; overrides {SkillLibraryRoots.EnvironmentVariable} and the vault default).",
        };

        var mcpSkillsDir = new Option<string[]>("--skills-dir")
        {
            Description = $"Skill library folder to serve over MCP (repeatable; overrides {SkillLibraryRoots.EnvironmentVariable} and the vault default).",
        };
        var mcp = new Command("mcp", "Serve the rig ops and skill-discovery tools over stdio, or manage HTTP MCP clients.")
        {
            mcpSkillsDir,
            BuildMcpConnect(),
            BuildMcpStatus(),
        };
        mcp.SetAction((parsed, ct) => RigMcp.RunStdioAsync(_ops.Value, error, ResolveSkillLibrary(parsed.GetValue(mcpSkillsDir)), ct));

        var web = new Command("web", "Rig web dashboard & visual studio. Service and database subcommands are aliases for `rig tools`.")
        {
            port, host, open, noOpen, preview, skillsDir, mcp,
        };
        foreach (var alias in aliases ?? [])
        {
            web.Subcommands.Add(alias);
        }

        web.SetAction((parsed, ct) => RunAsync(
            parsed.GetValue(host)!,
            parsed.GetValue(port),
            parsed.GetValue(preview),
            parsed.GetValue(open) && !parsed.GetValue(noOpen),
            parsed.GetValue(skillsDir),
            ct));
        return web;
    }

    private Command BuildMcpConnect()
    {
        var apply = new Option<bool>("--apply") { Description = "Run the commands; without it, print a dry run." };
        var url = new Option<string>("--url")
        {
            Description = "Target HTTP MCP URL (defaults to the `rig tools install mcp` endpoint on port 8092).",
            DefaultValueFactory = _ => WebHostSettings.McpUrl(),
        };
        var connect = new Command(
            "connect",
            "Point Claude Code, Codex, OpenCode and Antigravity (agy) where installed at Rig.Web's HTTP MCP endpoint.")
        {
            apply,
            url,
        };
        connect.SetAction((parsed, ct) => ConnectAsync(parsed.GetValue(apply), parsed.GetValue(url)!, ct));
        return connect;
    }

    private Command BuildMcpStatus()
    {
        var url = new Option<string>("--url")
        {
            Description = "Target HTTP MCP URL to check (defaults to port 8092).",
            DefaultValueFactory = _ => WebHostSettings.McpUrl(),
        };
        var status = new Command("status", "Check whether Rig.Web's HTTP MCP endpoint is healthy and whether installed agent CLIs point at it.")
        {
            url,
        };
        status.SetAction((parsed, ct) => StatusAsync(parsed.GetValue(url)!, ct));
        return status;
    }

    private async Task<int> RunAsync(string host, int port, bool preview, bool open, string[]? skillsDirs, CancellationToken cancellationToken)
    {
        var effectiveHome = EffectiveHome();
        var effectiveEstate = EffectiveEstateRoot();
        var resolvedSkills = SkillLibraryRoots.Resolve(skillsDirs, _environment, effectiveHome, effectiveEstate);
        var settings = new WebHostSettings(
            host,
            WebHostSettings.EffectivePort(port, preview),
            preview,
            places.TemplatesDir,
            places.AssetsRoot,
            places.DbPath,
            places.RegistryFile,
            places.WorkingDirectory,
            effectiveEstate,
            Rig.Core.Estate.Decisions.DefaultFeedPath(_environment("LOCALAPPDATA"), effectiveHome),
            places.QueuePath,
            places.TracesDir,
            places.CodeRoot,
            places.C4StaticDir,
            places.C4SampleBundle,
            resolvedSkills);
        var server = await RigWebHost.CreateAsync(settings, _ops.Value, cancellationToken: cancellationToken).ConfigureAwait(false);
        await using (server.ConfigureAwait(false))
        {
            return await ServeAsync(server, settings, open, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<int> ServeAsync(RigWebHost server, WebHostSettings settings, bool open, CancellationToken cancellationToken)
    {
        try
        {
            await server.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException e)
        {
            await error.WriteLineAsync($"rig web: could not listen on {settings.Host}:{settings.Port}: {e.Message}", cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        await output.WriteLineAsync($"[{settings.Environment} MODE] Rig Web Dashboard running at {server.Address}", cancellationToken).ConfigureAwait(false);
        if (open)
        {
            try
            {
                openBrowser(server.Address);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
            {
                // No browser (a headless box, a service): the dashboard still serves, at the address in the banner.
                await error.WriteLineAsync($"rig web: could not open a browser: {e.Message}", cancellationToken).ConfigureAwait(false);
            }
        }

        try
        {
            await server.WaitForShutdownAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C: the host stops as the using unwinds.
        }

        // After Ctrl+C the token is already cancelled, and a cancelled token would skip this line.
        await output.WriteLineAsync("Stopping server...", CancellationToken.None).ConfigureAwait(false);
        return (int)ExitCode.Clean;
    }

    private async Task<int> ConnectAsync(bool apply, string mcpUrl, CancellationToken cancellationToken)
    {
        if (!TryParseHttpUrl(mcpUrl, out _))
        {
            await error.WriteLineAsync($"rig web mcp connect: invalid HTTP URL '{mcpUrl}'", cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        var runner = proc ?? new SystemProc();
        var effectiveHome = EffectiveHome();
        var have = ReadClaudeRegistration(effectiveHome);
        var requests = new List<ProcRequest>();

        if (have.MatchesHttp(mcpUrl))
        {
            await output.WriteLineAsync("claude: already connected", cancellationToken).ConfigureAwait(false);
        }
        else if (_which("claude") is { } claude)
        {
            await output.WriteLineAsync(Describe(have, "claude: now "), cancellationToken).ConfigureAwait(false);
            foreach (var argv in KnowledgeServer.ConnectCommands(have, claude, RigOps.ServerName, mcpUrl))
            {
                requests.Add(new ProcRequest(argv));
            }
        }
        else
        {
            await output.WriteLineAsync("claude: not on PATH (skipped)", cancellationToken).ConfigureAwait(false);
        }

        var clients = new KnowledgeClients(runner, effectiveHome, RigOps.ServerName, mcpUrl);
        foreach (var (client, path) in ClientsOnPath(mcpUrl))
        {
            var connected = await clients.SharedAsync(client, path, cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"{client.Program}: {(connected ? "already connected" : "not connected")}", cancellationToken).ConfigureAwait(false);
            if (!connected)
            {
                requests.Add(new ProcRequest(client.Command(path)));
            }
        }

        if (requests.Count == 0)
        {
            await output.WriteLineAsync($"all connected: {mcpUrl}", cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Clean;
        }

        foreach (var request in requests)
        {
            await output.WriteLineAsync($"  {string.Join(' ', request.Argv)}", cancellationToken).ConfigureAwait(false);
        }

        if (!apply)
        {
            await output.WriteLineAsync("dry run: pass --apply to run these", cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Clean;
        }

        foreach (var request in requests)
        {
            var ran = await runner.RunAsync(request with { Timeout = ConnectTimeout }, cancellationToken).ConfigureAwait(false);
            if (ran.Code != 0)
            {
                var why = ran.Err.Trim() is { Length: > 0 } err ? err : ran.Out.Trim();
                await error.WriteLineAsync($"{Path.GetFileName(request.Argv[0])} {string.Join(' ', request.Argv.Skip(1))} failed: {why}", cancellationToken).ConfigureAwait(false);
                return (int)ExitCode.Drift;
            }
        }

        await output.WriteLineAsync($"connected; new sessions use {mcpUrl}", cancellationToken).ConfigureAwait(false);
        return (int)ExitCode.Clean;
    }

    private async Task<int> StatusAsync(string mcpUrl, CancellationToken cancellationToken)
    {
        if (!TryParseHttpUrl(mcpUrl, out var parsedUrl))
        {
            await error.WriteLineAsync($"rig web mcp status: invalid HTTP URL '{mcpUrl}'", cancellationToken).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        var runner = proc ?? new SystemProc();
        var effectiveHome = EffectiveHome();
        var statusUri = new Uri(parsedUrl, "/api/status");
        var healthy = await ProbeAsync(statusUri, cancellationToken).ConfigureAwait(false);
        var claudeHave = ReadClaudeRegistration(effectiveHome);
        var clients = new KnowledgeClients(runner, effectiveHome, RigOps.ServerName, mcpUrl);

        var rows = new List<(string Name, bool Ok, string Detail)>
        {
            ("health", healthy, statusUri.AbsoluteUri),
            ("claude entry", claudeHave.MatchesHttp(mcpUrl), Describe(claudeHave, string.Empty)),
        };

        foreach (var (client, path) in ClientsOnPath(mcpUrl))
        {
            var connected = await clients.SharedAsync(client, path, cancellationToken).ConfigureAwait(false);
            rows.Add(($"{client.Program} entry", connected, connected ? mcpUrl : "not connected"));
        }

        foreach (var (name, ok, detail) in rows)
        {
            await output.WriteLineAsync($"{(ok ? "ok  " : "fail")} {name,-15} {detail}", cancellationToken).ConfigureAwait(false);
        }

        if (rows.All(r => r.Ok))
        {
            return (int)ExitCode.Clean;
        }

        await output.WriteLineAsync("fix: `rig tools install mcp`, then `rig web mcp connect --apply`", cancellationToken).ConfigureAwait(false);
        return (int)ExitCode.Drift;
    }

    private async Task<bool> ProbeAsync(Uri statusUri, CancellationToken cancellationToken)
    {
        using var ownedHandler = http is null ? new HttpClientHandler { AllowAutoRedirect = false } : null;
        using var ownedInvoker = ownedHandler is not null ? new HttpMessageInvoker(ownedHandler) : null;
        var invoker = http ?? ownedInvoker!;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(HealthTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, statusUri);
        try
        {
            using var response = await invoker.SendAsync(request, deadline.Token).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.OK;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private SkillLibrary ResolveSkillLibrary(string[]? cliDirs)
    {
        var folders = SkillLibraryRoots.Resolve(cliDirs, _environment, EffectiveHome(), EffectiveEstateRoot());
        return SkillLibrary.FromFolders(folders, OperatingSystem.IsWindows());
    }

    private string EffectiveHome() => home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private string EffectiveEstateRoot() => estateRoot ?? EstateLayout.Current().Personal;

    private static Registration ReadClaudeRegistration(string homeDir) =>
        FileGuard.Try(() => KnowledgeServer.ReadRegistration(File.ReadAllBytes(Path.Join(homeDir, ".claude.json")), RigOps.ServerName), Registration.Absent);

    private IEnumerable<(KnowledgeClient Client, string Path)> ClientsOnPath(string mcpUrl) =>
        KnowledgeClient.For(RigOps.ServerName, mcpUrl)
            .Select(c => (Client: c, Path: _which(c.Program)))
            .Where(c => c.Path is not null)
            .Select(c => (c.Client, c.Path!));

    private static string Describe(Registration have, string prefix) =>
        $"{prefix}{have.Transport ?? "absent"} {have.Target ?? string.Empty}".TrimEnd();

    private static bool TryParseHttpUrl(string value, out Uri uri) =>
        Uri.TryCreate(value, UriKind.Absolute, out uri!)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
