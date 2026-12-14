using Cis.Graphics;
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

    /// <summary>Raised surfaces on the background: cards, panels, list rows, and what floats over the window (menus, pop-overs, dialogs, toasts).</summary>
    public Color Surface { get; init; }

    /// <summary>
    /// A quieter surface than <see cref="Background"/>, set apart by its tone rather than a line: a sidebar, the
    /// track a segmented control's choice slides in, a stage an example stands on. Text in
    /// <see cref="SecondaryForeground"/> stays readable on it.
    /// </summary>
    public Color Muted { get; init; }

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

    /// <summary>
    /// Lines that separate or edge a surface: dividers, a card's and a pop-over's edge, the track of a slider or a
    /// progress bar. Light, so that surfaces are told apart by tone and spacing more than by lines.
    /// </summary>
    public Color Border { get; init; }

    /// <summary>
    /// The outline of a control the user acts on (a button, a text box, a check box, a pop-up button): darker than
    /// <see cref="Border"/>, as it says where the control can be pressed or typed in.
    /// </summary>
    public Color ControlBorder { get; init; }

    /// <summary>
    /// The shadow under a raised control at rest (a standard button, a text box), barely there, lifting it off the
    /// surface it sits on; null for none.
    /// </summary>
    public BoxShadow? ControlShadow { get; init; }

    /// <summary>The shadow under what floats over the window: menus, pop-overs, tool tips, toasts, dialogs.</summary>
    public BoxShadow PopupShadow { get; init; }

    /// <summary>
    /// Behind a chosen place that isn't text: the chosen item of a sidebar's navigation. A tint of
    /// <see cref="Foreground"/>, so the item's text and icon keep their colors over it.
    /// </summary>
    public Color SelectedFill { get; init; }

    /// <summary>A control's fill at rest.</summary>
    public Color ControlFill { get; init; }

    /// <summary>
    /// What the pointer over a control adds to it: drawn over its <see cref="ControlFill"/>, or over whatever is behind
    /// a control without a fill of its own (a borderless button, a menu's item, a calendar's day). A translucent tint of
    /// <see cref="Foreground"/>, so it shows on any surface the control sits on.
    /// </summary>
    public Color ControlFillHover { get; init; }

    /// <summary>What pressing a control adds to it, drawn as <see cref="ControlFillHover"/> is (instead of it): a deeper tint.</summary>
    public Color ControlFillPressed { get; init; }

    /// <summary>
    /// A disabled control's fill: its <see cref="ControlFill"/> faded by <see cref="DisabledOpacity"/>, so the surface
    /// under it shows through.
    /// </summary>
    public Color ControlFillDisabled { get; init; }

    /// <summary>
    /// How much of its enabled look a disabled control keeps: an accent button stays blue, but faded (see
    /// <see cref="Disabled"/>), rather than turning gray.
    /// </summary>
    public float DisabledOpacity { get; init; } = 0.5f;

    /// <summary>
    /// The ring around the element with keyboard focus: a soft halo of the accent just outside it, while the control's
    /// own edge turns <see cref="Accent"/>.
    /// </summary>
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

    /// <summary>
    /// What is filled with the error's color: a destructive button, an error badge. The light theme's is its
    /// <see cref="Error"/>; the dark theme's error is light, to read as text on its near-black, so its fill is a deeper
    /// red that white reads on.
    /// </summary>
    public Color ErrorFill { get; init; }

    /// <summary>Text and icons drawn on <see cref="ErrorFill"/> (a destructive button, an error badge): white on either theme's deep red.</summary>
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
    public float FontSize { get; init; } = 13;

    /// <summary>The size of titles and headings.</summary>
    public float TitleFontSize { get; init; } = 20;

    /// <summary>The weight of titles and headings (CSS weights: 400 regular, 700 bold).</summary>
    public float TitleFontWeight { get; init; } = 600;

    /// <summary>The corner radius of buttons and other controls.</summary>
    public float ControlCornerRadius { get; init; } = 8;

    /// <summary>The corner radius of a card and of a group's card of rows.</summary>
    public float CardCornerRadius { get; init; } = 12;

    /// <summary>The space between a control's edge and its content.</summary>
    public Thickness ControlPadding { get; init; } = new(12, 8);

    /// <summary>The width of the focus ring, drawn just outside the focused control.</summary>
    public float FocusRingWidth { get; init; } = 3;

    /// <summary>
    /// The weight of the words on a button with a shape of its own (CSS weights): a step above body text, so that what
    /// can be pressed reads apart from what is only read.
    /// </summary>
    public float ButtonFontWeight { get; init; } = 500;

    /// <summary>The width of a scroll bar's thumb.</summary>
    public float ScrollBarWidth { get; init; } = 6;

    /// <summary><paramref name="color"/> as a disabled control draws it: faded by <see cref="DisabledOpacity"/>.</summary>
    public Color Disabled(Color color) => color.WithAlpha(color.A * DisabledOpacity);

    /// <summary>The theme for <paramref name="scheme"/>: <see cref="Light"/> or <see cref="Dark"/>.</summary>
    public static Theme For(ColorScheme scheme) => scheme == ColorScheme.Dark ? Dark : Light;

    /// <summary>
    /// This theme drawn in <paramref name="accent"/> (the user's system accent color, or the app's brand color): the
    /// accent, the focus ring and the selection, each as translucent as this theme has it. The contrast this theme keeps
    /// stays: the accent reads as text on <see cref="Background"/>, <see cref="Surface"/> and <see cref="Muted"/>
    /// (4.5:1), and <see cref="AccentForeground"/> reads on it (4.5:1 in a light theme, 3:1 in a dark one, as large text
    /// and controls need). A color that falls short keeps its hue and saturation and is made as much lighter or darker as
    /// it takes; translucency is dropped.
    /// </summary>
    public Theme WithAccent(Color accent)
    {
        var fitted = FitAccent(accent with { A = 1 });
        return this with
        {
            Accent = fitted,
            FocusRing = fitted.WithAlpha(FocusRing.A),
            Selection = fitted.WithAlpha(Selection.A),
        };
    }

    /// <summary>
    /// <paramref name="accent"/>, or the nearest in lightness to it with the same hue and saturation that keeps this
    /// theme's contrast (see <see cref="WithAccent"/>); this theme's own accent if none does.
    /// </summary>
    private Color FitAccent(Color accent)
    {
        if (KeepsContrast(accent)) return accent;
        var (hue, saturation, lightness) = ToHsl(accent);
        // Outwards from its lightness, a step at a time either way: the first that keeps the contrast is the nearest.
        const float Step = 1f / 512;
        for (var d = Step; d <= 1; d += Step)
        {
            foreach (var l in (ReadOnlySpan<float>)[lightness - d, lightness + d])
            {
                if (l is < 0 or > 1) continue;
                var candidate = Color.FromHsl(hue, saturation, l);
                if (KeepsContrast(candidate)) return candidate;
            }
        }
        return Accent;
    }

    private bool KeepsContrast(Color accent)
    {
        var onAccent = ColorScheme == ColorScheme.Dark ? 3f : 4.5f;
        return Color.ContrastRatio(AccentForeground, accent) >= onAccent
            && Color.ContrastRatio(accent, Background) >= 4.5f
            && Color.ContrastRatio(accent, Surface) >= 4.5f
            && Color.ContrastRatio(accent, Muted) >= 4.5f;
    }

    /// <summary>Hue in degrees, saturation and lightness in [0, 1]: the inverse of <see cref="Color.FromHsl"/>.</summary>
    private static (float Hue, float Saturation, float Lightness) ToHsl(Color color)
    {
        var max = MathF.Max(color.R, MathF.Max(color.G, color.B));
        var min = MathF.Min(color.R, MathF.Min(color.G, color.B));
        var lightness = (max + min) / 2;
        var delta = max - min;
        if (delta <= 0) return (0, 0, lightness);
        var saturation = lightness > 0.5f ? delta / (2 - max - min) : delta / (max + min);
        float hue;
        if (max == color.R) hue = ((color.G - color.B) / delta) + (color.G < color.B ? 6 : 0);
        else if (max == color.G) hue = ((color.B - color.R) / delta) + 2;
        else hue = ((color.R - color.G) / delta) + 4;
        return (hue * 60, saturation, lightness);
    }

    /// <summary>
    /// A light theme: neutral grays with a blue accent. Every text color is readable (WCAG 2, 4.5:1) on
    /// <see cref="Background"/>, <see cref="Surface"/> and <see cref="Muted"/>, and so is white on <see cref="Accent"/>.
    /// </summary>
    public static Theme Light { get; } = new()
    {
        Background = Color.FromRgb(255, 255, 255),
        Surface = Color.FromRgb(255, 255, 255),
        Muted = Color.FromRgb(244, 244, 245),
        Foreground = Color.FromRgb(24, 24, 27),
        SecondaryForeground = Color.FromRgb(97, 97, 106),
        DisabledForeground = Color.FromRgb(161, 161, 170),
        Accent = Color.FromRgb(37, 99, 235),
        AccentForeground = Color.FromRgb(255, 255, 255),
        Border = Color.FromRgb(228, 228, 231),
        ControlBorder = Color.FromRgb(212, 212, 216),
        ControlShadow = new BoxShadow(Color.FromRgba(0, 0, 0, 13), 0, 1, 2),
        PopupShadow = new BoxShadow(Color.FromRgba(0, 0, 0, 36), 0, 8, 24),
        SelectedFill = Color.FromRgba(24, 24, 27, 18),
        ControlFill = Color.FromRgb(255, 255, 255),
        ControlFillHover = Color.FromRgba(24, 24, 27, 10),
        ControlFillPressed = Color.FromRgba(24, 24, 27, 20),
        ControlFillDisabled = Color.FromRgba(255, 255, 255, 128),
        FocusRing = Color.FromRgba(37, 99, 235, 64),
        ScrollThumb = Color.FromRgba(24, 24, 27, 80),
        ScrollTrack = Color.FromRgba(24, 24, 27, 10),
        Selection = Color.FromRgba(37, 99, 235, 64),
        InactiveSelection = Color.FromRgba(24, 24, 27, 26),
        Error = Color.FromRgb(205, 30, 30),
        ErrorFill = Color.FromRgb(205, 30, 30),
        ErrorForeground = Color.FromRgb(255, 255, 255),
        Success = Color.FromRgb(21, 128, 61),
        Warning = Color.FromRgb(180, 83, 9),
    };

    /// <summary>
    /// A dark theme: near-black neutral grays, surfaces a step lighter than the background, with a lighter blue
    /// accent. Every text color is readable on <see cref="Background"/>, <see cref="Surface"/> and
    /// <see cref="Muted"/>; white on <see cref="Accent"/> reaches 3:1, as large text and controls need.
    /// </summary>
    public static Theme Dark { get; } = Light with
    {
        ColorScheme = ColorScheme.Dark,
        Background = Color.FromRgb(17, 17, 19),
        Surface = Color.FromRgb(26, 26, 29),
        Muted = Color.FromRgb(30, 30, 33),
        Foreground = Color.FromRgb(244, 244, 245),
        SecondaryForeground = Color.FromRgb(161, 161, 170),
        DisabledForeground = Color.FromRgb(92, 92, 102),
        Accent = Color.FromRgb(59, 130, 246),
        AccentForeground = Color.FromRgb(255, 255, 255),
        Border = Color.FromRgb(42, 42, 46),
        ControlBorder = Color.FromRgb(60, 60, 66),
        ControlShadow = new BoxShadow(Color.FromRgba(0, 0, 0, 64), 0, 1, 2),
        PopupShadow = new BoxShadow(Color.FromRgba(0, 0, 0, 120), 0, 8, 28),
        SelectedFill = Color.FromRgba(255, 255, 255, 20),
        ControlFill = Color.FromRgb(34, 34, 38),
        ControlFillHover = Color.FromRgba(255, 255, 255, 10),
        ControlFillPressed = Color.FromRgba(255, 255, 255, 20),
        ControlFillDisabled = Color.FromRgba(34, 34, 38, 128),
        FocusRing = Color.FromRgba(59, 130, 246, 100),
        ScrollThumb = Color.FromRgba(244, 244, 245, 80),
        ScrollTrack = Color.FromRgba(244, 244, 245, 12),
        Selection = Color.FromRgba(59, 130, 246, 90),
        InactiveSelection = Color.FromRgba(244, 244, 245, 36),
        Error = Color.FromRgb(248, 113, 113),
        ErrorFill = Color.FromRgb(200, 40, 40),
        ErrorForeground = Color.FromRgb(255, 255, 255),
        Success = Color.FromRgb(74, 222, 128),
        Warning = Color.FromRgb(251, 191, 36),
    };
}
