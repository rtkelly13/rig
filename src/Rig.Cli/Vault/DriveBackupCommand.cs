using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Vault;

/// <summary>
/// <c>rig vault drive-backup</c>: before a reconcile writes to Drive, pushes the Drive copy of every note that differs
/// from <c>origin/main</c> to a <c>backup/drive-diff-&lt;stamp&gt;</c> branch, so a conflict resolved in git's favour
/// stays recoverable. Reports by default; <c>--apply</c> pushes.
/// </summary>
[CliCommand(Name = "drive-backup", Description = "Push the Drive copy of every note that differs from main to a backup branch, before a reconcile.")]
internal sealed class DriveBackupCommand(ICliHandler<DriveBackupCommand> handler)
{
    /// <summary>Commit and push the backup; without it, only report what differs.</summary>
    [CliOption(Name = "--apply", Description = "Commit and push the backup branch.")]
    public bool Apply { get; set; }

    /// <summary>The handler: the backup report, or the push.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
}
