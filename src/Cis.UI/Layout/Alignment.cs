namespace Cis.UI;

/// <summary>How an element is placed along one axis of the slot its parent gives it.</summary>
public enum Alignment : byte
{
    /// <summary>
    /// Fill the slot, unless the element has a fixed size along the axis (or a maximum below the slot's), in which case
    /// it is centered.
    /// </summary>
    Stretch,

    /// <summary>At the slot's start: its left (horizontally) or top (vertically), at the size the element asks for.</summary>
    Start,

    /// <summary>In the slot's middle, at the size the element asks for.</summary>
    Center,

    /// <summary>At the slot's end: its right or bottom, at the size the element asks for.</summary>
    End,
}

/// <summary>The direction a stack lays out its children or a list scrolls.</summary>
public enum Orientation : byte
{
    Vertical,
    Horizontal,
}
