namespace Cis.Platform;

/// <summary>The kind of device behind a pointer.</summary>
public enum PointerType : byte
{
    Mouse,
    Touch,
    Pen,
}

public enum PointerEventKind : byte
{
    /// <summary>The pointer started hovering over the view (mouse and pen only).</summary>
    Enter,

    /// <summary>The pointer stopped hovering over the view.</summary>
    Leave,

    /// <summary>A button was pressed, or a finger or pen touched the surface.</summary>
    Down,

    /// <summary>The pointer moved, with or without buttons held.</summary>
    Move,

    /// <summary>A button was released, or a finger or pen left the surface.</summary>
    Up,

    /// <summary>
    /// The system took the pointer away (e.g. a gesture recognizer, a modal interruption, a touch leaving the screen
    /// edge). Treat it as an <see cref="Up"/> that must not trigger an action.
    /// </summary>
    Cancel,
}

/// <summary>Buttons of a pointer. A finger or pen tip in contact counts as <see cref="Primary"/>.</summary>
[Flags]
public enum PointerButtons : byte
{
    None = 0,
    Primary = 1 << 0,

    /// <summary>The right mouse button or a pen's barrel button.</summary>
    Secondary = 1 << 1,

    Middle = 1 << 2,
    Back = 1 << 3,
    Forward = 1 << 4,

    /// <summary>A pen's eraser end in contact.</summary>
    Eraser = 1 << 5,
}

[Flags]
public enum KeyModifiers : byte
{
    None = 0,
    Shift = 1 << 0,
    Control = 1 << 1,
    Alt = 1 << 2,

    /// <summary>Command on Apple platforms, the Windows/Super key elsewhere.</summary>
    Meta = 1 << 3,
}

/// <summary>
/// One pointer event. Mouse, touch and pen share this model, so input handling written once works on desktop and
/// mobile; each simultaneous touch is a separate pointer with its own <see cref="PointerId"/>.
/// </summary>
/// <param name="Position">Position in logical units relative to the view's top-left corner.</param>
/// <param name="PointerId">Stable for one pointer from <see cref="PointerEventKind.Down"/> (or Enter) until Up, Cancel or Leave.</param>
/// <param name="Buttons">Buttons held after this event.</param>
/// <param name="ChangedButton">The button pressed or released by a Down or Up event; <see cref="PointerButtons.None"/> otherwise.</param>
/// <param name="Pressure">Normalized pressure in [0, 1]; devices without pressure report 0.5 while pressed and 0 otherwise.</param>
/// <param name="Timestamp">Time of the event on a monotonic clock shared by all events of a view.</param>
/// <param name="ClickCount">
/// For <see cref="PointerEventKind.Down"/> and <see cref="PointerEventKind.Up"/>, which press in a row this is, by the
/// platform's double-click time and distance: 1 for a single press, 2 for the second press of a double click, 3 for a
/// triple click, and on (the count keeps rising while presses keep coming). 0 for other events.
/// </param>
public readonly record struct PointerEvent(
    PointerEventKind Kind,
    PointerType Type,
    long PointerId,
    Point Position,
    PointerButtons Buttons,
    PointerButtons ChangedButton,
    KeyModifiers Modifiers,
    float Pressure,
    TimeSpan Timestamp,
    int ClickCount);
