using System.Globalization;
using Cis.Books.Epub;
using Cis.Books.Library;
using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Books;

/// <summary>
/// What there is to know of a book, on a card over the dimmed shelf: its cover, title and authors, how far it is read,
/// what its package says of it, and its description; with a button to read it and one to delete it, which asks first.
/// A click on the shelf around it, Escape or Done puts it away. While it is there it is modal: the keyboard and
/// assistive technology stay on it, and the keyboard goes back where it was when it goes.
/// </summary>
public static class BookDetails
{
    private const float CardWidth = 620;
    private const float CoverWidth = 180, CoverHeight = 270;

    public static void Create(AppState state, Book book, int columnSpan)
    {
        var confirming = new Signal<bool>(false);
        var shown = new Signal<Book?>(book);
        // The shelf, dimmed: a click on it puts the card away.
        Box(columnSpan: columnSpan, background: new Color(0, 0, 0, 0.32f), accessibilityHidden: true,
            onPointerDown: e =>
            {
                state.Details.Value = null;
                e.Handled = true;
            });
        Grid(columnSpan: columnSpan, columns: [CoverWidth, Fill()], rows: [Auto, Auto], columnSpacing: 24, rowSpacing: 20,
            width: CardWidth, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center, padding: 24, cornerRadius: 12,
            background: Themed(t => t.Surface), borderBrush: Themed(t => t.Border), borderWidth: 1, accessibilityLabel: $"About {book.Title}",
            modal: true, shadow: new BoxShadow(new Color(0, 0, 0, 0.28f), 0, 12, 36),
            onPointerDown: e => e.Handled = true,
            onKeyDown: e =>
            {
                if (e.Key != Key.Escape) return;
                if (confirming.Peek()) confirming.Value = false;
                else state.Details.Value = null;
                e.Handled = true;
            }, content: () =>
            {
                // Dates are the reader's, in the time zone of the window's clock.
                var zone = UseWindow().Dispatcher.Time.LocalTimeZone;
                BookCover.Create(state, shown, CoverWidth, CoverHeight, verticalAlignment: Alignment.Start);
                About(book, zone, column: 1);
                Actions(state, book, confirming, row: 1);
            });
    }

    private static void About(Book book, TimeZoneInfo zone, int column)
    {
        StackPanel(column: column, spacing: 4, content: () =>
        {
            Label(book.Title, fontSize: 22, fontWeight: 700, maxLines: 3);
            Label(book.Byline, fontSize: 15, maxLines: 2, foreground: Themed(Palette.Secondary));
            Facts(book, zone);
            if (!string.IsNullOrWhiteSpace(book.Description))
            {
                ScrollView(maxHeight: 150, margin: new Thickness(0, 12, 0, 0), accessibilityLabel: "Description",
                    content: () => Label(PlainText.FromMarkup(book.Description), wrapping: TextWrapping.Wrap, fontSize: 13));
            }
        });
    }

    /// <summary>What is known of the book, a fact to a line: what of it is read, and what its package says.</summary>
    private static void Facts(Book book, TimeZoneInfo zone)
    {
        var facts = new List<(string Name, Func<string> Value)> { ("Progress", () => Progress(book, zone)) };
        if (!string.IsNullOrWhiteSpace(book.Publisher)) facts.Add(("Publisher", () => book.Publisher!));
        if (!string.IsNullOrWhiteSpace(book.Published)) facts.Add(("Published", () => book.Published!));
        if (!string.IsNullOrWhiteSpace(book.Language)) facts.Add(("Language", () => LanguageName(book.Language!)));
        facts.Add(("Added", () => Date(book.Added, zone)));
        facts.Add(("Size", () => Size(book.FileSize)));
        Grid(columns: [Auto, Fill()], rows: [.. facts.Select(_ => Auto)], columnSpacing: 12, rowSpacing: 3, margin: new Thickness(0, 14, 0, 0), content: () =>
        {
            for (var row = 0; row < facts.Count; row++)
            {
                Label(facts[row].Name, row: row, fontSize: 12, foreground: Themed(Palette.Secondary));
                Label(facts[row].Value, row: row, column: 1, fontSize: 12, maxLines: 2);
            }
        });
    }

    private static void Actions(AppState state, Book book, Signal<bool> confirming, int row)
    {
        Show(() => confirming.Value,
            () => Grid(row: row, columnSpan: 2, columns: [Fill(), Auto, Auto], columnSpacing: 8, content: () =>
            {
                Label($"Delete “{book.Title}”? Its file and your place in it go too.", wrapping: TextWrapping.Wrap,
                    verticalAlignment: Alignment.Center, fontSize: 13);
                Button("Cancel", column: 1, autoFocus: true, onClick: () => confirming.Value = false);
                Button("Delete", column: 2, foreground: Palette.Problem, onClick: () => _ = state.Delete(book));
            }),
            () => Grid(row: row, columnSpan: 2, columns: [Auto, Fill(), Auto, Auto], columnSpacing: 8, content: () =>
            {
                Button("Delete…", style: ButtonStyle.Borderless, foreground: Palette.Problem, onClick: () => confirming.Value = true);
                Button(() => book.Position.Value is null ? "Read" : "Continue Reading", column: 2, style: ButtonStyle.Accent,
                    onClick: () =>
                    {
                        state.Details.Value = null;
                        _ = state.OpenBook(book);
                    });
                Button("Done", column: 3, autoFocus: true, onClick: () => state.Details.Value = null);
            }));
    }

    private static string Progress(Book book, TimeZoneInfo zone)
    {
        if (book.Position.Value is null) return "Not started";
        if (book.Progress.Value >= AppState.FinishedProgress) return "Finished";
        var percent = Math.Max(1, (int)Math.Round(book.Progress.Value * 100));
        return book.Opened.Value is { } opened ? $"{percent}% · last read {Date(opened, zone)}" : $"{percent}%";
    }

    private static string Date(DateTimeOffset date, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(date, zone).ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes} bytes"),
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0} KB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):0.0} MB"),
    };

    /// <summary>A language tag's name in English ("English" for "en-GB"); the tag as it is if it names none.</summary>
    internal static string LanguageName(string tag)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(tag.Trim());
            var name = culture.IsNeutralCulture || culture.Parent == CultureInfo.InvariantCulture ? culture.EnglishName : culture.Parent.EnglishName;
            return string.IsNullOrEmpty(name) || name.StartsWith("Unknown", StringComparison.Ordinal) ? tag : name;
        }
        catch (CultureNotFoundException)
        {
            return tag;
        }
    }
}
