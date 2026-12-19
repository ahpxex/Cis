using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// What the user asks of contrast: the themes made for it (a high contrast theme in the system's colors, the light and
/// dark themes with more contrast), a window's theme following it, and what is drawn over a selection in a theme whose
/// selection is in another color.
/// </summary>
public class ContrastTests
{
    public static readonly TheoryData<string> SystemThemes = new(ContrastThemes.ByName.Keys);

    private static readonly IReadOnlyDictionary<string, HighContrastColors> s_systemThemes = ContrastThemes.ByName;

    private static HighContrastColors Black => ContrastThemes.Black;

    /// <summary>
    /// Each role of a high contrast theme takes the system's color for it, so everything drawn is drawn on what the
    /// system pairs it with; and so what has to be seen (text, secondary and disabled text, links, the accent and
    /// selections with what is on them, the focus ring, control outlines) reads as the system's themes make it read.
    /// </summary>
    [Theory]
    [MemberData(nameof(SystemThemes))]
    public void A_high_contrast_theme_draws_each_role_in_the_systems_color_for_it(string name)
    {
        var colors = s_systemThemes[name];
        var theme = Theme.HighContrast(colors);
        Assert.True(theme.HasIncreasedContrast);
        Assert.Equal(colors.IsDark ? ColorScheme.Dark : ColorScheme.Light, theme.ColorScheme);
        // One background: the system's themes have no tones of their own.
        Assert.All([theme.Background, theme.Surface, theme.Muted], c => Assert.Equal(colors.Window, c));
        Assert.All([theme.Foreground, theme.SecondaryForeground, theme.Border, theme.FocusRing, theme.Error, theme.Success, theme.Warning],
            c => Assert.Equal(colors.WindowText, c));
        Assert.Equal(colors.GrayText, theme.DisabledForeground);
        Assert.Equal(colors.HotLight, theme.Link);
        Assert.Equal(colors.ButtonText, theme.ControlBorder);
        Assert.All([theme.Accent, theme.Selection, theme.InactiveSelection, theme.SelectedFill], c => Assert.Equal(colors.Highlight, c));
        Assert.All([theme.AccentForeground, theme.SelectionForeground!.Value], c => Assert.Equal(colors.HighlightText, c));
        Assert.Null(theme.ControlShadow);
        Assert.False(theme.PopupShadow.IsVisible);
        // Nothing is translucent but what the pointer adds, which is a tint of the text.
        Assert.All([theme.Background, theme.Foreground, theme.Accent, theme.ControlFill, theme.ControlFillDisabled, theme.FocusRing, theme.Selection,
            theme.InactiveSelection, theme.SelectedFill, theme.ScrollThumb, theme.ScrollTrack, theme.ErrorFill], c => Assert.True(c.IsOpaque, $"{c}"));

        static void Reads(Color over, Color under, float least, string what)
        {
            var ratio = Color.ContrastRatio(over, under);
            Assert.True(ratio >= least, $"{what}: {over} on {under}, {ratio:0.00}");
        }
        Reads(theme.Foreground, theme.Background, 7, "text");
        Reads(theme.SecondaryForeground, theme.Background, 7, "secondary text");
        Reads(theme.Link, theme.Background, 4.5f, "links");
        Reads(theme.DisabledForeground, theme.Background, 3, "disabled text");
        Reads(theme.AccentForeground, theme.Accent, 4.5f, "what is drawn on the accent");
        Reads(theme.SelectionForeground!.Value, theme.Selection, 4.5f, "selected text");
        Reads(theme.ErrorForeground, theme.ErrorFill, 4.5f, "what is drawn on a destructive button");
        Reads(theme.FocusRing, theme.Background, 7, "the focus ring");
        Reads(theme.ControlBorder, theme.ControlFill, 3, "a control's outline");
        Reads(theme.Foreground, theme.ControlFill, 4.5f, "text on a control");
        Reads(theme.Border, theme.Background, 3, "lines");
        // Hovered and pressed, the controls' text still reads.
        Reads(theme.Foreground, theme.ControlFill.Over(theme.ControlFillPressed), 4.5f, "text on a pressed control");
    }

    [Fact]
    public void A_high_contrast_theme_is_made_once_for_the_same_colors_and_keeps_an_apps_type_and_metrics()
    {
        Assert.Same(Theme.HighContrast(Black), Theme.HighContrast(Black));
        Assert.Same(Theme.HighContrast(Black), Theme.For(ColorScheme.Light, ContrastPreference.HighContrast(Black)));
        Assert.Same(Theme.HighContrast(Black), Theme.For(ColorScheme.Dark, ContrastPreference.HighContrast(Black)));
        var white = Theme.HighContrast(s_systemThemes["White"]);
        Assert.NotEqual(Theme.HighContrast(Black), white);
        Assert.Equal(Theme.Light.FontSize, white.FontSize);

        // An app's theme in the system's colors keeps its own type and metrics.
        var large = Theme.Light with { FontSize = 18, ControlCornerRadius = 2 };
        var mine = large.WithContrast(ContrastPreference.HighContrast(Black));
        Assert.Equal(18, mine.FontSize);
        Assert.Equal(2, mine.ControlCornerRadius);
        Assert.Equal(Theme.HighContrast(Black) with { FontSize = 18, ControlCornerRadius = 2 }, mine);
        Assert.Same(large, large.WithContrast(ContrastPreference.Standard));
    }

    /// <summary>
    /// More contrast without the system's colors: the light and dark themes' lines, outlines and quieter texts reach
    /// their ratios on every surface, the tints deepen, the focus ring is solid, and the text and accent colors, which
    /// read already, stay. Made again, it is the same.
    /// </summary>
    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void The_light_and_dark_themes_with_more_contrast_reach_their_ratios_on_every_surface(ColorScheme scheme)
    {
        var standard = Theme.For(scheme);
        var theme = Theme.For(scheme, ContrastPreference.Increased);
        Assert.Same(theme, Theme.For(scheme, ContrastPreference.Increased));
        Assert.Equal(standard.WithIncreasedContrast(), theme);
        Assert.True(theme.HasIncreasedContrast);
        Assert.False(standard.HasIncreasedContrast);
        Assert.Same(theme, theme.WithIncreasedContrast());
        Assert.Same(theme, theme.WithContrast(ContrastPreference.Increased));
        Assert.Equal(scheme, theme.ColorScheme);
        Assert.Null(theme.SelectionForeground);

        foreach (var (name, color, least) in new[]
        {
            ("Foreground", theme.Foreground, 7f), ("SecondaryForeground", theme.SecondaryForeground, 7f), ("ControlBorder", theme.ControlBorder, 4.5f),
            ("Border", theme.Border, 3f), ("DisabledForeground", theme.DisabledForeground, 3f), ("ScrollThumb", theme.ScrollThumb, 3f),
            ("Accent", theme.Accent, 4.5f), ("Error", theme.Error, 4.5f),
        })
        {
            foreach (var surface in new[] { theme.Background, theme.Surface, theme.Muted })
            {
                var ratio = Color.ContrastRatio(surface.Over(color), surface);
                Assert.True(ratio >= least, $"{name} {color} on {surface}: {ratio:0.00}");
            }
        }
        // Each is stronger than the standard theme's, and only as much as it takes: the step before falls short.
        Assert.True(Color.ContrastRatio(theme.SecondaryForeground, theme.Background) > Color.ContrastRatio(standard.SecondaryForeground, standard.Background));
        Assert.True(Color.ContrastRatio(theme.Border, theme.Background) > Color.ContrastRatio(standard.Border, standard.Background));
        Assert.Equal(1, theme.FocusRing.A);
        Assert.Equal(MathF.Min(1, standard.SelectedFill.A * 2), theme.SelectedFill.A);
        Assert.Equal(MathF.Min(1, standard.ControlFillHover.A * 2), theme.ControlFillHover.A);
        Assert.Equal(standard.Background, theme.Background);
        Assert.Equal(standard.Foreground, theme.Foreground);
        Assert.Equal(standard.Accent, theme.Accent);
        Assert.Equal(standard.Selection, theme.Selection);

        // An app's theme in its own accent keeps it.
        var purple = standard.WithAccent(Color.FromRgb(0x95, 0x3D, 0x96));
        Assert.Equal(purple.Accent, purple.WithIncreasedContrast().Accent);
        Assert.Equal(purple.Accent, purple.WithIncreasedContrast().Link);
    }

    [Fact]
    public void Links_take_the_accent_unless_given_their_own_color()
    {
        Assert.Equal(Theme.Light.Accent, Theme.Light.Link);
        var green = Theme.Light with { Accent = Color.FromRgb(0, 120, 0) };
        Assert.Equal(green.Accent, green.Link);
        var own = Theme.Light with { Link = Color.FromRgb(120, 0, 120) };
        Assert.Equal(Color.FromRgb(120, 0, 120), (own with { Accent = Color.FromRgb(0, 120, 0) }).Link);
        Assert.NotEqual(Theme.Light, own);
    }

    /// <summary>
    /// A theme in a high contrast theme's colors says which, so an app's own colors can defer to the theme's: the
    /// system's theme and an app's own made with them, kept through <c>with</c>; the light and dark themes, and theirs
    /// with more contrast, are in colors of their own.
    /// </summary>
    [Fact]
    public void A_theme_in_a_high_contrast_themes_colors_says_which()
    {
        Assert.Equal(Black, Theme.HighContrast(Black).HighContrastColors);
        Assert.Equal(Black, Theme.For(ColorScheme.Light, ContrastPreference.HighContrast(Black)).HighContrastColors);
        var mine = (Theme.Dark with { FontSize = 18 }).WithContrast(ContrastPreference.HighContrast(ContrastThemes.White));
        Assert.Equal(ContrastThemes.White, mine.HighContrastColors);
        Assert.Equal(ContrastThemes.White, (mine with { TitleFontSize = 30 }).HighContrastColors);
        Assert.All([Theme.Light, Theme.Dark, Theme.For(ColorScheme.Light, ContrastPreference.Increased), Theme.For(ColorScheme.Dark, ContrastPreference.Increased),
            Theme.Light.WithContrast(ContrastPreference.Standard)], theme => Assert.Null(theme.HighContrastColors));
    }

    /// <summary>
    /// An app's color made to reach a contrast ratio on a theme's surfaces keeps its hue and saturation and changes only
    /// as much lightness as it takes: darker on a light theme, lighter on a dark one; one that reaches it already is
    /// left as it is, translucent or not.
    /// </summary>
    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void An_apps_color_is_made_to_reach_a_contrast_ratio_on_the_themes_surfaces(ColorScheme scheme)
    {
        var theme = Theme.For(scheme, ContrastPreference.Increased);
        var dark = scheme == ColorScheme.Dark;
        // A yellow that reads on neither as text, and a deep blue that doesn't on the dark one.
        foreach (var (color, ratio) in new[] { (Color.FromRgb(240, 186, 0), 4.5f), (Color.FromRgb(240, 186, 0), 3f), (Color.FromRgb(36, 54, 92), 4.5f) })
        {
            var made = theme.EnsureContrast(color, ratio);
            foreach (var surface in new[] { theme.Background, theme.Surface, theme.Muted })
            {
                Assert.True(Color.ContrastRatio(made, surface) >= ratio, $"{made} on {surface}: {Color.ContrastRatio(made, surface):0.00}");
            }
            if (made == color) continue;
            Assert.True(made.IsOpaque);
            var (hue, saturation) = HueAndSaturation(color);
            var (madeHue, madeSaturation) = HueAndSaturation(made);
            Assert.Equal(hue, madeHue, 1);
            Assert.Equal(saturation, madeSaturation, 0.02f);
            Assert.Equal(dark, made.RelativeLuminance > color.RelativeLuminance);
            // Only as much as it takes: a little less change falls short.
            var less = Color.Lerp(color, made, 0.97f);
            Assert.False(new[] { theme.Background, theme.Surface, theme.Muted }.All(s => Color.ContrastRatio(less, s) >= ratio), $"{less}");
        }
        // Reaching it already, as text and as a translucent mark.
        Assert.Equal(theme.Foreground, theme.EnsureContrast(theme.Foreground, 7));
        var mark = theme.Foreground.WithAlpha(0.9f);
        Assert.Equal(mark, theme.EnsureContrast(mark, 4.5f));
        // Out of reach on every surface at any lightness, it is the theme's text color.
        Assert.Equal(theme.Foreground, theme.EnsureContrast(Color.FromRgb(128, 128, 128), 20));
    }

    private static (float Hue, float Saturation) HueAndSaturation(Color color)
    {
        var max = MathF.Max(color.R, MathF.Max(color.G, color.B));
        var min = MathF.Min(color.R, MathF.Min(color.G, color.B));
        var delta = max - min;
        var lightness = (max + min) / 2;
        var saturation = lightness > 0.5f ? delta / (2 - max - min) : delta / (max + min);
        var hue = max == color.R ? ((color.G - color.B) / delta) + (color.G < color.B ? 6 : 0)
            : max == color.G ? ((color.B - color.R) / delta) + 2
            : ((color.R - color.G) / delta) + 4;
        return (hue * 60, saturation);
    }

    /// <summary>
    /// A window following the system takes the theme made for what the user asks of contrast, from its first frame and
    /// as it changes, with the appearance; a theme the app set stays; and <see cref="Window.Contrast"/> is trackable.
    /// </summary>
    [Fact]
    public void A_window_following_the_system_takes_the_theme_for_its_contrast_as_it_changes()
    {
        var label = new Label("Text");
        using var ui = new UIHarness(label, new Size(100, 40), new HeadlessOptions { ColorScheme = ColorScheme.Dark, Contrast = ContrastPreference.Increased });
        Assert.Equal(ContrastPreference.Increased, ui.Window.Contrast);
        Assert.Same(Theme.For(ColorScheme.Dark, ContrastPreference.Increased), label.Theme);
        var heard = new List<ContrastPreference>();
        using var watch = new Reactive.Effect(() => heard.Add(ui.Window.Contrast));

        ui.View.SetColorScheme(ColorScheme.Light);
        ui.Frames();
        Assert.Same(Theme.For(ColorScheme.Light, ContrastPreference.Increased), label.Theme);

        var high = ContrastPreference.HighContrast(Black);
        ui.View.SetContrast(high);
        Assert.True(ui.View.IsFrameRequested);
        ui.Frames();
        Assert.Same(Theme.HighContrast(Black), label.Theme);
        Assert.Equal(ColorScheme.Dark, label.Theme.ColorScheme);
        // The system draws its own parts as its theme has them.
        Assert.Null(ui.View.Appearance);
        Assert.Equal<Brush>(Black.WindowText, label.TextBrush);

        ui.View.SetContrast(ContrastPreference.Standard);
        ui.Frames();
        Assert.Same(Theme.Light, label.Theme);
        Assert.Equal([ContrastPreference.Increased, high, ContrastPreference.Standard], heard);

        // A theme of the app's own stays; following again takes the system's at once.
        var own = Theme.Light with { FontSize = 20 };
        ui.Window.Theme = own;
        ui.View.SetContrast(high);
        ui.Frames();
        Assert.Same(own, label.Theme);
        ui.Window.ThemeFollowsSystem = true;
        ui.Frames();
        Assert.Same(Theme.HighContrast(Black), label.Theme);
    }

    /// <summary>An app's theme made from the appearance and the contrast follows both, and the signals it reads.</summary>
    [Fact]
    public void A_window_theme_made_from_the_appearance_and_the_contrast_follows_both()
    {
        var accent = new Signal<Color>(Color.FromRgb(0x95, 0x3D, 0x96));
        var runs = 0;
        Label? label = null;
        using var ui = new UIHarness(Window("Test", size: new Size(100, 40), theme: (scheme, contrast) =>
        {
            runs++;
            return Theme.For(scheme).WithAccent(accent.Value).WithContrast(contrast);
        }, content: () => label = Label("Text")), new HeadlessOptions { ColorScheme = ColorScheme.Light });
        ui.Frames();
        Assert.False(label!.Theme.HasIncreasedContrast);
        Assert.Equal(accent.Peek(), label.Theme.Accent);

        ui.View.SetContrast(ContrastPreference.Increased);
        ui.Frames();
        Assert.True(label.Theme.HasIncreasedContrast);
        Assert.Equal(accent.Peek(), label.Theme.Accent);
        Assert.Equal(Theme.Light.WithAccent(accent.Peek()).WithIncreasedContrast(), label.Theme);

        ui.View.SetContrast(ContrastPreference.HighContrast(Black));
        ui.Frames();
        Assert.Equal(Black.Highlight, label.Theme.Accent);
        // The app set its theme, so the system draws its own parts as the theme is: dark.
        Assert.Equal(ColorScheme.Dark, ui.View.Appearance);

        ui.View.SetContrast(ContrastPreference.Standard);
        accent.Value = Color.FromRgb(0, 0x7A, 0xFF);
        ui.Frames();
        Assert.Equal(Theme.Light.WithAccent(Color.FromRgb(0, 0x7A, 0xFF)), label.Theme);

        // Closed, it runs no more.
        ui.Window.Close();
        var before = runs;
        accent.Value = Colors.Red;
        Assert.Equal(before, runs);
    }

    /// <summary>
    /// In a theme with a selection foreground, what a selected row of a list, a tree or a sidebar shows is drawn in it,
    /// secondary text too, and goes back to its own colors when the row is no longer selected; in a theme without one,
    /// rows keep their colors.
    /// </summary>
    [Fact]
    public void A_selected_row_draws_its_text_in_the_selection_foreground_where_the_theme_has_one()
    {
        var fruits = new ReactiveList<string>(["Apple", "Banana", "Cherry"]);
        var selected = new Signal<string>("Banana");
        var place = new Signal<string>("Inbox");
        var labels = new Dictionary<string, (Label Name, Label Note)>();
        NavigationItem? inbox = null;
        using var ui = new UIHarness(Window("Lists", size: new Size(320, 300), content: () => StackPanel(padding: 8, spacing: 8, content: () =>
        {
            ListBox(fruits, item => StackPanel(orientation: Orientation.Horizontal, spacing: 6, content: () =>
            {
                var name = Label(() => item.Value);
                var note = Label("ripe", style: LabelStyle.Secondary);
                labels[item.Peek()] = (name, note);
            }), selected: selected, rowHeight: 28, height: 100);
            NavigationList(content: () =>
            {
                inbox = NavigationItem(place, "Inbox", "Inbox", count: 3);
                NavigationItem(place, "Sent", "Sent");
            });
        })), new HeadlessOptions { Contrast = ContrastPreference.HighContrast(Black) });
        ui.Frames();
        Assert.Equal<Brush>(Black.HighlightText, labels["Banana"].Name.TextBrush);
        Assert.Equal<Brush>(Black.HighlightText, labels["Banana"].Note.TextBrush);
        Assert.Equal<Brush>(Black.WindowText, labels["Apple"].Name.TextBrush);
        Assert.Equal<Brush>(Black.WindowText, labels["Apple"].Note.TextBrush);
        var inboxLabels = Descendants(inbox!).OfType<Label>().ToList();
        Assert.All(inboxLabels, l => Assert.Equal<Brush>(Black.HighlightText, l.TextBrush));

        selected.Value = "Apple";
        place.Value = "Sent";
        ui.Frames();
        Assert.Equal<Brush>(Black.HighlightText, labels["Apple"].Note.TextBrush);
        Assert.Equal<Brush>(Black.WindowText, labels["Banana"].Name.TextBrush);
        Assert.Equal<Brush>(Black.WindowText, labels["Banana"].Note.TextBrush);
        Assert.All(inboxLabels, l => Assert.Equal<Brush>(Black.WindowText, l.TextBrush));

        // Without one, a selected row's text keeps its colors.
        ui.View.SetContrast(ContrastPreference.Standard);
        ui.Frames();
        Assert.Equal<Brush>(Theme.Light.Foreground, labels["Apple"].Name.TextBrush);
        Assert.Equal<Brush>(Theme.Light.SecondaryForeground, labels["Apple"].Note.TextBrush);
    }

    /// <summary>
    /// Controls in a high contrast theme of the system's, dark (High Contrast Black) and light (High Contrast White):
    /// buttons (standard, accent, disabled, destructive), a focused text box with selected text over the highlight, a
    /// disabled one, check boxes, a switch on and off, radio buttons, a link, secondary and disabled text, a segmented
    /// control, a slider, a progress bar, a list with a selected row and a sidebar's chosen place.
    /// </summary>
    [Theory]
    [InlineData("Black")]
    [InlineData("White")]
    public void Controls_in_a_high_contrast_theme(string name) =>
        Sheet(new HeadlessOptions { Contrast = ContrastPreference.HighContrast(s_systemThemes[name]) }, $"high-contrast-{name.ToLowerInvariant()}");

    /// <summary>The same controls in the light and dark themes with more contrast (macOS's Increase contrast).</summary>
    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void Controls_with_increased_contrast(ColorScheme scheme) =>
        Sheet(new HeadlessOptions { ColorScheme = scheme, Contrast = ContrastPreference.Increased }, $"increased-contrast-{scheme.ToString().ToLowerInvariant()}");

    private static void Sheet(HeadlessOptions options, string snapshot)
    {
        var fruits = new ReactiveList<string>(["Apple", "Banana", "Cherry"]);
        TextBox? typed = null;
        using var ui = new UIHarness(Window("Contrast", sizeToContent: SizeToContent.WidthAndHeight, content: () => StackPanel(padding: 12, spacing: 10, content: () =>
        {
            StackPanel(orientation: Orientation.Horizontal, spacing: 8, content: () =>
            {
                Button("Standard");
                Button("Accent", style: ButtonStyle.Accent);
                Button("Disabled", enabled: false);
                Button("Delete", style: ButtonStyle.Destructive);
            });
            StackPanel(orientation: Orientation.Horizontal, spacing: 8, content: () =>
            {
                typed = TextBox(new Signal<string>("Selected words"), width: 160);
                TextBox(new Signal<string>(""), placeholder: "Disabled", width: 120, enabled: false);
            });
            StackPanel(orientation: Orientation.Horizontal, spacing: 12, content: () =>
            {
                CheckBox(new Signal<bool>(true), "Checked");
                CheckBox(new Signal<bool>(false), "Unchecked");
                CheckBox(new Signal<bool>(true), "On", style: CheckBoxStyle.Switch);
                CheckBox(new Signal<bool>(false), "Off", style: CheckBoxStyle.Switch);
            });
            StackPanel(orientation: Orientation.Horizontal, spacing: 12, content: () =>
            {
                var size = new Signal<string>("Small");
                RadioButton(size, "Small", "Small");
                RadioButton(size, "Large", "Large");
                Link("A link", url: new Uri("https://example.com/"));
                Label("Secondary", style: LabelStyle.Secondary);
                Label("Disabled", enabled: false);
            });
            StackPanel(orientation: Orientation.Horizontal, spacing: 12, content: () =>
            {
                SegmentedControl(new Signal<string>("Week"), ["Day", "Week", "Month"]);
                Slider(new Signal<double>(0.4), width: 100, verticalAlignment: Alignment.Center);
                ProgressBar(0.6, width: 100, verticalAlignment: Alignment.Center);
            });
            StackPanel(orientation: Orientation.Horizontal, spacing: 12, content: () =>
            {
                Card(padding: 4, width: 160, content: () =>
                    ListBox(fruits, item => StackPanel(orientation: Orientation.Horizontal, spacing: 6, content: () =>
                    {
                        Label(() => item.Value);
                        Label("ripe", style: LabelStyle.Secondary);
                    }), selected: new Signal<string>("Banana"), rowHeight: 28, height: 90, accessibilityLabel: "Fruit"));
                NavigationList(width: 160, content: () =>
                {
                    var place = new Signal<string>("Inbox");
                    NavigationItem(place, "Inbox", "Inbox", icon: Icons.Star, count: 3);
                    NavigationItem(place, "Sent", "Sent", icon: Icons.Star);
                });
            });
        })), TestSystemFonts.With(options));
        ui.Frames();
        typed!.Focus();
        typed.Selection = new TextRange(0, 8);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, snapshot);
    }

    private static IEnumerable<Element> Descendants(Element element)
    {
        for (var i = 0; i < element.ChildCount; i++)
        {
            var child = element.GetChild(i);
            yield return child;
            foreach (var below in Descendants(child)) yield return below;
        }
    }
}
