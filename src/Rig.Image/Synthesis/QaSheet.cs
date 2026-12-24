namespace Rig.Image.Synthesis;

/// <summary>One candidate mark column to render on a multi-surface <see cref="QaSheet"/>.</summary>
/// <param name="SvgPath">Path to the hero/transparent SVG.</param>
/// <param name="FaviconPath">Optional separate optical favicon SVG used for the 32px and 16px slots; defaults to <paramref name="SvgPath"/>.</param>
public sealed record QaSheetItem(string SvgPath, string? FaviconPath = null);

/// <summary>
/// Renders one or more brand SVGs into a single multi-surface PNG visual QA contact sheet:
/// Midnight Dark (<c>#101923</c>), Pure White (<c>#ffffff</c>), Sketch Paper (<c>#f5f3ec</c>),
/// macOS Squircle, GitHub Circle, and 32px / 16px dark &amp; white icon checks.
/// </summary>
public static class QaSheet
{
    private const int HeroSize = 240;
    private const int PaperSize = 180;
    private const int MaskSize = 72;
    private const int Gap = 16;
    private const int OuterMargin = 20;

    private static readonly (byte R, byte G, byte B) CanvasBg = (11, 17, 24);
    private static readonly (byte R, byte G, byte B) MidnightBg = (16, 25, 35);
    private static readonly (byte R, byte G, byte B) WhiteBg = (255, 255, 255);
    private static readonly (byte R, byte G, byte B) SketchPaperBg = (245, 243, 236);

    /// <summary>Renders all <paramref name="items"/> side-by-side through <paramref name="renderer"/> and returns the composed RGBA sheet.</summary>
    public static async Task<Raster> RenderAsync(ISvgRenderer renderer, IReadOnlyList<QaSheetItem> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            throw new ArgumentException("at least one SVG item is required to render a QA sheet", nameof(items));
        }

        var colWidth = HeroSize;
        var totalWidth = (OuterMargin * 2) + (items.Count * colWidth) + ((items.Count - 1) * Gap);
        var row1Y = OuterMargin;
        var row2Y = row1Y + HeroSize + Gap;
        var row3Y = row2Y + HeroSize + Gap;
        var row4Y = row3Y + PaperSize + Gap;
        var row4Height = MaskSize + 8;
        var totalHeight = row4Y + row4Height + OuterMargin;

        var sheet = new byte[totalWidth * totalHeight * 4];
        FillRect(sheet, totalWidth, 0, 0, totalWidth, totalHeight, CanvasBg);

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var x0 = OuterMargin + (i * (colWidth + Gap));
            var favSvg = item.FaviconPath ?? item.SvgPath;

            var hero = await renderer.RenderAsync(item.SvgPath, HeroSize, cancellationToken).ConfigureAwait(false);
            var paper = await renderer.RenderAsync(item.SvgPath, PaperSize, cancellationToken).ConfigureAwait(false);
            var maskImg = await renderer.RenderAsync(item.SvgPath, MaskSize, cancellationToken).ConfigureAwait(false);
            var fav32 = await renderer.RenderAsync(favSvg, 32, cancellationToken).ConfigureAwait(false);
            var fav16 = await renderer.RenderAsync(favSvg, 16, cancellationToken).ConfigureAwait(false);

            // Row 1: Midnight Dark (#101923)
            Composite(sheet, totalWidth, x0, row1Y, hero, MidnightBg, IconMask.None);

            // Row 2: Pure White (#ffffff)
            Composite(sheet, totalWidth, x0, row2Y, hero, WhiteBg, IconMask.None);

            // Row 3: Sketch Paper (#f5f3ec), centred in column
            var paperX = x0 + ((colWidth - PaperSize) / 2);
            FillRect(sheet, totalWidth, x0, row3Y, colWidth, PaperSize, SketchPaperBg);
            Composite(sheet, totalWidth, paperX, row3Y, paper, SketchPaperBg, IconMask.None);

            // Row 4: macOS Squircle + GitHub Circle + 32px Dark/White + 16px Dark/White
            Composite(sheet, totalWidth, x0, row4Y, maskImg, MidnightBg, IconMask.Squircle);
            Composite(sheet, totalWidth, x0 + MaskSize + 10, row4Y, maskImg, MidnightBg, IconMask.Circle);

            var favX = x0 + (MaskSize * 2) + 22;
            Composite(sheet, totalWidth, favX, row4Y, fav32, MidnightBg, IconMask.None);
            Composite(sheet, totalWidth, favX, row4Y + 38, fav32, WhiteBg, IconMask.None);

            var fav16X = favX + 40;
            Composite(sheet, totalWidth, fav16X, row4Y + 8, fav16, MidnightBg, IconMask.None);
            Composite(sheet, totalWidth, fav16X, row4Y + 46, fav16, WhiteBg, IconMask.None);
        }

        return new Raster(totalWidth, totalHeight, sheet);
    }

    private static void FillRect(byte[] dst, int dstWidth, int x0, int y0, int width, int height, (byte R, byte G, byte B) color)
    {
        for (var y = 0; y < height; y++)
        {
            var rowOff = (y0 + y) * dstWidth;
            for (var x = 0; x < width; x++)
            {
                var idx = (rowOff + x0 + x) * 4;
                dst[idx] = color.R;
                dst[idx + 1] = color.G;
                dst[idx + 2] = color.B;
                dst[idx + 3] = 255;
            }
        }
    }

    private static void Composite(byte[] dst, int dstWidth, int dx, int dy, Raster src, (byte R, byte G, byte B) bg, IconMask mask)
    {
        var pixels = src.Pixels;
        var half = src.Width / 2.0;
        for (var y = 0; y < src.Height; y++)
        {
            var dstRow = (dy + y) * dstWidth;
            var srcRow = y * src.Width;
            for (var x = 0; x < src.Width; x++)
            {
                if (mask != IconMask.None && IsOutsideMask(x, y, half, mask))
                {
                    continue;
                }

                var si = (srcRow + x) * 4;
                var a = pixels[si + 3] / 255.0;
                var invA = 1.0 - a;
                var di = (dstRow + dx + x) * 4;
                dst[di] = (byte)Math.Round((pixels[si] * a) + (bg.R * invA));
                dst[di + 1] = (byte)Math.Round((pixels[si + 1] * a) + (bg.G * invA));
                dst[di + 2] = (byte)Math.Round((pixels[si + 2] * a) + (bg.B * invA));
                dst[di + 3] = 255;
            }
        }
    }

    private static bool IsOutsideMask(int x, int y, double half, IconMask mask)
    {
        var nx = Math.Abs((x + 0.5 - half) / half);
        var ny = Math.Abs((y + 0.5 - half) / half);
        return mask == IconMask.Circle
            ? (nx * nx) + (ny * ny) > 1.0
            : Math.Pow(nx, 4.4) + Math.Pow(ny, 4.4) > 1.0;
    }

    private enum IconMask
    {
        None,
        Squircle,
        Circle,
    }
}
