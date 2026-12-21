#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using Rig.Core.Workspace;

namespace Rig.Cli.Factory;

/// <summary>Where <c>rig factory</c> looks: this machine's workspace config and home.</summary>
/// <param name="ConfigPath"><c>$WORKSPACE_HOME/config.json</c>, else <c>~/.workspace/config.json</c>.</param>
/// <param name="Home">What a leading <c>~</c> in the key path stands for.</param>
internal sealed record FactoryHost(string ConfigPath, string Home);

/// <summary>
/// <c>rig factory</c>: the software factory's credentials on this machine. The private key stays a file named by
/// <c>tools.factory</c> in the workspace config. These commands never open it.
/// </summary>
internal sealed class FactoryCommand(FactoryHost host, TextWriter output)
{
    /// <summary>The <c>factory</c> group.</summary>
    public Command Build()
    {
        var doctor = new Command("doctor", "Whether this machine's factory GitHub App id and private key are ready. Never prints the key.");
        doctor.SetAction((_, cancellationToken) => DoctorAsync(cancellationToken));
        return new Command("factory", "The software factory's GitHub App key on this machine.") { doctor };
    }

    private async Task<int> DoctorAsync(CancellationToken cancellationToken)
    {
        var report = FactoryKey.Inspect(host.ConfigPath, host.Home, File.Exists, Mode);
        await output.WriteLineAsync(FactoryKey.Line(report), cancellationToken).ConfigureAwait(false);
        return FactoryKey.ExitCode(report.State);
    }

    // Unix permission bits, or null on a platform that has no mode. A mode with group or other bits is loose.
    private static int? Mode(string path) =>
        OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() ? (int)File.GetUnixFileMode(path) : null;
}
