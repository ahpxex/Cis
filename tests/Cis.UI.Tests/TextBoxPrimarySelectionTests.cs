using Cis.Platform;
using Cis.Platform.Headless;

namespace Cis.UI.Tests;

/// <summary>
/// The primary selection (a Linux desktop's): what the user selects in a text box becomes it, and a press of the middle
/// button pastes it where it is pressed.
/// </summary>
public class TextBoxPrimarySelectionTests
{
    private static (UIHarness Ui, TextBox Box) Open(TextBox box, bool hasPrimarySelection = true)
    {
        var ui = new UIHarness(new StackPanel { box, new Button("other") }, new Size(300, 200),
            new HeadlessOptions { HasPrimarySelection = hasPrimarySelection });
        ui.Frames();
        return (ui, box);
    }

    private static void Middle(UIHarness ui, Point at)
    {
        ui.Pointer(PointerEventKind.Down, at.X, at.Y, PointerButtons.Middle, PointerButtons.Middle);
        ui.Pointer(PointerEventKind.Up, at.X, at.Y, PointerButtons.None, PointerButtons.Middle);
        ui.Frames();
    }

    /// <summary>Where each offset of the box's text is in the window, found while it has the keyboard (as the input method sees it).</summary>
    private static Point[] Offsets(UIHarness ui, TextBox box)
    {
        Assert.True(box.Focus());
        ui.Frames();
        var input = ui.View.TextInput!;
        var at = new Point[box.Text.Length + 1];
        for (var i = 0; i < at.Length; i++)
        {
            var caret = input.GetBounds(TextRange.Caret(i));
            at[i] = new Point(caret.X, caret.Center.Y);
        }
        return at;
    }

    private static Point Middle(TextBox box) => box.BoundsInWindow.Center;

    [Fact]
    public void Selecting_with_the_pointer_or_the_keyboard_or_Select_All_makes_the_text_the_primary_selection()
    {
        var (ui, box) = Open(new TextBox("alpha beta gamma"));
        using var opened = ui;
        var primary = ui.Platform.PrimarySelection!;
        Assert.True(box.Focus());
        ui.Frames();
        var input = ui.View.TextInput!;
        var beta = input.GetBounds(new TextRange(6, 10));

        // A click selects nothing, so it leaves the primary selection as it was (another app's).
        primary.Text = "theirs";
        ui.Click(beta.X + 1, beta.Center.Y);
        Assert.Equal("theirs", primary.Text);
        // A drag publishes once the button is let go, not at each move.
        ui.Down(beta.X + 1, beta.Center.Y);
        ui.Move(beta.Right - 1, beta.Center.Y, buttons: PointerButtons.Primary);
        Assert.Equal("theirs", primary.Text);
        ui.Up(beta.Right - 1, beta.Center.Y);
        Assert.Equal(new TextRange(6, 10), box.Selection);
        Assert.Equal("beta", primary.Text);
        // A double click selects a word, and that word too.
        var gamma = input.GetBounds(new TextRange(11, 16));
        ui.Click(gamma.Center.X, gamma.Center.Y, clicks: 2);
        Assert.Equal("gamma", primary.Text);

        // Extending with the keyboard publishes; moving without extending leaves it.
        ui.Press(Key.Home);
        Assert.Equal("gamma", primary.Text);
        ui.Press(Key.ArrowRight, KeyModifiers.Control | KeyModifiers.Shift);
        Assert.Equal("alpha", primary.Text);
        ui.Press(Key.A, KeyModifiers.Control);
        Assert.Equal("alpha beta gamma", primary.Text);

        // Copying goes to the clipboard, which is apart from it.
        ui.Press(Key.Home);
        ui.Press(Key.End, KeyModifiers.Shift);
        ui.Press(Key.C, KeyModifiers.Control);
        Assert.Equal("alpha beta gamma", ui.Platform.Clipboard.Text);
    }

    [Fact]
    public void A_password_never_becomes_the_primary_selection()
    {
        var (ui, box) = Open(new TextBox("secret") { IsPassword = true });
        using var opened = ui;
        var primary = ui.Platform.PrimarySelection!;
        primary.Text = "theirs";
        Assert.True(box.Focus());
        ui.Frames();
        ui.Press(Key.A, KeyModifiers.Control);
        ui.Press(Key.Home, KeyModifiers.Shift);
        var bounds = box.BoundsInWindow;
        ui.Down(bounds.X + 4, bounds.Center.Y);
        ui.Move(bounds.Right - 4, bounds.Center.Y, buttons: PointerButtons.Primary);
        ui.Up(bounds.Right - 4, bounds.Center.Y);
        Assert.False(box.Selection.IsEmpty);
        Assert.Equal("theirs", primary.Text);
    }

    [Fact]
    public void A_middle_press_pastes_the_primary_selection_where_it_is_pressed_and_takes_the_keyboard()
    {
        var (ui, box) = Open(new TextBox("alpha gamma"));
        using var opened = ui;
        var primary = ui.Platform.PrimarySelection!;
        primary.Text = "beta ";
        var at = Offsets(ui, box);
        ui.Press(Key.Tab);
        ui.Frames();
        Assert.False(box.IsFocused);

        Middle(ui, at[6]);
        Assert.True(box.IsFocused);
        Assert.Equal("alpha beta gamma", box.Text);
        Assert.Equal(TextRange.Caret(11), box.Selection);
        // Pasting it is not selecting it: the primary selection is as it was.
        Assert.Equal("beta ", primary.Text);
        // The clipboard has nothing to do with it.
        Assert.Null(ui.Platform.Clipboard.Text);

        // A press inside the selection pastes over it; outside it, at the press.
        box.Selection = new TextRange(0, 5);
        ui.Frames();
        primary.Text = "ALPHA";
        Middle(ui, at[2]);
        Assert.Equal("ALPHA beta gamma", box.Text);
        Middle(ui, Offsets(ui, box)[^1]);
        Assert.Equal("ALPHA beta gammaALPHA", box.Text);

        // It undoes as one step.
        ui.Press(Key.Z, KeyModifiers.Control);
        Assert.Equal("ALPHA beta gamma", box.Text);

        // Nothing selected anywhere pastes nothing.
        primary.Content = new ClipboardContent();
        Middle(ui, at[0]);
        Assert.Equal("ALPHA beta gamma", box.Text);
    }

    [Fact]
    public void A_read_only_box_a_password_and_a_platform_without_one_leave_the_middle_press_alone()
    {
        var (ui, box) = Open(new TextBox("alpha") { IsReadOnly = true });
        ui.Platform.PrimarySelection!.Text = "pasted";
        Middle(ui, Middle(box));
        Assert.Equal("alpha", box.Text);
        ui.Dispose();

        (ui, box) = Open(new TextBox("alpha") { IsPassword = true });
        ui.Platform.PrimarySelection!.Text = "pasted";
        Middle(ui, Middle(box));
        Assert.Equal("alpha", box.Text);
        ui.Dispose();

        (ui, box) = Open(new TextBox("alpha") { IsEnabled = false });
        ui.Platform.PrimarySelection!.Text = "pasted";
        Middle(ui, Middle(box));
        Assert.Equal("alpha", box.Text);
        ui.Dispose();

        // The user turned it off (GNOME's default): the press does nothing, and selecting still publishes.
        (ui, box) = Open(new TextBox("alpha"));
        ui.Platform.SetInputSettings(InputSettings.Default with { PastesPrimarySelection = false });
        ui.Platform.PrimarySelection!.Text = "pasted";
        Middle(ui, Middle(box));
        Assert.Equal("alpha", box.Text);
        Assert.True(box.Focus());
        ui.Press(Key.A, KeyModifiers.Control);
        Assert.Equal("alpha", ui.Platform.PrimarySelection!.Text);
        ui.Dispose();

        // As on macOS and Windows: the press does nothing to the text, and selecting publishes nowhere.
        (ui, box) = Open(new TextBox("alpha"), hasPrimarySelection: false);
        Assert.Null(ui.Window.PrimarySelection);
        Middle(ui, Middle(box));
        Assert.Equal("alpha", box.Text);
        Assert.True(box.Focus());
        ui.Press(Key.A, KeyModifiers.Control);
        Assert.Equal(new TextRange(0, 5), box.Selection);
        ui.Dispose();
    }
}
