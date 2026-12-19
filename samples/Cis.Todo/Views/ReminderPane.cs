using Cis.Platform;
using Cis.Reactive;
using Cis.Text;
using Cis.UI;
using static Cis.Reactive.Reactive;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>
/// The pane on the right: a button that makes a reminder, the title of what is shown (a list's can be renamed in
/// place) with how many are in it, how many are done there, and the reminders, under headings where the view groups
/// them. A click below the reminders makes another.
/// </summary>
public static class ReminderPane
{
    public static void Build(ViewState view, int column)
    {
        var window = UseWindow();
        // The toolbar sits below the strip an overlaid title bar keeps for moving the window, which takes no clicks.
        Grid(column: column, rows: [Auto, Auto, Fill()], padding: Bind(() => new Thickness(28, MathF.Max(10, window.SafeArea.Top), 20, 0)),
            background: Themed(Palette.Pane), content: () =>
            {
                Toolbar(view, window);
                // Each view has its own header: switching builds the new one (a list's title box with the list).
                Switch(() => view.IsSearching ? (object)"search" : view.Shown.Value, _ => Header(view, row: 1));
                Reminders(view, row: 2);
            });
    }

    /// <summary>The bar over the title: on the right, the buttons that export the reminders and make one.</summary>
    private static void Toolbar(ViewState view, Window window) =>
        Markup.Toolbar(minHeight: 32, accessibilityLabel: "Reminder Actions", content: () =>
        {
            Spacer();
            Button(style: ButtonStyle.Borderless, accessibilityLabel: "Export Reminders", toolTip: "Export Reminders…", padding: new Thickness(6),
                onClick: () => Export.Reminders(window, view.Store), content: () => Icon(Icons.Share, verticalAlignment: Alignment.Center));
            Button(style: ButtonStyle.Borderless, accessibilityLabel: "New Reminder", padding: new Thickness(6),
                enabled: Bind(() => view.CanAdd), onClick: () => view.Add(view.Selected.Peek()), content: () => Icon(Icons.Plus, verticalAlignment: Alignment.Center));
        });

    /// <summary>The title and count in the color of what is shown; under a list's, its options; and what is done.</summary>
    private static void Header(ViewState view, int row)
    {
        var list = Untracked(() => view.ShownList);
        var smart = Untracked(() => view.Shown.Value is Showing.Smart shown && !view.IsSearching ? shown.List : SmartList.All);
        var color = Themed(t => Palette.Text(t, list is null ? Palette.Of(smart) : Palette.Of(list.Color.Value)));
        var showsDone = list is not null || Untracked(() => view.IsShowing(SmartList.Completed));
        Grid(row: row, columns: [Fill(), Auto], rows: [Auto, Auto, Auto], columnSpacing: 12, margin: new Thickness(0, 0, 0, 10), content: () =>
        {
            if (list is null) Label(() => view.Title, fontSize: 28, fontWeight: 700, foreground: color, wrapping: TextWrapping.Wrap);
            else ListName(view, list, color);
            Label(() => $"{view.Count}", column: 1, fontSize: 28, fontWeight: 500, foreground: color, verticalAlignment: Alignment.Center);
            if (list is not null) ListOptions(view, list, row: 1);
            if (showsDone) CompletedLine(view, list, row: 2);
        });
    }

    /// <summary>A list's title, which is its name typed in place: one left blank goes back to what it was.</summary>
    private static void ListName(ViewState view, ReminderList list, Computed<Color> color)
    {
        var before = list.Name.Peek();
        TextBox(list.Name, style: TextBoxStyle.Plain, fontSize: 28, font: new FontDescription(weight: 700), foreground: color,
            selectAllOnFocus: true, focused: view.Focus.Is(new Focus.ListName(list)), accessibilityLabel: "List Name",
            onGotFocus: () => before = list.Name.Peek(),
            onSubmit: view.FocusChosen,
            onCancel: () =>
            {
                list.Name.Value = before;
                view.FocusChosen();
            },
            onLostFocus: () =>
            {
                if (string.IsNullOrWhiteSpace(list.Name.Peek())) list.Name.Value = before;
            });
    }

    /// <summary>A list's colors and the button that deletes it, asking first.</summary>
    private static void ListOptions(ViewState view, ReminderList list, int row)
    {
        var asking = new Signal<bool>(false);
        Grid(row: row, columnSpan: 2, columns: [Auto, Fill(), Auto], margin: new Thickness(0, 4, 0, 0), content: () =>
        {
            SwatchPicker(list.Color, Enum.GetValues<ListColor>(), static (color, _) => Palette.Of(color), swatchSize: 22, spacing: 4,
                verticalAlignment: Alignment.Center, accessibilityLabel: "Color");
            AskFirst(asking, Bind(() => DeleteQuestion(view, list)), confirm: "Delete List", destructive: true, onConfirm: () => view.DeleteList(list),
                column: 2, verticalAlignment: Alignment.Center,
                content: () => Button("Delete List", style: ButtonStyle.Borderless, foreground: Themed(Palette.Warning), onClick: () => asking.Value = true));
        });
    }

    private static string DeleteQuestion(ViewState view, ReminderList list) =>
        (view.Store.Count(list) + view.Store.CountDone(list)) switch
        {
            0 => "Delete this list?",
            1 => "Delete it and its reminder?",
            var count => $"Delete it and its {count} reminders?",
        };

    /// <summary>
    /// How many are done here and a button that clears them, asking first; in a list, also one that shows or hides them
    /// under the others.
    /// </summary>
    private static void CompletedLine(ViewState view, ReminderList? list, int row)
    {
        var done = Bind(() => view.Store.CountDone(list));
        var asking = new Signal<bool>(false);
        Grid(row: row, columnSpan: 2, columns: [Auto, Auto, Fill(), Auto], columnSpacing: 4, margin: new Thickness(0, 6, 0, 0),
            visible: Bind(() => done.Value > 0 || list is not null), content: () =>
            {
                Label(() => $"{done.Value} Completed", verticalAlignment: Alignment.Center, foreground: Themed(Palette.Secondary));
                AskFirst(asking, Bind(() => done.Value == 1 ? "Clear the completed one?" : $"Clear all {done.Value} completed?"), confirm: "Clear",
                    destructive: true, onConfirm: () => view.Store.ClearCompleted(list), column: 1, verticalAlignment: Alignment.Center,
                    content: () => Button("Clear", style: ButtonStyle.Borderless, enabled: Bind(() => done.Value > 0),
                        accessibilityLabel: "Clear Completed", onClick: () => asking.Value = true));
                if (list is not null)
                {
                    Button(() => list.ShowCompleted.Value ? "Hide" : "Show", column: 3, style: ButtonStyle.Borderless,
                        accessibilityLabel: Bind(() => list.ShowCompleted.Value ? "Hide Completed" : "Show Completed"),
                        onClick: () => list.ShowCompleted.Value = !list.ShowCompleted.Peek());
                }
            });
    }

    /// <summary>The reminders, section by section, or what to say when there are none.</summary>
    /// <remarks>
    /// Text or reminders dragged in from elsewhere (another app, another copy of this one) and dropped among them are
    /// made as a paste makes them; one of the window's own dropped below the rows of a list goes to its end.
    /// </remarks>
    private static void Reminders(ViewState view, int row)
    {
        Grid(row: row, content: () =>
        {
            ScrollView(accessibilityLabel: "Reminders",
                // A click below the reminders makes one (or lets the chosen one go, where none can be made).
                onPointerDown: e =>
                {
                    if (view.CanAdd) view.Add();
                    else view.Selected.Value = null;
                    e.Handled = true;
                },
                onDragOver: e => Take(view, e),
                onDrop: e =>
                {
                    if (!Take(view, e)) return;
                    if (e.LocalData is Reminder reminder) view.MoveTo(reminder, Untracked(() => view.ShownList) ?? reminder.List);
                    else if (e.Content is { } content) view.Accept(content);
                },
                content: () => StackPanel(padding: new Thickness(0, 0, 0, 60), content: () =>
                    For(() => view.Sections.Value, section => SectionView(view, section.Key), key: section => section.Key)));
            Label(() => view.IsSearching ? "No Results" : "No Reminders", fontSize: 18, horizontalAlignment: Alignment.Center,
                verticalAlignment: Alignment.Center, margin: new Thickness(0, 0, 0, 80),
                visible: Bind(() => view.Sections.Value.All(section => section.Items.IsEmpty)), foreground: Themed(t => t.DisabledForeground));
        });
    }

    /// <summary>
    /// Whether a drop among the reminders (not on a row) does something, setting what: a move of the window's own to the
    /// end of the list shown, a copy of text or reminders from elsewhere where the view takes new ones.
    /// </summary>
    private static bool Take(ViewState view, DragEventArgs e)
    {
        if (e.LocalData is Reminder)
        {
            e.Effect = Untracked(() => view.CanReorder && view.ShownList is not null) ? e.AllowedEffects & DropEffects.Move : DropEffects.None;
        }
        else if (e.HasData(ReminderTransfer.DataType) || (e.Formats & ClipboardFormats.Text) != 0)
        {
            e.Effect = Untracked(() => view.CanAdd) ? e.AllowedEffects & DropEffects.Copy : DropEffects.None;
        }
        return e.Effect != DropEffects.None;
    }

    /// <summary>A section: its heading, if it has one, and its reminders, which follow it as it changes.</summary>
    private static void SectionView(ViewState view, string key)
    {
        var section = Bind(() => view.Sections.Value.FirstOrDefault(each => each.Key == key));
        StackPanel(content: () =>
        {
            Label(() => section.Value?.Title ?? "", fontSize: 15, fontWeight: 700, margin: new Thickness(8, 16, 0, 4),
                visible: Bind(() => section.Value?.Title is not null),
                foreground: Themed(t => section.Value switch
                {
                    { List: { } list } => Palette.Text(t, Palette.Of(list.Color.Value)),
                    { Overdue: true } => Palette.Warning(t),
                    _ => t.Foreground,
                }),
                onPointerDown: e => e.Handled = true);
            For(() => section.Value?.Items ?? [], reminder => ReminderRow.Build(view, reminder), key: reminder => reminder.Id);
        });
    }
}
