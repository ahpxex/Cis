namespace Cis.UI;

public partial class Window
{
    /// <summary>
    /// Finds the layout faults in the window as last laid out (see <see cref="LayoutProblemKind"/>): elements that put
    /// their children outside themselves without clipping them, elements larger than the room they were given, and
    /// text that doesn't fit its label. Elements marked <see cref="Element.MayOverflow"/> aren't reported, and a parent
    /// that clips its children (<see cref="Element.ClipToBounds"/>, as a scrolling view does) excuses them.
    /// </summary>
    /// <remarks>
    /// It reads what layout left and does nothing while frames are produced; call it between frames, as tests and the
    /// automation channel do.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The window isn't open, or its layout is out of date (a frame will lay it out).</exception>
    public IReadOnlyList<LayoutProblem> AuditLayout()
    {
        CheckLaidOut();
        return _content is { } content ? LayoutAuditor.Audit(content, ContentArea, LayoutScale) : [];
    }

    /// <summary>
    /// The window's elements as text, one a line, indented under their parents: each one's type, its text or the name
    /// assistive technology reads, its bounds in the window's coordinates, and whether it is hidden, clips, is
    /// scrolled, disabled, focused, modal or cut short with an ellipsis; then the faults <see cref="AuditLayout"/>
    /// finds, under the elements at fault and listed at the end. For reading what a window shows without seeing it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window isn't open, or its layout is out of date (a frame will lay it out).</exception>
    public string DescribeLayout() => LayoutDescription.Describe(this, _metrics.Size, _content, AuditLayout());

    private void CheckLaidOut()
    {
        if (!IsOpen) throw new InvalidOperationException("The window isn't open.");
        if (_content is { IsLayoutDirty: true })
        {
            throw new InvalidOperationException("The window's layout is out of date: produce a frame, which lays it out, before reading it.");
        }
    }
}
