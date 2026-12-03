#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using System.Globalization;
using Rig.Core.Processes;
using Rig.Core.Vault;

namespace Rig.Cli.Vault;

/// <summary>
/// Builds the <see cref="KnowledgeServer"/> when a command needs it, so the user id and launchd are looked up only by
/// <c>vault knowledge-server</c>, not by every rig command.
/// </summary>
internal delegate Task<KnowledgeServer> KnowledgeServerFactory(CancellationToken cancellationToken);

/// <summary>
/// <c>rig vault knowledge-server</c>: the one OpenKnowledge server for the vault, shared by every Claude session as a
/// macOS LaunchAgent. <c>install</c>, <c>restart</c> and
/// <c>uninstall</c> exit 2 off macOS; <c>connect</c> and <c>status</c> run anywhere.
/// </summary>
internal sealed class KnowledgeServerCommand(
    IProc proc, KnowledgeServerFactory server, bool macOs, Func<string, string?> which, TextWriter output, TextWriter error)
{
    /// <summary><c>status</c> exits with this when the server is down or a client does not use it.</summary>
    public const int UnhealthyExit = 1;

    /// <summary>A LaunchAgent command off macOS exits with this.</summary>
    public const int NotMacOsExit = 2;

    /// <summary><c>connect</c> exits with this when <c>claude</c> is not on PATH.</summary>
    public const int ClaudeMissingExit = 127;

    /// <summary>How long each <c>mcp</c> call in <c>connect</c> may take.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The <c>knowledge-server</c> command.</summary>
    public Command Build()
    {
        var apply = new Option<bool>("--apply") { Description = "Make the change; without it, print what would run" };
        var connect = new Command(
            "connect",
            "Point the user-level open-knowledge entry of Claude Code (and any local-scope or committed .mcp.json shadows), plus Codex, OpenCode and Antigravity (agy) where installed, at the shared server. Sessions already running keep the connector they started with until they restart.")
        {
            apply,
        };
        connect.SetAction((parsed, ct) => ConnectAsync(parsed.GetValue(apply), ct));

        var status = new Command("status", "Whether the server is installed, running and healthy, and whether Claude Code (including any shadowing entries) and each installed client use it.");
        status.SetAction((_, ct) => StatusAsync(ct));

        return new Command("knowledge-server", "One OpenKnowledge server for the vault, shared by every Claude session (macOS LaunchAgent).")
        {
            OnMacOs("install", "Install the pinned package under rig's data folder and load the LaunchAgent. Idempotent.", InstallAsync),
            OnMacOs("restart", "Restart the server, for example after the vault's .ok/config.yml changes.", async (ks, ct) =>
            {
                await ks.RestartAsync(ct).ConfigureAwait(false);
                await output.WriteLineAsync("restarted", ct).ConfigureAwait(false);
                return 0;
            }),
            OnMacOs(
                "uninstall",
                "Unload and remove the LaunchAgent. Claude's entry then points at nothing: `ok init` in the vault registers the per-session one again.",
                async (ks, ct) =>
                {
                    var removed = await ks.UninstallServiceAsync(ct).ConfigureAwait(false);
                    await output.WriteLineAsync(removed ? "removed" : "no LaunchAgent installed", ct).ConfigureAwait(false);
                    return 0;
                }),
            connect,
            status,
        };
    }

    /// <summary>The user id that names launchd's GUI domain, from <c>id -u</c>; 0 when that cannot be read.</summary>
    public static async Task<uint> UserIdAsync(IProc proc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proc);
        var ran = await proc.RunAsync(new ProcRequest(["id", "-u"]), cancellationToken).ConfigureAwait(false);
        return ran.Code == 0 && uint.TryParse(ran.Out.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var uid) ? uid : 0;
    }

    private Command OnMacOs(string name, string description, Func<KnowledgeServer, CancellationToken, Task<int>> run)
    {
        var command = new Command(name, description);
        command.SetAction(async (_, ct) =>
        {
            if (!macOs)
            {
                await output.WriteLineAsync("the shared server runs as a macOS LaunchAgent; nothing to do here", ct).ConfigureAwait(false);
                return NotMacOsExit;
            }

            try
            {
                return await run(await server(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is FileNotFoundException or ProcException)
            {
                await error.WriteLineAsync($"rig vault knowledge-server {name}: {e.Message}", ct).ConfigureAwait(false);
                return 1;
            }
        });
        return command;
    }

    private async Task<int> InstallAsync(KnowledgeServer ks, CancellationToken cancellationToken)
    {
        var script = await ks.InstallAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var path = await ks.InstallServiceAsync(script, cancellationToken: cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync($"open-knowledge {KnowledgeServer.Version} LaunchAgent loaded: {path}", cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync($"editor {KnowledgeServer.EditorUrl()}  connector {KnowledgeServer.McpUrl()}  log {ks.Places.LogPath}", cancellationToken).ConfigureAwait(false);
        if (!ks.CurrentRegistration().Shared)
        {
            await output.WriteLineAsync("Claude still starts its own copy per session: run `vault knowledge-server connect`.", cancellationToken).ConfigureAwait(false);
        }

        return 0;
    }

    private async Task<int> ConnectAsync(bool apply, CancellationToken cancellationToken)
    {
        var ks = await server(cancellationToken).ConfigureAwait(false);
        var have = ks.CurrentRegistration();
        var shadows = ks.CurrentShadows();
        IReadOnlyList<ProcRequest> claudeRequests = [];
        if (have.Shared && shadows.Count == 0)
        {
            await output.WriteLineAsync("claude: already shared", cancellationToken).ConfigureAwait(false);
        }
        else if (which("claude") is { } claude)
        {
            await output.WriteLineAsync(Describe(have, "claude: now "), cancellationToken).ConfigureAwait(false);
            await WriteShadowsAsync(shadows, cancellationToken).ConfigureAwait(false);
            claudeRequests =
            [
                .. KnowledgeServer.ConnectCommands(have, claude).Select(argv => new ProcRequest(argv)),
                .. KnowledgeServer.ShadowFixes(shadows, claude),
            ];
        }
        else
        {
            await error.WriteLineAsync("claude is not on PATH", cancellationToken).ConfigureAwait(false);
            return ClaudeMissingExit;
        }

        var clients = new KnowledgeClients(proc, ks.Places.Home);
        var unshared = new List<ProcRequest>();
        foreach (var (client, path) in OnPath())
        {
            var shared = await clients.SharedAsync(client, path, cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"{client.Program}: {(shared ? "already shared" : "not shared")}", cancellationToken).ConfigureAwait(false);
            if (!shared)
            {
                unshared.Add(new ProcRequest(client.Command(path)));
            }
        }

        ProcRequest[] requests = [.. claudeRequests, .. unshared];
        if (requests.Length == 0)
        {
            await output.WriteLineAsync($"all shared: {KnowledgeServer.McpUrl()}", cancellationToken).ConfigureAwait(false);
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
            var ran = await proc.RunAsync(request with { Timeout = ConnectTimeout }, cancellationToken).ConfigureAwait(false);
            if (ran.Code != 0)
            {
                var why = ran.Err.Trim() is { Length: > 0 } err ? err : ran.Out.Trim();
                await error.WriteLineAsync($"{Path.GetFileName(request.Argv[0])} {string.Join(' ', request.Argv.Skip(1))} failed: {why}", cancellationToken).ConfigureAwait(false);
                return 1;
            }
        }

        await output.WriteLineAsync("connected; new sessions use the shared server", cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private async Task<int> StatusAsync(CancellationToken cancellationToken)
    {
        var ks = await server(cancellationToken).ConfigureAwait(false);
        var installed = KnowledgeServer.InstalledVersion(ks.Places.Prefix);
        var have = ks.CurrentRegistration();
        var shadows = ks.CurrentShadows();
        var clients = new KnowledgeClients(proc, ks.Places.Home);
        (string Name, bool Ok, string Detail)[] rows =
        [
            ("package", installed == KnowledgeServer.Version, $"{installed ?? "not installed"} (pinned {KnowledgeServer.Version})"),
            ("LaunchAgent", ks.ServiceInstalled && await ks.ServiceLoadedAsync(cancellationToken).ConfigureAwait(false), ks.PlistPath),
            ("health", await ks.HealthyAsync(cancellationToken: cancellationToken).ConfigureAwait(false), $"{KnowledgeServer.EditorUrl()}healthz"),
            ("claude entry", have.Shared, Describe(have, string.Empty)),
            ("shadows", shadows.Count == 0, shadows.Count == 0 ? "none" : $"{shadows.Count} win over the user-scope entry"),
            .. await Task.WhenAll(OnPath().Select(async c =>
            {
                var shared = await clients.SharedAsync(c.Client, c.Path, cancellationToken).ConfigureAwait(false);
                return ($"{c.Client.Program} entry", shared, shared ? KnowledgeServer.McpUrl() : "not shared");
            })).ConfigureAwait(false),
        ];
        foreach (var (name, ok, detail) in rows)
        {
            await output.WriteLineAsync($"{(ok ? "ok  " : "fail")} {name,-15} {detail}", cancellationToken).ConfigureAwait(false);
        }

        await WriteShadowsAsync(shadows, cancellationToken).ConfigureAwait(false);

        if (rows.All(r => r.Ok))
        {
            return 0;
        }

        await output.WriteLineAsync("fix: `vault knowledge-server install`, then `vault knowledge-server connect --apply`", cancellationToken).ConfigureAwait(false);
        return UnhealthyExit;
    }

    // One line per shadow, and for the vault's committed .mcp.json the fix that reaches every checkout, not just this one.
    private async Task WriteShadowsAsync(IReadOnlyList<Shadow> shadows, CancellationToken cancellationToken)
    {
        foreach (var shadow in shadows)
        {
            var where = shadow.Local ? "local scope" : ".mcp.json";
            await output.WriteLineAsync($"  shadowed in {shadow.Project} by {where}: {Describe(shadow.Entry, string.Empty)}", cancellationToken).ConfigureAwait(false);
        }

        if (shadows.Any(s => !s.Local))
        {
            await output.WriteLineAsync(
                "  the vault commits .mcp.json: `git rm .mcp.json` there stops it shadowing in every checkout; connect only covers this one",
                cancellationToken).ConfigureAwait(false);
        }
    }

    // The clients besides Claude that are installed here; the rest are left alone.
    private IEnumerable<(KnowledgeClient Client, string Path)> OnPath() =>
        KnowledgeClient.All.Select(c => (Client: c, Path: which(c.Program))).Where(c => c.Path is not null).Select(c => (c.Client, c.Path!));

    private static string Describe(Registration have, string prefix) =>
        $"{prefix}{have.Transport ?? "absent"} {have.Target ?? string.Empty}".TrimEnd();
}
