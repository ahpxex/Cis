using System.Text;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>Printing (<see cref="PortalPrint"/>) through a Print portal of the tests' own.</summary>
public class PrintTests
{
    private static readonly byte[] s_document = Encoding.ASCII.GetBytes("%PDF-1.7\n% a document of the test's own\n%%EOF\n");

    private static FakePortalInterface PrintPortal() => new(PortalInterfaces.Print, 2,
        new FakePortalMethod("PreparePrint", "ssa{sv}a{sv}a{sv}"), new FakePortalMethod("Print", "ssha{sv}"));

    [Fact]
    public async Task The_dialog_is_shown_for_the_window_and_the_document_sent_with_its_token_from_memory()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, PrintPortal());
        var host = await desktop.HostAsync();
        var printing = desktop.Ui.Run(() => PortalPrint.PrintAsync(host, "wayland:abc", new PrintRequest { Document = s_document, Orientation = PrintOrientation.Landscape }, "Groceries", CancellationToken.None));

        var prepare = await portal.NextCallAsync();
        Assert.Equal("PreparePrint", prepare.Method);
        Assert.Equal("wayland:abc", prepare.Arguments[0].AsString());
        Assert.Equal("Groceries", prepare.Arguments[1].AsString());
        Assert.Equal(0, prepare.Arguments[2].Count);
        Assert.True(prepare.Arguments[3].TryGetValue("Orientation", out var orientation));
        Assert.Equal("landscape", orientation.AsVariant().AsString());
        Assert.True(prepare.Options["modal"].AsBoolean());
        portal.Respond(prepare, 0, KeyValuePair.Create("settings", DBusValue.Dictionary()), KeyValuePair.Create("token", DBusValue.UInt32(77)));

        var print = await portal.NextCallAsync();
        Assert.Equal("Print", print.Method);
        Assert.Equal("wayland:abc", print.Arguments[0].AsString());
        Assert.Equal(77u, print.Options["token"].AsUInt32());
        using (var document = print.Arguments[2].AsUnixFd())
        {
            // The whole document, from its start, in a memory file that can only be read.
            var read = new byte[s_document.Length + 16];
            Assert.Equal(s_document.Length, RandomAccess.Read(document, read, 0));
            Assert.Equal(s_document, read[..s_document.Length]);
            Assert.StartsWith("/memfd:cis-print", File.ResolveLinkTarget($"/proc/self/fd/{document.DangerousGetHandle()}", false)!.FullName, StringComparison.Ordinal);
            // Writing fails as the descriptor's mode has it (EBADF).
            Assert.Throws<UnauthorizedAccessException>(() => RandomAccess.Write(document, "x"u8, 0));
        }
        portal.Respond(print, 0);
        Assert.Equal(PrintResult.Printed, await printing);
    }

    [Fact]
    public async Task The_document_is_made_for_the_paper_chosen_in_the_dialog()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, PrintPortal());
        var host = await desktop.HostAsync();
        var again = Encoding.ASCII.GetBytes("%PDF-1.7\n% on its side\n%%EOF\n");
        Size? asked = null;
        var request = new PrintRequest
        {
            Document = s_document,
            DocumentFor = paper =>
            {
                desktop.Ui.Dispatcher.VerifyAccess();
                asked = paper;
                return Task.FromResult<ReadOnlyMemory<byte>>(again);
            },
        };
        var printing = desktop.Ui.Run(() => PortalPrint.PrintAsync(host, "", request, "Doc", CancellationToken.None));
        portal.Respond(await portal.NextCallAsync(), 0, KeyValuePair.Create("page-setup", DBusValue.Dictionary(
            KeyValuePair.Create("Width", DBusValue.Double(210)), KeyValuePair.Create("Height", DBusValue.Double(297)),
            KeyValuePair.Create("Orientation", DBusValue.String("landscape")))), KeyValuePair.Create("token", DBusValue.UInt32(1)));
        var print = await portal.NextCallAsync();
        Assert.Equal((842, 595), (MathF.Round(asked!.Value.Width), MathF.Round(asked.Value.Height)));
        using (var document = print.Arguments[2].AsUnixFd())
        {
            var read = new byte[again.Length + 16];
            Assert.Equal(again, read[..RandomAccess.Read(document, read, 0)]);
        }
        portal.Respond(print, 0);
        Assert.Equal(PrintResult.Printed, await printing);

        // Paper it has no room on: nothing is printed, saying why.
        request = request with { DocumentFor = _ => throw new ArgumentException("no room") };
        var cramped = desktop.Ui.Run(() => PortalPrint.PrintAsync(host, "", request, "Doc", CancellationToken.None));
        portal.Respond(await portal.NextCallAsync(), 0, KeyValuePair.Create("page-setup", DBusValue.Dictionary(
            KeyValuePair.Create("Width", DBusValue.Double(50)), KeyValuePair.Create("Height", DBusValue.Double(80)))), KeyValuePair.Create("token", DBusValue.UInt32(2)));
        var failed = await cramped;
        Assert.Equal(PrintOutcome.Failed, failed.Outcome);
        Assert.Contains("no room", failed.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_page_setup_without_a_size_is_no_paper()
    {
        Assert.Null(PortalPrint.PaperOf(DBusValue.Dictionary()));
        Assert.Null(PortalPrint.PaperOf(DBusValue.Dictionary(KeyValuePair.Create("Width", DBusValue.Double(0)), KeyValuePair.Create("Height", DBusValue.Double(297)))));
        Assert.Null(PortalPrint.PaperOf(DBusValue.Dictionary(KeyValuePair.Create("Width", DBusValue.String("210")), KeyValuePair.Create("Height", DBusValue.Double(double.NaN)))));
    }

    [Fact]
    public async Task A_dialog_cancelled_closed_or_ended_prints_nothing()
    {
        using var desktop = await DesktopFixture.StartAsync();
        using var portal = await FakeDesktopPortal.StartAsync(desktop.Bus, PrintPortal());
        var host = await desktop.HostAsync();
        var request = new PrintRequest { Document = s_document };

        var cancelled = desktop.Ui.Run(() => PortalPrint.PrintAsync(host, "", request, "Doc", CancellationToken.None));
        var prepare = await portal.NextCallAsync();
        // Automatic leaves the orientation to the dialog.
        Assert.Equal(0, prepare.Arguments[3].Count);
        portal.Respond(prepare, 1);
        Assert.Equal(PrintResult.Cancelled, await cancelled);

        var ended = desktop.Ui.Run(() => PortalPrint.PrintAsync(host, "", request, "Doc", CancellationToken.None));
        portal.Respond(await portal.NextCallAsync(), 2);
        Assert.Equal(PrintOutcome.Failed, (await ended).Outcome);

        using var closing = new CancellationTokenSource();
        var closed = desktop.Ui.Run(() => PortalPrint.PrintAsync(host, "", request, "Doc", closing.Token));
        prepare = await portal.NextCallAsync();
        await closing.CancelAsync();
        Assert.Equal(PrintResult.Cancelled, await closed);
        // The close went before anything the app sends after it.
        await Waits.RoundTripAsync(desktop.App, portal.Connection);
        Assert.True(portal.WasClosed(prepare));

        var refused = desktop.Ui.Run(() => PortalPrint.PrintAsync(host, "", request, "Doc", CancellationToken.None));
        portal.Respond(await portal.NextCallAsync(), 0);
        Assert.Equal(PrintOutcome.Failed, (await refused).Outcome);

        // Nothing was sent to print.
        Assert.DoesNotContain(portal.Calls, c => c.Method == "Print");
    }

    [Fact]
    public async Task Without_the_portal_it_fails_saying_why()
    {
        using var desktop = await DesktopFixture.StartAsync();
        var host = await desktop.HostAsync();
        var result = await desktop.Ui.Run(() => PortalPrint.PrintAsync(host, "", new PrintRequest { Document = s_document }, "Doc", CancellationToken.None));
        Assert.Equal(PrintOutcome.Failed, result.Outcome);
        Assert.Contains("org.freedesktop.portal.Print", result.Reason, StringComparison.Ordinal);
    }
}
