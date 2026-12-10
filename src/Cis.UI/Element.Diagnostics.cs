namespace Cis.UI;

public abstract partial class Element
{
    private bool _mayOverflow;
    // What the last measure found the element needs, margin included, before it was cut to the space offered.
    private Size _wanted;

    /// <summary>
    /// Says the element is meant to reach outside the room its parent gives it, or to put its children outside
    /// itself (a badge over a corner, a popup hanging below its button): <see cref="Window.AuditLayout"/> doesn't
    /// report it for that. Say why where it is set; anything else that spills is a fault.
    /// </summary>
    public bool MayOverflow
    {
        get => _mayOverflow;
        set => _mayOverflow = value;
    }

    /// <summary>
    /// What the last measure found the element needs, without its margin, before it was cut to the space offered
    /// (<see cref="DesiredSize"/> never asks for more than that): more than its bounds when it was squeezed.
    /// </summary>
    internal Size WantedSize => _wanted.Deflate(_margin);

    /// <summary>The room the last arrange gave the element, in its parent's coordinates, without its margin.</summary>
    internal Rect ArrangedSlot => Deflate(_lastSlot, _margin);

    /// <summary>
    /// The size of what the element draws inside its <see cref="ContentBounds"/>, laid out as it is drawn, for the
    /// layout audit to compare with them; null (the default) for content that is made to fit by construction.
    /// </summary>
    internal virtual Size? AuditedContentSize() => null;

    /// <summary>What the audit calls the content <see cref="AuditedContentSize"/> measures (its text, say).</summary>
    internal virtual string AuditedContentName => "its content";

    /// <summary>What to do about content that doesn't fit, after a semicolon, or nothing.</summary>
    internal virtual string AuditedContentAdvice => "";

    /// <summary>
    /// Adds what is particular to this kind of element (a label's text and font, a slider's range) to the details the
    /// automation channel reports about it, as the element has it now. Text a user wouldn't want read out (a password)
    /// is left out.
    /// </summary>
    internal virtual void AddDetails(ElementDetails details)
    {
    }
}
