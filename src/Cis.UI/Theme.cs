using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// The colors, type and metrics controls draw with. Elements inherit their parent's theme (the window's at the root)
/// unless given their own, so a part of the tree can be themed apart.
/// </summary>
/// <remarks>
/// A theme is immutable: change one with a <c>with</c> expression and set the result, which redraws (and, as the type
/// may change, measures again) the elements it applies to.
/// </remarks>
public sealed record Theme
{
    /// <summary>
    /// Whether the theme is light or dark. A window whose theme the app set (rather than one following the system's
    /// appearance) has the system draw its own parts in it, unless given an appearance of its own
    /// (<see cref="Window.Appearance"/>): the title bar and its buttons, the dialogs attached to the window. A theme
    /// made from another with <c>with</c> keeps the one it was made from; set it when changing a theme's colors from
    /// light to dark or back.
    /// </summary>
    public ColorScheme ColorScheme { get; init; }

    /// <summary>The window's background.</summary>
    public Color Background { get; init; }

    /// <summary>Raised surfaces on the background: cards, panels, list rows.</summary>
    public Color Surface { get; init; }

    /// <summary>Text and icons.</summary>
    public Color Foreground { get; init; }

    /// <summary>Text of less importance: captions, placeholders, secondary labels.</summary>
    public Color SecondaryForeground { get; init; }

    /// <summary>Text and icons of disabled controls.</summary>
    public Color DisabledForeground { get; init; }

    /// <summary>Emphasis: the default button, selection, focus.</summary>
    public Color Accent { get; init; }

    /// <summary>Text and icons drawn on <see cref="Accent"/>.</summary>
    public Color AccentForeground { get; init; }

    /// <summary>Lines that separate or outline: control borders, dividers.</summary>
    public Color Border { get; init; }

    /// <summary>A control's fill at rest, under the pointer, while pressed, and while disabled.</summary>
    public Color ControlFill { get; init; }

    public Color ControlFillHover { get; init; }

    public Color ControlFillPressed { get; init; }

    public Color ControlFillDisabled { get; init; }

    /// <summary>The ring around the element with keyboard focus.</summary>
    public Color FocusRing { get; init; }

    /// <summary>A scroll bar's thumb.</summary>
    public Color ScrollThumb { get; init; }

    /// <summary>The track a scroll bar has beside the content where scroll bars always show.</summary>
    public Color ScrollTrack { get; init; }

    /// <summary>Behind selected text in the editable with focus; the text is drawn over it unchanged.</summary>
    public Color Selection { get; init; }

    /// <summary>Behind selected text in an editable without focus, which keeps its selection.</summary>
    public Color InactiveSelection { get; init; }

    /// <summary>
    /// What is wrong: the border of a text box whose text isn't acceptable (<see cref="TextBox.IsInvalid"/>), and the
    /// words saying why. Readable as text on <see cref="Background"/> and <see cref="Surface"/>.
    /// </summary>
    public Color Error { get; init; }

    /// <summary>Text and icons drawn on <see cref="Error"/> (an error badge): white on the light theme's deep red, near-black on the dark theme's light one.</summary>
    public Color ErrorForeground { get; init; }

    /// <summary>
    /// What went well: the icon of a notice that something was done (a toast saying it was saved). Readable as text on
    /// <see cref="Background"/> and <see cref="Surface"/>.
    /// </summary>
    public Color Success { get; init; }

    /// <summary>
    /// What may go wrong, or needs a look: the icon of a notice that warns. Readable as text on <see cref="Background"/>
    /// and <see cref="Surface"/>.
    /// </summary>
    public Color Warning { get; init; }

    /// <summary>The families and style of text, unless a control is given its own.</summary>
    public FontDescription Font { get; init; } = FontDescription.Default;

    /// <summary>The size of body text in logical units.</summary>
    public float FontSize { get; init; } = 14;

    /// <summary>The size of titles and headings.</summary>
    public float TitleFontSize { get; init; } = 20;

    /// <summary>The weight of titles and headings (CSS weights: 400 regular, 700 bold).</summary>
    public float TitleFontWeight { get; init; } = 650;

    /// <summary>The corner radius of buttons and other controls.</summary>
    public float ControlCornerRadius { get; init; } = 6;

    /// <summary>The corner radius of a card and of a group's card of rows.</summary>
    public float CardCornerRadius { get; init; } = 10;

    /// <summary>The space between a control's edge and its content.</summary>
    public Thickness ControlPadding { get; init; } = new(12, 6);

    /// <summary>The width of the focus ring, drawn just outside the focused control.</summary>
    public float FocusRingWidth { get; init; } = 2;

    /// <summary>The width of a scroll bar's thumb.</summary>
    public float ScrollBarWidth { get; init; } = 6;

    /// <summary>The theme for <paramref name="scheme"/>: <see cref="Light"/> or <see cref="Dark"/>.</summary>
    public static Theme For(ColorScheme scheme) => scheme == ColorScheme.Dark ? Dark : Light;

    /// <summary>A light theme.</summary>
    public static Theme Light { get; } = new()
    {
        Background = Color.FromRgb(244, 245, 248),
        Surface = Color.FromRgb(255, 255, 255),
        Foreground = Color.FromRgb(28, 31, 38),
        SecondaryForeground = Color.FromRgb(96, 102, 116),
        DisabledForeground = Color.FromRgb(160, 165, 176),
        Accent = Color.FromRgb(46, 104, 224),
        AccentForeground = Color.FromRgb(255, 255, 255),
        Border = Color.FromRgb(208, 212, 222),
        ControlFill = Color.FromRgb(255, 255, 255),
        ControlFillHover = Color.FromRgb(238, 241, 247),
        ControlFillPressed = Color.FromRgb(222, 227, 238),
        ControlFillDisabled = Color.FromRgb(240, 241, 244),
        FocusRing = Color.FromRgba(46, 104, 224, 140),
        ScrollThumb = Color.FromRgba(28, 31, 38, 90),
        ScrollTrack = Color.FromRgba(28, 31, 38, 12),
        Selection = Color.FromRgba(46, 104, 224, 70),
        InactiveSelection = Color.FromRgba(28, 31, 38, 30),
        Error = Color.FromRgb(200, 38, 38),
        ErrorForeground = Color.FromRgb(255, 255, 255),
        Success = Color.FromRgb(24, 128, 64),
        Warning = Color.FromRgb(156, 94, 0),
    };

    /// <summary>A dark theme.</summary>
    public static Theme Dark { get; } = Light with
    {
        ColorScheme = ColorScheme.Dark,
        Background = Color.FromRgb(24, 26, 31),
        Surface = Color.FromRgb(36, 39, 46),
        Foreground = Color.FromRgb(232, 234, 240),
        SecondaryForeground = Color.FromRgb(160, 166, 180),
        DisabledForeground = Color.FromRgb(98, 104, 118),
        Accent = Color.FromRgb(92, 140, 245),
        AccentForeground = Color.FromRgb(255, 255, 255),
        Border = Color.FromRgb(64, 69, 80),
        ControlFill = Color.FromRgb(44, 48, 56),
        ControlFillHover = Color.FromRgb(54, 59, 69),
        ControlFillPressed = Color.FromRgb(66, 72, 84),
        ControlFillDisabled = Color.FromRgb(38, 41, 48),
        FocusRing = Color.FromRgba(92, 140, 245, 160),
        ScrollThumb = Color.FromRgba(232, 234, 240, 90),
        ScrollTrack = Color.FromRgba(232, 234, 240, 14),
        Selection = Color.FromRgba(92, 140, 245, 95),
        InactiveSelection = Color.FromRgba(232, 234, 240, 40),
        Error = Color.FromRgb(255, 122, 112),
        ErrorForeground = Color.FromRgb(38, 10, 8),
        Success = Color.FromRgb(96, 204, 132),
        Warning = Color.FromRgb(240, 180, 70),
    };
}
