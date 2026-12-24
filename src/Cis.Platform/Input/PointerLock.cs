using System.Numerics;

namespace Cis.Platform;

/// <summary>What a view asks of the mouse pointer beyond its position (<see cref="IPlatformView.TrySetPointerLock"/>).</summary>
public enum PointerLock : byte
{
    /// <summary>Nothing: the pointer moves freely, as at first.</summary>
    None,

    /// <summary>
    /// The pointer stays inside the view: it moves and shows there as ever, and stops at its edges. For a game with a
    /// pointer of its own, or a view that scrolls when the pointer pushes against its edge.
    /// </summary>
    Confined,

    /// <summary>
    /// The pointer stays where it is, hidden, and the mouse's motion arrives as how far it moved
    /// (<see cref="IViewHandler.OnPointerMotion"/>), without end: for looking around a scene, or a value dragged further
    /// than the screen is wide.
    /// </summary>
    Locked,
}

/// <summary>How far the mouse moved while a view has the pointer locked (<see cref="PointerLock.Locked"/>).</summary>
/// <param name="Delta">
/// The movement in logical units, positive to the right and down. On macOS and Linux as far as the pointer would have
/// moved, the user's pointer speed and acceleration applied; on Windows as the mouse itself counted it, neither applied
/// (games ask for that one).
/// </param>
/// <param name="Buttons">The buttons held.</param>
/// <param name="Timestamp">On the clock of the view's pointer events.</param>
public readonly record struct PointerMotion(Vector2 Delta, PointerButtons Buttons, KeyModifiers Modifiers, TimeSpan Timestamp);
