using Rig.Image.Pathways;

namespace Rig.Image.Synthesis;

/// <summary>Directional shading ramp for a mitred-bevel polygon.</summary>
/// <param name="Highlight">Brightest bevel facet facing directly into the key light.</param>
/// <param name="MidHighlight">Secondary lit bevel facet.</param>
/// <param name="Face">Flat top/front face colour.</param>
/// <param name="MidDark">Secondary shaded bevel facet.</param>
/// <param name="Dark">Deepest bevel shadow and base backing fill.</param>
/// <param name="Grain">Optional subtle geometric wood-grain inlay fill.</param>
public sealed record BevelPalette(
    string Highlight,
    string MidHighlight,
    string Face,
    string MidDark,
    string Dark,
    string? Grain = null);

/// <summary>
/// Exact parallel-offset 45-degree mitred-bevel polygon builder and half-plane clipper.
/// Guarantees uniform bevel widths around arbitrary convex or concave polygons with directional Lambertian lighting.
/// </summary>
public static class MitredBevel
{
    /// <summary>
    /// Computes the exact parallel inward offset polygon by shifting each edge along its inward normal
    /// and intersecting consecutive offset lines. Automatically normalizes winding to clockwise screen order.
    /// </summary>
    public static (IReadOnlyList<Point> Outer, IReadOnlyList<Point> Inner) OffsetInward(IReadOnlyList<Point> points, double inset)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count < 3)
        {
            throw new ArgumentException("a polygon must have at least 3 vertices", nameof(points));
        }

        var n = points.Count;
        var area = 0.0;
        for (var i = 0; i < n; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % n];
            area += (a.X * b.Y) - (b.X * a.Y);
        }

        var outer = new Point[n];
        for (var i = 0; i < n; i++)
        {
            outer[i] = area >= 0 ? points[i] : points[n - 1 - i];
        }

        var origins = new Point[n];
        var dirs = new Point[n];
        for (var i = 0; i < n; i++)
        {
            var a = outer[i];
            var b = outer[(i + 1) % n];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var len = Math.Sqrt((dx * dx) + (dy * dy));
            if (len < 1e-9)
            {
                len = 1.0;
            }

            var ux = dx / len;
            var uy = dy / len;
            // Inward normal for clockwise screen-space polygon is (-uy, ux).
            origins[i] = new Point(a.X - (uy * inset), a.Y + (ux * inset));
            dirs[i] = new Point(ux, uy);
        }

        var inner = new Point[n];
        for (var i = 0; i < n; i++)
        {
            var prev = (i - 1 + n) % n;
            var d1 = dirs[prev];
            var d2 = dirs[i];
            var det = (d1.X * d2.Y) - (d1.Y * d2.X);
            if (Math.Abs(det) < 1e-6)
            {
                inner[i] = origins[i];
            }
            else
            {
                var rx = origins[i].X - origins[prev].X;
                var ry = origins[i].Y - origins[prev].Y;
                var t = ((rx * d2.Y) - (ry * d2.X)) / det;
                inner[i] = new Point(origins[prev].X + (d1.X * t), origins[prev].Y + (d1.Y * t));
            }
        }

        return (outer, inner);
    }

    /// <summary>
    /// Appends a complete mitred-bevel polygon (shadow backing, Lambertian bevel trapezoids, flat face,
    /// and optional geometric wood-grain bands) to <paramref name="target"/>.
    /// </summary>
    public static void Append(
        ICollection<SvgPolygon> target,
        IReadOnlyList<Point> points,
        BevelPalette palette,
        double inset = 11.0,
        int grainStripes = 0,
        double monoOpacity = 0.85,
        double lightX = -0.70710678,
        double lightY = -0.70710678)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(palette);

        var (outer, inner) = OffsetInward(points, inset);
        var n = outer.Count;

        // Backing shadow polygon stops sub-pixel background bleed between bevel seams and doubles as monochrome silhouette.
        target.Add(new SvgPolygon(outer, palette.Dark, MonoOpacity: monoOpacity));

        for (var i = 0; i < n; i++)
        {
            var a = outer[i];
            var b = outer[(i + 1) % n];
            var ia = inner[i];
            var ib = inner[(i + 1) % n];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var len = Math.Sqrt((dx * dx) + (dy * dy));
            if (len < 1e-9)
            {
                len = 1.0;
            }

            // Outward normal for clockwise screen-space polygon is (dy/len, -dx/len).
            var ndl = ((dy / len) * lightX) + ((-dx / len) * lightY);
            var fill = ndl > 0.35
                ? palette.Highlight
                : ndl > -0.15
                    ? palette.MidHighlight
                    : ndl > -0.55
                        ? palette.MidDark
                        : palette.Dark;
            target.Add(new SvgPolygon([a, b, ib, ia], fill, MonoOpacity: null));
        }

        target.Add(new SvgPolygon(inner, palette.Face, MonoOpacity: null));

        if (grainStripes > 0 && inner.Count == 4 && palette.Grain is not null)
        {
            AppendGrainStripes(target, inner, palette.Grain, grainStripes);
        }
    }

    /// <summary>Clips a polygon against a horizontal line <c>y = yBound</c> using Sutherland-Hodgman clipping.</summary>
    public static IReadOnlyList<Point> ClipHorizontal(IReadOnlyList<Point> points, double yBound, bool keepAbove)
    {
        ArgumentNullException.ThrowIfNull(points);
        var result = new List<Point>(points.Count + 2);
        var n = points.Count;
        for (var i = 0; i < n; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % n];
            var inA = keepAbove ? a.Y <= yBound : a.Y >= yBound;
            var inB = keepAbove ? b.Y <= yBound : b.Y >= yBound;
            if (inA && inB)
            {
                result.Add(b);
            }
            else if (inA && !inB)
            {
                result.Add(IntersectY(a, b, yBound));
            }
            else if (!inA && inB)
            {
                result.Add(IntersectY(a, b, yBound));
                result.Add(b);
            }
        }

        return result;
    }

    private static void AppendGrainStripes(ICollection<SvgPolygon> target, IReadOnlyList<Point> inner, string grainColor, int grainStripes)
    {
        var d01 = Math.Sqrt(((inner[1].X - inner[0].X) * (inner[1].X - inner[0].X)) + ((inner[1].Y - inner[0].Y) * (inner[1].Y - inner[0].Y)));
        var d12 = Math.Sqrt(((inner[2].X - inner[1].X) * (inner[2].X - inner[1].X)) + ((inner[2].Y - inner[1].Y) * (inner[2].Y - inner[1].Y)));
        var (a0, a1, b1, b0) = d01 >= d12
            ? (inner[0], inner[1], inner[2], inner[3])
            : (inner[1], inner[2], inner[3], inner[0]);

        ReadOnlySpan<(double Start, double End)> bands = grainStripes == 1
            ? [(0.34, 0.56)]
            : [(0.22, 0.37), (0.60, 0.74)];

        foreach (var (t0, t1) in bands)
        {
            target.Add(new SvgPolygon(
                [Lerp(a0, b0, t0), Lerp(a1, b1, t0), Lerp(a1, b1, t1), Lerp(a0, b0, t1)],
                grainColor,
                MonoOpacity: null));
        }
    }

    private static Point Lerp(Point a, Point b, double t) => new(a.X + ((b.X - a.X) * t), a.Y + ((b.Y - a.Y) * t));

    private static Point IntersectY(Point a, Point b, double yBound)
    {
        var dy = b.Y - a.Y;
        var t = Math.Abs(dy) < 1e-9 ? 0.0 : (yBound - a.Y) / dy;
        return new Point(a.X + ((b.X - a.X) * t), yBound);
    }
}
