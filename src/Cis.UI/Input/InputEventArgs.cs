using Cis.Platform;

namespace Cis.UI;

/// <summary>An input event on its way up the element tree: set <see cref="Handled"/> to stop it there.</summary>
/// <remarks>
/// The window reuses its argument objects from one event to the next: don't keep one after the handler returns.
/// </remarks>
public abstract class RoutedEventArgs : EventArgs
{
    /// <summary>The element the event started at: the one hit, focused, or holding the pointer's capture.</summary>
    public Element Source { get; internal set; } = null!;

    /// <summary>Whether an element used the event; it goes no further up.</summary>
    public bool Handled { get; set; }
}

/// <summary>A pointer event routed to elements.</summary>
public sealed class PointerEventArgs : RoutedEventArgs
{
    internal Window Window { get; set; } = null!;

    internal PointerEvent Event { get; set; }

    public PointerEventKind Kind => Event.Kind;

    public PointerType PointerType => Event.Type;

    public long PointerId => Event.PointerId;

    /// <summary>Where the pointer is, in the window's coordinates.</summary>
    public Point Position => Event.Position;

    public PointerButtons Buttons => Event.Buttons;

    /// <summary>The button pressed or released by a down or up event.</summary>
    public PointerButtons ChangedButton => Event.ChangedButton;

    public KeyModifiers Modifiers => Event.Modifiers;

    public float Pressure => Event.Pressure;

    public TimeSpan Timestamp => Event.Timestamp;

    /// <summary>For a press or release, which press in a row it is: 2 for a double click, 3 for a triple click (see <see cref="PointerEvent.ClickCount"/>).</summary>
    public int ClickCount => Event.ClickCount;

    /// <summary>Where the pointer is in <paramref name="element"/>'s coordinates, as it was last arranged.</summary>
    public Point GetPosition(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var bounds = element.BoundsInWindow;
        return new Point(Position.X - bounds.X, Position.Y - bounds.Y);
    }

    /// <summary>
    /// Sends the pointer's events to <paramref name="element"/> until it goes up or is cancelled, wherever it moves:
    /// a control takes the capture when pressed so that it sees the release even off itself.
    /// </summary>
    public void Capture(Element element) => Window.Capture(Event, element);

    /// <summary>
    /// Locks the mouse pointer where it is, hidden, its motion going to <paramref name="element"/>
    /// (<see cref="Element.PointerMotion"/>), until <see cref="ReleasePointer"/>: see <see cref="Cis.UI.Window.LockPointer"/>,
    /// which says when it isn't.
    /// </summary>
    public bool LockPointer(Element element) => Window.LockPointer(element);

    /// <summary>Lets go of the pointer the window locked or confined (<see cref="Cis.UI.Window.ReleasePointer"/>): on the release that ends a drag it locked for.</summary>
    public void ReleasePointer() => Window.ReleasePointer();
}

/// <summary>How far the mouse moved while the pointer is locked, routed to the element it is locked for (<see cref="Window.LockPointer"/>).</summary>
public sealed class PointerMotionEventArgs : RoutedEventArgs
{
    internal PointerMotion Motion { get; set; }

    /// <summary>The movement in logical units, positive to the right and down (<see cref="PointerMotion.Delta"/>).</summary>
    public System.Numerics.Vector2 Delta => Motion.Delta;

    /// <summary>The buttons held.</summary>
    public PointerButtons Buttons => Motion.Buttons;

    public KeyModifiers Modifiers => Motion.Modifiers;

    public TimeSpan Timestamp => Motion.Timestamp;
}

/// <summary>A key event routed to the focused element and up.</summary>
public sealed class KeyEventArgs : RoutedEventArgs
{
    internal KeyEvent Event { get; set; }

    public KeyEventKind Kind => Event.Kind;

    /// <summary>What the key means in the active layout (use it for shortcuts).</summary>
    public Key Key => Event.Key;

    /// <summary>Where the key is on the keyboard, whatever the layout.</summary>
    public Key PhysicalKey => Event.PhysicalKey;

    public KeyModifiers Modifiers => Event.Modifiers;

    public bool IsRepeat => Event.IsRepeat;

    public TimeSpan Timestamp => Event.Timestamp;

    /// <summary>Whose key conventions the platform follows (<see cref="Window.KeyBindings"/>).</summary>
    public KeyBindingStyle KeyBindings { get; internal set; }

    /// <summary>
    /// Whether the key goes to an element taking typed text (a text box, or a control of the app's own with a text
    /// input client), which edits or moves its caret with the keys left to it: a handler for the whole window lets
    /// arrows, Space and the like through then.
    /// </summary>
    public bool IsTextInputActive { get; internal set; }

    /// <summary>
    /// Whether this is <paramref name="key"/> going down with the platform's shortcut modifier (Command on Apple
    /// platforms, Control elsewhere) and <paramref name="with"/>, and no other modifiers: <c>e.IsShortcut(Key.N)</c>
    /// is Command+N on a Mac and Control+N elsewhere, <c>e.IsShortcut(Key.Z, KeyModifiers.Shift)</c> redo.
    /// </summary>
    public bool IsShortcut(Key key, KeyModifiers with = KeyModifiers.None) =>
        Kind == KeyEventKind.Down && Key == key && Modifiers == (KeyBindings.ShortcutModifier() | with);
}

/// <summary>A scroll routed to the element under the pointer and up.</summary>
public sealed class ScrollEventArgs : RoutedEventArgs
{
    internal ScrollEvent Event { get; set; }

    /// <summary>Where the pointer is, in the window's coordinates.</summary>
    public Point Position => Event.Position;

    /// <summary>How far to scroll, positive toward the end (right, down), in <see cref="Unit"/>s.</summary>
    public System.Numerics.Vector2 Delta => Event.Delta;

    public ScrollUnit Unit => Event.Unit;

    public GesturePhase Phase => Event.Phase;

    /// <summary>Whether the system made it up after the fingers left the trackpad (inertia).</summary>
    public bool IsMomentum => Event.IsMomentum;

    public KeyModifiers Modifiers => Event.Modifiers;

    public TimeSpan Timestamp => Event.Timestamp;
}

/// <summary>A trackpad gesture routed to the element under the pointer and up.</summary>
public sealed class GestureEventArgs : RoutedEventArgs
{
    internal GestureEvent Event { get; set; }

    public GestureKind Kind => Event.Kind;

    public Point Position => Event.Position;

    /// <summary>The change of scale (magnify) or of angle in radians (rotate).</summary>
    public float Delta => Event.Delta;

    public GesturePhase Phase => Event.Phase;

    public KeyModifiers Modifiers => Event.Modifiers;

    public TimeSpan Timestamp => Event.Timestamp;
}

/// <summary>
/// A drag of files over an element or a descendant, or dropped there (<see cref="Element.DragOver"/>,
/// <see cref="Element.Drop"/>). An element that takes it sets <see cref="Effect"/>, which stops it there.
/// </summary>
public sealed class DragEventArgs : RoutedEventArgs
{
    internal DragEvent Event { get; set; }

    /// <summary>Where the drag is, in the window's coordinates.</summary>
    public Point Position => Event.Position;

    /// <summary>What the source lets a drop do (a copy, a link, a move), as the user's modifier keys narrowed it.</summary>
    public DropEffects AllowedEffects => Event.Allowed;

    public KeyModifiers Modifiers => Event.Modifiers;

    /// <summary>The files dropped, in the order the source gave them; empty while the drag is only over (they are read at the drop).</summary>
    public IReadOnlyList<PickedFile> Files => Event.Files;

    /// <summary>The standard kinds the drag carries (text, an image, files, HTML, RTF, a link), known as it moves.</summary>
    public ClipboardFormats Formats => Event.Formats;

    /// <summary>
    /// The app's own kinds of data the drag carries, by type identifier, known as it moves: those the app registered
    /// (<see cref="Application.RegisterDataTypes"/>), or all of them for a drag that started in this app.
    /// </summary>
    public IReadOnlyList<string> DataTypes => Event.DataTypes;

    /// <summary>Whether the drag carries data of the app's own <paramref name="type"/> (see <see cref="DataTypes"/>).</summary>
    public bool HasData(string type) => Event.HasData(type);

    /// <summary>What the drag carries, read as it was dropped: null while it is only over.</summary>
    public ClipboardContent? Content => Event.Content;

    /// <summary>
    /// The app's own object a drag that started in this app carries (<see cref="DragData.LocalData"/>), as it moves and
    /// at the drop; null for a drag from elsewhere.
    /// </summary>
    public object? LocalData => Event.LocalData;

    /// <summary>
    /// What a drop here does: one of <see cref="AllowedEffects"/>, set by the element that takes the drag (the system
    /// shows it by the pointer: a copy's plus). Setting one stops the event there; <see cref="DropEffects.None"/> (as it
    /// starts) leaves it to the elements further up, and refuses it if none takes it.
    /// </summary>
    public DropEffects Effect { get; set; }

    /// <summary>Where the drag is in <paramref name="element"/>'s coordinates, as it was last arranged.</summary>
    public Point GetPosition(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var bounds = element.BoundsInWindow;
        return new Point(Position.X - bounds.X, Position.Y - bounds.Y);
    }
}

/// <summary>
/// A command of the Edit menu (Copy, Paste, Select All...), chosen or by its shortcut while no text is being edited, on
/// its way up from the focused element (<see cref="Element.EditCommandRequested"/>). An element that takes it sets
/// <see cref="RoutedEventArgs.Handled"/>, which stops it there, and does it when <see cref="Performs"/>.
/// </summary>
public sealed class EditCommandEventArgs : RoutedEventArgs
{
    public EditCommand Command { get; internal set; }

    /// <summary>
    /// Whether to do the command: false while the Edit menu only asks whether anything takes it, as it shows the item
    /// (enabled where one does). An element answers the same both times: it takes the command it would do.
    /// </summary>
    public bool Performs { get; internal set; }
}
