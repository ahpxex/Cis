using Cis.Graphics;

namespace Cis.Platform;

/// <summary>
/// How the mouse pointer looks over a view, saying what a press there does: one of the system's shapes (named after
/// what each means, as CSS's cursors are), an image of the app's (<see cref="FromImage"/>), or none
/// (<see cref="Hidden"/>). Touch has no pointer to shape, and platforms without one ignore it.
/// </summary>
/// <remarks>
/// <para>
/// The shapes are the system's own, at the size and in the theme the user chose. A system without one of them shows the
/// nearest it has: Windows has no hand that grabs (it shows the four-way arrow), no magnifying glass (the crosshair)
/// and no divider arrows of their own (the plain two-way ones); macOS none for being busy, for help or for moving in all
/// directions (the arrow: it shows its own busy pointer when an app stops answering), and its diagonal arrows and
/// magnifying glasses from macOS 15 on; on Linux the user's theme has them all.
/// </para>
/// <para>
/// There is one instance of each shape, so cursors compare by reference; two made from images are two cursors, even of
/// one image, so keep one rather than make it again for every element.
/// </para>
/// </remarks>
public sealed class PointerCursor
{
    /// <summary>The largest side of a cursor's image, in logical units: a larger one hides what it points at, and systems refuse it.</summary>
    public const int MaxImageSize = 256;

    private PointerCursor(CursorShape shape) => Shape = shape;

    /// <summary>Which of the system's shapes it is; <see cref="CursorShape.Image"/> for one made from an image.</summary>
    public CursorShape Shape { get; }

    /// <summary>The image of a cursor made from one; null for a shape.</summary>
    public Bitmap? Image { get; private init; }

    /// <summary>The point of the image that points, in logical units from its top-left corner.</summary>
    public Point HotSpot { get; private init; }

    /// <summary>The size the image shows at, in logical units; empty for a shape.</summary>
    public Size Size { get; private init; }

    /// <summary>The ordinary arrow.</summary>
    public static PointerCursor Arrow { get; } = new(CursorShape.Arrow);

    /// <summary>No pointer at all: over a video playing, or while the app draws a pointer of its own.</summary>
    public static PointerCursor Hidden { get; } = new(CursorShape.Hidden);

    /// <summary>Over text that can be selected or edited: the I-beam.</summary>
    public static PointerCursor Text { get; } = new(CursorShape.Text);

    /// <summary>Over text set in vertical lines: the I-beam on its side.</summary>
    public static PointerCursor VerticalText { get; } = new(CursorShape.VerticalText);

    /// <summary>Over a link, which a press follows: the pointing hand.</summary>
    public static PointerCursor PointingHand { get; } = new(CursorShape.PointingHand);

    /// <summary>Over what a press explains: the arrow with a question mark.</summary>
    public static PointerCursor Help { get; } = new(CursorShape.Help);

    /// <summary>Over what has a context menu to show: the arrow with a menu.</summary>
    public static PointerCursor ContextMenu { get; } = new(CursorShape.ContextMenu);

    /// <summary>The app is busy with something, and can still be used: the arrow with a busy mark.</summary>
    public static PointerCursor Progress { get; } = new(CursorShape.Progress);

    /// <summary>What is under the pointer is busy and takes no presses until it is done.</summary>
    public static PointerCursor Wait { get; } = new(CursorShape.Wait);

    /// <summary>For pointing exactly, picking a color or drawing out an area: the thin cross.</summary>
    public static PointerCursor Crosshair { get; } = new(CursorShape.Crosshair);

    /// <summary>Over cells a drag selects, as in a spreadsheet: the thick cross.</summary>
    public static PointerCursor Cell { get; } = new(CursorShape.Cell);

    /// <summary>What a drop there makes is a link to what is dragged: the arrow with a curved one.</summary>
    public static PointerCursor Alias { get; } = new(CursorShape.Alias);

    /// <summary>What a drop there makes is a copy of what is dragged: the arrow with a plus.</summary>
    public static PointerCursor Copy { get; } = new(CursorShape.Copy);

    /// <summary>Over what a drag moves: the four-way arrow.</summary>
    public static PointerCursor Move { get; } = new(CursorShape.Move);

    /// <summary>What is dragged can't be dropped there.</summary>
    public static PointerCursor NoDrop { get; } = new(CursorShape.NoDrop);

    /// <summary>A press there does nothing: the crossed-out circle.</summary>
    public static PointerCursor NotAllowed { get; } = new(CursorShape.NotAllowed);

    /// <summary>Over what a drag takes hold of (a canvas or a map to pan, a card to move): the open hand.</summary>
    public static PointerCursor Grab { get; } = new(CursorShape.Grab);

    /// <summary>While what a drag took hold of is held: the closed hand.</summary>
    public static PointerCursor Grabbing { get; } = new(CursorShape.Grabbing);

    /// <summary>Over what scrolls any way by dragging, or while it does.</summary>
    public static PointerCursor AllScroll { get; } = new(CursorShape.AllScroll);

    /// <summary>A press there shows it larger: the magnifying glass with a plus.</summary>
    public static PointerCursor ZoomIn { get; } = new(CursorShape.ZoomIn);

    /// <summary>A press there shows it smaller: the magnifying glass with a minus.</summary>
    public static PointerCursor ZoomOut { get; } = new(CursorShape.ZoomOut);

    /// <summary>Over the divider between two columns, dragged left and right.</summary>
    public static PointerCursor ResizeColumn { get; } = new(CursorShape.ResizeColumn);

    /// <summary>Over the divider between two rows, dragged up and down.</summary>
    public static PointerCursor ResizeRow { get; } = new(CursorShape.ResizeRow);

    /// <summary>Over what is dragged left and right to resize: either side of a frame.</summary>
    public static PointerCursor ResizeLeftRight { get; } = new(CursorShape.ResizeLeftRight);

    /// <summary>Over what is dragged up and down to resize: the top or bottom of a frame.</summary>
    public static PointerCursor ResizeUpDown { get; } = new(CursorShape.ResizeUpDown);

    /// <summary>Over the top-left or bottom-right corner of a frame, dragged to resize it.</summary>
    public static PointerCursor ResizeTopLeftBottomRight { get; } = new(CursorShape.ResizeTopLeftBottomRight);

    /// <summary>Over the top-right or bottom-left corner of a frame, dragged to resize it.</summary>
    public static PointerCursor ResizeTopRightBottomLeft { get; } = new(CursorShape.ResizeTopRightBottomLeft);

    /// <summary>Over the left edge of a frame. Most systems show the same as <see cref="ResizeLeftRight"/>.</summary>
    public static PointerCursor ResizeLeft { get; } = new(CursorShape.ResizeLeft);

    /// <summary>Over the right edge of a frame. Most systems show the same as <see cref="ResizeLeftRight"/>.</summary>
    public static PointerCursor ResizeRight { get; } = new(CursorShape.ResizeRight);

    /// <summary>Over the top edge of a frame. Most systems show the same as <see cref="ResizeUpDown"/>.</summary>
    public static PointerCursor ResizeTop { get; } = new(CursorShape.ResizeTop);

    /// <summary>Over the bottom edge of a frame. Most systems show the same as <see cref="ResizeUpDown"/>.</summary>
    public static PointerCursor ResizeBottom { get; } = new(CursorShape.ResizeBottom);

    /// <summary>Over the top-left corner of a frame. Most systems show the same as <see cref="ResizeTopLeftBottomRight"/>.</summary>
    public static PointerCursor ResizeTopLeft { get; } = new(CursorShape.ResizeTopLeft);

    /// <summary>Over the top-right corner of a frame. Most systems show the same as <see cref="ResizeTopRightBottomLeft"/>.</summary>
    public static PointerCursor ResizeTopRight { get; } = new(CursorShape.ResizeTopRight);

    /// <summary>Over the bottom-left corner of a frame. Most systems show the same as <see cref="ResizeTopRightBottomLeft"/>.</summary>
    public static PointerCursor ResizeBottomLeft { get; } = new(CursorShape.ResizeBottomLeft);

    /// <summary>Over the bottom-right corner of a frame. Most systems show the same as <see cref="ResizeTopLeftBottomRight"/>.</summary>
    public static PointerCursor ResizeBottomRight { get; } = new(CursorShape.ResizeBottomRight);

    /// <summary>The system's shapes, each once, in the order of <see cref="CursorShape"/>: for a list of them.</summary>
    public static IReadOnlyList<PointerCursor> Shapes { get; } =
    [
        Arrow, Hidden, Text, VerticalText, PointingHand, Help, ContextMenu, Progress, Wait, Crosshair, Cell, Alias, Copy, Move, NoDrop,
        NotAllowed, Grab, Grabbing, AllScroll, ZoomIn, ZoomOut, ResizeColumn, ResizeRow, ResizeLeftRight, ResizeUpDown,
        ResizeTopLeftBottomRight, ResizeTopRightBottomLeft, ResizeLeft, ResizeRight, ResizeTop, ResizeBottom, ResizeTopLeft,
        ResizeTopRight, ResizeBottomLeft, ResizeBottomRight,
    ];

    /// <summary>
    /// A cursor of the app's own: <paramref name="image"/>, <paramref name="scale"/> of its pixels to a logical unit,
    /// placed so that <paramref name="hotSpot"/> is where the pointer points. Give an image of twice the size and a scale
    /// of 2 for one that stays sharp on dense displays; the platform fits its pixels to the display's.
    /// </summary>
    /// <param name="image">The image, transparent where nothing shows. Its pixels are read whenever the cursor is shown.</param>
    /// <param name="hotSpot">In logical units from the image's top-left corner, inside it.</param>
    /// <param name="scale">Image pixels to a logical unit.</param>
    /// <exception cref="ArgumentException">The image is a pool's, whose pixels change (<see cref="Bitmap.IsPooled"/>).</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The scale isn't above zero, the image shows larger than <see cref="MaxImageSize"/> on a side, or the hot spot is
    /// outside it.
    /// </exception>
    public static PointerCursor FromImage(Bitmap image, Point hotSpot, float scale = 1)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.IsPooled) throw new ArgumentException("A cursor keeps its image, and a pool's bitmap is written again: copy it.", nameof(image));
        if (!(scale > 0) || !float.IsFinite(scale)) throw new ArgumentOutOfRangeException(nameof(scale), scale, "A scale is above zero.");
        var size = new Size(image.Width / scale, image.Height / scale);
        if (size.Width > MaxImageSize || size.Height > MaxImageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(image), $"A cursor shows at most {MaxImageSize} units on a side, not {size.Width} × {size.Height}.");
        }
        if (!(hotSpot.X >= 0 && hotSpot.Y >= 0 && hotSpot.X < size.Width && hotSpot.Y < size.Height))
        {
            throw new ArgumentOutOfRangeException(nameof(hotSpot), hotSpot, $"The hot spot is inside the image, which shows at {size.Width} × {size.Height}.");
        }
        return new PointerCursor(CursorShape.Image) { Image = image, HotSpot = hotSpot, Size = size };
    }

    /// <summary>
    /// The image's pixels for a display of <paramref name="scale"/> device pixels to a unit, premultiplied RGBA, and the
    /// hot spot's pixel: for a platform that shows a cursor's pixels one to one.
    /// </summary>
    internal (Bitmap Pixels, int HotX, int HotY) ForScale(float scale)
    {
        var image = Image ?? throw new InvalidOperationException("The cursor is a shape of the system's, not an image.");
        var width = Math.Max(1, (int)MathF.Round(Size.Width * scale));
        var height = Math.Max(1, (int)MathF.Round(Size.Height * scale));
        var pixels = width == image.Width && height == image.Height ? image : BitmapScaler.Resize(image, width, height);
        return (pixels, Math.Clamp((int)(HotSpot.X * scale), 0, width - 1), Math.Clamp((int)(HotSpot.Y * scale), 0, height - 1));
    }

    /// <inheritdoc/>
    public override string ToString() => Shape == CursorShape.Image ? $"Image {Size.Width}×{Size.Height}" : Shape.ToString();
}

/// <summary>The shapes a <see cref="PointerCursor"/> may have; what each means is said on the cursor of its name.</summary>
public enum CursorShape : byte
{
    Arrow,
    Hidden,
    Text,
    VerticalText,
    PointingHand,
    Help,
    ContextMenu,
    Progress,
    Wait,
    Crosshair,
    Cell,
    Alias,
    Copy,
    Move,
    NoDrop,
    NotAllowed,
    Grab,
    Grabbing,
    AllScroll,
    ZoomIn,
    ZoomOut,
    ResizeColumn,
    ResizeRow,
    ResizeLeftRight,
    ResizeUpDown,
    ResizeTopLeftBottomRight,
    ResizeTopRightBottomLeft,
    ResizeLeft,
    ResizeRight,
    ResizeTop,
    ResizeBottom,
    ResizeTopLeft,
    ResizeTopRight,
    ResizeBottomLeft,
    ResizeBottomRight,

    /// <summary>The app's own image (<see cref="PointerCursor.FromImage"/>).</summary>
    Image,
}
