#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using Rig.Core.Devenv;
using Rig.Core.Factory;
using Rig.Core.Processes;
using Rig.Core.Storage;
using Rig.Core.Workspace;

namespace Rig.Cli.Factory;

/// <summary>Where <c>rig factory</c> looks: this machine's home and its workspace config.</summary>
/// <param name="ConfigPath"><c>$WORKSPACE_HOME/config.json</c>, else <c>~/.workspace/config.json</c>. <c>~/.rig/machine.json</c> under <paramref name="Home"/> is read first.</param>
/// <param name="Home">The home folder. <c>~/.rig/machine.json</c> lives here, and a leading <c>~</c> in the key path stands for it.</param>
/// <param name="DbPath">This machine's <c>rig.db</c>. The role row for its own id wins over the JSON files.</param>
/// <param name="Find">Finds a program on the PATH. Null finds nothing, so a tool check records it missing unless a package manager reports it.</param>
/// <param name="Windows">Whether the package manager is winget. Otherwise it is Homebrew when <c>brew</c> is on the PATH.</param>
/// <param name="WorkingDirectory">The folder whose <c>.devenv/tools</c> joins the catalog. Null uses <paramref name="Home"/>.</param>
/// <param name="GitHubRepo">The <c>GH_REPO</c> variable. A host other than github.com is refused before a token is minted.</param>
internal sealed record FactoryHost(string ConfigPath, string Home, string DbPath, Func<string, string?>? Find = null, bool Windows = false, string? WorkingDirectory = null, string? GitHubRepo = null);

/// <summary>
/// <c>rig factory</c>: the software factory's GitHub App on this machine. <c>doctor</c> never opens the key.
/// <c>token</c> and <c>gh</c> open it only to mint an installation token, which is cached beside the key and never printed.
/// <c>tools</c> records this machine's developer-tool catalog and compares it with the other factory machines.
/// </summary>
internal sealed class FactoryCommand(FactoryHost host, IProc proc, HttpClient http, TimeProvider time, TextWriter output, TextWriter error)
{
    /// <summary>The <c>factory</c> group.</summary>
    public Command Build()
    {
        var factory = new Command("factory", "The software factory's GitHub App on this machine. Tokens are minted here and never printed.");
        factory.Subcommands.Add(Doctor());
        factory.Subcommands.Add(Machines());
        factory.Subcommands.Add(Tools());
        factory.Subcommands.Add(Role());
        factory.Subcommands.Add(Token());
        factory.Subcommands.Add(Gh());
        factory.Subcommands.Add(Run());
        factory.Subcommands.Add(Brief());
        factory.Subcommands.Add(Plan());
        factory.Subcommands.Add(Apply());
        factory.Subcommands.Add(Daily());
        return factory;
    }

    private Command Doctor()
    {
        var doctor = new Command("doctor", "Whether this machine's factory GitHub App id and private key are ready. Never prints or opens the key.");
        doctor.SetAction((_, cancellationToken) => DoctorAsync(cancellationToken));
        return doctor;
    }

    private Command Token()
    {
        var account = AccountOption();
        var token = new Command("token", "Mint or reuse an installation token. Prints the expiry, never the token.") { account };
        token.SetAction((parsed, cancellationToken) => TokenAsync(parsed.GetValue(account)!, cancellationToken));
        return token;
    }

    private Command Gh()
    {
        var account = AccountOption();
        var gh = new Command("gh", "Run gh against github.com with this machine's installation token. Refuses gh auth. The expiry line goes to stderr.") { account };
        // The rest of the line is gh's own arguments, flags included.
        gh.TreatUnmatchedTokensAsErrors = false;
        gh.SetAction((parsed, cancellationToken) => GhAsync(parsed.GetValue(account)!, Args(parsed), cancellationToken));
        return gh;
    }

    private Command Machines()
    {
        var machines = new Command("machines", "The machines in rig.db. A factory row is in the bot fleet. This machine writes only its own row.");
        machines.SetAction((_, cancellationToken) => MachinesAsync(cancellationToken));
        return machines;
    }

    private Command Tools()
    {
        var tools = new Command("tools", "Record this machine's developer tools and compare them with the other factory machines. A peer's rows are never written.");
        tools.SetAction((_, cancellationToken) => ToolsAsync(cancellationToken));
        return tools;
    }

    private Command Role()
    {
        var value = new Argument<string?>("role")
        {
            Description = "personal or factory. Omit it to print the role this machine acts on.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var role = new Command("role", "Record this machine's role in rig.db. A peer's row is never read or written.") { value };
        role.SetAction((parsed, cancellationToken) => RoleAsync(parsed.GetValue(value), cancellationToken));
        return role;
    }

    private async Task<int> DoctorAsync(CancellationToken cancellationToken)
    {
        var view = Acting();
        await output.WriteLineAsync(RoleLine(view.Role), cancellationToken).ConfigureAwait(false);
        if (view.Role != MachineRole.Factory)
        {
            return view.Role == MachineRole.Personal ? 0 : 1;
        }

        var report = FactoryKey.Inspect(view.App, File.Exists, Mode);
        await output.WriteLineAsync(FactoryKey.Line(report), cancellationToken).ConfigureAwait(false);
        return FactoryKey.ExitCode(report.State);
    }

    private async Task<int> TokenAsync(string account, CancellationToken cancellationToken)
    {
        if (await EnsureAsync(account, cancellationToken).ConfigureAwait(false) is not { } result)
        {
            return 1;
        }

        await output.WriteLineAsync(result.Line, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private async Task<int> GhAsync(string account, IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        if (FactoryGh.Reject(args, host.GitHubRepo) is { } rejected)
        {
            await error.WriteLineAsync(rejected, cancellationToken).ConfigureAwait(false);
            return 1;
        }

        var view = Acting();
        if (view.Role != MachineRole.Factory)
        {
            await error.WriteLineAsync(RoleLine(view.Role), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        if (view.App is not { } app)
        {
            await error.WriteLineAsync("unconfigured", cancellationToken).ConfigureAwait(false);
            return 1;
        }

        var remotes = await proc.RunAsync(new ProcRequest(["git", "remote", "-v"]), cancellationToken).ConfigureAwait(false);
        if (remotes.Code == 0 && FactoryGh.ForeignRemote(remotes.Out) is not null)
        {
            await error.WriteLineAsync("The repository remote is not github.com.", cancellationToken).ConfigureAwait(false);
            return 1;
        }

        FactoryTokenResult result;
        try
        {
            result = await FactorySession.EnsureAsync(app, account, http, time, cancellationToken).ConfigureAwait(false);
        }
        catch (FactoryTokenException e)
        {
            await error.WriteLineAsync(e.Message, cancellationToken).ConfigureAwait(false);
            return 1;
        }

        // stderr, so gh's own stdout stays machine-readable.
        await error.WriteLineAsync(result.Line, cancellationToken).ConfigureAwait(false);
        var ran = await proc.RunAsync(FactoryToken.Gh(args, result.Credential.Token), cancellationToken).ConfigureAwait(false);
        if (ran.Code == Ran.NotFound && ran.Err.Length > 0)
        {
            await error.WriteLineAsync(ran.Err, cancellationToken).ConfigureAwait(false);
        }

        return ran.Code;
    }

    // Null when the machine has no factory app or GitHub refused the mint. The message is already safe to print.
    private async Task<FactoryTokenResult?> EnsureAsync(string account, CancellationToken cancellationToken)
    {
        var view = Acting();
        if (view.Role != MachineRole.Factory)
        {
            await error.WriteLineAsync(RoleLine(view.Role), cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (view.App is not { } app)
        {
            await error.WriteLineAsync("unconfigured", cancellationToken).ConfigureAwait(false);
            return null;
        }

        try
        {
            return await FactorySession.EnsureAsync(app, account, http, time, cancellationToken).ConfigureAwait(false);
        }
        catch (FactoryTokenException e)
        {
            await error.WriteLineAsync(e.Message, cancellationToken).ConfigureAwait(false);
            return null;
        }
    }

    private async Task<int> MachinesAsync(CancellationToken cancellationToken)
    {
        var role = Acting().Role;
        var members = LocalMachine.Machines(host.DbPath);
        var mine = LocalMachine.Id(host.DbPath);
        await output.WriteLineAsync($"this={mine ?? "-"} role={MachineConfig.RoleName(role)}", cancellationToken).ConfigureAwait(false);
        var fleet = members.Where(member => member.Role == MachineRole.Factory).ToArray();
        if (fleet.Length == 0)
        {
            await output.WriteLineAsync("fleet none", cancellationToken).ConfigureAwait(false);
        }

        foreach (var member in fleet)
        {
            await output.WriteLineAsync(member.Local ? $"fleet {member.MachineId} local" : $"fleet {member.MachineId}", cancellationToken).ConfigureAwait(false);
        }

        return role == MachineRole.Unset ? 1 : 0;
    }

    private async Task<int> ToolsAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<DevTool> catalog;
        try
        {
            catalog = ToolCatalog.Load(host.Home, host.WorkingDirectory ?? host.Home);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"Could not read the tool catalog: {e.Message}", cancellationToken).ConfigureAwait(false);
            return 1;
        }

        var find = host.Find ?? (_ => null);
        var checker = new DevTools(PackageManager.For(host.Windows, find, proc), find);
        var observed = new List<ToolObservation>(catalog.Count);
        var requiredMissing = false;
        foreach (var tool in catalog)
        {
            bool installed;
            try
            {
                installed = await checker.IsInstalledAsync(tool, cancellationToken).ConfigureAwait(false);
            }
            catch (PackageInspectionException e)
            {
                await error.WriteLineAsync(e.Message, cancellationToken).ConfigureAwait(false);
                return 1;
            }

            observed.Add(new ToolObservation(tool.Id, installed));
            if (!installed && tool.Required)
            {
                requiredMissing = true;
            }
        }

        var id = LocalMachine.RecordTools(host.DbPath, observed, time);
        var view = Acting();
        await output.WriteLineAsync($"this={id} role={MachineConfig.RoleName(view.Role)}", cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < catalog.Count; i++)
        {
            var tool = catalog[i];
            var state = observed[i].Present ? "present" : tool.Required ? "missing required" : "missing";
            await output.WriteLineAsync($"tool {tool.Id} {state}", cancellationToken).ConfigureAwait(false);
        }

        var drift = false;
        foreach (var line in ToolAlignment.FleetLines(view.Role == MachineRole.Factory, id, observed, LocalMachine.Machines(host.DbPath), LocalMachine.Tools(host.DbPath)))
        {
            drift |= line.Drift;
            await output.WriteLineAsync(line.Text, cancellationToken).ConfigureAwait(false);
        }

        return requiredMissing || drift ? 1 : 0;
    }

    private async Task<int> RoleAsync(string? requested, CancellationToken cancellationToken)
    {
        if (requested is null)
        {
            var role = Acting().Role;
            await output.WriteLineAsync(RoleLine(role), cancellationToken).ConfigureAwait(false);
            return role == MachineRole.Unset ? 1 : 0;
        }

        if (!requested.Equals("personal", StringComparison.OrdinalIgnoreCase) && !requested.Equals("factory", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("role is personal or factory", cancellationToken).ConfigureAwait(false);
            return 1;
        }

        var chosen = requested.Equals("personal", StringComparison.OrdinalIgnoreCase) ? MachineRole.Personal : MachineRole.Factory;
        LocalMachine.SetRole(host.DbPath, chosen, time);
        await output.WriteLineAsync(RoleLine(chosen), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    // The role this machine acts on: its own rig.db row, otherwise the JSON files. The app still comes from those files.
    private MachineView Acting()
    {
        var view = MachineConfig.Load(host.Home, host.ConfigPath);
        return view with { Role = LocalMachine.Effective(host.DbPath, view.Role) };
    }

    // Unset names the file to write. A stated role does not, so a script can match role=personal on its own.
    private string RoleLine(MachineRole role) =>
        role == MachineRole.Unset
            ? $"role=unset path={MachineConfig.MachineFile(host.Home)}"
            : $"role={MachineConfig.RoleName(role)}";

    private Command Run()
    {
        var bot = new Option<string>("--bot") { Description = "The bot id.", Required = true };
        var target = new Option<string>("--target") { Description = "The repository this pull read.", Required = true };
        var trigger = new Option<string>("--trigger") { Description = "shepherd or triage.", Required = true };
        var watermark = new Option<string>("--watermark") { Description = "Head, required checks, review threads, conflict and auto-merge.", Required = true };
        var pull = new Option<string?>("--pull") { Description = "The pull request. Required when a gate is set." };
        var gate = new Option<string?>("--gate") { Description = "The one fix gate this pull named." };
        var author = new Option<string?>("--author") { Description = "owner, factory-app, or other." };
        var stopped = new Option<bool>("--primary-stopped") { Description = "The shepherd has already stopped on this head." };
        var run = new Command("run", "Record one daily pull. An unchanged watermark starts nothing. A harness effect is left waiting.")
        {
            bot,
            target,
            trigger,
            watermark,
            pull,
            gate,
            author,
            stopped,
        };
        run.SetAction((parsed, _) =>
        {
            var request = new FactoryRunRequest(
                parsed.GetValue(bot)!,
                parsed.GetValue(target)!,
                parsed.GetValue(trigger)!,
                parsed.GetValue(watermark)!,
                parsed.GetValue(pull),
                parsed.GetValue(gate),
                parsed.GetValue(author),
                parsed.GetValue(stopped));
            var code = FactoryRun.Execute(host.DbPath, request, output, error, time);
            return Task.FromResult(code);
        });
        return run;
    }

    private Command Brief()
    {
        var brief = new Command("brief", "The surfaced findings, at most five. A held idea is left out.");
        brief.SetAction((_, _) => Task.FromResult(FactoryRun.Brief(host.DbPath, output)));
        return brief;
    }

    private Command Plan()
    {
        var observations = new Option<string?>("--observations") { Description = "The gather file. A missing file stores an empty plan." };
        var plan = new Command("plan", "Gather ideas and candidate actions into the stored plan.") { observations };
        plan.SetAction((parsed, _) =>
        {
            var path = parsed.GetValue(observations) ?? FactoryDaily.ObservationsPath(host.DbPath);
            return Task.FromResult(FactoryDaily.Plan(host.DbPath, path, output, error));
        });
        return plan;
    }

    private Command Apply()
    {
        var clip = new Option<int>("--clip") { Description = "How many pending actions this batch evaluates.", DefaultValueFactory = _ => FactoryPlan.DefaultClip };
        var apply = new Command("apply", "Evaluate one clip of the stored plan. Dry-run prints the clip.") { clip };
        apply.SetAction((parsed, _) => Task.FromResult(FactoryDaily.Apply(host.DbPath, parsed.GetValue(clip), output, error, time)));
        return apply;
    }

    private Command Daily()
    {
        var observations = new Option<string?>("--observations") { Description = "The gather file. A missing file stores an empty plan." };
        var clip = new Option<int>("--clip") { Description = "How many pending actions this batch evaluates.", DefaultValueFactory = _ => FactoryPlan.DefaultClip };
        var daily = new Command("daily", "Gather the plan and evaluate one clip. The factory machine runs this once a day.") { observations, clip };
        daily.SetAction((parsed, _) =>
        {
            var path = parsed.GetValue(observations) ?? FactoryDaily.ObservationsPath(host.DbPath);
            return Task.FromResult(FactoryDaily.Daily(host.DbPath, host.Home, host.ConfigPath, path, parsed.GetValue(clip), output, error, time));
        });
        return daily;
    }

    private static Option<string> AccountOption() =>
        new("--account") { Description = "The GitHub account whose installation this machine mints for.", Required = true };

    // gh's arguments in order. The option parser keeps rig's --account. A leading -- is that parser's separator; a later -- belongs to gh.
    private static List<string> Args(ParseResult parsed)
    {
        var tokens = parsed.UnmatchedTokens;
        var start = tokens.Count > 0 && tokens[0] == "--" ? 1 : 0;
        return tokens.Skip(start).ToList();
    }

    // Unix permission bits, or null on a platform that has no mode. A mode with group or other bits is loose.
    private static int? Mode(string path) =>
        OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() ? (int)File.GetUnixFileMode(path) : null;
}
