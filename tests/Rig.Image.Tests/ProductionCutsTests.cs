namespace Rig.Image.Tests;

public sealed class ProductionCutsTests : IDisposable
{
    private const string Header = "filename,cut_type,width,height,format,purpose,description";
    private readonly string _temp = Path.Combine(Path.GetTempPath(), $"cuts-{Guid.NewGuid():N}");

    public ProductionCutsTests() => Directory.CreateDirectory(_temp);

    public static TheoryData<string> Projects() => new("rtkelly-labs", "parquet-source-generator");

    [Theory]
    [MemberData(nameof(Projects))]
    public void Every_committed_row_names_a_committed_cut_of_its_declared_size(string project)
    {
        var cuts = Path.Combine(OracleFixture.RepoRoot, "assets", project, "production-cuts");
        var csv = Path.Combine(cuts, ProductionCuts.CsvName);
        var specs = ProductionCuts.Read(csv, File.ReadAllText(csv));

        Assert.Equal(12, specs.Count);
        Assert.All(specs, spec => Assert.True(File.Exists(Path.Combine(cuts, spec.FileName)), $"{project}: {spec.FileName} is declared but not committed"));
        Assert.All(specs.Where(s => s.Format == CutFormat.Png), spec =>
        {
            var raster = RasterPipeline.Decode(File.ReadAllBytes(Path.Combine(cuts, spec.FileName)));
            Assert.Equal((spec.Size, spec.Size), (raster.Width, raster.Height));
        });
        Assert.All(specs.Where(s => s.Format == CutFormat.Ico), spec =>
            Assert.Equal(IcoFile.Sizes.Where(size => size <= spec.Size).Order(), IcoFile.Read(File.ReadAllBytes(Path.Combine(cuts, spec.FileName))).Select(e => e.Size).Order()));
    }

    [Theory]
    [MemberData(nameof(Projects))]
    public void Every_file_in_the_cuts_folder_is_declared(string project)
    {
        var cuts = Path.Combine(OracleFixture.RepoRoot, "assets", project, "production-cuts");
        var csv = Path.Combine(cuts, ProductionCuts.CsvName);
        var declared = ProductionCuts.Read(csv, File.ReadAllText(csv)).Select(spec => spec.FileName).Append(ProductionCuts.CsvName);

        Assert.Empty(Directory.EnumerateFiles(cuts).Select(Path.GetFileName).Except(declared, StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Projects))]
    public void The_favicon_source_beside_the_master_is_the_committed_favicon_cut(string project)
    {
        var folder = Path.Combine(OracleFixture.RepoRoot, "assets", project);
        Assert.Equal(File.ReadAllBytes(Path.Combine(folder, "favicon.svg")), File.ReadAllBytes(Path.Combine(folder, "production-cuts", "favicon.svg")));
    }

    [Fact]
    public async Task Rows_render_from_their_source_in_csv_order()
    {
        var master = Write("master.svg", "<svg id='master'/>");
        var favicon = Write("favicon.svg", "<svg id='favicon'/>");
        var specs = ProductionCuts.Read("test.csv", string.Join('\n', Header,
            "logo-64.png,master_png,64,64,png,,",
            "logo.svg,master_svg,1024,1024,svg,,",
            "favicon.svg,favicon_svg,32,32,svg,,",
            "favicon-16.png,favicon,16,16,png,,",
            "favicon.ico,favicon,48,48,ico,,"));
        await using var renderer = new SolidRenderer();
        var output = Path.Combine(_temp, "out");

        var written = await ProductionCuts.ExportAsync(specs, output, master, favicon, renderer, TestContext.Current.CancellationToken);

        Assert.Equal(specs.Select(s => Path.Combine(output, s.FileName)), written);
        Assert.Equal([("master.svg", 64), ("favicon.svg", 16), ("favicon.svg", 48)], renderer.Calls);
        var token = TestContext.Current.CancellationToken;
        Assert.Equal("<svg id='master'/>", await File.ReadAllTextAsync(Path.Combine(output, "logo.svg"), token));
        Assert.Equal("<svg id='favicon'/>", await File.ReadAllTextAsync(Path.Combine(output, "favicon.svg"), token));
        Assert.Equal(64, RasterPipeline.Decode(await File.ReadAllBytesAsync(Path.Combine(output, "logo-64.png"), token)).Width);
        Assert.Equal([48, 32, 16], IcoFile.Read(await File.ReadAllBytesAsync(Path.Combine(output, "favicon.ico"), token)).Select(e => e.Size));
    }

    [Fact]
    public async Task An_svg_row_whose_source_is_its_target_is_left_alone_and_a_missing_source_is_refused()
    {
        var token = TestContext.Current.CancellationToken;
        var master = Write("logo.svg", "<svg/>");
        var specs = ProductionCuts.Read("test.csv", $"{Header}\nlogo.svg,master_svg,1024,1024,svg,,");
        await using var renderer = new SolidRenderer();

        Assert.Equal([master], await ProductionCuts.ExportAsync(specs, _temp, master, Path.Combine(_temp, "none.svg"), renderer, token));
        Assert.Equal("<svg/>", await File.ReadAllTextAsync(master, token));

        var favicons = ProductionCuts.Read("test.csv", $"{Header}\nfavicon-16.png,favicon,16,16,png,,");
        var missing = await Assert.ThrowsAsync<FileNotFoundException>(() => ProductionCuts.ExportAsync(favicons, _temp, master, Path.Combine(_temp, "none.svg"), renderer, token));
        Assert.Contains("favicon-16.png: expected its source SVG", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Quoted_fields_blank_rows_and_unnamed_rows_are_read_as_csv()
    {
        var specs = ProductionCuts.Read("test.csv", $"{Header}\r\n\"a,b.png\",avatar,8,8,PNG,\"Say \"\"hi\"\"\",x\r\n\r\n ,avatar,8,8,png,,\r\n");

        Assert.Equal([new CutSpec("a,b.png", "avatar", 8, CutFormat.Png)], specs);
        Assert.False(specs[0].FromFavicon);
    }

    [Theory]
    [InlineData("filename,cut_type,width,height\nx.png,a,1,1", "test.csv:1: expected columns filename, cut_type, width, height, format, missing format")]
    [InlineData(Header + "\nx.gif,a,1,1,gif,,", "test.csv:2: x.gif: expected format png, svg or ico, found 'gif'")]
    [InlineData(Header + "\nx.png,a,2,1,png,,", "test.csv:2: x.png: expected a square png cut, found 2x1")]
    [InlineData(Header + "\nx.png,a,-2,-2,png,,", "test.csv:2: x.png: expected width as a positive whole number, found '-2'")]
    [InlineData(Header + "\nx.png,a,2", "test.csv:2: expected a format field (column 5), found 3 fields")]
    public void Malformed_rows_name_the_file_line_and_what_was_found(string text, string message) =>
        Assert.Equal(message, Assert.Throws<FormatException>(() => ProductionCuts.Read("test.csv", text)).Message);

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_temp, name);
        File.WriteAllText(path, text);
        return path;
    }

    private sealed class SolidRenderer : ISvgRenderer
    {
        public List<(string Svg, int Size)> Calls { get; } = [];

        public string Name => "solid";

        public Task<Raster> RenderAsync(string svgPath, int size, CancellationToken cancellationToken)
        {
            Calls.Add((Path.GetFileName(svgPath), size));
            return Task.FromResult(new Raster(size, size, [.. Enumerable.Repeat((byte)200, size * size * 4)]));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
