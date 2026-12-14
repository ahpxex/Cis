using Cis.Books.Library;
using Cis.Platform;

namespace Cis.Books.Tests;

/// <summary>Highlights as the reader makes them: from the words selected, colored, noted, taken in by a wider one, found in the contents, and taken away.</summary>
public sealed class HighlightsTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-highlights-");

    private string Library => Path.Combine(_folder.FullName, "Library");

    private string MakeBook()
    {
        var paragraphs = string.Concat(Enumerable.Range(1, 8).Select(i => $"<p>Paragraph {i} of the first part, which goes on for a while.</p>"));
        return new EpubBuilder { Title = "Parts", Identifier = "parts" }
            .Chapter("One", $"<h1>One</h1>{paragraphs}")
            .Chapter("Two", "<h1>Two</h1><p>Second part.</p>")
            .BuildFile(_folder.FullName, "parts.epub");
    }

    private static BooksHarness Open(string library, string book)
    {
        var ui = new BooksHarness(library, [book]);
        ui.WaitFor(ui.State.Opening);
        ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
        return ui;
    }

    /// <summary>Selects <paramref name="words"/> on the page, as assistive technology does (the page's text, read and selected).</summary>
    private static TextRange Select(BooksHarness ui, string words, int extra = 0)
    {
        var text = ui.Page("Parts").Text!;
        var start = text.GetText(new TextRange(0, text.Length)).IndexOf(words, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var range = new TextRange(start, start + words.Length + extra);
        text.SetSelection(range);
        ui.Frames();
        return range;
    }

    [Fact]
    public void Words_selected_are_highlighted_colored_noted_widened_and_taken_away()
    {
        using (var ui = Open(Library, MakeBook()))
        {
            var session = ui.State.Reading.Peek()!;
            // Nothing selected, nothing to highlight.
            Assert.True(ui.Find("Highlight", AccessibilityRole.Button).States.HasFlag(AccessibilityStates.Disabled));

            // Highlighted from the toolbar (the line break selected before the words left out), it opens to be colored and noted.
            var first = Select(ui, "\nParagraph 1 of the first part");
            ui.Click("Highlight", AccessibilityRole.Button);
            ui.WaitUntil(() => session.Highlights.Peek().Length == 1);
            var made = session.Highlights.Peek()[0];
            Assert.Equal((0, first.Start + 1, first.End, HighlightColor.Yellow), (made.Part, made.Start, made.End, made.Color));
            Assert.Equal("Paragraph 1 of the first part", made.Excerpt);
            Assert.True(ui.Has("Note"));
            ui.View.SendText("Where it starts.");
            ui.Frames();
            ui.Click("Green", AccessibilityRole.RadioButton);
            Assert.Equal((HighlightColor.Green, "Where it starts."), (session.Highlights.Peek()[0].Color, session.Highlights.Peek()[0].Note));
            ui.Press(Key.Escape);
            Assert.False(ui.Has("Note"));
            // The words were unselected, so the highlight shows as it is.
            Assert.Equal(new TextRange(first.End, first.End), ui.Page("Parts").Text!.Selection);
            Cis.Testing.Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "highlights-light");

            // Words reaching into it, highlighted with the shortcut, take it in: one highlight over both, in the color last
            // chosen, with its note.
            var wider = Select(ui, "first part, which goes on for a while.\nParagraph 2");
            Assert.True(ui.Press(Key.H, ui.Platform.KeyBindings.ShortcutModifier() | KeyModifiers.Shift));
            ui.WaitUntil(() => session.Highlights.Peek() is [{ End: var end }] && end == wider.End);
            var merged = session.Highlights.Peek()[0];
            Assert.Equal((made.Start, wider.End, HighlightColor.Green, "Where it starts."), (merged.Start, merged.End, merged.Color, merged.Note));
            ui.Press(Key.Escape);

            // Found in the contents from the next part, going back to it.
            ui.Press(Key.End);
            ui.Press(Key.ArrowRight);
            ui.WaitFor(session.Moving);
            ui.Click("Contents", AccessibilityRole.ToggleButton);
            Assert.True(ui.Has("Highlights"));
            // Read with its note.
            ui.Click($"One: {merged.Excerpt}. Note: {merged.Note}");
            ui.WaitFor(session.Moving);
            Assert.Equal(merged.Position, session.Position);
        }

        // Kept: opened again, a click on it shows it, to take it away.
        using var again = new BooksHarness(Library);
        again.WaitFor(again.State.Opening);
        again.Click("Parts", AccessibilityRole.ListItem);
        again.WaitUntil(() => again.State.Reading.Peek()?.Shown.Peek() is not null);
        var reopened = again.State.Reading.Peek()!;
        again.WaitUntil(() => reopened.Highlights.Peek().Length == 1);
        var kept = reopened.Highlights.Peek()[0];
        Assert.Equal((HighlightColor.Green, "Where it starts."), (kept.Color, kept.Note));
        var text = again.Page("Parts").Text!;
        again.Click(text.GetBounds(new TextRange(kept.Start + 2, kept.Start + 3)).Center);
        Assert.True(again.Has("Note"));
        again.Click("Remove Highlight", AccessibilityRole.Button);
        Assert.Empty(reopened.Highlights.Peek());
        Assert.False(again.Has("Note"));
        again.WaitFor(again.State.Library.Peek()!.Highlights(reopened.Book));
    }

    [Fact]
    public void Only_space_selected_highlights_nothing()
    {
        using var ui = Open(Library, MakeBook());
        var session = ui.State.Reading.Peek()!;
        var text = ui.Page("Parts").Text!;
        var all = text.GetText(new TextRange(0, text.Length));
        var space = all.IndexOf(' ', StringComparison.Ordinal);
        ui.Do(() => session.AddHighlight(space, space + 1, HighlightColor.Blue));
        Assert.Empty(session.Highlights.Peek());
    }

    [Fact]
    public void A_highlight_and_the_highlights_in_the_contents_look_right()
    {
        using var ui = Open(Library, MakeBook());
        var session = ui.State.Reading.Peek()!;
        Select(ui, "Paragraph 3 of the first part");
        ui.Click("Highlight", AccessibilityRole.Button);
        ui.WaitUntil(() => session.Highlights.Peek().Length == 1);
        ui.View.SendText("A note on it.");
        ui.Click("Pink", AccessibilityRole.RadioButton);
        Cis.Testing.Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "highlight-panel-light");
        ui.Press(Key.Escape);
        ui.Click("Contents", AccessibilityRole.ToggleButton);
        Cis.Testing.Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "highlights-contents-light");
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
