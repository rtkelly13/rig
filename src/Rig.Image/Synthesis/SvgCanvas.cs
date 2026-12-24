using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Rig.Image.Pathways;

namespace Rig.Image.Synthesis;

/// <summary>A stop inside an SVG <c>&lt;linearGradient&gt;</c>.</summary>
/// <param name="OffsetPct">Stop offset in percent (<c>0</c> to <c>100</c>).</param>
/// <param name="Color">Hex colour such as <c>#ff9947</c>.</param>
/// <param name="Opacity">Optional stop opacity (<c>0</c> to <c>1</c>); omitted when <c>1</c>.</param>
public sealed record SvgGradientStop(double OffsetPct, string Color, double Opacity = 1.0);

/// <summary>A <c>userSpaceOnUse</c> SVG linear gradient definition.</summary>
/// <param name="Id">Gradient identifier referenced via <c>url(#id)</c>.</param>
/// <param name="X1">Start X coordinate in user space.</param>
/// <param name="Y1">Start Y coordinate in user space.</param>
/// <param name="X2">End X coordinate in user space.</param>
/// <param name="Y2">End Y coordinate in user space.</param>
/// <param name="Stops">Ordered colour stops.</param>
public sealed record SvgLinearGradient(
    string Id,
    double X1,
    double Y1,
    double X2,
    double Y2,
    IReadOnlyList<SvgGradientStop> Stops);

/// <summary>A closed polygon emitted as an SVG <c>&lt;path&gt;</c>.</summary>
/// <param name="Points">Polygon vertices in canvas coordinates.</param>
/// <param name="Fill">Fill colour or <c>url(#gradient)</c>.</param>
/// <param name="Opacity">Element opacity (<c>0</c> to <c>1</c>); omitted when <c>1</c>.</param>
/// <param name="MonoOpacity">Optional monochrome stamp opacity; <see langword="null"/> omits the shape from monochrome cuts.</param>
/// <param name="FaviconFill">Optional flat high-contrast fill override for the 32x32 optical favicon cut.</param>
public sealed record SvgPolygon(
    IReadOnlyList<Point> Points,
    string Fill,
    double Opacity = 1.0,
    double? MonoOpacity = 1.0,
    string? FaviconFill = null);

/// <summary>All four canonical vector cuts derived from one deterministic geometry source.</summary>
/// <param name="MasterSvg">1024x1024 master SVG on the brand dark backdrop.</param>
/// <param name="TransparentSvg">1024x1024 dual-mode transparent SVG with no background rectangle.</param>
/// <param name="FaviconSvg">Tightly cropped 32x32 optical favicon SVG.</param>
/// <param name="MonochromeSvg">1024x1024 single-ink <c>currentColor</c> stamp SVG.</param>
/// <param name="ObjMesh">Optional manifold 3D <c>.obj</c> mesh for 3D-projected marks.</param>
public sealed record SvgSuite(
    string MasterSvg,
    string TransparentSvg,
    string FaviconSvg,
    string MonochromeSvg,
    string? ObjMesh = null);

/// <summary>
/// Emits deterministic, invariant-safe SVG cuts (master, transparent, tight 32x32 optical favicon and monochrome stamp)
/// from a shared polygon and gradient description.
/// </summary>
public static class SvgCanvas
{
    /// <summary>Canonical master canvas size in user units.</summary>
    public const int CanvasSize = 1024;

    /// <summary>Default dark estate backdrop colour.</summary>
    public const string DefaultBackdrop = "#101923";

    /// <summary>Formats a closed polygon as an SVG <c>M ... L ... Z</c> path string.</summary>
    public static string PolygonPath(IReadOnlyList<Point> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var sb = new StringBuilder(points.Count * 16);
        for (var i = 0; i < points.Count; i++)
        {
            sb.Append(i == 0 ? "M " : " L ");
            sb.Append(FormatCoord(points[i].X));
            sb.Append(' ');
            sb.Append(FormatCoord(points[i].Y));
        }

        sb.Append(" Z");
        return sb.ToString();
    }

    /// <summary>Computes the tight axis-aligned bounding box over all polygons.</summary>
    public static (double MinX, double MinY, double MaxX, double MaxY) Bounds(IReadOnlyList<SvgPolygon> polygons)
    {
        ArgumentNullException.ThrowIfNull(polygons);
        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;
        foreach (var poly in polygons)
        {
            foreach (var p in poly.Points)
            {
                if (p.X < minX)
                {
                    minX = p.X;
                }

                if (p.Y < minY)
                {
                    minY = p.Y;
                }

                if (p.X > maxX)
                {
                    maxX = p.X;
                }

                if (p.Y > maxY)
                {
                    maxY = p.Y;
                }
            }
        }

        if (double.IsInfinity(minX))
        {
            return (0, 0, CanvasSize, CanvasSize);
        }

        return (minX, minY, maxX, maxY);
    }

    /// <summary>
    /// Emits all four canonical vector cuts from one shared polygon list, with automatic tight cropping for the
    /// 32x32 optical favicon and automatic <c>currentColor</c> monochrome extraction.
    /// </summary>
    public static SvgSuite EmitSuite(
        IReadOnlyList<SvgPolygon> polygons,
        IReadOnlyList<SvgLinearGradient>? gradients = null,
        string backdrop = DefaultBackdrop,
        double faviconPaddingFactor = 1.12,
        string? objMesh = null,
        IReadOnlyList<SvgPolygon>? monochromePolygons = null)
    {
        ArgumentNullException.ThrowIfNull(polygons);
        var gradList = gradients ?? [];

        var master = EmitDocument(polygons, gradList, backdrop);
        var transparent = EmitDocument(polygons, gradList, backdrop: null);
        var favicon = EmitFavicon(polygons, gradList, faviconPaddingFactor);
        var mono = EmitMonochrome(monochromePolygons ?? polygons);

        return new SvgSuite(master, transparent, favicon, mono, objMesh);
    }

    private static string EmitDocument(IReadOnlyList<SvgPolygon> polygons, IReadOnlyList<SvgLinearGradient> gradients, string? backdrop)
    {
        var sb = new StringBuilder(4096);
        sb.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{CanvasSize}\" height=\"{CanvasSize}\" viewBox=\"0 0 {CanvasSize} {CanvasSize}\">\n");
        if (gradients.Count > 0)
        {
            sb.Append("  <defs>\n");
            foreach (var g in gradients)
            {
                AppendGradient(sb, g, g.Id, 1.0, 0.0, 0.0);
            }

            sb.Append("  </defs>\n");
        }

        if (backdrop is not null)
        {
            sb.Append(CultureInfo.InvariantCulture, $"  <rect width=\"{CanvasSize}\" height=\"{CanvasSize}\" fill=\"{backdrop}\"/>\n");
        }

        foreach (var poly in polygons)
        {
            sb.Append("  <path d=\"");
            sb.Append(PolygonPath(poly.Points));
            sb.Append("\" fill=\"");
            sb.Append(poly.Fill);
            sb.Append('"');
            if (Math.Abs(poly.Opacity - 1.0) > 1e-4)
            {
                sb.Append(CultureInfo.InvariantCulture, $" opacity=\"{poly.Opacity:0.###}\"");
            }

            sb.Append("/>\n");
        }

        sb.Append("</svg>\n");
        return sb.ToString();
    }

    private static string EmitFavicon(IReadOnlyList<SvgPolygon> polygons, IReadOnlyList<SvgLinearGradient> gradients, double paddingFactor)
    {
        var (minX, minY, maxX, maxY) = Bounds(polygons);
        var span = Math.Max(maxX - minX, maxY - minY);
        if (span < 1e-6)
        {
            span = CanvasSize;
        }

        var side = span * paddingFactor;
        var vx = ((minX + maxX) / 2.0) - (side / 2.0);
        var vy = ((minY + maxY) / 2.0) - (side / 2.0);
        var scale = 32.0 / side;

        var usedGradIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var poly in polygons)
        {
            var fill = poly.FaviconFill ?? poly.Fill;
            if (fill.Length > 6 && fill.StartsWith("url(#", StringComparison.Ordinal) && fill[^1] == ')')
            {
                usedGradIds.Add(fill[5..^1]);
            }
        }

        var sb = new StringBuilder(2048);
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 32 32\">\n");
        if (usedGradIds.Count > 0)
        {
            sb.Append("  <defs>\n");
            foreach (var g in gradients)
            {
                if (usedGradIds.Contains(g.Id))
                {
                    AppendGradient(sb, g, "f" + g.Id, scale, vx, vy);
                }
            }

            sb.Append("  </defs>\n");
        }

        foreach (var poly in polygons)
        {
            var pts = new Point[poly.Points.Count];
            for (var i = 0; i < poly.Points.Count; i++)
            {
                pts[i] = new Point((poly.Points[i].X - vx) * scale, (poly.Points[i].Y - vy) * scale);
            }

            var fill = poly.FaviconFill ?? poly.Fill;
            if (fill.Length > 6 && fill.StartsWith("url(#", StringComparison.Ordinal) && fill[^1] == ')')
            {
                fill = $"url(#f{fill[5..^1]})";
            }

            sb.Append("  <path d=\"");
            sb.Append(PolygonPath(pts));
            sb.Append("\" fill=\"");
            sb.Append(fill);
            sb.Append('"');
            if (Math.Abs(poly.Opacity - 1.0) > 1e-4)
            {
                sb.Append(CultureInfo.InvariantCulture, $" opacity=\"{poly.Opacity:0.###}\"");
            }

            sb.Append("/>\n");
        }

        sb.Append("</svg>\n");
        return sb.ToString();
    }

    private static string EmitMonochrome(IReadOnlyList<SvgPolygon> polygons)
    {
        var sb = new StringBuilder(2048);
        sb.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{CanvasSize}\" height=\"{CanvasSize}\" viewBox=\"0 0 {CanvasSize} {CanvasSize}\">\n");
        foreach (var poly in polygons)
        {
            if (poly.MonoOpacity is not { } op)
            {
                continue;
            }

            sb.Append("  <path d=\"");
            sb.Append(PolygonPath(poly.Points));
            sb.Append("\" fill=\"currentColor\"");
            if (Math.Abs(op - 1.0) > 1e-4)
            {
                sb.Append(CultureInfo.InvariantCulture, $" opacity=\"{op:0.##}\"");
            }

            sb.Append("/>\n");
        }

        sb.Append("</svg>\n");
        return sb.ToString();
    }

    private static void AppendGradient(StringBuilder sb, SvgLinearGradient g, string id, double scale, double offsetX, double offsetY)
    {
        var x1 = (g.X1 - offsetX) * scale;
        var y1 = (g.Y1 - offsetY) * scale;
        var x2 = (g.X2 - offsetX) * scale;
        var y2 = (g.Y2 - offsetY) * scale;
        sb.Append(CultureInfo.InvariantCulture, $"    <linearGradient id=\"{id}\" x1=\"{FormatCoord(x1)}\" y1=\"{FormatCoord(y1)}\" x2=\"{FormatCoord(x2)}\" y2=\"{FormatCoord(y2)}\" gradientUnits=\"userSpaceOnUse\">\n");
        foreach (var stop in g.Stops)
        {
            sb.Append(CultureInfo.InvariantCulture, $"      <stop offset=\"{stop.OffsetPct:0.#}%\" stop-color=\"{stop.Color}\"");
            if (Math.Abs(stop.Opacity - 1.0) > 1e-4)
            {
                sb.Append(CultureInfo.InvariantCulture, $" stop-opacity=\"{stop.Opacity:0.###}\"");
            }

            sb.Append("/>\n");
        }

        sb.Append("    </linearGradient>\n");
    }

    internal static string FormatCoord(double value)
    {
        var rounded = Math.Round(value, 1);
        if (rounded == 0.0)
        {
            rounded = 0.0;
        }

        return rounded.ToString("0.0", CultureInfo.InvariantCulture);
    }
}

/// <summary>A single deterministic SVG hygiene finding reported by <see cref="SvgAudit"/>.</summary>
/// <param name="Code">Short machine-readable rule identifier.</param>
/// <param name="Message">Human-readable explanation.</param>
public sealed record SvgAuditIssue(string Code, string Message);

/// <summary>The outcome of auditing an SVG document for deterministic brand hygiene.</summary>
/// <param name="ElementCount">Number of vector geometry elements (<c>path</c>, <c>polygon</c>, <c>rect</c>, <c>circle</c>, <c>ellipse</c>, <c>polyline</c>).</param>
/// <param name="HasViewBox">Whether the root <c>&lt;svg&gt;</c> declares a valid <c>viewBox</c>.</param>
/// <param name="Issues">All hygiene violations found.</param>
public sealed record SvgAuditReport(int ElementCount, bool HasViewBox, IReadOnlyList<SvgAuditIssue> Issues)
{
    /// <summary>True when zero hygiene issues were reported.</summary>
    public bool Passed => Issues.Count == 0;
}

/// <summary>
/// Static deterministic hygiene checks for brand SVGs: rejects embedded rasters, Gaussian blur filters,
/// missing <c>viewBox</c>, and accidental full-canvas background rects in transparent cuts.
/// </summary>
/// <remarks>
/// The backdrop check resolves presentation attributes and inline <c>style</c>, with inheritance. It does not evaluate
/// <c>&lt;style&gt;</c> sheets, transforms or <c>&lt;use&gt;</c> references.
/// </remarks>
public static class SvgAudit
{
    private static readonly HashSet<string> GeometryTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "path", "polygon", "rect", "circle", "ellipse", "polyline", "line",
    };

    /// <summary>Containers whose children define geometry or paint for reference and draw nothing themselves.</summary>
    private static readonly HashSet<string> DefinitionTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "defs", "clipPath", "mask", "pattern", "symbol", "marker",
    };

    /// <summary>Audits <paramref name="svgContent"/> and returns every hygiene finding.</summary>
    public static SvgAuditReport Inspect(string svgContent, bool expectTransparent = false)
    {
        ArgumentNullException.ThrowIfNull(svgContent);
        var issues = new List<SvgAuditIssue>();
        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(svgContent), settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException exception)
        {
            issues.Add(new SvgAuditIssue("invalid-xml", $"SVG XML could not be parsed: {exception.Message}"));
            return new SvgAuditReport(0, HasViewBox: false, issues);
        }

        var root = doc.Root;
        if (root is null || !string.Equals(root.Name.LocalName, "svg", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new SvgAuditIssue("missing-svg-root", "root element must be <svg>"));
            return new SvgAuditReport(0, HasViewBox: false, issues);
        }

        var viewBoxAttr = root.Attribute("viewBox")?.Value;
        var hasViewBox = TryParseViewBox(viewBoxAttr, out var viewBox);
        if (!hasViewBox)
        {
            issues.Add(new SvgAuditIssue("missing-viewbox", "<svg> must declare a valid 4-number viewBox"));
        }

        var geomCount = 0;
        var hasRaster = false;
        var hasBlur = false;
        var hasFullBgRect = false;

        foreach (var el in root.Descendants())
        {
            var local = el.Name.LocalName;
            if (GeometryTags.Contains(local))
            {
                geomCount++;
            }

            if (string.Equals(local, "image", StringComparison.OrdinalIgnoreCase))
            {
                hasRaster = true;
            }

            if (string.Equals(local, "feGaussianBlur", StringComparison.OrdinalIgnoreCase))
            {
                hasBlur = true;
            }

            foreach (var attr in el.Attributes())
            {
                if (attr.Value.Contains("data:image/", StringComparison.OrdinalIgnoreCase))
                {
                    hasRaster = true;
                }
            }

            if (expectTransparent
                && hasViewBox
                && string.Equals(local, "rect", StringComparison.OrdinalIgnoreCase)
                && IsFullCanvasPaintedRect(el, viewBox))
            {
                hasFullBgRect = true;
            }
        }

        if (hasRaster)
        {
            issues.Add(new SvgAuditIssue("embedded-raster", "SVG embeds raster image data (<image> or data:image/); brand masters must be pure vector"));
        }

        if (hasBlur)
        {
            issues.Add(new SvgAuditIssue("blur-filter", "SVG uses <feGaussianBlur>; brand marks should use crisp vector geometry instead of glow/blur filters"));
        }

        if (hasFullBgRect)
        {
            issues.Add(new SvgAuditIssue("opaque-backdrop-in-transparent", "transparent cut contains a painted full-canvas <rect> backdrop"));
        }

        if (geomCount == 0)
        {
            issues.Add(new SvgAuditIssue("empty-svg", "SVG contains zero vector geometry elements"));
        }

        return new SvgAuditReport(geomCount, hasViewBox, issues);
    }

    private static bool TryParseViewBox(string? value, out ViewBox viewBox)
    {
        viewBox = default;
        var parts = (value ?? string.Empty).Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4
            || !double.TryParse(parts[0], CultureInfo.InvariantCulture, out var minX)
            || !double.TryParse(parts[1], CultureInfo.InvariantCulture, out var minY)
            || !double.TryParse(parts[2], CultureInfo.InvariantCulture, out var width)
            || !double.TryParse(parts[3], CultureInfo.InvariantCulture, out var height)
            || width <= 0
            || height <= 0)
        {
            return false;
        }

        viewBox = new ViewBox(minX, minY, width, height);
        return true;
    }

    private static bool IsFullCanvasPaintedRect(XElement rect, ViewBox viewBox)
    {
        if (rect.Ancestors().Any(a => DefinitionTags.Contains(a.Name.LocalName)) || !IsPainted(rect))
        {
            return false;
        }

        return TryParseLength(Property(rect, "width"), viewBox.Width, out var width)
            && TryParseLength(Property(rect, "height"), viewBox.Height, out var height)
            && TryParseLength(Property(rect, "x") ?? "0", viewBox.Width, out var x)
            && TryParseLength(Property(rect, "y") ?? "0", viewBox.Height, out var y)
            && Covers(x, width, viewBox.MinX, viewBox.Width)
            && Covers(y, height, viewBox.MinY, viewBox.Height);
    }

    /// <summary>Whether a span covers the canvas on one axis, allowing 1% of slack at each end.</summary>
    private static bool Covers(double start, double length, double canvasStart, double canvasLength)
    {
        var slack = canvasLength * 0.01;
        return start <= canvasStart + slack && start + length >= canvasStart + canvasLength - slack;
    }

    /// <summary>Whether the element's fill leaves visible paint. A translucent wash counts: a transparent cut must have no backdrop at all.</summary>
    private static bool IsPainted(XElement element)
    {
        if (element.AncestorsAndSelf().Any(a => string.Equals(Property(a, "display"), "none", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var alpha = FillAlpha(Inherited(element, "fill") ?? "black") * ParseOpacity(Inherited(element, "fill-opacity"));
        foreach (var ancestor in element.AncestorsAndSelf())
        {
            alpha *= ParseOpacity(Property(ancestor, "opacity"));
        }

        return alpha > 0.001;
    }

    private static double FillAlpha(string fill)
    {
        if (string.Equals(fill, "none", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fill, "transparent", StringComparison.OrdinalIgnoreCase))
        {
            return 0.0;
        }

        // #rgba and #rrggbbaa carry their own alpha; every other form is treated as paint.
        var digits = fill.Length switch
        {
            5 when fill[0] == '#' => new string(fill[4], 2),
            9 when fill[0] == '#' => fill[7..],
            _ => "ff",
        };
        return int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var alpha) ? alpha / 255.0 : 1.0;
    }

    private static double ParseOpacity(string? text) =>
        TryParseLength(text, 1.0, out var value) ? Math.Clamp(value, 0.0, 1.0) : 1.0;

    private static string? Inherited(XElement element, string name) =>
        element.AncestorsAndSelf()
            .Select(a => Property(a, name))
            .FirstOrDefault(value => value is not null && !string.Equals(value, "inherit", StringComparison.OrdinalIgnoreCase));

    /// <summary>A property set on the element itself; inline <c>style</c> wins over the presentation attribute, as in CSS.</summary>
    private static string? Property(XElement element, string name)
    {
        var value = element.Attribute(name)?.Value;
        foreach (var declaration in (element.Attribute("style")?.Value ?? string.Empty).Split(';'))
        {
            var colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && string.Equals(declaration[..colon].Trim(), name, StringComparison.OrdinalIgnoreCase))
            {
                value = declaration[(colon + 1)..].Replace("!important", string.Empty, StringComparison.OrdinalIgnoreCase);
            }
        }

        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static bool TryParseLength(string? text, double reference, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (text[^1] == '%')
        {
            if (double.TryParse(text[..^1], CultureInfo.InvariantCulture, out var pct))
            {
                value = reference * (pct / 100.0);
                return true;
            }

            return false;
        }

        return double.TryParse(text, CultureInfo.InvariantCulture, out value);
    }

    private readonly record struct ViewBox(double MinX, double MinY, double Width, double Height);
}
