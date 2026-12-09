using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>
/// One reminder: a round check box in its list's color, its title (typed in place), its notes, the day it is due and
/// its list, a flag, and once chosen, buttons that set its day, flag and priority or delete it.
/// </summary>
/// <remarks>
/// The keyboard, with the row chosen: Up and Down choose the next row, Enter edits the title, Space ticks it, Delete
/// or Backspace deletes it, Escape lets it go. In the title, Enter makes the next reminder (or, when the title is
/// blank, ends it), Escape goes back to the row, and a title left blank deletes the reminder.
/// </remarks>
public static class ReminderRow
{
    /// <summary>How far the title is from the row's left edge: where the line under it starts.</summary>
    private const float TextIndent = 40;

    public static void Build(TodoView view, Reminder reminder)
    {
        var theme = UseTheme();
        var store = view.Store;
        var chosen = Bind(() => view.Selected.Value == reminder);
        var hovered = new Signal<bool>(false);
        var tint = Bind(() => theme.Value with { Accent = Palette.Of(reminder.List.Color.Value) });
        var label = Bind(() => reminder.Title.Value.Trim().Length == 0 ? "New Reminder" : reminder.Title.Value);
        TextBox? title = null;
        Grid? row = null;

        bool IsThere() => store.Reminders.Peek().Contains(reminder);

        // A reminder whose title is left blank was never meant: it goes.
        void DropIfBlank()
        {
            if (IsThere() && reminder.Title.Peek().Trim().Length == 0) view.Remove(reminder);
        }

        // Focus leaving for another app (the window losing it) isn't leaving the title: it comes back with the window.
        void OnTitleLostFocus()
        {
            if (title?.Window is { HasFocus: true }) DropIfBlank();
        }

        // Keys the row itself takes when it has the keyboard; those for its boxes and buttons are theirs (Backspace in
        // a check box doesn't delete the reminder).
        void OnKey(KeyEventArgs e)
        {
            if (e.Kind != KeyEventKind.Down || e.Source != row || e.Modifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.ArrowUp:
                    view.MoveSelection(-1);
                    break;
                case Key.ArrowDown:
                    view.MoveSelection(1);
                    break;
                case Key.Enter:
                    title?.Focus();
                    title?.SelectAll();
                    break;
                case Key.Space:
                    view.SetDone(reminder, !reminder.IsDone);
                    break;
                case Key.Delete or Key.Backspace:
                    view.Remove(reminder);
                    view.FocusSelected();
                    break;
                case Key.Escape:
                    view.Selected.Value = null;
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }

        StackPanel(content: () =>
        {
            row = Grid(columns: [Auto, Fill(), Auto, Auto], columnSpacing: 10, padding: new Thickness(8, 7, 8, 7), cornerRadius: 8,
                focusable: true, background: Bind(() => chosen.Value ? Palette.RowSelection(theme.Value) : Colors.Transparent),
                // The row takes the keyboard, so assistive technology reads it: as an item of the list, by its title.
                accessibilityRole: AccessibilityRole.ListItem, accessibilityLabel: label,
                onPointerEnter: () => hovered.Value = true, onPointerLeave: () => hovered.Value = false,
                onKeyDown: OnKey,
                onPointerDown: e =>
                {
                    view.Selected.Value = reminder;
                    // A click on the row itself (not its boxes and buttons) takes the keyboard to the row; a double
                    // click edits the title.
                    if (e.ClickCount == 2) title?.Focus();
                    else row!.Focus();
                    e.Handled = true;
                },
                content: () =>
                {
                    CheckBox(new Binding<bool>(() => reminder.IsDone, done => view.SetDone(reminder, done)), style: CheckBoxStyle.Round,
                        theme: tint, verticalAlignment: Alignment.Start, accessibilityLabel: label);
                    StackPanel(column: 1, spacing: 3, content: () =>
                    {
                        Grid(columns: [Auto, Fill()], content: () =>
                        {
                            Label(() => Palette.Marks(reminder.Priority.Value) + " ", fontWeight: 700,
                                foreground: Bind(() => Palette.Of(reminder.List.Color.Value)),
                                visible: Bind(() => reminder.Priority.Value != Priority.None));
                            title = TextBox(reminder.Title, column: 1, style: TextBoxStyle.Plain, wrapping: TextWrapping.Wrap,
                                autoFocus: view.TakeFocusRequest(reminder), accessibilityLabel: "Title",
                                foreground: Bind(() => reminder.IsDone ? theme.Value.SecondaryForeground : theme.Value.Foreground),
                                onGotFocus: () => view.Selected.Value = reminder,
                                onSubmit: () =>
                                {
                                    if (reminder.Title.Peek().Trim().Length == 0) DropIfBlank();
                                    else view.Add(after: reminder);
                                },
                                onCancel: () =>
                                {
                                    if (reminder.Title.Peek().Trim().Length == 0) DropIfBlank();
                                    else row!.Focus();
                                },
                                onLostFocus: OnTitleLostFocus);
                        });
                        TextBox(reminder.Notes, multiline: true, style: TextBoxStyle.Plain, placeholder: "Notes", fontSize: 12.5f,
                            accessibilityLabel: "Notes", foreground: Bind(() => theme.Value.SecondaryForeground),
                            visible: Bind(() => reminder.Notes.Value.Length > 0 || chosen.Value),
                            onGotFocus: () => view.Selected.Value = reminder);
                        Facts(view, reminder);
                        Show(() => chosen.Value, () => Details(view, reminder));
                    });
                    Icons.Draw(Icon.Flag, 14, () => Palette.FlagColor, column: 2, verticalAlignment: Alignment.Start,
                        margin: new Thickness(0, 2, 0, 0), visible: Bind(() => reminder.Flagged.Value));
                    Button(column: 3, style: ButtonStyle.Borderless, verticalAlignment: Alignment.Start, padding: new Thickness(2),
                        visible: Bind(() => hovered.Value || chosen.Value),
                        accessibilityLabel: Bind(() => $"Details of {reminder.Title.Value}"),
                        onClick: () =>
                        {
                            view.Selected.Value = view.Selected.Peek() == reminder ? null : reminder;
                            row!.Focus();
                        },
                        content: () => Icons.Draw(Icon.Info, 16, () => Palette.Of(reminder.List.Color.Value)));
                });
            view.Register(reminder, row);
            Box(height: 1, margin: new Thickness(TextIndent, 0, 0, 0), background: Bind(() => Palette.Separator(theme.Value)));
        });
    }

    /// <summary>
    /// The line under the title: the day it is due (in red once past; not said where the heading over it says it,
    /// as Today does of what is due today and Scheduled of each day to come) and, outside its own list, the list.
    /// </summary>
    private static void Facts(TodoView view, Reminder reminder)
    {
        var theme = UseTheme();
        var showsList = Bind(() => view.IsSearching || view.Shown.Value is Showing.Smart);
        var showsDay = Bind(() => reminder.Due.Value is { } due && (view.IsSearching || view.Shown.Value switch
        {
            Showing.Smart { List: SmartList.Today } => due != view.Store.Today.Value,
            Showing.Smart { List: SmartList.Scheduled } => due < view.Store.Today.Value,
            _ => true,
        }));
        StackPanel(orientation: Orientation.Horizontal, spacing: 8,
            visible: Bind(() => showsDay.Value || showsList.Value), content: () =>
            {
                Label(() => reminder.Due.Value is { } due ? Palette.Day(due, view.Store.Today.Value) : "", fontSize: 12.5f,
                    visible: showsDay,
                    foreground: Bind(() => reminder.IsOverdue(view.Store.Today.Value) ? Palette.Overdue : theme.Value.SecondaryForeground));
                Label(() => reminder.List.Name.Value, fontSize: 12.5f, visible: showsList,
                    foreground: Bind(() => theme.Value.SecondaryForeground));
            });
    }

    /// <summary>What a chosen reminder offers: a day, a flag, a priority, and deleting it.</summary>
    private static void Details(TodoView view, Reminder reminder)
    {
        var store = view.Store;
        var theme = UseTheme();
        Grid(rows: [Auto, Auto], rowSpacing: 6, margin: new Thickness(0, 6, 0, 2), content: () =>
        {
            StackPanel(orientation: Orientation.Horizontal, spacing: 6, accessibilityLabel: "Due", content: () =>
            {
                DayButton("Today", () => store.Today.Value);
                DayButton("Tomorrow", () => store.Today.Value.AddDays(1));
                DayButton("Next Week", () => NextMonday(store.Today.Value));
                Button("No Date", style: ButtonStyle.Borderless, onClick: () => reminder.Due.Value = null,
                    visible: Bind(() => reminder.Due.Value is not null));
            });
            StackPanel(row: 1, orientation: Orientation.Horizontal, spacing: 6, content: () =>
            {
                Button(() => reminder.Flagged.Value ? "Flagged" : "Flag", onClick: () => reminder.Flagged.Value = !reminder.Flagged.Peek(),
                    style: Bind(() => reminder.Flagged.Value ? ButtonStyle.Accent : ButtonStyle.Standard),
                    theme: Bind(() => theme.Value with { Accent = Palette.FlagColor }));
                Button(() => reminder.Priority.Value == Priority.None ? "Priority" : $"Priority {Palette.Marks(reminder.Priority.Value)}",
                    onClick: () => reminder.Priority.Value = (Priority)(((int)reminder.Priority.Peek() + 1) % 4),
                    accessibilityLabel: Bind(() => $"Priority: {reminder.Priority.Value}"));
                Button("Delete", style: ButtonStyle.Borderless, foreground: Palette.Overdue, onClick: () =>
                {
                    view.Remove(reminder);
                    view.FocusSelected();
                });
            });
        });

        void DayButton(string text, Func<DateOnly> day) =>
            Button(text, onClick: () => reminder.Due.Value = Reactive.Reactive.Untracked(day),
                style: Bind(() => reminder.Due.Value == day() ? ButtonStyle.Accent : ButtonStyle.Standard));
    }

    /// <summary>The Monday after <paramref name="today"/> (a week on, on a Monday).</summary>
    public static DateOnly NextMonday(DateOnly today)
    {
        var days = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        return today.AddDays(days == 0 ? 7 : days);
    }
}
