using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Expanders: a heading that shows or hides what is under it.</summary>
public class ExpanderTests
{
    private sealed class App
    {
        public readonly Signal<bool> Bindings = new(false);
        public readonly Signal<bool> Box = new(true);
        public readonly Signal<string> Note = new("");
        public readonly List<string> Log = [];
        public int Built;
    }

    private static UIHarness Make(App app, Theme? theme = null, bool checkFrames = true)
    {
        var ui = new UIHarness(Window("Expanders", size: new Size(360, 260), theme: theme is { } given ? (Prop<Theme>?)given : null, content: () =>
            StackPanel(padding: 16, spacing: 12, content: () =>
            {
                Expander(app.Box, "Box", content: () => Label("At 12, 40, 200 × 30", style: LabelStyle.Secondary));
                Expander(app.Bindings, "Bindings", onExpandedChanged: shown => app.Log.Add(shown ? "shown" : "hidden"),
                    headerContent: () =>
                    {
                        Label("3", style: LabelStyle.Secondary, accessibilityHidden: true);
                        Box(height: 1, grow: 1, background: Themed(t => t.Border), accessibilityHidden: true);
                    },
                    content: () =>
                    {
                        app.Built++;
                        Label("Width = 200");
                        TextBox(app.Note, accessibilityLabel: "Note");
                    });
                Button("After");
            })), checkFrames: checkFrames);
        ui.Frames();
        return ui;
    }

    private static string FocusedName(UIHarness ui) => ui.Window.FocusedElement?.ResolveAccessibilityLabel() ?? "nothing";

    [Fact]
    public void Its_heading_shows_and_hides_what_it_holds_which_is_built_the_first_time_and_kept()
    {
        var app = new App();
        using var ui = Make(app);
        // Hidden at first: nothing built, nothing read.
        Assert.Equal(0, app.Built);
        Assert.False(ui.Driver.Has("Note", AccessibilityRole.TextField));
        var heading = ui.Driver.Find("Bindings", AccessibilityRole.Disclosure);
        Assert.True(heading.States.HasFlag(AccessibilityStates.Expandable));
        Assert.False(heading.States.HasFlag(AccessibilityStates.Expanded));
        var after = ui.Driver.Find("After", AccessibilityRole.Button).Bounds;

        ui.Driver.Click(heading);
        ui.Frames();
        Assert.True(app.Bindings.Value);
        Assert.Equal(1, app.Built);
        Assert.True(heading.States.HasFlag(AccessibilityStates.Expanded));
        Assert.True(ui.Driver.Find("After", AccessibilityRole.Button).Bounds.Y > after.Y);
        ui.Driver.Click(ui.Driver.Find("Note", AccessibilityRole.TextField));
        ui.Driver.Type("kept");
        ui.Frames();

        // From the keyboard: Space and Enter on the heading.
        ui.Driver.Click(heading);
        ui.Frames();
        Assert.Equal("Bindings", FocusedName(ui));
        Assert.False(app.Bindings.Value);
        Assert.False(ui.Driver.Has("Note", AccessibilityRole.TextField));
        ui.Press(Key.Space);
        ui.Frames();
        Assert.True(app.Bindings.Value);
        // Built once: what was typed is still there.
        Assert.Equal(1, app.Built);
        Assert.Equal("kept", app.Note.Value);
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.False(app.Bindings.Value);
        Assert.Equal(["shown", "hidden", "shown", "hidden"], app.Log);
    }

    [Fact]
    public void One_shown_from_the_start_builds_at_once_and_the_signal_and_assistive_technology_both_drive_it()
    {
        var app = new App();
        using var ui = Make(app);
        Assert.True(ui.Driver.Has("At 12, 40, 200 × 30", AccessibilityRole.Text));
        var box = ui.Driver.Find("Box", AccessibilityRole.Disclosure);
        Assert.True(box.States.HasFlag(AccessibilityStates.Expanded));
        Assert.True(box.Actions.HasFlag(AccessibilityActions.Collapse));
        Assert.True(box.Perform(AccessibilityActions.Collapse));
        ui.Frames();
        Assert.False(app.Box.Value);
        Assert.False(ui.Driver.Has("At 12, 40, 200 × 30", AccessibilityRole.Text));
        Assert.False(box.Perform(AccessibilityActions.Collapse));
        Assert.True(box.Perform(AccessibilityActions.Expand));
        ui.Frames();
        Assert.True(app.Box.Value);

        app.Bindings.Value = true;
        ui.Frames();
        Assert.Equal(1, app.Built);
        Assert.True(ui.Driver.Has("Note", AccessibilityRole.TextField));
        // What the heading holds reads as nothing of its own: the count and the rule are hidden from it.
        Assert.Equal("Bindings", ui.Driver.Find("Bindings", AccessibilityRole.Disclosure).Label);
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Expanders_draw_in_both_themes(string scheme)
    {
        var app = new App();
        app.Bindings.Value = true;
        using var ui = Make(app, theme: scheme == "dark" ? Theme.Dark : Theme.Light);
        ui.Press(Key.Tab);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"expander-{scheme}");
    }

    [Fact]
    public void Showing_and_hiding_once_built_allocates_nothing()
    {
        var app = new App();
        using var ui = Make(app, checkFrames: false);
        app.Bindings.Value = true;
        ui.Frames();
        ui.Driver.Click(ui.Driver.Find("Bindings", AccessibilityRole.Disclosure));
        ui.Frames();
        void Toggle()
        {
            for (var i = 0; i < 4; i++)
            {
                ui.Press(Key.Space);
                ui.Platform.RenderFrames();
            }
        }
        for (var i = 0; i < 40; i++) Toggle();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Toggle));
    }
}
