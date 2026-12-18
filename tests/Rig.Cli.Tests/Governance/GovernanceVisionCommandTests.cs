using System.CommandLine;
using System.Text.Json.Nodes;
using Rig.Cli.Governance;
using Rig.Core.Governance;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;

namespace Rig.Cli.Tests.Governance;

/// <summary>
/// <c>rig repo-governance vision-audit</c> end to end over checkouts in a temp folder.
/// </summary>
public sealed class GovernanceVisionCommandTests : IDisposable
{
    private const string VisionDoc = """
        # Vision

        > Demo is a focused tool for checking narrative alignment across repositories.

        """;

    private const string CleanReadme = """
        # Demo

        Demo is a focused tool for checking narrative alignment across repositories. [VISION.md](VISION.md) says what it is for.

        """;

    private const string CleanOverview = """
        # Overview

        Demo is a focused tool for checking narrative alignment across repositories. [Vision](../VISION.md) says what it is for.

        """;

    private readonly TempDir _root = new();
    private readonly FakeProc _proc = new();

    public void Dispose() => _root.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Checkout => Path.Join(_root.Path, "checkout");

    [Fact]
    public async Task A_clean_repo_gets_one_line_and_passes()
    {
        var repo = await RepoAsync("good", VisionDoc, CleanReadme, CleanOverview);

        var (code, output) = await RunAsync(repo);

        Assert.Equal((0, "✓ good: clean\n"), (code, output));
    }

    [Fact]
    public async Task Findings_render_as_a_table_and_fail()
    {
        var repo = await RepoAsync("bad", vision: null, readme: "# Bad\n\nNo vision file.\n");

        var (code, output) = await RunAsync(Path.GetDirectoryName(repo)!, "bad");

        Assert.Equal(1, code);
        var lines = output.Split('\n');
        Assert.Equal("bad — VISION.md audit", lines[0]);
        Assert.Matches(@"^Check\s+Severity\s+Where\s+Finding$", lines[1]);
        Assert.Contains("vision-missing", output, StringComparison.Ordinal);
        Assert.Contains("readme-vision-link", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Warnings_fail_only_under_strict()
    {
        var repo = await RepoAsync(
            "warned",
            VisionDoc,
            "# Demo\n\nDemo is a focused tool for checking narrative alignment across repositories.\n");

        var (lax, _) = await RunAsync(repo);
        var (strict, output) = await RunAsync(repo, "--strict");

        Assert.Equal((0, 1), (lax, strict));
        Assert.Contains("readme-vision-link", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_json_payload_emits_results_and_checks()
    {
        var repo = await RepoAsync("drifted", VisionDoc, "# Demo\n\nWrong opening paragraph. [VISION.md](VISION.md)\n");

        var (code, output) = await RunAsync(repo, "--json");

        Assert.Equal(1, code);
        var payload = Assert.IsType<JsonObject>(JsonNode.Parse(output));
        Assert.Equal(["results", "checks"], payload.Select(p => p.Key));
        Assert.Equal(VisionAudit.Checks, payload["checks"]!.AsArray().Select(n => (string)n!));
        var result = payload["results"]![0]!.AsObject();
        Assert.Equal("drifted", (string)result["repo"]!);
        var finding = result["findings"]![0]!.AsObject();
        Assert.Equal("readme-hook-drift", (string)finding["check"]!);
        Assert.Equal(3, (int)finding["line"]!);
    }

    [Fact]
    public async Task Missing_target_directory_exits_2()
    {
        var emptyPersonal = _root.Folder("personal");

        var (code, output) = await RunAsync(emptyPersonal, "--all");

        Assert.Equal(2, code);
        Assert.Contains("No target repositories found.", output, StringComparison.Ordinal);
    }

    private static async Task WriteAsync(string path, string text)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, text, Token);
    }

    private async Task<string> RepoAsync(string name, string? vision, string? readme, string? overview = null)
    {
        var repo = _root.Folder(Path.Join("personal", name));
        if (vision is not null)
        {
            await WriteAsync(Path.Join(repo, "VISION.md"), vision);
        }

        if (readme is not null)
        {
            await WriteAsync(Path.Join(repo, "README.md"), readme);
        }

        if (overview is not null)
        {
            await WriteAsync(Path.Join(repo, "docs/01-overview.md"), overview);
        }

        return repo;
    }

    private GovernanceHost Host(string cwd) => new(_root.Path, cwd, Checkout);

    private async Task<(int Code, string Out)> RunAsync(string cwd, params string[] args)
    {
        using var output = new StringWriter();
        var command = new GovernanceCommand(Host(cwd), _proc, TimeProvider.System, output);
        var code = await new RootCommand { command.Build() }.Parse(["repo-governance", "vision-audit", .. args])
            .InvokeAsync(new InvocationConfiguration { Output = output, Error = TextWriter.Null }, Token);
        return (code, output.ToString().ReplaceLineEndings("\n"));
    }
}
