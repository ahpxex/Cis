using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// An element the app draws: <c>draw</c> is called with a drawing context and the element's size whenever it is drawn,
/// and what it draws is kept until then.
/// </summary>
/// <remarks>
/// Drawing reads its reactive values like a binding does: a signal read in <c>draw</c> (an animation's time, a value
/// shown as a chart) has the element drawn again when it changes, and nothing else does. The element has no size of
/// its own; give it one, or let its slot give it one.
/// </remarks>
public sealed class Paint : Element
{
    private readonly Action<DrawingContext, Size> _draw;

    /// <param name="draw">Draws the element, in its own coordinates: from (0, 0) to the size given.</param>
    public Paint(Action<DrawingContext, Size> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        _draw = draw;
    }

    protected override void OnRender(DrawingContext context) => _draw(context, Bounds.Size);
}
