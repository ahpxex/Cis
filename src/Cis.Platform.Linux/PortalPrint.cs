using System.Globalization;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Printing through the desktop portal's Print (<c>org.freedesktop.portal.Print</c>): the desktop's print dialog
/// (GTK's, KDE's) attached to the window, then the document sent to the printer chosen there.
/// </summary>
/// <remarks>
/// <para>
/// <c>PreparePrint</c> shows the dialog, starting with the request's orientation (the page setup's <c>Orientation</c>;
/// <see cref="PrintOrientation.Automatic"/> leaves it to the dialog); the user's choices come back with a token, and
/// <c>Print</c> with that token sends the document without asking again. The document goes as a descriptor of a
/// memory file holding the PDF (<c>memfd</c>), reopened read-only from its start: the portal and its backend read it
/// from there, never from a file on disk.
/// </para>
/// <para>
/// A dialog the user cancelled, or the app closed (the window closing), is <see cref="PrintOutcome.Cancelled"/>; once
/// the user printed, the job goes on even if the window closes. A dialog the portal ended without an answer, or a
/// document it couldn't send, is <see cref="PrintOutcome.Failed"/>.
/// </para>
/// </remarks>
internal static class PortalPrint
{
    public static async Task<PrintResult> PrintAsync(DesktopHost host, string parentWindow, PrintRequest request, string title, CancellationToken cancellation)
    {
        var services = await host.ServicesAsync().ConfigureAwait(true);
        if (host.Bus is not { } bus || services.Print is null) return PrintResult.Failed("The desktop has no print dialog (the desktop portal's org.freedesktop.portal.Print).");
        try
        {
            var pageSetup = new List<KeyValuePair<string, DBusValue>>();
            if (request.Orientation != PrintOrientation.Automatic)
                pageSetup.Add(KeyValuePair.Create("Orientation", DBusValue.String(request.Orientation == PrintOrientation.Landscape ? "landscape" : "portrait")));
            uint token;
            using (var prepare = await PortalRequest.StartAsync(bus, PortalInterfaces.Print, "PreparePrint", "ssa{sv}a{sv}a{sv}", writer =>
            {
                writer.WriteString(parentWindow);
                writer.WriteString(title);
                writer.WriteValue(DBusValue.Dictionary());
                writer.WriteValue(DBusValue.Dictionary([.. pageSetup]));
            }, [KeyValuePair.Create("modal", DBusValue.Boolean(true))], CancellationToken.None).ConfigureAwait(true))
            {
                using var closing = cancellation.Register(prepare.Close);
                var prepared = await prepare.Response.ConfigureAwait(true);
                if (prepared.Code == PortalResponseCode.Cancelled || cancellation.IsCancellationRequested) return PrintResult.Cancelled;
                if (prepared.Code == PortalResponseCode.Ended) return PrintResult.Failed("The print dialog ended without an answer.");
                if (!prepared.TryGet("token", "u", out var given)) return PrintResult.Failed("The print dialog gave no token to print with.");
                token = given.AsUInt32();
            }
            using var document = Document(request.Document.Span);
            using var print = await PortalRequest.StartAsync(bus, PortalInterfaces.Print, "Print", "ssha{sv}", writer =>
            {
                writer.WriteString(parentWindow);
                writer.WriteString(title);
                writer.WriteUnixFd(document);
            }, [KeyValuePair.Create("token", DBusValue.UInt32(token)), KeyValuePair.Create("modal", DBusValue.Boolean(true))], CancellationToken.None).ConfigureAwait(true);
            var printed = await print.Response.ConfigureAwait(true);
            return printed.Code switch
            {
                PortalResponseCode.Success => PrintResult.Printed,
                PortalResponseCode.Cancelled => PrintResult.Cancelled,
                _ => PrintResult.Failed("The desktop couldn't print the document."),
            };
        }
        catch (DBusException e)
        {
            return PrintResult.Failed($"The desktop's print dialog refused: {e.ErrorMessage ?? e.ErrorName}");
        }
        catch (IOException e)
        {
            return PrintResult.Failed($"The document can't be handed to the desktop: {e.Message}");
        }
    }

    /// <summary>The document in a memory file, as a read-only descriptor at its start.</summary>
    private static unsafe Microsoft.Win32.SafeHandles.SafeFileHandle Document(ReadOnlySpan<byte> pdf)
    {
        var name = "cis-print\0"u8;
        int fd;
        fixed (byte* n = name) fd = Libc.memfd_create(n, Libc.MFD_CLOEXEC);
        if (fd < 0) throw new IOException($"No memory file for the document: {Libc.Describe(Libc.Errno)}.");
        try
        {
            fixed (byte* p = pdf)
            {
                var written = 0;
                while (written < pdf.Length)
                {
                    var n = Libc.write(fd, p + written, (nuint)(pdf.Length - written));
                    if (n < 0)
                    {
                        if (Libc.Errno == Libc.EINTR) continue;
                        throw new IOException($"The document can't be written to memory: {Libc.Describe(Libc.Errno)}.");
                    }
                    written += (int)n;
                }
            }
            // Reopened through /proc: a new descriptor of the same file, read-only and at its start.
            return Libc.Open(string.Create(CultureInfo.InvariantCulture, $"/proc/self/fd/{fd}"), Libc.O_RDONLY);
        }
        finally
        {
            _ = Libc.close(fd);
        }
    }
}
