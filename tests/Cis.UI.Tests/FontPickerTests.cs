using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.Text;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Font pickers: a search box, the installed families, their styles, a size and a preview, bound to a font.</summary>
public class FontPickerTests
{
    private static readonly SystemFont s_sourceSans = Installed("SourceSans3-Subset.otf", "Source Sans 3");

    private static SystemFont Installed(string file, string family) =>
        new(TestFonts.Font(file), FontFile.Load(TestFonts.Font(file)).Faces[0].PostScriptName, family);

    /// <summary>Noto Sans in every weight for the interface, Noto Sans Arabic and CJK to fall back on, and Source Sans 3 in one.</summary>
    private static HeadlessOptions Fonts(HeadlessOptions? options = null)
    {
        var with = TestSystemFonts.With(options ?? new HeadlessOptions(), TestSystemFonts.SansWeights);
        return with with { Fonts = [.. with.Fonts, s_sourceSans] };
    }

    private static readonly string[] s_families = ["Noto Sans", "Noto Sans Arabic", "Noto Sans CJK SC", "Source Sans 3"];

    private static IAccessibilityNode Node(UIHarness ui, string label, AccessibilityRole role) => ui.Driver.Find(label, role);

    /// <summary>The text of the list's row for <paramref name="family"/>: the row reads as what it shows.</summary>
    private static IAccessibilityNode Row(UIHarness ui, string family) =>
        ui.Driver.Find(node => node.Role == AccessibilityRole.Text && node.Label == family && node.Parent?.Role == AccessibilityRole.ListItem, $"the row of {family}");

    /// <summary>The families of the rows made, in order, and the one chosen.</summary>
    private static (List<string?> Rows, string? Chosen) Rows(UIHarness ui)
    {
        var rows = new List<string?>();
        string? chosen = null;
        foreach (var item in ui.Driver.FindAll(role: AccessibilityRole.ListItem))
        {
            var children = new List<IAccessibilityNode>();
            item.GetChildren(children);
            var family = children.Count == 1 ? children[0].Label : null;
            rows.Add(family);
            if ((item.States & AccessibilityStates.Selected) != 0) chosen = family;
        }
        return (rows, chosen);
    }

    /// <summary>A picker of its own, with a button before it, its families listed.</summary>
    private static UIHarness Open(Signal<FontChoice> font, List<FontChoice>? changes = null, HeadlessOptions? options = null)
    {
        var ui = new UIHarness(Window("Font", size: new Size(360, 480), content: () => StackPanel(padding: 12, spacing: 10, content: () =>
        {
            Button("Before");
            FontPicker(font, onFontChanged: changes is null ? null : changes.Add);
        })), options ?? Fonts());
        Listed(ui);
        return ui;
    }

    /// <summary>Waits for the picker's families to come from the worker that lists them.</summary>
    private static FontPicker Listed(UIHarness ui)
    {
        var picker = ColorPickerTests.Find<FontPicker>(ui.Window);
        ui.Platform.RunUntil(() => picker.ShownFamilies.Count > 0, frames: true);
        ui.Frames();
        return picker;
    }

    /// <summary>Noto Sans semibold, chosen and focused in its list from the keyboard; Source Sans 3 at a larger size; both themes at 2×.</summary>
    [Fact]
    public void Font_pickers_draw_in_both_themes()
    {
        void Sheet(Theme theme) => StackPanel(orientation: Orientation.Horizontal, spacing: 16, padding: 16, background: theme.Background, theme: theme, content: () =>
        {
            FontPicker(new Signal<FontChoice>(new FontChoice("Noto Sans", 600, false, 18)), accessibilityLabel: $"Heading {theme.ColorScheme}", width: 300);
            FontPicker(new Signal<FontChoice>(new FontChoice("Source Sans 3", 400, false, 40)), previewText: "Aa Bb Cc 123", accessibilityLabel: $"Body {theme.ColorScheme}", width: 300);
        });
        using var ui = new UIHarness(Window("Fonts", sizeToContent: SizeToContent.WidthAndHeight, content: () => StackPanel(content: () =>
        {
            Sheet(Theme.Light);
            Sheet(Theme.Dark);
        })), Fonts(new HeadlessOptions { Scale = 2 }));
        var pickers = new List<FontPicker>();
        var pending = new Stack<Element>([ui.Window.Content!]);
        while (pending.TryPop(out var element))
        {
            if (element is FontPicker picker) pickers.Add(picker);
            for (var i = 0; i < element.ChildCount; i++) pending.Push(element.GetChild(i));
        }
        ui.Platform.RunUntil(() => pickers.TrueForAll(p => p.ShownFamilies.Count > 0), frames: true);
        // The first's list, focused from the keyboard.
        Assert.True(ui.Press(Key.Tab));
        Assert.True(ui.Press(Key.Tab));
        ui.Settle();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "font-pickers");
    }

    [Fact]
    public void It_lists_the_installed_families_and_the_styles_the_family_has()
    {
        var font = new Signal<FontChoice>(new FontChoice("Noto Sans", 700, false, 13));
        using var ui = Open(font);
        var picker = ColorPickerTests.Find<FontPicker>(ui.Window);
        Assert.Equal(s_families, picker.ShownFamilies);
        var (rows, chosen) = Rows(ui);
        Assert.Equal(s_families, rows);
        Assert.Equal("Noto Sans", chosen);
        // The variable font's named instances, by weight.
        Assert.Equal(["Thin", "ExtraLight", "Light", "Regular", "Medium", "SemiBold", "Bold", "ExtraBold", "Black"], picker.StyleNames);
        Assert.Equal("Bold", Node(ui, "Style", AccessibilityRole.PopUpButton).Value);
    }

    [Fact]
    public void Choosing_a_family_keeps_the_nearest_style_and_the_size()
    {
        var font = new Signal<FontChoice>(new FontChoice("Noto Sans", 600, false, 21));
        var changes = new List<FontChoice>();
        using var ui = Open(font, changes);
        var picker = ColorPickerTests.Find<FontPicker>(ui.Window);

        ui.Driver.Click(Row(ui, "Source Sans 3"));
        ui.Frames();
        // Source Sans 3 has one weight here: its regular.
        Assert.Equal(new FontChoice("Source Sans 3", 400, false, 21), font.Value);
        Assert.Equal(["Regular"], picker.StyleNames);
        Assert.Equal("Regular", Node(ui, "Style", AccessibilityRole.PopUpButton).Value);

        // Back to Noto Sans: its regular, the nearest to what Source Sans 3 has.
        ui.Driver.Click(Row(ui, "Noto Sans"));
        ui.Frames();
        Assert.Equal(new FontChoice("Noto Sans", 400, false, 21), font.Value);
        Assert.Equal([new FontChoice("Source Sans 3", 400, false, 21), new FontChoice("Noto Sans", 400, false, 21)], changes);
    }

    [Fact]
    public void Each_part_is_a_stop_for_Tab_and_the_keys_pick_a_family_a_style_and_a_size()
    {
        var font = new Signal<FontChoice>(new FontChoice("Noto Sans", 400, false, 13));
        using var ui = Open(font);
        var stops = new List<string?>();
        for (var i = 0; i < 5; i++)
        {
            Assert.True(ui.Press(Key.Tab));
            stops.Add(ui.Driver.Focused()?.Label);
        }
        Assert.Equal(["Before", "Search fonts", "Family", "Style", "Size"], stops);

        // In the list, Down chooses the next family.
        ui.Press(Key.Tab, KeyModifiers.Shift);
        ui.Press(Key.Tab, KeyModifiers.Shift);
        ui.Press(Key.ArrowDown);
        ui.Press(Key.ArrowDown);
        ui.Press(Key.ArrowDown);
        Assert.Equal(new FontChoice("Source Sans 3", 400, false, 13), font.Value);
        ui.Press(Key.Home);
        Assert.Equal(new FontChoice("Noto Sans", 400, false, 13), font.Value);

        // The style: its menu, Down twice and Enter.
        ui.Press(Key.Tab);
        ui.Press(Key.Space);
        ui.Frames();
        ui.Press(Key.ArrowDown);
        ui.Press(Key.ArrowDown);
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Equal(new FontChoice("Noto Sans", 600, false, 13), font.Value);

        // The size: Up steps a point; typed, it takes on Enter.
        ui.Press(Key.Tab);
        ui.Press(Key.ArrowUp);
        Assert.Equal(new FontChoice("Noto Sans", 600, false, 14), font.Value);
        ui.Driver.Retype("17.5");
        ui.Press(Key.Enter);
        Assert.Equal(new FontChoice("Noto Sans", 600, false, 17.5f), font.Value);
    }

    [Fact]
    public void The_search_finds_families_by_any_part_of_their_names_keeping_the_one_picked()
    {
        var font = new Signal<FontChoice>(new FontChoice("Noto Sans", 400, false, 13));
        using var ui = Open(font);
        var picker = ColorPickerTests.Find<FontPicker>(ui.Window);
        ui.Driver.Click(Node(ui, "Search fonts", AccessibilityRole.TextField));
        ui.Driver.Type("SANS c");
        ui.Frames();
        Assert.Equal(["Noto Sans CJK SC"], picker.ShownFamilies);
        // The one picked isn't among them: nothing is chosen, the font kept.
        Assert.Equal(new FontChoice("Noto Sans", 400, false, 13), font.Value);
        Assert.Null(Rows(ui).Chosen);
        ui.Driver.Click(Row(ui, "Noto Sans CJK SC"));
        ui.Frames();
        Assert.Equal("Noto Sans CJK SC", font.Value.Family);

        // Escape clears the search: every family again, the one picked chosen.
        ui.Driver.Click(Node(ui, "Search fonts", AccessibilityRole.TextField));
        ui.Press(Key.Escape);
        ui.Frames();
        Assert.Equal(s_families, picker.ShownFamilies);
        Assert.Equal("Noto Sans CJK SC", Rows(ui).Chosen);

        ui.Driver.Click(Node(ui, "Search fonts", AccessibilityRole.TextField));
        ui.Driver.Type("Garamond");
        ui.Frames();
        Assert.Empty(picker.ShownFamilies);
    }

    [Fact]
    public void It_binds_both_ways_keeping_a_family_that_isnt_installed_and_showing_the_style_matching_would_choose()
    {
        var font = new Signal<FontChoice>(new FontChoice("Noto Sans", 400, false, 13));
        var changes = new List<FontChoice>();
        using var ui = Open(font, changes);
        var picker = ColorPickerTests.Find<FontPicker>(ui.Window);

        // A weight no instance has shows the nearest; the font stays as the app set it.
        font.Value = new FontChoice("Noto Sans", 550, false, 13);
        ui.Frames();
        Assert.Equal("Medium", Node(ui, "Style", AccessibilityRole.PopUpButton).Value);
        Assert.Equal(550, picker.Font.Weight);

        // A family that isn't installed: nothing chosen in the list, no styles, kept.
        font.Value = new FontChoice("Garamond", 400, true, 15);
        ui.Frames();
        Assert.Equal(new FontChoice("Garamond", 400, true, 15), picker.Font);
        Assert.Null(Rows(ui).Chosen);
        Assert.Empty(picker.StyleNames);
        Assert.Equal("15.0", Node(ui, "Size", AccessibilityRole.TextField).Value);
        Assert.Equal("Garamond Italic, 15 points", Node(ui, "Font", AccessibilityRole.Group).Value);

        // The user's picks set the signal.
        ui.Driver.Click(Row(ui, "Noto Sans"));
        ui.Frames();
        Assert.Equal("Noto Sans", font.Value.Family);
        Assert.Equal(font.Value, changes[^1]);
        Assert.Equal(3, changes.Count);
    }

    [Fact]
    public void It_reads_as_a_group_of_a_search_field_a_list_a_pop_up_button_a_text_field_and_a_preview()
    {
        var font = new Signal<FontChoice>(new FontChoice("Noto Sans", 600, false, 24));
        using var ui = Open(font);
        var group = Node(ui, "Font", AccessibilityRole.Group);
        Assert.Equal("Noto Sans SemiBold, 24 points", group.Value);
        var list = Node(ui, "Family", AccessibilityRole.List);
        Assert.Equal(4, list.ItemCount);
        Assert.Equal("24.0", Node(ui, "Size", AccessibilityRole.TextField).Value);
        Assert.True(ui.Driver.Has("Search fonts", AccessibilityRole.TextField));
        var preview = Node(ui, "Preview", AccessibilityRole.Group);
        Assert.True(ui.Driver.FindAll(NodeQuery.For("The quick brown fox jumps over the lazy dog", AccessibilityRole.Text)).Exists(n => n.Parent == preview));

        // Assistive technology steps the size.
        Assert.True(Node(ui, "Size", AccessibilityRole.TextField).Perform(AccessibilityActions.Increment));
        ui.Frames();
        Assert.Equal(25, font.Value.Size);
        Assert.Equal("Noto Sans SemiBold, 25 points", group.Value);
    }

    [Fact]
    public void Of_hundreds_of_families_only_the_rows_in_view_are_made_and_the_one_picked_is_shown()
    {
        var path = TestFonts.Font("NotoSans-Subset.ttf");
        var postScriptName = FontFile.Load(path).Faces[0].PostScriptName;
        var many = new List<SystemFont>();
        for (var i = 0; i < 400; i++) many.Add(new SystemFont(path, postScriptName, $"Family {i:000}"));
        var options = TestSystemFonts.With(new HeadlessOptions());
        options = options with { Fonts = [.. options.Fonts, .. many] };
        var font = new Signal<FontChoice>(new FontChoice("Family 300", 400, false, 13));
        using var ui = Open(font, options: options);
        var picker = ColorPickerTests.Find<FontPicker>(ui.Window);
        Assert.Equal(403, picker.ShownFamilies.Count);
        var (rows, chosen) = Rows(ui);
        Assert.InRange(rows.Count, 1, 12);
        // Scrolled to the family picked.
        Assert.Equal("Family 300", chosen);
    }

    [Fact]
    public void Styles_are_named_by_weight_and_slant_and_the_nearest_keeps_the_slant_first()
    {
        Assert.Equal("Regular", FontStyleOption.NameOf(400, italic: false));
        Assert.Equal("Italic", FontStyleOption.NameOf(400, italic: true));
        Assert.Equal("Semibold Italic", FontStyleOption.NameOf(600, italic: true));
        Assert.Equal("Thin", FontStyleOption.NameOf(1, italic: false));
        Assert.Equal("Black", FontStyleOption.NameOf(1000, italic: false));

        FontStyleOption[] styles = [new("Regular", 400, false), new("Bold", 700, false), new("Italic", 400, true), new("Light Italic", 300, true)];
        Assert.Equal("Bold", FontPicker.Nearest(styles, 650, italic: false)!.Name);
        Assert.Equal("Regular", FontPicker.Nearest(styles, 550, italic: false)!.Name);
        Assert.Equal("Italic", FontPicker.Nearest(styles, 700, italic: true)!.Name);
        Assert.Equal("Light Italic", FontPicker.Nearest(styles, 350, italic: true)!.Name);
        Assert.Equal("Regular", FontPicker.Nearest(styles[..2], 400, italic: true)!.Name);
        Assert.Null(FontPicker.Nearest([], 400, italic: false));
    }
}
