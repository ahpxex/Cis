using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>
/// The todo window: a box to add items, the list (each item ticked off, edited in place or deleted), and under it how
/// many are left, filters, and a button that clears what is done.
/// </summary>
public static class TodoWindow
{
    public static Window Create(TodoList list, Size? size = null) =>
        Window("Todos", size: size ?? new Size(520, 620), content: () => TodoPage(list));

    /// <summary>The whole app: the window's content.</summary>
    public static void TodoPage(TodoList list)
    {
        var filter = new Signal<TodoFilter>(TodoFilter.All);
        Grid(rows: [Auto, Auto, Fill(), Auto], rowSpacing: 16, padding: 24, content: () =>
        {
            Label("Todos", fontSize: 28, fontWeight: 700);
            NewItem(list, row: 1);
            Items(list, filter, row: 2);
            Footer(list, filter, row: 3);
        });
    }

    /// <summary>Where a new item is typed: Enter or the button adds it, and the box empties for the next one.</summary>
    private static void NewItem(TodoList list, int row)
    {
        var draft = new Signal<string>("");
        void Add()
        {
            if (list.Add(draft.Peek()) is not null) draft.Value = "";
        }
        Grid(row: row, columns: [Fill(), Auto], columnSpacing: 8, content: () =>
        {
            TextBox(draft, placeholder: "What needs to be done?", autoFocus: true, onSubmit: Add,
                accessibilityLabel: "New todo");
            Button("Add", column: 1, onClick: Add, style: ButtonStyle.Accent, enabled: Bind(() => draft.Value.Trim().Length > 0));
        });
    }

    /// <summary>The items the filter shows, in a card that scrolls when they don't fit, or what to say when there are none.</summary>
    private static void Items(TodoList list, Signal<TodoFilter> filter, int row)
    {
        var theme = UseTheme();
        Box(row: row, background: Bind(() => theme.Value.Surface), borderBrush: Bind(() => theme.Value.Border), borderWidth: 1,
            cornerRadius: 10, clipToBounds: true, content: () =>
            {
                ScrollView(content: () =>
                    StackPanel(padding: 6, content: () =>
                        For(() => list.Shown(filter.Value), item => Item(list, item), key: item => item.Id)));
                Show(() => !list.Shown(filter.Value).Any(), () =>
                    Label(() => filter.Value switch
                    {
                        TodoFilter.Active => "Nothing left to do.",
                        TodoFilter.Done => "Nothing done yet.",
                        _ => "Nothing to do. Type something above and press Enter.",
                    }, foreground: Bind(() => theme.Value.SecondaryForeground),
                        horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center));
            });
    }

    /// <summary>
    /// One item: a box that ticks it off, its title (double-click it, or press Edit, to change it in place) and a button
    /// that deletes it.
    /// </summary>
    private static void Item(TodoList list, TodoItem item)
    {
        var editing = new Signal<bool>(false);
        var theme = UseTheme();
        Grid(columns: [Auto, Fill(), Auto, Auto], columnSpacing: 6, minHeight: 40, padding: new Thickness(8, 4), content: () =>
        {
            CheckBox(item.Done, verticalAlignment: Alignment.Center, accessibilityLabel: Bind(() => item.Title.Value));
            Show(() => editing.Value,
                () => Editor(list, item, editing),
                () => Label(() => item.Title.Value, column: 1, wrapping: TextWrapping.Wrap, margin: new Thickness(4, 0),
                    verticalAlignment: Alignment.Center,
                    foreground: Bind(() => item.Done.Value ? theme.Value.SecondaryForeground : theme.Value.Foreground),
                    onPointerDown: e =>
                    {
                        if (e.ClickCount != 2) return;
                        editing.Value = true;
                        e.Handled = true;
                    }));
            Button("Edit", column: 2, verticalAlignment: Alignment.Center, onClick: () => editing.Value = true,
                visible: Bind(() => !editing.Value), accessibilityLabel: Bind(() => $"Edit {item.Title.Value}"));
            Button("Delete", column: 3, verticalAlignment: Alignment.Center, onClick: () => list.Remove(item),
                accessibilityLabel: Bind(() => $"Delete {item.Title.Value}"));
        });
    }

    /// <summary>
    /// Edits an item's title in place: Enter or leaving the box keeps the change (an empty title deletes the item),
    /// Escape drops it.
    /// </summary>
    private static void Editor(TodoList list, TodoItem item, Signal<bool> editing)
    {
        var draft = new Signal<string>(item.Title.Peek());
        void Commit()
        {
            // Leaving after Enter or Escape finds the editor already closed.
            if (!editing.Peek()) return;
            editing.Value = false;
            list.Rename(item, draft.Peek());
        }
        TextBox(draft, column: 1, autoFocus: true, verticalAlignment: Alignment.Center, onSubmit: Commit,
            onCancel: () => editing.Value = false, onLostFocus: Commit, accessibilityLabel: "Edit todo");
    }

    /// <summary>How many items are left, the filters, and the button that clears what is done; shown once there are items.</summary>
    private static void Footer(TodoList list, Signal<TodoFilter> filter, int row)
    {
        var theme = UseTheme();
        Grid(row: row, columns: [Fill(), Auto, Auto], columnSpacing: 12, visible: Bind(() => !list.Items.Value.IsEmpty), content: () =>
        {
            Label(() => list.Remaining == 1 ? "1 item left" : $"{list.Remaining} items left",
                foreground: Bind(() => theme.Value.SecondaryForeground), verticalAlignment: Alignment.Center);
            StackPanel(column: 1, orientation: Orientation.Horizontal, spacing: 4, accessibilityLabel: "Show", content: () =>
            {
                foreach (var shown in Enum.GetValues<TodoFilter>())
                {
                    Button(shown.ToString(), onClick: () => filter.Value = shown, style: Bind(() => filter.Value == shown ? ButtonStyle.Accent : ButtonStyle.Standard));
                }
            });
            Button("Clear completed", column: 2, onClick: list.ClearDone, enabled: Bind(() => list.DoneCount > 0));
        });
    }
}
