using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Asking in place: a step's button gives way to its question, Cancel and the button that goes ahead.</summary>
public class AskFirstTests
{
    private sealed class App
    {
        public readonly List<string> Log = [];
        public readonly Signal<bool> Asking = new(false);
        public readonly Signal<int> Done = new(3);
    }

    /// <summary>
    /// A row as a list's footer has it: how many are done, then (in the grid's third column) Clear, which asks first,
    /// and a field after the grid to take focus elsewhere.
    /// </summary>
    private static UIHarness Make(App app, bool destructive = true, Theme? theme = null, Action<string>? answered = null, bool checkFrames = true)
    {
        UIHarness? harness = null;
        void Note(string what)
        {
            app.Log.Add(what);
            answered?.Invoke(FocusedName(harness!));
        }
        var ui = harness = new UIHarness(Window("Ask first", size: new Size(460, 140), theme: theme is { } given ? (Prop<Theme>?)given : null, content: () =>
            StackPanel(padding: 16, spacing: 12, content: () =>
            {
                Grid(columns: [Auto, Fill(), Auto], content: () =>
                {
                    Label(() => $"{app.Done.Value} Completed", verticalAlignment: Alignment.Center, style: LabelStyle.Secondary);
                    AskFirst(app.Asking, question: Bind(() => app.Done.Value == 1 ? "Clear the completed one?" : $"Clear all {app.Done.Value}?"),
                        confirm: "Clear", destructive: destructive, column: 2,
                        onConfirm: () =>
                        {
                            app.Done.Value = 0;
                            Note("clear");
                        },
                        onCancel: () => Note("cancel"),
                        content: () => Button("Clear…", enabled: Bind(() => app.Done.Value > 0), onClick: () => app.Asking.Value = true));
                });
                TextBox("", accessibilityLabel: "Elsewhere");
            })), checkFrames: checkFrames);
        ui.Frames();
        return ui;
    }

    private static string FocusedName(UIHarness ui) => ui.Window.FocusedElement?.ResolveAccessibilityLabel() ?? "nothing";

    private static AskFirst Ask(UIHarness ui) => Find<AskFirst>(ui.Window.Content!)!;

    private static T? Find<T>(Element element) where T : Element
    {
        if (element is T found) return found;
        foreach (var child in element.Children)
        {
            if (Find<T>(child) is { } inner) return inner;
        }
        return null;
    }

    [Fact]
    public void A_destructive_step_asks_in_place_with_focus_on_Cancel_and_Escape_cancels_with_focus_back_on_its_button()
    {
        var app = new App();
        var focused = new List<string>();
        using var ui = Make(app, answered: focused.Add);
        var clear = ui.Driver.Find("Clear…", AccessibilityRole.Button);
        var before = Ask(ui).Bounds;
        ui.Driver.Click(clear);
        ui.Frames();

        // The question took the button's place, in the same column, as a group named by it holding its two buttons.
        Assert.True(app.Asking.Value);
        Assert.False(ui.Driver.Has("Clear…", AccessibilityRole.Button));
        var question = ui.Driver.Find("Clear all 3?", AccessibilityRole.Group);
        var children = new List<IAccessibilityNode>();
        question.GetChildren(children);
        Assert.Equal(["Cancel", "Clear"], children.Where(n => n.Role == AccessibilityRole.Button).Select(n => n.Label));
        var asked = Ask(ui).Bounds;
        Assert.True(asked.Width > before.Width);
        Assert.Equal(before.Right, asked.Right, 0.5f);
        Assert.Equal(ButtonStyle.Destructive, Ask(ui).ConfirmButton.Style);
        // Destroying takes pressing its button: the keyboard starts on Cancel.
        Assert.Equal("Cancel", FocusedName(ui));

        ui.Press(Key.Escape);
        ui.Frames();
        Assert.False(app.Asking.Value);
        Assert.Equal(["cancel"], app.Log);
        // Focus was back on the button that started the step when the app heard of it.
        Assert.Equal(["Clear…"], focused);
        Assert.Equal("Clear…", FocusedName(ui));
        Assert.False(question.IsAlive);
        Assert.Equal(3, app.Done.Value);

        // Enter on Cancel presses Cancel.
        ui.Press(Key.Space);
        ui.Frames();
        Assert.Equal("Cancel", FocusedName(ui));
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Equal(["cancel", "cancel"], app.Log);
    }

    [Fact]
    public void Going_ahead_hides_the_question_first_and_a_button_disabled_by_it_leaves_focus_nowhere()
    {
        var app = new App();
        var focused = new List<string>();
        using var ui = Make(app, answered: focused.Add);
        ui.Driver.Click(ui.Driver.Find("Clear…", AccessibilityRole.Button));
        ui.Frames();
        ui.Driver.Click(ui.Driver.Find("Clear", AccessibilityRole.Button));
        ui.Frames();
        Assert.Equal(["clear"], app.Log);
        Assert.False(app.Asking.Value);
        // When the app was told, focus was on what started the step; clearing disabled it, which let focus go.
        Assert.Equal(["Clear…"], focused);
        Assert.Equal("nothing", FocusedName(ui));
        Assert.True(ui.Driver.Find("Clear…", AccessibilityRole.Button).States.HasFlag(AccessibilityStates.Disabled));
    }

    [Fact]
    public void One_that_destroys_nothing_starts_on_going_ahead()
    {
        var app = new App();
        using var ui = Make(app, destructive: false);
        ui.Driver.Click(ui.Driver.Find("Clear…", AccessibilityRole.Button));
        ui.Frames();
        Assert.Equal(ButtonStyle.Accent, Ask(ui).ConfirmButton.Style);
        Assert.Equal("Clear", FocusedName(ui));
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Equal(["clear"], app.Log);
    }

    [Fact]
    public void The_app_asks_and_stops_asking_by_the_signal_answering_nothing_and_the_question_follows_what_it_reads()
    {
        var app = new App();
        using var ui = Make(app);
        // Asking from the app takes the keyboard to the question too.
        ui.Driver.Click(ui.Driver.Find("Elsewhere", AccessibilityRole.TextField));
        app.Asking.Value = true;
        ui.Frames();
        Assert.Equal("Cancel", FocusedName(ui));
        app.Done.Value = 1;
        ui.Frames();
        Assert.True(ui.Driver.Has("Clear the completed one?", AccessibilityRole.Group));

        // Stopping, it answers nothing; focus on the question goes back to the button.
        app.Asking.Value = false;
        ui.Frames();
        Assert.Empty(app.Log);
        Assert.Equal("Clear…", FocusedName(ui));

        // Focus elsewhere stays there.
        app.Asking.Value = true;
        ui.Frames();
        ui.Driver.Click(ui.Driver.Find("Elsewhere", AccessibilityRole.TextField));
        ui.Frames();
        // Escape belongs to the question only while focus is in it.
        ui.Press(Key.Escape);
        ui.Frames();
        Assert.True(app.Asking.Value);
        app.Asking.Value = false;
        ui.Frames();
        Assert.Equal("Elsewhere", FocusedName(ui));
        Assert.Empty(app.Log);
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void It_draws_in_both_themes(string scheme)
    {
        var app = new App();
        using var ui = Make(app, theme: scheme == "dark" ? Theme.Dark : Theme.Light);
        ui.Driver.Click(ui.Driver.Find("Clear…", AccessibilityRole.Button));
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"ask-first-{scheme}");
    }

    [Fact]
    public void Moving_focus_around_while_it_asks_allocates_nothing()
    {
        var app = new App();
        using var ui = Make(app, checkFrames: false);
        ui.Driver.Click(ui.Driver.Find("Clear…", AccessibilityRole.Button));
        ui.Frames();
        Assert.Equal("Cancel", FocusedName(ui));
        void Move()
        {
            for (var i = 0; i < 6; i++)
            {
                ui.Press(Key.Tab, i < 3 ? KeyModifiers.None : KeyModifiers.Shift);
                ui.Platform.RenderFrames();
            }
        }
        for (var i = 0; i < 40; i++) Move();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Move));
    }

    [Fact]
    public void What_focus_moving_in_runs_may_stop_it_asking_and_the_signal_says_so()
    {
        var app = new App();
        using var ui = new UIHarness(Window("Ask first", size: new Size(460, 140), content: () =>
            StackPanel(padding: 16, spacing: 12, content: () =>
            {
                AskFirst(app.Asking, question: "Clear all?", confirm: "Clear", horizontalAlignment: Alignment.Start,
                    content: () => Button("Clear…", onClick: () => app.Asking.Value = true));
                TextBox("", accessibilityLabel: "Elsewhere", onLostFocus: () => app.Asking.Value = false);
            })));
        ui.Frames();
        ui.Driver.Click(ui.Driver.Find("Elsewhere", AccessibilityRole.TextField));
        ui.Frames();
        app.Asking.Value = true;
        ui.Frames();
        var ask = Ask(ui);
        Assert.False(app.Asking.Value);
        Assert.False(ask.IsAsking);
        Assert.False(ask.ConfirmButton.Parent!.IsVisible);
        Assert.True(ask.Content.IsVisible);
        Assert.False(ui.Driver.Has("Clear all?", AccessibilityRole.Group));
    }
}
