namespace Cis.Platform;

/// <summary>How the pages of a print go on the paper (<see cref="PrintRequest.Orientation"/>).</summary>
public enum PrintOrientation : byte
{
    /// <summary>As each page fits best: the system turns a page wider than it is tall to lie on the paper's length.</summary>
    Automatic,

    /// <summary>Upright, the paper taller than it is wide.</summary>
    Portrait,

    /// <summary>On its side, the paper wider than it is tall.</summary>
    Landscape,
}

/// <summary>
/// What is printed (<see cref="IPlatformView.PrintAsync"/>): a finished PDF document, whose pages the system's print
/// panel shows and prints, each scaled to fit the paper the user picks, or laid out again for it
/// (<see cref="DocumentFor"/>).
/// </summary>
public sealed record PrintRequest
{
    /// <summary>The PDF document, whole: its pages are what is printed.</summary>
    public required ReadOnlyMemory<byte> Document { get; init; }

    /// <summary>The name of the print job, as the panel and the printer's queue show it ("Groceries"); the window's title unless set.</summary>
    public string? Title { get; init; }

    /// <summary>How the pages go on the paper, as the panel starts; the user may turn them there.</summary>
    public PrintOrientation Orientation { get; init; }

    /// <summary>
    /// Makes the document again for paper of the size given, in points as its pages lie on it (wider than tall for
    /// landscape); null for a document that is only as it is. Called on the UI thread once the user printed, where the
    /// system leaves the pages to the app (Linux: the desktop's dialog says which paper was chosen, and prints a PDF as
    /// it comes). macOS and Windows turn and scale the pages themselves, as their panels show them, and don't call it.
    /// </summary>
    public Func<Size, Task<ReadOnlyMemory<byte>>>? DocumentFor { get; init; }

    /// <summary>Throws unless the request is a document to print.</summary>
    /// <exception cref="ArgumentException">The document is empty, or isn't a PDF (it doesn't start with <c>%PDF-</c>).</exception>
    public void Validate()
    {
        var header = "%PDF-"u8;
        if (Document.Length < header.Length || !Document.Span[..header.Length].SequenceEqual(header))
            throw new ArgumentException("A print request's document is a PDF: its bytes start with %PDF-.");
    }
}

/// <summary>What came of a print (<see cref="PrintResult.Outcome"/>).</summary>
public enum PrintOutcome : byte
{
    /// <summary>The user printed: the pages went to the system's printing (a printer's queue, or a file the panel saves).</summary>
    Printed,

    /// <summary>The user cancelled the panel, or the view closed with it up: nothing was printed.</summary>
    Cancelled,

    /// <summary>The document couldn't be printed (<see cref="PrintResult.Reason"/> says why), or the platform can't print.</summary>
    Failed,
}

/// <summary>What came of a print (<see cref="IPlatformView.PrintAsync"/>).</summary>
/// <param name="Outcome">Whether it printed, was cancelled, or failed.</param>
/// <param name="Reason">Why it failed, for a person to read; null unless it failed.</param>
public readonly record struct PrintResult(PrintOutcome Outcome, string? Reason = null)
{
    /// <summary>The user printed.</summary>
    public static PrintResult Printed => new(PrintOutcome.Printed);

    /// <summary>The user cancelled, or the view closed with the panel up.</summary>
    public static PrintResult Cancelled => new(PrintOutcome.Cancelled);

    /// <summary>The document couldn't be printed, for <paramref name="reason"/>.</summary>
    public static PrintResult Failed(string reason) => new(PrintOutcome.Failed, reason);
}
