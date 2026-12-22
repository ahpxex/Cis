using System.Globalization;
using System.Text;

namespace Cis.Platform.Linux;

/// <summary>
/// How a node of the handler's tree reads to AT-SPI: its role, states, name, actions and attributes, and which of
/// AT-SPI's interfaces it has, by its role, as GTK 4's and the browsers' controls of each kind read to Orca.
/// </summary>
internal static class AtspiRoles
{
    /// <summary>How many nodes under one are read for its name from its content, and how deep.</summary>
    private const int ContentNameNodes = 64;
    internal const int ContentNameDepth = 4;

    /// <summary>The actions <see cref="GetActions"/> lists, in the order they are numbered.</summary>
    private static readonly AccessibilityActions[] s_listedActions =
    [
        AccessibilityActions.Press, AccessibilityActions.Expand, AccessibilityActions.Collapse, AccessibilityActions.Increment,
        AccessibilityActions.Decrement, AccessibilityActions.ShowMenu, AccessibilityActions.ScrollForward, AccessibilityActions.ScrollBackward,
    ];

    /// <summary>How many actions a node can list at most.</summary>
    public static int MaxActions => s_listedActions.Length;

    public static ulong Bit(AtspiState state) => 1UL << (int)state;

    /// <summary>The role the node reads as.</summary>
    public static AtspiRole RoleOf(IAccessibilityNode node) => node.Role switch
    {
        AccessibilityRole.Group => AtspiRole.Panel,
        AccessibilityRole.Text => AtspiRole.Label,
        AccessibilityRole.Button => AtspiRole.PushButton,
        AccessibilityRole.TextField => (node.States & AccessibilityStates.Protected) != 0 ? AtspiRole.PasswordText : AtspiRole.Entry,
        // Text to read but not edit (a book's chapter) reads as a document, as GTK's read-only text views do.
        AccessibilityRole.TextArea => (node.States & AccessibilityStates.ReadOnly) != 0 ? AtspiRole.DocumentText : AtspiRole.Text,
        AccessibilityRole.Image => AtspiRole.Image,
        AccessibilityRole.ScrollArea => AtspiRole.ScrollPane,
        AccessibilityRole.List => AtspiRole.ListBox,
        AccessibilityRole.ListItem => AtspiRole.ListItem,
        AccessibilityRole.Tree => AtspiRole.Tree,
        AccessibilityRole.TreeItem => AtspiRole.TreeItem,
        AccessibilityRole.CheckBox => AtspiRole.CheckBox,
        AccessibilityRole.Dialog => AtspiRole.Dialog,
        AccessibilityRole.Slider => AtspiRole.Slider,
        AccessibilityRole.ProgressIndicator or AccessibilityRole.BusyIndicator => AtspiRole.ProgressBar,
        // A divider the user drags reads as ARIA's focusable separator does: a separator with a value.
        AccessibilityRole.Splitter => AtspiRole.Separator,
        AccessibilityRole.SpinButton => AtspiRole.SpinButton,
        AccessibilityRole.Link => AtspiRole.Link,
        AccessibilityRole.RadioButton => AtspiRole.RadioButton,
        AccessibilityRole.RadioGroup => AtspiRole.Grouping,
        // at-spi2-core before 2.56 has no switch role: GTK 4's switch reads as a toggle button there too, checked when on.
        AccessibilityRole.Switch or AccessibilityRole.ToggleButton => AtspiRole.ToggleButton,
        AccessibilityRole.PopUpButton => AtspiRole.ComboBox,
        // As GTK's menu button and ARIA's aria-haspopup read: a button that has a popup, expanded while its menu is open.
        AccessibilityRole.MenuButton => AtspiRole.PushButton,
        AccessibilityRole.Toolbar => AtspiRole.ToolBar,
        AccessibilityRole.TabGroup => AtspiRole.PageTabList,
        AccessibilityRole.Tab => AtspiRole.PageTab,
        // A button showing or hiding what is under it, as GTK's expander reads: expandable, expanded while shown.
        AccessibilityRole.Disclosure => AtspiRole.PushButton,
        AccessibilityRole.MenuBar => AtspiRole.MenuBar,
        AccessibilityRole.Menu => AtspiRole.Menu,
        AccessibilityRole.MenuItem => AtspiRole.MenuItem,
        AccessibilityRole.Table => AtspiRole.Table,
        AccessibilityRole.TableRow => AtspiRole.TableRow,
        AccessibilityRole.Cell => AtspiRole.TableCell,
        AccessibilityRole.ColumnHeader => AtspiRole.ColumnHeader,
        _ => AtspiRole.Panel,
    };

    /// <summary>A role's name as at-spi2-core spells it (<c>atspi_role_get_name</c>).</summary>
    public static string RoleName(AtspiRole role) => role switch
    {
        AtspiRole.CheckBox => "check box",
        AtspiRole.CheckMenuItem => "check menu item",
        AtspiRole.ColumnHeader => "column header",
        AtspiRole.ComboBox => "combo box",
        AtspiRole.Dialog => "dialog",
        AtspiRole.Frame => "frame",
        AtspiRole.Image => "image",
        AtspiRole.Label => "label",
        AtspiRole.List => "list",
        AtspiRole.ListItem => "list item",
        AtspiRole.Menu => "menu",
        AtspiRole.MenuBar => "menu bar",
        AtspiRole.MenuItem => "menu item",
        AtspiRole.PageTab => "page tab",
        AtspiRole.PageTabList => "page tab list",
        AtspiRole.Panel => "panel",
        AtspiRole.PasswordText => "password text",
        AtspiRole.ProgressBar => "progress bar",
        AtspiRole.PushButton => "push button",
        AtspiRole.RadioButton => "radio button",
        AtspiRole.ScrollPane => "scroll pane",
        AtspiRole.Separator => "separator",
        AtspiRole.Slider => "slider",
        AtspiRole.SpinButton => "spin button",
        AtspiRole.Table => "table",
        AtspiRole.TableCell => "table cell",
        AtspiRole.Text => "text",
        AtspiRole.ToggleButton => "toggle button",
        AtspiRole.ToolBar => "tool bar",
        AtspiRole.Tree => "tree",
        AtspiRole.Window => "window",
        AtspiRole.Application => "application",
        AtspiRole.Entry => "entry",
        AtspiRole.Link => "link",
        AtspiRole.TableRow => "table row",
        AtspiRole.TreeItem => "tree item",
        AtspiRole.DocumentText => "document text",
        AtspiRole.ListBox => "list box",
        AtspiRole.Grouping => "grouping",
        _ => "unknown",
    };

    /// <summary>
    /// The role's name as read out: <see cref="RoleName"/>, but for what reads as a role of another kind (a switch reads
    /// as a toggle button, a splitter as a separator, a disclosure as a button).
    /// </summary>
    public static string LocalizedRoleName(IAccessibilityNode node) => node.Role switch
    {
        AccessibilityRole.Switch => "switch",
        AccessibilityRole.Splitter => "splitter",
        AccessibilityRole.BusyIndicator => "busy indicator",
        AccessibilityRole.RadioGroup => "radio group",
        _ => RoleName(RoleOf(node)),
    };

    /// <summary>
    /// The node's states (<see cref="AtspiState"/> bits), but those that follow the window and layout rather than the
    /// node: <see cref="AtspiState.Focused"/> (<paramref name="focused"/>, which an item keys act on has rather than the
    /// control it is in, and can then take focus too) and <see cref="AtspiState.Showing"/> (<paramref name="showing"/>).
    /// </summary>
    public static ulong StatesOf(IAccessibilityNode node, bool focused, bool showing)
    {
        if (!node.IsAlive) return Bit(AtspiState.Defunct);
        var states = node.States;
        var role = node.Role;
        var set = Bit(AtspiState.Visible);
        if (showing) set |= Bit(AtspiState.Showing);
        if ((states & AccessibilityStates.Disabled) == 0) set |= Bit(AtspiState.Enabled) | Bit(AtspiState.Sensitive);
        if ((states & AccessibilityStates.Focusable) != 0) set |= Bit(AtspiState.Focusable);
        if (focused) set |= Bit(AtspiState.Focused) | Bit(AtspiState.Focusable);
        if (node.Help is not null) set |= Bit(AtspiState.HasTooltip);
        switch (role)
        {
            case AccessibilityRole.TextField or AccessibilityRole.TextArea:
                set |= Bit(role == AccessibilityRole.TextField ? AtspiState.SingleLine : AtspiState.MultiLine) | Bit(AtspiState.SelectableText);
                if ((states & AccessibilityStates.ReadOnly) != 0) set |= Bit(AtspiState.ReadOnly);
                else set |= Bit(AtspiState.Editable);
                break;
            case AccessibilityRole.CheckBox or AccessibilityRole.Switch or AccessibilityRole.RadioButton:
                set |= Bit(AtspiState.Checkable);
                if ((states & AccessibilityStates.Checked) != 0) set |= Bit(AtspiState.Checked);
                break;
            case AccessibilityRole.ToggleButton:
                // In, as GTK's toggle button reads (ARIA's pressed).
                set |= Bit(AtspiState.Checkable);
                if ((states & AccessibilityStates.Checked) != 0) set |= Bit(AtspiState.Pressed) | Bit(AtspiState.Checked);
                break;
            case AccessibilityRole.MenuItem:
                if ((states & AccessibilityStates.Checked) != 0) set |= Bit(AtspiState.Checkable) | Bit(AtspiState.Checked);
                break;
            case AccessibilityRole.BusyIndicator:
                set |= Bit(AtspiState.Busy) | Bit(AtspiState.Indeterminate);
                break;
            case AccessibilityRole.Dialog:
                set |= Bit(AtspiState.Modal);
                break;
            case AccessibilityRole.PopUpButton or AccessibilityRole.MenuButton:
                set |= Bit(AtspiState.HasPopup);
                break;
            case AccessibilityRole.Slider or AccessibilityRole.Splitter:
                var bounds = node.Bounds;
                // A splitter between panes side by side is a tall bar the user drags sideways.
                var across = role == AccessibilityRole.Splitter ? bounds.Height >= bounds.Width : bounds.Width >= bounds.Height;
                set |= Bit(across ? AtspiState.Horizontal : AtspiState.Vertical);
                break;
        }
        if (IsSelectable(node))
        {
            set |= Bit(AtspiState.Selectable);
            if (IsChosen(node)) set |= Bit(AtspiState.Selected);
        }
        if (IsExpandable(node))
        {
            set |= Bit(AtspiState.Expandable);
            set |= Bit((states & AccessibilityStates.Expanded) != 0 ? AtspiState.Expanded : AtspiState.Collapsed);
        }
        return set;
    }

    /// <summary>The states <see cref="StatesOf"/> gives that don't follow the node's own: told on focus and layout, not with its states.</summary>
    public static ulong ElsewhereStates => Bit(AtspiState.Focused) | Bit(AtspiState.Showing);

    /// <summary>Whether the node shows and hides something: a tree's item with items under it, a disclosure, a pop-up or menu button, a submenu's item.</summary>
    public static bool IsExpandable(IAccessibilityNode node) => node.Role switch
    {
        AccessibilityRole.TreeItem => (node.States & AccessibilityStates.Expandable) != 0,
        AccessibilityRole.Disclosure or AccessibilityRole.PopUpButton or AccessibilityRole.MenuButton => true,
        AccessibilityRole.MenuItem => (node.States & (AccessibilityStates.Expandable | AccessibilityStates.Expanded)) != 0,
        _ => false,
    };

    /// <summary>Whether the node is one of several its parent chooses among: a radio button, a tab, a list's, tree's or table's row.</summary>
    public static bool IsSelectable(IAccessibilityNode node) => node.Role is AccessibilityRole.RadioButton or AccessibilityRole.Tab or
        AccessibilityRole.ListItem or AccessibilityRole.TreeItem or AccessibilityRole.TableRow;

    /// <summary>Whether the node is the chosen one among its siblings: a radio button checked, anything else selected.</summary>
    public static bool IsChosen(IAccessibilityNode node) =>
        (node.States & (node.Role == AccessibilityRole.RadioButton ? AccessibilityStates.Checked : AccessibilityStates.Selected)) != 0;

    /// <summary>Whether the node holds a choice among its children (AT-SPI's Selection interface).</summary>
    public static bool HasSelection(IAccessibilityNode node) => node.Role is AccessibilityRole.RadioGroup or AccessibilityRole.TabGroup or
        AccessibilityRole.List or AccessibilityRole.Tree or AccessibilityRole.Table;

    /// <summary>Whether the node's value is a number within bounds: a slider's, a progress indicator's, a splitter's.</summary>
    public static bool IsNumeric(IAccessibilityNode node) =>
        node.Role is AccessibilityRole.Slider or AccessibilityRole.ProgressIndicator or AccessibilityRole.Splitter;

    /// <summary>
    /// Whether the node has AT-SPI's Value interface: a number within bounds. A value that is words (a pop-up button's
    /// choice, a spin button's part) is read through the Text interface, as GTK's combo boxes and spin buttons are.
    /// </summary>
    public static bool HasValue(IAccessibilityNode node) => IsNumeric(node) && node.Range is not null;

    /// <summary>Whether the node's text can be edited by assistive technology (AT-SPI's EditableText interface).</summary>
    public static bool HasEditableText(IAccessibilityNode node) => node.Text is not null &&
        node.Role is AccessibilityRole.TextField or AccessibilityRole.TextArea && (node.States & AccessibilityStates.ReadOnly) == 0;

    /// <summary>Whether the node is a link in the text of its parent (AT-SPI's Hyperlink interface).</summary>
    public static bool IsLinkInText(IAccessibilityNode node) => node.Role == AccessibilityRole.Link && node.Parent?.Text is not null;

    // ---- names ----------------------------------------------------------------------------------------------

    /// <summary>
    /// The node's name: its label, or, for a role whose name comes from what it holds (an item, a row, a cell, a button
    /// with only a picture and a word in it), the names of what it holds, one after another, as ARIA's "name from
    /// content" and GTK 4 work it out: Orca reads an item by its name, so a row of a table or a sidebar item made of an
    /// icon and a label would be read as nothing.
    /// </summary>
    public static string NameOf(IAccessibilityNode node)
    {
        if (!string.IsNullOrEmpty(node.Label) || !TakesNameFromContent(node.Role)) return node.Label ?? "";
        var name = new StringBuilder();
        var budget = ContentNameNodes;
        AppendContent(node, name, ref budget, 0);
        return name.ToString();
    }

    /// <summary>Whether the node has no label of its own and reads the names of what it holds as its name.</summary>
    public static bool IsNamedByContent(IAccessibilityNode node) => TakesNameFromContent(node.Role) && string.IsNullOrEmpty(node.Label);

    private static bool TakesNameFromContent(AccessibilityRole role) => role is AccessibilityRole.Button or AccessibilityRole.Link
        or AccessibilityRole.CheckBox or AccessibilityRole.Switch or AccessibilityRole.ToggleButton or AccessibilityRole.RadioButton
        or AccessibilityRole.ListItem or AccessibilityRole.TreeItem or AccessibilityRole.TableRow or AccessibilityRole.Cell
        or AccessibilityRole.ColumnHeader or AccessibilityRole.MenuItem or AccessibilityRole.Tab or AccessibilityRole.Disclosure;

    private static void AppendContent(IAccessibilityNode node, StringBuilder name, ref int budget, int depth)
    {
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        foreach (var child in children)
        {
            if (--budget < 0) return;
            if (child.Label is { Length: > 0 } label)
            {
                if (name.Length > 0) name.Append(' ');
                name.Append(label);
            }
            else if (depth + 1 < ContentNameDepth)
            {
                AppendContent(child, name, ref budget, depth + 1);
            }
        }
    }

    // ---- actions --------------------------------------------------------------------------------------------

    /// <summary>
    /// The actions the node lists, as AT-SPI's Action interface numbers them: those of
    /// <see cref="IAccessibilityNode.Actions"/> that are done by name (not focusing, scrolling into view or setting a
    /// value, which have their own methods), in a fixed order. Returns how many it wrote to <paramref name="actions"/>
    /// (at least <see cref="MaxActions"/> long).
    /// </summary>
    public static int GetActions(IAccessibilityNode node, Span<AccessibilityActions> actions)
    {
        var offered = node.Actions;
        var count = 0;
        foreach (var action in s_listedActions)
        {
            if ((offered & action) != 0) actions[count++] = action;
        }
        return count;
    }

    /// <summary>The name an action goes by, as GTK's and the browsers' controls name theirs.</summary>
    public static string ActionName(IAccessibilityNode node, AccessibilityActions action) => action switch
    {
        AccessibilityActions.Press => node.Role switch
        {
            AccessibilityRole.Link => "jump",
            AccessibilityRole.CheckBox or AccessibilityRole.Switch or AccessibilityRole.ToggleButton => "toggle",
            _ => "click",
        },
        AccessibilityActions.Expand => "expand",
        AccessibilityActions.Collapse => "collapse",
        AccessibilityActions.Increment => "increment",
        AccessibilityActions.Decrement => "decrement",
        AccessibilityActions.ShowMenu => "showmenu",
        AccessibilityActions.ScrollForward => "scroll-forward",
        AccessibilityActions.ScrollBackward => "scroll-backward",
        _ => "",
    };

    /// <summary>The action's name as read out.</summary>
    public static string ActionLocalizedName(IAccessibilityNode node, AccessibilityActions action) => action switch
    {
        AccessibilityActions.Press => node.Role switch
        {
            AccessibilityRole.Link => "Jump",
            AccessibilityRole.CheckBox or AccessibilityRole.Switch or AccessibilityRole.ToggleButton => "Toggle",
            _ => "Click",
        },
        AccessibilityActions.Expand => "Expand",
        AccessibilityActions.Collapse => "Collapse",
        AccessibilityActions.Increment => "Increment",
        AccessibilityActions.Decrement => "Decrement",
        AccessibilityActions.ShowMenu => "Show menu",
        AccessibilityActions.ScrollForward => "Scroll forward",
        AccessibilityActions.ScrollBackward => "Scroll backward",
        _ => "",
    };

    /// <summary>What the action does, as read out on request.</summary>
    public static string ActionDescription(IAccessibilityNode node, AccessibilityActions action) => action switch
    {
        AccessibilityActions.Press => node.Role switch
        {
            AccessibilityRole.Link => "Follows the link",
            AccessibilityRole.CheckBox or AccessibilityRole.Switch or AccessibilityRole.ToggleButton => "Switches it on or off",
            AccessibilityRole.RadioButton or AccessibilityRole.Tab or AccessibilityRole.ListItem or AccessibilityRole.TreeItem or
                AccessibilityRole.TableRow => "Chooses it",
            AccessibilityRole.ColumnHeader => "Sorts by the column",
            AccessibilityRole.PopUpButton => "Shows the choices",
            AccessibilityRole.MenuButton => "Shows its commands",
            _ => "Presses it",
        },
        AccessibilityActions.Expand => "Shows what is under it",
        AccessibilityActions.Collapse => "Hides what is under it",
        AccessibilityActions.Increment => "Steps the value up",
        AccessibilityActions.Decrement => "Steps the value down",
        AccessibilityActions.ShowMenu => "Shows its commands",
        AccessibilityActions.ScrollForward => "Scrolls a page on",
        AccessibilityActions.ScrollBackward => "Scrolls a page back",
        _ => "",
    };

    /// <summary>Whether a node of <paramref name="role"/> says its value in words beside (or instead of) a number.</summary>
    private static bool ReadsValueInWords(AccessibilityRole role) => role is AccessibilityRole.PopUpButton or AccessibilityRole.SpinButton
        or AccessibilityRole.Slider or AccessibilityRole.ProgressIndicator or AccessibilityRole.Splitter;

    // ---- attributes ---------------------------------------------------------------------------------------

    /// <summary>
    /// The node's object attributes, as Orca reads them: where an item is in its list (<c>posinset</c>,
    /// <c>setsize</c>, which the list has too), a tree item's <c>level</c>, a column header's <c>sort</c>, the words of a value (<c>valuetext</c>:
    /// a pop-up button's choice, a slider's "2×"), and the toolkit.
    /// </summary>
    public static void GetAttributes(IAccessibilityNode node, List<KeyValuePair<string, string>> attributes)
    {
        attributes.Add(new("toolkit", "Cis"));
        var role = node.Role;
        if (role is AccessibilityRole.ListItem or AccessibilityRole.TreeItem or AccessibilityRole.TableRow && node.ItemIndex >= 0)
        {
            attributes.Add(new("posinset", (node.ItemIndex + 1).ToString(CultureInfo.InvariantCulture)));
            // The list, tree or table the item is in is its parent: a tree's items are its children, each with its level.
            if (node.Parent?.ItemCount is >= 0 and var count) attributes.Add(new("setsize", count.ToString(CultureInfo.InvariantCulture)));
        }
        // The list says it of itself too: Orca reads "List with 20 items" from there, and without it counts the items it
        // finds, which in a virtual list are only the rows on screen.
        if (role is AccessibilityRole.List or AccessibilityRole.Tree && node.ItemCount is >= 0 and var items)
        {
            attributes.Add(new("setsize", items.ToString(CultureInfo.InvariantCulture)));
        }
        if (role == AccessibilityRole.TreeItem && node.Level >= 0) attributes.Add(new("level", (node.Level + 1).ToString(CultureInfo.InvariantCulture)));
        if (role == AccessibilityRole.ColumnHeader && node.SortDirection != AccessibilitySortDirection.None)
        {
            attributes.Add(new("sort", node.SortDirection == AccessibilitySortDirection.Ascending ? "ascending" : "descending"));
        }
        // ARIA's aria-valuetext, which Orca reads a combo box's, a slider's and a spin button's value from before all else:
        // of a combo box without it, it reads what it finds selected in a list under it, which a pop-up button hasn't.
        if (ReadsValueInWords(role) && node.Value is { Length: > 0 } value) attributes.Add(new("valuetext", value));
    }
}
