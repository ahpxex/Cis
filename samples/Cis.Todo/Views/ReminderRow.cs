using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.Reactive.Reactive;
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
/// <para>
/// Dragged by the row itself (not its title, where a drag selects words), a reminder goes before or after the row it
/// is dropped on, whichever half of it the pointer is over, and shows where by a line; dragged out of the app it is
/// its title, as text and in HTML, and in full as the app's own kind for another copy of the app.
/// </para>
/// </remarks>
public static class ReminderRow
{
    /// <summary>How far the title is from the row's left edge: where the line under it starts.</summary>
    private const float TextIndent = 40;

    /// <summary>Where a reminder dragged over the row would go.</summary>
    private enum DropSide
    {
        None,
        Before,
        After,
    }

    public static void Build(ViewState view, Reminder reminder)
    {
        var chosen = Bind(() => view.Selected.Value == reminder);
        var hovered = new Signal<bool>(false);
        var label = Bind(() => reminder.IsBlank ? "New Reminder" : reminder.Title.Value);
        var dropSide = new Signal<DropSide>(DropSide.None);
        Element? row = null;
        // The line showing where a dragged reminder goes lies over the row, not in its layout: rows don't move under the pointer.
        row = Grid(onDragOver: e => dropSide.Value = Take(e) ? Side(e) : DropSide.None, onDragLeave: () => dropSide.Value = DropSide.None,
            onDrop: e =>
            {
                if (Take(e) && e.LocalData is Reminder dragged) view.MoveNextTo(dragged, reminder, after: Side(e) == DropSide.After);
            }, content: () =>
        {
            StackPanel(content: () =>
            {
                // In high contrast the chosen row is outlined, the outline's width taken from the padding so nothing moves.
                Grid(columns: [Auto, Fill(), Auto, Auto], columnSpacing: 10, cornerRadius: 8,
                    padding: Themed(t => new Thickness(8 - Palette.RowOutlineWidth(t), 7 - Palette.RowOutlineWidth(t))),
                    focusable: true, focused: view.Focus.Is(new Focus.Row(reminder)),
                    background: Themed(t => chosen.Value ? Palette.RowSelection(t) : Colors.Transparent),
                    borderWidth: Themed(Palette.RowOutlineWidth), borderBrush: Themed(t => chosen.Value ? Palette.RowOutline(t) : Colors.Transparent),
                    dragSource: () => reminder.IsBlank ? null : new DragData
                    {
                        Content = ReminderTransfer.Content([reminder]),
                        LocalData = reminder,
                        AllowedWithin = DropEffects.Move,
                    },
                    // The row takes the keyboard, so assistive technology reads it: as an item of the list, by its title.
                    accessibilityRole: AccessibilityRole.ListItem, accessibilityLabel: label, accessibilitySelected: chosen,
                    onPointerEnter: () => hovered.Value = true, onPointerLeave: () => hovered.Value = false,
                    onKeyDown: e => OnKey(view, reminder, e),
                    // A click on the row itself (not its boxes and buttons) chooses it; a double click edits the title.
                    onPointerDown: e =>
                    {
                        view.Choose(reminder, edit: e.ClickCount == 2);
                        e.Handled = true;
                    },
                    content: () =>
                    {
                        CheckBox(new Binding<bool>(() => reminder.IsDone, done => view.SetDone(reminder, done)), style: CheckBoxStyle.Round,
                            theme: Themed(t => Palette.Accented(t, Palette.Of(reminder.List.Color.Value))), verticalAlignment: Alignment.Start,
                            accessibilityLabel: label);
                        StackPanel(column: 1, spacing: 3, content: () =>
                        {
                            Title(view, reminder);
                            TextBox(reminder.Notes, multiline: true, style: TextBoxStyle.Plain, placeholder: "Notes", fontSize: 12.5f,
                                accessibilityLabel: "Notes", foreground: Themed(Palette.Secondary),
                                visible: Bind(() => reminder.Notes.Value.Length > 0 || chosen.Value), onGotFocus: () => view.Selected.Value = reminder);
                            Facts(view, reminder);
                            Show(() => chosen.Value, () => Details(view, reminder));
                        });
                        Icon(Icons.Flag, size: 14, foreground: Themed(t => Palette.Mark(t, Palette.FlagColor)), column: 2, verticalAlignment: Alignment.Start,
                            margin: new Thickness(0, 2, 0, 0), visible: reminder.Flagged);
                        Button(column: 3, style: ButtonStyle.Borderless, verticalAlignment: Alignment.Start, padding: new Thickness(2),
                            visible: Bind(() => hovered.Value || chosen.Value), accessibilityLabel: Bind(() => $"Details of {label.Value}"),
                            onClick: () => view.ToggleChosen(reminder),
                            content: () => Icon(Icons.Info, foreground: Themed(t => Palette.Mark(t, Palette.Of(reminder.List.Color.Value))), verticalAlignment: Alignment.Center));
                    });
                Box(height: 1, margin: new Thickness(TextIndent, 0, 0, 0), background: Themed(Palette.Separator));
            });
            Box(height: 2, cornerRadius: 1, margin: new Thickness(TextIndent - 4, 0, 0, 0), background: Themed(t => t.Accent),
                verticalAlignment: Bind(() => dropSide.Value == DropSide.After ? Alignment.End : Alignment.Start),
                visible: Bind(() => dropSide.Value != DropSide.None));
        });

        // Another reminder of this window's, where the view keeps the order it is put in: it moves here. This one,
        // over itself, stays where it is: nothing further up takes it (the pane would move it to the end).
        bool Take(DragEventArgs e)
        {
            if (e.LocalData == reminder) e.Handled = true;
            if (e.LocalData is not Reminder dragged || dragged == reminder || (e.AllowedEffects & DropEffects.Move) == 0 || !Untracked(() => view.CanReorder)) return false;
            e.Effect = DropEffects.Move;
            return true;
        }

        DropSide Side(DragEventArgs e) =>
            row is not null && e.GetPosition(row).Y > row.Bounds.Height / 2 ? DropSide.After : DropSide.Before;
    }

    /// <summary>
    /// The keys the row takes while it has the keyboard itself; those for its boxes and buttons are theirs (Backspace
    /// in a check box doesn't delete the reminder).
    /// </summary>
    private static void OnKey(ViewState view, Reminder reminder, KeyEventArgs e)
    {
        if (e.Kind != KeyEventKind.Down || e.Modifiers != KeyModifiers.None || view.Focus.Peek() != new Focus.Row(reminder)) return;
        switch (e.Key)
        {
            case Key.ArrowUp:
                view.MoveSelection(-1);
                break;
            case Key.ArrowDown:
                view.MoveSelection(1);
                break;
            case Key.Enter:
                view.Choose(reminder, edit: true);
                break;
            case Key.Space:
                view.SetDone(reminder, !reminder.IsDone);
                break;
            case Key.Delete or Key.Backspace:
                view.Delete(reminder);
                break;
            case Key.Escape:
                view.Selected.Value = null;
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>The title, typed in place, after the marks of its priority.</summary>
    private static void Title(ViewState view, Reminder reminder)
    {
        var window = UseWindow();
        Grid(columns: [Auto, Fill()], content: () =>
        {
            // Marks to the eye, words to the ear: "!!!" read out is no help. The gap is a margin: a space ending a line
            // takes no room.
            Label(() => Words.Marks(reminder.Priority.Value), fontWeight: 700, margin: new Thickness(0, 0, 4, 0),
                foreground: Themed(t => Palette.Text(t, Palette.Of(reminder.List.Color.Value))),
                visible: Bind(() => reminder.Priority.Value != Priority.None), accessibilityLabel: Bind(() => Words.PriorityName(reminder.Priority.Value)));
            TextBox(reminder.Title, column: 1, style: TextBoxStyle.Plain, wrapping: TextWrapping.Wrap, selectAllOnFocus: true,
                checksSpelling: true, focused: view.Focus.Is(new Focus.Title(reminder)), accessibilityLabel: "Title",
                foreground: Themed(t => reminder.IsDone ? t.SecondaryForeground : t.Foreground),
                onGotFocus: () => view.Selected.Value = reminder,
                onSubmit: () =>
                {
                    if (reminder.IsBlank) view.DropIfBlank(reminder);
                    else view.Add(after: reminder);
                },
                onCancel: () =>
                {
                    if (reminder.IsBlank) view.DropIfBlank(reminder);
                    else view.Choose(reminder);
                },
                // Focus leaving for another app (the window losing it) isn't leaving the title: it comes back with the window.
                onLostFocus: () =>
                {
                    if (window.HasFocus) view.DropIfBlank(reminder);
                });
        });
    }

    /// <summary>
    /// The line under the title: the day it is due (in red once past; not said where the heading over it says it,
    /// as Today does of what is due today and Scheduled of each day to come) and, outside its own list, the list.
    /// </summary>
    private static void Facts(ViewState view, Reminder reminder)
    {
        var today = view.Store.Today;
        var showsList = Bind(() => view.IsSearching || view.Shown.Value is Showing.Smart);
        var showsDay = Bind(() => reminder.Due.Value is { } due && (view.IsSearching || view.Shown.Value switch
        {
            Showing.Smart { List: SmartList.Today } => due != today.Value,
            Showing.Smart { List: SmartList.Scheduled } => due < today.Value,
            _ => true,
        }));
        StackPanel(orientation: Orientation.Horizontal, spacing: 8, visible: Bind(() => showsDay.Value || showsList.Value), content: () =>
        {
            Label(() => reminder.Due.Value is { } due ? Words.Day(due, today.Value) : "", fontSize: 12.5f, visible: showsDay,
                foreground: Themed(t => reminder.IsOverdue(today.Value) ? Palette.Warning(t) : t.SecondaryForeground));
            Label(() => reminder.List.Name.Value, fontSize: 12.5f, visible: showsList, foreground: Themed(Palette.Secondary));
        });
    }

    /// <summary>What a chosen reminder offers: a day, a flag, a priority, and deleting it.</summary>
    private static void Details(ViewState view, Reminder reminder)
    {
        var today = view.Store.Today;
        Grid(rows: [Auto, Auto], rowSpacing: 6, margin: new Thickness(0, 6, 0, 2), content: () =>
        {
            // Each row wraps onto another line in a narrow window.
            Flex(wrap: true, spacing: 6, lineSpacing: 6, accessibilityLabel: "Due", content: () =>
            {
                DayButton("Today", () => today.Value);
                DayButton("Tomorrow", () => today.Value.AddDays(1));
                DayButton("Next Week", () => Words.NextMonday(today.Value));
                Button("No Date", style: ButtonStyle.Borderless, onClick: () => reminder.Due.Value = null,
                    visible: Bind(() => reminder.Due.Value is not null));
            });
            Flex(row: 1, wrap: true, spacing: 6, lineSpacing: 6, content: () =>
            {
                Button(() => reminder.Flagged.Value ? "Flagged" : "Flag", onClick: () => reminder.Flagged.Value = !reminder.Flagged.Peek(),
                    style: Bind(() => reminder.Flagged.Value ? ButtonStyle.Accent : ButtonStyle.Standard),
                    theme: Themed(t => Palette.Accented(t, Palette.FlagColor)));
                Button(() => reminder.Priority.Value == Priority.None ? "Priority" : $"Priority {Words.Marks(reminder.Priority.Value)}",
                    onClick: () => reminder.Priority.Value = (Priority)(((int)reminder.Priority.Peek() + 1) % 4),
                    accessibilityLabel: Bind(() => $"Priority: {reminder.Priority.Value}"));
                Button("Delete", style: ButtonStyle.Borderless, foreground: Themed(Palette.Warning), onClick: () => view.Delete(reminder));
            });
        });

        void DayButton(string text, Func<DateOnly> day) =>
            Button(text, onClick: () => reminder.Due.Value = Untracked(day),
                style: Bind(() => reminder.Due.Value == day() ? ButtonStyle.Accent : ButtonStyle.Standard));
    }
}
