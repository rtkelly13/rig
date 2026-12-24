using Rig.Image.Pathways;
using Rig.Image.Synthesis;

namespace Rig.Image.Tests;

/// <summary>Unit tests for deterministic vector synthesis, static SVG hygiene auditing, and multi-surface QA sheets.</summary>
public sealed class SynthesisTests
{
    [Fact]
    public void SvgCanvas_emits_byte_identical_four_cut_suite_with_tight_favicon_and_monochrome()
    {
        var grad = new SvgLinearGradient("g1", 100, 100, 900, 900, [new(0, "#ff9947", 0.9), new(100, "#520a12", 1.0)]);
        SvgPolygon[] polys =
        [
            new([new(200, 200), new(800, 200), new(800, 800), new(200, 800)], "url(#g1)", Opacity: 0.95, MonoOpacity: 0.75),
            new([new(300, 300), new(700, 300), new(500, 700)], "#ffffff", MonoOpacity: null, FaviconFill: "#ff0000"),
        ];

        var first = SvgCanvas.EmitSuite(polys, [grad]);
        var second = SvgCanvas.EmitSuite(polys, [grad]);

        Assert.Equal(first, second);
        Assert.Contains("fill=\"#101923\"", first.MasterSvg, StringComparison.Ordinal);
        Assert.DoesNotContain("fill=\"#101923\"", first.TransparentSvg, StringComparison.Ordinal);
        Assert.Contains("viewBox=\"0 0 32 32\"", first.FaviconSvg, StringComparison.Ordinal);
        Assert.Contains("id=\"fg1\"", first.FaviconSvg, StringComparison.Ordinal);
        Assert.Contains("fill=\"#ff0000\"", first.FaviconSvg, StringComparison.Ordinal);
        Assert.Contains("fill=\"currentColor\" opacity=\"0.75\"", first.MonochromeSvg, StringComparison.Ordinal);
        Assert.DoesNotContain("#ffffff", first.MonochromeSvg, StringComparison.Ordinal);
        Assert.Equal((0, 0, SvgCanvas.CanvasSize, SvgCanvas.CanvasSize), SvgCanvas.Bounds([]));
    }

    [Fact]
    public void SvgAudit_passes_clean_synthesized_cuts_and_catches_every_anti_pattern()
    {
        var suite = BrandPresets.BuildRtkellyLabsTrefoil();
        Assert.True(SvgAudit.Inspect(suite.MasterSvg, expectTransparent: false).Passed);
        Assert.True(SvgAudit.Inspect(suite.TransparentSvg, expectTransparent: true).Passed);
        Assert.True(SvgAudit.Inspect(suite.FaviconSvg, expectTransparent: true).Passed);
        Assert.True(SvgAudit.Inspect(suite.MonochromeSvg, expectTransparent: true).Passed);

        var masterAsTransparent = SvgAudit.Inspect(suite.MasterSvg, expectTransparent: true);
        Assert.Contains(masterAsTransparent.Issues, i => i.Code == "opaque-backdrop-in-transparent");

        var pctBackdrop = SvgAudit.Inspect("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 100 100\"><rect width=\"100%\" height=\"100%\" fill=\"#000\"/></svg>", expectTransparent: true);
        Assert.Contains(pctBackdrop.Issues, i => i.Code == "opaque-backdrop-in-transparent");

        var badXml = SvgAudit.Inspect("<svg><unclosed>");
        Assert.Contains(badXml.Issues, i => i.Code == "invalid-xml");

        var wrongRoot = SvgAudit.Inspect("<html/>");
        Assert.Contains(wrongRoot.Issues, i => i.Code == "missing-svg-root");

        var dirty = SvgAudit.Inspect(
            "<svg xmlns=\"http://www.w3.org/2000/svg\"><defs><filter><feGaussianBlur stdDeviation=\"4\"/></filter></defs><image href=\"data:image/png;base64,AAA\"/></svg>");
        Assert.False(dirty.Passed);
        Assert.Contains(dirty.Issues, i => i.Code == "missing-viewbox");
        Assert.Contains(dirty.Issues, i => i.Code == "embedded-raster");
        Assert.Contains(dirty.Issues, i => i.Code == "blur-filter");
        Assert.Contains(dirty.Issues, i => i.Code == "empty-svg");
    }

    [Fact]
    public void MitredBevel_normalizes_winding_offsets_inward_adds_grain_and_clips_horizontally()
    {
        // Counter-clockwise rectangle should normalize to CW and offset inward uniformly.
        Point[] ccwRect = [new(100, 100), new(100, 300), new(500, 300), new(500, 100)];
        var (outer, inner) = MitredBevel.OffsetInward(ccwRect, 10.0);
        Assert.Equal(4, outer.Count);
        Assert.Equal(4, inner.Count);
        Assert.All(inner, p =>
        {
            Assert.InRange(p.X, 109.9, 490.1);
            Assert.InRange(p.Y, 109.9, 290.1);
        });

        var palette = new BevelPalette("#fff", "#ccc", "#999", "#666", "#333", "#777");
        var shapes = new List<SvgPolygon>();
        MitredBevel.Append(shapes, ccwRect, palette, inset: 10.0, grainStripes: 2);
        // 1 base + 4 bevels + 1 face + 2 grain stripes = 8 polygons.
        Assert.Equal(8, shapes.Count);

        var singleGrain = new List<SvgPolygon>();
        MitredBevel.Append(singleGrain, [new(0, 0), new(40, 0), new(40, 200), new(0, 200)], palette, inset: 5.0, grainStripes: 1);
        Assert.Equal(7, singleGrain.Count);

        var above = MitredBevel.ClipHorizontal(ccwRect, 200.0, keepAbove: true);
        var below = MitredBevel.ClipHorizontal(ccwRect, 200.0, keepAbove: false);
        Assert.All(above, p => Assert.True(p.Y <= 200.001));
        Assert.All(below, p => Assert.True(p.Y >= 199.999));

        Assert.Throws<ArgumentException>(() => MitredBevel.OffsetInward([new(0, 0), new(1, 1)], 2.0));
    }

    [Fact]
    public void CubicLattice3D_rejects_self_intersections_and_non_orthogonal_edges_and_exports_manifold_obj()
    {
        // Non-orthogonal diagonal segment must throw.
        Assert.Throws<InvalidOperationException>(() => CubicLattice3D.FromClosedLoop([new(0, 0, 0), new(2, 2, 0), new(2, 0, 0), new(0, 0, 0)]));

        // Self-intersecting figure-8 loop must throw.
        Assert.Throws<InvalidOperationException>(() => CubicLattice3D.FromClosedLoop([
            new(0, 0, 0), new(4, 0, 0), new(4, 2, 0), new(2, 2, 0), new(2, -2, 0), new(0, -2, 0),
        ]));

        Assert.Throws<ArgumentException>(() => CubicLattice3D.FromClosedLoop([new(0, 0, 0), new(1, 0, 0)]));

        // Valid N=4, a=2, b=3 trefoil has 30 voxels and exports valid OBJ geometry.
        var trefoil = CubicLattice3D.CyclicTrefoil(4, 2, 3);
        Assert.Equal(30, trefoil.VoxelCount);
        Assert.True(trefoil.Contains(new VoxelCoord(0, 2, 3)));
        Assert.False(trefoil.Contains(new VoxelCoord(99, 99, 99)));

        var obj = trefoil.ExportObj();
        Assert.Contains("v ", obj, StringComparison.Ordinal);
        Assert.Contains("f ", obj, StringComparison.Ordinal);

        // Orthographic camera path also works cleanly.
        var ortho = new PerspectiveCamera(new Vec3(10, 10, 10), new Vec3(0, 0, 0), new Vec3(0, 0, 1), fovDegrees: 0.0);
        var suite = trefoil.RenderSuite(ortho, CubicPalette.BurntEmber);
        Assert.True(SvgAudit.Inspect(suite.TransparentSvg, expectTransparent: true).Passed);
    }

    [Fact]
    public void BrandPresets_builds_every_registered_preset_cleanly_and_rejects_unknown_names()
    {
        foreach (var name in BrandPresets.Names)
        {
            var suite = BrandPresets.Build(name);
            Assert.True(SvgAudit.Inspect(suite.MasterSvg).Passed, $"preset {name} master failed audit");
            Assert.True(SvgAudit.Inspect(suite.TransparentSvg, expectTransparent: true).Passed, $"preset {name} transparent failed audit");
            Assert.True(SvgAudit.Inspect(suite.FaviconSvg, expectTransparent: true).Passed, $"preset {name} favicon failed audit");
            Assert.True(SvgAudit.Inspect(suite.MonochromeSvg, expectTransparent: true).Passed, $"preset {name} monochrome failed audit");
        }

        Assert.NotNull(BrandPresets.Build("rtkelly-labs-trefoil").ObjMesh);
        Assert.Null(BrandPresets.Build("lake-parquet-pinwheel").ObjMesh);
        Assert.Throws<ArgumentException>(() => BrandPresets.Build("unknown-preset"));
    }

    [Fact]
    public async Task QaSheet_composites_multi_surface_grid_and_encodes_png()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"rig-qasheet-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var suite = BrandPresets.BuildLakeParquetPinwheel();
            var heroPath = Path.Combine(tempDir, "hero.svg");
            var favPath = Path.Combine(tempDir, "fav.svg");
            await File.WriteAllTextAsync(heroPath, suite.TransparentSvg, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(favPath, suite.FaviconSvg, TestContext.Current.CancellationToken);

            await using var renderer = new SvgSkiaRenderer();
            var sheet = await QaSheet.RenderAsync(
                renderer,
                [new QaSheetItem(heroPath, favPath), new QaSheetItem(heroPath)],
                TestContext.Current.CancellationToken);

            Assert.True(sheet.Width > 500);
            Assert.True(sheet.Height > 700);
            var png = RasterPipeline.EncodePng(sheet);
            Assert.Equal([137, 80, 78, 71], png[..4]);

            await Assert.ThrowsAsync<ArgumentException>(() => QaSheet.RenderAsync(renderer, [], TestContext.Current.CancellationToken));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("<rect width='100' height='100'/>", true)]
    [InlineData("<g fill='#fff'><rect width='100' height='100'/></g>", true)]
    [InlineData("<rect width='100' height='100' style='fill:#fff'/>", true)]
    [InlineData("<rect width='100' height='100' fill='#fff' opacity='0.5'/>", true)]
    [InlineData("<rect width='100' height='100' fill='none' style='fill:#fff'/>", true)]
    [InlineData("<rect width='100' height='100' fill='none'/>", false)]
    [InlineData("<g fill='none'><rect width='100' height='100'/></g>", false)]
    [InlineData("<rect width='100' height='100' fill='#000' opacity='0'/>", false)]
    [InlineData("<rect width='100' height='100' fill='#000' fill-opacity='0%'/>", false)]
    [InlineData("<g opacity='0'><rect width='100' height='100' fill='#000'/></g>", false)]
    [InlineData("<rect width='100' height='100' fill='#00000000'/>", false)]
    [InlineData("<rect x='100' width='100' height='100' fill='#000'/>", false)]
    [InlineData("<clipPath id='c'><rect width='100' height='100' fill='#000'/></clipPath>", false)]
    public void SvgAudit_flags_only_rects_that_paint_the_whole_canvas(string body, bool flagged)
    {
        var report = SvgAudit.Inspect($"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 100 100'>{body}</svg>", expectTransparent: true);

        Assert.Equal(flagged, report.Issues.Any(i => i.Code == "opaque-backdrop-in-transparent"));
    }

    [Fact]
    public void SvgAudit_measures_the_backdrop_from_the_viewBox_origin()
    {
        const string body = "<rect x='-50' y='-50' width='100' height='100'/>";

        Assert.False(SvgAudit.Inspect($"<svg xmlns='http://www.w3.org/2000/svg' viewBox='-50 -50 100 100'>{body}</svg>", expectTransparent: true).Passed);
        Assert.True(SvgAudit.Inspect($"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 100 100'>{body}</svg>", expectTransparent: true).Passed);
    }

    [Theory]
    [InlineData(4, 2, 3)]
    [InlineData(8, 3, 5)]
    public void CubicLattice3D_mesh_has_two_faces_per_edge_and_one_fan_per_vertex(int n, int a, int b)
    {
        var faces = CubicLattice3D.CyclicTrefoil(n, a, b).ExportObj().Split('\n')
            .Where(line => line.StartsWith("f ", StringComparison.Ordinal))
            .Select(line => line[2..].Split(' ').Select(i => int.Parse(i, System.Globalization.CultureInfo.InvariantCulture)).ToArray())
            .ToList();

        var edges = faces.SelectMany(f => Enumerable.Range(0, 4).Select(i => (Math.Min(f[i], f[(i + 1) % 4]), Math.Max(f[i], f[(i + 1) % 4]))));
        Assert.All(edges.GroupBy(e => e), e => Assert.Equal(2, e.Count()));

        foreach (var vertex in faces.SelectMany(f => f).Distinct())
        {
            // Each incident face joins the vertex's two neighbours in it; the links must close into a single ring.
            var links = faces.Where(f => f.Contains(vertex))
                .Select(f => (From: f[(Array.IndexOf(f, vertex) + 3) % 4], To: f[(Array.IndexOf(f, vertex) + 1) % 4]))
                .ToList();
            var ring = new HashSet<int> { links[0].From };
            while (links.Any(l => ring.Contains(l.From) != ring.Contains(l.To)))
            {
                ring.UnionWith(links.Where(l => ring.Contains(l.From) || ring.Contains(l.To)).SelectMany(l => new[] { l.From, l.To }));
            }

            Assert.All(links, l => Assert.Contains(l.From, ring));
        }
    }

    [Fact]
    public void CubicLattice3D_rejects_a_mesh_whose_voxels_touch_only_along_an_edge()
    {
        // The loop's two ends of the w=0 run pass diagonally at (1,1) and (2,2) without a shared face.
        var lattice = CubicLattice3D.FromClosedLoop([
            new(0, 1, 0), new(1, 1, 0), new(1, 1, 3), new(4, 1, 3), new(4, 1, 6), new(4, 5, 6), new(4, 5, 0), new(2, 5, 0), new(2, 2, 0), new(2, 2, -3), new(0, 2, -3), new(0, 1, -3),
        ]);

        Assert.Throws<InvalidOperationException>(() => lattice.ExportObj());
    }
}
