using System.CommandLine;
using Rig.Cli.Bots;
using Rig.Core.Bots.Machines;
using Rig.Core.Tests;

namespace Rig.Cli.Tests.Bots;

/// <summary>Tests for <c>rig bots diagram [--check]</c>.</summary>
public sealed class BotsCommandTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string RepoMachinesDocPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Join(dir.FullName, "rig.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Join(dir.FullName, "docs", "factory", "machines.md");
    }

    private static async Task<(int Code, string Out, string Err)> RunAsync(string defaultDocPath, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var command = BotsHandler.Build(defaultDocPath, output, error);
        var code = await command.Parse(args).InvokeAsync(
            new InvocationConfiguration { Output = output, Error = error },
            TestContext.Current.CancellationToken);
        return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Bare_bots_group_reports_missing_subcommand_and_exits_2()
    {
        var (code, _, err) = await RunAsync(RepoMachinesDocPath());

        Assert.Equal(2, code);
        Assert.Contains("Required command was not provided.", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diagram_prints_the_generated_Mermaid_stateDiagram_v2()
    {
        var (code, stdout, stderr) = await RunAsync(RepoMachinesDocPath(), "diagram");

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, stderr);
        Assert.Equal(WorkMachineDiagram.Render() + "\n", stdout);
    }

    [Fact]
    public async Task Diagram_check_exits_0_when_docs_factory_machines_md_matches()
    {
        var (code, stdout, stderr) = await RunAsync(RepoMachinesDocPath(), "diagram", "--check");

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("matches", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diagram_check_exits_1_with_diff_when_document_drifts()
    {
        var driftedPath = Path.Join(_temp.Path, "machines.md");
        await File.WriteAllTextAsync(
            driftedPath,
            $"# Machine\n{WorkMachineDiagram.StartMarker}\n```mermaid\nstateDiagram-v2\n    [*] --> Queued : Stale\n```\n{WorkMachineDiagram.EndMarker}\n",
            TestContext.Current.CancellationToken);

        var (code, stdout, stderr) = await RunAsync(RepoMachinesDocPath(), "diagram", "--check", "--path", driftedPath);

        Assert.Equal(1, code);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("differs", stderr, StringComparison.Ordinal);
        Assert.Contains("-     [*] --> Queued : Stale", stderr, StringComparison.Ordinal);
        Assert.Contains("+     [*] --> Queued : Triggered", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diagram_check_exits_1_when_file_is_missing()
    {
        var missingPath = Path.Join(_temp.Path, "missing.md");

        var (code, _, stderr) = await RunAsync(RepoMachinesDocPath(), "diagram", "--check", "--path", missingPath);

        Assert.Equal(1, code);
        Assert.Contains("file not found", stderr, StringComparison.Ordinal);
    }
}
