using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>
/// What the window shows, as pages to print or save as a PDF: the title in the color of what is shown, then each
/// section's reminders in the window's order, each with its done mark (a ring, filled once done, in its list's color),
/// the marks of its priority, when it is due (overdue in red), whether it is flagged, its list outside its own, and its
/// notes; at the foot of each page the title and the page's number. The pages are of the reminders as they are when
/// the document is made into pages, not as they change after.
/// </summary>
public static class PrintedList
{
    /// <summary>The document of what <paramref name="view"/> shows, on <paramref name="paper"/> (the user's region's unless given).</summary>
    public static PrintDocument Document(ViewState view, Size? paper = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        var title = view.Title;
        var shownList = view.ShownList;
        var color = shownList is not null
            ? Palette.Of(shownList.Color.Peek())
            : view.Chosen is Showing.Smart smart ? Palette.Of(smart.List) : Palette.Of(SmartList.All);
        return new PrintDocument(() => Pages(view, title, color, shownList))
        {
            Title = title,
            PaperSize = paper ?? PaperSizes.ForCurrentRegion,
            Footer = page => () => Label($"{title} · Page {page.Number} of {page.Count}", style: LabelStyle.Secondary, fontSize: 9,
                horizontalAlignment: Alignment.Center),
        };
    }

    /// <summary>The title, then the reminders: each row is where a page may break, and a section's heading keeps to its first row.</summary>
    private static void Pages(ViewState view, string title, Color color, ReminderList? shownList)
    {
        var sections = view.Sections.Peek();
        var today = view.Store.Today.Peek();
        Label(title, fontSize: 22, fontWeight: 700, foreground: color, wrapping: TextWrapping.Wrap, margin: new Thickness(0, 0, 0, 8));
        if (sections.All(section => section.Items.IsEmpty))
        {
            Label("No Reminders", style: LabelStyle.Secondary);
            return;
        }
        foreach (var section in sections)
        {
            if (section.Items.IsEmpty) continue;
            for (var i = 0; i < section.Items.Length; i++)
            {
                var reminder = section.Items[i];
                if (i == 0 && section.Title is { } heading)
                {
                    StackPanel(content: () =>
                    {
                        Label(heading, fontSize: 13, fontWeight: 700, foreground: section.Overdue ? Palette.Overdue : color,
                            margin: new Thickness(0, 10, 0, 0));
                        Row(reminder, today, shownList);
                    });
                }
                else
                {
                    Row(reminder, today, shownList);
                }
            }
        }
    }

    private static void Row(Reminder reminder, DateOnly today, ReminderList? shownList)
    {
        var done = reminder.Completed.Peek() is not null;
        var listColor = Palette.Of(reminder.List.Color.Peek());
        var marks = Words.Marks(reminder.Priority.Peek());
        var title = reminder.Title.Peek();
        var notes = reminder.Notes.Peek();
        var details = Details(reminder, today, shownList);
        Grid(columns: [Auto, Fill()], columnSpacing: 8, margin: new Thickness(0, 6, 0, 0), content: () =>
        {
            Box(width: 13, height: 13, cornerRadius: 6.5f, borderWidth: 1.5f, borderBrush: listColor, background: done ? (BrushValue?)listColor : null,
                verticalAlignment: Alignment.Start, margin: new Thickness(0, 2, 0, 0));
            StackPanel(column: 1, spacing: 1, content: () =>
            {
                Label(marks.Length > 0 ? $"{marks} {title}" : title, wrapping: TextWrapping.Wrap,
                    style: done ? LabelStyle.Secondary : LabelStyle.Standard);
                if (details.Length > 0)
                {
                    var overdue = !done && reminder.Due.Peek() is { } due && due < today;
                    Label(details, fontSize: 11, style: LabelStyle.Secondary, foreground: overdue ? (BrushValue?)Palette.Overdue : null);
                }
                if (notes.Length > 0) Label(notes, fontSize: 11, style: LabelStyle.Secondary, wrapping: TextWrapping.Wrap);
            });
        });
    }

    /// <summary>When it is due, whether it is flagged, and its list where the page isn't its list's: "Tomorrow · Flagged · Work".</summary>
    private static string Details(Reminder reminder, DateOnly today, ReminderList? shownList)
    {
        var parts = new List<string>(3);
        if (reminder.Due.Peek() is { } due) parts.Add(Words.Day(due, today));
        if (reminder.Flagged.Peek()) parts.Add("Flagged");
        if (shownList is null) parts.Add(reminder.List.Name.Peek());
        return string.Join(" · ", parts);
    }
}
