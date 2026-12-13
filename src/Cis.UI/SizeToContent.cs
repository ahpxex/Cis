namespace Cis.UI;

/// <summary>Which of a window's sides fit its content when it opens (<see cref="Window.SizeToContent"/>).</summary>
public enum SizeToContent : byte
{
    /// <summary>Neither: the window opens at its <see cref="Window.InitialSize"/>.</summary>
    None,

    /// <summary>Its width fits the content; its height is the initial one.</summary>
    Width,

    /// <summary>Its height fits the content, laid out in the initial width.</summary>
    Height,

    /// <summary>Both fit the content.</summary>
    WidthAndHeight,
}
