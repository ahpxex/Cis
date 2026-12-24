namespace Cis.Platform;

/// <summary>A printer the system knows (<see cref="IPrinters.ListAsync"/>): one of its queues.</summary>
/// <param name="Id">What the system names it by, which stays the same from run to run: what an app keeps to print there again.</param>
/// <param name="Name">Its name, as the system shows it to the user.</param>
/// <param name="IsDefault">Whether it is the one the user prints on unless they choose another.</param>
/// <param name="CanPrintBothSides">Whether it prints both sides of the paper by itself.</param>
public sealed record Printer(string Id, string Name, bool IsDefault, bool CanPrintBothSides);

/// <summary>Which sides of the paper are printed (<see cref="PrintJobOptions.Sides"/>).</summary>
public enum PrintSides : byte
{
    /// <summary>As the user set the printer.</summary>
    PrinterDefault,

    /// <summary>One side only.</summary>
    OneSided,

    /// <summary>Both, turned over the long edge, as a book's pages are.</summary>
    LongEdge,

    /// <summary>Both, turned over the short edge, as a calendar's pages are.</summary>
    ShortEdge,
}

/// <summary>How a document is printed without asking the user (<see cref="IPrinters.PrintAsync"/>).</summary>
public sealed record PrintJobOptions
{
    /// <summary>The printer (<see cref="Printer.Id"/>); the user's default one unless set.</summary>
    public string? PrinterId { get; init; }

    /// <summary>How many times the document is printed, each copy whole before the next where the printer can.</summary>
    public int Copies { get; init; } = 1;

    /// <summary>Which sides of the paper are printed; a printer that prints one side only prints that.</summary>
    public PrintSides Sides { get; init; }

    /// <summary>Throws unless the options say something a printer can do.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Fewer than one copy, or more than 999.</exception>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(Copies, 1, nameof(Copies));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Copies, 999, nameof(Copies));
        if (Sides > PrintSides.ShortEdge) throw new ArgumentOutOfRangeException(nameof(Sides), Sides, "The sides are one of the named ones.");
    }
}

/// <summary>
/// The system's printers, and printing on one without the system's dialog (<see cref="IPlatform.Printers"/>): for labels,
/// receipts and tickets, whose printer the user chose once, in the app. What a user prints now and then goes through the
/// dialog (<see cref="IPlatformView.PrintAsync"/>). Called on the UI thread; the tasks complete in work posted to the UI
/// dispatcher.
/// </summary>
public interface IPrinters
{
    /// <summary>The printers now, in the order the system gives them; none when there are none, or no printing service runs.</summary>
    Task<IReadOnlyList<Printer>> ListAsync();

    /// <summary>
    /// Prints <paramref name="request"/> as <paramref name="options"/> say, showing nothing: printed once the document is
    /// in the printer's queue, which prints it when it can; failed with the reason where there is no such printer or its
    /// queue takes no jobs. Never cancelled.
    /// </summary>
    /// <exception cref="ArgumentException">The request's document isn't a PDF (<see cref="PrintRequest.Validate"/>).</exception>
    /// <exception cref="ArgumentOutOfRangeException">The options can't be printed (<see cref="PrintJobOptions.Validate"/>).</exception>
    Task<PrintResult> PrintAsync(PrintRequest request, PrintJobOptions options);
}
