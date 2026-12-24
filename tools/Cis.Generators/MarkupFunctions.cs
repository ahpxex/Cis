using System.Globalization;
using System.Text;

namespace Cis.Generators;

/// <summary>
/// Generates <c>src/Cis.UI/Markup/Markup.g.cs</c>: the control functions of <c>Cis.UI.Markup</c>, each with its own
/// parameters followed by the parameters every element function takes, written out once here so they stay the same
/// everywhere. The functions only forward: what each control does with its own parameters is in Markup.Controls.cs,
/// and what the common ones do is <c>Markup.ApplyCommon</c>.
/// </summary>
/// <remarks>
/// Each function makes its element with the factory given here, adds it to the block being built, applies the common
/// parameters (after adding, since where the element goes in its parent is the parent's), then builds its own block,
/// if it has one, with <c>BuildContent</c>, in the element's theme (its own <c>theme:</c>, else the enclosing block's). Every function is marked
/// <c>[RequiresContentBlock]</c>, and a parameter of another delegate type than <c>Content</c> that is run as a block
/// <c>[ContentBlock]</c>, for the analyzers in <c>src/Cis.Analyzers</c>. Run it after changing what is here:
/// <code>dotnet run -c Release --project tools/Cis.Generators -- markup-functions</code>
/// </remarks>
internal static class MarkupFunctions
{
    /// <summary>Where the generated file goes, in the repository.</summary>
    public const string OutputPath = "src/Cis.UI/Markup/Markup.g.cs";

    /// <summary>A parameter: its declaration as written in the signature, and what it does.</summary>
    private sealed record Param(string Declaration, string Doc)
    {
        public string Name => Declaration.Split('=')[0].Trim().Split(' ')[^1];
    }

    /// <summary>
    /// An element function: what it returns, its own parameters, the expression that makes the element (from the own
    /// parameters but the blocks that build its children), and the statement that builds those once the element is in
    /// place: <c>BuildContent</c> of <c>content</c> without one.
    /// </summary>
    /// <remarks>A generic function names its type parameters after its name (<c>VirtualList&lt;T&gt;</c>), each described in <c>TypeParameters</c>.</remarks>
    private sealed record Function(string Name, string Returns, string Summary, string Factory, Param[] Own, string? Build = null,
        (string Name, string Doc)[]? TypeParameters = null);

    private static readonly Param[] s_common =
    [
        new("Prop<float>? width = null", "A width of its own; without one, the width the content asks for or the slot gives."),
        new("Prop<float>? height = null", "A height of its own; without one, the height the content asks for or the slot gives."),
        new("Prop<float>? minWidth = null", "The least width."),
        new("Prop<float>? maxWidth = null", "The most width."),
        new("Prop<float>? minHeight = null", "The least height."),
        new("Prop<float>? maxHeight = null", "The most height."),
        new("ThicknessValue? margin = null", "Space around the element, outside its bounds: <c>16</c>, <c>new Thickness(20, 12)</c> or each side."),
        new("ThicknessValue? padding = null", "Space between the element's border and its content."),
        new("Prop<Alignment>? horizontalAlignment = null", "Where the element sits across the width its parent gives it."),
        new("Prop<Alignment>? verticalAlignment = null", "Where the element sits across the height its parent gives it."),
        new("BrushValue? foreground = null", "The brush of text and icons in the element and its subtree; without one, the ancestors', else the theme's."),
        new("BrushValue? background = null", "What fills the element's bounds under its content."),
        new("BrushValue? borderBrush = null", "The border's brush, drawn if <paramref name=\"borderWidth\"/> isn't zero."),
        new("Prop<float>? borderWidth = null", "The border's width, inside the bounds."),
        new("CornerRadiusValue? cornerRadius = null", "The radii of the background's, the border's, the shadow's and the clip's corners."),
        new("Prop<BoxShadow>? shadow = null", "The shadow the element's bounds cast, under its background and, as in CSS, left out inside the bounds: <c>new BoxShadow(color, 0, 4, 12)</c> (offset, blur, spread). <c>default</c>, or a transparent color, casts none."),
        new("Prop<float>? opacity = null", "How opaque the element and its subtree are, as one group: 0 to 1."),
        new("Prop<bool>? clipToBounds = null", "Whether what runs past the element's bounds is cut there."),
        new("bool mayOverflow = false", "Says the element is meant to reach outside the room its parent gives it (a badge over a corner, text shown cut off by a clip), so the layout audit doesn't report it; say why beside it."),
        new("Prop<Theme>? theme = null", "The theme of the element and its subtree."),
        new("Prop<bool>? visible = null", "Whether the element is shown: hidden, it takes no space, draws nothing and gets no input."),
        new("Prop<bool>? enabled = null", "Whether the element and its subtree take input; controls draw themselves dimmed when not."),
        new("bool? focusable = null", "Whether the element takes focus, from Tab or a click."),
        new("bool? focusOnPress = null", "Whether a press on the element (where nothing nearer takes focus) moves focus; false leaves it where it is, as a toolbar's buttons do on the Mac. Tab still reaches the element."),
        new("Prop<PointerCursor>? cursor = null", "The mouse pointer over the element and what is in it with none of its own: <c>PointerCursor.PointingHand</c> over what a press follows, <c>Grab</c> over what a drag takes hold of, an image of the app's (<c>PointerCursor.FromImage</c>), or <c>Hidden</c>; without one, its parent's (a text box's is the I-beam)."),
        new("bool? scalesText = null", "Whether text in the element and its subtree grows with the user's text size (<c>Window.TextScale</c>), as it does without one where its parent's does: false keeps the sizes given, for text that is part of a drawing (a glyph used as an icon, digits fitted to a fixed dial) rather than text to read."),
        new("TouchDrags? touchDrags = null", "Which drags of a finger on a touch screen the element (or what is in it) takes for itself rather than letting them scroll what is around it: <c>TouchDrags.Any</c> for a canvas drawn on, <c>Horizontal</c> for something dragged across in a list that scrolls down, <c>AfterHold</c> for what drags once the finger has rested on it. Without one, the element's own (a slider's across, a text box's after a hold, none for most)."),
        new("bool movesWindow = false", "Makes the element where the user moves a window without a title bar from (<c>TitleBarStyle.None</c>, <c>Window.Borderless</c>), or an overlaid one's strip: a press on it, or on what is in it that doesn't take presses itself, drags the window."),
        new("bool autoFocus = false", "Focuses the element once the outermost block making it is built, if it can take focus then (it is in a window, shown and enabled)."),
        new("bool modal = false", "Makes the element modal while it is shown: Tab and focus stay inside it, and assistive technology reads only it, as a dialog. Focus goes back where it was when it goes."),
        new("FocusBinding? focused = null", "Ties focus to a value of a signal (<c>focus.Is(Field.Name)</c>): the element takes focus when the signal holds the value, and the signal holds it while the element has focus."),
        new("Action<PointerEventArgs>? onPointerDown = null", "Called when a pointer goes down on the element or a descendant; <c>ClickCount</c> tells a double click. Setting <c>Handled</c> stops it there."),
        new("Action<PointerEventArgs>? onPointerMove = null", "Called when a pointer moves over the element or a descendant, or anywhere while it holds the pointer's capture."),
        new("Action<PointerMotionEventArgs>? onPointerMotion = null", "Called with how far the mouse moved while the pointer is locked for the element or a descendant (<c>e.LockPointer</c> on a press, or <c>Window.LockPointer</c>)."),
        new("Action<PointerEventArgs>? onPointerUp = null", "Called when a pointer goes up over the element or a descendant, or anywhere while it holds the pointer's capture."),
        new("Action? onPointerEnter = null", "Called when a pointer comes over the element or a descendant, where none was; makes the element hit-testable across its bounds."),
        new("Action? onPointerLeave = null", "Called when the last pointer over the element and its descendants leaves them; not when the element leaves the tree."),
        new("Action<KeyEventArgs>? onKeyDown = null", "Called when a key goes down while the element or a descendant has focus, before a text box turns it into an edit; setting <c>Handled</c> stops it there."),
        new("Action<KeyEventArgs>? onKeyUp = null", "Called when a key goes up while the element or a descendant has focus."),
        new("Action? onGotFocus = null", "Called when the element gets keyboard focus."),
        new("Action? onLostFocus = null", "Called when focus moves away from the element, or its window stops being the one the user works in; not when it loses focus by leaving the tree."),
        new("Action<DragEventArgs>? onDragOver = null", "Called as a drag (files, text, a link, the app's own kinds; from another app or this one) comes and moves over the element or a descendant that didn't take it: set <c>Effect</c> (<c>DropEffects.Copy</c>) to take a drop there, which the pointer shows. Its kinds are known (<c>Formats</c>, <c>HasData</c>, <c>LocalData</c>), what it carries only at the drop; makes the element hit-testable across its bounds."),
        new("Action? onDragLeave = null", "Called when the drag the element was last asked of (<paramref name=\"onDragOver\"/>) moves where it isn't asked, leaves, is dropped or given up: for putting away what shows it as a place to drop."),
        new("Action<DragEventArgs>? onDrop = null", "Called when a drag is dropped on the element or a descendant that didn't take it: <c>Content</c> holds what it carries (<c>Files</c> the files), <c>LocalData</c> the app's own object; set <c>Effect</c> to take it. Makes the element hit-testable across its bounds."),
        new("Func<DragData?>? dragSource = null", "Makes what the element drags when the user presses on it (or on what is in it that doesn't take the pointer itself) and moves a few points: what other apps read of it (<c>Content</c>), the app's own object for its own drops (<c>LocalData</c>), and what to do once dropped (<c>Completed</c>); the system shows a picture of the element as it goes. Null from it drags nothing that time."),
        new("Action<EditCommandEventArgs>? onEditCommand = null", "Called with a command of the Edit menu (Copy, Paste, Select All...), chosen or by its shortcut, while the element or a descendant that didn't take it has focus and no text is being edited: set <c>Handled</c> where the element takes it, so the menu enables it, and do it when <c>Performs</c> (false while the menu only asks)."),
        new("Prop<string>? toolTip = null", "A few words on what the element does, shown beside the mouse pointer once it has rested on the element (or on what is in it with none of its own), and read by assistive technology as the element's help. The keyboard doesn't show it, as on macOS and Windows."),
        new("[ContentBlock] Content? contextMenu = null", "The block that builds the element's context menu (its <c>MenuItem</c>s and <c>MenuSeparator</c>s), each time the user asks for it on the element or what is in it with none of its own: a secondary press (a right click; a Control-click on Apple platforms) where the pointer pressed, Shift+F10 or the Menu key under where focus is, or assistive technology's Show Menu."),
        new("Prop<string>? accessibilityLabel = null", "What assistive technology reads the element as."),
        new("AccessibilityRole? accessibilityRole = null", "What the element is to assistive technology (a drawing that shows something is an <c>Image</c>)."),
        new("bool? accessibilityHidden = null", "Hides the element and its subtree from assistive technology: for what only decorates."),
        new("Prop<bool>? accessibilitySelected = null", "Whether assistive technology reads the element as the chosen one among its siblings: the page shown, the list or color picked, the row selected. Give it wherever the choice shows by look alone."),
        new("int? row = null", "In a <c>Grid</c>, the row of the element's cell, from 0."),
        new("int? column = null", "In a <c>Grid</c>, the column of the element's cell, from 0."),
        new("int? rowSpan = null", "In a <c>Grid</c>, how many rows the element spans."),
        new("int? columnSpan = null", "In a <c>Grid</c>, how many columns the element spans."),
        new("float? grow = null", "In a <c>Flex</c> (a <c>StackPanel</c> is one), how much of the room left over on its line the element takes, as a share among those that grow: 0 for none (the default, but 1 for a <c>Spacer</c>)."),
        new("float? shrink = null", "In a <c>Flex</c>, how much the element gives up when its line is too long, as a share among those that shrink weighted by their lengths: 1 (the default, but 0 in a <c>StackPanel</c>) as the others do, 0 to keep its length."),
    ];

    private static readonly Param s_content = new("Content? content = null", "The block that builds the element's children.");

    private static readonly string s_followEnd =
        "Whether, scrolled to the bottom, it stays at the bottom as the content grows (a log, a console): scrolled up, it stays where it is, and follows again once back at the bottom.";

    private static readonly Param[] s_labelText =
    [
        new("FontDescription? font = null", "The font; the theme's without one."),
        new("Prop<float>? fontSize = null", "The size of the text, in logical units."),
        new("Prop<float>? fontWeight = null", "The weight of the text: 400 regular, 700 bold."),
        new("TextAlignment? textAlignment = null", "Where lines sit between the label's edges."),
        new("TextWrapping? wrapping = null", "Whether lines break to fit the width."),
        new("Prop<int>? maxLines = null", "The most lines shown: text that needs more is cut short, with an ellipsis at the end of the last; all of them without one."),
        new("Prop<int>? minLines = null", "The fewest lines the label takes room for, so labels with less text stand as tall as those with more: two-line titles over tiles keep what is under them level."),
        new("Prop<LabelStyle>? style = null", "Which of the theme's text colors it draws in without a <paramref name=\"foreground\"/>: <c>Standard</c>, or <c>Secondary</c> for text of less importance (a setting's description), which still turns the disabled color while disabled."),
    ];

    private static readonly Function[] s_functions =
    [
        new("Box", "Box",
            "A panel that draws its children over one another, each placed by its own alignment: a background, border and padding around content, or layers.",
            "new Box()", [s_content]),
        new("StackPanel", "StackPanel", "A <c>Flex</c> set up as a stack: its children one after another, down (the default) or across, each at the length it asks for (they don't shrink unless given <c>shrink:</c>).",
            "NewStackPanel(orientation, spacing)",
            [
                new("Orientation orientation = Orientation.Vertical", "Down (vertical) or across (horizontal)."),
                new("Prop<float>? spacing = null", "The space between children."),
                s_content,
            ]),
        new("Flex", "Flex",
            "A panel that lays its children out as CSS's flexbox does: along a row (or a column), wrapping if asked, each child growing into the room left over by its <c>grow:</c> or shrinking when there isn't enough by its <c>shrink:</c>; a <c>Spacer</c> pushes what follows it to the far end.",
            "NewFlex(orientation, wrap, justify, alignItems, spacing, lineSpacing)",
            [
                new("Orientation orientation = Orientation.Horizontal", "Across in a row (the default, as in CSS), or down in a column."),
                new("bool wrap = false", "Whether children that don't fit on a line go on to the next."),
                new("Prop<FlexJustify>? justify = null", "Where the children go along a line with room over: together at the start (the default), middle or end, or spread out."),
                new("Prop<Alignment>? alignItems = null", "Where children whose own alignment across the line is the default (stretch) are placed across it: stretched (the default), or at the start, middle or end."),
                new("Prop<float>? spacing = null", "The space between neighboring children on a line."),
                new("Prop<float>? lineSpacing = null", "The space between wrapped lines."),
                s_content,
            ]),
        new("Spacer", "Spacer",
            "Empty room that in a <c>Flex</c> grows into what is left on its line, pushing what follows it to the far end: buttons to the right of a toolbar, a footer to the bottom of a card.",
            "new Spacer()", []),
        new("Grid", "Grid",
            "A panel that puts its children in the cells of rows and columns; each child names its cell with <c>row:</c> and <c>column:</c>.",
            "NewGrid(columns, rows, columnSpacing, rowSpacing)",
            [
                new("IReadOnlyList<GridLength>? columns = null", "The columns' widths: <c>Auto</c> for the content's, <c>Fill()</c> or <c>Fill(2)</c> for a share of what is left, or a number. None is one column that fills."),
                new("IReadOnlyList<GridLength>? rows = null", "The rows' heights, as <paramref name=\"columns\"/> has widths."),
                new("float columnSpacing = 0", "The space between columns."),
                new("float rowSpacing = 0", "The space between rows."),
                s_content,
            ]),
        new("ScrollView", "ScrollView", "Shows one element, scrolling it when it is larger than the view.",
            "NewScrollView(horizontal, vertical, minContentWidth, followEnd)",
            [
                new("bool horizontal = false", "Whether it scrolls across."),
                new("bool vertical = true", "Whether it scrolls down."),
                new("float? minContentWidth = null", "Scrolling across, the least width the content is laid out at: as wide as the view until the view is narrower, then this wide and scrolled, as a web page with a least width; without one, as wide as the content asks for."),
                new("bool followEnd = false", s_followEnd),
                new("Content? content = null", "The block that builds the one element it shows."),
            ]),
        new("SplitView", "SplitView",
            "Two panes side by side (or one above the other) and a divider between them that the user drags, or moves with the arrow keys, to share the room. Give it an accessibilityLabel: its divider reads it out.",
            "NewSplitView(orientation, position, minFirst, minSecond, fixedPane, onPositionChanged, onDraggingChanged)",
            [
                new("Orientation orientation = Orientation.Horizontal", "<c>Horizontal</c> for the panes side by side, <c>Vertical</c> for one above the other."),
                new("Binding<float>? position = null", "The length along the split of the pane <c>fixedPane</c> names (the first, by default): a signal binds both ways (it follows the user's drags, and setting it moves the divider); a plain value is where it starts. Half the room without one. Laid out, it is kept within the least lengths, without changing."),
                new("Prop<float>? minFirst = null", "The least length of the first pane."),
                new("Prop<float>? minSecond = null", "The least length of the second pane."),
                new("SplitPane fixedPane = SplitPane.First", "The pane the position is the length of, which keeps its length as the split view grows and shrinks: <c>Second</c> for a drawer under a document."),
                new("Action<float>? onPositionChanged = null", "Called with the position whenever it changes."),
                new("Action<bool>? onDraggingChanged = null", "Called with true as the user starts dragging the divider and false as the drag ends, so that the positions between are steps of one drag."),
                new("Content? first = null", "The block that builds the first pane: left, or top."),
                new("Content? second = null", "The block that builds the second pane: right, or bottom."),
            ],
            "BuildPanes(element, first, second, theme);"),
        new("VirtualList", "VirtualList",
            "A list of many rows of one height that makes only the rows in view, reusing them as it scrolls: a row is given the index of the item it shows, which changes. With an item width, a grid of tiles, as many to a row as fit.",
            "NewVirtualList(count, template, rowHeight, itemWidth, columnSpacing, itemKey, minRowWidth, followEnd, theme)",
            [
                new("Prop<int> count", "How many items there are."),
                new("[ContentBlock] Action<IReadOnlySignal<int>> template", "Builds a row (one element) showing the item whose index the signal holds."),
                new("float? rowHeight = null", "The height of every row; without one, the height the rows ask for at the width they get (the tallest of those made), so rows that keep to set lines (<c>minLines:</c>) need no height worked out by hand."),
                new("float? itemWidth = null", "The least width of an item, to put as many in a row as fit (sharing the width left over), as a grid of tiles; without one, an item to a row."),
                new("float columnSpacing = 0", "The space between the items of a row, when there are several."),
                new("Func<int, object?>? itemKey = null", "What stands for the item at an index (the item, or an id it holds): a row that keeps its index but shows another item (one inserted above it) is then a new item to assistive technology. Without one, items stay at their indices."),
                new("float? minRowWidth = null", "The least width of a row: in a narrower list the rows keep it and the list scrolls across. Without one, rows are as wide as the list."),
                new("bool followEnd = false", s_followEnd),
            ]),
        new("VirtualList<T>", "VirtualList<T>",
            "A list of the items of a reactive list that makes only the rows in view, reusing them as it scrolls: a row is given a signal of the item it shows. It follows the list change by change: an item inserted, removed or moved shifts the rows below it, which keep their items, so only rows coming into view and those whose item was replaced show another. With an item width, a grid of tiles, as many to a row as fit.",
            "NewVirtualList(items, template, rowHeight, itemWidth, columnSpacing, itemKey, minRowWidth, followEnd, theme)",
            [
                new("ReactiveList<T> items", "The items, followed until the list goes."),
                new("[ContentBlock] Action<IReadOnlySignal<T>> template", "Builds a row (one element) showing the item the signal holds."),
                new("float? rowHeight = null", "The height of every row; without one, the height the rows ask for at the width they get (the tallest of those made), so rows that keep to set lines (<c>minLines:</c>) need no height worked out by hand."),
                new("float? itemWidth = null", "The least width of an item, to put as many in a row as fit (sharing the width left over), as a grid of tiles; without one, an item to a row."),
                new("float columnSpacing = 0", "The space between the items of a row, when there are several."),
                new("Func<T, object?>? itemKey = null", "What stands for an item (an id it holds): a row whose item is replaced by one with the same key stays the same item to assistive technology. The item itself without one."),
                new("float? minRowWidth = null", "The least width of a row: in a narrower list the rows keep it and the list scrolls across. Without one, rows are as wide as the list."),
                new("bool followEnd = false", s_followEnd),
            ],
            TypeParameters: [("T", "The type of the items.")]),
        new("ListBox<T>", "ListBox<T>",
            "A scrolling list of items to pick from, one or many: rows made only in view, as a virtual list's, the items selected filled with the theme's selection. One stop for Tab: the arrow keys, Page Up and Down, Home and End move and select (Shift extends a run when selecting many), Space selects, the shortcut modifier with A selects all; a double click or Enter activates. The selection is kept by item, so items coming and going around it leave it be. Give it an accessibilityLabel.",
            "NewListBox(items, template, selected, selection, multiple, itemKey, onActivate, rowHeight, theme)",
            [
                new("ReactiveList<T> items", "The items, followed until the list goes."),
                new("[ContentBlock] Action<IReadOnlySignal<T>> template", "Builds what a row shows (one element) for the item the signal holds; the row pads it and draws the selection."),
                new("Signal<T>? selected = null", "The item chosen last (the one selected, selecting one at a time): it is selected alone when set to one of the items, and set when the user chooses one. Nothing is selected while it holds none of them; it keeps what it holds when the selection is cleared."),
                new("ReactiveList<T>? selection = null", "Every item selected, in the order selected: followed as the app changes it, and set as the user selects."),
                new("Prop<bool>? multiple = null", "Whether any number of items can be selected at once, rather than one at most."),
                new("Func<T, object?>? itemKey = null", "What stands for an item (an id it holds): the selection is kept by it, and a row whose item is replaced by one with the same key stays the same item to assistive technology. The item itself without one."),
                new("Action<T>? onActivate = null", "Called with an item when the user activates it: a double click, or Enter."),
                new("float? rowHeight = null", "The height of every row; without one, the height the rows ask for."),
            ],
            TypeParameters: [("T", "The type of the items.")]),
        new("Table<T>", "Table<T>",
            "Items in rows, each told in the same columns under a row of headings, as a file list with its name, size and date: a list box (rows made only in view, selected one or many, kept by item) whose rows are a cell for each column. The user drags the divider after a heading to resize its column, and presses a sortable heading to sort by it (the app reorders the items as <paramref name=\"sort\"/> says). Columns together wider than the table scroll across, the headings with them. The rows are one stop for Tab and the headings another (Left and Right move among them, Space sorts, Option with Left and Right resizes, Down goes to the rows). Give it an accessibilityLabel.",
            "NewTable(items, columns, selected, selection, multiple, itemKey, onActivate, sort, rowHeight, theme)",
            [
                new("ReactiveList<T> items", "The items, followed until the table goes."),
                new("IReadOnlyList<TableColumn<T>> columns", "The columns, in order, made with Column: at least one, their keys unique."),
                new("Signal<T>? selected = null", "The item chosen last (the one selected, selecting one at a time): it is selected alone when set to one of the items, and set when the user chooses one."),
                new("ReactiveList<T>? selection = null", "Every item selected, in the order selected: followed as the app changes it, and set as the user selects."),
                new("Prop<bool>? multiple = null", "Whether any number of items can be selected at once, rather than one at most."),
                new("Func<T, object?>? itemKey = null", "What stands for an item (an id it holds): the selection is kept by it. The item itself without one."),
                new("Action<T>? onActivate = null", "Called with an item when the user activates it: a double click, or Enter."),
                new("Binding<TableSort?>? sort = null", "Which column the rows are sorted by and which way, null for none: a signal binds both ways (it follows the user pressing a heading). The app sorts the items as it says."),
                new("float? rowHeight = null", "The height of every row; without one, the height the rows ask for."),
            ],
            TypeParameters: [("T", "The type of the items.")]),
        new("TreeView", "TreeView",
            "A hierarchy shown as an outline: rows indented by how deep their items lie, with a triangle beside those with children. The app keeps the hierarchy and which items are expanded, and gives the items showing, in order, by index; the tree asks it to expand and collapse them. Give it an accessibilityLabel.",
            "NewTreeView(count, template, level, expanded, itemKey, selected, onExpand, onHover, rowHeight, theme)",
            [
                new("Prop<int> count", "How many items show: those at the top, and those under items expanded."),
                new("[ContentBlock] Action<IReadOnlySignal<int>> template", "Builds what a row shows (one element, beside its indent and triangle) for the item whose index the signal holds."),
                new("Func<int, int>? level = null", "How deep the item at an index lies, 0 at the top; signals it reads are followed."),
                new("Func<int, bool?>? expanded = null", "Whether the item at an index shows its children (true), hides them (false) or has none (null); signals it reads are followed."),
                new("Func<int, object?>? itemKey = null", "What stands for the item at an index (the item, or an id it holds), so that a row showing another item at the same index (one expanded above it) reads as a new item."),
                new("Binding<int>? selected = null", "The index of the item selected, -1 for none: a signal binds both ways (it follows the user's clicks and keys); a read and a write keep the selection by the app's own key. Moved to another item, the tree scrolls to show it."),
                new("Action<int, bool>? onExpand = null", "Called with an index and true when the user asks to expand its item, false to collapse it."),
                new("Action<int>? onHover = null", "Called with the index of the item whose row the pointer moved over, and -1 when it left the rows."),
                new("float? rowHeight = null", "The height of every row; 24 without one."),
            ]),
        new("Paint", "Paint",
            "An element the app draws: <paramref name=\"draw\"/> is called whenever it is drawn, and again when a signal it read changes. It has no size of its own.",
            "new Paint(draw)",
            [new("Action<DrawingContext, Size> draw", "Draws the element in its own coordinates, given its size.")]),
        new("Image", "Image",
            "Shows a picture, sized to the space it has by <paramref name=\"stretch\"/>: a <c>Bitmap</c>, an <c>AnimatedBitmap</c>, which plays while it is in view, or an <c>SvgImage</c>, sharp at any size (<c>ImageDecoder.DecodeImage</c> gives whichever a file is). A bitmap's own size is its pixels over <paramref name=\"density\"/>; give one shrunk to the size it is shown at (<c>BitmapScaler</c>). Give it an <c>accessibilityLabel</c>, or <c>accessibilityHidden</c> if it only decorates.",
            "NewImage(source, stretch, density, playback)",
            [
                new("ImageValue source", "The picture, or a signal of it (null while there is none: only the background shows)."),
                new("Prop<Stretch>? stretch = null", "How the picture fits the space: <c>Uniform</c> (the default) whole, <c>UniformToFill</c> covering it, <c>Fill</c> stretched, <c>None</c> at its own size."),
                new("Prop<float>? density = null", "How many of a bitmap's pixels make a logical unit: 2 for a bitmap made for a 2× display."),
                new("Prop<ImagePlayback>? playback = null", "Whether an animated picture moves: <c>Automatic</c> (the default) unless the user asks for less motion, <c>Playing</c> even then, <c>Paused</c> at the frame shown."),
            ]),
        new("VideoView", "VideoView",
            "Shows video: a <paramref name=\"player\"/>'s (from <c>UseMediaPlayer</c>), drawn frame by frame while it plays, or the pictures of a <paramref name=\"source\"/> surface something else writes (a camera's), sized to the space by <paramref name=\"stretch\"/>; its own size is the video's, a pixel a logical unit. Give it a width where the layout shouldn't move before the first picture, and an <c>accessibilityLabel</c>.",
            "NewVideoView(player, source, stretch)",
            [
                new("Prop<MediaPlayer?>? player = null", "The player whose video it shows, or a signal of it."),
                new("Prop<VideoSurface?>? source = null", "A surface written elsewhere (a camera's) it shows while it has no player."),
                new("Prop<Stretch>? stretch = null", "How the video fits the space: <c>Uniform</c> (the default) whole, <c>UniformToFill</c> covering it, <c>Fill</c> stretched, <c>None</c> at its own size."),
            ]),
        new("WebView", "WebView",
            "Shows a web page (from <c>UseWebPage</c>) in the system's browser engine, over what the window draws; a picture of the page stands in while something of the window's covers it. It has no size of its own: give it one, or a place that fills it. Its accessible name is the page's title unless it has an <c>accessibilityLabel</c>. Where the system can show no pages, it offers to open the page in the user's browser.",
            "NewWebView(page)",
            [new("Prop<WebPage?> page", "The page it shows, or a signal of it; a page shows in one view at a time.")]),
        new("Separator", "Separator",
            "A thin line between things, across (the default) or down, in the theme's border color; inset it with a margin. Assistive technology skips it.",
            "NewSeparator(orientation, thickness)",
            [
                new("Orientation orientation = Orientation.Horizontal", "<c>Horizontal</c> for a line across, <c>Vertical</c> for one down."),
                new("Prop<float>? thickness = null", "How many points thick: 1 by default."),
            ]),
        new("Card", "Card",
            "A surface for things that belong together: the theme's surface color, edged in its border color, rounded and padded; a background, border, corner radius or padding given takes the place of each.",
            "new Card()", [s_content]),
        new("Group", "Group",
            "Rows that belong together, as settings and forms group them: in a card with an inset line between each row shown, under a heading and over a note if given. Its content builds the rows, usually <c>FormRow</c>s.",
            "NewGroup(header, footer)",
            [
                new("Prop<string>? header = null", "The heading over the rows, smaller and bolder than the text around it."),
                new("Prop<string>? footer = null", "A note under the rows, smaller and wrapped."),
                new("Content? content = null", "The block that builds the rows."),
            ]),
        new("FormRow", "FormRow",
            "A setting or a field in a row: its title (and, smaller, a description) on the left, the controls its content builds on the right, side by side. Name a control for assistive technology as the row is titled.",
            "NewFormRow(title, description)",
            [
                new("Prop<string> title", "What the setting is."),
                new("Prop<string>? description = null", "What it does, under the title in smaller secondary text, wrapped."),
                new("Content? content = null", "The block that builds the controls."),
            ]),
        new("NavigationList", "NavigationList",
            "A sidebar's list of places to go: its content builds <c>NavigationItem</c>s, under <c>NavigationHeader</c>s. One stop for Tab: the Up and Down arrows, Home and End go to another item and choose it. Give it an accessibilityLabel saying what it lists.",
            "new NavigationList()", [s_content]),
        new("NavigationItem<T>", "NavigationItem",
            "A place in a <c>NavigationList</c>: an icon in the accent color, its name and a count at the end, shown as chosen while <paramref name=\"selection\"/> holds <paramref name=\"value\"/>; pressing it (or going to it with the list's arrow keys) puts the value there. Its content builds what shows in place of the icon (a colored tile).",
            "NewNavigationItem(selection, value, text, icon, count, onChosen)",
            [
                new("Signal<T> selection", "The place shown: the item is chosen while it holds the value, and choosing the item sets it."),
                new("T value", "What choosing this item sets the selection to."),
                new("Prop<string> text", "The place's name."),
                new("Prop<VectorIcon?>? icon = null", "The icon before the name, in the accent color (<c>Icons</c> has some)."),
                new("Prop<int?>? count = null", "A count at the end (unread messages, items left), in the secondary color; null shows none."),
                new("Action? onChosen = null", "Called when the user chooses it, after the selection is set."),
                new("Content? content = null", "The block that builds what shows before the name in place of an icon."),
            ],
            TypeParameters: [("T", "The type of the places.")]),
        new("NavigationItem<T>", "NavigationItem",
            "A place in a <c>NavigationList</c>: an icon in the accent color, its name and a count at the end, shown as chosen while <paramref name=\"selection\"/> holds <paramref name=\"value\"/>; pressing it (or going to it with the list's arrow keys) puts the value there. Its content builds what shows in place of the icon (a colored tile).",
            "NewNavigationItem(selection, value, text, icon, count, onChosen)",
            [
                new("Binding<T> selection", "The place shown, as a read and a write (<c>new Binding&lt;T&gt;(read, write)</c>) where showing a place goes through the app's own steps: the item is chosen while the read gives the value (what it reads is followed), and choosing the item writes it. A plain value is refused: the items of a list share their selection."),
                new("T value", "What choosing this item sets the selection to."),
                new("Prop<string> text", "The place's name."),
                new("Prop<VectorIcon?>? icon = null", "The icon before the name, in the accent color (<c>Icons</c> has some)."),
                new("Prop<int?>? count = null", "A count at the end (unread messages, items left), in the secondary color; null shows none."),
                new("Action? onChosen = null", "Called when the user chooses it, after the selection is set."),
                new("Content? content = null", "The block that builds what shows before the name in place of an icon."),
            ],
            TypeParameters: [("T", "The type of the places.")]),
        new("NavigationHeader", "NavigationHeader",
            "A heading over some of a <c>NavigationList</c>'s items: small, bold, in the secondary color.",
            "NewNavigationHeader(text)",
            [
                new("Prop<string> text", "The heading."),
            ]),
        new("PageHeader", "PageHeader",
            "The top of a page: its title, large and bold, what the page is for under it in the secondary color, and at the trailing end what its content builds (what acts on the whole page), side by side.",
            "NewPageHeader(title, subtitle)",
            [
                new("Prop<string> title", "The page's title."),
                new("Prop<string>? subtitle = null", "What the page is for, under the title, wrapped."),
                new("Content? content = null", "The block that builds what goes at the trailing end."),
            ]),
        new("EmptyState", "EmptyState",
            "What a view says when it has nothing to show: centered, an icon in the secondary color, a title, a message kept to a readable width, and under them what its content builds (what gets the view going).",
            "NewEmptyState(title, message, icon)",
            [
                new("Prop<string>? title = null", "What is empty, in a word or a few."),
                new("Prop<string>? message = null", "What to do about it, or why it is so, in the secondary color."),
                new("VectorIcon? icon = null", "The icon over the title, 40 points across."),
                new("Content? content = null", "The block that builds what goes under the message, side by side."),
            ]),
        new("InfoBar", "InfoBar",
            "A notice in the page for as long as it holds (\"You're offline\"): a bar tinted by its <paramref name=\"style\"/>, with its icon, <paramref name=\"title\"/> in semibold, <paramref name=\"message\"/> folded to the width it is given, what its content builds under them (a button that gets the user going about it), and if <paramref name=\"closable\"/>, a button that closes it. Closed, it is hidden and takes no room; opened in a window, assistive technology reads it out, at once for an error. It reads as a group named by its title, or with none its message.",
            "NewInfoBar(title, message, style, isOpen, closable, onClosed)",
            [
                new("Prop<string>? title = null", "What it is about, in a few words, in semibold."),
                new("Prop<string>? message = null", "How things stand, or what to do about it."),
                new("Prop<NoticeStyle>? style = null", "What kind of notice it is, which picks its icon and tint: neutral (in the accent color) by default."),
                new("Binding<bool>? isOpen = null", "Whether it shows: a signal binds both ways (its close button sets it false); open without one."),
                new("Prop<bool>? closable = null", "Whether it ends in a button that closes it."),
                new("Action? onClosed = null", "Called when its close button has closed it."),
                new("Content? content = null", "The block that builds what goes under the message, side by side: what gets the user going about it."),
            ]),
        new("KeyValueList", "KeyValueList",
            "Facts in two columns: the keys of the <c>KeyValue</c> rows its content builds on the left in the secondary color, as wide as the widest (up to two fifths of the width), the values lined up beside them.",
            "NewKeyValueList(rowSpacing, columnSpacing)",
            [
                new("Prop<float>? rowSpacing = null", "The space between rows: 6 points by default."),
                new("Prop<float>? columnSpacing = null", "The space between the keys and the values: 12 points by default."),
                new("Content? content = null", "The block that builds the rows."),
            ]),
        new("KeyValue", "KeyValue",
            "A row of a <c>KeyValueList</c>: what a fact is, and what it is, wrapped; what its content builds goes under the value (a badge, a link).",
            "NewKeyValue(key, value)",
            [
                new("Prop<string> key", "What the fact is."),
                new("Prop<string>? value = null", "What it is."),
                new("Content? content = null", "The block that builds what goes under the value."),
            ]),
        new("Badge", "Badge",
            "A short piece of text in a pill (a count, a \"New\", a tag), smaller and bolder than the text around it and colored by <paramref name=\"style\"/>.",
            "NewBadge(text, style)",
            [
                new("Prop<string> text", "The text, or a signal of it."),
                new("Prop<BadgeStyle>? style = null", "<c>Neutral</c> (the default) quietly, <c>Accent</c> in the accent color, <c>Error</c> in the error color."),
            ]),
        new("Badge", "Badge",
            "A badge whose text follows <paramref name=\"text\"/>.",
            "NewBadge(text, style)",
            [
                new("Func<string> text", "Works out the text."),
                new("Prop<BadgeStyle>? style = null", "<c>Neutral</c> (the default) quietly, <c>Accent</c> in the accent color, <c>Error</c> in the error color."),
            ]),
        new("Link", "Link",
            "Words that take the user somewhere, in the accent color: a press (or Space or Enter with focus) runs <paramref name=\"onClick\"/>, then opens <paramref name=\"url\"/> in the app the system has for it. It reads as a link.",
            "NewLink(text, url, onClick, underlined)",
            [
                new("Prop<string> text", "The words, or a signal of them."),
                new("Prop<Uri?>? url = null", "Where it takes the user, opened in the app the system has for it (a browser for a web address); without one, <paramref name=\"onClick\"/> is all it does."),
                new("Action? onClick = null", "What a press does, before the URL opens."),
                new("Prop<bool>? underlined = null", "Whether the words are underlined: a link in a line of text, so it isn't told from the words around it by its color alone."),
            ]),
        new("Icon", "Icon",
            "Shows a vector icon (one of <c>Icons</c>, or the app's own <c>VectorIcon</c>) <paramref name=\"size\"/> points across, in the text color around it, dimmed while disabled as text is. It only decorates unless it has an <c>accessibilityLabel</c>; with padding, a background and a corner radius it is an icon on a tile.",
            "NewIcon(icon, size)",
            [
                new("Prop<VectorIcon> icon", "The icon, or a signal of it (a binding picking one of two, as a chevron pointing down while open)."),
                new("Prop<float>? size = null", "How many points across it is drawn, inside any padding: 16 by default."),
            ]),
        new("Clock", "Clock",
            "A box that keeps time for what it holds: the block is given the seconds the clock has run, as a signal that moves frame by frame while it runs.",
            "NewClock(running)",
            [
                new("Prop<bool>? running = null", "Whether time passes; it runs without one. Stopped, it asks for no frames and resumes from where it stood."),
                new("[ContentBlock] Action<IReadOnlySignal<float>>? content = null", "The block that builds what the clock holds, given its time in seconds."),
            ]),
        new("Label", "Label", "Text, laid out by the label: lines broken to fit, bidirectional, with fonts falling back.",
            "NewLabel(text, font, fontSize, fontWeight, textAlignment, wrapping, maxLines, minLines, style)",
            [new("Prop<string> text", "The text, or a signal of it."), .. s_labelText]),
        new("Label", "Label", "Text that follows <paramref name=\"text\"/>: the label shows what it returns, again whenever what it reads changes.",
            "NewLabel(text, font, fontSize, fontWeight, textAlignment, wrapping, maxLines, minLines, style)",
            [new("Func<string> text", "Works out the text."), .. s_labelText]),
        new("Label", "Label",
            "Text that <paramref name=\"text\"/> writes into a buffer the label keeps, again whenever what it reads changes: for text that changes often (a page number), as showing a new value makes no string. Parts may be given weights of their own.",
            "NewLabel(text, font, fontSize, fontWeight, textAlignment, wrapping, maxLines, minLines, style)",
            [new("Action<TextBuilder> text", "Writes the text: <c>text =&gt; text.Append($\"Page {page} of {count}\")</c>."), .. s_labelText]),
        new("Button", "Button", "A button showing text; clicked with the pointer, or Space or Enter with focus.",
            "NewButton(text, onClick, style)",
            [
                new("Prop<string> text", "The text, or a signal of it."),
                new("Action? onClick = null", "What a click does."),
                new("Prop<ButtonStyle>? style = null", "How it draws itself: <c>Standard</c>, <c>Accent</c> (the default action, or the chosen one of several), <c>Borderless</c> (toolbars, links), <c>Plain</c> (its content and background are its look) or <c>Destructive</c> (an action that destroys something)."),
            ]),
        new("Button", "Button", "A button whose text follows <paramref name=\"text\"/>.",
            "NewButton(text, onClick, style)",
            [
                new("Func<string> text", "Works out the text."),
                new("Action? onClick = null", "What a click does."),
                new("Prop<ButtonStyle>? style = null", "How it draws itself: <c>Standard</c>, <c>Accent</c> (the default action, or the chosen one of several), <c>Borderless</c> (toolbars, links), <c>Plain</c> (its content and background are its look) or <c>Destructive</c> (an action that destroys something)."),
            ]),
        new("Button", "Button", "A button showing what <paramref name=\"content\"/> builds.",
            "NewButton(onClick, style)",
            [
                new("Action? onClick = null", "What a click does."),
                new("Prop<ButtonStyle>? style = null", "How it draws itself: <c>Standard</c>, <c>Accent</c> (the default action, or the chosen one of several), <c>Borderless</c> (toolbars, links), <c>Plain</c> (its content and background are its look) or <c>Destructive</c> (an action that destroys something)."),
                new("Content? content = null", "The block that builds the one element the button shows."),
            ]),
        new("CheckBox", "CheckBox",
            "A box the user ticks or clears, with <paramref name=\"text\"/> beside it; pressing either switches it.",
            "NewCheckBox(isChecked, text, onCheckedChanged, style)",
            [
                new("Binding<bool> isChecked", "Whether it is ticked: a signal binds both ways; a plain value is where it starts."),
                new("Prop<string>? text = null", "What it is about, shown beside the box; without it, the box alone (give it an accessibilityLabel)."),
                new("Action<bool>? onCheckedChanged = null", "Called with the new state whenever it changes."),
                new("Prop<CheckBoxStyle>? style = null", "How it is drawn: <c>Standard</c>, <c>Round</c> for items in a list of things to do, or <c>Switch</c> for a setting that takes effect at once (a switch at the end of the row, after the text)."),
            ]),
        new("RadioButton<T>", "RadioButton",
            "One of a set of choices, with <paramref name=\"text\"/> beside it: chosen while <paramref name=\"selection\"/> holds <paramref name=\"value\"/>, and pressing it puts the value there. The radio buttons bound to one signal are one set: one stop for Tab (the chosen one), the arrow keys moving through it and choosing.",
            "NewRadioButton(selection, value, text, onChecked)",
            [
                new("Signal<T> selection", "The choice made: the radio button is chosen while it holds the value, and choosing it sets it."),
                new("T value", "What choosing this one sets the selection to."),
                new("Prop<string>? text = null", "What it is, shown beside the circle; without it, the circle alone (give it an accessibilityLabel)."),
                new("Action? onChecked = null", "Called when it becomes the chosen one, by the user or by the selection changing."),
            ],
            TypeParameters: [("T", "The type of the choices.")]),
        new("ComboBox<T>", "ComboBox",
            "A button showing which of <paramref name=\"items\"/> <paramref name=\"selection\"/> holds, which opens a list of them to choose another from: choosing one puts it in the selection. A press, Space, Enter or an arrow key opens the list; it is as wide as the widest item. Give it an accessibilityLabel saying what is chosen.",
            "NewComboBox(selection, items, itemText, placeholder, invalid, onChanged)",
            [
                new("Signal<T> selection", "The choice made: shown while it holds one of the items (the placeholder while it holds none), and set when the user chooses one."),
                new("IReadOnlyList<T> items", "What to choose from, in order. A <c>ReactiveList</c> is followed as it changes; so is any list whose count and items are read through signals."),
                new("Func<T, string>? itemText = null", "How an item reads, in the button and in the list; its <c>ToString()</c> without one."),
                new("Prop<string>? placeholder = null", "What it shows while the selection holds none of the items (\"Choose a country\")."),
                new("Prop<bool>? invalid = null", "Whether the choice isn't acceptable: the border is drawn in the theme's error color (say why in words beside it)."),
                new("Action<T>? onChanged = null", "Called with the item whenever the choice changes to one of the items, by the user or by the selection changing."),
            ],
            TypeParameters: [("T", "The type of the items.")]),
        new("SegmentedControl<T>", "SegmentedControl",
            "A few choices side by side in one track, the one <paramref name=\"selection\"/> holds on a raised pill: pressing another, or the arrow keys, Home and End, puts it in the selection. One stop for Tab; the segments are equally wide. Give it an accessibilityLabel saying what is chosen.",
            "NewSegmentedControl(selection, items, itemText, itemIcon, iconsOnly, onChanged)",
            [
                new("Signal<T> selection", "The choice made: shown while it holds one of the items (no pill while it holds none), and set when the user chooses one."),
                new("IReadOnlyList<T> items", "What to choose from, in order. A <c>ReactiveList</c> is followed as it changes; so is any list whose count and items are read through signals."),
                new("Func<T, string>? itemText = null", "How an item reads, in its segment and to assistive technology; its <c>ToString()</c> without one."),
                new("Func<T, VectorIcon?>? itemIcon = null", "The icon an item shows before its text (<c>Icons</c> has some); none without one."),
                new("Prop<bool>? iconsOnly = null", "Whether the segments show their icons alone (a view switcher): the texts still name them to assistive technology."),
                new("Action<T>? onChanged = null", "Called with the item whenever the choice changes to one of the items, by the user or by the selection changing."),
            ],
            TypeParameters: [("T", "The type of the items.")]),
        new("SegmentedControl<T>", "SegmentedControl",
            "A few choices side by side in one track, the one <paramref name=\"selection\"/> holds on a raised pill: pressing another, or the arrow keys, Home and End, puts it in the selection. One stop for Tab; the segments are equally wide. Give it an accessibilityLabel saying what is chosen.",
            "NewSegmentedControl(selection, items, itemText, itemIcon, iconsOnly, onChanged)",
            [
                new("Binding<T> selection", "The choice made, as a read and a write (<c>new Binding&lt;T&gt;(read, write)</c>) where choosing goes through the app's own steps: shown while the read gives one of the items (what it reads is followed), and written when the user chooses one; a choice the app doesn't take leaves the pill where the read says. A plain value is where the choice starts, kept by the control."),
                new("IReadOnlyList<T> items", "What to choose from, in order. A <c>ReactiveList</c> is followed as it changes; so is any list whose count and items are read through signals."),
                new("Func<T, string>? itemText = null", "How an item reads, in its segment and to assistive technology; its <c>ToString()</c> without one."),
                new("Func<T, VectorIcon?>? itemIcon = null", "The icon an item shows before its text (<c>Icons</c> has some); none without one."),
                new("Prop<bool>? iconsOnly = null", "Whether the segments show their icons alone (a view switcher): the texts still name them to assistive technology."),
                new("Action<T>? onChanged = null", "Called with the item whenever the choice changes to one of the items, by the user or by the selection changing."),
            ],
            TypeParameters: [("T", "The type of the items.")]),
        new("SwatchPicker<T>", "SwatchPicker",
            "A few colors as discs side by side, the one <paramref name=\"selection\"/> holds ringed: pressing another, or the arrow keys, Home and End, puts it in the selection. One stop for Tab; the discs wrap onto more lines when the width needs. Give it an accessibilityLabel saying what the color is for.",
            "NewSwatchPicker(selection, items, itemColor, itemText, swatchSize, spacing, onChanged, theme)",
            [
                new("Signal<T> selection", "The choice made: ringed while it holds one of the items (none ringed while it holds none), and set when the user chooses one."),
                new("IReadOnlyList<T> items", "What to choose from, in order. A <c>ReactiveList</c> is followed as it changes; so is any list whose count and items are read through signals."),
                new("Func<T, Theme, Color> itemColor", "The color an item shows, in the theme in effect (<c>(accent, theme) =&gt; theme.ColorScheme == ColorScheme.Dark ? ... : ...</c>): asked again when the theme changes."),
                new("Func<T, string>? itemText = null", "What an item is called, naming its disc to assistive technology; its <c>ToString()</c> without one."),
                new("Prop<float>? swatchSize = null", "How wide each disc is, its ring included; 22 without one."),
                new("Prop<float>? spacing = null", "The space between discs, and between lines of them; 6 without one."),
                new("Action<T>? onChanged = null", "Called with the item whenever the choice changes to one of the items, by the user or by the selection changing."),
            ],
            TypeParameters: [("T", "The type of the items.")]),
        new("ColorPicker", "ColorPicker",
            "Any color, picked by eye or by number: an area of saturation across and brightness down in the hue chosen, a slider of hues, a slider of opacity when <paramref name=\"showsAlpha\"/>, and a swatch of the color beside its hex code, which takes one typed (<c>#RRGGBB</c>, or <c>#RRGGBBAA</c> with opacity). Each part is a stop for Tab: the arrow keys move the area's point (Shift, ten times as far) and the sliders. It reads as a group named \"Color\" unless given an accessibilityLabel.",
            "NewColorPicker(color, showsAlpha, onColorChanged)",
            [
                new("Binding<Color> color", "The color, sRGB with straight alpha: a signal binds both ways (it follows the user's picks, and setting it shows the color); a plain color is where it starts."),
                new("Prop<bool>? showsAlpha = null", "Whether the opacity can be picked too: without it, the colors picked are opaque."),
                new("Action<Color>? onColorChanged = null", "Called with the color whenever it changes, as the user drags as well as when they let go."),
            ]),
        new("FontPicker", "FontPicker",
            "A font picked from the app's installed ones: a box that finds families by name, the list of families (only the rows in view are made), the styles the family has, the size, and a line of text drawn in the font as picked. Each part is a stop for Tab. It reads as a group named \"Font\" unless given an accessibilityLabel, whose value is the font in words.",
            "NewFontPicker(font, previewText, onFontChanged)",
            [
                new("Binding<FontChoice> font", "The font: its family, weight, slant and size in points. A signal binds both ways (it follows the user's picks, and setting it shows the font); a plain value is where it starts."),
                new("Prop<string>? previewText = null", "The line the preview draws in the font; a pangram without one."),
                new("Action<FontChoice>? onFontChanged = null", "Called with the font whenever it changes."),
            ]),
        new("ProgressBar", "ProgressBar",
            "A bar showing how far along a piece of work is, or, while nobody knows, a stretch sweeping along it. Give it an accessibilityLabel saying what the work is.",
            "NewProgressBar(value, indeterminate, valueText)",
            [
                new("Prop<double>? value = null", "How far along the work is, from 0 to 1, or a signal of it; 0 without one."),
                new("Prop<bool>? indeterminate = null", "Whether nobody knows yet how far along the work is: the bar sweeps, and reads as busy."),
                new("Func<double, string>? valueText = null", "How assistive technology reads the fraction out (<c>v => $\"{v * total:0} of {total} files\"</c>); a percentage without it."),
            ]),
        new("ProgressRing", "ProgressRing",
            "A ring showing how far along a piece of work is, or, while nobody knows, a stretch of it going round: where a bar has no room. Give it an accessibilityLabel saying what the work is.",
            "NewProgressRing(value, indeterminate, diameter, valueText)",
            [
                new("Prop<double>? value = null", "How far along the work is, from 0 to 1, or a signal of it; 0 without one."),
                new("Prop<bool>? indeterminate = null", "Whether nobody knows yet how far along the work is: the ring goes round, and reads as busy."),
                new("Prop<float>? diameter = null", "How far across it is; 20 without one."),
                new("Func<double, string>? valueText = null", "How assistive technology reads the fraction out (<c>v => $\"{v * total:0} of {total} files\"</c>); a percentage without it."),
            ]),
        new("Slider", "Slider",
            "A number the user sets by sliding a thumb along a track, or with the arrow keys, between <paramref name=\"minimum\"/> and <paramref name=\"maximum\"/>. Give it an accessibilityLabel: it shows no text of its own.",
            "NewSlider(value, minimum, maximum, step, valueText, onValueChanged)",
            [
                new("Binding<double> value", "The number: a signal binds both ways (it follows the user's drags and keys, and setting it moves the thumb); a plain value is where it starts. It is kept on a step within the bounds."),
                new("Prop<double>? minimum = null", "The least value; 0 without one."),
                new("Prop<double>? maximum = null", "The greatest value; 1 without one."),
                new("Prop<double>? step = null", "The steps the value moves in, from the minimum; any value without one."),
                new("Func<double, string>? valueText = null", "How assistive technology reads the value out (<c>v => $\"{v} pt\"</c>); the number without it."),
                new("Action<double>? onValueChanged = null", "Called with the value whenever it changes."),
            ]),
        new("FlowDocumentReader", "FlowDocumentReader",
            "Shows a laid-out document to read: a page at a time (two side by side where there is room), turned with the keys, a swipe or the wheel, or as a column that scrolls. Its text can be selected and copied, and assistive technology reads all of it.",
            "NewFlowDocumentReader(layout, mode, spread, pageProgression, position, pageMargins, maxColumnWidth, palette, images, highlights, links, onTurnPast, onSelectionChanged, onTextClicked, onLinkActivated)",
            [
                new("Prop<FlowDocumentLayout?> layout", "The document laid out (made and prepared off the UI thread), or a signal of it; null for none. The reader sets its width and page height."),
                new("Prop<ReadingMode>? mode = null", "<c>Paged</c> (the default) or <c>Scroll</c>."),
                new("Prop<PageSpread>? spread = null", "How many pages show side by side: <c>Auto</c> (the default: two where the reader is wide), <c>One</c> or <c>Two</c>."),
                new("Prop<PageProgression>? pageProgression = null", "Which way the pages run: <c>LeftToRight</c> (the default) or <c>RightToLeft</c>, as a book in Arabic or Hebrew is bound; the arrow keys and swipes follow."),
                new("Binding<int>? position = null", "Where the reader is, as an offset in the document: a signal binds both ways (it follows the user's turns and scrolls, and setting it goes there); a plain value is where the reader opens."),
                new("Prop<Thickness>? pageMargins = null", "The space around the text on each page, or around the scrolled column."),
                new("Prop<float>? maxColumnWidth = null", "The widest the column of text gets; it is centered in the room it has."),
                new("Prop<IReadOnlyList<Brush>>? palette = null", "The brushes the document's paints pick; the foreground for each without it."),
                new("Func<ImageSource, Size, Bitmap?>? images = null", "The decoded image for a source to draw at a size (in logical units), or null while there is none; signals it reads draw the page again when they change."),
                new("Prop<IReadOnlyList<TextHighlight>>? highlights = null", "Ranges of the text marked with a brush behind it (a search's hits, passages marked), under the selection; another list draws again only where what is marked changed."),
                new("Prop<IReadOnlyList<TextLink>>? links = null", "The links in the text the app can follow: a click on one calls <c>onLinkActivated</c>, and assistive technology reads each as a link it can press. Draw them as links with the document's own paints."),
                new("Action<int>? onTurnPast = null", "Called with +1 when the user turns on past the last page, and -1 back before the first: to go on to the next part of a book, or back."),
                new("Action<TextRange>? onSelectionChanged = null", "Called with the selection whenever it changes."),
                new("Action<int>? onTextClicked = null", "Called with the offset in the document of the character a click (a press and release that selected nothing) was on, and not for a click off the text or on a link: to show what is marked there."),
                new("Action<TextLink>? onLinkActivated = null", "Called with the link the user followed, by a click or with assistive technology: to go where it leads."),
            ]),
        new("TextBox", "TextBox",
            "A box the user types text in, with input methods, selection, the clipboard and undo: one line, or several.",
            "NewTextBox(text, placeholder, multiline, password, inputKind, readOnly, invalid, wrapping, style, font, fontSize, selectAllOnFocus, checksSpelling, spellingLanguage, onTextChanged, onSubmit, onCancel)",
            [
                new("Binding<string> text", "The text: a signal binds both ways; a plain string is where the box starts."),
                new("string placeholder = \"\"", "What the box shows while empty."),
                new("bool multiline = false", "Whether Enter starts a new line and lines wrap."),
                new("bool password = false", "Whether the text shows as dots (and input methods other than Roman ones are off)."),
                new("TextInputKind inputKind = TextInputKind.Text", "What the text is (<c>Email</c>, <c>Url</c>, <c>Number</c>, <c>Telephone</c>, <c>Search</c>), so the platform offers its keyboard and input methods for it: on Windows an input method for Chinese or Japanese starts out typing letters as they are, and the touch keyboard shows its @, .com or digits. A secret is <c>password:</c>'s."),
                new("Prop<bool>? readOnly = null", "Whether the text can be selected and copied but not changed."),
                new("Prop<bool>? invalid = null", "Whether the text isn't acceptable: the border is drawn in the theme's error color (say why in words beside the box)."),
                new("TextWrapping? wrapping = null", "For one line of text, <c>Wrap</c> shows it over as many lines as the width needs (Enter still submits); several lines always wrap."),
                new("Prop<TextBoxStyle>? style = null", "How it draws itself: <c>Standard</c>, or <c>Plain</c> for text edited in place (no fill, border or padding)."),
                new("FontDescription? font = null", "The font; the theme's without one."),
                new("Prop<float>? fontSize = null", "The size of the text, in logical units."),
                new("bool selectAllOnFocus = false", "Whether the box selects all its text as it takes focus (from Tab, or the app moving focus to it), so typing replaces it; a press on the box still places the caret where it went down."),
                new("bool? checksSpelling = null", "Whether words the system's spell checker doesn't know are underlined with red dots, while the box has focus and once typing rests; by default a box of several lines does and one of a line doesn't. Never in a password."),
                new("string? spellingLanguage = null", "The language its spelling is checked in, one the spell checker has; null for the system to tell it from the text."),
                new("Action<string>? onTextChanged = null", "Called with the text whenever the user changes it."),
                new("Action? onSubmit = null", "What Enter does in a box of one line."),
                new("Action? onCancel = null", "What Escape does."),
            ]),
        new("NumberBox", "NumberBox",
            "A text box for a number, in the culture's digits and separators, with a stepper at its end whose halves step it up and down (held, they repeat). What is typed becomes the value on Enter or as focus leaves, kept within the bounds and rounded to the decimals; anything else typed is put back, as Escape puts it back. Up and Down step it, Page Up and Page Down by ten steps; assistive technology increments and decrements it.",
            "NewNumberBox(value, minimum, maximum, step, decimals, readOnly, invalid, selectAllOnFocus, onValueChanged)",
            [
                new("Binding<double> value", "The number: a signal binds both ways (it follows what the user commits and steps); a plain number is where the box starts."),
                new("Prop<double>? minimum = null", "The least the number may be; no bound without one."),
                new("Prop<double>? maximum = null", "The most the number may be; no bound without one."),
                new("Prop<double>? step = null", "How far a step moves it: 1 without one."),
                new("Prop<int>? decimals = null", "How many digits it shows and keeps after the decimal separator: none without one."),
                new("Prop<bool>? readOnly = null", "Whether the number can be selected and copied but not changed."),
                new("Prop<bool>? invalid = null", "Whether the number isn't acceptable: the border is drawn in the theme's error color (say why in words beside the box)."),
                new("bool selectAllOnFocus = false", "Whether the box selects its text as it takes focus, so typing replaces the number."),
                new("Action<double>? onValueChanged = null", "Called with the number whenever it changes."),
            ]),
        new("Calendar", "Calendar",
            "A month of days to choose a date from: the month and year over buttons to the months before and after, the days of the week, and six weeks of days in the culture's order, the chosen one filled in the accent color and today's in it. With focus the arrow keys choose the day before or after or a week away, Page Up and Page Down a month away (a year, with Shift), Home and End the ends of the week; the month shown follows the date. It reads as a group of buttons named by their dates.",
            "NewCalendar(selectedDate, minimum, maximum, firstDayOfWeek, onSelectedDateChanged, onDateChosen)",
            [
                new("Binding<DateOnly?> selectedDate", "The date chosen, or null for none: a signal binds both ways; a plain date is where it starts."),
                new("Prop<DateOnly?>? minimum = null", "The earliest date that can be chosen; no bound without one."),
                new("Prop<DateOnly?>? maximum = null", "The latest date that can be chosen; no bound without one."),
                new("DayOfWeek? firstDayOfWeek = null", "The day the weeks start on: the culture's without one."),
                new("Action<DateOnly?>? onSelectedDateChanged = null", "Called with the date whenever it changes."),
                new("Action<DateOnly>? onDateChosen = null", "Called when the user picks a date: a press on a day, or Enter or Space."),
            ]),
        new("DatePicker", "DatePicker",
            "A field showing a date in the culture's short form, with a calendar icon at its end, which opens a calendar to choose another from: a press, Space, Enter, Up or Down opens it below the field, with focus in it; Enter, Space or a press on a day chooses it and closes the calendar, and Escape or a press outside closes it with the date as it was. It reads as a pop-up button whose value is the whole date.",
            "NewDatePicker(selectedDate, minimum, maximum, firstDayOfWeek, placeholder, invalid, onSelectedDateChanged)",
            [
                new("Binding<DateOnly?> selectedDate", "The date, or null for none: a signal binds both ways; a plain date is where it starts."),
                new("Prop<DateOnly?>? minimum = null", "The earliest date the calendar lets the user choose; no bound without one."),
                new("Prop<DateOnly?>? maximum = null", "The latest date the calendar lets the user choose; no bound without one."),
                new("DayOfWeek? firstDayOfWeek = null", "The day the calendar's weeks start on: the culture's without one."),
                new("string? placeholder = null", "What the field shows while there is no date (\"Choose a date\"); nothing without one."),
                new("Prop<bool>? invalid = null", "Whether the date isn't acceptable: the border is drawn in the theme's error color (say why in words beside the field)."),
                new("Action<DateOnly?>? onSelectedDateChanged = null", "Called with the date whenever it changes."),
            ]),
        new("TimePicker", "TimePicker",
            "A field holding a time of day in the culture's form, its parts (hour, minutes, seconds if shown, AM or PM where the culture counts to twelve) changed one at a time: it is one stop for Tab; Left and Right move between the parts, Up and Down step the one with focus, digits type it, A and P choose AM or PM. It reads as a group of spin buttons.",
            "NewTimePicker(selectedTime, showsSeconds, minuteIncrement, invalid, onSelectedTimeChanged)",
            [
                new("Binding<TimeOnly?> selectedTime", "The time, or null for none: a signal binds both ways; a plain time is where it starts."),
                new("bool showsSeconds = false", "Whether the seconds show as a part of their own."),
                new("int minuteIncrement = 1", "How far Up and Down step the minutes, from 1 to 30: steps land on its multiples."),
                new("Prop<bool>? invalid = null", "Whether the time isn't acceptable: the border is drawn in the theme's error color (say why in words beside the field)."),
                new("Action<TimeOnly?>? onSelectedTimeChanged = null", "Called with the time whenever it changes."),
            ]),
        new("SearchBox", "SearchBox",
            "A text box for searching: a magnifying glass before the text, \"Search\" while empty, and while it has text a button that clears it, as Escape does (Escape with nothing typed goes on, closing what holds the box).",
            "NewSearchBox(text, placeholder, fontSize, selectAllOnFocus, onTextChanged, onSubmit)",
            [
                new("Binding<string> text", "What is searched for: a signal binds both ways; a plain string is where the box starts."),
                new("string? placeholder = null", "What the box shows while empty: \"Search\" unless given."),
                new("Prop<float>? fontSize = null", "The size of the text, in logical units; the glass is as large."),
                new("bool selectAllOnFocus = false", "Whether the box selects its text as it takes focus, so typing starts a new search."),
                new("Action<string>? onTextChanged = null", "Called with the text whenever the user changes it, clearing it included."),
                new("Action? onSubmit = null", "What Enter does."),
            ]),
        new("ToggleButton", "ToggleButton",
            "A button that stays in or out: pressing it switches <paramref name=\"isChecked\"/>. While in it is drawn held down, its text and icons in the accent color; it reads as a toggle button.",
            "NewToggleButton(isChecked, text, onCheckedChanged, style)",
            [
                new("Binding<bool> isChecked", "Whether it is in: a signal binds both ways; a plain value is where it starts."),
                new("Prop<string>? text = null", "The words on it; without them, its content (an icon: give it an accessibilityLabel)."),
                new("Action<bool>? onCheckedChanged = null", "Called with the new state whenever it changes."),
                new("Prop<ButtonStyle>? style = null", "How it draws itself: <c>Standard</c>, <c>Borderless</c> on a toolbar, <c>Accent</c> or <c>Plain</c>."),
                new("Content? content = null", "The block that builds what it shows, when it has no text."),
            ]),
        new("MenuButton", "MenuButton",
            "A button that opens a menu of commands below it (above where there is more room): a press opens it, nothing highlighted; Space, Enter or Down open it with the first item highlighted. The menu is built from <paramref name=\"menu\"/> each time it opens and disposed when it closes; focus comes back to the button before what a chosen item does runs. A chevron after its text says it opens a menu. It reads as a menu button, expanded while the menu is open.",
            "NewMenuButton(menu, text, style, chevron, placement, theme)",
            [
                new("[ContentBlock] Content menu", "The block that builds the menu's items (<c>MenuItem</c>) and separators (<c>MenuSeparator</c>), each time it opens."),
                new("Prop<string>? text = null", "The words on it; without them, its content (an icon: give it an accessibilityLabel)."),
                new("Prop<ButtonStyle>? style = null", "How it draws itself: <c>Standard</c>, <c>Borderless</c> on a toolbar, <c>Accent</c> or <c>Plain</c>."),
                new("Prop<bool>? chevron = null", "Whether a chevron after the content says it opens a menu: true without one; false for an icon that says so itself (\"More\")."),
                new("PopupPlacement placement = PopupPlacement.Below", "Which side of the button the menu goes on where there is room."),
                new("Content? content = null", "The block that builds what it shows, when it has no text."),
            ]),
        new("AppMenuBar", "AppMenuBar",
            "The app's menu bar (<c>Application.MenuBar</c>), placed here: where the platform puts the menus in the windows as titles (Windows), a row of them, each opening its menu below it, with a Windows menu bar's keys (Alt alone or F10 moves the keyboard to it; Alt and a title's underlined letter opens that menu). Put it in the strip an overlaid title bar's window draws along its top; a window with one placed draws none of its own. On Linux, where the menus are one button beside the window's own, the window draws that and this is hidden, unless the window hides it (<c>menuBar: MenuBarVisibility.Hidden</c>). Where the menu bar is the system's (macOS), in windows that draw no menu bar (owned, panels, borderless) and while the app has no menu, it is hidden and takes no room, so the same code runs everywhere. It never takes focus, and reads as a menu bar or a menu button.",
            "new AppMenuBar()", []),
        new("Toolbar", "Toolbar",
            "A row of commands along the top of a window or a pane: its content builds them (buttons, toggles, menu buttons, combo boxes, separators) with whatever else goes there (a title, a search box, a <c>Spacer</c>), laid out as a flex row's and stretched to its height. A press on a button in it leaves focus where it is; Tab still stops at each. When the row is too narrow, commands are put away from its end and offered by a \"More\" button's menu instead, what isn't a command shrinking first. Name every command, an icon-only one with an accessibilityLabel: assistive technology reads it, and the menu lists it by it. It reads as a toolbar; give it an accessibilityLabel.",
            "NewToolbar(spacing)",
            [
                new("Prop<float>? spacing = null", "The space between neighboring children, and before the \"More\" button; 4 without one."),
                new("Content? content = null", "The block that builds what is in it."),
            ]),
        new("Expander", "Expander",
            "A part that shows or hides what it holds under its heading, as a disclosure triangle does: the heading is a chevron, <paramref name=\"header\"/> in bold and what <paramref name=\"headerContent\"/> builds after it (a count, a rule to the edge); pressing it, or Space or Enter while it has focus, shows or hides what <paramref name=\"content\"/> builds under it. That is built the first time it shows, and kept while hidden, so it is there at once when shown again. The heading reads as a disclosure triangle named by the header, expanded or not.",
            "NewExpander(isExpanded, header, onExpandedChanged)",
            [
                new("Binding<bool> isExpanded", "Whether what it holds shows: a signal binds both ways; a plain value is where it starts."),
                new("Prop<string> header", "The heading's words, in bold; what assistive technology calls it."),
                new("Action<bool>? onExpandedChanged = null", "Called with whether it shows whenever that changes."),
                new("[ContentBlock] Content? headerContent = null", "The block that builds what the heading holds after its words, in a row taking the rest of its width."),
                new("Content? content = null", "The block that builds what it shows while expanded, in a column under the heading."),
            ],
            "BuildExpander(element, headerContent, content, theme);"),
        new("Drawer", "Drawer",
            "What its content builds, with a drawer along one of its edges: a header (what <paramref name=\"header\"/> builds, and a button at its end that opens and closes the drawer) that always shows, and while <paramref name=\"isOpen\"/> holds, what <paramref name=\"drawer\"/> builds beyond it, built the first time it opens and kept while closed. The user drags the divider between the content and the drawer: down to the header closes it, up from there opens it; a drag that ends closed leaves the length as it was before. Opened otherwise (its button, the divider's keys, the signal), it opens to its length, at least <paramref name=\"minLength\"/>. The drawer keeps its length as the window grows and shrinks, and its header stays in view. Give it an accessibilityLabel (\"Console\"): the divider and the button read it out.",
            "NewDrawer(isOpen, length, edge, minLength, minContentLength, headerLength, headerBackground, headerPadding, showsOpenButton, onOpenChanged)",
            [
                new("Binding<bool> isOpen", "Whether the drawer is open: a signal binds both ways (it follows the user's drags and button); a plain value is where it starts."),
                new("Binding<float>? length = null", "How long the drawer is open, along the split: a signal binds both ways (it follows the user's drags); 250 without one."),
                new("DrawerEdge edge = DrawerEdge.Bottom", "The edge it comes out of: the header runs along the divider, a row on the top and bottom edges, a column on the sides."),
                new("Prop<float>? minLength = null", "The least length it opens to otherwise than by a drag: 120 without one."),
                new("Prop<float>? minContentLength = null", "The least length of the content, where there is room for it and the header."),
                new("Prop<float>? headerLength = null", "The header's length along the split (its height on the top and bottom edges, its width on a side), and so the drawer's closed: as long as what it holds asks without one."),
                new("BrushValue? headerBackground = null", "What fills the header, all along the divider, behind what it holds and its button."),
                new("Prop<Thickness>? headerPadding = null", "Room inside the header around what it holds and its button."),
                new("bool showsOpenButton = true", "Whether the header ends in the button that opens and closes the drawer."),
                new("Action<bool>? onOpenChanged = null", "Called with whether it is open whenever that changes."),
                new("[ContentBlock] Content? header = null", "The block that builds what the header holds before its button: tabs, a title, actions."),
                new("[ContentBlock] Content? drawer = null", "The block that builds what the drawer shows beyond its header while open, over all of the room there."),
                new("Content? content = null", "The block that builds what shows beside the drawer, taking the room it leaves."),
            ],
            "BuildDrawer(element, header, drawer, content, theme);"),
        new("TabBar", "TabBar",
            "A row of tabs along the top of what they choose between: its content builds <c>TabItem</c>s, and the app shows what the chosen one stands for beside it (a drawer's pane). One stop for Tab: Left and Right, Home and End go to another tab and choose it; Delete closes the chosen one if it can be closed. Too narrow, the tabs shrink, then the bar scrolls across. It reads as a tab group: give it an accessibilityLabel.",
            "NewTabBar(showsSelection, showsRule)",
            [
                new("Prop<bool>? showsSelection = null", "Whether the chosen tab shows as chosen: false while what the tabs choose between isn't shown (a drawer closed to its tabs). True without one."),
                new("Prop<bool>? showsRule = null", "Whether a line runs under the tabs for the chosen one's underline to sit on: false along an edge with a line of its own (a drawer's header). True without one."),
                new("Content? content = null", "The block that builds the tabs (<c>TabItem</c>), and whatever goes among them."),
            ]),
        new("TabView", "TabView",
            "Tabs over pages: its content builds <c>TabItem</c>s, each with the page it shows under the bar while chosen. A page is built the first time its tab is chosen and kept while another shows, so it is as it was left; it goes with its tab. The bar works as a <c>TabBar</c> does; give the view an accessibilityLabel, which names the bar.",
            "new TabView()",
            [
                new("Content? content = null", "The block that builds the tabs (<c>TabItem</c>), each with its page."),
            ]),
        new("TabItem<T>", "TabItem",
            "A tab in a <c>TabBar</c> or <c>TabView</c>: an icon, its words and a count, shown as chosen while <paramref name=\"selection\"/> holds <paramref name=\"value\"/>; pressing it (or going to it with the bar's arrow keys) puts the value there. With <paramref name=\"onClose\"/> it can be closed: a button on it (on the chosen tab and the one under the pointer), Delete, or a middle click hand the choice on to its neighbor if it is chosen and then call it, for the app to take the tab out. In a <c>TabView</c>, its content builds its page.",
            "NewTabItem(selection, value, text, icon, count, onChosen, onClose)",
            [
                new("Signal<T> selection", "The tab chosen: this one is while it holds the value, and choosing this one sets it."),
                new("T value", "What choosing this tab sets the selection to."),
                new("Prop<string> text", "The tab's words."),
                new("Prop<VectorIcon?>? icon = null", "An icon before the words (<c>Icons</c> has some)."),
                new("Prop<int?>? count = null", "A count after the words (lines unread, problems), in the secondary color; null shows none."),
                new("Action? onChosen = null", "Called when the user chooses it, after the selection is set."),
                new("Action? onClose = null", "Makes it closable, and is called when the user closes it, after a chosen tab has handed the choice on: take the tab out."),
                new("Content? content = null", "In a <c>TabView</c>, the block that builds its page, the first time it is chosen."),
            ],
            TypeParameters: [("T", "The type of what the tabs stand for.")]),
        new("TabItem<T>", "TabItem",
            "A tab in a <c>TabBar</c> or <c>TabView</c>: an icon, its words and a count, shown as chosen while <paramref name=\"selection\"/> holds <paramref name=\"value\"/>; pressing it (or going to it with the bar's arrow keys) puts the value there. With <paramref name=\"onClose\"/> it can be closed: a button on it (on the chosen tab and the one under the pointer), Delete, or a middle click hand the choice on to its neighbor if it is chosen and then call it, for the app to take the tab out. In a <c>TabView</c>, its content builds its page.",
            "NewTabItem(selection, value, text, icon, count, onChosen, onClose)",
            [
                new("Binding<T> selection", "The tab chosen, as a read and a write (<c>new Binding&lt;T&gt;(read, write)</c>) where choosing a tab goes through the app's own steps: this one is chosen while the read gives the value (what it reads is followed), and choosing it writes it. A plain value is refused: the tabs of a bar share their selection."),
                new("T value", "What choosing this tab sets the selection to."),
                new("Prop<string> text", "The tab's words."),
                new("Prop<VectorIcon?>? icon = null", "An icon before the words (<c>Icons</c> has some)."),
                new("Prop<int?>? count = null", "A count after the words (lines unread, problems), in the secondary color; null shows none."),
                new("Action? onChosen = null", "Called when the user chooses it, after the selection is set."),
                new("Action? onClose = null", "Makes it closable, and is called when the user closes it, after a chosen tab has handed the choice on: take the tab out."),
                new("Content? content = null", "In a <c>TabView</c>, the block that builds its page, the first time it is chosen."),
            ],
            TypeParameters: [("T", "The type of what the tabs stand for.")]),
        new("AskFirst", "AskFirst",
            "A step that asks before it acts, in place: what its content builds (the button that starts the step, setting <paramref name=\"asking\"/>) shows until <paramref name=\"asking\"/> holds; then <paramref name=\"question\"/> shows in its place instead, with Cancel and the button that goes ahead after it. Asking takes the keyboard to the default button: the one that goes ahead, or Cancel when it is <paramref name=\"destructive\"/>. Answering (the buttons, Escape) sets <paramref name=\"asking\"/> back, puts focus back on what started the step if it was on the question, and then calls <paramref name=\"onConfirm\"/> or <paramref name=\"onCancel\"/>. The question reads as a group named by it.",
            "NewAskFirst(asking, question, confirm, onConfirm, destructive, cancel, onCancel)",
            [
                new("Signal<bool> asking", "Whether it asks: set it from what its content builds; set back when the user answers."),
                new("Prop<string> question", "What it asks (\"Delete this list?\"), before its buttons, in the secondary color."),
                new("Prop<string>? confirm = null", "The words on the button that goes ahead: \"OK\" without them; better, what it does (\"Delete\")."),
                new("Action? onConfirm = null", "What the app does once the user goes ahead, after the question has gone."),
                new("bool destructive = false", "Whether going ahead destroys something: its button in the error color, and Cancel where asking puts focus."),
                new("Prop<string>? cancel = null", "The words on the button that cancels; \"Cancel\" without them."),
                new("Action? onCancel = null", "Called when the user cancels (Cancel, Escape), after the question has gone."),
                new("Content? content = null", "The block that builds what shows while it isn't asking, in a row: the button that starts the step."),
            ]),
        new("MenuItem", "MenuItem",
            "A command in a menu: its text, with an icon or a check before it and the keys that do the same after it, highlighted in the accent color while the keyboard or the pointer is at it. Choosing it (a click, Enter or Space) closes the whole menu and then calls <paramref name=\"onClick\"/>, with focus back where it was. With a <paramref name=\"submenu\"/> it opens that instead, beside it, as Right or the pointer resting on it do. It reads as a menu item, checked while <paramref name=\"isChecked\"/> holds.",
            "NewMenuItem(text, onClick, icon, shortcut, isChecked, submenu, subtitle, theme)",
            [
                new("Prop<string> text", "What it says."),
                new("Action? onClick = null", "What choosing it does, once the menu has closed."),
                new("Prop<VectorIcon?>? icon = null", "An icon before the text (<c>Icons</c> has some); a check takes its place while checked."),
                new("KeyGesture? shortcut = null", "The keys that do the same, shown after the text as the platform writes them (<c>KeyGesture.Shortcut(Key.N)</c> shows ⌘N or Ctrl+N). In a window's menu only shown: the app handles the keys; in the menu bar (<c>Application.MenuBar</c>), they choose the item when the focused element leaves them."),
                new("Prop<bool>? isChecked = null", "Whether it shows a check, for a setting that is on; choosing it doesn't change it (<paramref name=\"onClick\"/> does)."),
                new("[ContentBlock] Content? submenu = null", "The block that builds the items of a submenu it opens instead of doing something, each time that opens."),
                new("Prop<string>? subtitle = null", "A second line under the text, in the secondary color, saying more about it; in a menu the system draws, only where it has a place for one (macOS)."),
            ]),
        new("MenuSeparator", "MenuSeparator",
            "A line between groups of items in a menu, in the theme's border color. Assistive technology skips it.",
            "new MenuSeparator()",
            []),
    ];

    public static string Run(string[] args)
    {
        if (args.Length != 0) throw GeneratorException.Usage();
        Sources.Write(OutputPath, Generate());
        return $"{OutputPath}: {s_functions.Length} functions, {s_common.Length} common parameters";
    }

    /// <summary>
    /// The text of the generated file. The checked-in file must be this (<c>Cis.Generators.Tests</c> checks), so a
    /// change here without running the generator fails the tests rather than leaving the functions behind.
    /// </summary>
    public static string Generate()
    {
        var output = new StringBuilder();
        output.Append("""
            // <auto-generated>
            // Generated by tools/Cis.Generators (markup-functions) from the list of control functions there.
            // </auto-generated>

            #nullable enable

            using Cis.Graphics;
            using Cis.Platform;
            using Cis.Reactive;
            using Cis.Text;

            namespace Cis.UI;

            public static partial class Markup
            {
            """);
        output.Append('\n');
        for (var i = 0; i < s_functions.Length; i++)
        {
            if (i > 0) output.Append('\n');
            Write(output, s_functions[i]);
        }
        output.Append("}\n");
        return output.ToString();
    }

    private static void Write(StringBuilder output, Function function)
    {
        output.Append(CultureInfo.InvariantCulture, $"    /// <summary>{function.Summary}</summary>\n");
        foreach (var (name, doc) in function.TypeParameters ?? [])
        {
            output.Append(CultureInfo.InvariantCulture, $"    /// <typeparam name=\"{name}\">{doc}</typeparam>\n");
        }
        foreach (var param in function.Own.Concat(s_common))
        {
            output.Append(CultureInfo.InvariantCulture, $"    /// <param name=\"{param.Name}\">{param.Doc}</param>\n");
        }
        output.Append("    [RequiresContentBlock]\n");
        output.Append(CultureInfo.InvariantCulture, $"    public static {function.Returns} {function.Name}(\n");
        var declarations = function.Own.Concat(s_common).Select(p => $"        {p.Declaration}");
        output.Append(string.Join(",\n", declarations));
        output.Append(")\n    {\n");
        output.Append(CultureInfo.InvariantCulture, $"        var element = Builder.Place({function.Factory});\n");
        output.Append("        ApplyCommon(\n            element,\n");
        output.Append(string.Join(",\n", s_common.Select(p => $"            {p.Name}")));
        output.Append(");\n");
        var build = function.Build ?? (function.Own.Any(p => p.Name == "content") ? "BuildContent(element, content, theme);" : null);
        if (build is not null) output.Append(CultureInfo.InvariantCulture, $"        {build}\n");
        output.Append("        return element;\n    }\n");
    }
}
