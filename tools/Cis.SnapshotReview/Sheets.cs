using System.Globalization;
using Cis.Graphics;
using Cis.Platform.Headless;
using Cis.UI;
using Cis.UI.Testing;

namespace Cis.SnapshotReview;

/// <summary>
/// Lays the snapshots to review out on sheets and draws them: for each, its path and what changed, then before, after
/// and where they differ side by side, and, when the change is a small part of the image, that part of before and
/// after enlarged, pixel for pixel. A sheet is at most <see cref="MaxSide"/> pixels a side, so that a reader that scales
/// larger images down (as an agent's image reader does) sees every pixel.
/// </summary>
internal static class Sheets
{
    public const int MaxSide = 2000;
    private const int Pad = 16;
    private const int Gap = 12;
    private const int HeaderHeight = 20;
    private const int CaptionHeight = 18;
    private const int BlockGap = 28;
    private const int MaxPanelHeight = 560;
    private const int MaxZoomHeight = 420;
    private static readonly Color s_panel = Color.FromRgb(232, 232, 236);
    private static readonly Color s_text = Color.FromRgb(24, 24, 27);
    private static readonly Color s_muted = Color.FromRgb(96, 96, 104);

    /// <summary>One snapshot laid out: its panels, scaled, and the height it takes on a sheet.</summary>
    internal sealed record Block(ReviewItem Item, IReadOnlyList<Panel> Row, IReadOnlyList<Panel> Zoom, int Height);

    /// <summary>An image with a caption, at the size it is drawn (in pixels; a sheet is drawn at scale 1); or only a caption.</summary>
    internal sealed record Panel(string Caption, Bitmap? Image);

    /// <summary>The blocks for <paramref name="items"/>, grouped into sheets no taller than <see cref="MaxSide"/>.</summary>
    public static List<List<Block>> Lay(IReadOnlyList<ReviewItem> items)
    {
        var sheets = new List<List<Block>>();
        var current = new List<Block>();
        var height = Pad * 2;
        foreach (var item in items)
        {
            var block = LayOut(item);
            if (current.Count > 0 && height + BlockGap + block.Height > MaxSide)
            {
                sheets.Add(current);
                current = [];
                height = Pad * 2;
            }
            height += (current.Count > 0 ? BlockGap : 0) + block.Height;
            current.Add(block);
        }
        if (current.Count > 0) sheets.Add(current);
        return sheets;
    }

    private static Block LayOut(ReviewItem item)
    {
        var width = MaxSide - (2 * Pad);
        var panelWidth = (width - (2 * Gap)) / 3;
        var invariant = CultureInfo.InvariantCulture;
        var before = item.Before is { } b ? Fit(b, panelWidth, MaxPanelHeight) : null;
        var after = item.After is { } a ? Fit(a, panelWidth, MaxPanelHeight) : null;
        var scale = item.After is { } shown && after is not null ? (double)after.Width / shown.Width
            : item.Before is { } gone && before is not null ? (double)before.Width / gone.Width : 1;
        var scaled = scale == 1 ? "" : string.Create(invariant, $", shown {(scale > 1 ? $"{scale:0}× larger" : $"at {scale * 100:0}%")}");
        var row = new List<Panel>
        {
            new(item.Before is null ? "before: none (new)" : $"before{scaled}", before),
            new(item.After is null ? "after: none (deleted)" : $"{(item.IsMismatch ? "after (the test's .actual.png)" : "after")}{scaled}", after),
        };
        if (item.Difference is { } d)
            row.Add(new Panel(d.Pixels == 0 ? "difference: none" : "difference (red)", Fit(d.Image, panelWidth, MaxPanelHeight)));
        else if (item.Before is not null && item.After is not null)
            row.Add(new Panel("difference: the sizes differ", null));

        var zoom = new List<Panel>();
        if (item.Difference is { Pixels: > 0 } change && item.After is { } now && item.Before is { } then)
        {
            // The changed part with a margin, when it is a small part of the image: enlarged so a pixel shows.
            var area = change.Area.Inflate(8, now.Width, now.Height);
            if ((long)area.Width * area.Height * 4 <= (long)now.Width * now.Height || Math.Max(area.Width, area.Height) * 2 <= Math.Max(before!.Width, before.Height))
            {
                var factor = Math.Min(16, Math.Min((width - Gap) / 2 / area.Width, MaxZoomHeight / area.Height));
                if (factor >= 2)
                {
                    var where = string.Create(invariant, $"({area.X}, {area.Y}) {area.Width}×{area.Height}, {factor}× larger");
                    zoom.Add(new Panel($"before, {where}", Enlarge(Crop(then, area), factor)));
                    zoom.Add(new Panel($"after, {where}", Enlarge(Crop(now, area), factor)));
                }
            }
        }
        var height = HeaderHeight + 6 + CaptionHeight + 4 + row.Max(p => p.Image?.Height ?? 0);
        if (zoom.Count > 0) height += Gap + CaptionHeight + 4 + zoom.Max(p => p.Image!.Height);
        return new Block(item, row, zoom, height);
    }

    /// <summary>
    /// <paramref name="image"/> fitted into <paramref name="width"/> by <paramref name="height"/>: enlarged by a whole
    /// factor (up to 4, pixel for pixel) when it is small, scaled down by averaging when it is large.
    /// </summary>
    internal static Bitmap Fit(Bitmap image, int width, int height)
    {
        var scale = Math.Min((double)width / image.Width, (double)height / image.Height);
        if (scale >= 2) return Enlarge(image, Math.Min(4, (int)scale));
        if (scale >= 1) return image;
        return BitmapScaler.Downscale(image, Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
    }

    internal static Bitmap Enlarge(Bitmap image, int factor) =>
        Bitmap.Create(image.Width * factor, image.Height * factor, (image, factor), static (pixels, state) =>
        {
            var (source, f) = state;
            var from = source.Pixels;
            var width = source.Width * f;
            for (var y = 0; y < source.Height * f; y++)
            {
                for (var x = 0; x < width; x++)
                    from.Slice((((y / f) * source.Width) + (x / f)) * 4, 4).CopyTo(pixels[(((y * width) + x) * 4)..]);
            }
        });

    internal static Bitmap Crop(Bitmap image, PixelRect area) =>
        Bitmap.Create(area.Width, area.Height, (image, area), static (pixels, state) =>
        {
            var (source, a) = state;
            for (var y = 0; y < a.Height; y++)
                source.Pixels.Slice((((a.Y + y) * source.Width) + a.X) * 4, a.Width * 4).CopyTo(pixels[(y * a.Width * 4)..]);
        });

    /// <summary>Draws a sheet of <paramref name="blocks"/> and returns it as a PNG file's bytes.</summary>
    public static async Task<byte[]> DrawAsync(IReadOnlyList<Block> blocks)
    {
        var width = Pad * 2;
        foreach (var block in blocks)
        {
            width = Math.Max(width, (Pad * 2) + RowWidth(block.Row));
            if (block.Zoom.Count > 0) width = Math.Max(width, (Pad * 2) + RowWidth(block.Zoom));
        }
        width = Math.Clamp(width, 640, MaxSide);
        var height = (Pad * 2) + blocks.Sum(b => b.Height) + (BlockGap * (blocks.Count - 1));

        var column = new StackPanel { Spacing = BlockGap, Padding = new Thickness(Pad), Background = Colors.White };
        foreach (var block in blocks)
        {
            var part = new StackPanel { Spacing = 0 };
            part.Add(Text($"{block.Item.Path}   {block.Item.Summary}", HeaderHeight, s_text, 600, width - (2 * Pad)));
            part.Add(Row(block.Row, top: 6));
            if (block.Zoom.Count > 0) part.Add(Row(block.Zoom, top: Gap));
            column.Add(part);
        }

        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions(), TestSystemFonts.SansWeights, []));
        var window = new Window { Title = "Snapshots", InitialSize = new Size(width, height), Content = column };
        platform.Launch(new Application(() => window));
        try
        {
            platform.RenderFrames();
            var frame = await platform.Views[0].CaptureAsync().ConfigureAwait(false);
            return frame.EncodePng();
        }
        finally
        {
            window.Close();
        }
    }

    private static int RowWidth(IReadOnlyList<Panel> panels) =>
        panels.Sum(p => Math.Max(p.Image?.Width ?? 0, 200)) + (Gap * (panels.Count - 1));

    private static Flex Row(IReadOnlyList<Panel> panels, int top)
    {
        var row = new Flex { Spacing = Gap, Margin = new Thickness(0, top, 0, 0), AlignItems = Alignment.Start };
        foreach (var panel in panels)
        {
            var cell = new StackPanel { Spacing = 4 };
            var cellWidth = Math.Max(panel.Image?.Width ?? 0, 200);
            cell.Add(Text(panel.Caption, CaptionHeight, s_muted, 400, cellWidth));
            if (panel.Image is { } image)
                cell.Add(new Image { Source = image, Stretch = Stretch.None, Width = image.Width, Height = image.Height, Background = s_panel });
            row.Add(cell);
        }
        return row;
    }

    private static Label Text(string text, int height, Color color, float weight, int width) =>
        new(text) { Height = height, Width = width, Foreground = color, FontWeight = weight, FontSize = 12, MaxLines = 1 };
}
