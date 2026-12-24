using System.Diagnostics;
using System.Text;
using Cis.Interop.Linux.Tests;
using Cis.Platform.Printing;
using Path = System.IO.Path;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// The printers and prints without the dialog, against a printing scheduler (<c>cupsd</c>) of the tests' own, with its
/// folders and its socket in a temporary folder and queues that print to nothing: never the computer's, whose printers
/// may be real. What it was sent stays in its spool, where the tests read it.
/// </summary>
/// <remarks>
/// They need <c>cupsd</c> (<c>CIS_CUPSD</c> names one that isn't installed, its programs in <c>../lib/cups</c> from it) and
/// the client library, and are skipped without; <c>CIS_REQUIRE_CUPS=1</c> makes them fail instead.
/// </remarks>
public sealed class PrintersTests : IDisposable
{
    private static readonly PrintRequest s_labels = new() { Document = "%PDF-1.7\nlabels\n%%EOF\n"u8.ToArray(), Title = "Étiquettes", Orientation = PrintOrientation.Landscape };

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-cups-");
    private readonly UiThread _ui = new();
    private Process? _scheduler;

    public void Dispose()
    {
        if (_scheduler is not null)
        {
            _scheduler.Kill();
            _scheduler.WaitForExit();
            _scheduler.Dispose();
        }
        _ui.Dispose();
        _folder.Delete(recursive: true);
    }

    private string In(string name) => Path.Combine(_folder.FullName, name);

    private static void Missing(string what)
    {
        if (Environment.GetEnvironmentVariable("CIS_REQUIRE_CUPS") == "1") Assert.Fail($"{what}, and CIS_REQUIRE_CUPS is set.");
        Assert.Skip(what);
    }

    /// <summary>The printers of a scheduler started here, with the queues <paramref name="queues"/> describes.</summary>
    private CupsPrinters Start(string queues)
    {
        var cups = Cups.Load("libcups.so.2");
        if (cups is null) Missing("The printing system's library isn't installed (libcups.so.2)");
        var program = Environment.GetEnvironmentVariable("CIS_CUPSD") ?? "/usr/sbin/cupsd";
        if (!File.Exists(program)) Missing($"There is no printing scheduler at {program}");
        foreach (var name in (string[])["root", "spool", "cache", "state", "tmp"]) Directory.CreateDirectory(In(name));
        const string Everyone = "Order allow,deny\nAllow all\n";
        File.WriteAllText(In("root/cupsd.conf"),
            $"Listen {In("socket")}\nBrowsing Off\nWebInterface No\nDirtyCleanInterval 0\nDefaultAuthType None\n<Location />\n{Everyone}</Location>\n" +
            $"<Policy default>\n<Limit All>\n{Everyone}</Limit>\n</Policy>\n");
        var installed = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(program)!, ".."));
        File.WriteAllText(In("root/cups-files.conf"),
            $"ServerRoot {In("root")}\nServerBin {installed}/lib/cups\nDataDir {installed}/share/cups\nRequestRoot {In("spool")}\nCacheDir {In("cache")}\n" +
            $"StateDir {In("state")}\nTempDir {In("tmp")}\nAccessLog {In("access")}\nErrorLog {In("errors")}\nPageLog {In("pages")}\nFileDevice Yes\n" +
            $"User {Environment.UserName}\nGroup {Environment.UserName}\nSystemGroup {Environment.UserName}\n");
        File.WriteAllText(In("root/printers.conf"), queues);
        _scheduler = Process.Start(new ProcessStartInfo(program, ["-f", "-c", In("root/cupsd.conf"), "-s", In("root/cups-files.conf")]) { RedirectStandardError = true })!;
        for (var waited = Stopwatch.StartNew(); !File.Exists(In("socket")); Thread.Sleep(20))
        {
            if (_scheduler.HasExited || waited.Elapsed > TimeSpan.FromSeconds(20)) Assert.Fail($"The scheduler didn't start: {_scheduler.StandardError.ReadToEnd()}");
        }
        return new CupsPrinters(_ui.Dispatcher, cups!, In("socket"));
    }

    /// <summary>The scheduler's record of a job, which it writes in a moment of its own once it took the job.</summary>
    private async Task<string> RecordAsync(string name)
    {
        for (var waited = Stopwatch.StartNew(); !File.Exists(In(name)) && waited.Elapsed < Waits.Timeout;) await Task.Delay(20, TestContext.Current.CancellationToken);
        return Encoding.UTF8.GetString(await File.ReadAllBytesAsync(In(name), TestContext.Current.CancellationToken));
    }

    private static string Queue(string name, string info, bool isDefault, bool accepts = true) =>
        $"<{(isDefault ? "DefaultPrinter" : "Printer")} {name}>\nInfo {info}\nDeviceURI file:///dev/null\nState Idle\nAccepting {(accepts ? "Yes" : "No")}\nShared No\n</{(isDefault ? "DefaultPrinter" : "Printer")}>\n";

    [Fact]
    public async Task A_document_goes_to_the_queue_named_with_its_copies_and_sides_whole()
    {
        var printers = Start(Queue("Labels", "Label printer", isDefault: false) + Queue("Office", "Büro", isDefault: true));
        var listed = await _ui.Run(() => printers.ListAsync());
        Assert.Equal([new Printer("Labels", "Label printer", false, false), new Printer("Office", "Büro", true, false)], listed.OrderBy(printer => printer.Id));

        var printed = await _ui.Run(() => printers.PrintAsync(s_labels, new PrintJobOptions { PrinterId = "Labels", Copies = 3, Sides = PrintSides.ShortEdge }));
        Assert.Equal(PrintResult.Printed, printed);
        // The scheduler's record of the job, and the document as it was sent.
        var job = await RecordAsync("spool/c00001");
        Assert.Contains("/printers/Labels", job, StringComparison.Ordinal);
        Assert.Contains("Étiquettes", job, StringComparison.Ordinal);
        Assert.Contains("two-sided-short-edge", job, StringComparison.Ordinal);
        Assert.Contains("copies\0\x04\0\0\0\x03", job, StringComparison.Ordinal);
        Assert.Contains("orientation-requested\0\x04\0\0\0\x04", job, StringComparison.Ordinal);
        Assert.Equal(s_labels.Document.ToArray(), await File.ReadAllBytesAsync(In("spool/d00001-001"), TestContext.Current.CancellationToken));

        // Without a printer named, the default one; more than goes in one write arrives whole.
        var large = new byte[300_000];
        "%PDF-1.7\n"u8.CopyTo(large);
        large[^1] = 7;
        Assert.Equal(PrintResult.Printed, await _ui.Run(() => printers.PrintAsync(new PrintRequest { Document = large }, new PrintJobOptions())));
        Assert.Contains("/printers/Office", await RecordAsync("spool/c00002"), StringComparison.Ordinal);
        Assert.Equal(large, await File.ReadAllBytesAsync(In("spool/d00002-001"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_queue_that_isnt_there_or_takes_no_jobs_fails_with_the_reason()
    {
        var printers = Start(Queue("Closed", "Closed", isDefault: false, accepts: false));
        var missing = await _ui.Run(() => printers.PrintAsync(s_labels, new PrintJobOptions { PrinterId = "Gone" }));
        Assert.Equal((PrintOutcome.Failed, "There is no printer Gone."), (missing.Outcome, missing.Reason));
        var refused = await _ui.Run(() => printers.PrintAsync(s_labels, new PrintJobOptions { PrinterId = "Closed" }));
        Assert.Equal(PrintOutcome.Failed, refused.Outcome);
        Assert.Contains("not accepting jobs", refused.Reason, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(In("spool"), "d*"));
    }

    [Fact]
    public void An_id_names_a_queue_and_the_options_kept_for_it()
    {
        Assert.Equal(("Office", null), CupsPrinters.NamesOf(CupsPrinters.IdOf("Office", null)));
        Assert.Equal(("Office", "draft"), CupsPrinters.NamesOf(CupsPrinters.IdOf("Office", "draft")));
        var plain = CupsPrinters.OptionsOf(new PrintRequest { Document = s_labels.Document }, new PrintJobOptions()).ToDictionary();
        Assert.Equal("1", plain["copies"]);
        Assert.False(plain.ContainsKey("sides") || plain.ContainsKey("orientation-requested"));
    }
}
