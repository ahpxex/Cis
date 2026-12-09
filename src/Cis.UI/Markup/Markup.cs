using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// The control functions an app builds its interface with: <c>using static Cis.UI.Markup;</c>, then
/// <c>Button("Save", style: ButtonStyle.Accent, onClick: save)</c>. Each makes its element, adds it to the panel or slot the
/// enclosing <see cref="Content"/> block builds, and returns it.
/// </summary>
/// <remarks>
/// <para>
/// A component is a method that calls these functions. It runs once: its locals are its state, and what changes later
/// is bound, not rebuilt. A parameter that changes takes a signal or <see cref="Bind{T}"/>; the main content of a
/// label or button takes a function directly; parts that come and go are <see cref="Show"/> and
/// <see cref="For{T}(Func{IEnumerable{T}}, Action{T}, Func{T, object}?)"/>.
/// </para>
/// <para>
/// Every element function takes the same common parameters after its own (size, margin and padding, alignment, look,
/// state, accessibility, and where the element goes in its parent panel); one left out leaves the element's default.
/// </para>
/// </remarks>
public static partial class Markup
{
    /// <summary>
    /// Sets what every element function takes. Runs after the element was placed in its parent, since where it goes
    /// there (its cell, in a grid) is the parent's.
    /// </summary>
    internal static void ApplyCommon(
        Element element,
        float? width,
        float? height,
        float? minWidth,
        float? maxWidth,
        float? minHeight,
        float? maxHeight,
        Thickness? margin,
        Thickness? padding,
        Alignment? horizontalAlignment,
        Alignment? verticalAlignment,
        BrushValue? foreground,
        BrushValue? background,
        BrushValue? borderBrush,
        float? borderWidth,
        CornerRadius? cornerRadius,
        Prop<float>? opacity,
        bool? clipToBounds,
        Prop<Theme>? theme,
        Prop<bool>? visible,
        Prop<bool>? enabled,
        bool? focusable,
        bool autoFocus,
        Action<PointerEventArgs>? onPointerDown,
        Action<PointerEventArgs>? onPointerMove,
        Action<PointerEventArgs>? onPointerUp,
        Action? onPointerEnter,
        Action? onPointerLeave,
        Action<KeyEventArgs>? onKeyDown,
        Action<KeyEventArgs>? onKeyUp,
        Action? onGotFocus,
        Action? onLostFocus,
        Prop<string>? accessibilityLabel,
        AccessibilityRole? accessibilityRole,
        bool? accessibilityHidden,
        int? row,
        int? column,
        int? rowSpan,
        int? columnSpan)
    {
        if (width is { } w) element.Width = w;
        if (height is { } h) element.Height = h;
        if (minWidth is { } minW) element.MinWidth = minW;
        if (maxWidth is { } maxW) element.MaxWidth = maxW;
        if (minHeight is { } minH) element.MinHeight = minH;
        if (maxHeight is { } maxH) element.MaxHeight = maxH;
        if (margin is { } m) element.Margin = m;
        if (padding is { } p) element.Padding = p;
        if (horizontalAlignment is { } ha) element.HorizontalAlignment = ha;
        if (verticalAlignment is { } va) element.VerticalAlignment = va;
        foreground?.Apply(element, static (e, v) => e.Foreground = v);
        background?.Apply(element, static (e, v) => e.Background = v);
        borderBrush?.Apply(element, static (e, v) => e.BorderBrush = v);
        if (borderWidth is { } bw) element.BorderWidth = bw;
        if (cornerRadius is { } cr) element.CornerRadius = cr;
        opacity?.Apply(element, static (e, v) => e.Opacity = v);
        if (clipToBounds is { } clip) element.ClipToBounds = clip;
        theme?.Apply(element, static (e, v) => e.Theme = v);
        visible?.Apply(element, static (e, v) => e.IsVisible = v);
        enabled?.Apply(element, static (e, v) => e.IsEnabled = v);
        if (focusable is { } f) element.Focusable = f;
        if (autoFocus) Builder.FocusWhenBuilt(element);
        if (onPointerDown is not null) element.PointerDown += onPointerDown;
        if (onPointerMove is not null) element.PointerMove += onPointerMove;
        if (onPointerUp is not null) element.PointerUp += onPointerUp;
        if (onPointerEnter is not null) element.PointerEnter += onPointerEnter;
        if (onPointerLeave is not null) element.PointerLeave += onPointerLeave;
        if (onKeyDown is not null) element.KeyDown += onKeyDown;
        if (onKeyUp is not null) element.KeyUp += onKeyUp;
        if (onGotFocus is not null) element.GotFocus += onGotFocus;
        if (onLostFocus is not null) element.LostFocus += onLostFocus;
        accessibilityLabel?.Apply(element, static (e, v) => e.AccessibilityLabel = v);
        if (accessibilityRole is { } role) element.AccessibilityRole = role;
        if (accessibilityHidden is { } hidden) element.IsAccessibilityHidden = hidden;
        if (row is not null || column is not null || rowSpan is not null || columnSpan is not null)
        {
            PlaceInCell(element, new GridCell(row ?? 0, column ?? 0, rowSpan ?? 1, columnSpan ?? 1));
        }
    }

    private static void PlaceInCell(Element element, GridCell cell)
    {
        if (element.Parent is not Grid grid)
        {
            throw new InvalidOperationException(
                $"row: and column: place an element in a Grid, but this {element.GetType().Name} is in {element.Parent?.GetType().Name ?? "no panel"}.");
        }
        grid.SetCell(element, cell.Row, cell.Column, cell.RowSpan, cell.ColumnSpan);
    }
}
