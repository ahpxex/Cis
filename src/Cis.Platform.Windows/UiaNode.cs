using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.UIAutomation;

namespace Cis.Platform.Windows;

/// <summary>
/// The provider standing for one accessibility node as long as the node lives: an element of the window's tree, with
/// the properties and the patterns its role reads as (<see cref="ControlTypeOf"/>, <see cref="Supports"/>). Once the
/// node dies the provider stays valid (a client may hold it) but answers <c>UIA_E_ELEMENTNOTAVAILABLE</c>.
/// </summary>
/// <remarks>
/// The node is read on the UI thread only: every method carries its reading there (<see cref="UiaBridge.OnUiThread"/>)
/// and writes what it read to the caller's pointers on the caller's own thread. The patterns are this same object, as
/// <see cref="GetPatternProvider"/> hands out only those the node supports.
/// </remarks>
[GeneratedComClass]
internal sealed unsafe partial class UiaNode : IRawElementProviderSimple2, IRawElementProviderSimple, IRawElementProviderFragment,
    IInvokeProvider, IToggleProvider, IValueProvider, IRangeValueProvider, IExpandCollapseProvider, ISelectionProvider,
    ISelectionItemProvider, IScrollItemProvider, IGridProvider, IGridItemProvider, ITableProvider, ITableItemProvider, ITextProvider
{
    private readonly UiaBridge _bridge;
    private volatile IAccessibilityNode? _node;

    public UiaNode(UiaBridge bridge, IAccessibilityNode node, int id)
    {
        _bridge = bridge;
        _node = node;
        Id = id;
        var states = node.States;
        WasEnabled = (states & AccessibilityStates.Disabled) == 0;
        WasSelected = IsSelected(node);
        WasToggled = ToggleStateOf(node);
        WasExpanded = ExpandCollapseStateOf(node);
        WasNamed = IsNamedByContent(node) ? NameOf(node) : null;
    }

    /// <summary>The node, or null once it died.</summary>
    public IAccessibilityNode? Node => _node;

    /// <summary>The second part of the runtime id, after <c>UiaAppendRuntimeId</c>: unique in the window, never reused.</summary>
    public int Id { get; }

    /// <summary>Whether the node was enabled when clients last heard.</summary>
    public bool WasEnabled { get; set; }

    /// <summary>Whether the node was selected (chosen, for a radio button) when clients last heard.</summary>
    public bool WasSelected { get; set; }

    /// <summary>The node's <c>ToggleState</c> when clients last heard (or when it was made).</summary>
    public int WasToggled { get; set; }

    /// <summary>The node's <c>ExpandCollapseState</c> when clients last heard (or when it was made).</summary>
    public int WasExpanded { get; set; }

    /// <summary>The name clients last heard, for a node named by its content (<see cref="NameOf"/>); null for one with a label.</summary>
    public string? WasNamed { get; set; }

    public UiaBridge Bridge => _bridge;

    internal void Kill() => _node = null;

    /// <summary>
    /// Runs <paramref name="read"/> with the node on the UI thread; <c>UIA_E_ELEMENTNOTAVAILABLE</c> once it died.
    /// </summary>
    internal int Read(Func<IAccessibilityNode, int> read) =>
        _bridge.OnUiThread(() => _node is { IsAlive: true } node ? read(node) : UIA_E_ELEMENTNOTAVAILABLE);

    /// <summary>
    /// Carries out <paramref name="act"/> with the node on the UI thread, if it is enabled: <c>UIA_E_ELEMENTNOTENABLED</c>
    /// when it isn't, <c>UIA_E_INVALIDOPERATION</c> when <paramref name="act"/> says it couldn't.
    /// </summary>
    private int Act(Func<IAccessibilityNode, bool> act) => Read(node =>
        (node.States & AccessibilityStates.Disabled) != 0 ? UIA_E_ELEMENTNOTENABLED : act(node) ? Ole32.NOERROR : UIA_E_INVALIDOPERATION);

    /// <summary>
    /// Posts <paramref name="action"/> to the UI thread, if the node is enabled and offers it now: for calls that must
    /// return before the app has done what they ask (an invoked button may open a dialog), as <c>IInvokeProvider</c> asks.
    /// </summary>
    private int PostAction(AccessibilityActions action) => Read(node =>
    {
        if ((node.States & AccessibilityStates.Disabled) != 0) return UIA_E_ELEMENTNOTENABLED;
        if ((node.Actions & action) == 0) return UIA_E_INVALIDOPERATION;
        _bridge.Post(() =>
        {
            if (_node is { IsAlive: true } alive) alive.Perform(action);
        });
        return Ole32.NOERROR;
    });

    private static void* Pointer<T>(T? provider)
        where T : class => provider is null ? null : ComObjects.InterfaceOf(provider);

    // ---- IRawElementProviderSimple -----------------------------------------------------------------------------

    public int GetProviderOptions(int* options)
    {
        *options = ProviderOptions_ServerSideProvider | ProviderOptions_UseComThreading;
        return Ole32.NOERROR;
    }

    public int GetPatternProvider(int patternId, void** pattern)
    {
        *pattern = null;
        var supported = false;
        var hr = Read(node =>
        {
            supported = Supports(node, patternId);
            return Ole32.NOERROR;
        });
        if (hr < 0 || !supported) return hr;
        *pattern = patternId switch
        {
            UIA_InvokePatternId => ComObjects.InterfaceOf<IInvokeProvider>(this),
            UIA_TogglePatternId => ComObjects.InterfaceOf<IToggleProvider>(this),
            UIA_ValuePatternId => ComObjects.InterfaceOf<IValueProvider>(this),
            UIA_RangeValuePatternId => ComObjects.InterfaceOf<IRangeValueProvider>(this),
            UIA_ExpandCollapsePatternId => ComObjects.InterfaceOf<IExpandCollapseProvider>(this),
            UIA_SelectionPatternId => ComObjects.InterfaceOf<ISelectionProvider>(this),
            UIA_SelectionItemPatternId => ComObjects.InterfaceOf<ISelectionItemProvider>(this),
            UIA_ScrollItemPatternId => ComObjects.InterfaceOf<IScrollItemProvider>(this),
            UIA_GridPatternId => ComObjects.InterfaceOf<IGridProvider>(this),
            UIA_GridItemPatternId => ComObjects.InterfaceOf<IGridItemProvider>(this),
            UIA_TablePatternId => ComObjects.InterfaceOf<ITableProvider>(this),
            UIA_TableItemPatternId => ComObjects.InterfaceOf<ITableItemProvider>(this),
            UIA_TextPatternId => ComObjects.InterfaceOf<ITextProvider>(this),
            _ => null,
        };
        return hr;
    }

    public int GetPropertyValue(int propertyId, ComVariant* value)
    {
        *value = default;
        var read = default(ComVariant);
        var hr = Read(node =>
        {
            read = PropertyOf(node, propertyId);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *value = read;
        return hr;
    }

    public int GetHostRawElementProvider(void** host)
    {
        *host = null;
        return Ole32.NOERROR;
    }

    public int ShowContextMenu() => Act(static node => node.Perform(AccessibilityActions.ShowMenu));

    /// <summary>The value of a property UI Automation asks of the node; empty for one it doesn't have, which UI Automation then answers itself.</summary>
    private ComVariant PropertyOf(IAccessibilityNode node, int propertyId)
    {
        var states = node.States;
        var role = node.Role;
        return propertyId switch
        {
            UIA_ControlTypePropertyId => ComVariant.Create(ControlTypeOf(node)),
            UIA_LocalizedControlTypePropertyId when role == AccessibilityRole.Switch => ComVariant.Create("toggle switch"),
            UIA_NamePropertyId when NameOf(node) is { Length: > 0 } name => ComVariant.Create(name),
            UIA_HelpTextPropertyId when node.Help is { } help => ComVariant.Create(help),
            UIA_IsEnabledPropertyId => ComVariant.Create((states & AccessibilityStates.Disabled) == 0),
            UIA_IsKeyboardFocusablePropertyId => ComVariant.Create((states & AccessibilityStates.Focusable) != 0 || _bridge.HasFocus(node)),
            UIA_HasKeyboardFocusPropertyId => ComVariant.Create(_bridge.HasFocus(node) && _bridge.View.HasKeyboard),
            UIA_IsPasswordPropertyId => ComVariant.Create((states & AccessibilityStates.Protected) != 0),
            UIA_IsOffscreenPropertyId => ComVariant.Create(IsOffscreen(node)),
            UIA_IsDialogPropertyId => ComVariant.Create(role == AccessibilityRole.Dialog),
            UIA_FrameworkIdPropertyId => ComVariant.Create("Cis"),
            UIA_LevelPropertyId when role == AccessibilityRole.TreeItem && node.Level >= 0 => ComVariant.Create(node.Level + 1),
            UIA_PositionInSetPropertyId when role is AccessibilityRole.ListItem or AccessibilityRole.TableRow && node.ItemIndex >= 0 =>
                ComVariant.Create(node.ItemIndex + 1),
            UIA_SizeOfSetPropertyId when role is AccessibilityRole.ListItem or AccessibilityRole.TableRow && node.Parent?.ItemCount is >= 0 and var count =>
                ComVariant.Create(count),
            _ => default,
        };
    }

    /// <summary>Whether the node lies wholly outside the window's content, scrolled out of sight or not laid out.</summary>
    private bool IsOffscreen(IAccessibilityNode node)
    {
        var bounds = node.Bounds;
        var content = _bridge.View.ContentRect;
        return bounds.Width <= 0 || bounds.Height <= 0 ||
            bounds.Right <= content.X || bounds.Bottom <= content.Y || bounds.X >= content.Right || bounds.Y >= content.Bottom;
    }

    // ---- IRawElementProviderFragment ---------------------------------------------------------------------------

    public int Navigate(int direction, void** element)
    {
        *element = null;
        IRawElementProviderFragment? found = null;
        var hr = Read(node =>
        {
            found = direction switch
            {
                NavigateDirection_Parent => _bridge.ParentOf(node),
                NavigateDirection_NextSibling => _bridge.SiblingOf(node, next: true),
                NavigateDirection_PreviousSibling => _bridge.SiblingOf(node, next: false),
                NavigateDirection_FirstChild => _bridge.ChildOf(node, last: false),
                NavigateDirection_LastChild => _bridge.ChildOf(node, last: true),
                _ => null,
            };
            return Ole32.NOERROR;
        });
        if (hr >= 0) *element = Pointer(found);
        return hr;
    }

    public int GetRuntimeId(void** runtimeId)
    {
        *runtimeId = null;
        if (_node is null) return UIA_E_ELEMENTNOTAVAILABLE;
        *runtimeId = OleAut32.IntArray([UiaAppendRuntimeId, Id]);
        return Ole32.NOERROR;
    }

    public int GetBoundingRectangle(UiaRect* bounds)
    {
        *bounds = default;
        var read = default(UiaRect);
        var hr = Read(node =>
        {
            read = _bridge.View.ToScreen(node.Bounds);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *bounds = read;
        return hr;
    }

    public int GetEmbeddedFragmentRoots(void** roots)
    {
        *roots = null;
        return Ole32.NOERROR;
    }

    public int SetFocus() => Act(node => (node.States & AccessibilityStates.Focused) != 0 || _bridge.HasFocus(node) || node.Perform(AccessibilityActions.Focus));

    public int GetFragmentRoot(void** root)
    {
        *root = null;
        if (_node is null) return UIA_E_ELEMENTNOTAVAILABLE;
        *root = ComObjects.InterfaceOf<IRawElementProviderFragmentRoot>(_bridge.Root);
        return Ole32.NOERROR;
    }
}
