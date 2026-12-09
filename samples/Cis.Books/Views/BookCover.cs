using Cis.Books.Imaging;
using Cis.Books.Library;
using Cis.Books.Online;
using Cis.Graphics;
using Cis.Reactive;
using Cis.Text;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Books;

/// <summary>
/// A book's cover as the shelves show it, standing at the bottom of a box of the size given: its own cover, shrunk to
/// the display's pixels, as large as fits; or for a book without one a cover made from its title and authors, in a
/// cloth picked by its title; and while its own is being read, a blank of the box's size.
/// </summary>
/// <remarks>
/// It follows a signal of the book, so a shelf's recycled cell shows another book by binding, not by being built
/// again. It only shows what the cell around it names, so assistive technology skips it.
/// </remarks>
public static class BookCover
{
    /// <summary>The faces a made cover's title is set in, as the books are.</summary>
    private static readonly FontDescription s_titleFont = new(["New York", "Iowan Old Style", "Georgia", "Times New Roman"], weight: 600);

    /// <summary>What lifts a cover off the shelf: a soft shadow under it, as a book standing on a shelf has.</summary>
    private static readonly BoxShadow s_lift = new(new Color(0, 0, 0, 0.22f), 0, 3, 8);

    public static void Create(AppState state, IReadOnlySignal<Book?> book, float width, float height,
        int? row = null, int? column = null, Alignment? horizontalAlignment = null, Alignment? verticalAlignment = null) =>
        Create((w, h) => book.Value is { } shown && state.Covers is { } covers ? covers.Get(shown, w, h) : Picture.Missing,
            () => book.Value?.Title ?? "", () => book.Value?.Byline ?? "", width, height, row, column, horizontalAlignment, verticalAlignment);

    /// <summary>A catalog's book: the cover the catalog has for it, read from its server, or one made for it.</summary>
    public static void Create(AppState state, IReadOnlySignal<CatalogBook?> book, float width, float height,
        int? row = null, int? column = null, Alignment? horizontalAlignment = null, Alignment? verticalAlignment = null) =>
        Create((w, h) => book.Value?.Cover is { } cover ? state.RemoteCovers.Get(cover, cover, w, h) : Picture.Missing,
            () => book.Value?.Title ?? "", () => book.Value?.Byline ?? "", width, height, row, column, horizontalAlignment, verticalAlignment);

    /// <param name="picture">The cover at a size in pixels (reactive); missing for a book without one.</param>
    private static void Create(Func<int, int, Picture> picture, Func<string> title, Func<string> byline, float width, float height,
        int? row, int? column, Alignment? horizontalAlignment, Alignment? verticalAlignment)
    {
        var window = UseWindow();
        var cover = Bind(() =>
        {
            var scale = window.Scale;
            return picture((int)MathF.Ceiling(width * scale), (int)MathF.Ceiling(height * scale));
        });
        // The size it shows at: its own proportions, as large as fits the box (a small cover is enlarged).
        var size = Bind(() =>
        {
            if (cover.Value.Bitmap is not { } bitmap) return new Size(width, height);
            var fit = MathF.Min(width / bitmap.Width, height / bitmap.Height);
            return new Size(MathF.Round(bitmap.Width * fit), MathF.Round(bitmap.Height * fit));
        });
        Box(width: width, height: height, row: row, column: column, horizontalAlignment: horizontalAlignment, verticalAlignment: verticalAlignment,
            accessibilityHidden: true, content: () =>
        {
            Image(Bind(() => cover.Value.Bitmap), stretch: Stretch.Fill, width: Bind(() => size.Value.Width), height: Bind(() => size.Value.Height),
                horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.End, cornerRadius: 3, clipToBounds: true,
                background: Themed(t => cover.Value.Status == PictureStatus.Loading ? Palette.CoverBlank(t) : Colors.Transparent),
                // A blank waiting for its cover lies flat; the cover, once there, stands up.
                shadow: Bind(() => cover.Value.Bitmap is null ? default : s_lift),
                visible: Bind(() => cover.Value.Status != PictureStatus.Missing));
            Made(title, byline, width, visible: Bind(() => cover.Value.Status == PictureStatus.Missing));
        });
    }

    /// <summary>A cover made for a book without one: its title large on a cloth, a rule, its authors below.</summary>
    private static void Made(Func<string> title, Func<string> byline, float width, Prop<bool> visible)
    {
        // Type scales with the cover: a title of some 16 points on a cover 140 wide.
        var unit = width / 140;
        Grid(rows: [Auto, Auto, Fill(), Auto], rowSpacing: 8 * unit, cornerRadius: 3, clipToBounds: true, visible: visible, shadow: s_lift,
            padding: new Thickness(12 * unit, 16 * unit, 12 * unit, 14 * unit),
            background: Bind(() => Palette.Cloth(title())), foreground: Colors.White, content: () =>
            {
                Label(title, font: s_titleFont, fontSize: 16 * unit, wrapping: TextWrapping.Wrap,
                    textAlignment: TextAlignment.Center, horizontalAlignment: Alignment.Stretch);
                Box(row: 1, width: 28 * unit, height: 1, background: new Color(1, 1, 1, 0.55f), horizontalAlignment: Alignment.Center);
                Label(byline, row: 3, fontSize: 11 * unit, wrapping: TextWrapping.Wrap,
                    textAlignment: TextAlignment.Center, horizontalAlignment: Alignment.Stretch, foreground: new Color(1, 1, 1, 0.82f));
            });
    }
}
