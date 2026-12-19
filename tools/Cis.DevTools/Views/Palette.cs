using Cis.Platform;
using Cis.Text;
using Cis.UI;

namespace Cis.DevTools;

/// <summary>DevTools' colors and fonts. Those that depend on the theme are methods of it, for <c>Themed</c>.</summary>
public static class Palette
{
    /// <summary>Numbers, ids and values: set in a monospaced face where one is installed.</summary>
    public static readonly FontDescription Code = new(["SF Mono", "Menlo", "Courier New"]);

    /// <summary>The size of secondary text: notes, counts, flags, values in the details.</summary>
    public const float SmallSize = 11;

    /// <summary>The height of the toolbar at the top of the window.</summary>
    public const float ToolbarHeight = 40;

    /// <summary>The height of the strips over the panes, the same whether they hold buttons or only words.</summary>
    public const float HeaderHeight = 30;

    /// <summary>The height of a row of the element tree and of the lists in the lower pane.</summary>
    public const float RowHeight = 20;

    /// <summary>
    /// DevTools' theme for the system's appearance: the framework's colors, made dense as developer tools are
    /// (smaller type, tighter controls).
    /// </summary>
    public static Theme ThemeFor(ColorScheme scheme) => scheme == ColorScheme.Dark ? s_dark : s_light;

    /// <summary>
    /// DevTools' theme for the system's appearance and what the user asks of contrast: the dense theme
    /// (<see cref="ThemeFor(ColorScheme)"/>) with more contrast while the user asks for more, or its type and metrics in
    /// the colors of the system's high contrast theme while one is on (<see cref="Theme.WithContrast"/>). The same
    /// instance for the same arguments, so the window given it again draws nothing anew; a high contrast theme's as
    /// long as no other colors were asked for since.
    /// </summary>
    public static Theme ThemeFor(ColorScheme scheme, ContrastPreference contrast)
    {
        if (contrast.Colors is { } colors)
        {
            if (s_highContrast is { } made && made.Colors == colors) return made.Theme;
            var theme = s_light.WithContrast(contrast);
            s_highContrast = new HighContrastTheme(colors, theme);
            return theme;
        }
        if (contrast.IsIncreased) return scheme == ColorScheme.Dark ? s_darkIncreased : s_lightIncreased;
        return ThemeFor(scheme);
    }

    private static readonly Theme s_light = Dense(Theme.Light);

    private static readonly Theme s_dark = Dense(Theme.Dark);

    private static readonly Theme s_lightIncreased = s_light.WithIncreasedContrast();

    private static readonly Theme s_darkIncreased = s_dark.WithIncreasedContrast();

    // The high contrast theme made last, for the colors it was made from: the system's change seldom. A reference, so
    // that a window on another thread reads it whole.
    private static HighContrastTheme? s_highContrast;

    private sealed record HighContrastTheme(HighContrastColors Colors, Theme Theme);

    private static Theme Dense(Theme theme) => theme with
    {
        FontSize = 12,
        TitleFontSize = 13,
        ControlPadding = new Thickness(8, 3),
        ControlCornerRadius = 5,
        ScrollBarWidth = 5,
    };

    public static bool IsDark(Theme theme) => theme.ColorScheme == ColorScheme.Dark;

    // Where the user asks for more contrast, DevTools' own colors keep what the theme's keep: text in a color of its own
    // reads at 4.5:1 and a mark or a line that has to be seen at 3:1 on the theme's surfaces (Theme.EnsureContrast), its
    // tints are twice as opaque. In a high contrast theme of the system's (Theme.HighContrastColors) they give way to the
    // theme's: text is the theme's text, grounds its window, and only the system's colors that read on its window tell
    // marks apart.

    /// <summary>Whether <paramref name="theme"/> is in the colors of a high contrast theme of the system's.</summary>
    public static bool IsHighContrast(Theme theme) => theme.HighContrastColors is not null;

    /// <summary><paramref name="own"/> as text of DevTools' own color in <paramref name="theme"/>: the theme's text in a high contrast theme.</summary>
    private static Color Text(Theme theme, Color own) =>
        IsHighContrast(theme) ? theme.Foreground : theme.HasIncreasedContrast ? theme.EnsureContrast(own, 4.5f) : own;

    /// <summary><paramref name="own"/> as a mark that has to be seen (a dot, a bar, a chart's line), or <paramref name="system"/> in a high contrast theme.</summary>
    private static Color Mark(Theme theme, Color own, Color system) =>
        IsHighContrast(theme) ? system : theme.HasIncreasedContrast ? theme.EnsureContrast(own, 3) : own;

    /// <summary>A tint over the ground, twice as opaque where the user asks for more contrast, as the theme's are; none in a high contrast theme.</summary>
    private static Color Tint(Theme theme, Color own) =>
        IsHighContrast(theme) ? Colors.Transparent : theme.HasIncreasedContrast ? own.WithAlpha(MathF.Min(1, own.A * 2)) : own;

    /// <summary>
    /// <paramref name="color"/> as a row of a list or a tree draws its text, <paramref name="selected"/> or not: over a
    /// selection in a color of its own (a high contrast theme's highlight), in the selection's text color
    /// (<see cref="Theme.SelectionForeground"/>), as text in any other color wouldn't read on it.
    /// </summary>
    public static Color OnRow(Theme theme, Color color, bool selected) => selected && theme.SelectionForeground is { } over ? over : color;

    /// <summary>The toolbar's and the panes' headers' ground: the theme's muted tone, a shade off the panes.</summary>
    public static Color Bar(Theme theme) => theme.Muted;

    /// <summary>The lines between parts of the window.</summary>
    public static Color Separator(Theme theme) => theme.Border;

    // The element tree's words, colored as the markup of a web inspector: the type as a tag, the name as a string.

    /// <summary>An element's type.</summary>
    public static Color TypeName(Theme theme) => Text(theme, IsDark(theme) ? Color.FromRgb(252, 95, 163) : Color.FromRgb(155, 35, 147));

    /// <summary>An element's name, quoted.</summary>
    public static Color NameText(Theme theme) => Text(theme, IsDark(theme) ? Color.FromRgb(252, 106, 93) : Color.FromRgb(196, 26, 22));

    /// <summary>The connection made: a green dot; the theme's text in a high contrast theme.</summary>
    public static Color Connected(Theme theme) => Mark(theme, Color.FromRgb(52, 199, 89), theme.Foreground);

    /// <summary>The connection waited for: an orange dot; the theme's disabled text in a high contrast theme, as nothing is connected.</summary>
    public static Color Waiting(Theme theme) => Mark(theme, Color.FromRgb(255, 159, 10), theme.DisabledForeground);

    // The box model's layers, as browsers' developer tools color them; in a high contrast theme each on the window, told
    // apart by its edge.
    public static Color MarginBox(Theme theme) => Layer(theme, IsDark(theme) ? Color.FromRgb(92, 70, 40) : Color.FromRgb(249, 204, 157));

    public static Color BorderBox(Theme theme) => Layer(theme, IsDark(theme) ? Color.FromRgb(90, 84, 46) : Color.FromRgb(253, 221, 155));

    public static Color PaddingBox(Theme theme) => Layer(theme, IsDark(theme) ? Color.FromRgb(56, 80, 50) : Color.FromRgb(195, 208, 139));

    public static Color ContentBox(Theme theme) => Layer(theme, IsDark(theme) ? Color.FromRgb(42, 72, 100) : Color.FromRgb(139, 182, 194));

    private static Color Layer(Theme theme, Color own) => IsHighContrast(theme) ? theme.Background : own;

    /// <summary>
    /// The edge of each of the box model's layers: a faint shade of its own color, the text on the layers (which reads
    /// on all of them) where the user asks for more contrast, the theme's lines in a high contrast theme.
    /// </summary>
    public static Color BoxEdge(Theme theme) =>
        IsHighContrast(theme) ? theme.Border : theme.HasIncreasedContrast ? OnBox(theme) : IsDark(theme) ? new Color(0, 0, 0, 0.35f) : new Color(0, 0, 0, 0.14f);

    /// <summary>
    /// The width of the content's edge in the box model: none on its own color, the theme's line in a high contrast
    /// theme, where it is on the window as the layers around it are.
    /// </summary>
    public static float ContentEdgeWidth(Theme theme) => IsHighContrast(theme) ? 1 : 0;

    /// <summary>The text on the box model's layers, dark on their light colors and light on their dark ones; the theme's text in a high contrast theme.</summary>
    public static Color OnBox(Theme theme) =>
        IsHighContrast(theme) ? theme.Foreground : IsDark(theme) ? Color.FromRgb(235, 235, 240) : Color.FromRgb(30, 30, 34);

    /// <summary>How much of <see cref="OnBox"/> a layer's name shows: quieter than the sizes, but whole where the user asks for more contrast.</summary>
    public static float LayerNameOpacity(Theme theme) => theme.HasIncreasedContrast ? 1 : 0.75f;

    // A frame's parts in the timeline; in a high contrast theme the system's colors that read on its window, each its own.
    public static Color Before(Theme theme) => Mark(theme, Color.FromRgb(175, 82, 222), theme.Link);

    public static Color Layout(Theme theme) => Mark(theme, Color.FromRgb(10, 132, 255), theme.Accent);

    public static Color Compose(Theme theme) => Mark(theme, Color.FromRgb(48, 176, 90), theme.Foreground);

    public static Color Rest(Theme theme) => Mark(theme, IsDark(theme) ? Color.FromRgb(110, 110, 118) : Color.FromRgb(170, 170, 178), theme.DisabledForeground);

    /// <summary>The line at a frame's budget at 60 Hz, and the words saying frames were left out: a warning's red.</summary>
    public static Color Budget(Theme theme) => Text(theme, Color.FromRgb(255, 69, 58));

    /// <summary>The mark on what the app wrote to standard error, and the ground of its row; a warning's red.</summary>
    public static Color ErrorText(Theme theme) =>
        IsHighContrast(theme) ? theme.Error : Text(theme, IsDark(theme) ? Color.FromRgb(255, 120, 110) : Color.FromRgb(200, 30, 30));

    public static Color ErrorRow(Theme theme) => Tint(theme, IsDark(theme) ? new Color(1, 0.35f, 0.3f, 0.09f) : new Color(1, 0.23f, 0.19f, 0.055f));

    /// <summary>The row clicked in a list that isn't a tree.</summary>
    public static Color Selection(Theme theme) => theme.Selection;

    /// <summary>The cards of the performance pane, a shade off the pane; the window in a high contrast theme, edged as they are.</summary>
    public static Color Card(Theme theme) => IsHighContrast(theme) ? theme.Background : IsDark(theme) ? Color.FromRgb(38, 38, 42) : Color.FromRgb(250, 250, 251);

    // The charts' series: one color for each measure, and a second for the second line of a chart. Each chart has a card
    // of its own, named, so in a high contrast theme its series is the theme's text, and a second line its link color.
    public static Color CpuSeries(Theme theme) => Series(theme, Color.FromRgb(10, 132, 255));

    public static Color MemorySeries(Theme theme) => Series(theme, Color.FromRgb(175, 82, 222));

    public static Color HeapSeries(Theme theme) => Mark(theme, Color.FromRgb(255, 159, 10), theme.Link);

    public static Color AllocationSeries(Theme theme) => Series(theme, Color.FromRgb(48, 176, 90));

    public static Color WaitSeries(Theme theme) => Series(theme, Color.FromRgb(255, 69, 58));

    public static Color FpsSeries(Theme theme) => Series(theme, Color.FromRgb(90, 200, 250));

    public static Color ThreadSeries(Theme theme) => Series(theme, Color.FromRgb(142, 142, 147));

    private static Color Series(Theme theme, Color own) => Mark(theme, own, theme.Foreground);

    /// <summary>
    /// A chart's grid lines: faint; the theme's lines where the user asks for more contrast; its disabled text color in
    /// a high contrast theme, quieter than the series in its text color.
    /// </summary>
    public static Color Grid(Theme theme) =>
        IsHighContrast(theme) ? theme.DisabledForeground : theme.HasIncreasedContrast ? theme.Border : IsDark(theme) ? new Color(1, 1, 1, 0.08f) : new Color(0, 0, 0, 0.07f);
}
