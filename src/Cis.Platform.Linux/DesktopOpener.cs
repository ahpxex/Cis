using System.Diagnostics;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Opens URLs and files in the apps the desktop has for them, and shows files in the file manager: through the
/// desktop portal's OpenURI where it is, the freedesktop way without it (see the remarks).
/// </summary>
/// <remarks>
/// <para>
/// <b>URLs</b> (<see cref="OpenUrl"/>): outside a sandbox the app first checks that an installed app opens the URL's
/// scheme (<see cref="DesktopEntries"/>), and answers false when none does, as the contract asks; in a sandbox it can't
/// see the desktop's apps, and hands the URL on. It goes to the portal's <c>OpenURI</c>, which opens it in the user's
/// app for it (asking the user which, where the desktop does so); without the portal, to <c>xdg-open</c> (xdg-utils,
/// which every desktop has). A <c>file:</c> URL opens the file (<see cref="OpenFile"/>).
/// </para>
/// <para>
/// <b>Files</b> (<see cref="OpenFile"/>): to the portal's <c>OpenFile</c>, as a descriptor (opened <c>O_PATH</c>,
/// which needs no permission to read it); without the portal, to <c>xdg-open</c>.
/// </para>
/// <para>
/// <b>Showing a file</b> (<see cref="RevealFile"/>): outside a sandbox, the file manager's own
/// <c>org.freedesktop.FileManager1.ShowItems</c> (Nautilus, Dolphin, Nemo, Thunar and others), which opens the folder
/// with the file selected; else the portal's <c>OpenDirectory</c> (version 3), which does the same where the desktop's
/// file manager can; else <c>xdg-open</c> on the folder that holds it, which opens the folder without selecting it.
/// </para>
/// <para>
/// Each answers true once the URL or file is on its way: the desktop answers later, and a failure then is said in the
/// log. The app that opens it is handed an activation token (xdg-activation) when the compositor gives one, so that its
/// window comes to the front.
/// </para>
/// </remarks>
internal sealed class DesktopOpener(DesktopHost host, DesktopEntries entries)
{
    /// <summary>Where <c>xdg-open</c> is; null if it isn't installed.</summary>
    private static readonly Lazy<string?> s_xdgOpen = new(() => DesktopEntries.IsInstalled("xdg-open") ? "xdg-open" : null);

    /// <summary>Where xdg-open is, for tests to replace; null if there is none.</summary>
    internal Func<string?> XdgOpen { get; init; } = () => s_xdgOpen.Value;

    public bool OpenUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri) throw new ArgumentException($"\"{url}\" isn't an absolute URL.", nameof(url));
        if (url.IsFile) return OpenFile(url.LocalPath);
        var services = Services;
        if (!host.IsSandboxed && !entries.HasSchemeHandler(url.Scheme)) return false;
        var text = url.AbsoluteUri;
        if (services.OpenUri is not null && host.Bus is { } bus)
        {
            host.Dispatcher.Observe(OpenWithPortalAsync(bus, services.OpenUri.Value, "OpenURI", "ssa{sv}", writer => writer.WriteString(text), text));
            return true;
        }
        return Launch(text);
    }

    public bool OpenFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!Path.IsPathFullyQualified(path) || !Path.Exists(path)) return false;
        var services = Services;
        if (services.OpenUri is not null && host.Bus is { } bus)
        {
            var handle = OpenPath(path);
            if (handle is null) return false;
            host.Dispatcher.Observe(OpenWithPortalAsync(bus, services.OpenUri.Value, "OpenFile", "sha{sv}", writer => writer.WriteUnixFd(handle), path, handle));
            return true;
        }
        return Launch(path);
    }

    public bool RevealFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!Path.IsPathFullyQualified(path) || !Path.Exists(path)) return false;
        var services = Services;
        var bus = host.Bus;
        if (!host.IsSandboxed && services.HasFileManager && bus is not null)
        {
            host.Dispatcher.Observe(ShowItemsAsync(bus, path));
            return true;
        }
        if (services.OpenUri is >= 3 && bus is not null)
        {
            var handle = OpenPath(path);
            if (handle is null) return false;
            host.Dispatcher.Observe(OpenWithPortalAsync(bus, services.OpenUri.Value, "OpenDirectory", "sha{sv}", writer => writer.WriteUnixFd(handle), path, handle));
            return true;
        }
        return !host.IsSandboxed && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) is { } folder && Launch(folder);
    }

    private DesktopServices Services => host.ServicesAsync() is { IsCompletedSuccessfully: true } known ? known.Result : DesktopServices.None;

    private Microsoft.Win32.SafeHandles.SafeFileHandle? OpenPath(string path)
    {
        try
        {
            return Libc.Open(path, Libc.O_PATH);
        }
        catch (IOException e)
        {
            host.Log($"\"{path}\" can't be handed to the desktop", e);
            return null;
        }
    }

    private async Task OpenWithPortalAsync(DBusConnection bus, uint version, string method, string signature, Action<DBusMessageWriter> writeTarget, string what,
        Microsoft.Win32.SafeHandles.SafeFileHandle? owned = null)
    {
        try
        {
            var parent = await host.ActiveParentWindow().ConfigureAwait(true);
            var token = await host.ActivationToken().ConfigureAwait(true);
            var options = new List<KeyValuePair<string, DBusValue>>();
            if (method != "OpenDirectory")
            {
                options.Add(KeyValuePair.Create("writable", DBusValue.Boolean(false)));
                options.Add(KeyValuePair.Create("ask", DBusValue.Boolean(false)));
            }
            if (token is not null && version >= 4) options.Add(KeyValuePair.Create("activation_token", DBusValue.String(token)));
            using var request = await PortalRequest.StartAsync(bus, PortalInterfaces.OpenUri, method, signature, writer =>
            {
                writer.WriteString(parent);
                writeTarget(writer);
            }, options).ConfigureAwait(true);
            owned?.Dispose();
            owned = null;
            var response = await request.Response.ConfigureAwait(true);
            if (response.Code == PortalResponseCode.Ended)
                host.Log($"The desktop didn't open \"{what}\"", new InvalidOperationException($"The portal's {method} ended without opening it."));
        }
        catch (DBusException e)
        {
            host.Log($"The desktop can't open \"{what}\"", e);
        }
        finally
        {
            owned?.Dispose();
        }
    }

    private async Task ShowItemsAsync(DBusConnection bus, string path)
    {
        try
        {
            var token = await host.ActivationToken().ConfigureAwait(true);
            var call = DBusMessageWriter.MethodCall(FreedesktopNames.FileManager, FreedesktopNames.FileManagerPath, FreedesktopNames.FileManager, "ShowItems", "ass");
            call.WriteStringArray([new Uri(path).AbsoluteUri]);
            call.WriteString(token ?? "");
            await bus.CallAsync(call).ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            host.Log($"The file manager can't show \"{path}\"", e);
        }
    }

    /// <summary>Hands <paramref name="target"/> to <c>xdg-open</c>, with an activation token when there is one; false without it.</summary>
    private bool Launch(string target)
    {
        if (XdgOpen() is not { } program) return false;
        host.Dispatcher.Observe(LaunchAsync(program, target));
        return true;
    }

    private async Task LaunchAsync(string program, string target)
    {
        var token = await host.ActivationToken().ConfigureAwait(true);
        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        start.ArgumentList.Add(target);
        if (token is not null) start.Environment["XDG_ACTIVATION_TOKEN"] = token;
        try
        {
            using var process = Process.Start(start);
            if (process is null) return;
            await process.WaitForExitAsync().ConfigureAwait(true);
            if (process.ExitCode != 0)
                host.Log($"xdg-open didn't open \"{target}\"", new InvalidOperationException($"xdg-open ended with {process.ExitCode}."));
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            host.Log($"xdg-open can't be run for \"{target}\"", e);
        }
    }
}
