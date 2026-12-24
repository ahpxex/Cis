using Cis.Graphics;

namespace Cis.Platform;

/// <summary>An app the system opens files or links with (<see cref="IDefaultApps"/>).</summary>
/// <param name="Name">Its name, as the system shows it to the user.</param>
/// <param name="Path">
/// Where it is: its bundle on macOS, its executable on Windows, its desktop entry on Linux; null where the system doesn't
/// say (an app of the Microsoft Store).
/// </param>
/// <param name="Id">
/// What the system knows it by: its bundle identifier on macOS, its app user model id on Windows, its desktop file's id on
/// Linux; null where it has none.
/// </param>
/// <param name="IsThisApp">Whether it is this app.</param>
public sealed record InstalledApp(string Name, string? Path, string? Id, bool IsThisApp);

/// <summary>What an app can be the default for (<see cref="IDefaultApps"/>): the links of a scheme, or the files of an extension.</summary>
public readonly record struct DefaultAppTarget
{
    private DefaultAppTarget(string name, bool isScheme) => (Name, IsScheme) = (name, isScheme);

    /// <summary>The scheme without its colon (<c>https</c>), or the extension without its period (<c>epub</c>), in lower case.</summary>
    public string Name { get; }

    /// <summary>Whether <see cref="Name"/> is a scheme.</summary>
    public bool IsScheme { get; }

    /// <summary>The links of <paramref name="scheme"/>: <c>https</c>, <c>mailto</c>, <c>myapp</c>.</summary>
    /// <exception cref="ArgumentException">It isn't a scheme's name, or is <c>file</c>, whose links are files.</exception>
    public static DefaultAppTarget Scheme(string scheme)
    {
        ArgumentNullException.ThrowIfNull(scheme);
        if (!Uri.CheckSchemeName(scheme) || scheme.Equals(Uri.UriSchemeFile, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException($"\"{scheme}\" isn't a scheme links have.", nameof(scheme));
        return new DefaultAppTarget(scheme.ToLowerInvariant(), isScheme: true);
    }

    /// <summary>The files whose names end in <paramref name="extension"/>, given with its period or without.</summary>
    /// <exception cref="ArgumentException">It isn't an extension.</exception>
    public static DefaultAppTarget Extension(string extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        var name = extension.StartsWith('.') ? extension[1..] : extension;
        if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+')) throw new ArgumentException($"\"{extension}\" isn't a file's extension.", nameof(extension));
        return new DefaultAppTarget(name.ToLowerInvariant(), isScheme: false);
    }

    /// <inheritdoc/>
    public override string ToString() => IsScheme ? Name + ":" : "." + Name;
}

/// <summary>What came of asking to be the default app (<see cref="IDefaultApps.MakeDefaultAsync"/>).</summary>
public enum DefaultAppChange
{
    /// <summary>The app is the default now, or was already.</summary>
    Made,

    /// <summary>The user refused the system's question, or the system refused: what opens it is as it was.</summary>
    Refused,

    /// <summary>
    /// Only the user changes it, in the system's settings, which were opened there (Windows): the app reads later whether
    /// they did.
    /// </summary>
    LeftToUser,
}

/// <summary>
/// Which apps open files and links, and making this app the one that does (<see cref="IPlatform.DefaultApps"/>). Called on
/// the UI thread; the system is asked off it where it can be slow, and the tasks complete in work posted to the UI
/// dispatcher.
/// </summary>
public interface IDefaultApps
{
    /// <summary>
    /// Whether the system says which app opens what: not to an app in a sandbox on Linux, which sees no other apps, so
    /// that every search answers null.
    /// </summary>
    bool CanFind { get; }

    /// <summary>The app a double-click on the file at <paramref name="path"/> (a full path) opens it with; null for none, or nothing there.</summary>
    Task<InstalledApp?> FindForFileAsync(string path);

    /// <summary>The app that opens <paramref name="target"/>'s links or files; null for none.</summary>
    Task<InstalledApp?> FindAsync(DefaultAppTarget target);

    /// <summary>The icon of <paramref name="app"/>, as <see cref="IFileImages.GetIconAsync"/> gives one; null where it can't be had.</summary>
    Task<Bitmap?> GetIconAsync(InstalledApp app, int pixels);

    /// <summary>
    /// Asks the system to open <paramref name="target"/>'s links or files with this app: macOS may ask the user, Windows
    /// leaves it to them in Settings, a Linux desktop does as it is told. An app asks because the user asked it to (a
    /// button in its settings), never by itself as it starts.
    /// </summary>
    /// <param name="target">One of the app's own: a scheme or an extension it declares (<c>CisUrlScheme</c>, <c>CisDocumentType</c>).</param>
    /// <exception cref="InvalidOperationException">
    /// (Through the task.) The system can't open anything with this app: it doesn't declare <paramref name="target"/>, or
    /// runs from outside a bundle on macOS, under the <c>dotnet</c> host, or in a sandbox on Linux.
    /// </exception>
    Task<DefaultAppChange> MakeDefaultAsync(DefaultAppTarget target);
}
