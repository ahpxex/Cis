using System.Text;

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
        var problems = _content is { } content ? LayoutAuditor.Audit(content, ContentArea, LayoutScale) : [];
        // Each popup in the room it was placed in.
        foreach (var popup in _popups) problems.AddRange(LayoutAuditor.Audit(popup.Content, popup.Content.ArrangedSlot, LayoutScale));
        if (_chrome is { } chrome) problems.AddRange(LayoutAuditor.Audit(chrome, chrome.ArrangedSlot, LayoutScale));
        return problems;
    }

    /// <summary>
    /// The window's elements as text, one a line, indented under their parents: each one's type, its text or the name
    /// assistive technology reads, its bounds in the window's coordinates, the size it needs where it got less, the
    /// room its parent gave it where that isn't its bounds, and whether it clips, is scrolled, disabled, focused, modal
    /// or cut short with an ellipsis; a hidden one only as hidden, as it takes no room and shows nothing (where it was
    /// last placed says only how layout got here); then each open popup's, under the anchor it is beside; then the
    /// labels cut short, with their whole text, and the faults
    /// <see cref="AuditLayout"/> finds, which also show under the elements at fault. For reading what a window shows
    /// without seeing it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window isn't open, or its layout is out of date (a frame will lay it out).</exception>
    public string DescribeLayout() => LayoutDescription.Describe(this, _metrics.Size, _content, _popups, _chrome, AuditLayout());

    /// <summary>
    /// Why the window asks for frames, as text: for a window that keeps asking (a test waiting for it to be idle, an
    /// automation <c>settle</c> that doesn't), what to look at. It lists the elements that animate where they were last
    /// drawn and the <see cref="Rendering"/> handlers, which both ask for every frame, and the animations moving to a
    /// target (<see cref="Animation{T}"/>), which ask for frames until they arrive; what asked for the next frame
    /// since the last one began (an element invalidated, with its path, <see cref="RequestFrame"/>, or a change of the
    /// window's own); and whether the last frame's layout kept invalidating itself, with the element still to lay out.
    /// </summary>
    /// <remarks>Read it between frames. Keeping the reasons costs a field written per request, nothing per frame.</remarks>
    public string DescribeFrameRequests()
    {
        var text = new StringBuilder();
        text.Append(IsFrameRequested ? "The window asks for a frame." : "The window asks for no frame.").Append('\n');
        if (_everyFrameCount > 0)
        {
            text.Append("Animating where drawn, so asking for every frame:\n");
            for (var i = 0; i < _animatedCount; i++)
            {
                if (_animated[i].IsAnimating) text.Append("  ").Append(LayoutDescription.PathOf(_animated[i])).Append('\n');
            }
        }
        var transitions = _transitions.Handlers;
        if (transitions.Length > 0)
        {
            text.Append("Animations moving to a target, asking for frames until they arrive:\n");
            foreach (var handler in transitions)
            {
                text.Append("  ").Append(handler.Target is IAnimation animation ? "an animation of " + animation.Description : HandlerOwner(handler)).Append('\n');
            }
        }
        var handlers = _rendering.Handlers;
        if (handlers.Length > 0)
        {
            text.Append("Rendering handlers, run every frame (each asks for the next while it is needed):\n");
            foreach (var handler in handlers) text.Append("  ").Append(HandlerOwner(handler)).Append('\n');
        }
        if (_askedBecause is { } reason)
        {
            text.Append("The next frame was asked for because ");
            if (ReferenceEquals(reason, ElementInvalidated))
            {
                text.Append(_invalidatedBy is { } element ? LayoutDescription.PathOf(element) + " changed" : "an element changed that has left the window since");
            }
            else
            {
                text.Append(reason);
            }
            text.Append(" (the last reason given).\n");
        }
        if (HasSurfaces && AreViewsBehind)
        {
            // Laid out on one of the window's views, not yet drawn on another (see Window.Surfaces).
            text.Append(_viewBehind ? "The window's view" : "A popup's window").Append(" hasn't drawn the last frame laid out yet.\n");
        }
        if (_layoutUnsettled)
        {
            text.Append("The last frame's layout kept invalidating itself for ").Append(MaxLayoutPasses).Append(" passes");
            if ((DeepestDirty(_content) ?? _popups.Select(popup => DeepestDirty(popup.Content)).FirstOrDefault(dirty => dirty is not null)) is { } dirty) text.Append("; still to lay out: ").Append(LayoutDescription.PathOf(dirty));
            text.Append(".\n");
        }
        return text.ToString();
    }

    private const string ElementInvalidated = "an element changed";

    // An element as the owner of a frame handler: a control's own handler names the control, else its declaring type.
    private static string HandlerOwner(Delegate handler) => handler.Target switch
    {
        Element element => LayoutDescription.PathOf(element),
        null => "a static handler",
        var target => "a handler in " + DeclaringTypeName(target.GetType().FullName ?? target.GetType().Name),
    };

    // A lambda's closure class is nested in the type the lambda is written in: "App+<>c__DisplayClass3_0" is App's.
    private static string DeclaringTypeName(string name)
    {
        var nested = name.IndexOf("+<", StringComparison.Ordinal);
        return nested < 0 ? name : name[..nested];
    }

    private static Element? DeepestDirty(Element? element)
    {
        if (element is not { IsLayoutDirty: true }) return null;
        while (true)
        {
            Element? next = null;
            foreach (var child in element.Children)
            {
                if (!child.IsLayoutDirty) continue;
                next = child;
                break;
            }
            if (next is null) return element;
            element = next;
        }
    }

    private void CheckLaidOut()
    {
        if (!IsOpen) throw new InvalidOperationException("The window isn't open.");
        if (IsLayoutDirty)
        {
            throw new InvalidOperationException("The window's layout is out of date: produce a frame, which lays it out, before reading it.");
        }
    }
}
