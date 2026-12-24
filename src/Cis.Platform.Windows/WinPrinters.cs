using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows;

/// <summary>
/// The computer's printers and prints without the dialog (<see cref="IPrinters"/>): the print spooler's list, the user's
/// default first asked for by name, and a job as the print dialog's (<see cref="WinPrint"/>) with the printer's own
/// settings, changed as the app says and checked by its driver.
/// </summary>
/// <remarks>
/// A printer that isn't paper may still ask the user something of its own (Microsoft Print to PDF, where to save its
/// file); given up there, the job counts as failed. The printer's id is its name, which is unique on the computer.
/// </remarks>
internal sealed class WinPrinters(Dispatcher dispatcher) : IPrinters
{
    public Task<IReadOnlyList<Printer>> ListAsync()
    {
        dispatcher.VerifyAccess();
        // A printer on the network answers when it can.
        return dispatcher.Complete(Task.Run(List));
    }

    public async Task<PrintResult> PrintAsync(PrintRequest request, PrintJobOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        request.Validate();
        options.Validate();
        dispatcher.VerifyAccess();
        var (choice, failure) = await dispatcher.Complete(Task.Run(() => ChoiceOf(request, options))).ConfigureAwait(true);
        if (choice is null) return PrintResult.Failed(failure!);

        var result = new TaskCompletionSource<PrintResult>();
        _ = WinPrint.Load(dispatcher, request, request.Title is { Length: > 0 } title ? title : WinPlatform.Identity.Name, loaded =>
        {
            if (loaded.LoadFailure is { } unread)
            {
                loaded.Discard();
                result.SetResult(PrintResult.Failed(unread));
                return;
            }
            loaded.Send(choice, sent => result.SetResult(sent.Outcome == PrintOutcome.Cancelled ? PrintResult.Failed("The print job was cancelled.") : sent));
        });
        return await result.Task.ConfigureAwait(true);
    }

    /// <summary>The printer the options name and its settings as they say; or why there is none.</summary>
    internal static (WinPrint.Choice? Choice, string? Failure) ChoiceOf(PrintRequest request, PrintJobOptions options)
    {
        var name = options.PrinterId;
        if (name is null)
        {
            name = WinPrint.DefaultPrinter();
            if (name is null) return (null, "There is no default printer.");
        }
        // The list, not whether it opens: a name can be a server's, or a printer's this user hasn't added.
        else if (!Names().Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return (null, $"There is no printer {name}.");
        }
        return WinPrint.SettingsFor(name, request.Orientation, options.Copies, options.Sides) is { } settings
            ? (new WinPrint.Choice(name, settings, null), null)
            : (null, $"The printer {name} can't be reached.");
    }

    internal static unsafe IReadOnlyList<Printer> List()
    {
        var chosen = WinPrint.DefaultPrinter();
        return [.. Names().Select(name => new Printer(name, name, string.Equals(name, chosen, StringComparison.OrdinalIgnoreCase),
            Printing.DeviceCapabilitiesW(name, null, Printing.DC_DUPLEX, null, null) == 1))];
    }

    /// <summary>The names of the printers of this computer and those of others the user has added.</summary>
    private static unsafe List<string> Names()
    {
        const uint Kinds = Printing.PRINTER_ENUM_LOCAL | Printing.PRINTER_ENUM_CONNECTIONS;
        uint size = 0, count = 0;
        var names = new List<string>();
        _ = Printing.EnumPrintersW(Kinds, null, 4, null, 0, &size, &count);
        // One added between the calls takes more room: asked again.
        while (size > 0)
        {
            var given = size;
            var buffer = new byte[given];
            fixed (byte* bytes = buffer)
            {
                if (Printing.EnumPrintersW(Kinds, null, 4, bytes, given, &size, &count) != 0)
                {
                    var printers = (PRINTER_INFO_4W*)bytes;
                    for (var i = 0; i < count; i++) names.Add(new string(printers[i].pPrinterName));
                    return names;
                }
            }
            if (size <= given) return names;
        }
        return names;
    }
}
