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

    /// <summary>
    /// Links (<see cref="UI.Link"/>): <see cref="Accent"/> unless set, so a theme in another accent has its links in it
    /// too. A high contrast theme of the system's sets the system's link color.
    /// </summary>
    public Color Link
    {
        get => _link ?? Accent;
        init => _link = value;
    }

    private readonly Color? _link;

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
    /// What is drawn over a selection, if not what is drawn there otherwise: null (as in <see cref="Light"/> and
    /// <see cref="Dark"/>, whose selections are tints the text reads through) leaves text over <see cref="Selection"/>,
    /// <see cref="InactiveSelection"/> and <see cref="SelectedFill"/> as it is. Set, selected text, and the text and
    /// icons of a selected row of a list, a tree or a sidebar's navigation, are drawn in it instead (secondary text
    /// too), as a selection in another color needs: a high contrast theme of the system's fills selections with its
    /// highlight color, which only the highlight's text color reads on.
    /// </summary>
    public Color? SelectionForeground { get; init; }

    /// <summary>
    /// Whether the theme was made for more contrast than the standard look has (<see cref="WithIncreasedContrast"/>,
    /// <see cref="HighContrast"/>), which making it again then leaves as it is.
    /// </summary>
    public bool HasIncreasedContrast { get; init; }

    /// <summary>
    /// The colors of the system's high contrast theme this theme is drawn in (<see cref="HighContrast"/>, or an app's
    /// theme made with <see cref="WithContrast"/> while one is on), or null for a theme in colors of its own. While it is
    /// set, an app's own colors defer to the theme's, as each role is the system's color for it and nothing else pairs
    /// with them: the app's text colors (a tag's, a list's) are <see cref="Foreground"/> or <see cref="Link"/>, its
    /// tones and tints of surfaces are <see cref="Background"/> or <see cref="SelectedFill"/>, edged in
    /// <see cref="Border"/> where only the tone told them apart. A theme made from it with <c>with</c> keeps it; set it
    /// to null when giving such a theme colors of its own.
    /// </summary>
    public HighContrastColors? HighContrastColors { get; init; }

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
    /// The theme a window that follows the system shows, for its appearance (<paramref name="scheme"/>) and what the user
    /// asks of contrast (<paramref name="contrast"/>): a high contrast theme in the system's colors while one is on
    /// (<see cref="HighContrast"/>, light or dark as they are, whatever the appearance), <see cref="Light"/> or
    /// <see cref="Dark"/> with more contrast (<see cref="WithIncreasedContrast"/>) while the user asks for more, else
    /// <see cref="Light"/> or <see cref="Dark"/>. The same instance for the same arguments, so a window given it again
    /// draws nothing anew; a high contrast theme's as long as no other colors were asked for since.
    /// </summary>
    public static Theme For(ColorScheme scheme, ContrastPreference contrast) =>
        contrast.Colors is { } colors ? HighContrast(colors)
        : contrast.IsIncreased ? (scheme == ColorScheme.Dark ? s_darkIncreasedContrast : s_lightIncreasedContrast)
        : For(scheme);

    /// <summary>
    /// A high contrast theme in the colors of the system's (a Windows contrast theme): <see cref="Light"/>'s type and
    /// metrics, its colors the system's (see <see cref="WithContrast"/>). Light or dark (<see cref="ColorScheme"/>) as
    /// <paramref name="colors"/> are. The same instance for the same colors, as long as no other colors were asked for
    /// since.
    /// </summary>
    public static Theme HighContrast(HighContrastColors colors)
    {
        if (s_highContrast is { } made && made.Colors == colors) return made.Theme;
        var theme = Light.InHighContrast(colors);
        s_highContrast = new HighContrastTheme(colors, theme);
        return theme;
    }

    /// <summary>
    /// This theme for what the user asks of contrast: in the system's colors while a high contrast theme is on (its
    /// type and metrics kept), with more contrast (<see cref="WithIncreasedContrast"/>) while the user asks for more,
    /// else this theme. For an app's own theme to follow the user as the system's does:
    /// <c>Window(..., theme: (scheme, contrast) =&gt; mine.For(scheme).WithContrast(contrast))</c>.
    /// </summary>
    /// <remarks>
    /// In the system's colors, each role is drawn in the color the system gives it: text, secondary text, lines and the
    /// focus ring in its window text color on its window color (every surface, as the system's themes have no tones of
    /// their own), links in its link color, what is disabled in its gray text color, controls in its button colors, the
    /// accent and every selection in its highlight color with the highlight's text over it
    /// (<see cref="SelectionForeground"/>). Nothing is translucent but what the pointer adds to a control, a tint of the
    /// text color, and nothing has a shadow. The errors', warnings' and successes' colors are the text color: a system's
    /// high contrast theme has none of its own, so what is wrong is told by words and icons. A destructive button is
    /// filled with the text color, the window color on it, apart from the accent's highlight.
    /// </remarks>
    public Theme WithContrast(ContrastPreference contrast) =>
        contrast.Colors is { } colors ? InHighContrast(colors)
        : contrast.IsIncreased ? WithIncreasedContrast()
        : this;

    /// <summary>
    /// This theme with more contrast, for a user who asked for it (macOS's Increase contrast): its lines, outlines and
    /// quieter texts made stronger by mixing them towards <see cref="Foreground"/> until they reach a contrast ratio on
    /// <see cref="Background"/>, <see cref="Surface"/> and <see cref="Muted"/> (WCAG 2's, a translucent color first
    /// composited over each), its tints deepened, and its focus ring solid. The rest (the backgrounds, the text and
    /// accent colors, which already read, the type and metrics) stays. A theme that already has more contrast
    /// (<see cref="HasIncreasedContrast"/>) is returned as it is.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><see cref="SecondaryForeground"/> reaches 7:1, what WCAG asks of body text at its stricter level.</item>
    /// <item><see cref="ControlBorder"/> reaches 4.5:1, so what can be acted on stands out from what only separates.</item>
    /// <item><see cref="Border"/>, <see cref="DisabledForeground"/> and <see cref="ScrollThumb"/> reach 3:1, what WCAG asks of the parts of controls and of graphics.</item>
    /// <item><see cref="SelectedFill"/>, <see cref="ControlFillHover"/>, <see cref="ControlFillPressed"/>, <see cref="ScrollTrack"/> and <see cref="InactiveSelection"/> are twice as opaque.</item>
    /// <item><see cref="FocusRing"/> is opaque.</item>
    /// </list>
    /// </remarks>
    public Theme WithIncreasedContrast()
    {
        if (HasIncreasedContrast) return this;
        return this with
        {
            HasIncreasedContrast = true,
            SecondaryForeground = Strengthened(SecondaryForeground, 7f),
            ControlBorder = Strengthened(ControlBorder, 4.5f),
            Border = Strengthened(Border, 3f),
            DisabledForeground = Strengthened(DisabledForeground, 3f),
            ScrollThumb = Strengthened(ScrollThumb, 3f),
            SelectedFill = Deepened(SelectedFill),
            ControlFillHover = Deepened(ControlFillHover),
            ControlFillPressed = Deepened(ControlFillPressed),
            ScrollTrack = Deepened(ScrollTrack),
            InactiveSelection = Deepened(InactiveSelection),
            FocusRing = FocusRing.WithAlpha(1),
        };
    }

    /// <summary>This theme's type and metrics in the colors of a system's high contrast theme (see <see cref="WithContrast"/>).</summary>
    private Theme InHighContrast(HighContrastColors colors)
    {
        var text = colors.WindowText;
        // The control's face where the window's text reads on it, as the system's themes have it; otherwise the window's,
        // as the text on controls is the window's here.
        var face = Color.ContrastRatio(text, colors.ButtonFace) >= 4.5f ? colors.ButtonFace : colors.Window;
        return this with
        {
            ColorScheme = colors.IsDark ? ColorScheme.Dark : ColorScheme.Light,
            HasIncreasedContrast = true,
            HighContrastColors = colors,
            Background = colors.Window,
            Surface = colors.Window,
            Muted = colors.Window,
            Foreground = text,
            SecondaryForeground = text,
            DisabledForeground = colors.GrayText,
            Accent = colors.Highlight,
            AccentForeground = colors.HighlightText,
            Link = colors.HotLight,
            Border = text,
            ControlBorder = colors.ButtonText,
            ControlShadow = null,
            PopupShadow = default,
            SelectedFill = colors.Highlight,
            ControlFill = face,
            ControlFillHover = text.WithAlpha(0.2f),
            ControlFillPressed = text.WithAlpha(0.32f),
            ControlFillDisabled = face,
            FocusRing = text,
            ScrollThumb = colors.ButtonText,
            ScrollTrack = face,
            Selection = colors.Highlight,
            InactiveSelection = colors.Highlight,
            SelectionForeground = colors.HighlightText,
            Error = text,
            ErrorFill = text,
            ErrorForeground = colors.Window,
            Success = text,
            Warning = text,
        };
    }

    /// <summary>
    /// <paramref name="color"/>, or the nearest mix of it towards <see cref="Foreground"/> that reaches
    /// <paramref name="least"/> as a contrast ratio on each of <see cref="Background"/>, <see cref="Surface"/> and
    /// <see cref="Muted"/>, composited over each.
    /// </summary>
    private Color Strengthened(Color color, float least)
    {
        const float Step = 1f / 256;
        var toward = Foreground.WithAlpha(1);
        for (var t = 0f; t < 1; t += Step)
        {
            var mixed = Color.Lerp(color, toward, t);
            if (Reads(mixed, least)) return mixed;
        }
        return toward;
    }

    private bool Reads(Color color, float least)
    {
        foreach (var surface in (ReadOnlySpan<Color>)[Background, Surface, Muted])
        {
            if (Color.ContrastRatio(surface.Over(color), surface) < least) return false;
        }
        return true;
    }

    /// <summary>
    /// <paramref name="color"/> made as much lighter or darker as it takes to reach <paramref name="ratio"/> as a
    /// contrast ratio (WCAG 2's) on <see cref="Background"/>, <see cref="Surface"/> and <see cref="Muted"/>, keeping its
    /// hue and saturation, as <see cref="WithAccent"/> fits an accent: for an app's own colors to keep the contrast the
    /// theme keeps where the user asks for more (<see cref="HasIncreasedContrast"/>), text in a color of the app's at
    /// 4.5:1, a mark or a line that has to be seen at 3:1 (the ratios <see cref="WithIncreasedContrast"/> gives its
    /// own). A color that already reaches it, composited over each surface, is returned as it is; one that doesn't is
    /// made opaque, and where no lightness reaches it on every surface it is <see cref="Foreground"/>.
    /// </summary>
    public Color EnsureContrast(Color color, float ratio)
    {
        if (Reads(color, ratio)) return color;
        return NearestInLightness(color.WithAlpha(1), (Theme: this, Ratio: ratio), static (fit, candidate) => fit.Theme.Reads(candidate, fit.Ratio))
            ?? Foreground.WithAlpha(1);
    }

    /// <summary>A tint twice as opaque as <paramref name="tint"/>, at most opaque.</summary>
    private static Color Deepened(Color tint) => tint.WithAlpha(MathF.Min(1, tint.A * 2));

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
    private Color FitAccent(Color accent) => NearestInLightness(accent, this, static (theme, candidate) => theme.KeepsContrast(candidate)) ?? Accent;

    /// <summary>
    /// <paramref name="color"/> if it <paramref name="fits"/>, else the nearest in lightness to it with the same hue and
    /// saturation that does (opaque); null if none does.
    /// </summary>
    private static Color? NearestInLightness<TState>(Color color, TState state, Func<TState, Color, bool> fits)
    {
        if (fits(state, color)) return color;
        var (hue, saturation, lightness) = ToHsl(color);
        // Outwards from its lightness, a step at a time either way: the first that fits is the nearest.
        const float Step = 1f / 512;
        for (var d = Step; d <= 1; d += Step)
        {
            foreach (var l in (ReadOnlySpan<float>)[lightness - d, lightness + d])
            {
                if (l is < 0 or > 1) continue;
                var candidate = Color.FromHsl(hue, saturation, l);
                if (fits(state, candidate)) return candidate;
            }
        }
        return null;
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

    // Made after Light and Dark, which they are made from.
    private static readonly Theme s_lightIncreasedContrast = Light.WithIncreasedContrast();
    private static readonly Theme s_darkIncreasedContrast = Dark.WithIncreasedContrast();

    // The high contrast theme made last, for the colors it was made from: the system's change seldom.
    private static HighContrastTheme? s_highContrast;

    private sealed record HighContrastTheme(HighContrastColors Colors, Theme Theme);
}
