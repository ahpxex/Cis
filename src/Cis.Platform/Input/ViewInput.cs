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
    /// <summary>
    /// Moves the mouse to <paramref name="position"/> (logical units, in the view's coordinates), or presses or
    /// releases <paramref name="button"/> there. The view keeps which buttons are down, so a move between a press and
    /// its release drags.
    /// </summary>
    /// <param name="kind"><see cref="PointerEventKind.Move"/>, <see cref="PointerEventKind.Down"/> or <see cref="PointerEventKind.Up"/>.</param>
    /// <param name="button">For a press or release, the button: <see cref="PointerButtons.Primary"/> or <see cref="PointerButtons.Secondary"/>.</param>
    /// <param name="clickCount">For a press or release, which press in a row it is: 1, or 2 for a double click's second.</param>
    void SendMouse(PointerEventKind kind, Point position, PointerButtons button, KeyModifiers modifiers, int clickCount);

    /// <summary>Scrolls by <paramref name="delta"/> with the pointer at <paramref name="position"/>, as a wheel does: no gesture, no momentum.</summary>
    void SendScroll(Point position, Vector2 delta, ScrollUnit unit, KeyModifiers modifiers);

    /// <summary>Presses or releases <paramref name="key"/> on the keyboard, with <paramref name="modifiers"/> held; the view must have focus.</summary>
    /// <returns>Whether the input method, the window, or the text client with its editing command used the key.</returns>
    bool SendKey(KeyEventKind kind, Key key, KeyModifiers modifiers);

    /// <summary>
    /// Commits <paramref name="text"/> to the text input client, as an input method does for a typed character or a
    /// finished composition, replacing the selection.
    /// </summary>
    /// <exception cref="InvalidOperationException">No text input is active.</exception>
    void SendText(string text);
}
