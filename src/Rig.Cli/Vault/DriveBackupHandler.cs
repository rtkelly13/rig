using System.CommandLine;
using System.Globalization;
using DotMake.CommandLine;
using Rig.Cli.Commands;
using Rig.Core;
using Rig.Core.Processes;
using Rig.Core.Vault;

namespace Rig.Cli.Vault;

/// <summary>
/// Executes <see cref="DriveBackupCommand"/> through <see cref="DriveBackup"/>. The Drive path is never printed: its
/// folder name is an account address.
/// </summary>
/// <param name="git">Runs git in the vault's repository.</param>
/// <param name="host">Where the two vault copies are.</param>
/// <param name="clock">Stamps the branch name.</param>
/// <param name="output">Where the report goes.</param>
/// <param name="error">Where failures go.</param>
internal sealed class DriveBackupHandler(Git git, VaultHost host, TimeProvider clock, TextWriter output, TextWriter error)
    : ICliHandler<DriveBackupCommand>
{
    /// <summary>The prefix every backup branch shares.</summary>
    public const string BranchPrefix = "backup/drive-diff-";

    /// <summary>The <c>rig vault drive-backup</c> command.</summary>
    public Command Build() => DeclarativeCommand.Build<DriveBackupCommand>(new CliServices().Handle(this));

    /// <inheritdoc />
    public async Task<int> HandleAsync(DriveBackupCommand command, CliContext context)
    {
        var cancellationToken = context.CancellationToken;
        var drive = VaultPath.ResolveDrive(host.Environment, host.Home);
        if (!Directory.Exists(drive))
        {
            await error.WriteLineAsync($"No Drive copy of the vault found; set {VaultPath.DriveVariable}.").ConfigureAwait(false);
            return (int)ExitCode.Error;
        }

        var backup = new DriveBackup(git, VaultPath.Resolve(host.Environment, host.Home, host.PersonalDir), drive);
        try
        {
            var plan = await backup.PlanAsync(cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"{plan.Differ.Count} of {plan.Shared} shared note(s) on Drive differ from main ({plan.Base[..12]})").ConfigureAwait(false);
            foreach (var note in plan.Differ)
            {
                await output.WriteLineAsync($"  {note}").ConfigureAwait(false);
            }

            foreach (var note in plan.Unreadable)
            {
                await output.WriteLineAsync($"  unreadable, skipped: {note}").ConfigureAwait(false);
            }

            if (plan.Differ.Count == 0)
            {
                await output.WriteLineAsync("Nothing to back up.").ConfigureAwait(false);
                return (int)ExitCode.Clean;
            }

            if (!command.Apply)
            {
                await output.WriteLineAsync("Dry run: pass --apply to push the backup branch.").ConfigureAwait(false);
                return (int)ExitCode.Drift;
            }

            var branch = BranchPrefix + clock.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var pushed = await backup.PushAsync(plan, branch, $"backup: Drive copies of {plan.Differ.Count} note(s) that differ from main", cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"Pushed {pushed.Branch} ({pushed.Commit[..12]}). Never merge it; delete it once the reconcile is verified.").ConfigureAwait(false);
            return (int)ExitCode.Clean;
        }
        catch (DriveBackupException e)
        {
            await error.WriteLineAsync(e.Message).ConfigureAwait(false);
            return (int)ExitCode.Error;
        }
    }
}
