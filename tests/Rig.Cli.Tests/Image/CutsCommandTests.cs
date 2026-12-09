using System.CommandLine;
using Rig.Cli.Image;
using Rig.Core.Tests;
using Rig.Image;

namespace Rig.Cli.Tests.Image;

/// <summary><c>rig image cuts</c> through its command line, with a scripted renderer standing in for Chromium.</summary>
public sealed class CutsCommandTests : IDisposable
{
    private const string Csv = "filename,cut_type,width,height,format,purpose,description\n"
        + "rtkelly-labs.svg,master_svg,1024,1024,svg,,\n"
        + "avatar-8.png,avatar,8,8,png,,\n"
        + "favicon.ico,favicon,48,48,ico,,\n";

    private readonly TempDir _temp = new();
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();
    private Func<string?, Task<ISvgRenderer>> _authoritative = _ => Task.FromResult<ISvgRenderer>(new Scripted());

    public void Dispose()
    {
        _out.Dispose();
        _err.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task The_declared_cuts_are_written_into_the_projects_cuts_folder()
    {
        var cuts = Project(Csv, favicon: true);

        var exit = await Run("image", "cuts", "--project", "labs");

        Assert.Equal(0, exit);
        Assert.Contains("Exported 3 rtkelly-labs cuts to", _out.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Join(cuts, "rtkelly-labs.svg")));
        Assert.True(File.Exists(Path.Join(cuts, "avatar-8.png")));
        Assert.True(File.Exists(Path.Join(cuts, "favicon.ico")));
    }

    [Fact]
    public async Task An_output_dir_receives_the_cuts_instead()
    {
        _ = Project(Csv, favicon: true);
        var output = Path.Join(_temp.Path, "elsewhere");

        var exit = await Run("image", "cuts", "-o", output);

        Assert.Equal(0, exit);
        Assert.Equal(3, Directory.GetFiles(output).Length);
    }

    [Theory]
    [InlineData(null, false, "expected production-cuts.csv at")]
    [InlineData("filename,cut_type,width,height,format\nx.gif,a,1,1,gif\n", false, "x.gif: expected format png, svg or ico, found 'gif'")]
    [InlineData(Csv, false, "favicon.ico: expected its source SVG at")]
    public async Task Unusable_inputs_exit_2_with_the_reason(string? csv, bool favicon, string message)
    {
        _ = Project(csv, favicon);

        var exit = await Run("image", "cuts");

        Assert.Equal(2, exit);
        Assert.Contains(message, _err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_project_or_missing_browser_exits_2()
    {
        Assert.Equal(2, await Run("image", "cuts", "--project", "nope"));
        Assert.Contains("expected one of parquet-source-generator, rtkelly-labs, found 'nope'", _err.ToString(), StringComparison.Ordinal);

        _ = Project(Csv, favicon: true);
        _authoritative = _ => throw new RendererUnavailableException("expected Chromium to start, it did not");
        Assert.Equal(2, await Run("image", "cuts"));
        Assert.Contains("expected Chromium to start", _err.ToString(), StringComparison.Ordinal);
    }

    private string Project(string? csv, bool favicon)
    {
        var folder = Path.Join(_temp.Path, "assets", "rtkelly-labs");
        var cuts = Path.Join(folder, "production-cuts");
        Directory.CreateDirectory(cuts);
        File.WriteAllText(Path.Join(folder, "rtkelly-labs.svg"), "<svg/>");
        if (favicon)
        {
            File.WriteAllText(Path.Join(folder, "favicon.svg"), "<svg/>");
        }

        if (csv is not null)
        {
            File.WriteAllText(Path.Join(cuts, "production-cuts.csv"), csv);
        }

        return cuts;
    }

    private Task<int> Run(params string[] args)
    {
        var host = new ImageHost(_temp.Path, Path.Join(_temp.Path, "scratch"), _authoritative, () => new Scripted());
        return ImageHandler.Build(host, _out, _err).Parse(args).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _err }, TestContext.Current.CancellationToken);
    }

    private sealed class Scripted : ISvgRenderer
    {
        public string Name => "Chromium";

        public Task<Raster> RenderAsync(string svgPath, int size, CancellationToken cancellationToken) =>
            Task.FromResult(new Raster(size, size, [.. Enumerable.Repeat((byte)200, size * size * 4)]));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
