using System.Text;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The file dialogs through the desktop portal's FileChooser (<c>org.freedesktop.portal.FileChooser</c>): the desktop's
/// own dialog (GTK's, KDE's), attached to the app's window and modal to it.
/// </summary>
/// <remarks>
/// <para>
/// Kinds of file (<see cref="FileType"/>) are the dialog's filters, one per kind, each a glob per extension that
/// matches it in any case (<c>*.[eE][pP][uU][bB]</c>), as the contract has extensions matched. The start folder is
/// <c>current_folder</c> (for opening, from version 4, which older portals don't offer). Titles left empty are the
/// dialog's own. The portal has no message of the app's and no way to ask for hidden files: a message without a title is
/// the title (<see cref="FileDialogOptions.Message"/>), and hidden files are the user's to show.
/// </para>
/// <para>
/// Saving: the name the user gave is given the extension of the kind chosen in the dialog (or of the first) when it
/// has none of the kinds' extensions, as the contract says; the dialog asked about replacing only the name as typed,
/// so if a file is there under the full name, the dialog is shown again with it, for the user to confirm or change.
/// </para>
/// <para>
/// The answer's files are <c>file://</c> URIs, made paths; a URI of another kind (a remote location the desktop can't
/// mount as a path) is left out, said in the log. A dialog the app closes (the window closing) is a cancel, and so is one
/// the portal ended without an answer (said in the log). Without the portal's FileChooser the dialogs can't be shown:
/// the task fails with <see cref="NotSupportedException"/>, saying so.
/// </para>
/// </remarks>
internal static class PortalFileChooser
{
    /// <summary>The files the user chose to open: none when they cancelled or <paramref name="cancellation"/> closed the dialog.</summary>
    public static async Task<IReadOnlyList<PickedFile>> OpenFilesAsync(DesktopHost host, string parentWindow, OpenFileOptions options, CancellationToken cancellation)
    {
        var (bus, version) = await RequireAsync(host).ConfigureAwait(true);
        var dialog = Dialog(options);
        dialog.Add(KeyValuePair.Create("multiple", DBusValue.Boolean(options.AllowMultiple)));
        AddFilters(dialog, options.FileTypes);
        if (options.StartFolder is { } folder && version >= 4) dialog.Add(KeyValuePair.Create("current_folder", PathBytes(folder)));
        var response = await AskAsync(host, bus, "OpenFile", parentWindow, Title(options), dialog, cancellation).ConfigureAwait(true);
        if (response is null) return [];
        var files = new List<PickedFile>();
        foreach (var path in Paths(host, response)) files.Add(new PickedFile(path));
        return options.AllowMultiple || files.Count <= 1 ? files : [files[0]];
    }

    /// <summary>The folders the user chose: none when they cancelled or <paramref name="cancellation"/> closed the dialog.</summary>
    public static async Task<IReadOnlyList<PickedFolder>> OpenFoldersAsync(DesktopHost host, string parentWindow, OpenFolderOptions options, CancellationToken cancellation)
    {
        var (bus, version) = await RequireAsync(host).ConfigureAwait(true);
        if (version < 3) throw new NotSupportedException($"The desktop portal's file chooser (version {version}) can't ask for a folder: that takes version 3.");
        var dialog = Dialog(options);
        dialog.Add(KeyValuePair.Create("directory", DBusValue.Boolean(true)));
        dialog.Add(KeyValuePair.Create("multiple", DBusValue.Boolean(options.AllowMultiple)));
        if (options.StartFolder is { } folder && version >= 4) dialog.Add(KeyValuePair.Create("current_folder", PathBytes(folder)));
        var response = await AskAsync(host, bus, "OpenFile", parentWindow, Title(options), dialog, cancellation).ConfigureAwait(true);
        if (response is null) return [];
        var folders = new List<PickedFolder>();
        foreach (var path in Paths(host, response)) folders.Add(new PickedFolder(path));
        return options.AllowMultiple || folders.Count <= 1 ? folders : [folders[0]];
    }

    /// <summary>Where the user chose to save: null when they cancelled or <paramref name="cancellation"/> closed the dialog.</summary>
    public static async Task<SaveDestination?> SaveFileAsync(DesktopHost host, string parentWindow, SaveFileOptions options, CancellationToken cancellation)
    {
        var (bus, _) = await RequireAsync(host).ConfigureAwait(true);
        string? again = null;
        while (true)
        {
            var dialog = Dialog(options);
            AddFilters(dialog, options.FileTypes);
            if (again is not null)
            {
                dialog.Add(KeyValuePair.Create("current_file", PathBytes(again)));
            }
            else
            {
                if (options.SuggestedName.Length > 0) dialog.Add(KeyValuePair.Create("current_name", DBusValue.String(options.SuggestedName)));
                if (options.StartFolder is { } folder) dialog.Add(KeyValuePair.Create("current_folder", PathBytes(folder)));
            }
            var response = await AskAsync(host, bus, "SaveFile", parentWindow, Title(options), dialog, cancellation).ConfigureAwait(true);
            if (response is null) return null;
            string? chosen = null;
            foreach (var path in Paths(host, response))
            {
                chosen = path;
                break;
            }
            if (chosen is null || Path.GetFileName(chosen).Length == 0) return null;
            if (options.FileTypes.Count == 0 || options.FileTypes.Any(type => type.Matches(chosen))) return new SaveDestination(chosen);
            var kind = ChosenType(response, options.FileTypes) ?? options.FileTypes[0];
            var named = chosen + "." + kind.Extensions[0];
            // The dialog confirmed replacing only the name as typed: one there under the full name is asked about.
            if (!Path.Exists(named)) return new SaveDestination(named);
            again = named;
        }
    }

    /// <summary>The options every dialog has: modal to the window, and the accept button's text.</summary>
    private static List<KeyValuePair<string, DBusValue>> Dialog(FileDialogOptions options)
    {
        var dialog = new List<KeyValuePair<string, DBusValue>> { KeyValuePair.Create("modal", DBusValue.Boolean(true)) };
        // An underscore would mark the letter after it as the button's access key.
        if (options.AcceptLabel.Length > 0) dialog.Add(KeyValuePair.Create("accept_label", DBusValue.String(options.AcceptLabel.Replace("_", "__", StringComparison.Ordinal))));
        return dialog;
    }

    private static string Title(FileDialogOptions options) => options.Title.Length > 0 ? options.Title : options.Message;

    /// <summary>The session bus and the FileChooser's version; fails as the remarks say without them.</summary>
    private static async Task<(DBusConnection Bus, uint Version)> RequireAsync(DesktopHost host)
    {
        var services = await host.ServicesAsync().ConfigureAwait(true);
        if (host.Bus is not { } bus) throw new NotSupportedException("There is no session bus, so there is no desktop portal to show the file dialog.");
        if (services.FileChooser is not { } version)
            throw new NotSupportedException("The desktop portal has no file chooser (org.freedesktop.portal.FileChooser): install xdg-desktop-portal and a backend for the desktop (xdg-desktop-portal-gtk, -gnome or -kde).");
        return (bus, version);
    }

    /// <summary>Shows the dialog and waits for the answer: its results, or null for a cancel (see the remarks).</summary>
    private static async Task<PortalResponse?> AskAsync(DesktopHost host, DBusConnection bus, string method, string parentWindow, string title,
        List<KeyValuePair<string, DBusValue>> options, CancellationToken cancellation)
    {
        using var request = await PortalRequest.StartAsync(bus, PortalInterfaces.FileChooser, method, "ssa{sv}", writer =>
        {
            writer.WriteString(parentWindow);
            writer.WriteString(title);
            // The token closes the dialog once it is up (below), rather than dropping the call that shows it.
        }, options, CancellationToken.None).ConfigureAwait(true);
        using var closing = cancellation.Register(request.Close);
        var response = await request.Response.ConfigureAwait(true);
        switch (response.Code)
        {
            case PortalResponseCode.Success:
                return response;
            case PortalResponseCode.Ended when !cancellation.IsCancellationRequested:
                host.Log("The file dialog ended without an answer", new InvalidOperationException($"The portal's {method} ended (response 2)."));
                return null;
            default:
                return null;
        }
    }

    /// <summary>The answer's files as paths; URIs that aren't of files left out, said in the log.</summary>
    private static IEnumerable<string> Paths(DesktopHost host, PortalResponse response)
    {
        if (!response.TryGet("uris", "as", out var uris)) yield break;
        for (var i = 0; i < uris.Count; i++)
        {
            var text = uris[i].AsString();
            if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.IsFile && Path.IsPathFullyQualified(uri.LocalPath))
            {
                yield return uri.LocalPath;
            }
            else
            {
                host.Log("A file the dialog gave is left out", new NotSupportedException($"\"{text}\" isn't a file on this computer."));
            }
        }
    }

    /// <summary>The kind whose filter was chosen in the dialog (<c>current_filter</c>, by name), if one of <paramref name="types"/>.</summary>
    private static FileType? ChosenType(PortalResponse response, IReadOnlyList<FileType> types)
    {
        if (!response.TryGet("current_filter", "(sa(us))", out var filter)) return null;
        var name = filter[0].AsString();
        return types.FirstOrDefault(type => type.Name == name);
    }

    /// <summary>The kinds as the dialog's filters (<c>filters</c>, and <c>current_filter</c> the first).</summary>
    private static void AddFilters(List<KeyValuePair<string, DBusValue>> options, IReadOnlyList<FileType> types)
    {
        if (types.Count == 0) return;
        var filters = new DBusValue[types.Count];
        for (var i = 0; i < types.Count; i++) filters[i] = Filter(types[i]);
        options.Add(KeyValuePair.Create("filters", DBusValue.Array("(sa(us))", filters)));
        options.Add(KeyValuePair.Create("current_filter", filters[0]));
    }

    /// <summary>A kind as a filter: its name, and a glob per extension (type 0) matching it in any case.</summary>
    internal static DBusValue Filter(FileType type)
    {
        var globs = new DBusValue[type.Extensions.Count];
        for (var i = 0; i < globs.Length; i++) globs[i] = DBusValue.Struct(DBusValue.UInt32(0), DBusValue.String("*." + CaselessGlob(type.Extensions[i])));
        return DBusValue.Struct(DBusValue.String(type.Name), DBusValue.Array("(us)", globs));
    }

    /// <summary>
    /// <paramref name="extension"/> as a glob matching it in any case: each letter with a case as a bracket of both
    /// (<c>[eE]</c>), the glob's special characters in brackets of their own (<c>[*]</c>), the rest as it is.
    /// </summary>
    internal static string CaselessGlob(string extension)
    {
        var glob = new StringBuilder(extension.Length * 4);
        foreach (var c in extension)
        {
            var lower = char.ToLowerInvariant(c);
            var upper = char.ToUpperInvariant(c);
            if (lower != upper) glob.Append('[').Append(lower).Append(upper).Append(']');
            else if (c is '*' or '?' or '[' or ']' or '\\') glob.Append('[').Append(c).Append(']');
            else glob.Append(c);
        }
        return glob.ToString();
    }

    /// <summary>A path as the portal takes it: its bytes, ending with a zero byte.</summary>
    internal static DBusValue PathBytes(string path)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(path) + 1];
        Encoding.UTF8.GetBytes(path, bytes);
        return DBusValue.Bytes(bytes);
    }
}
