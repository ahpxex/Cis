using System.Globalization;
using Cis.Reactive;
using Cis.Text;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>
/// The pane on the right: a button that makes a reminder, the title of what is shown (a list's can be renamed in
/// place) with how many are in it, how many are done there, and the reminders, under headings where the view groups
/// them. A click below the reminders makes another.
/// </summary>
public static class ReminderPane
{
    public static void Build(TodoView view, int column)
    {
        var theme = UseTheme();
        var window = UseWindow();
        // The toolbar sits below the strip an overlaid title bar keeps for moving the window, which takes no clicks.
        Grid(column: column, rows: [Auto, Auto, Fill()], padding: Bind(() => new Thickness(28, MathF.Max(10, window.SafeArea.Top), 20, 0)),
            background: Bind(() => Palette.Pane(theme.Value)), content: () =>
            {
                Toolbar(view);
                // Each view has its own header: switching builds the new one (a list's title box with the list).
                Switch(() => view.IsSearching ? (object)"search" : view.Shown.Value, _ => Header(view, row: 1));
                Reminders(view, row: 2);
            });
    }

    /// <summary>The bar over the title: a list's options on the left, a button that makes a reminder on the right.</summary>
    private static void Toolbar(TodoView view)
    {
        Grid(columns: [Fill(), Auto], minHeight: 32, content: () =>
        {
            Button(column: 1, style: ButtonStyle.Borderless, accessibilityLabel: "New Reminder", padding: new Thickness(6),
                enabled: Bind(() => view.CanAdd), onClick: () => view.Add(view.Selected.Peek()),
                content: () => Icons.Draw(Icon.Plus, 16));
        });
    }

    private static void Header(TodoView view, int row)
    {
        var shown = Reactive.Reactive.Untracked(() => view.IsSearching ? null : view.Shown.Value);
        var list = (shown as Showing.Custom)?.List;
        var color = Bind(() => view.TitleColor);
        Grid(row: row, columns: [Fill(), Auto], rows: [Auto, Auto, Auto], columnSpacing: 12, margin: new Thickness(0, 0, 0, 10), content: () =>
        {
            if (list is not null) ListTitle(view, list, color);
            else Label(() => view.Title, fontSize: 28, fontWeight: 700, foreground: color, wrapping: TextWrapping.Wrap);
            Label(() => view.Count.ToString(CultureInfo.InvariantCulture), column: 1, fontSize: 28, fontWeight: 500, foreground: color,
                verticalAlignment: Alignment.Center);
            if (list is not null) ListOptions(view, list, row: 1);
            if (shown is Showing.Custom or Showing.Smart { List: SmartList.Completed }) CompletedLine(view, list, row: 2);
        });
    }

    /// <summary>A list's title, which is its name typed in place: one left blank goes back to what it was.</summary>
    private static void ListTitle(TodoView view, ReminderList list, Computed<Color> color)
    {
        var before = list.Name.Peek();
        TextBox? box = null;
        box = TextBox(list.Name, style: TextBoxStyle.Plain, fontSize: 28, font: new FontDescription(weight: 700),
            foreground: color, accessibilityLabel: "List Name", autoFocus: view.TakeRenameRequest(list),
            onGotFocus: () =>
            {
                before = list.Name.Peek();
                box!.SelectAll();
            },
            onSubmit: () => view.FocusSelected(),
            onCancel: () =>
            {
                list.Name.Value = before;
                view.FocusSelected();
            },
            onLostFocus: () =>
            {
                if (list.Name.Peek().Trim().Length == 0) list.Name.Value = before;
            });
    }

    /// <summary>A list's colors and the button that deletes it (asking first, in place).</summary>
    private static void ListOptions(TodoView view, ReminderList list, int row)
    {
        var asking = new Signal<bool>(false);
        Grid(row: row, columnSpan: 2, columns: [Auto, Fill(), Auto], margin: new Thickness(0, 4, 0, 0), content: () =>
        {
            StackPanel(orientation: Orientation.Horizontal, spacing: 4, accessibilityLabel: "Color", content: () =>
            {
                foreach (var each in Enum.GetValues<ListColor>()) ColorDot(list, each);
            });
            Show(() => asking.Value,
                () => StackPanel(column: 2, orientation: Orientation.Horizontal, spacing: 6, content: () =>
                {
                    var theme = UseTheme();
                    Label(() => DeleteQuestion(view, list), verticalAlignment: Alignment.Center,
                        foreground: Bind(() => theme.Value.SecondaryForeground));
                    Button("Delete", style: ButtonStyle.Accent, theme: Bind(() => theme.Value with { Accent = Palette.Overdue }),
                        accessibilityLabel: "Confirm Delete List", onClick: () =>
                        {
                            view.Store.RemoveList(list);
                            view.Show(new Showing.Smart(SmartList.Today));
                        });
                    Button("Cancel", onClick: () => asking.Value = false);
                }),
                () => Button("Delete List", column: 2, style: ButtonStyle.Borderless, foreground: Palette.Overdue,
                    onClick: () => asking.Value = true));
        });
    }

    private static string DeleteQuestion(TodoView view, ReminderList list)
    {
        var count = view.Store.Reminders.Value.Count(reminder => reminder.List == list);
        return count == 0 ? "Delete this list?" : count == 1 ? "Delete it and its reminder?" : $"Delete it and its {count} reminders?";
    }

    /// <summary>A dot in one of the colors: a ring marks the list's.</summary>
    private static void ColorDot(ReminderList list, ListColor color)
    {
        Button(style: ButtonStyle.Plain, cornerRadius: 11, accessibilityLabel: color.ToString(), onClick: () => list.Color.Value = color,
            content: () => Paint((context, size) =>
            {
                var center = new Point(size.Width / 2, size.Height / 2);
                if (list.Color.Value == color) context.DrawCircleOutline(center, 10, 1.5f, Palette.Of(color));
                context.FillCircle(center, 7, Palette.Of(color));
            }, width: 22, height: 22));
    }

    /// <summary>
    /// How many are done here and a button that clears them; in a list, also one that shows or hides them under the
    /// others. Clearing asks first, in place.
    /// </summary>
    private static void CompletedLine(TodoView view, ReminderList? list, int row)
    {
        var theme = UseTheme();
        var asking = new Signal<bool>(false);
        var done = Bind(() => view.Store.CountDone(list));
        Grid(row: row, columnSpan: 2, columns: [Auto, Auto, Fill(), Auto], columnSpacing: 4, margin: new Thickness(0, 6, 0, 0),
            visible: Bind(() => done.Value > 0 || list is not null), content: () =>
            {
                Label(() => $"{done.Value} Completed", verticalAlignment: Alignment.Center,
                    foreground: Bind(() => theme.Value.SecondaryForeground));
                Show(() => asking.Value,
                    () => StackPanel(column: 1, orientation: Orientation.Horizontal, spacing: 4, content: () =>
                    {
                        Button("Clear All", style: ButtonStyle.Borderless, foreground: Palette.Overdue, accessibilityLabel: "Confirm Clear",
                            onClick: () =>
                            {
                                view.Store.ClearCompleted(list);
                                asking.Value = false;
                            });
                        Button("Cancel", style: ButtonStyle.Borderless, onClick: () => asking.Value = false);
                    }),
                    () => Button("Clear", column: 1, style: ButtonStyle.Borderless, enabled: Bind(() => done.Value > 0),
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
    private static void Reminders(TodoView view, int row)
    {
        var theme = UseTheme();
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
                content: () => StackPanel(padding: new Thickness(0, 0, 0, 60), content: () =>
                    For(() => view.Sections.Value, section => SectionView(view, section.Key), key: section => section.Key)));
            Label(() => view.IsSearching ? "No Results" : "No Reminders", fontSize: 18, horizontalAlignment: Alignment.Center,
                verticalAlignment: Alignment.Center, margin: new Thickness(0, 0, 0, 80),
                visible: Bind(() => view.Sections.Value.All(section => section.Items.IsEmpty)),
                foreground: Bind(() => theme.Value.DisabledForeground));
        });
    }

    /// <summary>A section: its heading, if it has one, and its reminders, which follow it as it changes.</summary>
    private static void SectionView(TodoView view, string key)
    {
        var theme = UseTheme();
        var section = Bind(() => view.Sections.Value.FirstOrDefault(each => each.Key == key));
        StackPanel(content: () =>
        {
            Label(() => section.Value?.Title ?? "", fontSize: 15, fontWeight: 700, margin: new Thickness(8, 16, 0, 4),
                visible: Bind(() => section.Value?.Title is not null),
                foreground: Bind(() => section.Value switch
                {
                    { List: { } list } => Palette.Of(list.Color.Value),
                    { Key: "overdue" } => Palette.Overdue,
                    _ => theme.Value.Foreground,
                }),
                onPointerDown: e => e.Handled = true);
            For(() => section.Value?.Items ?? [], reminder => ReminderRow.Build(view, reminder), key: reminder => reminder.Id);
        });
    }
}
