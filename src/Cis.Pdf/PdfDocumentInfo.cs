namespace Cis.Pdf;

/// <summary>
/// What a PDF says about itself: its document information dictionary, and the language its text is in. Every field
/// is optional; one left null is not written.
/// </summary>
public sealed record PdfDocumentInfo
{
    /// <summary>The document's title, which viewers show in place of the file name.</summary>
    public string? Title { get; init; }

    public string? Author { get; init; }

    public string? Subject { get; init; }

    public string? Keywords { get; init; }

    /// <summary>The application the document was made in.</summary>
    public string? Creator { get; init; }

    /// <summary>What turned it into PDF: Cis unless given.</summary>
    public string? Producer { get; init; } = "Cis";

    /// <summary>
    /// When the document was made. Null by default, so the same pages make the same file; a viewer then shows no date.
    /// </summary>
    public DateTimeOffset? CreationDate { get; init; }

    /// <summary>The language of the document's text as a BCP 47 tag (<c>en-US</c>), which text-to-speech and search use.</summary>
    public string? Language { get; init; }
}
