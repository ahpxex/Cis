using Cis.Platform;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Toasts: short notices at a window's foot that go after a while unless the user is on them, wait their turn beyond
/// three, take no focus but are reached by Tab, and are read out as they show.
/// </summary>
public class ToastTests
{
    private static (UIHarness Ui, Button Behind) Open(Size? size = null, bool checkFrames = true)
    {
        var behind = new Button("Behind") { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start, Margin = new Thickness(16) };
        var ui = new UIHarness(new Grid { behind }, size ?? new Size(400, 300), checkFrames: checkFrames);
        ui.Frames();
        return (ui, behind);
    }

    private static ToastView ViewOf(UIHarness ui, Toast toast)
    {
        var stack = (ToastStack)ui.Window.Popups.Single(popup => popup.Anchor is null).Content;
        for (var i = 0; i < stack.Count; i++)
        {
            if (stack[i].Toast == toast) return stack[i];
        }
        throw new InvalidOperationException($"{toast} isn't shown.");
    }

    private static void Wait(UIHarness ui, double seconds)
    {
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(seconds));
        ui.Frames();
    }

    [Fact]
    public void A_toast_shows_at_the_windows_foot_is_read_out_and_goes_after_its_time()
    {
        var (ui, _) = Open();
        using var _ = ui;
        var reasons = new List<ToastCloseReason>();
        var toast = ui.Window.ShowToast("Saved", NoticeStyle.Success);
        toast.Closed += reasons.Add;
        ui.Frames();
        Assert.Same(ui.Window, toast.Window);
        Assert.True(toast.IsShowing);
        Assert.Equal([toast], ui.Window.Toasts);
        var bounds = ViewOf(ui, toast).BoundsInWindow;
        // As narrow as a toast goes, in the middle, above the foot.
        Assert.Equal(ToastView.NarrowestToast, bounds.Width);
        Assert.Equal((400 - bounds.Width) / 2, bounds.X);
        Assert.Equal(300 - 16, bounds.Bottom);
        Assert.Contains(("Saved", AnnouncementPriority.Polite), ui.View.Announcements);

        Wait(ui, Toast.DefaultDuration.TotalSeconds - 0.1);
        Assert.True(toast.IsShowing);
        Wait(ui, 0.2);
        Assert.False(toast.IsShowing);
        Assert.True(toast.IsClosed);
        Assert.Equal([ToastCloseReason.TimedOut], reasons);
        Assert.Empty(ui.Window.Toasts);
        Assert.Empty(ui.Window.Popups);
    }

    [Fact]
    public void A_message_too_long_for_a_line_wraps_and_the_action_beside_it_doesnt()
    {
        var (ui, _) = Open();
        using var _ = ui;
        var alone = ui.Window.ShowToast(new Toast("Done") { ActionText = "Show in Files", Action = () => { } });
        ui.Frames();
        var line = ActionOf(alone).Height;
        alone.Close();
        var toast = ui.Window.ShowToast(new Toast("Exported all of the reminders in every list to “Reminders.json”.") { ActionText = "Show in Files", Action = () => { } });
        ui.Frames();
        Assert.Equal(line, ActionOf(toast).Height);
        Assert.True(ViewOf(ui, toast).BoundsInWindow.Height > line * 1.4f, ui.Window.DescribeLayout());

        Rect ActionOf(Toast shown) => ViewOf(ui, shown).Children.ToArray().OfType<Button>().First().BoundsInWindow;
    }

    [Fact]
    public void An_error_is_read_out_at_once()
    {
        var (ui, _) = Open();
        using var _ = ui;
        ui.Window.ShowToast("Couldn't save", NoticeStyle.Error);
        Assert.Contains(("Couldn't save", AnnouncementPriority.Assertive), ui.View.Announcements);
    }

    [Fact]
    public void Its_time_stops_while_the_pointer_is_on_it_and_starts_over_once_it_leaves()
    {
        var (ui, _) = Open();
        using var _ = ui;
        var toast = ui.Window.ShowToast("Copied");
        ui.Frames();
        Wait(ui, 4);
        var center = ViewOf(ui, toast).BoundsInWindow.Center;
        ui.Move(center.X, center.Y);
        ui.Frames();
        Wait(ui, 30);
        Assert.True(toast.IsShowing);

        ui.Move(5, 5);
        ui.Frames();
        // The whole of its time again.
        Wait(ui, Toast.DefaultDuration.TotalSeconds - 0.1);
        Assert.True(toast.IsShowing);
        Wait(ui, 0.2);
        Assert.True(toast.IsClosed);
    }

    [Fact]
    public void Its_time_stops_while_focus_is_in_it_and_while_the_window_is_in_the_background()
    {
        var (ui, behind) = Open();
        using var _ = ui;
        var toast = ui.Window.ShowToast("Copied");
        ui.Frames();
        behind.Focus();
        ui.Press(Key.Tab);
        Assert.Equal("Dismiss", ui.Driver.Focused()?.Label);
        Wait(ui, 30);
        Assert.True(toast.IsShowing);
        ui.Press(Key.Tab);
        Assert.Same(behind, ui.Window.FocusedElement);

        ui.View.SetFocus(false);
        Wait(ui, 30);
        Assert.True(toast.IsShowing);
        ui.View.SetFocus(true);
        Wait(ui, Toast.DefaultDuration.TotalSeconds + 0.1);
        Assert.True(toast.IsClosed);
    }

    [Fact]
    public void Escape_or_its_close_button_dismisses_it_and_focus_goes_back_where_it_came_from()
    {
        var (ui, behind) = Open();
        using var _ = ui;
        var first = ui.Window.ShowToast(new Toast("Moved to Trash") { ActionText = "Undo", Action = () => { } });
        var reasons = new List<ToastCloseReason>();
        first.Closed += reasons.Add;
        ui.Frames();
        behind.Focus();
        ui.Press(Key.Tab);
        Assert.Equal("Undo", ui.Driver.Focused()?.Label);
        ui.Press(Key.Escape);
        ui.Frames();
        Assert.Equal([ToastCloseReason.Dismissed], reasons);
        Assert.Same(behind, ui.Window.FocusedElement);
        Assert.True(behind.IsFocusVisible);

        // The close button, pressed, leaves focus where it is.
        var second = ui.Window.ShowToast("Copied");
        ui.Frames();
        ui.Driver.Click("Dismiss");
        ui.Frames();
        Assert.True(second.IsClosed);
        Assert.Same(behind, ui.Window.FocusedElement);
    }

    [Fact]
    public void Its_action_closes_it_runs_and_then_it_is_told()
    {
        var (ui, _) = Open();
        using var _ = ui;
        var log = new List<string>();
        Toast? toast = null;
        toast = ui.Window.ShowToast(new Toast("Moved to Trash")
        {
            ActionText = "Undo",
            Action = () => log.Add($"undo, showing {toast!.IsShowing}, {ui.Window.Toasts.Count} shown"),
        });
        toast.Closed += reason => log.Add($"closed: {reason}");
        ui.Frames();
        ui.Driver.Click("Undo");
        ui.Frames();
        Assert.Equal(["undo, showing False, 0 shown", "closed: ActionTaken"], log);
    }

    [Fact]
    public void One_with_an_action_shows_longer_and_doesnt_go_while_assistive_technology_reads_the_window()
    {
        // Nobody reads this window: it goes after the longer time.
        var (quiet, _) = Open(checkFrames: false);
        using (quiet)
        {
            var toast = quiet.Window.ShowToast(new Toast("Moved to Trash") { ActionText = "Undo", Action = () => { } });
            quiet.Frames();
            Wait(quiet, Toast.DefaultDuration.TotalSeconds + 1);
            Assert.True(toast.IsShowing);
            Wait(quiet, Toast.DefaultActionDuration.TotalSeconds);
            Assert.True(toast.IsClosed);
        }

        // This window's tree is read: it stays until dismissed; one without an action goes as ever.
        var (ui, _) = Open();
        using var _ = ui;
        var undo = ui.Window.ShowToast(new Toast("Moved to Trash") { ActionText = "Undo", Action = () => { } });
        var plain = ui.Window.ShowToast("Copied");
        ui.Frames();
        Wait(ui, 120);
        Assert.True(undo.IsShowing);
        Assert.True(plain.IsClosed);
    }

    [Fact]
    public void Beyond_three_they_wait_their_turn_and_their_time_starts_once_they_show()
    {
        var (ui, _) = Open();
        using var _ = ui;
        var toasts = Enumerable.Range(1, 5).Select(i => ui.Window.ShowToast($"Notice {i}")).ToList();
        ui.Frames();
        Assert.Equal(toasts.Take(3), ui.Window.Toasts);
        Assert.False(toasts[3].IsShowing);
        Assert.False(toasts[3].IsClosed);
        // The newest nearest the foot.
        Assert.True(ViewOf(ui, toasts[2]).BoundsInWindow.Y > ViewOf(ui, toasts[0]).BoundsInWindow.Y);

        // One waiting closed by the app never shows.
        toasts[4].Close();
        Assert.True(toasts[4].IsClosed);

        Wait(ui, 3);
        toasts[0].Close();
        ui.Frames();
        Assert.Equal([toasts[1], toasts[2], toasts[3]], ui.Window.Toasts);
        Assert.Contains(("Notice 4", AnnouncementPriority.Polite), ui.View.Announcements);
        Wait(ui, Toast.DefaultDuration.TotalSeconds - 2.9);
        Assert.True(toasts[1].IsClosed);
        Assert.True(toasts[3].IsShowing);
        Wait(ui, 3);
        Assert.True(toasts[3].IsClosed);
    }

    [Fact]
    public void Toasts_stay_whatever_becomes_of_the_content_and_close_with_the_window()
    {
        var (ui, _) = Open();
        using var _ = ui;
        var toasts = Enumerable.Range(1, 4).Select(i => ui.Window.ShowToast(new Toast($"Notice {i}") { Duration = Timeout.InfiniteTimeSpan })).ToList();
        var reasons = new List<ToastCloseReason>();
        foreach (var toast in toasts) toast.Closed += reasons.Add;
        ui.Frames();
        ui.Window.Content = new Label("Other");
        ui.Frames();
        Wait(ui, 600);
        Assert.Equal(3, ui.Window.Toasts.Count);

        ui.Window.Close();
        Assert.All(toasts, toast => Assert.True(toast.IsClosed));
        Assert.Equal(Enumerable.Repeat(ToastCloseReason.WindowClosed, 4), reasons);
    }

    [Fact]
    public void A_press_between_toasts_reaches_the_content_and_one_on_a_toast_doesnt()
    {
        var presses = 0;
        var back = new Box { Background = Colors.White };
        back.PointerDown += _ => presses++;
        using var ui = new UIHarness(back, new Size(400, 300));
        ui.Frames();
        var upper = ui.Window.ShowToast(new Toast("One") { Duration = Timeout.InfiniteTimeSpan });
        var lower = ui.Window.ShowToast(new Toast("Two") { Duration = Timeout.InfiniteTimeSpan });
        ui.Frames();
        var top = ViewOf(ui, upper).BoundsInWindow;
        var bottom = ViewOf(ui, lower).BoundsInWindow;
        ui.Click(top.Center.X, (top.Bottom + bottom.Y) / 2);
        Assert.Equal(1, presses);
        ui.Click(top.X + 4, top.Center.Y);
        Assert.Equal(1, presses);
    }

    [Fact]
    public void A_toast_reads_as_a_group_named_by_its_message_after_the_content()
    {
        var (ui, _) = Open();
        using var _ = ui;
        ui.Window.ShowToast(new Toast("Moved to Trash") { ActionText = "Undo", Action = () => { } });
        ui.Frames();
        var group = ui.Driver.Find("Moved to Trash", AccessibilityRole.Group);
        // Its message is its name, read once; then its buttons.
        var children = new List<IAccessibilityNode>();
        group.GetChildren(children);
        Assert.Equal(["Undo", "Dismiss"], children.Select(node => node.Label));
        Assert.All(children, node => Assert.Equal(AccessibilityRole.Button, node.Role));
    }

    [Fact]
    public void A_narrow_window_narrows_its_toasts_and_long_words_fold_up_to_three_lines()
    {
        var (ui, _) = Open(new Size(220, 200));
        using var _ = ui;
        var toast = ui.Window.ShowToast("The book couldn't be opened because a part of it is missing or damaged, so try another copy");
        ui.Frames();
        var bounds = ViewOf(ui, toast).BoundsInWindow;
        Assert.Equal(220 - (2 * ToastStack.Inset), bounds.Width);
        Assert.Equal(ToastStack.Inset, bounds.X);
        Assert.Empty(ui.Window.AuditLayout());
    }

    [Fact]
    public void A_toast_is_shown_once_and_its_duration_is_more_than_zero()
    {
        var (ui, _) = Open();
        using var _ = ui;
        var toast = ui.Window.ShowToast("Saved");
        Assert.Throws<InvalidOperationException>(() => ui.Window.ShowToast(toast));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Toast("Saved") { Duration = TimeSpan.Zero });
        Assert.Throws<InvalidOperationException>(() => new Window().ShowToast("Saved"));
        // Closing one not shown, or twice, does nothing.
        new Toast("Unseen").Close();
        toast.Close();
        toast.Close();
    }

    /// <summary>A plain notice, a success with an action under the pointer, and an error long enough to fold.</summary>
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Toasts_draw_in_both_themes(string scheme)
    {
        using var ui = new UIHarness(Window("Toasts", size: new Size(460, 300), theme: scheme == "dark" ? Theme.Dark : Theme.Light, content: () =>
            StackPanel(padding: 16, content: () => Label("The window's content"))));
        ui.Frames();
        ui.Window.ShowToast(new Toast("Copied to the clipboard") { Duration = Timeout.InfiniteTimeSpan });
        ui.Window.ShowToast(new Toast("Saved") { Style = NoticeStyle.Success, ActionText = "Undo", Action = () => { }, Duration = Timeout.InfiniteTimeSpan });
        ui.Window.ShowToast(new Toast("Couldn't save the book, because the disk is full. Free some space and try again.")
        {
            Style = NoticeStyle.Error,
            Duration = Timeout.InfiniteTimeSpan,
        });
        ui.Frames();
        var undo = ui.Driver.Find("Undo").Bounds.Center;
        ui.Move(undo.X, undo.Y);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"toasts-{scheme}");
    }
}
