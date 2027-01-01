using Rig.Image.Pathways;

namespace Rig.Image.Synthesis;

/// <summary>Continuous two-bevel gradient palette for a smooth self-crossing vector ribbon.</summary>
/// <param name="OuterStops">Gradient stops along the lit outer bevel.</param>
/// <param name="InnerStops">Gradient stops along the shaded inner bevel.</param>
/// <param name="ShadowColor">Contact shadow colour cast across under-crossings.</param>
public sealed record RibbonPalette(
    IReadOnlyList<SvgGradientStop> OuterStops,
    IReadOnlyList<SvgGradientStop> InnerStops,
    string ShadowColor)
{
    /// <summary>Forged Burnt Ember ribbon palette.</summary>
    public static RibbonPalette BurntEmber { get; } = new(
        OuterStops: [new(0, "#ff9d4a"), new(45, "#f55920"), new(100, "#c92918")],
        InnerStops: [new(0, "#d63518"), new(50, "#a81b18"), new(100, "#610c14")],
        ShadowColor: "#280408");

    /// <summary>Deep Forest Jade ribbon palette.</summary>
    public static RibbonPalette ForestJade { get; } = new(
        OuterStops: [new(0, "#6ee7b7"), new(45, "#10b981"), new(100, "#047857")],
        InnerStops: [new(0, "#059669"), new(50, "#065f46"), new(100, "#022c22")],
        ShadowColor: "#021a14");
}

/// <summary>
/// Builds continuous, zero-snap smooth-gradient vector ribbons from parametric self-crossing curves by numerically
/// solving exact over/under crossings, layering under-pass collars beneath over-bridges, and casting bidirectional
/// contact shadows strictly at crossings.
/// </summary>
public static class SmoothRibbon
{
    /// <summary>
    /// Synthesizes an upright 3-fold symmetric <c>(2, 3)</c> torus trefoil ribbon as 18 clean SVG paths
    /// with zero mid-bar colour breaks.
    /// </summary>
    public static SvgSuite BuildTrefoil(
        RibbonPalette palette,
        double majorRadius = 186.0,
        double minorRadius = 84.0,
        double halfWidth = 50.0,
        string backdrop = SvgCanvas.DefaultBackdrop)
    {
        ArgumentNullException.ThrowIfNull(palette);
        const double cx = 512.0;
        const double cy = 534.0;

        Point SamplePt(double t)
        {
            var r = majorRadius + (minorRadius * Math.Cos(3.0 * t));
            return new Point(cx + (r * Math.Sin(2.0 * t)), cy - (r * Math.Cos(2.0 * t)));
        }

        Point SampleNormal(double t)
        {
            const double dt = 1e-4;
            var a = SamplePt(t - dt);
            var b = SamplePt(t + dt);
            var tx = b.X - a.X;
            var ty = b.Y - a.Y;
            var len = Math.Sqrt((tx * tx) + (ty * ty));
            if (len < 1e-9)
            {
                len = 1.0;
            }

            return new Point(-ty / len, tx / len);
        }

        Point[] MakeStrip(double t0, double t1, double wA, double wB, int steps)
        {
            var pts = new Point[(steps + 1) * 2];
            for (var i = 0; i <= steps; i++)
            {
                var t = t0 + ((t1 - t0) * i / steps);
                var p = SamplePt(t);
                var n = SampleNormal(t);
                pts[i] = new Point(p.X + (n.X * wA), p.Y + (n.Y * wA));
                pts[pts.Length - 1 - i] = new Point(p.X + (n.X * wB), p.Y + (n.Y * wB));
            }

            return pts;
        }

        var underTs = SolveUnderCrossings(SamplePt);
        var gradients = new List<SvgLinearGradient>
        {
            new("r-outer", 200, 180, 820, 840, palette.OuterStops),
            new("r-inner", 200, 180, 820, 840, palette.InnerStops),
        };
        var polygons = new List<SvgPolygon>(18);

        var shId = 0;
        foreach (var tu in underTs)
        {
            polygons.Add(new SvgPolygon(MakeStrip(tu - 0.52, tu + 0.52, -halfWidth, 1.5, 44), "url(#r-outer)", MonoOpacity: 1.0));
            polygons.Add(new SvgPolygon(MakeStrip(tu - 0.52, tu + 0.52, -1.5, halfWidth, 44), "url(#r-inner)", MonoOpacity: 0.68));

            var center = SamplePt(tu);
            ReadOnlySpan<int> dirs = [-1, 1];
            foreach (var dir in dirs)
            {
                var pOut = SamplePt(tu + (dir * 0.44));
                var id = $"rsh-{++shId}";
                gradients.Add(new SvgLinearGradient(
                    id,
                    center.X,
                    center.Y,
                    pOut.X,
                    pOut.Y,
                    [
                        new SvgGradientStop(0, palette.ShadowColor, 0.76),
                        new SvgGradientStop(48, palette.ShadowColor, 0.34),
                        new SvgGradientStop(100, palette.ShadowColor, 0.0),
                    ]));

                var tA = dir < 0 ? tu - 0.46 : tu;
                var tB = dir < 0 ? tu : tu + 0.46;
                polygons.Add(new SvgPolygon(MakeStrip(tA, tB, -halfWidth, halfWidth, 18), $"url(#{id})", MonoOpacity: null));
            }
        }

        for (var k = 0; k < underTs.Count; k++)
        {
            var tA = underTs[k] + 0.40;
            var tB = (k < underTs.Count - 1 ? underTs[k + 1] : underTs[0] + (Math.PI * 2.0)) - 0.40;
            polygons.Add(new SvgPolygon(MakeStrip(tA, tB, -halfWidth, 1.5, 44), "url(#r-outer)", MonoOpacity: 1.0));
            polygons.Add(new SvgPolygon(MakeStrip(tA, tB, -1.5, halfWidth, 44), "url(#r-inner)", MonoOpacity: 0.68));
        }

        return SvgCanvas.EmitSuite(polygons, gradients, backdrop);
    }

    private static List<double> SolveUnderCrossings(Func<double, Point> samplePt)
    {
        const int n = 720;
        var pts = new (double T, Point P, double Z)[n];
        for (var i = 0; i < n; i++)
        {
            var t = (i / (double)n) * Math.PI * 2.0;
            pts[i] = (t, samplePt(t), -Math.Sin(3.0 * t));
        }

        var underTs = new List<double>(3);
        for (var i = 0; i < n; i++)
        {
            for (var j = i + 40; j < n; j++)
            {
                if (n - (j - i) < 40)
                {
                    continue;
                }

                var dx = pts[i].P.X - pts[j].P.X;
                var dy = pts[i].P.Y - pts[j].P.Y;
                var d = Math.Sqrt((dx * dx) + (dy * dy));
                if (d >= 4.0)
                {
                    continue;
                }

                var tUnder = pts[i].Z > pts[j].Z ? pts[j].T : pts[i].T;
                if (!underTs.Exists(existing => Math.Abs(existing - tUnder) < 0.25))
                {
                    underTs.Add(tUnder);
                }
            }
        }

        underTs.Sort();
        return underTs;
    }
}
