using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

// What changed, told as AT-SPI's events: the handler's notices, the windows opening, closing, gaining and losing the
// keyboard, and announcements. Events go out only while the application is embedded and only those a listener wants;
// each tells a real change of what assistive technology was told, so a notice that some state changed is heard as the
// states that did, not as all of them again.
internal sealed partial class AtspiBridge
{
    // Event names in the listeners' normalized spelling (Listener): category, type and detail.
    private const string ObjectEvents = "object";
    private const string WindowEvents = "window";
    private const string FocusEvents = "focus";
    private const string StateChangedType = "statechanged";
    private const string PropertyChangeType = "propertychange";
    private const string ChildrenChangedType = "childrenchanged";
    private const string TextChangedType = "textchanged";

    private const string FocusEventInterface = "org.a11y.atspi.Event.Focus";

    private Action? _sweepDead;
    private bool _sweepPosted;

    /// <summary>Tells what changed in <paramref name="window"/>'s tree (<see cref="IPlatformView.NotifyAccessibilityChanged"/>).</summary>
    public void Notify(IAtspiWindow window, IAccessibilityNode? node, AccessibilityChanges changes)
    {
        if (_bus is null || !_app.IsRunning || !_windows.TryGetValue(window, out var win) || !win.TreeRead) return;
        if ((changes & AccessibilityChanges.Removed) != 0)
        {
            Removed(win, node);
            return;
        }
        if ((changes & AccessibilityChanges.Focus) != 0) Focus(win, node);
        if ((changes & AccessibilityChanges.Layout) != 0) Relayout(win);
        if (node is null)
        {
            if ((changes & AccessibilityChanges.Children) != 0) Rechild(win);
            return;
        }
        // An item named by what it holds is renamed when what it holds is, whether or not assistive technology met what it holds.
        if ((changes & (AccessibilityChanges.Label | AccessibilityChanges.Children)) != 0) RenameHolders(win, node, changes);
        if (!node.IsAlive) return;
        if (!win.Nodes.TryGetValue(node, out var obj))
        {
            if ((changes & AccessibilityChanges.States) != 0) TellUnmetChoice(win, node);
            return;
        }
        if ((changes & AccessibilityChanges.Label) != 0) Relabel(obj);
        if ((changes & AccessibilityChanges.Value) != 0) Revalue(obj);
        if ((changes & (AccessibilityChanges.States | AccessibilityChanges.Label)) != 0) Restate(obj);
        if ((changes & (AccessibilityChanges.Selection | AccessibilityChanges.Value)) != 0) Reselect(obj);
        if ((changes & AccessibilityChanges.Children) != 0) Rechild(obj);
    }

    /// <summary>
    /// Reads <paramref name="message"/> out (<c>object:announcement</c>, which Orca 46 and later speaks), from the
    /// window's frame. Dropped until assistive technology read the window's tree, and while none listens.
    /// </summary>
    public void Announce(IAtspiWindow window, string message, AnnouncementPriority priority)
    {
        if (_bus is null || !_app.IsRunning || !_windows.TryGetValue(window, out var win) || !win.TreeRead) return;
        if (!Wants(ObjectEvents, "announcement")) return;
        var live = priority == AnnouncementPriority.Assertive ? AtspiLive.Assertive : AtspiLive.Polite;
        Emit(win, Atspi.ObjectEventInterface, "Announcement", "", (int)live, 0, message);
    }

    /// <summary>Windows opened or closed: the root's children change, and a closed window's objects are gone.</summary>
    public void OnWindowsChanged()
    {
        if (_bus is null) return;
        var told = _root.ToldWindows is { } list ? new List<AtspiWindowObject>(list) : null;
        var now = TellWindows();
        if (told is not null) TellChanged(_root, told, now);
        List<AtspiWindowObject>? closed = null;
        foreach (var (window, obj) in _windows)
        {
            if (!window.IsOpen) (closed ??= []).Add(obj);
        }
        if (closed is null) return;
        foreach (var obj in closed) ForgetWindow(obj);
    }

    /// <summary>
    /// A window gained or lost the keyboard, or showed or hid: its frame's states, <c>window:activate</c> or
    /// <c>window:deactivate</c>, and focus, which follows the keyboard, on the node focused in it.
    /// </summary>
    public void OnWindowChanged(IAtspiWindow window)
    {
        if (_bus is null || !_app.IsRunning || !window.IsOpen || !_windows.TryGetValue(window, out var win)) return;
        var states = WindowStates(win);
        var changed = states ^ win.WasStates;
        win.WasStates = states;
        TellStates(win, states, changed);
        var activated = (changed & AtspiRoles.Bit(AtspiState.Active)) != 0;
        if (activated && Wants(WindowEvents, window.IsActive ? "activate" : "deactivate"))
        {
            Emit(win, Atspi.WindowEventInterface, window.IsActive ? "Activate" : "Deactivate", "", 0, 0, "");
        }
        if (activated && win.TreeRead) Focus(win, window.IsActive ? window.Tree?.Focused : null);
    }

    // ---- notices ----------------------------------------------------------------------------------------------

    /// <summary>
    /// A subtree died: its objects answer as gone from now on (their nodes say so), and are forgotten once the notices
    /// in progress are done, so that the parent's children changing can still name them.
    /// </summary>
    private void Removed(AtspiWindowObject win, IAccessibilityNode? node)
    {
        if (node is not null && win.Nodes.TryGetValue(node, out var gone) && Wants(ObjectEvents, StateChangedType, "defunct"))
        {
            Emit(gone, Atspi.ObjectEventInterface, "StateChanged", "defunct", 1, 0, 0);
        }
        if (_sweepPosted) return;
        _sweepPosted = true;
        _dispatcher.Post(_sweepDead ??= SweepDead);
    }

    private void SweepDead()
    {
        _sweepPosted = false;
        foreach (var (_, win) in _windows) Sweep(win);
    }

    /// <summary>Focus moved to <paramref name="node"/> (to none when null): the node told focused before isn't, the new one is.</summary>
    private void Focus(AtspiWindowObject win, IAccessibilityNode? node)
    {
        var told = win.Focused;
        var now = node is not null && node.IsAlive && win.Window.IsActive ? Meet(win, node) : null;
        if (told == now) return;
        win.Focused = now;
        var focusedWanted = Wants(ObjectEvents, StateChangedType, "focused");
        if (told is not null && focusedWanted) Emit(told, Atspi.ObjectEventInterface, "StateChanged", "focused", 0, 0, 0);
        if (now is null) return;
        if (focusedWanted) Emit(now, Atspi.ObjectEventInterface, "StateChanged", "focused", 1, 0, 0);
        if (Wants(FocusEvents, "")) Emit(now, FocusEventInterface, "Focus", "", 0, 0, 0);
    }

    /// <summary>
    /// Things moved: the bounds of the objects that did (<c>object:bounds-changed</c>), and which are on the screen now
    /// (<c>showing</c>). Only when a listener wants either: otherwise nothing is read, however often things move.
    /// </summary>
    private void Relayout(AtspiWindowObject win)
    {
        var boundsWanted = Wants(ObjectEvents, "boundschanged");
        var showingWanted = Wants(ObjectEvents, StateChangedType, "showing");
        if (!boundsWanted && !showingWanted) return;
        var frame = new Rect(default, win.Window.Size);
        if (frame != win.WasBounds)
        {
            win.WasBounds = frame;
            if (boundsWanted) EmitBounds(win, frame);
        }
        foreach (var (node, obj) in win.Nodes)
        {
            if (!node.IsAlive) continue;
            var bounds = node.Bounds;
            if (bounds != obj.WasBounds)
            {
                obj.WasBounds = bounds;
                if (boundsWanted) EmitBounds(obj, bounds);
            }
            var showing = IsShowing(obj);
            if (showing == obj.WasShowing) continue;
            obj.WasShowing = showing;
            if (showingWanted) Emit(obj, Atspi.ObjectEventInterface, "StateChanged", "showing", showing ? 1 : 0, 0, 0);
        }
    }

    /// <summary>The holders of <paramref name="node"/> named by what they hold, renamed with it (as far as names come from below).</summary>
    private void RenameHolders(AtspiWindowObject win, IAccessibilityNode node, AccessibilityChanges changes)
    {
        var at = (changes & AccessibilityChanges.Children) != 0 ? node : node.Parent;
        for (var depth = 0; at is not null && depth < AtspiRoles.ContentNameDepth; depth++, at = at.Parent)
        {
            // A labeled node's name is its label: neither it nor those holding it take a name from below it.
            if (!string.IsNullOrEmpty(at.Label)) return;
            if (!AtspiRoles.IsNamedByContent(at) || !win.Nodes.TryGetValue(at, out var holder)) continue;
            Rename(holder);
        }
    }

    private void Relabel(AtspiNodeObject obj)
    {
        Rename(obj);
        var description = obj.Node.Help ?? "";
        if (description != obj.WasDescription)
        {
            obj.WasDescription = description;
            if (Wants(ObjectEvents, PropertyChangeType, "accessibledescription"))
            {
                Emit(obj, Atspi.ObjectEventInterface, "PropertyChange", "accessible-description", 0, 0, description);
            }
        }
        // A label's words are its text.
        if (obj.Node.Role == AccessibilityRole.Text) Retext(obj);
    }

    private void Rename(AtspiNodeObject obj)
    {
        var name = AtspiRoles.NameOf(obj.Node);
        if (name == obj.WasName) return;
        obj.WasName = name;
        if (Wants(ObjectEvents, PropertyChangeType, "accessiblename")) Emit(obj, Atspi.ObjectEventInterface, "PropertyChange", "accessible-name", 0, 0, name);
    }

    private void Revalue(AtspiNodeObject obj)
    {
        var node = obj.Node;
        if (AtspiRoles.HasValue(node) && node.Range is { } range && Wants(ObjectEvents, PropertyChangeType, "accessiblevalue"))
        {
            EmitNumber(obj, "accessible-value", range.Value);
        }
        // An editable's text, a pop-up button's choice: what changed in the text.
        if (node.Role != AccessibilityRole.Text) Retext(obj);
    }

    /// <summary>Tells what changed in the object's text: the characters removed, then those inserted, where.</summary>
    private void Retext(AtspiNodeObject obj)
    {
        if (obj.Text is not { } text || !text.Update(out var offset, out var removed, out var removedLength, out var inserted, out var insertedLength)) return;
        if (removedLength > 0 && Wants(ObjectEvents, TextChangedType, "delete"))
        {
            Emit(obj, Atspi.ObjectEventInterface, "TextChanged", "delete", offset, removedLength, removed);
        }
        if (insertedLength > 0 && Wants(ObjectEvents, TextChangedType, "insert"))
        {
            Emit(obj, Atspi.ObjectEventInterface, "TextChanged", "insert", offset, insertedLength, inserted);
        }
    }

    /// <summary>The text's selection or caret moved: <c>object:text-selection-changed</c>, <c>object:text-caret-moved</c>.</summary>
    private void Reselect(AtspiNodeObject obj)
    {
        if (obj.Text is not { } text || obj.Node.Text is not { } own) return;
        var selection = own.Selection;
        var was = obj.WasSelection;
        if (selection == was) return;
        obj.WasSelection = selection;
        var selected = selection.Start != selection.End;
        if ((selected || was.Start != was.End) && Wants(ObjectEvents, "textselectionchanged"))
        {
            Emit(obj, Atspi.ObjectEventInterface, "TextSelectionChanged", "", 0, 0, "");
        }
        if (selection.End != was.End && Wants(ObjectEvents, "textcaretmoved"))
        {
            text.EnsureCurrent();
            Emit(obj, Atspi.ObjectEventInterface, "TextCaretMoved", "", text.ToChars(selection.End), 0, "");
        }
    }

    /// <summary>
    /// The node's own states changed (its role may follow them): those that did, each as <c>object:state-changed</c>,
    /// and a choice made or taken back as its container's <c>object:selection-changed</c>.
    /// </summary>
    private void Restate(AtspiNodeObject obj)
    {
        var node = obj.Node;
        var role = AtspiRoles.RoleOf(node);
        if (role != obj.WasRole)
        {
            obj.WasRole = role;
            if (Wants(ObjectEvents, PropertyChangeType, "accessiblerole")) EmitRole(obj, role);
        }
        var states = AtspiRoles.StatesOf(node, false, false) & ~AtspiRoles.ElsewhereStates;
        var changed = states ^ obj.WasStates;
        if (changed == 0) return;
        obj.WasStates = states;
        TellStates(obj, states, changed);
        if ((changed & AtspiRoles.Bit(AtspiState.Selected)) != 0 && node.Parent is { } parent && obj.Window.Nodes.TryGetValue(parent, out var container)
            && Wants(ObjectEvents, "selectionchanged"))
        {
            Emit(container, Atspi.ObjectEventInterface, "SelectionChanged", "", 0, 0, 0);
        }
    }

    /// <summary>
    /// An item assistive technology hasn't met was chosen in a container it has: told as any choice is. Orca meets a
    /// list, tree or tab bar as it takes the keyboard, and its items only as each is chosen, so the first time the user
    /// moves to one, that is the news. Nothing else about an item it doesn't know is.
    /// </summary>
    private void TellUnmetChoice(AtspiWindowObject win, IAccessibilityNode node)
    {
        if (!AtspiRoles.IsSelectable(node) || !AtspiRoles.IsChosen(node)) return;
        if (node.Parent is not { } parent || !win.Nodes.TryGetValue(parent, out var container)) return;
        var selectedWanted = Wants(ObjectEvents, StateChangedType, "selected");
        var selectionWanted = Wants(ObjectEvents, "selectionchanged");
        if (!selectedWanted && !selectionWanted) return;
        var chosen = Meet(win, node);
        if (selectedWanted) Emit(chosen, Atspi.ObjectEventInterface, "StateChanged", "selected", 1, 0, 0);
        if (selectionWanted) Emit(container, Atspi.ObjectEventInterface, "SelectionChanged", "", 0, 0, 0);
    }

    /// <summary>Tells each state of <paramref name="changed"/> that <paramref name="obj"/> has now or no longer has.</summary>
    private void TellStates(AtspiObject obj, ulong states, ulong changed)
    {
        for (var bit = 0; changed != 0; bit++, changed >>= 1)
        {
            if ((changed & 1) == 0 || StateNick((AtspiState)bit) is not { } nick) continue;
            if (!Wants(ObjectEvents, StateChangedType, s_stateKeys[bit])) continue;
            Emit(obj, Atspi.ObjectEventInterface, "StateChanged", nick, (int)((states >> bit) & 1), 0, 0);
        }
    }

    /// <summary>The children changed: those gone and those come since assistive technology was told them (if it was).</summary>
    private void Rechild(AtspiObject obj)
    {
        if (obj.ToldChildren is not { } told) return;
        var was = new List<IAccessibilityNode>(told);
        var now = new List<IAccessibilityNode>();
        ReadChildren(obj, now);
        TellChildren(obj, now);
        var window = obj as AtspiWindowObject ?? ((AtspiNodeObject)obj).Window;
        TellChanged(obj, was, now, child => window.Nodes.TryGetValue(child, out var met) ? met : null, child => Meet(window, child));
    }

    private void TellChanged(AtspiRootObject root, List<AtspiWindowObject> was, List<AtspiWindowObject> now) =>
        TellChanged<AtspiWindowObject>(root, was, now, static window => window, static window => window);

    /// <summary>
    /// Tells how <paramref name="was"/> became <paramref name="now"/>: removals from the last, then additions in order,
    /// each with its index (<c>object:children-changed:remove</c>, <c>:add</c>). Children that stayed keep their order,
    /// or all are told removed and added again.
    /// </summary>
    private void TellChanged<T>(AtspiObject parent, List<T> was, List<T> now, Func<T, AtspiObject?> told, Func<T, AtspiObject> met)
        where T : class
    {
        var removeWanted = Wants(ObjectEvents, ChildrenChangedType, "remove");
        var addWanted = Wants(ObjectEvents, ChildrenChangedType, "add");
        if (!removeWanted && !addWanted) return;
        var kept = new HashSet<T>(now, ReferenceEqualityComparer.Instance);
        var stayed = new HashSet<T>(ReferenceEqualityComparer.Instance);
        foreach (var child in was)
        {
            if (kept.Contains(child)) stayed.Add(child);
        }
        if (!InSameOrder(was, now, stayed)) stayed.Clear();
        for (var i = was.Count - 1; i >= 0; i--)
        {
            if (stayed.Contains(was[i]) || !removeWanted) continue;
            EmitChild(parent, "remove", i, told(was[i]));
        }
        for (var i = 0; i < now.Count; i++)
        {
            if (stayed.Contains(now[i]) || !addWanted) continue;
            EmitChild(parent, "add", i, met(now[i]));
        }
    }

    private static bool InSameOrder<T>(List<T> was, List<T> now, HashSet<T> stayed)
        where T : class
    {
        var j = 0;
        foreach (var child in was)
        {
            if (!stayed.Contains(child)) continue;
            while (j < now.Count && !ReferenceEquals(now[j], child)) j++;
            if (j == now.Count) return false;
            j++;
        }
        return true;
    }

    // ---- sending ----------------------------------------------------------------------------------------------

    /// <summary>Starts an event from <paramref name="source"/>: the signal, its detail and numbers, and its value's variant.</summary>
    private static DBusMessageWriter BeginEvent(AtspiObject source, string @interface, string member, string detail, int detail1, int detail2, string valueSignature)
    {
        var signal = DBusMessageWriter.Signal(source.Path, @interface, member, Atspi.EventSignature);
        signal.WriteString(detail);
        signal.WriteInt32(detail1);
        signal.WriteInt32(detail2);
        signal.BeginVariant(valueSignature);
        return signal;
    }

    /// <summary>Ends the event's value, adds no properties and sends it.</summary>
    private void SendEvent(DBusMessageWriter signal)
    {
        signal.EndVariant();
        signal.BeginArray();
        signal.EndArray();
        if (_bus is { } bus) bus.TrySend(signal);
        else signal.Dispose();
    }

    private void Emit(AtspiObject source, string @interface, string member, string detail, int detail1, int detail2, int value)
    {
        var signal = BeginEvent(source, @interface, member, detail, detail1, detail2, "i");
        signal.WriteInt32(value);
        SendEvent(signal);
    }

    private void Emit(AtspiObject source, string @interface, string member, string detail, int detail1, int detail2, string value)
    {
        var signal = BeginEvent(source, @interface, member, detail, detail1, detail2, "s");
        signal.WriteString(value);
        SendEvent(signal);
    }

    private void EmitNumber(AtspiObject source, string property, double value)
    {
        var signal = BeginEvent(source, Atspi.ObjectEventInterface, "PropertyChange", property, 0, 0, "d");
        signal.WriteDouble(value);
        SendEvent(signal);
    }

    private void EmitRole(AtspiObject source, AtspiRole role)
    {
        var signal = BeginEvent(source, Atspi.ObjectEventInterface, "PropertyChange", "accessible-role", 0, 0, "u");
        signal.WriteUInt32((uint)role);
        SendEvent(signal);
    }

    private void EmitBounds(AtspiObject source, Rect bounds)
    {
        var signal = BeginEvent(source, Atspi.ObjectEventInterface, "BoundsChanged", "", 0, 0, "(iiii)");
        signal.BeginStruct();
        WriteRect(signal, bounds, default);
        signal.EndStruct();
        SendEvent(signal);
    }

    private void EmitChild(AtspiObject parent, string detail, int index, AtspiObject? child)
    {
        var signal = BeginEvent(parent, Atspi.ObjectEventInterface, "ChildrenChanged", detail, index, 0, "(so)");
        WriteRef(signal, child);
        SendEvent(signal);
    }

    // ---- state names ------------------------------------------------------------------------------------------

    /// <summary>A state's name as events give it (<c>atspi_state_type</c>'s nick), or null for one the bridge never sets.</summary>
    internal static string? StateNick(AtspiState state) => state switch
    {
        AtspiState.Active => "active",
        AtspiState.Busy => "busy",
        AtspiState.Checked => "checked",
        AtspiState.Collapsed => "collapsed",
        AtspiState.Defunct => "defunct",
        AtspiState.Editable => "editable",
        AtspiState.Enabled => "enabled",
        AtspiState.Expandable => "expandable",
        AtspiState.Expanded => "expanded",
        AtspiState.Focusable => "focusable",
        AtspiState.Focused => "focused",
        AtspiState.HasTooltip => "has-tooltip",
        AtspiState.Horizontal => "horizontal",
        AtspiState.Iconified => "iconified",
        AtspiState.Modal => "modal",
        AtspiState.MultiLine => "multi-line",
        AtspiState.Multiselectable => "multiselectable",
        AtspiState.Pressed => "pressed",
        AtspiState.Resizable => "resizable",
        AtspiState.Selectable => "selectable",
        AtspiState.Selected => "selected",
        AtspiState.Sensitive => "sensitive",
        AtspiState.Showing => "showing",
        AtspiState.SingleLine => "single-line",
        AtspiState.Vertical => "vertical",
        AtspiState.Visible => "visible",
        AtspiState.Indeterminate => "indeterminate",
        AtspiState.SelectableText => "selectable-text",
        AtspiState.Checkable => "checkable",
        AtspiState.HasPopup => "has-popup",
        AtspiState.ReadOnly => "read-only",
        _ => null,
    };

    /// <summary>The states' nicks in the listeners' spelling, by state.</summary>
    private static readonly string[] s_stateKeys = [.. Enumerable.Range(0, 64).Select(bit => StateNick((AtspiState)bit)?.Replace("-", "", StringComparison.Ordinal) ?? "")];
}
