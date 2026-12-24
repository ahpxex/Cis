using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>AppKit's cursors for the framework's: its own shapes, and new ones of an app's images.</summary>
internal static unsafe class MacCursors
{
    // NSCursorFrameResizePosition: the edges and corners a frame is resized from.
    private const nint Top = 1, Left = 2, Bottom = 4, Right = 8;

    // NSCursorFrameResizeDirectionsAll: inward and outward.
    private const nint BothDirections = 3;

    /// <summary>
    /// The shared <c>NSCursor</c> that shows <paramref name="shape"/>, or the nearest AppKit has: the frame, divider and
    /// zoom cursors came with macOS 15, and it has none that say busy, help or move.
    /// </summary>
    public static nint OfShape(CursorShape shape)
    {
        var type = ObjCRuntime.GetClass("NSCursor");
        if (OperatingSystem.IsMacOSVersionAtLeast(15))
        {
            var position = shape switch
            {
                CursorShape.ResizeLeftRight or CursorShape.ResizeLeft => Left,
                CursorShape.ResizeRight => Right,
                CursorShape.ResizeUpDown or CursorShape.ResizeTop => Top,
                CursorShape.ResizeBottom => Bottom,
                CursorShape.ResizeTopLeftBottomRight or CursorShape.ResizeTopLeft => Top | Left,
                CursorShape.ResizeBottomRight => Bottom | Right,
                CursorShape.ResizeTopRightBottomLeft or CursorShape.ResizeTopRight => Top | Right,
                CursorShape.ResizeBottomLeft => Bottom | Left,
                _ => 0,
            };
            if (position != 0) return Msg.Send(type, Sel.Get("frameResizeCursorFromPosition:inDirections:"), position, BothDirections);
        }
        return Msg.Send(type, Sel.Get(NameOf(shape, OperatingSystem.IsMacOSVersionAtLeast(15))));
    }

    /// <summary>The class property of <c>NSCursor</c> that holds <paramref name="shape"/>; frame cursors from macOS 15 on come from <see cref="OfShape"/>.</summary>
    internal static string NameOf(CursorShape shape, bool hasDividers) => shape switch
    {
        CursorShape.Text => "IBeamCursor",
        CursorShape.VerticalText => "IBeamCursorForVerticalLayout",
        CursorShape.PointingHand => "pointingHandCursor",
        CursorShape.ContextMenu => "contextualMenuCursor",
        CursorShape.Crosshair or CursorShape.Cell => "crosshairCursor",
        CursorShape.Alias => "dragLinkCursor",
        CursorShape.Copy => "dragCopyCursor",
        CursorShape.NoDrop or CursorShape.NotAllowed => "operationNotAllowedCursor",
        CursorShape.Grab or CursorShape.AllScroll => "openHandCursor",
        CursorShape.Grabbing => "closedHandCursor",
        CursorShape.ZoomIn => hasDividers ? "zoomInCursor" : "crosshairCursor",
        CursorShape.ZoomOut => hasDividers ? "zoomOutCursor" : "crosshairCursor",
        CursorShape.ResizeColumn => hasDividers ? "columnResizeCursor" : "resizeLeftRightCursor",
        CursorShape.ResizeRow => hasDividers ? "rowResizeCursor" : "resizeUpDownCursor",
        CursorShape.ResizeLeftRight or CursorShape.ResizeLeft or CursorShape.ResizeRight => "resizeLeftRightCursor",
        CursorShape.ResizeUpDown or CursorShape.ResizeTop or CursorShape.ResizeBottom => "resizeUpDownCursor",
        _ => "arrowCursor",
    };

    /// <summary>
    /// A new <c>NSCursor</c> (+1 reference) of a cursor made from an image, at its own pixels: AppKit fits them to each
    /// display's scale.
    /// </summary>
    public static nint CreateFromImage(PointerCursor cursor)
    {
        var bitmap = cursor.Image ?? throw new ArgumentException("The cursor is a shape, not an image.", nameof(cursor));
        return Create(bitmap, bitmap.Width / (double)cursor.Size.Width, cursor.HotSpot);
    }

    /// <summary>
    /// A cursor nothing of shows: an image without a covered pixel. <c>+[NSCursor hide]</c> instead hides the pointer
    /// over every window of the app until as many <c>unhide</c>s, which one missed would leave it without.
    /// </summary>
    public static nint Hidden => s_hidden.Value;

    private static readonly Lazy<nint> s_hidden = new(() => Create(new Graphics.Bitmap(16, 16, new byte[16 * 16 * 4]), 1, default));

    private static nint Create(Graphics.Bitmap bitmap, double scale, Point hotSpot)
    {
        var image = Images.CreateNSImage(bitmap, scale);
        try
        {
            var cursor = Msg.Send(ObjCRuntime.GetClass("NSCursor"), Sel.Get("alloc"));
            return Msg.Send(cursor, Sel.Get("initWithImage:hotSpot:"), image, new CGPoint(hotSpot.X, hotSpot.Y));
        }
        finally
        {
            ObjCRuntime.objc_release(image);
        }
    }
}
