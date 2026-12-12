using System.CommandLine;
using Rig.Cli.Image;
using Rig.Core.Tests;
using Rig.Image;

namespace Rig.Cli.Tests.Image;

/// <summary><c>rig image lineage</c> full CLI lifecycle tests.</summary>
public sealed class LineageCommandTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();

    public void Dispose()
    {
        _out.Dispose();
        _err.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task Lineage_cli_initializes_adds_decides_shows_exports_mermaid_and_renders_html()
    {
        var file = Path.Combine(_temp.Path, "lineage.json");
        var htmlFile = Path.Combine(_temp.Path, "lineage.html");
        var mmdFile = Path.Combine(_temp.Path, "lineage.mmd");

        Assert.Equal(0, await Run("image", "lineage", "init", "--file", file, "--project", "oxbow", "--goal", "Alluvial river meander"));
        Assert.Equal(0, await Run("image", "lineage", "add", "--file", file, "--id", "v1", "--label", "Diffusion Attempt", "--generator", "diffusion", "--status", "discarded", "--reason", "Rivers do not flow like that", "--param", "model=nano-banana"));
        Assert.Equal(0, await Run("image", "lineage", "add", "--file", file, "--id", "v2", "--label", "Parametric Meander", "--generator", "parametric", "--parent", "v1", "--action", "pivot", "--delta", "Switch to pure cubic Bezier", "--score", "paths=6"));
        Assert.Equal(0, await Run("image", "lineage", "decide", "--file", file, "--id", "v2", "--status", "promoted", "--reason", "Clean variable-width S-curve", "--score", "reward=0.95"));
        Assert.Equal(0, await Run("image", "lineage", "show", "--file", file));
        Assert.Contains("Discarded dead-end memory (1)", _out.ToString(), StringComparison.Ordinal);

        Assert.Equal(0, await Run("image", "lineage", "show", "--file", file, "--node", "v2"));
        Assert.Contains("Ancestor trajectory to 'v2'", _out.ToString(), StringComparison.Ordinal);

        Assert.Equal(0, await Run("image", "lineage", "mermaid", "--file", file, "--out", mmdFile));
        Assert.Contains("flowchart LR", await File.ReadAllTextAsync(mmdFile, TestContext.Current.CancellationToken), StringComparison.Ordinal);

        Assert.Equal(0, await Run("image", "lineage", "render", "--file", file, "--out", htmlFile));
        Assert.Contains("oxbow — Image Lineage Graph", await File.ReadAllTextAsync(htmlFile, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lineage_cli_rejects_missing_subcommand_missing_files_and_bad_scores()
    {
        Assert.NotEqual(0, await Run("image", "lineage"));

        var missing = Path.Combine(_temp.Path, "missing.json");
        Assert.Equal(2, await Run("image", "lineage", "show", "--file", missing));
        Assert.Equal(2, await Run("image", "lineage", "render", "--file", missing));
        Assert.Equal(2, await Run("image", "lineage", "mermaid", "--file", missing));

        var file = Path.Combine(_temp.Path, "bad.json");
        Assert.Equal(0, await Run("image", "lineage", "init", "--file", file, "--project", "demo"));
        Assert.Equal(2, await Run("image", "lineage", "add", "--file", file, "--id", "a", "--label", "A", "--score", "not-a-kv"));
        Assert.Equal(2, await Run("image", "lineage", "add", "--file", file, "--id", "a", "--label", "A", "--status", "invalid-status"));
    }

    private Task<int> Run(params string[] args)
    {
        var host = new ImageHost(
            _temp.Path,
            _temp.Path,
            _ => Task.FromResult<ISvgRenderer>(new SvgSkiaRenderer()),
            () => new SvgSkiaRenderer());
        return ImageHandler.Build(host, _out, _err).Parse(args).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _err }, TestContext.Current.CancellationToken);
    }
}
