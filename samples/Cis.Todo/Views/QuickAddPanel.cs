using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>
/// The panel the quick-add shortcut opens over whatever app the user works in (<see cref="TodoApp.QuickAddShortcut"/>):
/// a field for a reminder due today, on a card of its own drawing, the window around it borderless and see-through. It
/// doesn't bring the app forward (<see cref="WindowKind.NonActivating"/>): the user goes back to what they were doing as
/// it closes. Return adds the reminder (to the first list) and closes it; Escape, or turning to another window, closes
/// it with nothing added. Its title line moves it.
/// </summary>
public static class QuickAddPanel
{
    /// <summary>The panel's title, and what its field is read as.</summary>
    public const string Title = "Quick Add";

    /// <summary>What the field shows while empty.</summary>
    public const string Placeholder = "New reminder for today";

    /// <summary>The panel's card's width.</summary>
    public const float Width = 420;

    /// <summary>Room around the card for its shadow, which the panel draws (a borderless window has none of the system's).</summary>
    public const float ShadowRoom = 24;

    /// <summary>A panel adding to <paramref name="store"/>; <paramref name="added"/> is told of what it adds.</summary>
    public static Window Create(TodoStore store, Action<Reminder>? added = null)
    {
        Window? window = null;
        window = Window(Title,
            sizeToContent: SizeToContent.WidthAndHeight,
            kind: WindowKind.NonActivating,
            borderless: true,
            transparent: true,
            content: () =>
            {
                var title = new Signal<string>("");
                void Close() => window?.Close();
                void Add()
                {
                    var text = title.Peek().Trim();
                    if (text.Length > 0)
                    {
                        var list = store.Lists.Peek().FirstOrDefault() ?? store.AddList("Reminders");
                        var made = store.Add(list, [new ReminderDraft(text, Due: store.Today.Peek())]);
                        added?.Invoke(made[0]);
                    }
                    Close();
                }

                Box(padding: new Thickness(ShadowRoom), content: () =>
                {
                    Card(width: Width, padding: new Thickness(14, 10, 14, 14), shadow: Themed(theme => theme.PopupShadow), content: () =>
                    {
                        StackPanel(spacing: 8, content: () =>
                        {
                            StackPanel(orientation: Orientation.Horizontal, spacing: 6, movesWindow: true, content: () =>
                            {
                                Icon(Icons.Check, foreground: Themed(theme => theme.Accent));
                                Label("Add to Today", style: LabelStyle.Secondary, verticalAlignment: Alignment.Center);
                            });
                            TextBox(title, placeholder: Placeholder, fontSize: 17, autoFocus: true, accessibilityLabel: Title,
                                onSubmit: Add, onCancel: Close, onLostFocus: Close);
                        });
                    });
                });
            });
        return window;
    }
}
