using System.Globalization;
using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>
/// What the item at the right of the menu bar opens beside it (<see cref="StatusItem.Panel"/>): what is due today, each
/// ticked off in place, and a field that adds a reminder due today, with the keyboard as it opens. Return adds one and
/// stays for the next.
/// </summary>
public static class TodayPanel
{
    /// <summary>The panel's title, and what it is read as.</summary>
    public const string Title = "Due Today";

    /// <summary>What the field shows while empty.</summary>
    public const string Placeholder = "New reminder for today";

    /// <summary>How tall the list gets before it scrolls.</summary>
    private const float MostListHeight = 320;

    public static void Build(TodoStore store)
    {
        var title = new Signal<string>("");
        void Add()
        {
            var text = title.Peek().Trim();
            if (text.Length == 0) return;
            var list = store.Lists.Peek().FirstOrDefault() ?? store.AddList("Reminders");
            store.Add(list, [new ReminderDraft(text, Due: store.Today.Peek())]);
            title.Value = "";
        }

        StackPanel(spacing: 10, content: () =>
        {
            Grid(columns: [Fill(), Auto], content: () =>
            {
                Label(Title, fontSize: 15, fontWeight: 600);
                Label(Bind(() => store.Count(SmartList.Today).ToString(CultureInfo.CurrentCulture)), column: 1, style: LabelStyle.Secondary, verticalAlignment: Alignment.Center);
            });
            TextBox(title, placeholder: Placeholder, autoFocus: true, accessibilityLabel: Placeholder, onSubmit: Add);
            Show(() => store.Count(SmartList.Today) > 0,
                then: () => ScrollView(maxHeight: MostListHeight, content: () => StackPanel(spacing: 8, accessibilityRole: AccessibilityRole.List, accessibilityLabel: Title, content: () =>
                    For(() => store.Reminders.Where(reminder => store.Belongs(SmartList.Today, reminder)), reminder =>
                        CheckBox(new Binding<bool>(() => reminder.IsDone, done => store.SetDone(reminder, done)), style: CheckBoxStyle.Round,
                            text: Bind(() => reminder.IsBlank ? "New Reminder" : reminder.Title.Value),
                            theme: Themed(t => Palette.Accented(t, Palette.Of(reminder.List.Color.Value))))))),
                otherwise: () => Label("Nothing is due today.", style: LabelStyle.Secondary));
        });
    }
}
