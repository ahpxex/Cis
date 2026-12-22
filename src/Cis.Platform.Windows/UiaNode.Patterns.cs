using System.Text;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.UIAutomation;

namespace Cis.Platform.Windows;

// How each role reads to UI Automation, and the patterns the node supports by it.
internal sealed unsafe partial class UiaNode
{
    /// <summary>How many nodes under one are read for its name from its content, and how deep.</summary>
    private const int ContentNameNodes = 64;
    internal const int ContentNameDepth = 4;

    /// <summary>
    /// The node's name: its label, or, for a role whose name comes from what it holds (an item, a row, a cell, a button
    /// with only a picture and a word in it), the names of what it holds, one after another. AppKit works this out for
    /// itself from a row's children; UI Automation's clients read an item's Name, so a row of the files table, a tree's
    /// folder or a sidebar item made of an icon and a label would be read as nothing. Follows ARIA's "name from
    /// content": each node under it gives its own name if it has one and the names of what it holds if it hasn't.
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

    /// <summary>The control type the node reads as, by its role, as the system's own controls of that kind read.</summary>
    public static int ControlTypeOf(IAccessibilityNode node) => node.Role switch
    {
        AccessibilityRole.Text => UIA_TextControlTypeId,
        AccessibilityRole.Button => UIA_ButtonControlTypeId,
        AccessibilityRole.TextField => UIA_EditControlTypeId,
        // Text to read but not edit (a book's chapter) reads as a document, as a browser's page does.
        AccessibilityRole.TextArea => (node.States & AccessibilityStates.ReadOnly) != 0 ? UIA_DocumentControlTypeId : UIA_EditControlTypeId,
        AccessibilityRole.Image => UIA_ImageControlTypeId,
        AccessibilityRole.ScrollArea => UIA_PaneControlTypeId,
        AccessibilityRole.List => UIA_ListControlTypeId,
        AccessibilityRole.ListItem => UIA_ListItemControlTypeId,
        AccessibilityRole.Tree => UIA_TreeControlTypeId,
        AccessibilityRole.TreeItem => UIA_TreeItemControlTypeId,
        AccessibilityRole.CheckBox => UIA_CheckBoxControlTypeId,
        // A pane that says it is a dialog (IsDialog, and by name: Narrator reads the name), as a browser's dialogs read.
        AccessibilityRole.Dialog => UIA_PaneControlTypeId,
        AccessibilityRole.Slider => UIA_SliderControlTypeId,
        AccessibilityRole.ProgressIndicator or AccessibilityRole.BusyIndicator => UIA_ProgressBarControlTypeId,
        // WPF's GridSplitter reads so: a thumb, with the first pane's length as its range value.
        AccessibilityRole.Splitter => UIA_ThumbControlTypeId,
        AccessibilityRole.SpinButton => UIA_SpinnerControlTypeId,
        AccessibilityRole.Link => UIA_HyperlinkControlTypeId,
        AccessibilityRole.RadioButton => UIA_RadioButtonControlTypeId,
        AccessibilityRole.RadioGroup => UIA_GroupControlTypeId,
        // WinUI's ToggleSwitch and ToggleButton read so: buttons with the toggle pattern (a switch named so, LocalizedControlType).
        AccessibilityRole.Switch or AccessibilityRole.ToggleButton => UIA_ButtonControlTypeId,
        // One that opens commands is no choice among several: a button that expands, as WinUI's DropDownButton reads.
        AccessibilityRole.PopUpButton => IsMenuButton(node) ? UIA_ButtonControlTypeId : UIA_ComboBoxControlTypeId,
        AccessibilityRole.Toolbar => UIA_ToolBarControlTypeId,
        AccessibilityRole.TabGroup => UIA_TabControlTypeId,
        AccessibilityRole.Tab => UIA_TabItemControlTypeId,
        AccessibilityRole.Disclosure => UIA_ButtonControlTypeId,
        AccessibilityRole.MenuBar => UIA_MenuBarControlTypeId,
        AccessibilityRole.Menu => UIA_MenuControlTypeId,
        AccessibilityRole.MenuItem => UIA_MenuItemControlTypeId,
        AccessibilityRole.Table => UIA_TableControlTypeId,
        AccessibilityRole.TableRow or AccessibilityRole.Cell => UIA_DataItemControlTypeId,
        AccessibilityRole.ColumnHeader => UIA_HeaderItemControlTypeId,
        _ => UIA_GroupControlTypeId,
    };

    /// <summary>What a role is called where its control type's own name isn't it (<c>LocalizedControlType</c>), or null.</summary>
    public static string? ControlTypeNameOf(AccessibilityRole role) => role switch
    {
        AccessibilityRole.Switch => "toggle switch",
        AccessibilityRole.Dialog => "dialog",
        _ => null,
    };

    /// <summary>Whether the node supports the pattern <paramref name="patternId"/>.</summary>
    public static bool Supports(IAccessibilityNode node, int patternId)
    {
        var role = node.Role;
        var actions = node.Actions;
        return patternId switch
        {
            UIA_InvokePatternId => (actions & AccessibilityActions.Press) != 0 && !HasTogglePattern(node) && !HasSelectionItemPattern(node) &&
                role != AccessibilityRole.TreeItem && (role != AccessibilityRole.PopUpButton || IsMenuButton(node)),
            UIA_TogglePatternId => HasTogglePattern(node),
            UIA_ValuePatternId => HasValuePattern(node),
            UIA_RangeValuePatternId => IsNumeric(node) && node.Range is not null,
            UIA_ExpandCollapsePatternId => HasExpandCollapsePattern(node),
            UIA_SelectionPatternId => role is AccessibilityRole.RadioGroup or AccessibilityRole.TabGroup or AccessibilityRole.List or
                AccessibilityRole.Tree or AccessibilityRole.Table,
            UIA_SelectionItemPatternId => HasSelectionItemPattern(node),
            UIA_ScrollItemPatternId => (actions & AccessibilityActions.ScrollIntoView) != 0,
            UIA_GridPatternId or UIA_TablePatternId => role == AccessibilityRole.Table,
            UIA_GridItemPatternId or UIA_TableItemPatternId => role == AccessibilityRole.Cell,
            UIA_TextPatternId => node.Text is not null,
            _ => false,
        };
    }

    /// <summary>Whether the node's value is a number within bounds: a slider's, a progress indicator's, a splitter's.</summary>
    public static bool IsNumeric(IAccessibilityNode node) =>
        node.Role is AccessibilityRole.Slider or AccessibilityRole.ProgressIndicator or AccessibilityRole.Splitter;

    /// <summary>
    /// Whether the node reads a value as text (the value pattern): an editable's text (not a document's), a pop-up
    /// button's choice, a spin button's part, and the value of any other node that has one but for numbers and toggles,
    /// which have their own patterns.
    /// </summary>
    public static bool HasValuePattern(IAccessibilityNode node) => node.Role switch
    {
        // A read-only text area reads as a document, whose content is read through its text pattern: as a value it
        // would be a book's whole chapter copied out at each question.
        AccessibilityRole.TextArea => (node.States & AccessibilityStates.ReadOnly) == 0,
        AccessibilityRole.PopUpButton => !IsMenuButton(node),
        AccessibilityRole.TextField or AccessibilityRole.SpinButton => true,
        AccessibilityRole.Slider or AccessibilityRole.ProgressIndicator or AccessibilityRole.Splitter or AccessibilityRole.BusyIndicator or
            AccessibilityRole.CheckBox or AccessibilityRole.RadioButton or AccessibilityRole.Switch or AccessibilityRole.ToggleButton or
            AccessibilityRole.Text => false,
        _ => node.Value is not null,
    };

    /// <summary>Whether the node is a button that opens a menu of commands, rather than of the choices it shows one of.</summary>
    private static bool IsMenuButton(IAccessibilityNode node) =>
        node.Role == AccessibilityRole.PopUpButton && (node.States & AccessibilityStates.Expandable) != 0;

    /// <summary>The node's value as the value pattern reads it.</summary>
    public static string ValueOf(IAccessibilityNode node) => node.Value ?? "";

    /// <summary>Whether the node is switched on and off (the toggle pattern): a check box, a switch, a toggle button, a checked menu item.</summary>
    public static bool HasTogglePattern(IAccessibilityNode node) => node.Role switch
    {
        AccessibilityRole.CheckBox or AccessibilityRole.Switch or AccessibilityRole.ToggleButton => true,
        AccessibilityRole.MenuItem => (node.States & AccessibilityStates.Checked) != 0,
        _ => false,
    };

    public static int ToggleStateOf(IAccessibilityNode node) => (node.States & AccessibilityStates.Checked) != 0 ? ToggleState_On : ToggleState_Off;

    /// <summary>
    /// Whether the node shows and hides something (the expand and collapse pattern): a tree's item, a disclosure, a
    /// pop-up button (its menu), a menu item with a submenu.
    /// </summary>
    public static bool HasExpandCollapsePattern(IAccessibilityNode node) => node.Role switch
    {
        AccessibilityRole.TreeItem or AccessibilityRole.Disclosure or AccessibilityRole.PopUpButton => true,
        AccessibilityRole.MenuItem => (node.States & (AccessibilityStates.Expandable | AccessibilityStates.Expanded)) != 0,
        _ => false,
    };

    public static int ExpandCollapseStateOf(IAccessibilityNode node)
    {
        var states = node.States;
        if ((states & AccessibilityStates.Expanded) != 0) return ExpandCollapseState_Expanded;
        // A tree's item with nothing under it is a leaf.
        return node.Role == AccessibilityRole.TreeItem && (states & AccessibilityStates.Expandable) == 0 ? ExpandCollapseState_LeafNode : ExpandCollapseState_Collapsed;
    }

    /// <summary>Whether the node is one of several to choose from (the selection item pattern): a radio button, a tab, a list's, tree's or table's row.</summary>
    public static bool HasSelectionItemPattern(IAccessibilityNode node) =>
        node.Role is AccessibilityRole.RadioButton or AccessibilityRole.Tab or AccessibilityRole.ListItem or AccessibilityRole.TreeItem or
            AccessibilityRole.TableRow;

    /// <summary>Whether the node is the chosen one among its siblings: a radio button checked, anything else selected.</summary>
    public static bool IsSelected(IAccessibilityNode node) =>
        (node.States & (node.Role == AccessibilityRole.RadioButton ? AccessibilityStates.Checked : AccessibilityStates.Selected)) != 0;

    // ---- IInvokeProvider --------------------------------------------------------------------------------------

    public int Invoke() => PostAction(AccessibilityActions.Press);

    // ---- IToggleProvider --------------------------------------------------------------------------------------

    public int Toggle() => Act(static node => node.Perform(AccessibilityActions.Press));

    public int GetToggleState(int* state)
    {
        *state = ToggleState_Off;
        var read = ToggleState_Off;
        var hr = Read(node =>
        {
            read = ToggleStateOf(node);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *state = read;
        return hr;
    }

    // ---- IValueProvider ---------------------------------------------------------------------------------------

    int IValueProvider.SetValue(char* value)
    {
        var text = new string(value);
        return Read(node =>
            (node.States & AccessibilityStates.Disabled) != 0 ? UIA_E_ELEMENTNOTENABLED :
            (node.Actions & AccessibilityActions.SetValue) == 0 || node.Role is not (AccessibilityRole.TextField or AccessibilityRole.TextArea) ? UIA_E_INVALIDOPERATION :
            node.SetValue(text) ? Ole32.NOERROR : UIA_E_INVALIDOPERATION);
    }

    int IValueProvider.GetValue(char** value)
    {
        *value = null;
        string? read = null;
        var hr = Read(node =>
        {
            read = ValueOf(node);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *value = OleAut32.AllocString(read);
        return hr;
    }

    int IValueProvider.GetIsReadOnly(int* readOnly)
    {
        *readOnly = 1;
        var read = true;
        var hr = Read(node =>
        {
            read = (node.Actions & AccessibilityActions.SetValue) == 0 || node.Role is not (AccessibilityRole.TextField or AccessibilityRole.TextArea);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *readOnly = read ? 1 : 0;
        return hr;
    }

    // ---- IRangeValueProvider ----------------------------------------------------------------------------------

    int IRangeValueProvider.SetValue(double value) => Read(node =>
        (node.States & AccessibilityStates.Disabled) != 0 ? UIA_E_ELEMENTNOTENABLED :
        (node.Actions & AccessibilityActions.SetValue) == 0 || node.Role is not (AccessibilityRole.Slider or AccessibilityRole.Splitter) ? UIA_E_INVALIDOPERATION :
        !double.IsFinite(value) ? Ole32.E_INVALIDARG :
        node.SetValue(value) ? Ole32.NOERROR : UIA_E_INVALIDOPERATION);

    int IRangeValueProvider.GetValue(double* value) => ReadRange(value, static range => range.Value);

    int IRangeValueProvider.GetMinimum(double* minimum) => ReadRange(minimum, static range => range.Minimum);

    int IRangeValueProvider.GetMaximum(double* maximum) => ReadRange(maximum, static range => range.Maximum);

    // Clients that step the number (Narrator) set it a step on: 0 for one the user doesn't step.
    int IRangeValueProvider.GetSmallChange(double* change) => ReadRange(change, static range => range.SmallChange);

    int IRangeValueProvider.GetLargeChange(double* change) => ReadRange(change, static range => range.LargeChange > 0 ? range.LargeChange : range.SmallChange);

    int IRangeValueProvider.GetIsReadOnly(int* readOnly)
    {
        *readOnly = 1;
        var read = true;
        var hr = Read(node =>
        {
            read = (node.Actions & AccessibilityActions.SetValue) == 0 || node.Role is not (AccessibilityRole.Slider or AccessibilityRole.Splitter);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *readOnly = read ? 1 : 0;
        return hr;
    }

    private int ReadRange(double* result, Func<AccessibilityRange, double> part)
    {
        *result = 0;
        var read = 0.0;
        var hr = Read(node =>
        {
            if (node.Range is not { } range) return UIA_E_NOTSUPPORTED;
            read = part(range);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *result = read;
        return hr;
    }

    // ---- IExpandCollapseProvider ------------------------------------------------------------------------------

    public int Expand() => Act(static node =>
    {
        if ((node.States & AccessibilityStates.Expanded) != 0) return true;
        var actions = node.Actions;
        if ((actions & AccessibilityActions.Expand) != 0) return node.Perform(AccessibilityActions.Expand);
        // A disclosure and a pop-up button show what they hold by being pressed.
        return node.Role != AccessibilityRole.TreeItem && (actions & AccessibilityActions.Press) != 0 && node.Perform(AccessibilityActions.Press);
    });

    public int Collapse() => Act(static node =>
    {
        if ((node.States & AccessibilityStates.Expanded) == 0) return true;
        var actions = node.Actions;
        if ((actions & AccessibilityActions.Collapse) != 0) return node.Perform(AccessibilityActions.Collapse);
        return node.Role is AccessibilityRole.Disclosure && (actions & AccessibilityActions.Press) != 0 && node.Perform(AccessibilityActions.Press);
    });

    public int GetExpandCollapseState(int* state)
    {
        *state = ExpandCollapseState_Collapsed;
        var read = ExpandCollapseState_Collapsed;
        var hr = Read(node =>
        {
            read = ExpandCollapseStateOf(node);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *state = read;
        return hr;
    }

    // ---- ISelectionProvider -----------------------------------------------------------------------------------

    int ISelectionProvider.GetSelection(void** selection)
    {
        *selection = null;
        List<UiaNode>? chosen = null;
        var hr = Read(node =>
        {
            chosen = new List<UiaNode>();
            foreach (var child in _bridge.ChildrenOf(node))
            {
                if (HasSelectionItemPattern(child) && IsSelected(child) && _bridge.NodeOf(child) is { } provider) chosen.Add(provider);
            }
            return Ole32.NOERROR;
        });
        if (hr >= 0) *selection = ProviderArray(chosen!);
        return hr;
    }

    public int GetCanSelectMultiple(int* multiple)
    {
        // A list the user can select several rows of says so only by having them selected.
        *multiple = 0;
        var read = false;
        var hr = Read(node =>
        {
            var count = 0;
            foreach (var child in _bridge.ChildrenOf(node))
            {
                if (HasSelectionItemPattern(child) && IsSelected(child)) count++;
            }
            read = count > 1;
            return Ole32.NOERROR;
        });
        if (hr >= 0) *multiple = read ? 1 : 0;
        return hr;
    }

    public int GetIsSelectionRequired(int* required)
    {
        *required = 0;
        var read = false;
        var hr = Read(node =>
        {
            // One of a set of radio buttons or tabs is always chosen.
            read = node.Role is AccessibilityRole.RadioGroup or AccessibilityRole.TabGroup;
            return Ole32.NOERROR;
        });
        if (hr >= 0) *required = read ? 1 : 0;
        return hr;
    }

    /// <summary>A <c>SAFEARRAY</c> of the providers' <c>IRawElementProviderSimple</c> pointers.</summary>
    internal static void* ProviderArray(List<UiaNode> providers)
    {
        var pointers = new nint[providers.Count];
        for (var i = 0; i < providers.Count; i++) pointers[i] = (nint)ComObjects.InterfaceOf<IRawElementProviderSimple>(providers[i]);
        try
        {
            return OleAut32.UnknownArray(pointers);
        }
        finally
        {
            foreach (var pointer in pointers) _ = ((IUnknown*)pointer)->Release();
        }
    }

    // ---- ISelectionItemProvider -------------------------------------------------------------------------------

    int ISelectionItemProvider.Select() => Act(static node => IsSelected(node) || node.Perform(AccessibilityActions.Press));

    int ISelectionItemProvider.AddToSelection() => Act(static node => IsSelected(node) || node.Perform(AccessibilityActions.Press));

    // Only the user's own gestures take a choice back: a row selected stays so until another is.
    int ISelectionItemProvider.RemoveFromSelection() => Read(static node => IsSelected(node) ? UIA_E_INVALIDOPERATION : Ole32.NOERROR);

    public int GetIsSelected(int* selected)
    {
        *selected = 0;
        var read = false;
        var hr = Read(node =>
        {
            read = IsSelected(node);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *selected = read ? 1 : 0;
        return hr;
    }

    public int GetSelectionContainer(void** container)
    {
        *container = null;
        UiaNode? found = null;
        var hr = Read(node =>
        {
            found = _bridge.NodeOf(node.Parent);
            return Ole32.NOERROR;
        });
        if (hr >= 0 && found is not null) *container = ComObjects.InterfaceOf<IRawElementProviderSimple>(found);
        return hr;
    }

    // ---- IScrollItemProvider ----------------------------------------------------------------------------------

    int IScrollItemProvider.ScrollIntoView() => Read(static node => node.Perform(AccessibilityActions.ScrollIntoView) ? Ole32.NOERROR : UIA_E_INVALIDOPERATION);

    // ---- IGridProvider and ITableProvider ---------------------------------------------------------------------

    public int GetItem(int row, int column, void** item)
    {
        *item = null;
        UiaNode? found = null;
        var hr = Read(node =>
        {
            if (row < 0 || column < 0 || row >= Math.Max(node.ItemCount, 0) || column >= Math.Max(node.ColumnCount, 0)) return Ole32.E_INVALIDARG;
            found = _bridge.NodeOf(CellOf(node, row, column));
            return Ole32.NOERROR;
        });
        if (hr >= 0 && found is not null) *item = ComObjects.InterfaceOf<IRawElementProviderSimple>(found);
        return hr;
    }

    /// <summary>The cell of a table in <paramref name="column"/> of the row at <paramref name="row"/>, or null when that row isn't made.</summary>
    private IAccessibilityNode? CellOf(IAccessibilityNode table, int row, int column)
    {
        foreach (var each in _bridge.ChildrenOf(table))
        {
            if (each.Role != AccessibilityRole.TableRow || each.ItemIndex != row) continue;
            foreach (var cell in _bridge.ChildrenOf(each))
            {
                if (cell.Role == AccessibilityRole.Cell && cell.ColumnIndex == column) return cell;
            }
            return null;
        }
        return null;
    }

    public int GetRowCount(int* count) => ReadNumber(count, static node => Math.Max(node.ItemCount, 0));

    public int GetColumnCount(int* count) => ReadNumber(count, static node => Math.Max(node.ColumnCount, 0));

    public int GetRowHeaders(void** headers)
    {
        // Rows have no headers of their own.
        *headers = null;
        return _node is null ? UIA_E_ELEMENTNOTAVAILABLE : Ole32.NOERROR;
    }

    public int GetColumnHeaders(void** headers)
    {
        *headers = null;
        List<UiaNode>? found = null;
        var hr = Read(node =>
        {
            found = new List<UiaNode>();
            foreach (var child in _bridge.ChildrenOf(node))
            {
                if (child.Role == AccessibilityRole.ColumnHeader && _bridge.NodeOf(child) is { } provider) found.Add(provider);
            }
            return Ole32.NOERROR;
        });
        if (hr >= 0) *headers = ProviderArray(found!);
        return hr;
    }

    public int GetRowOrColumnMajor(int* major)
    {
        *major = RowOrColumnMajor_RowMajor;
        return _node is null ? UIA_E_ELEMENTNOTAVAILABLE : Ole32.NOERROR;
    }

    // ---- IGridItemProvider and ITableItemProvider -------------------------------------------------------------

    public int GetRow(int* row) => ReadNumber(row, static node => node.Parent?.ItemIndex ?? -1);

    public int GetColumn(int* column) => ReadNumber(column, static node => node.ColumnIndex);

    public int GetRowSpan(int* span) => ReadNumber(span, static _ => 1);

    public int GetColumnSpan(int* span) => ReadNumber(span, static _ => 1);

    public int GetContainingGrid(void** grid)
    {
        *grid = null;
        UiaNode? found = null;
        var hr = Read(node =>
        {
            found = _bridge.NodeOf(node.Parent?.Parent);
            return Ole32.NOERROR;
        });
        if (hr >= 0 && found is not null) *grid = ComObjects.InterfaceOf<IRawElementProviderSimple>(found);
        return hr;
    }

    public int GetRowHeaderItems(void** headers)
    {
        *headers = null;
        return _node is null ? UIA_E_ELEMENTNOTAVAILABLE : Ole32.NOERROR;
    }

    public int GetColumnHeaderItems(void** headers)
    {
        *headers = null;
        List<UiaNode>? found = null;
        var hr = Read(node =>
        {
            found = new List<UiaNode>();
            var column = node.ColumnIndex;
            if (node.Parent?.Parent is { } table)
            {
                foreach (var child in _bridge.ChildrenOf(table))
                {
                    if (child.Role == AccessibilityRole.ColumnHeader && child.ColumnIndex == column && _bridge.NodeOf(child) is { } provider) found.Add(provider);
                }
            }
            return Ole32.NOERROR;
        });
        if (hr >= 0) *headers = ProviderArray(found!);
        return hr;
    }

    private int ReadNumber(int* result, Func<IAccessibilityNode, int> read)
    {
        *result = 0;
        var value = 0;
        var hr = Read(node =>
        {
            value = read(node);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *result = value;
        return hr;
    }
}
