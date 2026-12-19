using System.Globalization;
using Cis.Platform;
using Cis.Reactive;
using Cis.Text;

namespace Cis.Books;

/// <summary>The look of the page a book is read on.</summary>
public enum PageLook
{
    /// <summary>White paper, or by night (when the system is dark) dark paper.</summary>
    Paper,

    /// <summary>Cream paper and brown ink, easy on the eyes whatever the time.</summary>
    Sepia,

    /// <summary>Grey text on black, for reading in the dark.</summary>
    Night,
}

/// <summary>The face books are set in.</summary>
public enum BookFace
{
    /// <summary>A book face with serifs, as most printed books have.</summary>
    Serif,

    /// <summary>The system's face without serifs.</summary>
    Sans,

    /// <summary>A family the reader picked in the system's font panel (<see cref="ReadingPreferences.OtherFamily"/>).</summary>
    Other,
}

/// <summary>
/// How the reader likes books set: the text's size, the page's look, justified lines or not, and the face. Signals,
/// on the UI thread; kept in the library (<see cref="Library.BookLibrary.Preferences"/>) under the names here.
/// </summary>
public sealed class ReadingPreferences
{
    public const double MinTextSize = 12, MaxTextSize = 32, DefaultTextSize = 19;

    private static readonly string[] s_serif = ["New York", "Iowan Old Style", "Georgia", "Times New Roman"];
    private static readonly string[] s_sans = ["SF Pro Text", "Helvetica Neue", "Arial"];
    private static readonly string[] s_monospace = ["SF Mono", "Menlo", "Courier New"];

    /// <summary>
    /// The size of a book's body text, in points, as the reader chose it: not grown by the system's text size
    /// (<see cref="Cis.UI.Window.TextScale"/>), which grows the app's own text. The reader picks the size of a book's text
    /// here, and the font panel shows it as it is (<see cref="Shown"/>); grown again, the size they picked would not be
    /// the one they read at.
    /// </summary>
    public Signal<double> TextSize { get; } = new(DefaultTextSize);

    public Signal<PageLook> Look { get; } = new(PageLook.Paper);

    /// <summary>
    /// Whether paragraphs are justified, as printed books' are: at first, since their words are hyphenated (see
    /// <see cref="Settings"/>), which keeps the spaces of a narrow column even.
    /// </summary>
    public Signal<bool> Justify { get; } = new(true);

    public Signal<BookFace> Face { get; } = new(BookFace.Serif);

    /// <summary>
    /// The family <see cref="BookFace.Other"/> sets books in, as the reader picked it in the system's font panel; null
    /// until they have. Where a text needs what the family lacks, the serif faces stand in.
    /// </summary>
    public Signal<string?> OtherFamily { get; } = new(null);

    // The families for OtherFamily, made again only when it changes: FlowSettings compares families by reference.
    private string? _otherFamily;
    private string[] _otherFamilies = s_serif;

    /// <summary>
    /// Takes a font the reader picked in the system's font panel: its family sets books from now on, at its size; its
    /// weight and slant are the book's to say, as for the other faces.
    /// </summary>
    public void Pick(FontChoice font)
    {
        if (string.IsNullOrWhiteSpace(font.Family)) return;
        Reactive.Reactive.Batch(() =>
        {
            OtherFamily.Value = font.Family;
            Face.Value = BookFace.Other;
            if (font.Size > 0) TextSize.Value = Math.Clamp(Math.Round(font.Size), MinTextSize, MaxTextSize);
        });
    }

    /// <summary>What the font panel opens on: the family books are set in now, at their size.</summary>
    public FontChoice Shown() => new(
        Face.Peek() switch
        {
            BookFace.Sans => s_sans[0],
            BookFace.Other when OtherFamily.Peek() is { } family => family,
            _ => s_serif[0],
        },
        400, false, (float)TextSize.Peek());

    private string[] OtherFamilies(string? family)
    {
        if (family is null) return s_serif;
        if (family != _otherFamily)
        {
            _otherFamily = family;
            _otherFamilies = [family, .. s_serif];
        }
        return _otherFamilies;
    }

    /// <summary>
    /// How books are set by these choices. Reactive. Settings for the same choices are equal (<see cref="FlowSettings"/>
    /// compares its families by reference, and these are always the same lists).
    /// </summary>
    public FlowSettings Settings() => new()
    {
        BodyFamilies = Face.Value switch
        {
            BookFace.Sans => s_sans,
            BookFace.Other => OtherFamilies(OtherFamily.Value),
            _ => s_serif,
        },
        MonospaceFamilies = s_monospace,
        Size = (float)Math.Clamp(TextSize.Value, MinTextSize, MaxTextSize),
        LineHeight = 1.45f,
        Justify = Justify.Value,
        // Words break with hyphens where their language allows, as printed books' do, justified or not: justified lines
        // have even spaces, and ragged ones a less ragged edge.
        Hyphenate = true,
    };

    /// <summary>The choices as saved, by name: what <see cref="Load"/> reads back. Reactive.</summary>
    public IReadOnlyList<(string Name, string Value)> Saved() =>
    [
        ("text-size", TextSize.Value.ToString("R", CultureInfo.InvariantCulture)),
        ("page-look", Look.Value.ToString()),
        ("justify", Justify.Value ? "true" : "false"),
        ("face", Face.Value.ToString()),
        ("other-family", OtherFamily.Value ?? ""),
    ];

    /// <summary>Takes the choices saved in <paramref name="saved"/>; what is missing or can't be read is left as it is.</summary>
    public void Load(IReadOnlyDictionary<string, string> saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        if (saved.TryGetValue("text-size", out var size) && double.TryParse(size, NumberStyles.Float, CultureInfo.InvariantCulture, out var points)
            && double.IsFinite(points))
        {
            TextSize.Value = Math.Clamp(points, MinTextSize, MaxTextSize);
        }
        if (saved.TryGetValue("page-look", out var look) && Enum.TryParse<PageLook>(look, out var pageLook) && Enum.IsDefined(pageLook)) Look.Value = pageLook;
        if (saved.TryGetValue("justify", out var justify) && bool.TryParse(justify, out var justified)) Justify.Value = justified;
        if (saved.TryGetValue("other-family", out var family)) OtherFamily.Value = string.IsNullOrWhiteSpace(family) ? null : family;
        if (saved.TryGetValue("face", out var face) && Enum.TryParse<BookFace>(face, out var bookFace) && Enum.IsDefined(bookFace)
            && (bookFace != BookFace.Other || OtherFamily.Peek() is not null))
        {
            Face.Value = bookFace;
        }
    }
}
