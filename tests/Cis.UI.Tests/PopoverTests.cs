using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Popovers: panels hanging from the control that opened them while a signal says so, closed by the user or the app.</summary>
public class PopoverTests
{
    /// <summary>A button that toggles a popover holding a heading, a check box and a button, logging what happens to it in <paramref name="log"/>.</summary>
    private static Button Settings(Signal<bool> open, List<string> log, PopupPlacement placement = PopupPlacement.Below,
        PopupAlignment alignment = PopupAlignment.Center)
    {
        var button = Button("Aa", onClick: () => open.Value = !open.Value, accessibilityLabel: "Reading Settings");
        Popover(open, button, placement: placement, alignment: alignment, accessibilityLabel: "Settings", onClosed: () => log.Add("closed"), content: () =>
        {
            log.Add("built");
            OnCleanup(() => log.Add("cleaned up"));
            Label("Reading", fontWeight: 600);
            CheckBox(false, text: "Justify");
            Button("Done", onClick: () => open.Value = false);
        });
        return button;
    }

    [Fact]
    public void Popovers_draw_in_both_themes()
    {
        var log = new List<string>();
        Signal<bool> light = new(true), dark = new(true);
        void Side(Theme theme, Signal<bool> open) => StackPanel(width: 220, padding: 16, background: theme.Background, theme: theme, content: () =>
        {
            var button = Button("Aa", horizontalAlignment: Alignment.Center, accessibilityLabel: "Reading Settings");
            Popover(open, button, takesFocus: false, accessibilityLabel: "Settings", content: () =>
            {
                Label("Text size", fontWeight: 600);
                CheckBox(true, text: "Justify");
                Button("Done", horizontalAlignment: Alignment.End);
            });
        });
        using var ui = new UIHarness(Window("Popovers", size: new Size(440, 200), content: () => StackPanel(orientation: Orientation.Horizontal, content: () =>
        {
            Side(Theme.Light, light);
            Side(Theme.Dark, dark);
        })), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }, TestSystemFonts.SansWeights));
        ui.Settle();
        Assert.Equal(2, ui.Window.Popups.Count);
        Assert.Empty(log);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "popovers");
    }

    [Fact]
    public void Set_open_it_hangs_centered_below_its_button_a_gap_away_holding_focus_and_Escape_closes_it_and_gives_focus_back()
    {
        var open = new Signal<bool>(false);
        var log = new List<string>();
        Button? button = null;
        using var ui = new UIHarness(Window("Popover", size: new Size(400, 300), content: () => StackPanel(padding: 20, content: () =>
            button = Settings(open, log))));
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.True(ui.Press(Key.Tab));
        Assert.Same(button, ui.Window.FocusedElement);

        Assert.True(ui.Press(Key.Space));
        ui.Frames();
        Assert.True(open.Value);
        var popup = Assert.Single(ui.Window.Popups);
        var panel = Assert.IsType<Popover>(popup.Content);
        var anchor = button!.BoundsInWindow;
        Assert.Equal(anchor.Bottom + Popover.Gap, panel.BoundsInWindow.Y, 0.5f);
        Assert.Equal(anchor.Center.X, panel.BoundsInWindow.Center.X, 0.5f);
        Assert.Equal(["built"], log);
        // Focus is in it: on its check box, the first thing that takes it.
        Assert.IsType<CheckBox>(ui.Window.FocusedElement);
        Assert.True(ui.Press(Key.Tab));
        Assert.IsType<Button>(ui.Window.FocusedElement);
        Assert.True(ui.Press(Key.Tab));
        Assert.IsType<CheckBox>(ui.Window.FocusedElement);

        Assert.True(ui.Press(Key.Escape));
        ui.Frames();
        Assert.False(open.Value);
        Assert.Empty(ui.Window.Popups);
        Assert.Equal(["built", "closed", "cleaned up"], log);
        Assert.Same(button, ui.Window.FocusedElement);
        Assert.True(panel.IsDisposed);
    }

    [Fact]
    public void A_press_outside_closes_it_and_a_press_on_its_button_only_closes_it_rather_than_opening_it_again()
    {
        var open = new Signal<bool>(false);
        var log = new List<string>();
        Button? button = null;
        using var ui = new UIHarness(Window("Popover", size: new Size(400, 300), content: () => StackPanel(padding: 20, content: () =>
            button = Settings(open, log))));
        ui.Frames();
        var at = button!.BoundsInWindow.Center;
        ui.Click(at.X, at.Y);
        ui.Frames();
        Assert.True(open.Value);
        ui.Click(at.X, at.Y);
        ui.Frames();
        Assert.False(open.Value);
        Assert.Empty(ui.Window.Popups);

        ui.Click(at.X, at.Y);
        ui.Frames();
        Assert.True(open.Value);
        ui.Click(380, 280);
        ui.Frames();
        Assert.False(open.Value);
        Assert.Equal(["built", "closed", "cleaned up", "built", "closed", "cleaned up"], log);
    }

    [Fact]
    public void The_app_closes_it_by_setting_the_signal_and_the_block_going_closes_it()
    {
        var open = new Signal<bool>(true);
        var shown = new Signal<bool>(true);
        var log = new List<string>();
        using var ui = new UIHarness(Window("Popover", size: new Size(400, 300), content: () => StackPanel(padding: 20, content: () =>
            Show(() => shown.Value, () => Settings(open, log)))));
        ui.Frames();
        // Open from the start: shown once the window is.
        Assert.Single(ui.Window.Popups);
        var done = ui.Driver.Find("Done", AccessibilityRole.Button);
        ui.Driver.Click(done);
        ui.Frames();
        Assert.False(open.Value);
        Assert.Empty(ui.Window.Popups);
        Assert.Equal(["built", "cleaned up", "closed"], log);

        open.Value = true;
        ui.Frames();
        Assert.Single(ui.Window.Popups);
        log.Clear();
        shown.Value = false;
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.Equal(["cleaned up", "closed"], log);
        // What went with the block leaves the signal as it was.
        Assert.True(open.Value);
    }

    [Fact]
    public void It_goes_above_where_there_is_more_room_and_lines_up_as_asked()
    {
        var open = new Signal<bool>(true);
        var log = new List<string>();
        Button? button = null;
        using var ui = new UIHarness(Window("Popover", size: new Size(400, 300), content: () => StackPanel(padding: 20, verticalAlignment: Alignment.End, content: () =>
            button = Settings(open, log, alignment: PopupAlignment.Start))));
        ui.Frames();
        var panel = Assert.Single(ui.Window.Popups).Content;
        var anchor = button!.BoundsInWindow;
        Assert.Equal(anchor.Y - Popover.Gap, panel.BoundsInWindow.Bottom, 0.5f);
        Assert.Equal(anchor.X, panel.BoundsInWindow.X, 0.5f);
    }

    [Fact]
    public void Its_text_is_in_the_themes_color_whatever_color_its_button_gives_its_own_and_one_of_its_own_wins()
    {
        Brush dimmed = new Color(0.5f, 0.5f, 0.5f), ink = Color.FromRgb(20, 20, 60);
        Signal<bool> open = new(true), inked = new(true);
        Label? inside = null, own = null;
        using var ui = new UIHarness(Window("Popover", size: new Size(400, 300), content: () => StackPanel(padding: 20, content: () =>
        {
            var button = Button("Search", foreground: dimmed);
            Popover(open, button, takesFocus: false, accessibilityLabel: "Search", content: () => inside = Label("Two matches"));
            var other = Button("Settings", foreground: dimmed);
            Popover(inked, other, takesFocus: false, accessibilityLabel: "Settings", content: () =>
                StackPanel(foreground: ink, content: () => own = Label("Justify")));
        })));
        ui.Frames();
        Assert.Equal((Brush)ui.Window.Theme.Foreground, inside!.InheritedForeground);
        Assert.Equal(ink, own!.InheritedForeground);
    }

    [Fact]
    public void It_reads_as_a_group_named_as_given_after_the_window_content()
    {
        var open = new Signal<bool>(true);
        var log = new List<string>();
        using var ui = new UIHarness(Window("Popover", size: new Size(400, 300), content: () => StackPanel(padding: 20, content: () =>
            Settings(open, log))));
        ui.Frames();
        var group = ui.Driver.Find("Settings", AccessibilityRole.Group);
        Assert.True(ui.Driver.Has("Justify", AccessibilityRole.CheckBox));
        Assert.Null(group.Parent);
    }
}
