using Rig.Image.Pathways;

namespace Rig.Image.Synthesis;

/// <summary>Built-in deterministic parametric brand mark presets built from <see cref="CubicLattice3D"/>, <see cref="MitredBevel"/>, and <see cref="SmoothRibbon"/>.</summary>
public static class BrandPresets
{
    private static readonly BevelPalette WoodOak = new("#fde0aa", "#f0b868", "#e29f4d", "#b86f28", "#854614", "#d48d3b");
    private static readonly BevelPalette WoodCedar = new("#f2b872", "#d9893d", "#c47129", "#964916", "#662c0b", "#b05e1e");
    private static readonly BevelPalette WoodWalnut = new("#d49054", "#b0642d", "#964c1f", "#6e3010", "#471c08", "#823d17");
    private static readonly BevelPalette LakeIce = new("#baf6ff", "#5cd6fa", "#22b3e6", "#0c70a8", "#0c3e78", "#1397cc");
    private static readonly BevelPalette LakeDeep = new("#7dd3fc", "#38bdf8", "#0284c7", "#1d4ed8", "#132863", "#0369a1");

    /// <summary>All registered preset names accepted by <see cref="Build(string)"/>.</summary>
    public static IReadOnlyList<string> Names { get; } =
    [
        "rtkelly-labs-trefoil",
        "lake-parquet-pinwheel",
        "smooth-trefoil-ember",
        "smooth-trefoil-jade",
    ];

    /// <summary>Synthesizes the full 4-cut vector suite (and optional <c>.obj</c> mesh) for <paramref name="presetName"/>.</summary>
    public static SvgSuite Build(string presetName)
    {
        ArgumentNullException.ThrowIfNull(presetName);
        return presetName.ToLowerInvariant() switch
        {
            "rtkelly-labs-trefoil" => BuildRtkellyLabsTrefoil(),
            "lake-parquet-pinwheel" => BuildLakeParquetPinwheel(),
            "smooth-trefoil-ember" => SmoothRibbon.BuildTrefoil(RibbonPalette.BurntEmber),
            "smooth-trefoil-jade" => SmoothRibbon.BuildTrefoil(RibbonPalette.ForestJade),
            _ => throw new ArgumentException($"expected a preset from {string.Join(", ", Names)}, found {presetName}", nameof(presetName)),
        };
    }

    /// <summary>
    /// Canonical <c>rtkelly-labs</c> mark: 30-voxel collision-free cubic trefoil (<c>N=4, a=2, b=3</c>) projected at
    /// 18-degree perspective in Forged Burnt Ember with 3-fold symmetric directional crossing shadows.
    /// </summary>
    public static SvgSuite BuildRtkellyLabsTrefoil()
    {
        var lattice = CubicLattice3D.CyclicTrefoil(n: 4, a: 2, b: 3);
        var camera = new PerspectiveCamera(new Vec3(11.0, 11.0, 11.0), new Vec3(0, 0, 0), new Vec3(0, 0, 1), fovDegrees: 18.0);
        var fundamentalShadows = new CrossingShadowSpec[]
        {
            new(
                new VoxelCoord(0, 2, 3),
                "+w",
                [new(0.42, 2.0, 4.0), new(1.0, 2.0, 4.0), new(1.0, 3.0, 4.0), new(0.42, 2.42, 4.0)],
                new(1.0, 2.5, 4.0),
                new(0.42, 2.5, 4.0),
                0.62),
            new(
                new VoxelCoord(2, 2, 3),
                "+v",
                [new(2.0, 3.0, 4.0), new(2.90, 3.0, 4.0), new(2.90, 3.0, 3.0), new(2.0, 3.0, 3.0)],
                new(2.0, 3.0, 3.5),
                new(2.90, 3.0, 3.5),
                0.64),
            new(
                new VoxelCoord(3, 2, 3),
                "+w",
                [new(3.0, 2.0, 4.0), new(3.68, 2.0, 4.0), new(3.68, 3.0, 4.0), new(3.0, 3.0, 4.0)],
                new(3.0, 2.5, 4.0),
                new(3.68, 2.5, 4.0),
                0.54),
        };

        var shadows = CubicLattice3D.ExpandCyclicShadows(fundamentalShadows);
        return lattice.RenderSuite(
            camera,
            CubicPalette.BurntEmber,
            shadows,
            targetSpan: 685.0,
            screenRotationDegrees: 44.0,
            opticalShiftY: 16.0);
    }

    /// <summary>
    /// Canonical unified <c>Lake.Parquet</c> mark (Family C): 6 bold 45-degree mitred-bevel interlocking pinwheel planks
    /// weaving warm Oak, Honey Cedar and Walnut directly with Glacial Lake-Blue planks.
    /// </summary>
    public static SvgSuite BuildLakeParquetPinwheel()
    {
        const double cx = 512.0;
        const double cy = 512.0;
        const double unit = 104.0;
        const double gap = 7.5;
        const double invSqrt2 = 0.7071067811865476;

        static Point Rot45(double u, double v) => new(cx + ((u - v) * invSqrt2), cy + ((u + v) * invSqrt2));

        var polygons = new List<SvgPolygon>(48);
        void AddPlank(double u0, double u1, double v0, double v1, BevelPalette pal, double monoOp)
        {
            Point[] pts =
            [
                Rot45((u0 * unit) + gap, (v0 * unit) + gap),
                Rot45((u1 * unit) - gap, (v0 * unit) + gap),
                Rot45((u1 * unit) - gap, (v1 * unit) - gap),
                Rot45((u0 * unit) + gap, (v1 * unit) - gap),
            ];
            MitredBevel.Append(polygons, pts, pal, inset: 11.5, grainStripes: 2, monoOpacity: monoOp);
        }

        AddPlank(-2.0, 1.0, -2.0, -1.0, WoodOak, 0.95);
        AddPlank(1.0, 2.0, -2.0, 1.0, WoodCedar, 0.82);
        AddPlank(-2.0, -1.0, -1.0, 2.0, LakeIce, 0.58);
        AddPlank(-1.0, 2.0, 1.0, 2.0, LakeDeep, 0.44);
        AddPlank(-1.0, 1.0, -1.0, 0.0, WoodWalnut, 0.72);
        AddPlank(-1.0, 1.0, 0.0, 1.0, LakeIce, 0.50);

        return SvgCanvas.EmitSuite(polygons);
    }
}
