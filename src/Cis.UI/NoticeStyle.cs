namespace Cis.UI;

/// <summary>
/// What kind of notice something is (a <see cref="Toast"/> at the window's foot or an <see cref="InfoBar"/> in the
/// page), which picks its icon and its color, and how urgently assistive technology reads it out.
/// </summary>
public enum NoticeStyle
{
    /// <summary>Something to know ("Copied", "A new version is out"): in the accent color, read out politely.</summary>
    Neutral,

    /// <summary>Something was done ("Saved"): a check in the theme's <see cref="Theme.Success"/> color.</summary>
    Success,

    /// <summary>Something needs a look ("Low on space"): a warning sign in the theme's <see cref="Theme.Warning"/> color.</summary>
    Warning,

    /// <summary>
    /// Something went wrong ("Couldn't save"): an error sign in the theme's <see cref="Theme.Error"/> color, read out at
    /// once by assistive technology.
    /// </summary>
    Error,
}
