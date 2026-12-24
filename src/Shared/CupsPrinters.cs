using System.Globalization;
using Cis.Threading;

namespace Cis.Platform.Printing;

/// <summary>
/// The computer's printers through the printing system macOS and the Linux desktops share (<see cref="Cups"/>,
/// <see cref="IPrinters"/>): its queues, those of printers it finds on the network by itself among them, and jobs of a PDF, which
/// it makes into what the printer takes.
/// </summary>
/// <remarks>
/// A job has the options the user set for the printer, then the app's: so many copies, on the sides asked for, each page
/// scaled to fit the paper. Automatic orientation leaves turning the pages to the printing system. The printer's id is
/// its queue's name, with the set of options kept under a name (<c>lpoptions</c>' instances) after a slash.
/// </remarks>
/// <param name="dispatcher">Where the tasks complete.</param>
/// <param name="cups">The library.</param>
/// <param name="server">The scheduler, for the tests' own; null for the computer's.</param>
internal sealed unsafe class CupsPrinters(Dispatcher dispatcher, Cups cups, string? server = null) : IPrinters
{
    public Task<IReadOnlyList<Printer>> ListAsync()
    {
        dispatcher.VerifyAccess();
        return dispatcher.Complete(Task.Run(List));
    }

    public Task<PrintResult> PrintAsync(PrintRequest request, PrintJobOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        request.Validate();
        options.Validate();
        dispatcher.VerifyAccess();
        return dispatcher.Complete(Task.Run(() => Print(request, options)));
    }

    private IReadOnlyList<Printer> List()
    {
        cups.Connect(server);
        var destinations = cups.GetDestinations(out var count);
        try
        {
            var printers = new List<Printer>(count);
            for (var i = 0; i < count; i++)
            {
                var type = uint.TryParse(destinations[i].Value("printer-type"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bits) ? bits : 0;
                // A fax wants a number, and a scanner prints nothing.
                if ((type & (Cups.PrinterFax | Cups.PrinterScanner)) != 0) continue;
                var name = Text(destinations[i].Name)!;
                var instance = Text(destinations[i].Instance);
                var shown = destinations[i].Value("printer-info") is { Length: > 0 } info ? info : name;
                printers.Add(new Printer(IdOf(name, instance), instance is null ? shown : $"{shown} ({instance})", destinations[i].IsDefault != 0,
                    (type & Cups.PrinterDuplex) != 0));
            }
            return printers;
        }
        finally
        {
            cups.FreeDestinations(count, destinations);
        }
    }

    private PrintResult Print(PrintRequest request, PrintJobOptions asked)
    {
        cups.Connect(server);
        var (name, instance) = asked.PrinterId is { } id ? NamesOf(id) : (null, null);
        var printer = cups.GetDestination(name, instance);
        if (printer is null) return PrintResult.Failed(name is null ? "There is no default printer." : $"There is no printer {asked.PrinterId}.");
        Cups.Option* options = null;
        var count = 0;
        try
        {
            for (var i = 0; i < printer->OptionCount; i++) count = cups.AddOption(printer->Options[i], count, &options);
            foreach (var (key, value) in OptionsOf(request, asked)) count = cups.AddOption(key, value, count, &options);
            var title = request.Title is { Length: > 0 } titled ? titled : "Document";
            var job = cups.CreateJob(printer->Name, title, count, options);
            if (job == 0) return PrintResult.Failed(cups.LastError);
            if (cups.SendDocument(printer->Name, job, title, request.Document.Span)) return PrintResult.Printed;
            var reason = cups.LastError;
            // A job without its document would wait in the queue for it.
            cups.CancelJob(printer->Name, job);
            return PrintResult.Failed(reason);
        }
        finally
        {
            cups.FreeOptions(count, options);
            cups.FreeDestinations(1, printer);
        }
    }

    /// <summary>What the app asks of the job, as the printing system names it.</summary>
    internal static IEnumerable<(string Name, string Value)> OptionsOf(PrintRequest request, PrintJobOptions options)
    {
        yield return ("copies", options.Copies.ToString(CultureInfo.InvariantCulture));
        if (options.Copies > 1) yield return ("multiple-document-handling", "separate-documents-collated-copies");
        if (options.Sides != PrintSides.PrinterDefault)
        {
            yield return ("sides", options.Sides switch
            {
                PrintSides.LongEdge => "two-sided-long-edge",
                PrintSides.ShortEdge => "two-sided-short-edge",
                _ => "one-sided",
            });
        }
        // The first is what the filters of older versions know, the second the printing protocol's own.
        yield return ("fit-to-page", "true");
        yield return ("print-scaling", "fit");
        if (request.Orientation != PrintOrientation.Automatic) yield return ("orientation-requested", request.Orientation == PrintOrientation.Landscape ? "4" : "3");
    }

    internal static string IdOf(string name, string? instance) => instance is null ? name : $"{name}/{instance}";

    /// <summary>The queue and the set of options an id names: a queue's name has no slash.</summary>
    internal static (string Name, string? Instance) NamesOf(string id) =>
        id.IndexOf('/', StringComparison.Ordinal) is > 0 and var slash ? (id[..slash], id[(slash + 1)..]) : (id, null);

    private static string? Text(byte* text) => System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)text);
}
