namespace Cis.Platform.Headless;

/// <summary>A document printed without the dialog (<see cref="HeadlessPrinters.Jobs"/>): on which printer, and how.</summary>
/// <param name="Printer">The printer it went to.</param>
/// <param name="Request">What was printed.</param>
/// <param name="Options">How the app asked for it.</param>
public sealed record HeadlessPrintJob(Printer Printer, PrintRequest Request, PrintJobOptions Options);

/// <summary>
/// The computer's printers (<see cref="IPlatform.Printers"/>): those the test installs (<see cref="Install"/>), none at
/// first, whose jobs stay in memory (<see cref="Jobs"/>). Nothing goes to a real one.
/// </summary>
public sealed class HeadlessPrinters : IPrinters
{
    private readonly HeadlessPlatform _platform;
    private readonly List<Printer> _printers = [];
    private readonly List<HeadlessPrintJob> _jobs = [];

    internal HeadlessPrinters(HeadlessPlatform platform) => _platform = platform;

    /// <summary>What was printed, in order.</summary>
    public IReadOnlyList<HeadlessPrintJob> Jobs => _jobs;

    /// <summary>Why every job fails from now on (the queue takes none, say); null for printing them.</summary>
    public string? Failure { get; set; }

    /// <summary>The user adds <paramref name="printer"/>, or changes the one of its id; made their default, no other is.</summary>
    public void Install(Printer printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        if (printer.IsDefault)
        {
            for (var i = 0; i < _printers.Count; i++) _printers[i] = _printers[i] with { IsDefault = false };
        }
        var at = _printers.FindIndex(installed => installed.Id == printer.Id);
        if (at < 0) _printers.Add(printer);
        else _printers[at] = printer;
    }

    /// <summary>The user removes the printer <paramref name="id"/>.</summary>
    public void Remove(string id) => _ = _printers.RemoveAll(printer => printer.Id == id);

    /// <inheritdoc/>
    public Task<IReadOnlyList<Printer>> ListAsync()
    {
        _platform.Dispatcher.VerifyAccess();
        return _platform.Dispatcher.Complete(Task.FromResult<IReadOnlyList<Printer>>([.. _printers]));
    }

    /// <inheritdoc/>
    public Task<PrintResult> PrintAsync(PrintRequest request, PrintJobOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        request.Validate();
        options.Validate();
        _platform.Dispatcher.VerifyAccess();
        return _platform.Dispatcher.Complete(Task.FromResult(Print(request, options)));
    }

    private PrintResult Print(PrintRequest request, PrintJobOptions options)
    {
        var printer = _printers.Find(printer => options.PrinterId is { } id ? printer.Id == id : printer.IsDefault);
        if (printer is null) return PrintResult.Failed(options.PrinterId is null ? "There is no default printer." : $"There is no printer {options.PrinterId}.");
        if (Failure is { } reason) return PrintResult.Failed(reason);
        _jobs.Add(new HeadlessPrintJob(printer, request, options));
        return PrintResult.Printed;
    }
}
