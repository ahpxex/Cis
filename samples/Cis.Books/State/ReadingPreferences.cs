using System.Globalization;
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

    /// <summary>The size of a book's body text, in points.</summary>
    public Signal<double> TextSize { get; } = new(DefaultTextSize);

    public Signal<PageLook> Look { get; } = new(PageLook.Paper);

    /// <summary>
    /// Whether paragraphs are justified, as printed books' are: at first, since their words are hyphenated (see
    /// <see cref="Settings"/>), which keeps the spaces of a narrow column even.
    /// </summary>
    public Signal<bool> Justify { get; } = new(true);

    public Signal<BookFace> Face { get; } = new(BookFace.Serif);

    /// <summary>
    /// How books are set by these choices. Reactive. Settings for the same choices are equal (<see cref="FlowSettings"/>
    /// compares its families by reference, and these are always the same lists).
    /// </summary>
    public FlowSettings Settings() => new()
    {
        BodyFamilies = Face.Value == BookFace.Sans ? s_sans : s_serif,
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
        if (saved.TryGetValue("face", out var face) && Enum.TryParse<BookFace>(face, out var bookFace) && Enum.IsDefined(bookFace)) Face.Value = bookFace;
    }
}
