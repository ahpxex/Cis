using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// An activation token from the compositor (<c>xdg_activation_v1</c>): handed to what the app opens (a browser, a file
/// manager), it lets that app's window come to the front, which Wayland grants only to a window the user just used.
/// </summary>
/// <remarks>
/// The token is asked for with the serial of the user's latest input on the seat that had it, and the surface of the
/// app's active window, so that the compositor can tell the app is the one the user is using. Without the protocol, or
/// when the compositor doesn't answer within a second, there is no token: what opens still opens, perhaps behind.
/// </remarks>
internal sealed class ActivationToken : XdgActivationTokenV1.IEvents
{
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(1);

    private readonly TaskCompletionSource<string?> _token = new();

    private ActivationToken()
    {
    }

    /// <summary>Asks the compositor for a token, for the active one of <paramref name="views"/>; on the UI thread.</summary>
    public static async Task<string?> RequestAsync(WaylandConnection wayland, IEnumerable<LinuxView> views)
    {
        if (wayland.Activation == 0) return null;
        var proxy = XdgActivationV1.GetActivationToken(wayland.Activation);
        var request = new ActivationToken();
        XdgActivationTokenV1.Listen(proxy, request);
        WaylandSeat? latest = null;
        foreach (var seat in wayland.Seats)
        {
            if (latest is null || seat.LatestSerial > latest.LatestSerial) latest = seat;
        }
        if (latest is { LatestSerial: not 0 }) XdgActivationTokenV1.SetSerial(proxy, latest.LatestSerial, latest.Proxy);
        XdgActivationTokenV1.SetAppId(proxy, LinuxApp.Id);
        foreach (var view in views)
        {
            if (!view.IsActivated || view.Toplevel == 0) continue;
            XdgActivationTokenV1.SetSurface(proxy, view.Surface);
            break;
        }
        XdgActivationTokenV1.Commit(proxy);
        try
        {
            return await request._token.Task.WaitAsync(s_wait).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            XdgActivationTokenV1.Destroy(proxy);
        }
    }

    void XdgActivationTokenV1.IEvents.Done(nint proxy, string? token) => _token.TrySetResult(string.IsNullOrEmpty(token) ? null : token);
}

/// <summary>
/// A window exported to other processes (<c>zxdg_exporter_v2</c>, xdg-foreign): the handle names it to the desktop
/// portal, whose dialogs then show attached to it (<c>wayland:HANDLE</c> as their parent window), above it and modal
/// to it where the compositor does so.
/// </summary>
/// <remarks>
/// A window is exported once, as a dialog of it first needs the handle, and stays so while it is mapped: the export
/// goes with its toplevel (<see cref="Dispose"/>), as a handle names a toplevel.
/// </remarks>
internal sealed class WindowExport : ZxdgExportedV2.IEvents, IDisposable
{
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(1);

    private readonly TaskCompletionSource<string?> _handle = new();
    private nint _exported;

    private WindowExport(nint exported) => _exported = exported;

    /// <summary>Exports <paramref name="surface"/> (a toplevel's); null without the protocol.</summary>
    public static WindowExport? Export(WaylandConnection wayland, nint surface)
    {
        if (wayland.Exporter == 0 || surface == 0) return null;
        var exported = ZxdgExporterV2.ExportToplevel(wayland.Exporter, surface);
        var export = new WindowExport(exported);
        ZxdgExportedV2.Listen(exported, export);
        return export;
    }

    /// <summary>The parent window as the portal takes it (<c>wayland:HANDLE</c>), or empty if the compositor gave no handle within a second.</summary>
    public async Task<string> ParentWindowAsync()
    {
        try
        {
            return await _handle.Task.WaitAsync(s_wait).ConfigureAwait(true) is { } handle ? "wayland:" + handle : "";
        }
        catch (TimeoutException)
        {
            return "";
        }
    }

    void ZxdgExportedV2.IEvents.Handle(nint proxy, string? handle) => _handle.TrySetResult(string.IsNullOrEmpty(handle) ? null : handle);

    public void Dispose()
    {
        _handle.TrySetResult(null);
        if (_exported == 0) return;
        ZxdgExportedV2.Destroy(_exported);
        _exported = 0;
    }
}
