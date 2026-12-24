using Cis.Graphics;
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
/// <para>
/// A function has the name of the element type it makes, and C# reads a name in some patterns as a value before a
/// type: with this class imported, <c>e is not TextBox</c>, <c>e is TextBox or Label</c>, a switch arm
/// <c>TextBox =&gt; ...</c> and <c>case TextBox:</c> find the function and don't compile, where <c>e is TextBox</c>,
/// <c>e is TextBox box</c>, <c>as</c>, casts and <c>typeof</c> find the type. Write the type's full name in the
/// former (<c>e is not Cis.UI.TextBox</c>). An app rarely needs to: what a handler asks of the element a key goes to
/// has its own answer, such as <see cref="KeyEventArgs.IsTextInputActive"/>.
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
        Prop<float>? width,
        Prop<float>? height,
        Prop<float>? minWidth,
        Prop<float>? maxWidth,
        Prop<float>? minHeight,
        Prop<float>? maxHeight,
        ThicknessValue? margin,
        ThicknessValue? padding,
        Prop<Alignment>? horizontalAlignment,
        Prop<Alignment>? verticalAlignment,
        BrushValue? foreground,
        BrushValue? background,
        BrushValue? borderBrush,
        Prop<float>? borderWidth,
        CornerRadiusValue? cornerRadius,
        Prop<BoxShadow>? shadow,
        Prop<float>? opacity,
        Prop<bool>? clipToBounds,
        bool mayOverflow,
        Prop<Theme>? theme,
        Prop<bool>? visible,
        Prop<bool>? enabled,
        bool? focusable,
        bool? focusOnPress,
        Prop<PointerCursor>? cursor,
        bool? scalesText,
        TouchDrags? touchDrags,
        bool movesWindow,
        bool autoFocus,
        bool modal,
        FocusBinding? focused,
        Action<PointerEventArgs>? onPointerDown,
        Action<PointerEventArgs>? onPointerMove,
        Action<PointerMotionEventArgs>? onPointerMotion,
        Action<PointerEventArgs>? onPointerUp,
        Action? onPointerEnter,
        Action? onPointerLeave,
        Action<KeyEventArgs>? onKeyDown,
        Action<KeyEventArgs>? onKeyUp,
        Action? onGotFocus,
        Action? onLostFocus,
        Action<DragEventArgs>? onDragOver,
        Action? onDragLeave,
        Action<DragEventArgs>? onDrop,
        Func<DragData?>? dragSource,
        Action<EditCommandEventArgs>? onEditCommand,
        Prop<string>? toolTip,
        Content? contextMenu,
        Prop<string>? accessibilityLabel,
        AccessibilityRole? accessibilityRole,
        bool? accessibilityHidden,
        Prop<bool>? accessibilitySelected,
        int? row,
        int? column,
        int? rowSpan,
        int? columnSpan,
        float? grow,
        float? shrink)
    {
        width?.Apply(element, static (e, v) => e.Width = v);
        height?.Apply(element, static (e, v) => e.Height = v);
        minWidth?.Apply(element, static (e, v) => e.MinWidth = v);
        maxWidth?.Apply(element, static (e, v) => e.MaxWidth = v);
        minHeight?.Apply(element, static (e, v) => e.MinHeight = v);
        maxHeight?.Apply(element, static (e, v) => e.MaxHeight = v);
        margin?.Apply(element, static (e, v) => e.Margin = v);
        padding?.Apply(element, static (e, v) => e.Padding = v);
        horizontalAlignment?.Apply(element, static (e, v) => e.HorizontalAlignment = v);
        verticalAlignment?.Apply(element, static (e, v) => e.VerticalAlignment = v);
        foreground?.Apply(element, static (e, v) => e.Foreground = v);
        background?.Apply(element, static (e, v) => e.Background = v);
        borderBrush?.Apply(element, static (e, v) => e.BorderBrush = v);
        borderWidth?.Apply(element, static (e, v) => e.BorderWidth = v);
        cornerRadius?.Apply(element, static (e, v) => e.CornerRadius = v);
        shadow?.Apply(element, static (e, v) => e.Shadow = v.IsVisible ? v : null);
        opacity?.Apply(element, static (e, v) => e.Opacity = v);
        clipToBounds?.Apply(element, static (e, v) => e.ClipToBounds = v);
        if (mayOverflow) element.MayOverflow = true;
        theme?.Apply(element, static (e, v) => e.Theme = v);
        visible?.Apply(element, static (e, v) => e.IsVisible = v);
        enabled?.Apply(element, static (e, v) => e.IsEnabled = v);
        if (focusable is { } f) element.Focusable = f;
        if (focusOnPress is { } onPress) element.FocusOnPress = onPress;
        cursor?.Apply(element, static (e, v) => e.Cursor = v);
        if (scalesText is { } scales) element.ScalesText = scales;
        if (touchDrags is { } drags) element.TouchDrags = drags;
        if (movesWindow) element.MovesWindow = true;
        if (autoFocus) Builder.FocusWhenBuilt(element);
        if (modal) element.IsModal = true;
        focused?.Attach(element);
        if (onPointerDown is not null) element.PointerDown += onPointerDown;
        if (onPointerMove is not null) element.PointerMove += onPointerMove;
        if (onPointerMotion is not null) element.PointerMotion += onPointerMotion;
        if (onPointerUp is not null) element.PointerUp += onPointerUp;
        if (onPointerEnter is not null) element.PointerEnter += onPointerEnter;
        if (onPointerLeave is not null) element.PointerLeave += onPointerLeave;
        if (onKeyDown is not null) element.KeyDown += onKeyDown;
        if (onKeyUp is not null) element.KeyUp += onKeyUp;
        if (onGotFocus is not null) element.GotFocus += onGotFocus;
        if (onLostFocus is not null) element.LostFocus += onLostFocus;
        if (onDragOver is not null) element.DragOver += onDragOver;
        if (onDragLeave is not null) element.DragLeave += onDragLeave;
        if (onDrop is not null) element.Drop += onDrop;
        if (dragSource is not null) element.DragSource = dragSource;
        if (onEditCommand is not null) element.EditCommandRequested += onEditCommand;
        toolTip?.Apply(element, static (e, v) => e.ToolTip = v);
        if (contextMenu is not null) element.ContextMenu = MenuMaker(contextMenu, Builder.ThemeFor(theme), Builder.Target.Window, Builder.Target.Values);
        accessibilityLabel?.Apply(element, static (e, v) => e.AccessibilityLabel = v);
        if (accessibilityRole is { } role) element.AccessibilityRole = role;
        if (accessibilityHidden is { } hidden) element.IsAccessibilityHidden = hidden;
        accessibilitySelected?.Apply(element, static (e, v) => e.IsAccessibilitySelected = v);
        if (row is not null || column is not null || rowSpan is not null || columnSpan is not null)
        {
            PlaceInCell(element, new GridCell(row ?? 0, column ?? 0, rowSpan ?? 1, columnSpan ?? 1));
        }
        if (grow is not null || shrink is not null) PlaceInFlex(element, grow, shrink);
    }

    private static void PlaceInFlex(Element element, float? grow, float? shrink)
    {
        if (element.Parent is not Flex flex)
        {
            throw new InvalidOperationException(
                $"grow: and shrink: size an element in a Flex, but this {element.GetType().Name} is in {element.Parent?.GetType().Name ?? "no panel"}.");
        }
        if (grow is { } g) flex.SetGrow(element, g);
        if (shrink is { } s) flex.SetShrink(element, s);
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
