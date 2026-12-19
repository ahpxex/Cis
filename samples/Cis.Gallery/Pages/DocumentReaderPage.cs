using Cis.Reactive;
using Cis.Text;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// The document reader: a <see cref="FlowDocument"/> laid out by Cis and read a page at a time, or two side by side, or
/// as one scrolling column, with selection and the keyboard.
/// </summary>
public static class DocumentReaderPage
{
    /// <summary>The reader's name, which the walk and the tests find it by.</summary>
    public const string ReaderName = "Pride and Prejudice, the first chapters";

    private static readonly ReadingMode[] s_modes = [ReadingMode.Paged, ReadingMode.Scroll];

    private static readonly FlowSettings s_settings = new() { Size = 15, LineHeight = 1.45f, Hyphenate = true };

    public static void Build() =>
        Page(GalleryPage.DocumentReader, () =>
        {
            Example("Reading", () =>
            {
                var window = UseWindow();
                var mode = new Signal<ReadingMode>(ReadingMode.Paged);
                var position = new Signal<int>(0);
                // The layout needs the window's fonts, which it has once it opens: loaded then (at once: laying out a few
                // pages takes no time to speak of), and laid out again by the reader at its own size. Its text grows with
                // the user's text size, as the page's labels do: set again at the size the window gives the text.
                var layout = Load(() => window.ScaleFontSize(s_settings.Size), (size, _) => Task.FromResult<FlowDocumentLayout?>(
                    new FlowDocumentLayout(s_document.Value, window.Fonts, s_settings with { Size = size }, 300, 300)), initial: null);
                StackPanel(spacing: 10, content: () =>
                {
                    SegmentedControl(mode, s_modes, itemText: static mode => mode == ReadingMode.Paged ? "Pages" : "Scrolling",
                        horizontalAlignment: Alignment.Start, accessibilityLabel: "Reading mode");
                    Box(height: 320, cornerRadius: 8, borderBrush: Themed(t => t.Border), borderWidth: 1, clipToBounds: true, content: () =>
                        FlowDocumentReader(Bind(() => layout.Current.Value), mode: mode, position: position, pageMargins: new Thickness(24, 20),
                            accessibilityLabel: ReaderName));
                    Note(() => layout.Current.Value is { } shown
                        ? $"At character {position.Value:N0} of {shown.Document.Text.Length:N0}. Two pages show side by side where the room is wide enough."
                        : "Laying out…");
                });
            });
            Keyboard(
                ("Tab", "Moves to the reader: it takes the keyboard to turn, scroll and select."),
                ("Space, Shift+Space", "Turn the page on or back; scrolling, move by a screen."),
                ("Arrows, Page Up, Page Down", "Paged, turn the page (left and right the way the pages run); scrolling, up and down move a line, Page Up and Page Down a screen."),
                ("Home, End", "Go to the beginning or the end."),
                ("Shift with the arrows", "Select from where the reader is, extending the selection."));
            ScreenReader("The reader reads as a read-only text area of its name holding the whole document, with the selection; " +
                "links in it read as links that can be followed. The document's place is kept as an offset in its text, so turning, " +
                "resizing and changing mode keep the same words in view.");
        });

    /// <summary>The document read: the first chapters of a book in the public domain, built once.</summary>
    private static readonly Lazy<FlowDocument> s_document = new(() => new FlowDocument(
    [
        Heading("Chapter 1"),
        Paragraph("It is a truth universally acknowledged, that a single man in possession of a good fortune, must be in want of a wife."),
        Paragraph("However little known the feelings or views of such a man may be on his first entering a neighbourhood, this truth is so " +
            "well fixed in the minds of the surrounding families, that he is considered the rightful property of some one or other of their daughters."),
        Paragraph("“My dear Mr. Bennet,” said his lady to him one day, “have you heard that Netherfield Park is let at last?”"),
        Paragraph("Mr. Bennet replied that he had not."),
        Paragraph("“But it is,” returned she; “for Mrs. Long has just been here, and she told me all about it.”"),
        Paragraph("Mr. Bennet made no answer."),
        Paragraph("“Do you not want to know who has taken it?” cried his wife impatiently."),
        Paragraph("“You want to tell me, and I have no objection to hearing it.”"),
        Paragraph("This was invitation enough."),
        Paragraph("“Why, my dear, you must know, Mrs. Long says that Netherfield is taken by a young man of large fortune from the north of " +
            "England; that he came down on Monday in a chaise and four to see the place, and was so much delighted with it, that he agreed with " +
            "Mr. Morris immediately; that he is to take possession before Michaelmas, and some of his servants are to be in the house by the end of next week.”"),
        Paragraph("“What is his name?”"),
        Paragraph("“Bingley.”"),
        Paragraph("“Is he married or single?”"),
        Paragraph("“Oh! Single, my dear, to be sure! A single man of large fortune; four or five thousand a year. What a fine thing for our girls!”"),
        Heading("Chapter 2"),
        Paragraph("Mr. Bennet was among the earliest of those who waited on Mr. Bingley. He had always intended to visit him, though to the last " +
            "always assuring his wife that he should not go; and till the evening after the visit was paid she had no knowledge of it."),
        Paragraph("It was then disclosed in the following manner. Observing his second daughter employed in trimming a hat, he suddenly addressed her with:"),
        Paragraph("“I hope Mr. Bingley will like it, Lizzy.”"),
        Paragraph("“We are not in a way to know what Mr. Bingley likes,” said her mother resentfully, “since we are not to visit.”"),
        Paragraph("“But you forget, mamma,” said Elizabeth, “that we shall meet him at the assemblies, and that Mrs. Long promised to introduce him.”"),
        Paragraph("“I do not believe Mrs. Long will do any such thing. She has two nieces of her own. She is a selfish, hypocritical woman, and I have no opinion of her.”"),
        Paragraph("“No more have I,” said Mr. Bennet; “and I am glad to find that you do not depend on her serving you.”"),
    ], "en"));

    private static TextBlock Heading(string text) =>
        new(text, role: BlockRole.Heading, headingLevel: 2, scale: 1.4f, spacing: new BlockSpacing(Above: 1.5f, Below: 0.6f, KeepWithNext: true));

    private static TextBlock Paragraph(string text) => new(text, firstLineIndent: 1.5f, spacing: new BlockSpacing(Below: 0.3f));
}
