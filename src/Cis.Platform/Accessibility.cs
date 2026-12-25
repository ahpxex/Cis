namespace Cis.Platform;

/// <summary>What an accessible node is, which decides how assistive technology presents it and what it asks of it.</summary>
public enum AccessibilityRole : byte
{
    /// <summary>Nodes that belong together, under a label.</summary>
    Group,

    /// <summary>Text to read, which can't be edited. A leaf: its <see cref="IAccessibilityNode.Label"/> is the text.</summary>
    Text,

    /// <summary>Something to press. A leaf: what it contains is read as its label.</summary>
    Button,

    /// <summary>An editable line of text (<see cref="IAccessibilityNode.Text"/>). A leaf.</summary>
    TextField,

    /// <summary>
    /// Editable text of many lines (<see cref="IAccessibilityNode.Text"/>). A leaf, but for the <see cref="Link"/>s in
    /// its text, which are its children.
    /// </summary>
    TextArea,

    /// <summary>A picture, read by its label. A leaf.</summary>
    Image,

    /// <summary>A scrolling area: what is in it may lie outside it, brought into view by scrolling.</summary>
    ScrollArea,

    /// <summary>
    /// Items in a row or column, of which only some may be made at a time (<see cref="IAccessibilityNode.ItemCount"/>
    /// says how many there are); its children are the items made.
    /// </summary>
    List,

    /// <summary>An item of a <see cref="List"/>, at <see cref="IAccessibilityNode.ItemIndex"/>.</summary>
    ListItem,

    /// <summary>
    /// Items in a hierarchy shown as an outline: each item's children show under it, indented, while it is expanded.
    /// As a <see cref="List"/>, its children are the items made, in a column, of the items showing
    /// (<see cref="IAccessibilityNode.ItemCount"/>); an item's place in the hierarchy is its
    /// <see cref="IAccessibilityNode.Level"/>, and the item it is under the nearest one before it a level up.
    /// </summary>
    Tree,

    /// <summary>
    /// An item of a <see cref="Tree"/>, at <see cref="IAccessibilityNode.ItemIndex"/> among those showing and
    /// <see cref="IAccessibilityNode.Level"/> deep: with children, it is <see cref="AccessibilityStates.Expandable"/>,
    /// and shows them while <see cref="AccessibilityStates.Expanded"/>, which <see cref="AccessibilityActions.Expand"/>
    /// and <see cref="AccessibilityActions.Collapse"/> switch.
    /// </summary>
    TreeItem,

    /// <summary>
    /// Something to tick or clear: whether it is ticked is its <see cref="AccessibilityStates.Checked"/> state, and
    /// pressing it switches that. A leaf: what it contains is read as its label.
    /// </summary>
    CheckBox,

    /// <summary>
    /// A part of the window that takes it over until it is put away, such as a sheet asking something: while it is
    /// there, it is the only part read.
    /// </summary>
    Dialog,

    /// <summary>
    /// A number the user sets within bounds (<see cref="IAccessibilityNode.Range"/>), stepped up and down with
    /// <see cref="AccessibilityActions.Increment"/> and <see cref="AccessibilityActions.Decrement"/>. A leaf: its
    /// <see cref="IAccessibilityNode.Value"/> is the number as read out ("16 pt"), what it contains is its label.
    /// </summary>
    Slider,

    /// <summary>
    /// How far along a piece of work is: <see cref="IAccessibilityNode.Range"/> holds the fraction done, from 0 to 1, and
    /// <see cref="IAccessibilityNode.Value"/> reads it out ("40%"). A leaf.
    /// </summary>
    ProgressIndicator,

    /// <summary>
    /// Work going on for a time nobody knows yet: a progress indicator without a fraction. A leaf. An indicator that
    /// comes to know how far along it is (or stops knowing) changes role, so the node standing for it ends and a new
    /// one takes its place.
    /// </summary>
    BusyIndicator,

    /// <summary>
    /// The divider between two panes the user drags to share the room between them, as a slider's number: its
    /// <see cref="IAccessibilityNode.Range"/> is the first pane's length within its bounds, its
    /// <see cref="IAccessibilityNode.Value"/> reads that out, and <see cref="AccessibilityActions.Increment"/> and
    /// <see cref="AccessibilityActions.Decrement"/> move it. A leaf. Its panes are its siblings.
    /// </summary>
    Splitter,

    /// <summary>
    /// A value the user steps up and down within a field of several, as an hour in a time is:
    /// <see cref="IAccessibilityNode.Value"/> reads it out (a number, or a word such as "PM"), and
    /// <see cref="AccessibilityActions.Increment"/> and <see cref="AccessibilityActions.Decrement"/> step it. A leaf.
    /// </summary>
    SpinButton,

    /// <summary>
    /// Words in a text that take the reader somewhere else when pressed (<see cref="AccessibilityActions.Press"/>), as a
    /// link in a book's chapter does: a child of the <see cref="TextArea"/> they are in. A leaf: its label is its words.
    /// </summary>
    Link,

    /// <summary>
    /// One of a set of choices of which one is chosen at a time: the chosen one is <see cref="AccessibilityStates.Checked"/>,
    /// and pressing one chooses it. A leaf: what it contains is read as its label.
    /// </summary>
    RadioButton,

    /// <summary>
    /// A set of <see cref="RadioButton"/> choices shown as one control, as a segmented control is: the buttons are its
    /// children, and it is where the keyboard is while the user moves among them.
    /// </summary>
    RadioGroup,

    /// <summary>
    /// Something turned on or off, shown as a switch: on is its <see cref="AccessibilityStates.Checked"/> state, and
    /// pressing it switches that. A leaf: what it contains is read as its label.
    /// </summary>
    Switch,

    /// <summary>
    /// A button that stays in or out, as a toolbar's bold or sidebar button does: in is its
    /// <see cref="AccessibilityStates.Checked"/> state, and pressing it switches that. A leaf: what it contains is read as
    /// its label.
    /// </summary>
    ToggleButton,

    /// <summary>
    /// A button showing the choice made among several, which pressing opens a <see cref="Menu"/> of: its label says
    /// what is chosen (a country), its value the choice (the country chosen). One that
    /// opens a menu of commands instead is a <see cref="MenuButton"/>. A leaf.
    /// </summary>
    PopUpButton,

    /// <summary>
    /// A button that opens a <see cref="Menu"/> of commands (Edit, More): its label says what they are for, and it shows
    /// no choice of its own, unlike a <see cref="PopUpButton"/>. A leaf.
    /// </summary>
    MenuButton,

    /// <summary>
    /// A row of commands along the top of a window or a pane, as an app's toolbar: its children are the controls in it,
    /// each read as what it is.
    /// </summary>
    Toolbar,

    /// <summary>
    /// A row of <see cref="Tab"/>s, one of them chosen, that choose what shows under them, as a window's tabs: the tabs
    /// are its children, and it is where the keyboard is while the user moves among them.
    /// </summary>
    TabGroup,

    /// <summary>
    /// One of a <see cref="TabGroup"/>'s tabs: the chosen one is <see cref="AccessibilityStates.Selected"/>, and pressing
    /// one chooses it. Not a leaf: a button that closes it is among its children.
    /// </summary>
    Tab,

    /// <summary>
    /// The heading of a part that shows or hides what is under it, as a disclosure triangle does: shown is its
    /// <see cref="AccessibilityStates.Expanded"/> state, and pressing it (or expanding and collapsing it) switches that.
    /// A leaf: what it contains is read as its label.
    /// </summary>
    Disclosure,

    /// <summary>
    /// The row of an app's menus along the top of a window, where the app draws them in its windows (Windows): its
    /// children are the menus' titles, each a <see cref="MenuItem"/> that opens its <see cref="Menu"/>, expanded while it
    /// is open.
    /// </summary>
    MenuBar,

    /// <summary>A list of <see cref="MenuItem"/>s to choose one from, open over the window: what a <see cref="PopUpButton"/> or a <see cref="MenuButton"/> opens.</summary>
    Menu,

    /// <summary>
    /// One of the choices in a <see cref="Menu"/>, chosen by pressing it; the one chosen before is
    /// <see cref="AccessibilityStates.Checked"/>. A leaf: what it contains is read as its label.
    /// </summary>
    MenuItem,

    /// <summary>
    /// Items in rows, each told in the same columns, as a file list with its name, size and date: as a
    /// <see cref="List"/>, of which only some rows may be made at a time. Its children are its
    /// <see cref="ColumnHeader"/>s, one for each column in order (<see cref="IAccessibilityNode.ColumnCount"/> of them),
    /// then the <see cref="TableRow"/>s made; <see cref="IAccessibilityNode.ItemCount"/> says how many rows there are.
    /// </summary>
    Table,

    /// <summary>
    /// A row of a <see cref="Table"/>, at <see cref="IAccessibilityNode.ItemIndex"/> among its rows, selected as a list's
    /// item is (<see cref="AccessibilityStates.Selected"/>). Its children are its <see cref="Cell"/>s.
    /// </summary>
    TableRow,

    /// <summary>
    /// What a <see cref="TableRow"/> tells in one column (<see cref="IAccessibilityNode.ColumnIndex"/>); its row is its
    /// parent. Not a leaf: what it shows (text, a check box) is its children.
    /// </summary>
    Cell,

    /// <summary>
    /// The heading of a <see cref="Table"/>'s column (<see cref="IAccessibilityNode.ColumnIndex"/>), which names what
    /// the column tells; pressing it sorts the rows by the column, and <see cref="IAccessibilityNode.SortDirection"/>
    /// says whether they are. A leaf: what it contains is read as its label.
    /// </summary>
    ColumnHeader,
}

/// <summary>How a <see cref="AccessibilityRole.Table"/>'s rows are sorted by one of its columns.</summary>
public enum AccessibilitySortDirection : byte
{
    /// <summary>Not by this column.</summary>
    None,

    /// <summary>By this column, smallest (or first in order) at the top.</summary>
    Ascending,

    /// <summary>By this column, largest (or last in order) at the top.</summary>
    Descending,
}

/// <summary>
/// The number of a <see cref="AccessibilityRole.Slider"/>, <see cref="AccessibilityRole.ProgressIndicator"/> or
/// <see cref="AccessibilityRole.Splitter"/>, and
/// the bounds it lies within (<paramref name="Minimum"/> ≤ <paramref name="Value"/> ≤ <paramref name="Maximum"/>).
/// </summary>
public readonly record struct AccessibilityRange(double Value, double Minimum, double Maximum)
{
    /// <summary>
    /// How far one step moves the number, as <see cref="AccessibilityActions.Increment"/> and the arrow keys do; 0 for
    /// a number the user doesn't step (a progress indicator's). Assistive technology that sets the number a step on
    /// (Narrator) steps by it.
    /// </summary>
    public double SmallChange { get; init; }

    /// <summary>How far a page moves the number, as Page Up and Page Down do; 0 for none but the small step.</summary>
    public double LargeChange { get; init; }
}

/// <summary>The states of an accessible node.</summary>
[Flags]
public enum AccessibilityStates : ushort
{
    None = 0,

    /// <summary>It takes no input now.</summary>
    Disabled = 1 << 0,

    /// <summary>It can take keyboard focus.</summary>
    Focusable = 1 << 1,

    /// <summary>It has keyboard focus (the tree's <see cref="IAccessibilityTree.Focused"/>).</summary>
    Focused = 1 << 2,

    /// <summary>Its text can be read and selected but not edited.</summary>
    ReadOnly = 1 << 3,

    /// <summary>
    /// What it holds is secret (a password): its value and text are bullets, one for each UTF-16 unit of the text (so
    /// offsets stay the text's), and never what was typed.
    /// </summary>
    Protected = 1 << 4,

    /// <summary>
    /// It is ticked (a <see cref="AccessibilityRole.CheckBox"/>), chosen (a <see cref="AccessibilityRole.RadioButton"/>)
    /// or on (a <see cref="AccessibilityRole.Switch"/>).
    /// </summary>
    Checked = 1 << 5,

    /// <summary>
    /// It is the chosen one among its siblings: the page shown of those a sidebar lists, the color picked, the row
    /// selected. Among buttons it reads as a tab or radio button does.
    /// </summary>
    Selected = 1 << 6,

    /// <summary>
    /// It has items under it to show or hide (a <see cref="AccessibilityRole.TreeItem"/> with children), or a menu of
    /// commands (a <see cref="AccessibilityRole.MenuButton"/> or <see cref="AccessibilityRole.MenuItem"/>).
    /// </summary>
    Expandable = 1 << 7,

    /// <summary>The items under it show (an <see cref="Expandable"/> <see cref="AccessibilityRole.TreeItem"/>).</summary>
    Expanded = 1 << 8,
}

/// <summary>What assistive technology can do with a node, through <see cref="IAccessibilityNode.Perform"/>.</summary>
[Flags]
public enum AccessibilityActions : ushort
{
    None = 0,

    /// <summary>Does what a click or the keyboard's activation does (a button's action).</summary>
    Press = 1 << 0,

    /// <summary>Gives the node keyboard focus.</summary>
    Focus = 1 << 1,

    /// <summary>Scrolls the scrolling areas around the node as little as needed to show it.</summary>
    ScrollIntoView = 1 << 2,

    /// <summary>Scrolls a <see cref="AccessibilityRole.ScrollArea"/> or <see cref="AccessibilityRole.List"/> a page on (down).</summary>
    ScrollForward = 1 << 3,

    /// <summary>Scrolls a <see cref="AccessibilityRole.ScrollArea"/> or <see cref="AccessibilityRole.List"/> a page back (up).</summary>
    ScrollBackward = 1 << 4,

    /// <summary>Steps a <see cref="AccessibilityRole.Slider"/>'s number up, as the Up or Right arrow does (a <see cref="AccessibilityRole.Splitter"/>'s: gives its first pane more room).</summary>
    Increment = 1 << 5,

    /// <summary>Steps a <see cref="AccessibilityRole.Slider"/>'s number down, as the Down or Left arrow does (a <see cref="AccessibilityRole.Splitter"/>'s: gives its first pane less room).</summary>
    Decrement = 1 << 6,

    /// <summary>Shows the items under an <see cref="AccessibilityStates.Expandable"/> <see cref="AccessibilityRole.TreeItem"/>.</summary>
    Expand = 1 << 7,

    /// <summary>Hides the items under an <see cref="AccessibilityStates.Expanded"/> <see cref="AccessibilityRole.TreeItem"/>.</summary>
    Collapse = 1 << 8,

    /// <summary>Shows the node's context menu, the commands for it, as a secondary click or the Menu key does.</summary>
    ShowMenu = 1 << 9,

    /// <summary>
    /// Sets what the node holds, as the user editing it would: an editable's whole text
    /// (<see cref="IAccessibilityNode.SetValue(string)"/>), a slider's or splitter's number
    /// (<see cref="IAccessibilityNode.SetValue(double)"/>). Not carried out through <see cref="IAccessibilityNode.Perform"/>,
    /// which takes no value; without it the node's value is read-only to assistive technology.
    /// </summary>
    SetValue = 1 << 10,
}

/// <summary>What changed in an accessible node, told through <see cref="IPlatformView.NotifyAccessibilityChanged"/>.</summary>
[Flags]
public enum AccessibilityChanges : byte
{
    None = 0,

    /// <summary>
    /// Which children the node has, or their order (for the top level when the node is null), for a list how many
    /// items it has, and for a table how many rows and columns.
    /// </summary>
    Children = 1 << 0,

    /// <summary><see cref="IAccessibilityNode.Label"/> and <see cref="IAccessibilityNode.Help"/>.</summary>
    Label = 1 << 1,

    /// <summary>
    /// <see cref="IAccessibilityNode.Value"/>, the text of <see cref="IAccessibilityNode.Text"/>, and
    /// <see cref="IAccessibilityNode.Range"/> (the number and its bounds).
    /// </summary>
    Value = 1 << 2,

    /// <summary>
    /// <see cref="IAccessibilityNode.States"/> other than focus, <see cref="IAccessibilityNode.Actions"/>,
    /// <see cref="IAccessibilityNode.Level"/>, <see cref="IAccessibilityNode.ColumnIndex"/> and
    /// <see cref="IAccessibilityNode.SortDirection"/>.
    /// </summary>
    States = 1 << 3,

    /// <summary>The selection in <see cref="IAccessibilityNode.Text"/>.</summary>
    Selection = 1 << 4,

    /// <summary>
    /// Where nodes are: the bounds of the node and anything under it (anywhere when the node is null) may have moved.
    /// Told once per frame at most, rather than for every node a scroll moves.
    /// </summary>
    Layout = 1 << 5,

    /// <summary>
    /// Keyboard focus moved to the node (to none when it is null): the <see cref="AccessibilityStates.Focused"/> state
    /// of the node that had it and of the node that has it now changed. Told of the node that has focus already when
    /// the keys went to another item in it (<see cref="IAccessibilityTree.FocusedItem"/>).
    /// </summary>
    Focus = 1 << 6,

    /// <summary>
    /// The node and every node under it are gone for good (<see cref="IAccessibilityNode.IsAlive"/> is false): whatever
    /// shows there later is a new node. One notice covers the whole subtree; the parent's children change too.
    /// </summary>
    Removed = 1 << 7,
}

/// <summary>
/// The accessible content of a view, as the platform's assistive technology (VoiceOver, Narrator, Orca, TalkBack) sees
/// it: a tree of nodes, each with a role, a label, a value, states, bounds and actions. The platform pulls it when
/// assistive technology asks, and the handler pushes what changed (<see cref="IPlatformView.NotifyAccessibilityChanged"/>).
/// </summary>
/// <remarks>
/// <para>
/// Read only on the UI thread. Nodes are objects whose identity means something: one node stands for one thing (a
/// button, an item of a list) for as long as it is alive, and a platform keeps its own object for each node it has
/// seen. A node that dies (<see cref="AccessibilityChanges.Removed"/>) never comes back: what shows in its place
/// afterwards, even drawn by the same element (a list's row showing another item), is a new node, so that assistive
/// technology resting on the old one doesn't silently find itself on something else.
/// </para>
/// <para>
/// Nothing is made or told before the platform first pulls the tree: a handler whose tree nobody reads pays nothing.
/// </para>
/// </remarks>
public interface IAccessibilityTree
{
    /// <summary>Adds the top-level nodes, in reading order, to <paramref name="children"/>.</summary>
    void GetChildren(List<IAccessibilityNode> children);

    /// <summary>The deepest node at <paramref name="point"/> (in the view's logical coordinates), or null for none.</summary>
    IAccessibilityNode? NodeAt(Point point);

    /// <summary>The node that has keyboard focus, or null.</summary>
    IAccessibilityNode? Focused { get; }

    /// <summary>
    /// The node under <see cref="Focused"/> that the keys act on, where a control that is one stop for Tab moves among
    /// what it holds: the current row of a list, a table or a tree, the chosen segment or tab, the day of a calendar.
    /// Null for any other focused node, while nothing in it is current, and while the current item has no node (a row
    /// scrolled out of sight).
    /// </summary>
    /// <remarks>
    /// The states of neither say so: <see cref="AccessibilityStates.Focused"/> stays the focused node's. Where assistive
    /// technology follows focus (UI Automation, AT-SPI), the platform tells the item as the one with focus, or moving
    /// among them would be silent. AppKit's lists, tables and tabs keep focus and tell the item by its being selected,
    /// so there the item is told only where that wouldn't say it: a row the keys are on without its being selected, a
    /// day of a calendar, a segment. A change is told with <see cref="AccessibilityChanges.Focus"/> on the focused node.
    /// </remarks>
    IAccessibilityNode? FocusedItem { get; }
}

/// <summary>A node of an <see cref="IAccessibilityTree"/>. Read only on the UI thread.</summary>
public interface IAccessibilityNode
{
    /// <summary>
    /// Whether the node still stands for something. A dead node answers with nothing (no label, no children, empty
    /// bounds) and does nothing.
    /// </summary>
    bool IsAlive { get; }

    AccessibilityRole Role { get; }

    /// <summary>What the node is called, as read out: a button's text, a field's purpose, a text's words.</summary>
    string? Label { get; }

    /// <summary>What the node holds, as read out: an editable's text (bullets for a password); null for none.</summary>
    string? Value { get; }

    /// <summary>
    /// More about the node, read out after a pause or on request: what a tooltip says of it (a toolbar button's "Show
    /// the sidebar"); null for none, and for what would only repeat its label.
    /// </summary>
    string? Help { get; }

    AccessibilityStates States { get; }

    /// <summary>The actions <see cref="Perform"/> carries out.</summary>
    AccessibilityActions Actions { get; }

    /// <summary>Where the node is, in the view's logical coordinates, as last laid out (possibly scrolled out of sight).</summary>
    Rect Bounds { get; }

    /// <summary>The node it is a child of, or null for a top-level node.</summary>
    IAccessibilityNode? Parent { get; }

    /// <summary>Adds the node's children, in reading order, to <paramref name="children"/>.</summary>
    void GetChildren(List<IAccessibilityNode> children);

    /// <summary>
    /// For a <see cref="AccessibilityRole.ListItem"/>, <see cref="AccessibilityRole.TreeItem"/> or
    /// <see cref="AccessibilityRole.TableRow"/>, the index of its item in the list (among the items of a tree showing,
    /// among the rows of a table); -1 otherwise.
    /// </summary>
    int ItemIndex { get; }

    /// <summary>
    /// For a <see cref="AccessibilityRole.List"/>, how many items it has, made or not (for a <see cref="AccessibilityRole.Tree"/>,
    /// how many show: those at the top, and those under items expanded; for a <see cref="AccessibilityRole.Table"/>,
    /// how many rows); -1 otherwise.
    /// </summary>
    int ItemCount { get; }

    /// <summary>For a <see cref="AccessibilityRole.TreeItem"/>, how deep its item lies: 0 at the top; -1 otherwise.</summary>
    int Level { get; }

    /// <summary>
    /// For a <see cref="AccessibilityRole.Cell"/> or <see cref="AccessibilityRole.ColumnHeader"/>, the index of its column
    /// in the table, from 0; -1 otherwise.
    /// </summary>
    int ColumnIndex { get; }

    /// <summary>For a <see cref="AccessibilityRole.Table"/>, how many columns it has; -1 otherwise.</summary>
    int ColumnCount { get; }

    /// <summary>
    /// For a <see cref="AccessibilityRole.ColumnHeader"/>, whether and how the table's rows are sorted by its column;
    /// <see cref="AccessibilitySortDirection.None"/> otherwise.
    /// </summary>
    AccessibilitySortDirection SortDirection { get; }

    /// <summary>
    /// For a <see cref="AccessibilityRole.Slider"/>, <see cref="AccessibilityRole.ProgressIndicator"/> or
    /// <see cref="AccessibilityRole.Splitter"/>, its number and bounds; null otherwise.
    /// </summary>
    AccessibilityRange? Range { get; }

    /// <summary>The text of a <see cref="AccessibilityRole.TextField"/> or <see cref="AccessibilityRole.TextArea"/>; null otherwise.</summary>
    IAccessibilityText? Text { get; }

    /// <summary>
    /// The web page the node shows, whose own accessibility tree (the engine's) is what is in the node; null for every
    /// other node, which needn't say so. The node itself names it (<see cref="AccessibilityRole.Group"/>).
    /// </summary>
    IWebView? WebView => null;

    /// <summary>Carries out one of <see cref="Actions"/>; returns whether it did.</summary>
    bool Perform(AccessibilityActions action);

    /// <summary>
    /// Replaces a <see cref="AccessibilityRole.TextField"/>'s or <see cref="AccessibilityRole.TextArea"/>'s whole text
    /// with <paramref name="value"/>, as the user selecting it all and typing would (one step to undo; a single line folds
    /// line breaks into spaces); returns whether it did, never without <see cref="AccessibilityActions.SetValue"/>.
    /// </summary>
    bool SetValue(string value);

    /// <summary>
    /// Sets a <see cref="AccessibilityRole.Slider"/>'s or <see cref="AccessibilityRole.Splitter"/>'s number to
    /// <paramref name="value"/>, kept within its bounds and on its steps as the user's dragging keeps it; returns whether
    /// it did, never without <see cref="AccessibilityActions.SetValue"/> or for a number that isn't finite.
    /// </summary>
    bool SetValue(double value);
}

/// <summary>
/// The text of an editable node, for reading by character, word and line. Offsets are UTF-16 offsets into the text; a
/// password's text reads as bullets, one for each UTF-16 unit.
/// </summary>
public interface IAccessibilityText
{
    int Length { get; }

    TextRange Selection { get; }

    /// <summary>The text in <paramref name="range"/>, which lies within it.</summary>
    string GetText(TextRange range);

    /// <summary>Where <paramref name="range"/> is drawn (its first line's part), in the view's logical coordinates.</summary>
    Rect GetBounds(TextRange range);

    /// <summary>The line (from 0) that <paramref name="offset"/> is on.</summary>
    int GetLineAt(int offset);

    /// <summary>The range of line <paramref name="line"/>, its line break included.</summary>
    TextRange GetLine(int line);

    /// <summary>
    /// The word the character at <paramref name="offset"/> belongs to, by Unicode's word boundaries (UAX #29) as a double
    /// click selects one: a word's letters and digits, or a run of spaces, or a mark of punctuation between words; the
    /// empty range at the text's end for <see cref="Length"/>. Assistive technology reads and moves by words with it.
    /// </summary>
    TextRange GetWord(int offset);

    /// <summary>The offset nearest to <paramref name="point"/>, in the view's logical coordinates, or null when it isn't over the text.</summary>
    int? GetOffsetAt(Point point);

    /// <summary>Selects <paramref name="selection"/> (a caret when empty), as assistive technology moving through the text does.</summary>
    void SetSelection(TextRange selection);
}

/// <summary>How urgently assistive technology reads an announcement out (<see cref="IPlatformView.Announce"/>).</summary>
public enum AnnouncementPriority : byte
{
    /// <summary>Once it has read out what it is reading: news that can wait its turn (a document saved, a download done).</summary>
    Polite,

    /// <summary>At once, cutting off what it is reading: what the user must know now (a failure, a lost connection).</summary>
    Assertive,
}
