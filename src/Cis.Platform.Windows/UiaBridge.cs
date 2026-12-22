using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using Cis.Threading;
using static Cis.Interop.Windows.UIAutomation;

namespace Cis.Platform.Windows;

/// <summary>
/// A view's accessibility as UI Automation reads it: a provider for the window's root (<see cref="UiaRoot"/>) and one
/// for each node of the handler's tree UI Automation has met (<see cref="UiaNode"/>), and the handler's notices turned
/// into UI Automation's events.
/// </summary>
/// <remarks>
/// <para>
/// The bridge exists from the window's first <c>WM_GETOBJECT</c> for the root on: until a client (Narrator, NVDA, an
/// automation tool) asks, the handler's notices are dropped and nothing is made. A provider is made when UI Automation
/// first meets its node (as a child, a parent, at a point, focused) and let go when the node dies: a removal notice
/// sweeps every provider whose node is no longer alive, which covers the removed node's whole subtree, and each is
/// disconnected (<c>UiaDisconnectProvider</c>), so clients still holding it hear it is gone. A dead node's provider
/// answers <c>UIA_E_ELEMENTNOTAVAILABLE</c> to everything.
/// </para>
/// <para>
/// The tree is read only on the UI thread. The providers say they follow COM's threading
/// (<c>ProviderOptions_UseComThreading</c>), so UI Automation calls them on the thread that made them, the UI thread (a
/// single-threaded apartment), for clients in this process and in others alike, as the window tests see on Windows 11.
/// A call that comes on another thread all the same (a direct call from another apartment) is carried to the UI
/// thread (<see cref="OnUiThread"/>) by a message sent to the window, which the UI thread handles whenever it takes
/// messages, in modal loops too, and waits up to <see cref="HopTimeout"/> for it; a call the UI thread never got to is
/// answered <c>UIA_E_TIMEOUT</c>. A call that changes something the app may take time over (invoking a button, which
/// may open a dialog) is posted to the UI thread rather than carried out in the call, as <c>IInvokeProvider</c> asks.
/// </para>
/// <para>
/// Events are raised only while a client listens (<c>UiaClientsAreListening</c>), and only for nodes UI Automation has
/// met, but for the focus, whose new node a client must meet to follow it. Property changes carry the new value only:
/// the old one is the client's.
/// </para>
/// <para>
/// The tree has the handler's shape, but for a tree's items, which the handler gives flat (the items showing, each
/// with its level) and UI Automation reads flat too, with each item's <c>Level</c> property; there is no scroll pattern,
/// as the handler says nothing of a scrolling area's position (Narrator scrolls an item into view by its
/// <c>IScrollItemProvider</c>).
/// </para>
/// </remarks>
internal sealed unsafe class UiaBridge
{
    /// <summary>The message a call from another thread is carried to the UI thread by: its wParam names the call.</summary>
    public const uint HopMessage = User32.WM_APP + 1;

    /// <summary>How long a call from another thread waits for the UI thread, in milliseconds.</summary>
    public const uint HopTimeout = 5000;

    private readonly WinView _view;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<IAccessibilityNode, UiaNode> _nodes = new(ReferenceEqualityComparer.Instance);
    private readonly List<IAccessibilityNode> _dead = new();
    private readonly ConcurrentDictionary<long, Hop> _hops = new();
    private long _nextHop;
    private int _nextId;
    private int _callsFromOtherThreads;
    private volatile bool _closed;

    /// <summary>A bridge for <paramref name="view"/>, made on its UI thread.</summary>
    public UiaBridge(WinView view, Dispatcher dispatcher)
    {
        _view = view;
        _dispatcher = dispatcher;
        Root = new UiaRoot(this);
    }

    public WinView View => _view;

    public UiaRoot Root { get; }

    /// <summary>The handler's tree, or null.</summary>
    public IAccessibilityTree? Tree => _view.AccessibilityTree;

    /// <summary>Whether providers answer: the view open and the app not failed.</summary>
    public bool IsOpen => !_closed && _view.IsAccessible;

    /// <summary>How many providers stand for live nodes.</summary>
    public int Count => _nodes.Count;

    /// <summary>How many calls came from threads other than the UI thread, and were carried to it.</summary>
    public int CallsFromOtherThreads => Volatile.Read(ref _callsFromOtherThreads);

    /// <summary>The provider standing for <paramref name="node"/>, made on first use; null for none or a dead node.</summary>
    public UiaNode? NodeOf(IAccessibilityNode? node)
    {
        if (node is not { IsAlive: true } || _closed) return null;
        if (_nodes.TryGetValue(node, out var provider)) return provider;
        provider = new UiaNode(this, node, ++_nextId);
        _nodes.Add(node, provider);
        return provider;
    }

    /// <summary>The provider of the node's parent, or the root for a top-level node.</summary>
    public IRawElementProviderFragment ParentOf(IAccessibilityNode node) =>
        node.Parent is { } parent ? (IRawElementProviderFragment?)NodeOf(parent) ?? Root : Root;

    /// <summary>The node's children (the top level's when null).</summary>
    public List<IAccessibilityNode> ChildrenOf(IAccessibilityNode? node)
    {
        var children = new List<IAccessibilityNode>();
        if (node is not null) node.GetChildren(children);
        else Tree?.GetChildren(children);
        return children;
    }

    /// <summary>The provider of the first or last child of <paramref name="node"/> (of the top level when null), or null.</summary>
    public UiaNode? ChildOf(IAccessibilityNode? node, bool last)
    {
        var children = ChildrenOf(node);
        return children.Count == 0 ? null : NodeOf(children[last ? ^1 : 0]);
    }

    /// <summary>The provider of the node's next or previous sibling, or null.</summary>
    public UiaNode? SiblingOf(IAccessibilityNode node, bool next)
    {
        var siblings = ChildrenOf(node.Parent);
        var at = siblings.IndexOf(node);
        if (at < 0) return null;
        at += next ? 1 : -1;
        return at >= 0 && at < siblings.Count ? NodeOf(siblings[at]) : null;
    }

    /// <summary>The provider of the deepest node at a point on the screen (physical pixels), or null.</summary>
    public UiaNode? NodeAt(double x, double y) => Tree is { } tree ? NodeOf(tree.NodeAt(_view.FromScreen(x, y))) : null;

    /// <summary>
    /// The node UI Automation is told has focus: in a control that moves among its items with the keys, the item they
    /// act on, as in Windows' own lists, tabs and calendars; screen readers read what gets focus, and a control that
    /// kept it would be silent while the user moves in it.
    /// </summary>
    private IAccessibilityNode? FocusNode => Tree is { } tree ? tree.FocusedItem ?? tree.Focused : null;

    /// <summary>The provider of the node with focus (<see cref="FocusNode"/>), or null.</summary>
    public UiaNode? Focused() => NodeOf(FocusNode);

    /// <summary>Whether <paramref name="node"/> is the one with focus (<see cref="FocusNode"/>), whether or not the window has the keyboard.</summary>
    public bool HasFocus(IAccessibilityNode node) => ReferenceEquals(node, FocusNode);

    /// <summary>Answers the window's <c>WM_GETOBJECT</c> for its root.</summary>
    public nint ReturnRoot(nint hwnd, nuint wParam, nint lParam)
    {
        var root = ComObjects.InterfaceOf<IRawElementProviderSimple>(Root);
        try
        {
            return UiaReturnRawElementProvider(hwnd, wParam, lParam, root);
        }
        finally
        {
            _ = ((IUnknown*)root)->Release();
        }
    }

    // ---- calls from UI Automation's threads -------------------------------------------------------------------

    /// <summary>
    /// Runs <paramref name="call"/> on the UI thread, at once when on it, and returns its HRESULT: what it reads it
    /// leaves in variables of the caller, which hold it once this returns success. <c>UIA_E_ELEMENTNOTAVAILABLE</c>
    /// once the view is closed or the app failed, <c>UIA_E_TIMEOUT</c> when the UI thread didn't get to it in time
    /// (then it never runs). What it throws is the app's failure, as from any callback.
    /// </summary>
    public int OnUiThread(Func<int> call)
    {
        if (!IsOpen) return UIA_E_ELEMENTNOTAVAILABLE;
        if (_dispatcher.CheckAccess()) return call();
        Interlocked.Increment(ref _callsFromOtherThreads);
        var hop = new Hop(call);
        var id = Interlocked.Increment(ref _nextHop);
        _hops[id] = hop;
        nuint answer;
        _ = User32.SendMessageTimeoutW(_view.Handle, HopMessage, (nuint)id, 0, User32.SMTO_ABORTIFHUNG, HopTimeout, &answer);
        // Still there: the UI thread never took it (timed out, or the window is gone), and now never will.
        if (_hops.TryRemove(id, out _)) return IsOpen ? UIA_E_TIMEOUT : UIA_E_ELEMENTNOTAVAILABLE;
        // Taken: it ran, or runs now (the wait timed out just as the UI thread took it).
        SpinWait.SpinUntil(() => Volatile.Read(ref hop.Finished));
        hop.Failure?.Throw();
        return hop.Result;
    }

    /// <summary>The UI thread got <see cref="HopMessage"/>: runs the call it names, unless its caller gave up on it.</summary>
    public void RunHop(nuint id)
    {
        if (!_hops.TryRemove((long)id, out var hop)) return;
        try
        {
            hop.Result = IsOpen ? hop.Call() : UIA_E_ELEMENTNOTAVAILABLE;
        }
        catch (Exception ex)
        {
            // Thrown again on the caller's thread, where the stub reports it as the app's failure.
            hop.Failure = ExceptionDispatchInfo.Capture(ex);
        }
        finally
        {
            Volatile.Write(ref hop.Finished, true);
        }
    }

    /// <summary>Runs <paramref name="action"/> on the UI thread later, as the app's own posted work runs.</summary>
    public void Post(Action action) => _dispatcher.Post(action);

    private sealed class Hop(Func<int> call)
    {
        public readonly Func<int> Call = call;
        public int Result;
        public ExceptionDispatchInfo? Failure;
        public bool Finished;
    }

    // ---- the handler's notices --------------------------------------------------------------------------------

    /// <summary>Turns a handler's notice into UI Automation's events.</summary>
    public void Notify(IAccessibilityNode? node, AccessibilityChanges changes)
    {
        if (_closed) return;
        if ((changes & AccessibilityChanges.Removed) != 0)
        {
            Sweep();
            return;
        }
        if (!UiaClientsAreListening()) return;
        if ((changes & AccessibilityChanges.Focus) != 0 && _view.HasKeyboard && Focused() is { } focused)
        {
            RaiseEvent(focused, UIA_AutomationFocusChangedEventId);
        }
        if (node is null)
        {
            if ((changes & AccessibilityChanges.Children) != 0) RaiseChildrenInvalidated(Root, null);
            return;
        }
        // A row or an item named by what it holds is renamed when what it holds is (whether or not a client met that).
        if ((changes & (AccessibilityChanges.Label | AccessibilityChanges.Children)) != 0) NotifyNamesFromContent(node, changes);
        if (!_nodes.TryGetValue(node, out var provider)) return;
        if ((changes & AccessibilityChanges.Label) != 0)
        {
            var name = UiaNode.NameOf(node);
            provider.WasNamed = UiaNode.IsNamedByContent(node) ? name : null;
            RaiseChanged(provider, UIA_NamePropertyId, ComVariant.Create(name));
            RaiseChanged(provider, UIA_HelpTextPropertyId, ComVariant.Create(node.Help ?? ""));
        }
        if ((changes & AccessibilityChanges.Value) != 0) NotifyValue(provider, node);
        if ((changes & AccessibilityChanges.States) != 0) NotifyStates(provider, node);
        if ((changes & AccessibilityChanges.Selection) != 0 && node.Text is not null) RaiseEvent(provider, UIA_Text_TextSelectionChangedEventId);
        if ((changes & AccessibilityChanges.Children) != 0)
        {
            RaiseChildrenInvalidated(provider, provider);
            if (node.Role is AccessibilityRole.List or AccessibilityRole.Tree or AccessibilityRole.Table) RaiseEvent(provider, UIA_LayoutInvalidatedEventId);
        }
    }

    /// <summary>
    /// Raises the name of each node named by its content that <paramref name="node"/>'s change renamed: itself when what
    /// it holds changed, and the nodes holding it whose names come from it.
    /// </summary>
    private void NotifyNamesFromContent(IAccessibilityNode node, AccessibilityChanges changes)
    {
        var at = (changes & AccessibilityChanges.Children) != 0 ? node : node.Parent;
        for (var depth = 0; at is not null && depth < UiaNode.ContentNameDepth; depth++, at = at.Parent)
        {
            // A labeled node's name is its label: neither it nor those holding it take a name from below it.
            if (!string.IsNullOrEmpty(at.Label)) return;
            if (!UiaNode.IsNamedByContent(at) || !_nodes.TryGetValue(at, out var holder)) continue;
            var name = UiaNode.NameOf(at);
            if (name == holder.WasNamed) continue;
            holder.WasNamed = name;
            RaiseChanged(holder, UIA_NamePropertyId, ComVariant.Create(name));
        }
    }

    private static void NotifyValue(UiaNode provider, IAccessibilityNode node)
    {
        if (UiaNode.IsNumeric(node))
        {
            if (node.Range is { } range) RaiseChanged(provider, UIA_RangeValueValuePropertyId, ComVariant.Create(range.Value));
        }
        else if (UiaNode.HasValuePattern(node))
        {
            RaiseChanged(provider, UIA_ValueValuePropertyId, ComVariant.Create(UiaNode.ValueOf(node)));
        }
        if (node.Text is not null) RaiseEvent(provider, UIA_Text_TextChangedEventId);
    }

    private static void NotifyStates(UiaNode provider, IAccessibilityNode node)
    {
        var states = node.States;
        // Each property is raised only when it changed: a States notice says some state did, and selecting a tree item
        // or disabling a check box must not be heard as "collapsed" or "checked" again.
        var toggled = UiaNode.ToggleStateOf(node);
        if (toggled != provider.WasToggled)
        {
            provider.WasToggled = toggled;
            if (UiaNode.HasTogglePattern(node)) RaiseChanged(provider, UIA_ToggleToggleStatePropertyId, ComVariant.Create(toggled));
        }
        var expanded = UiaNode.ExpandCollapseStateOf(node);
        if (expanded != provider.WasExpanded)
        {
            provider.WasExpanded = expanded;
            if (UiaNode.HasExpandCollapsePattern(node))
            {
                RaiseChanged(provider, UIA_ExpandCollapseExpandCollapseStatePropertyId, ComVariant.Create(expanded));
            }
        }
        var enabled = (states & AccessibilityStates.Disabled) == 0;
        if (enabled != provider.WasEnabled)
        {
            provider.WasEnabled = enabled;
            RaiseChanged(provider, UIA_IsEnabledPropertyId, ComVariant.Create(enabled));
        }
        if (UiaNode.HasSelectionItemPattern(node))
        {
            var selected = UiaNode.IsSelected(node);
            if (selected != provider.WasSelected)
            {
                provider.WasSelected = selected;
                RaiseChanged(provider, UIA_SelectionItemIsSelectedPropertyId, ComVariant.Create(selected));
                if (selected) RaiseEvent(provider, UIA_SelectionItem_ElementSelectedEventId);
            }
        }
    }

    private static void RaiseEvent<T>(T provider, int eventId)
        where T : class, IRawElementProviderSimple
    {
        var simple = ComObjects.InterfaceOf<IRawElementProviderSimple>(provider);
        try
        {
            _ = UiaRaiseAutomationEvent(simple, eventId);
        }
        finally
        {
            _ = ((IUnknown*)simple)->Release();
        }
    }

    /// <summary>Raises a property's change to <paramref name="value"/>, which it then frees.</summary>
    private static void RaiseChanged(UiaNode provider, int propertyId, ComVariant value)
    {
        var simple = ComObjects.InterfaceOf<IRawElementProviderSimple>(provider);
        try
        {
            _ = UiaRaiseAutomationPropertyChangedEvent(simple, propertyId, default, value);
        }
        finally
        {
            _ = ((IUnknown*)simple)->Release();
            value.Dispose();
        }
    }

    /// <summary>Tells clients the children of <paramref name="provider"/> (the root's when <paramref name="node"/> is null) are to be read again.</summary>
    private static void RaiseChildrenInvalidated<T>(T provider, UiaNode? node)
        where T : class, IRawElementProviderSimple
    {
        var simple = ComObjects.InterfaceOf<IRawElementProviderSimple>(provider);
        try
        {
            var runtimeId = stackalloc int[2];
            runtimeId[0] = UiaAppendRuntimeId;
            runtimeId[1] = node?.Id ?? 0;
            _ = UiaRaiseStructureChangedEvent(simple, StructureChangeType_ChildrenInvalidated, node is null ? null : runtimeId, node is null ? 0 : 2);
        }
        finally
        {
            _ = ((IUnknown*)simple)->Release();
        }
    }

    /// <summary>
    /// Reads <paramref name="message"/> out (<c>UiaRaiseNotificationEvent</c>, Windows 10 1709 on): an assertive one
    /// interrupting what is being read, a polite one after it. Dropped until a client asked for the window's root, and
    /// while none listens.
    /// </summary>
    public void Announce(string message, AnnouncementPriority priority)
    {
        if (_closed || !CanRaiseNotifications || !UiaClientsAreListening()) return;
        var simple = ComObjects.InterfaceOf<IRawElementProviderSimple>(Root);
        var text = OleAut32.AllocString(message);
        var activity = OleAut32.AllocString("Cis.Announce");
        try
        {
            _ = UiaRaiseNotificationEvent(simple, NotificationKind_Other,
                priority == AnnouncementPriority.Assertive ? NotificationProcessing_ImportantAll : NotificationProcessing_All, text, activity);
        }
        finally
        {
            OleAut32.SysFreeString(text);
            OleAut32.SysFreeString(activity);
            _ = ((IUnknown*)simple)->Release();
        }
    }

    /// <summary>Lets go of every provider whose node died, disconnecting each from the clients holding it.</summary>
    private void Sweep()
    {
        _dead.Clear();
        foreach (var (node, _) in _nodes)
        {
            if (!node.IsAlive) _dead.Add(node);
        }
        foreach (var node in _dead)
        {
            _nodes.Remove(node, out var provider);
            provider!.Kill();
            Disconnect(provider);
        }
        _dead.Clear();
    }

    private static void Disconnect<T>(T provider)
        where T : class, IRawElementProviderSimple
    {
        var simple = ComObjects.InterfaceOf<IRawElementProviderSimple>(provider);
        try
        {
            _ = UiaDisconnectProvider(simple);
        }
        finally
        {
            _ = ((IUnknown*)simple)->Release();
        }
    }

    /// <summary>
    /// The window is being destroyed: every provider answers <c>UIA_E_ELEMENTNOTAVAILABLE</c> from now on and is
    /// disconnected, and UI Automation lets go of the window's root.
    /// </summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        foreach (var (_, provider) in _nodes)
        {
            provider.Kill();
            Disconnect(provider);
        }
        _nodes.Clear();
        Disconnect(Root);
        _ = UiaReturnRawElementProvider(_view.Handle, 0, 0, null);
    }
}
