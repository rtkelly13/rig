using System.Globalization;

namespace Rig.Image;

/// <summary>The file a production cut is written as.</summary>
public enum CutFormat
{
    /// <summary>Not a format; never parsed from a CSV.</summary>
    None = 0,

    /// <summary>A square raster rendered by the authoritative renderer.</summary>
    Png = 1,

    /// <summary>A byte copy of the source SVG.</summary>
    Svg = 2,

    /// <summary>A PNG-in-ICO icon with each of <see cref="IcoFile.Sizes"/> that fits.</summary>
    Ico = 3,
}

/// <summary>One row of a <c>production-cuts.csv</c>.</summary>
/// <param name="FileName">The file written into the output folder.</param>
/// <param name="CutType">The row's <c>cut_type</c>; one starting with <c>favicon</c> is cut from the favicon SVG.</param>
/// <param name="Size">Pixels per side (rasters are square).</param>
/// <param name="Format">What the row writes.</param>
public sealed record CutSpec(string FileName, string CutType, int Size, CutFormat Format)
{
    /// <summary>Whether the row is cut from the favicon SVG rather than the master.</summary>
    public bool FromFavicon => CutType.StartsWith("favicon", StringComparison.Ordinal);
}

/// <summary>
/// Writes a brand project's production cuts exactly as its <c>production-cuts.csv</c> declares them, one file per row
/// (ADR 0018). <c>favicon*</c> rows come from the favicon SVG, every other row from the master.
/// </summary>
public static class ProductionCuts
{
    /// <summary>The CSV each project's <c>production-cuts/</c> folder holds.</summary>
    public const string CsvName = "production-cuts.csv";

    private static readonly string[] Required = ["filename", "cut_type", "width", "height", "format"];

    /// <summary>
    /// Every row of <paramref name="text"/>, in file order; rows with an empty <c>filename</c> are skipped. Errors name
    /// <paramref name="file"/>, the line, and what was expected against what was found.
    /// </summary>
    public static IReadOnlyList<CutSpec> Read(string file, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var header = Fields(lines[0]).Select(f => f.Trim()).ToArray();
        var missing = Required.Where(column => !header.Contains(column, StringComparer.Ordinal)).ToArray();
        if (missing.Length > 0)
        {
            throw new FormatException($"{file}:1: expected columns {string.Join(", ", Required)}, missing {string.Join(", ", missing)}");
        }

        var index = Required.ToDictionary(column => column, column => Array.IndexOf(header, column), StringComparer.Ordinal);
        return [.. lines.Skip(1).Select((line, i) => (Line: i + 2, Text: line))
            .Where(row => row.Text.Trim().Length > 0)
            .Select(row => (row.Line, Fields: Fields(row.Text)))
            .Where(row => Field(file, row.Line, row.Fields, index["filename"], "filename").Trim().Length > 0)
            .Select(row => Spec(file, row.Line, row.Fields, index))];
    }

    /// <summary>
    /// Writes each cut into <paramref name="outputDir"/> and returns the written paths in CSV order. An SVG row whose
    /// source is already the target is left as it is.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ExportAsync(
        IReadOnlyList<CutSpec> cuts, string outputDir, string masterSvg, string faviconSvg, ISvgRenderer renderer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cuts);
        ArgumentNullException.ThrowIfNull(renderer);
        Directory.CreateDirectory(outputDir);
        var written = new List<string>(cuts.Count);
        foreach (var cut in cuts)
        {
            var source = Path.GetFullPath(cut.FromFavicon ? faviconSvg : masterSvg);
            var target = Path.GetFullPath(Path.Join(outputDir, cut.FileName));
            if (!File.Exists(source))
            {
                throw new FileNotFoundException($"{cut.FileName}: expected its source SVG at {source}, found none", source);
            }

            var bytes = cut.Format switch
            {
                CutFormat.Svg => string.Equals(source, target, StringComparison.Ordinal) ? null : await File.ReadAllBytesAsync(source, cancellationToken).ConfigureAwait(false),
                CutFormat.Png => RasterPipeline.EncodePng(await renderer.RenderAsync(source, cut.Size, cancellationToken).ConfigureAwait(false)),
                CutFormat.Ico => IcoFile.FromFavicon(await renderer.RenderAsync(source, cut.Size, cancellationToken).ConfigureAwait(false)),
                _ => throw new InvalidOperationException($"{cut.FileName}: no writer for {cut.Format}"),
            };
            if (bytes is not null)
            {
                await File.WriteAllBytesAsync(target, bytes, cancellationToken).ConfigureAwait(false);
            }

            written.Add(target);
        }

        return written;
    }

    private static CutSpec Spec(string file, int line, IReadOnlyList<string> fields, Dictionary<string, int> index)
    {
        var name = Field(file, line, fields, index["filename"], "filename").Trim();
        var format = Field(file, line, fields, index["format"], "format").Trim().ToLowerInvariant() switch
        {
            "png" => CutFormat.Png,
            "svg" => CutFormat.Svg,
            "ico" => CutFormat.Ico,
            var other => throw new FormatException($"{file}:{line}: {name}: expected format png, svg or ico, found '{other}'"),
        };
        var width = Dimension(file, line, name, "width", Field(file, line, fields, index["width"], "width"));
        var height = Dimension(file, line, name, "height", Field(file, line, fields, index["height"], "height"));
        if (format != CutFormat.Svg && width != height)
        {
            throw new FormatException($"{file}:{line}: {name}: expected a square {format.ToString().ToLowerInvariant()} cut, found {width}x{height}");
        }

        return new CutSpec(name, Field(file, line, fields, index["cut_type"], "cut_type").Trim(), width, format);
    }

    private static int Dimension(string file, int line, string name, string column, string value) =>
        int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : throw new FormatException($"{file}:{line}: {name}: expected {column} as a positive whole number, found '{value}'");

    private static string Field(string file, int line, IReadOnlyList<string> fields, int column, string name) =>
        column < fields.Count ? fields[column] : throw new FormatException($"{file}:{line}: expected a {name} field (column {column + 1}), found {fields.Count} fields");

    // RFC 4180 fields: commas split, double quotes wrap a field and "" inside one is a quote.
    private static List<string> Fields(string line)
    {
        var fields = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted && c == '"' && i + 1 < line.Length && line[i + 1] == '"')
            {
                current.Append('"');
                i++;
            }
            else if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ',' && !quoted)
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString());
        return fields;
    }
}
