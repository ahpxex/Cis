using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Dialogs: a card over the dimmed window that takes it over until the user answers it.</summary>
public class DialogTests
{
    private sealed class App
    {
        public readonly List<string> Log = [];
        public readonly Signal<bool> Open = new(false);
        public readonly Signal<string> Name = new("");
    }

    /// <summary>A window with an Open button and a Behind button, and a dialog the app shows while <see cref="App.Open"/> holds.</summary>
    private static UIHarness Make(App app, Action<App> dialog, Theme? theme = null, Size? size = null)
    {
        var ui = new UIHarness(Window("Dialogs", size: size ?? new Size(480, 320), theme: theme is { } given ? (Prop<Theme>?)given : null, content: () =>
            StackPanel(padding: 20, spacing: 8, horizontalAlignment: Alignment.Start, content: () =>
            {
                Button("Open", onClick: () => app.Open.Value = true);
                Button("Behind", onClick: () => app.Log.Add("behind"));
                dialog(app);
            })));
        ui.Frames();
        return ui;
    }

    private static void Open(UIHarness ui)
    {
        ui.Driver.Click(ui.Driver.Find("Open", AccessibilityRole.Button));
        ui.Frames();
    }

    private static UI.Dialog Shown(UIHarness ui) =>
        (UI.Dialog)Assert.Single(ui.Window.Popups).Content.Children[0];

    private static string FocusedName(UIHarness ui) => ui.Window.FocusedElement?.ResolveAccessibilityLabel() ?? "nothing";

    [Fact]
    public void Confirm_takes_the_window_over_focus_starts_on_going_ahead_and_Enter_goes_ahead_after_closing()
    {
        var app = new App();
        string? focusedWhenConfirmed = null;
        UIHarness? harness = null;
        using var ui = harness = Make(app, a => Confirm(a.Open, "Rename the list?", message: "Its reminders keep their names.", confirm: "Rename",
            onConfirm: () =>
            {
                a.Log.Add("rename");
                focusedWhenConfirmed = FocusedName(harness!);
            }));
        Open(ui);
        var dialog = Shown(ui);
        Assert.True(dialog.IsOpen);
        // Read as a dialog named by its title, and nothing else in the window is.
        var node = ui.Driver.Find("Rename the list?", AccessibilityRole.Dialog);
        Assert.False(ui.Driver.Has("Behind", AccessibilityRole.Button));
        Assert.Equal("Rename", FocusedName(ui));
        // Tab goes around what is in it.
        ui.Press(Key.Tab);
        Assert.Equal("Cancel", FocusedName(ui));
        ui.Press(Key.Tab);
        Assert.Equal("Rename", FocusedName(ui));
        // A press on the dimmed window does nothing.
        var behind = new Point(30, 60);
        ui.Click(behind.X, behind.Y);
        ui.Frames();
        Assert.True(dialog.IsOpen);
        Assert.Empty(app.Log);

        // Enter, with focus on Cancel, presses Cancel (a button uses Enter); on the dialog's own default, goes ahead.
        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        Assert.Equal("Rename", FocusedName(ui));
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.False(app.Open.Value);
        Assert.Equal(["rename"], app.Log);
        // It closed first: focus was back on what opened it when the app was told.
        Assert.Equal("Open", focusedWhenConfirmed);
        Assert.False(node.IsAlive);
        Assert.True(ui.Driver.Has("Behind", AccessibilityRole.Button));
    }

    [Fact]
    public void A_destructive_one_starts_on_Cancel_which_Enter_presses_and_Escape_cancels_any()
    {
        var app = new App();
        using var ui = Make(app, a => Confirm(a.Open, "Delete this list?", message: "Its 4 reminders are deleted too.", confirm: "Delete",
            destructive: true, onConfirm: () => a.Log.Add("delete"), onCancel: () => a.Log.Add("cancel")));
        Open(ui);
        var dialog = Shown(ui);
        Assert.Equal(ButtonStyle.Destructive, dialog.ConfirmButton.Style);
        Assert.Same(dialog.CancelButton, dialog.DefaultButton);
        Assert.Equal("Cancel", FocusedName(ui));
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Equal(["cancel"], app.Log);
        Assert.False(app.Open.Value);

        Open(ui);
        ui.Press(Key.Escape);
        ui.Frames();
        Assert.Equal(["cancel", "cancel"], app.Log);

        // Going ahead takes pressing its button.
        Open(ui);
        ui.Driver.Click(ui.Driver.Find("Delete", AccessibilityRole.Button));
        ui.Frames();
        Assert.Equal(["cancel", "cancel", "delete"], app.Log);
        Assert.Empty(ui.Window.Popups);
    }

    [Fact]
    public void What_it_holds_takes_focus_first_Enter_in_a_field_goes_ahead_once_allowed_and_it_is_built_afresh_each_time()
    {
        var app = new App();
        var builds = 0;
        using var ui = Make(app, a => Dialog(a.Open, "New List", confirm: "Create", confirmEnabled: Bind(() => a.Name.Value.Length > 0),
            onConfirm: () => a.Log.Add($"create {a.Name.Value}"), content: () =>
            {
                builds++;
                TextBox(a.Name, accessibilityLabel: "Name");
            }));
        Open(ui);
        Assert.Equal(1, builds);
        Assert.Equal("Name", FocusedName(ui));
        // Not allowed yet: Enter does nothing.
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Single(ui.Window.Popups);
        Assert.False(Shown(ui).ConfirmButton.IsEffectivelyEnabled);
        ui.Driver.Type("Errands");
        ui.Frames();
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Equal(["create Errands"], app.Log);
        Assert.Empty(ui.Window.Popups);

        Open(ui);
        Assert.Equal(2, builds);
        Assert.Equal("Name", FocusedName(ui));
    }

    [Fact]
    public void The_app_closing_it_answers_nothing_and_turning_to_another_window_leaves_it_open()
    {
        var app = new App();
        using var ui = Make(app, a => Dialog(a.Open, "Settings", confirm: "Done", cancelOnOutsidePress: true,
            onConfirm: () => a.Log.Add("done"), onCancel: () => a.Log.Add("cancel"), onClosed: () => a.Log.Add("closed")));
        Open(ui);
        ui.View.SetFocus(false);
        ui.Frames();
        ui.View.SetFocus(true);
        ui.Frames();
        Assert.Single(ui.Window.Popups);
        app.Open.Value = false;
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.Equal(["closed"], app.Log);
        Assert.Equal("Open", FocusedName(ui));

        // Where a press outside cancels, it does.
        Open(ui);
        ui.Click(30, 300);
        ui.Frames();
        Assert.Equal(["closed", "closed", "cancel"], app.Log);
        Assert.False(app.Open.Value);
    }

    [Fact]
    public void Shown_before_its_window_opens_it_shows_once_the_window_is_open()
    {
        var app = new App();
        app.Open.Value = true;
        using var ui = Make(app, a => Confirm(a.Open, "Welcome", confirm: "Start"));
        ui.Frames();
        Assert.Equal("Welcome", Shown(ui).Title);
        Assert.Equal("Start", FocusedName(ui));
    }

    [Fact]
    public void A_dialog_shown_from_code_can_be_shown_again_and_disposing_it_closes_it()
    {
        var app = new App();
        using var ui = Make(app, _ => { });
        var dialog = new UI.Dialog { Title = "Replace the file?", Message = "A file of that name is there already.", ConfirmText = "Replace" };
        var said = new List<string>();
        dialog.Confirmed += () => said.Add("replace");
        dialog.Cancelled += () => said.Add("cancel");
        dialog.Closed += reason => said.Add(reason.ToString());
        dialog.Show(ui.Window);
        ui.Frames();
        Assert.Throws<InvalidOperationException>(() => dialog.Show(ui.Window));
        dialog.Cancel();
        ui.Frames();
        dialog.Show(ui.Window);
        ui.Frames();
        dialog.Confirm();
        ui.Frames();
        Assert.Equal(["Closed", "cancel", "Closed", "replace"], said);
        dialog.Show(ui.Window);
        ui.Frames();
        dialog.Dispose();
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
    }

    [Theory]
    [InlineData("light", false)]
    [InlineData("dark", false)]
    [InlineData("light", true)]
    [InlineData("dark", true)]
    public void Dialogs_draw_in_both_themes(string scheme, bool destructive)
    {
        var app = new App();
        using var ui = Make(app, a => Dialog(a.Open, destructive ? "Delete “Groceries”?" : "New List",
            message: destructive ? "Its 4 reminders are deleted too. This can't be undone." : (Prop<string>?)null,
            confirm: destructive ? "Delete" : "Create", destructive: destructive,
            content: destructive ? null : () => TextBox(a.Name, accessibilityLabel: "Name", placeholder: "Name")),
            theme: scheme == "dark" ? Theme.Dark : Theme.Light);
        Open(ui);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"dialog-{(destructive ? "destructive" : "field")}-{scheme}");
    }
}
