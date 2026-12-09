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
