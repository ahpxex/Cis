using Cis.Graphics;
using Cis.Platform;
using Cis.Testing;

namespace Cis.UI.Tests;

/// <summary>How a button is pressed, with the pointer and the keyboard, and how it shows it.</summary>
public class ButtonTests
{
    private static (UIHarness Ui, Button Button, List<string> Clicks) Open(Button? button = null)
    {
        button ??= new Button("Press");
        var clicks = new List<string>();
        button.Click += () => clicks.Add("click");
        button.HorizontalAlignment = Alignment.Start;
        button.VerticalAlignment = Alignment.Start;
        button.Margin = new Thickness(10);
        var ui = new UIHarness(new Box(button) { Background = Colors.White });
        ui.Frames();
        return (ui, button, clicks);
    }

    /// <summary>A button made with text and given more room than the text takes has it in its middle; content given is placed as it says.</summary>
    [Fact]
    public void A_text_buttons_words_sit_in_its_middle_when_it_is_made_wider_or_taller()
    {
        var made = new Button("+") { Width = 120, Height = 60 };
        Button? marked = null;
        Button? given = null;
        using var ui = new UIHarness(Markup.Window("Test", size: new Size(400, 300), content: () =>
            Markup.StackPanel(horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start, content: () =>
            {
                marked = Markup.Button("+", width: 120);
                given = Markup.Button(width: 120, content: () => Markup.Label("+", horizontalAlignment: Alignment.Start));
            })));
        ((StackPanel)ui.Window.Content!).Add(made);
        ui.Frames();
        foreach (var button in new[] { made, marked! })
        {
            var label = (Label)button.Content!;
            var inButton = label.BoundsInWindow.Center - button.BoundsInWindow.Center;
            Assert.InRange(MathF.Abs(inButton.X), 0, 0.5f);
            Assert.InRange(MathF.Abs(inButton.Y), 0, 0.5f);
        }
        var start = (Label)given!.Content!;
        Assert.Equal(given.BoundsInWindow.X + given.Padding.Left, start.BoundsInWindow.X, 0.5f);
    }

    [Fact]
    public void A_button_clicks_when_the_pointer_goes_up_over_it_after_going_down_on_it()
    {
        var (ui, button, clicks) = Open();
        using var _ = ui;
        ui.Click(15, 15);
        Assert.Equal(["click"], clicks);

        // Released elsewhere: no click; dragged back over it first: a click.
        ui.Down(15, 15);
        Assert.True(button.IsPressed);
        ui.Move(150, 100, buttons: PointerButtons.Primary);
        Assert.False(button.IsPressed);
        ui.Up(150, 100);
        Assert.Single(clicks);
        ui.Down(15, 15);
        ui.Move(150, 100, buttons: PointerButtons.Primary);
        ui.Move(16, 16, buttons: PointerButtons.Primary);
        Assert.True(button.IsPressed);
        ui.Up(16, 16);
        Assert.Equal(2, clicks.Count);

        // Pressed elsewhere and released over it: no click.
        ui.Down(150, 100);
        ui.Up(15, 15);
        Assert.Equal(2, clicks.Count);
        // Another button doesn't press it.
        ui.Pointer(PointerEventKind.Down, 15, 15, PointerButtons.Secondary, PointerButtons.Secondary);
        Assert.False(button.IsPressed);
        ui.Pointer(PointerEventKind.Up, 15, 15, PointerButtons.None, PointerButtons.Secondary);
        Assert.Equal(2, clicks.Count);
    }

    [Fact]
    public void A_button_pressed_through_its_content_is_let_go_when_it_loses_the_pointer()
    {
        var icon = new Box { Width = 8, Height = 8, Background = Colors.Blue };
        var (ui, button, clicks) = Open(new Button(icon));
        using var _ = ui;
        // The press lands on the icon, which has a background; the button takes the pointer.
        Assert.Same(icon, ui.Window.HitTest(new Point(10 + 13, 10 + 9)));
        ui.Down(23, 19);
        Assert.True(button.IsPressed);
        button.IsEnabled = false;
        Assert.False(button.IsPressed);
        button.IsEnabled = true;
        ui.Up(23, 19);
        Assert.Empty(clicks);
    }

    [Fact]
    public void A_focused_button_clicks_on_Space_released_and_on_Enter()
    {
        var (ui, button, clicks) = Open();
        using var _ = ui;
        ui.Press(Key.Tab);
        Assert.True(button.IsFocused);

        var down = new KeyEvent(KeyEventKind.Down, Key.Space, Key.Space, KeyModifiers.None, false, TimeSpan.Zero);
        Assert.True(ui.View.SendKey(down));
        Assert.True(button.IsPressed);
        Assert.Empty(clicks);
        ui.View.SendKey(down with { Kind = KeyEventKind.Up });
        Assert.False(button.IsPressed);
        Assert.Single(clicks);

        Assert.True(ui.Press(Key.Enter));
        Assert.Equal(2, clicks.Count);
        // A held Enter repeating doesn't click again.
        ui.View.SendKey(new KeyEvent(KeyEventKind.Down, Key.Enter, Key.Enter, KeyModifiers.None, true, TimeSpan.Zero));
        Assert.Equal(2, clicks.Count);

        // Space held while focus goes: let go without a click.
        ui.View.SendKey(down);
        ui.View.SetFocus(false);
        Assert.False(button.IsPressed);
        ui.View.SetFocus(true);
        ui.View.SendKey(down with { Kind = KeyEventKind.Up });
        Assert.Equal(2, clicks.Count);
    }

    [Fact]
    public void A_disabled_button_neither_clicks_nor_takes_focus()
    {
        var (ui, button, clicks) = Open();
        using var _ = ui;
        button.IsEnabled = false;
        ui.Click(15, 15);
        ui.Press(Key.Tab);
        Assert.Empty(clicks);
        Assert.Null(ui.Window.FocusedElement);
    }

    [Fact]
    public void A_buttons_padding_comes_from_its_theme_until_set_and_its_text_from_its_accent()
    {
        var (ui, button, _) = Open();
        using var __ = ui;
        Assert.Equal(Theme.Light.ControlPadding, button.Padding);
        var width = button.DesiredSize.Width;
        ui.Window.Theme = Theme.Light with { ControlPadding = new Thickness(30, 6) };
        ui.Frames();
        Assert.Equal(width + 36, button.DesiredSize.Width);
        button.Padding = new Thickness(2);
        ui.Frames();
        Assert.Equal(new Thickness(2), button.Padding);

        var label = (Label)button.Content!;
        Assert.Equal((Brush)Theme.Light.Foreground, label.InheritedForeground);
        button.Style = ButtonStyle.Accent;
        Assert.Equal((Brush)Theme.Light.AccentForeground, label.InheritedForeground);
        // Redrawn for it.
        Assert.Equal(1, ui.Frames());
    }

    [Fact]
    public void Buttons_show_rest_hover_press_focus_disabled_and_accent()
    {
        var hovered = new Button("Hover");
        var pressed = new Button("Pressed");
        var focused = new Button("Focus");
        var stack = new StackPanel
        {
            new Button("Rest"),
            hovered,
            pressed,
            focused,
            new Button("Disabled") { IsEnabled = false },
            new Button("Accent") { Style = ButtonStyle.Accent },
        };
        stack.Spacing = 8;
        stack.Padding = 12;
        stack.HorizontalAlignment = Alignment.Start;
        stack.VerticalAlignment = Alignment.Start;
        using var ui = new UIHarness(stack, new Size(140, 300));
        ui.Frames();

        // A press focuses the button pressed (without showing it); Tab then moves focus on, showing it.
        var p = pressed.BoundsInWindow;
        ui.Down(p.X + 5, p.Y + 5);
        ui.Press(Key.Tab);
        Assert.True(focused.IsFocusVisible);
        Assert.True(pressed.IsPressed);
        var h = hovered.BoundsInWindow;
        ui.Move(h.X + 5, h.Y + 5, id: 2, type: PointerType.Pen);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "buttons");
    }

    /// <summary>
    /// Borderless buttons show nothing but their content until hovered or pressed; plain ones are their content and
    /// background, darkened a little while pressed, with no padding of their own; both still show focus.
    /// </summary>
    [Fact]
    public void Borderless_and_plain_buttons_draw_only_what_they_must()
    {
        var hovered = new Button("Borderless hover") { Style = ButtonStyle.Borderless };
        var pressed = new Button("Borderless pressed") { Style = ButtonStyle.Borderless };
        var plainPressed = new Button("Plain pressed") { Style = ButtonStyle.Plain, Background = Color.FromRgb(214, 228, 252), CornerRadius = new CornerRadius(8) };
        var plainFocused = new Button("Plain focused") { Style = ButtonStyle.Plain, Background = Color.FromRgb(214, 228, 252), CornerRadius = new CornerRadius(8) };
        var stack = new StackPanel
        {
            new Button("Borderless") { Style = ButtonStyle.Borderless },
            hovered,
            pressed,
            new Button("Borderless disabled") { Style = ButtonStyle.Borderless, IsEnabled = false },
            new Button("Plain") { Style = ButtonStyle.Plain },
            new Button("Plain background") { Style = ButtonStyle.Plain, Background = Color.FromRgb(214, 228, 252), CornerRadius = new CornerRadius(8) },
            plainPressed,
            plainFocused,
        };
        stack.Spacing = 8;
        stack.Padding = 12;
        stack.HorizontalAlignment = Alignment.Start;
        stack.VerticalAlignment = Alignment.Start;
        using var ui = new UIHarness(stack, new Size(180, 330));
        ui.Frames();
        Assert.Equal(default, plainFocused.Padding);

        var p = pressed.BoundsInWindow;
        ui.Down(p.X + 5, p.Y + 5);
        var q = plainPressed.BoundsInWindow;
        ui.Down(q.X + 5, q.Y + 5, id: 3, type: PointerType.Touch);
        plainFocused.Focus();
        ui.Press(Key.Tab);
        ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.True(plainFocused.IsFocusVisible);
        var h = hovered.BoundsInWindow;
        ui.Move(h.X + 5, h.Y + 5, id: 2, type: PointerType.Pen);
        ui.Frames();
        Assert.True(pressed.IsPressed && plainPressed.IsPressed);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "button-styles");
    }

    /// <summary>
    /// A destructive button is filled with the theme's error color and its text in the color made for it, in both
    /// themes; hovered lighter, pressed darker, disabled as any filled button, with focus shown.
    /// </summary>
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Destructive_buttons_fill_with_the_error_color(string scheme)
    {
        var hovered = new Button("Delete (hover)") { Style = ButtonStyle.Destructive };
        var pressed = new Button("Delete (pressed)") { Style = ButtonStyle.Destructive };
        var focused = new Button("Delete (focus)") { Style = ButtonStyle.Destructive };
        var stack = new StackPanel
        {
            new Button("Delete") { Style = ButtonStyle.Destructive },
            hovered,
            pressed,
            focused,
            new Button("Delete (disabled)") { Style = ButtonStyle.Destructive, IsEnabled = false },
        };
        stack.Spacing = 8;
        stack.Padding = 12;
        stack.HorizontalAlignment = Alignment.Start;
        stack.VerticalAlignment = Alignment.Start;
        var theme = scheme == "dark" ? Theme.Dark : Theme.Light;
        stack.Theme = theme;
        stack.Background = theme.Background;
        using var ui = new UIHarness(stack, new Size(180, 220));
        ui.Frames();
        Assert.Equal<Brush?>(theme.ErrorForeground, ((Label)pressed.Content!).InheritedForeground);
        var p = pressed.BoundsInWindow;
        ui.Down(p.X + 5, p.Y + 5);
        focused.Focus();
        ui.Press(Key.Tab);
        ui.Press(Key.Tab, KeyModifiers.Shift);
        var h = hovered.BoundsInWindow;
        ui.Move(h.X + 5, h.Y + 5, id: 2, type: PointerType.Pen);
        ui.Frames();
        Assert.True(pressed.IsPressed && focused.IsFocusVisible);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"button-destructive-{scheme}");
    }
}
