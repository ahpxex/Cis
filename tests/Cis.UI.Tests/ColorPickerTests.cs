using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Color pickers: an area of saturation and brightness, sliders of hue and opacity, and a hex field, bound to a color.</summary>
public class ColorPickerTests
{
    private static readonly Color s_teal = Color.FromRgb(0x1E, 0x90, 0x8C);

    private static IAccessibilityNode Node(UIHarness ui, string label, AccessibilityRole role) => ui.Driver.Find(label, role);

    /// <summary>The one element of type <typeparamref name="T"/> in the window.</summary>
    internal static T Find<T>(Window window) where T : Element
    {
        var pending = new Stack<Element>([window.Content!]);
        while (pending.TryPop(out var element))
        {
            if (element is T found) return found;
            for (var i = 0; i < element.ChildCount; i++) pending.Push(element.GetChild(i));
        }
        throw new InvalidOperationException($"No {typeof(T).Name} in the window.");
    }

    private static Rect AreaBounds(UIHarness ui) => Node(ui, "Saturation and brightness", AccessibilityRole.Group).Bounds;

    /// <summary>A picker of its own, with a button before it for focus to start from.</summary>
    private static UIHarness Open(Signal<Color> color, bool showsAlpha = false, List<Color>? changes = null, HeadlessOptions? options = null) =>
        new(Window("Color", sizeToContent: SizeToContent.WidthAndHeight, content: () => StackPanel(padding: 12, spacing: 10, content: () =>
        {
            Button("Before");
            ColorPicker(color, showsAlpha: showsAlpha, onColorChanged: changes is null ? null : changes.Add);
            Button("After");
        })), options);

    /// <summary>An opaque color, focused in its area from the keyboard; a translucent one with opacity; a disabled one; both themes at 2×.</summary>
    [Fact]
    public void Color_pickers_draw_in_both_themes()
    {
        void Sheet(Theme theme) => StackPanel(orientation: Orientation.Horizontal, spacing: 16, padding: 16, background: theme.Background, theme: theme, content: () =>
        {
            ColorPicker(new Signal<Color>(s_teal), accessibilityLabel: $"Opaque {theme.ColorScheme}");
            ColorPicker(new Signal<Color>(Color.FromRgb(0xE8, 0x6A, 0x1F).WithAlpha(0.6f)), showsAlpha: true, accessibilityLabel: $"Translucent {theme.ColorScheme}");
            ColorPicker(new Signal<Color>(Color.FromRgb(0x6B, 0x4C, 0xD8)), enabled: false, accessibilityLabel: $"Disabled {theme.ColorScheme}");
        });
        using var ui = new UIHarness(Window("Colors", sizeToContent: SizeToContent.WidthAndHeight, content: () => StackPanel(content: () =>
        {
            Sheet(Theme.Light);
            Sheet(Theme.Dark);
        })), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }, TestSystemFonts.SansWeights));
        ui.Frames();
        // The first area, focused from the keyboard: its ring is around the point.
        Assert.True(ui.Press(Key.Tab));
        ui.Settle();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "color-pickers");
    }

    [Fact]
    public void A_press_in_the_area_picks_saturation_across_and_brightness_down_and_a_drag_follows_the_pointer()
    {
        var color = new Signal<Color>(Color.FromRgb(255, 0, 0));
        var changes = new List<Color>();
        using var ui = Open(color, changes: changes);
        var picker = Find<ColorPicker>(ui.Window);
        var area = AreaBounds(ui);

        // A quarter across, a quarter down: saturation a quarter, brightness three quarters, the hue kept.
        ui.Click(area.X + (area.Width / 4), area.Y + (area.Height / 4));
        ui.Frames();
        Assert.Equal(0, picker.Hue);
        Assert.Equal(0.25f, picker.Saturation, 0.01f);
        Assert.Equal(0.75f, picker.Brightness, 0.01f);
        Assert.Equal(ColorPicker.FromHsv(0, picker.Saturation, picker.Brightness), color.Value);
        Assert.Equal(color.Value, changes[^1]);
        // Pressed, the area has focus, without a ring.
        Assert.Equal("Saturation and brightness", ui.Driver.Focused()?.Label);
        Assert.False(ui.Window.FocusedElement!.IsFocusVisible);

        // A drag goes through the colors as the pointer goes, and past the edges stays at them.
        ui.Driver.Drag(new Point(area.X + 10, area.Bottom - 10), new Point(area.Right + 40, area.Y - 40));
        ui.Frames();
        Assert.Equal(1, picker.Saturation);
        Assert.Equal(1, picker.Brightness);
        Assert.Equal(Color.FromRgb(255, 0, 0), color.Value);
        Assert.True(changes.Count > 3);
    }

    [Fact]
    public void Pressing_the_hue_slider_turns_the_hue_keeping_saturation_and_brightness()
    {
        var color = new Signal<Color>(ColorPicker.FromHsv(0, 0.5f, 0.8f));
        using var ui = Open(color);
        var picker = Find<ColorPicker>(ui.Window);
        var hue = Node(ui, "Hue", AccessibilityRole.Slider);
        // Halfway along: cyan's hue.
        ui.Click(hue.Bounds.Center.X, hue.Bounds.Center.Y);
        ui.Frames();
        Assert.Equal(180, picker.Hue, 3f);
        Assert.Equal(0.5f, picker.Saturation, 0.01f);
        Assert.Equal(0.8f, picker.Brightness, 0.01f);
        Assert.Equal(ColorPicker.FromHsv(picker.Hue, 0.5f, 0.8f), color.Value);
    }

    [Fact]
    public void Each_part_is_a_stop_for_Tab_and_the_arrows_move_the_point_and_the_sliders()
    {
        var color = new Signal<Color>(ColorPicker.FromHsv(200, 0.5f, 0.5f));
        using var ui = Open(color, showsAlpha: true);
        var picker = Find<ColorPicker>(ui.Window);
        ui.Frames();
        var stops = new List<string?>();
        for (var i = 0; i < 6; i++)
        {
            Assert.True(ui.Press(Key.Tab));
            stops.Add(ui.Driver.Focused()?.Label);
        }
        Assert.Equal(["Before", "Saturation and brightness", "Hue", "Opacity", "Hex", "After"], stops);

        // Back to the area: right and left move saturation, up and down brightness, by a hundredth (a tenth with Shift).
        for (var i = 0; i < 4; i++) ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.Equal("Saturation and brightness", ui.Driver.Focused()?.Label);
        ui.Press(Key.ArrowRight);
        Assert.Equal(0.51f, picker.Saturation, 0.0001f);
        ui.Press(Key.ArrowRight, KeyModifiers.Shift);
        Assert.Equal(0.61f, picker.Saturation, 0.0001f);
        ui.Press(Key.ArrowLeft);
        Assert.Equal(0.6f, picker.Saturation, 0.0001f);
        ui.Press(Key.ArrowUp, KeyModifiers.Shift);
        Assert.Equal(0.6f, picker.Brightness, 0.0001f);
        ui.Press(Key.ArrowDown);
        Assert.Equal(0.59f, picker.Brightness, 0.0001f);
        for (var i = 0; i < 10; i++) ui.Press(Key.ArrowUp, KeyModifiers.Shift);
        Assert.Equal(1, picker.Brightness);
        Assert.Equal(200, picker.Hue, 0.01f);
        Assert.Equal(ColorPicker.FromHsv(200, 0.6f, 1), color.Value);

        // The hue by a degree, the opacity by a percent.
        ui.Press(Key.Tab);
        ui.Press(Key.ArrowRight);
        Assert.Equal(201, picker.Hue, 0.01f);
        ui.Press(Key.Tab);
        ui.Press(Key.ArrowLeft);
        Assert.Equal(0.99f, color.Value.A, 0.001f);
        Assert.Equal(201, picker.Hue, 0.01f);
    }

    [Fact]
    public void The_hex_field_shows_the_color_and_takes_one_typed_putting_back_what_isnt_one()
    {
        var color = new Signal<Color>(s_teal);
        using var ui = Open(color);
        var hex = Node(ui, "Hex", AccessibilityRole.TextField);
        Assert.Equal("#1E908C", hex.Value);

        ui.Driver.Click(hex);
        ui.Driver.Retype("#ff8800");
        // Nothing changes until Enter (or focus leaving).
        Assert.Equal(s_teal, color.Value);
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Equal(Color.FromRgb(255, 0x88, 0), color.Value);
        Assert.Equal("#FF8800", hex.Value);

        // Three digits, without the sign, as CSS has them.
        ui.Driver.Retype("08f");
        ui.Press(Key.Enter);
        Assert.Equal(Color.FromRgb(0, 0x88, 0xFF), color.Value);
        Assert.Equal("#0088FF", hex.Value);

        // Not a color: put back as focus leaves.
        ui.Driver.Retype("#12345G");
        ui.Press(Key.Tab);
        ui.Frames();
        Assert.Equal(Color.FromRgb(0, 0x88, 0xFF), color.Value);
        Assert.Equal("#0088FF", hex.Value);

        // Escape puts back what was typed.
        ui.Driver.Click(hex);
        ui.Driver.Retype("#000000");
        ui.Press(Key.Escape);
        Assert.Equal("#0088FF", hex.Value);
        Assert.Equal(Color.FromRgb(0, 0x88, 0xFF), color.Value);
    }

    [Fact]
    public void Without_opacity_the_colors_picked_are_opaque_and_with_it_the_slider_and_the_field_carry_it()
    {
        var color = new Signal<Color>(s_teal);
        var showsAlpha = new Signal<bool>(false);
        ColorPicker? picker = null;
        using var ui = new UIHarness(Window("Color", size: new Size(264, 320), content: () => StackPanel(padding: 12, content: () =>
            picker = ColorPicker(color, showsAlpha: showsAlpha))));
        Assert.False(ui.Driver.Has("Opacity", AccessibilityRole.Slider));
        var height = picker!.Bounds.Height;

        // Typed with opacity, it is dropped.
        var hex = Node(ui, "Hex", AccessibilityRole.TextField);
        ui.Driver.Click(hex);
        ui.Driver.Retype("#11223380");
        ui.Press(Key.Enter);
        Assert.Equal(Color.FromRgb(0x11, 0x22, 0x33), color.Value);
        Assert.Equal("#112233", hex.Value);

        showsAlpha.Value = true;
        ui.Frames();
        Assert.True(picker.Bounds.Height > height);
        var opacity = Node(ui, "Opacity", AccessibilityRole.Slider);
        Assert.Equal("100%", opacity.Value);
        Assert.Equal("#112233FF", Node(ui, "Hex", AccessibilityRole.TextField).Value);
        ui.Driver.Click(Node(ui, "Hex", AccessibilityRole.TextField));
        ui.Driver.Retype("#11223380");
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Equal(Color.FromRgb(0x11, 0x22, 0x33).WithAlpha(0x80 / 255f), color.Value);
        Assert.Equal("50%", Node(ui, "Opacity", AccessibilityRole.Slider).Value);

        // The opacity slider sets it, the color kept.
        Assert.True(Node(ui, "Opacity", AccessibilityRole.Slider).SetValue(25));
        ui.Frames();
        Assert.Equal(0.25f, color.Value.A, 0.0001f);
        Assert.Equal("#112233", ColorPicker.HexOf(color.Value, alpha: false));
        Assert.Equal("#11223340", Node(ui, "Hex", AccessibilityRole.TextField).Value);
    }

    [Fact]
    public void It_binds_both_ways_keeping_the_hue_of_a_gray_and_telling_each_change_once()
    {
        var color = new Signal<Color>(ColorPicker.FromHsv(120, 1, 1));
        var changes = new List<Color>();
        using var ui = Open(color, changes: changes);
        var picker = Find<ColorPicker>(ui.Window);
        Assert.Equal(120, picker.Hue, 0.01f);

        // The app's color shows; a gray keeps the hue the picker had, black the saturation too.
        color.Value = Color.FromRgb(128, 128, 128);
        ui.Frames();
        Assert.Equal(120, picker.Hue, 0.01f);
        Assert.Equal(0, picker.Saturation);
        Assert.Equal("#808080", Node(ui, "Hex", AccessibilityRole.TextField).Value);
        color.Value = Colors.Black;
        ui.Frames();
        Assert.Equal(120, picker.Hue, 0.01f);
        Assert.Equal(0, picker.Saturation);
        Assert.Equal(0, picker.Brightness);
        Assert.Equal([Color.FromRgb(128, 128, 128), Colors.Black], changes);

        // The user's picks set the signal: brightness up from black shows the green kept.
        Assert.True(Node(ui, "Saturation", AccessibilityRole.Slider).SetValue(100));
        Assert.True(Node(ui, "Brightness", AccessibilityRole.Slider).SetValue(100));
        ui.Frames();
        Assert.Equal(ColorPicker.FromHsv(120, 1, 1), color.Value);
        // Saturation up on black is still black: no change to tell of.
        Assert.Equal(color.Value, changes[^1]);
        Assert.Equal(3, changes.Count);
    }

    [Fact]
    public void It_reads_as_a_group_of_sliders_and_a_text_field_which_assistive_technology_can_set()
    {
        var color = new Signal<Color>(ColorPicker.FromHsv(30, 0.4f, 0.9f));
        using var ui = Open(color, showsAlpha: true);
        var group = Node(ui, "Color", AccessibilityRole.Group);
        var area = Node(ui, "Saturation and brightness", AccessibilityRole.Group);
        Assert.Same(group, area.Parent);
        Assert.Equal("saturation 40%, brightness 90%", area.Value);
        var saturation = Node(ui, "Saturation", AccessibilityRole.Slider);
        var brightness = Node(ui, "Brightness", AccessibilityRole.Slider);
        Assert.Same(area, saturation.Parent);
        Assert.Equal("40%", saturation.Value);
        Assert.Equal(new AccessibilityRange(40, 0, 100) { SmallChange = 1, LargeChange = 10 }, saturation.Range);
        Assert.Equal("90%", brightness.Value);
        var hue = Node(ui, "Hue", AccessibilityRole.Slider);
        Assert.Equal("30 degrees", hue.Value);
        Assert.Equal("100%", Node(ui, "Opacity", AccessibilityRole.Slider).Value);
        Assert.Equal("#E6B88AFF", Node(ui, "Hex", AccessibilityRole.TextField).Value);

        // Increment and decrement step the sliders; setting a value goes to it.
        Assert.True(saturation.Perform(AccessibilityActions.Increment));
        ui.Frames();
        Assert.Equal("41%", saturation.Value);
        Assert.True(hue.SetValue(240));
        ui.Frames();
        Assert.Equal("240 degrees", hue.Value);
        Assert.Equal(ColorPicker.FromHsv(240, 0.41f, 0.9f), color.Value);
        Assert.Equal("saturation 41%, brightness 90%", area.Value);

        // The field takes a value set without the keyboard as it comes.
        Assert.True(Node(ui, "Hex", AccessibilityRole.TextField).SetValue("#000000FF"));
        ui.Frames();
        Assert.Equal(Colors.Black, color.Value);
    }

    [Fact]
    public void Hex_codes_read_and_written()
    {
        Assert.True(ColorPicker.TryParseHex("#1e908c", out var color));
        Assert.Equal(s_teal, color);
        Assert.True(ColorPicker.TryParseHex(" F80 ", out color));
        Assert.Equal(Color.FromRgb(255, 0x88, 0), color);
        Assert.True(ColorPicker.TryParseHex("#F808", out color));
        Assert.Equal(Color.FromRgb(255, 0x88, 0).WithAlpha(0x88 / 255f), color);
        Assert.True(ColorPicker.TryParseHex("11223344", out color));
        Assert.Equal(Color.FromRgb(0x11, 0x22, 0x33).WithAlpha(0x44 / 255f), color);
        foreach (var bad in new[] { "", "#", "#12", "#12345", "#1234567", "#123456789", "#GGGGGG", "##123456", "rgb(0,0,0)" })
        {
            Assert.False(ColorPicker.TryParseHex(bad, out _), bad);
        }
        Assert.Equal("#1E908C", ColorPicker.HexOf(s_teal, alpha: false));
        Assert.Equal("#1E908C80", ColorPicker.HexOf(s_teal.WithAlpha(0.5f), alpha: true));
        Assert.Equal("#1E908C", ColorPicker.HexOf(s_teal.WithAlpha(0.5f), alpha: false));
    }

    [Fact]
    public void Hues_saturations_and_brightnesses_go_to_colors_and_back()
    {
        Assert.Equal(Color.FromRgb(255, 0, 0), ColorPicker.FromHsv(0, 1, 1));
        Assert.Equal(Color.FromRgb(0, 255, 0), ColorPicker.FromHsv(120, 1, 1));
        Assert.Equal(Color.FromRgb(0, 0, 255), ColorPicker.FromHsv(240, 1, 1));
        Assert.Equal(Color.FromRgb(255, 0, 0), ColorPicker.FromHsv(360, 1, 1));
        Assert.Equal(Colors.White, ColorPicker.FromHsv(77, 0, 1));
        for (var h = 0; h < 360; h += 15)
        {
            for (var s = 0.1f; s <= 1; s += 0.3f)
            {
                var color = ColorPicker.FromHsv(h, s, 0.7f, 0.5f);
                var (hue, saturation, value) = ColorPicker.ToHsv(color);
                Assert.Equal(h, hue, 0.01f);
                Assert.Equal(s, saturation, 0.0001f);
                Assert.Equal(0.7f, value, 0.0001f);
                Assert.Equal(0.5f, color.A);
            }
        }
    }
}
