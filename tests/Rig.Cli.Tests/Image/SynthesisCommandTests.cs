using System.CommandLine;
using Rig.Cli.Image;
using Rig.Core.Tests;
using Rig.Image;
using Rig.Image.Synthesis;

namespace Rig.Cli.Tests.Image;

/// <summary><c>rig image synth</c> and <c>rig image qa-sheet</c> through their command lines.</summary>
public sealed class SynthesisCommandTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();
    private Func<string?, Task<ISvgRenderer>> _authoritative = _ => Task.FromResult<ISvgRenderer>(new ScriptedRenderer("Chromium"));
    private Func<ISvgRenderer> _fast = () => new ScriptedRenderer("Svg.Skia");

    public void Dispose()
    {
        _out.Dispose();
        _err.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task Synth_list_prints_all_registered_presets()
    {
        var exit = await Run("image", "synth", "--list");

        Assert.Equal(0, exit);
        var text = _out.ToString();
        Assert.Contains("rtkelly-labs-trefoil", text, StringComparison.Ordinal);
        Assert.Contains("lake-parquet-pinwheel", text, StringComparison.Ordinal);
        Assert.Contains("smooth-trefoil-ember", text, StringComparison.Ordinal);
        Assert.Equal(string.Empty, _err.ToString());
    }

    [Fact]
    public async Task Synth_writes_all_four_cuts_obj_mesh_and_qa_sheet_without_touching_assets()
    {
        var outDir = Path.Combine(_temp.Path, "synth-out");

        var exit = await Run("image", "synth", "--preset", "rtkelly-labs-trefoil", "--out-dir", outDir, "--qa-sheet");

        Assert.Equal(0, exit);
        Assert.True(File.Exists(Path.Combine(outDir, "rtkelly-labs-trefoil-master.svg")));
        Assert.True(File.Exists(Path.Combine(outDir, "rtkelly-labs-trefoil-transparent.svg")));
        Assert.True(File.Exists(Path.Combine(outDir, "rtkelly-labs-trefoil-favicon.svg")));
        Assert.True(File.Exists(Path.Combine(outDir, "rtkelly-labs-trefoil-monochrome.svg")));
        Assert.True(File.Exists(Path.Combine(outDir, "rtkelly-labs-trefoil.obj")));
        Assert.True(File.Exists(Path.Combine(outDir, "rtkelly-labs-trefoil-qa-sheet.png")));
        Assert.Contains("Nothing was promoted into assets/", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Synth_rejects_missing_or_unknown_preset()
    {
        Assert.Equal(2, await Run("image", "synth"));
        Assert.Contains("expected --preset", _err.ToString(), StringComparison.Ordinal);

        Assert.Equal(2, await Run("image", "synth", "--preset", "nope"));
        Assert.Contains("found nope", _err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task QaSheet_audits_svgs_writes_png_and_enforces_strict_mode()
    {
        var suite = BrandPresets.BuildLakeParquetPinwheel();
        var transPath = Path.Combine(_temp.Path, "mark-transparent.svg");
        var masterPath = Path.Combine(_temp.Path, "mark-master.svg");
        var favPath = Path.Combine(_temp.Path, "mark-favicon.svg");
        await File.WriteAllTextAsync(transPath, suite.TransparentSvg, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(masterPath, suite.MasterSvg, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(favPath, suite.FaviconSvg, TestContext.Current.CancellationToken);

        var okOut = Path.Combine(_temp.Path, "ok.png");
        var exitOk = await Run("image", "qa-sheet", "--svg", transPath, "--favicon", favPath, "--out", okOut, "--expect-transparent", "--strict");
        Assert.Equal(0, exitOk);
        Assert.True(File.Exists(okOut));
        Assert.Contains("status=pass", _out.ToString(), StringComparison.Ordinal);

        var strictOut = Path.Combine(_temp.Path, "strict.png");
        var exitDrift = await Run("image", "qa-sheet", "--svg", masterPath, "--out", strictOut, "--expect-transparent", "--strict");
        Assert.Equal(1, exitDrift);
        Assert.Contains("opaque-backdrop-in-transparent", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task QaSheet_handles_bad_arguments_and_authoritative_renderer_errors()
    {
        var a = Path.Combine(_temp.Path, "a.svg");
        var b = Path.Combine(_temp.Path, "b.svg");
        await File.WriteAllTextAsync(a, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><rect width=\"5\" height=\"5\" fill=\"#fff\"/></svg>", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(b, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><rect width=\"5\" height=\"5\" fill=\"#fff\"/></svg>", TestContext.Current.CancellationToken);

        Assert.Equal(2, await Run("image", "qa-sheet", "--svg", $"{a},{b}", "--favicon", a));
        Assert.Contains("--favicon can only be paired with a single --svg", _err.ToString(), StringComparison.Ordinal);

        Assert.Equal(2, await Run("image", "qa-sheet", "--svg", Path.Combine(_temp.Path, "missing.svg")));
        Assert.Contains("expected an SVG file", _err.ToString(), StringComparison.Ordinal);

        _authoritative = _ => throw new RendererUnavailableException("no chromium");
        Assert.Equal(2, await Run("image", "qa-sheet", "--svg", a, "--authoritative"));
        Assert.Contains("Error: no chromium", _err.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("assets")]
    [InlineData("assets/test-synth")]
    [InlineData("tools/image-drift/src/image_drift/builder_assets/x")]
    public async Task Synth_refuses_to_write_into_the_brand_asset_trees(string relative)
    {
        var outDir = Path.Combine(_temp.Path, relative);

        Assert.Equal(2, await Run("image", "synth", "--preset", "lake-parquet-pinwheel", "--out-dir", outDir));

        Assert.Contains("only through promotion", _err.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(outDir));
    }

    [Fact]
    public async Task QaSheet_audits_a_separate_favicon_under_strict_mode()
    {
        var suite = BrandPresets.BuildLakeParquetPinwheel();
        var mark = Path.Combine(_temp.Path, "mark.svg");
        var favicon = Path.Combine(_temp.Path, "favicon.svg");
        await File.WriteAllTextAsync(mark, suite.TransparentSvg, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(favicon, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 32 32\"><rect width=\"32\" height=\"32\" fill=\"#fff\"/></svg>", TestContext.Current.CancellationToken);

        var exit = await Run("image", "qa-sheet", "--svg", mark, "--favicon", favicon, "--out", Path.Combine(_temp.Path, "qa.png"), "--expect-transparent", "--strict");

        Assert.Equal(1, exit);
        Assert.Contains("SVG_AUDIT: favicon.svg", _out.ToString(), StringComparison.Ordinal);
    }

    private Task<int> Run(params string[] args)
    {
        var host = new ImageHost(_temp.Path, _temp.Path, _authoritative, _fast);
        return ImageHandler.Build(host, _out, _err).Parse(args).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _err }, TestContext.Current.CancellationToken);
    }

    private sealed class ScriptedRenderer(string name) : ISvgRenderer
    {
        public string Name => name;

        public Task<Raster> RenderAsync(string svgPath, int size, CancellationToken cancellationToken)
        {
            var pixels = new byte[size * size * 4];
            Array.Fill(pixels, (byte)180);
            return Task.FromResult(new Raster(size, size, pixels));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
