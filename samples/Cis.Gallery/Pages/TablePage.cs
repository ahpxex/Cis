using System.Globalization;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Tables: rows of files under headings that sort them and resize their columns, with a cell the app builds.</summary>
public static class TablePage
{
    /// <summary>A file in the table: its name, kind, size in bytes, and whether it is shared.</summary>
    private sealed record FileItem(string Name, string Kind, long Size, bool Shared);

    private static readonly FileItem[] s_files =
    [
        new("Budget 2026.numbers", "Spreadsheet", 284_000, true),
        new("Cover letter.pages", "Document", 96_500, false),
        new("Holiday.mov", "Movie", 1_840_000_000, false),
        new("Invoice 0412.pdf", "PDF", 152_300, true),
        new("Logo.svg", "Image", 12_800, true),
        new("Notes.txt", "Text", 3_100, false),
        new("Photos.zip", "Archive", 512_000_000, false),
        new("Podcast episode 12.m4a", "Audio", 61_400_000, true),
        new("Presentation.key", "Presentation", 24_600_000, true),
        new("Roadmap.md", "Text", 41_000, false),
        new("Screenshot.png", "Image", 2_300_000, false),
        new("Song.flac", "Audio", 38_900_000, false),
    ];

    /// <summary>The table's columns, made for each table: a column keeps the width the user drags it to.</summary>
    private static TableColumn<FileItem>[] Columns() =>
    [
        Column<FileItem>("Name", text: f => f.Name, width: 200, fill: true, sortable: true),
        Column<FileItem>("Kind", text: f => f.Kind, width: 110, sortable: true),
        Column<FileItem>("Size", text: f => SizeText(f.Size), width: 90, align: Alignment.End, sortable: true),
        // A cell the app builds: a badge for what is shared, hidden for what isn't (a cell makes exactly one element).
        Column<FileItem>("Sharing", template: file => Badge("Shared", style: BadgeStyle.Accent, visible: Bind(() => file.Value.Shared),
            verticalAlignment: Alignment.Center, horizontalAlignment: Alignment.Start), width: 90),
    ];

    public static void Build() =>
        Page(GalleryPage.Table, () =>
        {
            Example("Files", () =>
            {
                var files = new ReactiveList<FileItem>(s_files);
                var chosen = new Signal<FileItem>(s_files[0]);
                TableSort? unsorted = null;
                var sort = new Signal<TableSort?>(unsorted);
                // The table says how to sort; the app sorts the items, and the table shows them, keeping what is chosen.
                _ = new Effect(() =>
                {
                    if (sort.Value is not { } by) return;
                    IEnumerable<FileItem> sorted = by.Column switch
                    {
                        "Kind" => s_files.OrderBy(f => f.Kind, StringComparer.CurrentCulture).ThenBy(f => f.Name, StringComparer.CurrentCulture),
                        "Size" => s_files.OrderBy(f => f.Size),
                        _ => s_files.OrderBy(f => f.Name, StringComparer.CurrentCulture),
                    };
                    files.Reset(by.Direction == SortDirection.Descending ? sorted.Reverse() : sorted);
                });
                StackPanel(spacing: 10, content: () =>
                {
                    Card(padding: 0, height: 260, clipToBounds: true, content: () =>
                        Table(files, Columns(), selected: chosen, sort: sort, rowHeight: 28, accessibilityLabel: "Files"));
                    Note(() => $"{chosen.Value.Name}: {chosen.Value.Kind.ToLowerInvariant()}, {SizeText(chosen.Value.Size)}." +
                        (sort.Value is { } by ? $" Sorted by {by.Column.ToLowerInvariant()}, {(by.Direction == SortDirection.Ascending ? "ascending" : "descending")}." : ""));
                });
            });
            Keyboard(
                ("Up, Down, Home, End", "Choose another row, as in a list box; Page Up and Page Down move a page at a time."),
                ("Tab", "Moves from the rows to the headings, and on."),
                ("Left, Right in the headings", "Move between headings; Space or Enter sorts by the one with the keyboard."),
                (UsesCtrl() ? "Alt with Left, Right" : "Option with Left, Right", "Narrow or widen the heading's column."),
                ("Down in the headings", "Goes back to the rows."));
            ScreenReader("A table reads as a table of its name: the headings first, as column headers saying which way they " +
                "sort, then each row, its cells numbered by column. Drag a heading's edge to resize its column.");
        });

    private static string SizeText(long bytes) => bytes switch
    {
        >= 1_000_000_000 => (bytes / 1e9).ToString("0.0 GB", CultureInfo.InvariantCulture),
        >= 1_000_000 => (bytes / 1e6).ToString("0.0 MB", CultureInfo.InvariantCulture),
        >= 1_000 => (bytes / 1e3).ToString("0 KB", CultureInfo.InvariantCulture),
        _ => $"{bytes} bytes",
    };
}
