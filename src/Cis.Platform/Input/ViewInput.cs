using System.Numerics;

namespace Cis.Platform;

/// <summary>
/// Input sent to a view as its user would give it, for automation and tests. A view that implements it delivers what
/// is sent here along the path the platform's own input takes (on macOS, AppKit events given to the window, so they
/// meet its hit testing, key routing and input method), stamped with the platform's own time. It has only what every
/// platform can make that way: a mouse, a scroll with no gesture, keys, and text an input method commits.
/// </summary>
/// <remarks>Call it on the UI thread, as the platform's own input arrives there.</remarks>
public interface IViewInput
{
    /// <summary>Whether the view has the keyboard, and who gave it.</summary>
    InputFocus Focus { get; }

    /// <summary>
    /// Gives the view the keyboard, so that keys and text sent here go to it: the platform's own focus when the view
    /// has it already, else focus the view holds for this input (see <see cref="InputFocus.Held"/>). The view does not
    /// ask the platform to bring its window forward: automation doesn't take the keyboard from what the user is doing.
    /// </summary>
    /// <returns>The focus the view has now: <see cref="InputFocus.Platform"/> or <see cref="InputFocus.Held"/>.</returns>
    InputFocus TakeFocus();

    /// <summary>Ends focus the view holds (<see cref="InputFocus.Held"/>); the platform's own focus stays.</summary>
    void ReleaseFocus();

    /// <summary>
    /// Moves the mouse to <paramref name="position"/> (logical units, in the view's coordinates), or presses or
    /// releases <paramref name="button"/> there. The view keeps which buttons are down, so a move between a press and
    /// its release drags.
    /// </summary>
    /// <remarks>
    /// A drag the app starts from a press or move sent here (<see cref="IPlatformView.StartDrag"/>) isn't the system's,
    /// which follows the user's own pointer and button: it follows this mouse within the app, as every drag does on the
    /// Headless platform. Moves sent to any of the app's views take it over them (the one it was over hears it leave),
    /// releasing the primary button drops it where it is (a leave, and nothing, where the last answer there was
    /// nothing), and Escape sent to a view gives it up. Other apps never see it, and the user's pointer isn't moved.
    /// </remarks>
    /// <param name="kind"><see cref="PointerEventKind.Move"/>, <see cref="PointerEventKind.Down"/> or <see cref="PointerEventKind.Up"/>.</param>
    /// <param name="button">For a press or release, the button: <see cref="PointerButtons.Primary"/> or <see cref="PointerButtons.Secondary"/>.</param>
    /// <param name="clickCount">For a press or release, which press in a row it is: 1, or 2 for a double click's second.</param>
    void SendMouse(PointerEventKind kind, Point position, PointerButtons button, KeyModifiers modifiers, int clickCount);

    /// <summary>Scrolls by <paramref name="delta"/> with the pointer at <paramref name="position"/>, as a wheel does: no gesture, no momentum.</summary>
    void SendScroll(Point position, Vector2 delta, ScrollUnit unit, KeyModifiers modifiers);

    /// <summary>
    /// Presses or releases <paramref name="key"/> (the logical key: the view finds where the active keyboard layout
    /// has it) with <paramref name="modifiers"/> held. A modifier key itself changes the modifiers held, as pressing
    /// it does.
    /// </summary>
    /// <returns>
    /// Whether the key was used: by the handler, the input method, the text client with the editing command the key
    /// is bound to, or a menu item it is the shortcut of.
    /// </returns>
    /// <exception cref="InvalidOperationException">The view doesn't have the keyboard (<see cref="Focus"/> is None).</exception>
    bool SendKey(KeyEventKind kind, Key key, KeyModifiers modifiers);

    /// <summary>
    /// Commits <paramref name="text"/> to the text input client, as an input method does for a typed character or a
    /// finished composition, replacing the selection.
    /// </summary>
    /// <exception cref="InvalidOperationException">No text input is active.</exception>
    void SendText(string text);
}

/// <summary>Whether a view has the keyboard, and who gave it (see <see cref="IViewInput.TakeFocus"/>).</summary>
public enum InputFocus : byte
{
    /// <summary>The view doesn't have the keyboard.</summary>
    None,

    /// <summary>The platform gave the view the keyboard, as when the user clicks its window.</summary>
    Platform,

    /// <summary>
    /// The view holds the keyboard for input sent through <see cref="IViewInput"/>, without the platform's focus: its
    /// handler hears that it has focus, and keys and text go to it. Automation needs this because a platform need not
    /// give an app the keyboard on request (macOS doesn't activate an app while the user works in another, or while
    /// the screen is locked). What the platform keeps for the window that really has the keyboard stays with that
    /// window: on macOS, secure keyboard entry for passwords, and the input method's active document. The hold ends
    /// when the platform gives the view focus (which then continues as <see cref="Platform"/>), when another view of
    /// the app takes it, with <see cref="IViewInput.ReleaseFocus"/>, or when the view closes.
    /// </summary>
    Held,
}
