using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Status;

/// <summary>
/// <c>rig status</c> (and the <c>status</c> entry point): checks the repo is well managed — git state, and the C#
/// tests when asked. CI runs the C# analyzers and format checks. Exit codes: 0 every check passed, 1
/// something did not.
/// </summary>
[CliCommand(Name = "status", Description = "Check the repo is well-managed: git state, and the tests with --tests.")]
internal sealed class StatusCommand(ICliHandler<StatusCommand> handler)
{
    /// <summary>Also run the test suite.</summary>
    [CliOption(Name = "--tests", Aliases = ["-t"], Description = "Also run the C# test suite (dotnet test).")]
    public bool Tests { get; set; }

    /// <summary>The handler: the repo report.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
}
