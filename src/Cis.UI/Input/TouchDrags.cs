namespace Cis.UI;

/// <summary>
/// Which drags of a finger on a touch screen an element takes for itself (<see cref="Element.TouchDrags"/>), rather than
/// letting them scroll what is around it: a slider's thumb dragged across, a divider dragged along, a canvas drawn on.
/// </summary>
/// <remarks>
/// A touch on what scrolls is the window's to decide, as on phones: a finger that moves past the drag threshold
/// scrolls (pans) the nearest scroller that scrolls that way, and the press it made is cancelled, unless an element
/// on the way from what it touched to that scroller takes drags that way. See <see cref="Element.TouchDrags"/>.
/// </remarks>
[Flags]
public enum TouchDrags : byte
{
    /// <summary>None: a finger dragged on the element scrolls what is around it (the default).</summary>
    None = 0,

    /// <summary>Drags mostly across (left and right) are the element's.</summary>
    Horizontal = 1 << 0,

    /// <summary>Drags mostly down (up and down) are the element's.</summary>
    Vertical = 1 << 1,

    /// <summary>Drags either way are the element's: a canvas drawn on, something moved about freely.</summary>
    Any = Horizontal | Vertical,

    /// <summary>
    /// Drags that start after the finger rested still on the element for a moment (<see cref="Window.TouchHoldTime"/>)
    /// are the element's, either way, as text is selected on a phone: a quick drag still scrolls.
    /// </summary>
    AfterHold = 1 << 2,
}
