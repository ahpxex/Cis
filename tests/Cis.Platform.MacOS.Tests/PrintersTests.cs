using System.Diagnostics;
using Cis.Platform.Printing;
using Cis.Threading;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The Mac's printers, read as they are: nothing is printed on them. Jobs go only to a scheduler of the tests' own on
/// another machine (<c>CIS_CUPS_SERVER</c>, a host and port with a queue <c>Labels</c> that prints to nothing), as a Mac
/// lets only its administrator run one; Linux's tests start theirs.
/// </summary>
public sealed class PrintersTests
{
    private static async Task<T> Complete<T>(Func<Dispatcher, Task<T>> ask)
    {
        var dispatcher = new Dispatcher(() => { });
        var asked = ask(dispatcher);
        for (var waited = Stopwatch.StartNew(); !asked.IsCompleted; Thread.Sleep(5))
        {
            _ = dispatcher.RunPending();
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(60), "The printing system answers.");
        }
        return await asked;
    }

    private static Cups Library()
    {
        var cups = Cups.Load("/usr/lib/libcups.2.dylib");
        Assert.NotNull(cups);
        return cups;
    }

    [Fact]
    public async Task The_printers_are_listed_and_one_that_isnt_there_prints_nothing()
    {
        var cups = Library();
        var printers = await Complete(dispatcher => new CupsPrinters(dispatcher, cups).ListAsync());
        Assert.All(printers, printer => Assert.True(printer.Id.Length > 0 && printer.Name.Length > 0, printer.ToString()));
        Assert.True(printers.Count(printer => printer.IsDefault) <= 1);

        var request = new PrintRequest { Document = "%PDF-1.7\n"u8.ToArray() };
        var missing = await Complete(dispatcher => new CupsPrinters(dispatcher, cups).PrintAsync(request, new PrintJobOptions { PrinterId = "cis-no-such-printer" }));
        Assert.Equal((PrintOutcome.Failed, "There is no printer cis-no-such-printer."), (missing.Outcome, missing.Reason));
    }

    [Fact]
    public async Task A_job_goes_to_the_tests_own_scheduler()
    {
        if (Environment.GetEnvironmentVariable("CIS_CUPS_SERVER") is not { Length: > 0 } server)
        {
            Assert.Skip("CIS_CUPS_SERVER names no scheduler of the tests' own.");
            return;
        }
        var cups = Library();
        Assert.Contains(await Complete(dispatcher => new CupsPrinters(dispatcher, cups, server).ListAsync()), printer => printer.Id == "Labels");
        var request = new PrintRequest { Document = "%PDF-1.7\nfrom a Mac\n%%EOF\n"u8.ToArray(), Title = "From a Mac" };
        Assert.Equal(PrintResult.Printed, await Complete(dispatcher => new CupsPrinters(dispatcher, cups, server).PrintAsync(request,
            new PrintJobOptions { PrinterId = "Labels", Copies = 2, Sides = PrintSides.LongEdge })));
    }
}
