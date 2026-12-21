#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using Rig.Core.Processes;
using Rig.Core.Storage;
using Rig.Core.Workspace;

namespace Rig.Cli.Factory;

/// <summary>Where <c>rig factory</c> looks: this machine's home and its workspace config.</summary>
/// <param name="ConfigPath"><c>$WORKSPACE_HOME/config.json</c>, else <c>~/.workspace/config.json</c>. <c>~/.rig/machine.json</c> under <paramref name="Home"/> is read first.</param>
/// <param name="Home">The home folder. <c>~/.rig/machine.json</c> lives here, and a leading <c>~</c> in the key path stands for it.</param>
/// <param name="DbPath">This machine's <c>rig.db</c>. The role row for its own id wins over the JSON files.</param>
internal sealed record FactoryHost(string ConfigPath, string Home, string DbPath);

/// <summary>
/// <c>rig factory</c>: the software factory's GitHub App on this machine. <c>doctor</c> never opens the key.
/// <c>token</c> and <c>gh</c> open it only to mint an installation token, which is cached beside the key and never printed.
/// </summary>
internal sealed class FactoryCommand(FactoryHost host, IProc proc, HttpClient http, TimeProvider time, TextWriter output, TextWriter error)
{
    /// <summary>The <c>factory</c> group.</summary>
    public Command Build()
    {
        var factory = new Command("factory", "The software factory's GitHub App on this machine. Tokens are minted here and never printed.");
        factory.Subcommands.Add(Doctor());
        factory.Subcommands.Add(Machines());
        factory.Subcommands.Add(Role());
        factory.Subcommands.Add(Token());
        factory.Subcommands.Add(Gh());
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
        var gh = new Command("gh", "Run gh with this machine's installation token. Refreshes it within five minutes of expiry. Does not change gh auth.") { account };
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
        if (await EnsureAsync(account, cancellationToken).ConfigureAwait(false) is not { } result)
        {
            return 1;
        }

        await output.WriteLineAsync(result.Line, cancellationToken).ConfigureAwait(false);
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
        var mine = members.FirstOrDefault(member => member.Local);
        await output.WriteLineAsync($"this={mine?.MachineId ?? "-"} role={MachineConfig.RoleName(role)}", cancellationToken).ConfigureAwait(false);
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

    private static Option<string> AccountOption() =>
        new("--account") { Description = "The GitHub account whose installation this machine mints for.", Required = true };

    // gh's arguments in order. --account and its value belong to rig; a lone -- is the parser's separator.
    private static List<string> Args(ParseResult parsed)
    {
        var skipValue = false;
        var args = new List<string>();
        foreach (var token in parsed.UnmatchedTokens)
        {
            if (skipValue)
            {
                skipValue = false;
                continue;
            }

            if (token == "--account")
            {
                skipValue = true;
                continue;
            }

            if (token != "--")
            {
                args.Add(token);
            }
        }

        return args;
    }

    // Unix permission bits, or null on a platform that has no mode. A mode with group or other bits is loose.
    private static int? Mode(string path) =>
        OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() ? (int)File.GetUnixFileMode(path) : null;
}
