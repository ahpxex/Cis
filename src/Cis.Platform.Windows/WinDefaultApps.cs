using Cis.Graphics;
using Cis.Interop.Windows;
using Cis.Threading;
using Path = System.IO.Path;

namespace Cis.Platform.Windows;

/// <summary>
/// Which apps Windows opens files and links with (<see cref="IDefaultApps"/>), as the shell's associations have them:
/// the user's choice over the extension's own. Only the user changes them, in Settings, which this app's page is opened
/// in (<see cref="WinDefaultPrograms"/>).
/// </summary>
/// <param name="dispatcher">Where the tasks complete.</param>
/// <param name="shell">The shell's thread.</param>
/// <param name="images">Where icons come from.</param>
/// <param name="owner">The app's name.</param>
/// <param name="executable">The app's own executable; null under the <c>dotnet</c> host.</param>
/// <param name="registers">Whether this run writes to the user's shell (<see cref="WinSystemRun.NoRegistrationVariable"/>).</param>
/// <param name="declares">Whether the app declares it opens a target.</param>
internal sealed class WinDefaultApps(Dispatcher dispatcher, Func<WinShellWorker> shell, WinFileImages images, string owner, string? executable, bool registers,
    Func<DefaultAppTarget, bool> declares) : IDefaultApps
{
    // How deep a shortcut to a shortcut is followed, as opening one does (WinShell.Opens).
    private const int ShortcutDepth = 4;

    public bool CanFind => true;

    public Task<InstalledApp?> FindForFileAsync(string path)
    {
        IFileImages.Check(path, 1);
        dispatcher.VerifyAccess();
        return dispatcher.Complete(shell().Run(() => FindForFile(path, 0)));
    }

    /// <summary>
    /// The app of the file or folder at <paramref name="path"/>, or of what it points at if it is a shortcut. The path the
    /// app gave is looked at wherever it is; one a shortcut names (<paramref name="depth"/> above 0) only on this
    /// computer's own drives (<see cref="WinNamedPlaces.IsLocal"/>), as the shortcut may be anyone's: elsewhere its name
    /// alone tells the app, by its extension, and none where it has none (a folder, or a file no app opens).
    /// </summary>
    private InstalledApp? FindForFile(string path, int depth)
    {
        if (depth > 0 && !WinNamedPlaces.IsLocal(path)) return Path.GetExtension(path) is { Length: > 1 } named ? Find(named, 0) : null;
        if (Directory.Exists(path)) return Find("Folder", 0);
        if (!File.Exists(path)) return null;
        var extension = Path.GetExtension(path);
        if (extension.Length > 1 && Find(extension, 0) is { } app) return app;
        return depth < ShortcutDepth && WinShell.ShortcutTarget(path) is { Length: > 0 } target ? FindForFile(target, depth + 1) : null;
    }

    public Task<InstalledApp?> FindAsync(DefaultAppTarget target)
    {
        dispatcher.VerifyAccess();
        return dispatcher.Complete(shell().Run(() => Find(target)));
    }

    private InstalledApp? Find(DefaultAppTarget target) => target.IsScheme ? Find(target.Name, Shell32.ASSOCF_IS_PROTOCOL) : Find("." + target.Name, 0);

    /// <summary>The app of the type or scheme <paramref name="assoc"/> (<see cref="WinShell.HasApp"/>); null for none.</summary>
    private InstalledApp? Find(string assoc, uint flags)
    {
        if (!WinShell.HasApp(assoc, flags)) return null;
        flags |= Shell32.ASSOCF_INIT_IGNOREUNKNOWN;
        var path = WinShell.Query(assoc, flags, Shell32.ASSOCSTR_EXECUTABLE);
        // A program itself (an .exe opens as itself: "%1") has no app.
        if (path is not null && !Path.IsPathFullyQualified(path)) path = null;
        var id = WinShell.Query(assoc, flags, Shell32.ASSOCSTR_APPID);
        var name = WinShell.Query(assoc, flags, Shell32.ASSOCSTR_FRIENDLYAPPNAME) ?? Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrEmpty(name) || (path is null && id is null)) return null;
        return new InstalledApp(name, path, id, executable is not null && string.Equals(path, executable, StringComparison.OrdinalIgnoreCase));
    }

    /// <remarks>An app of the Store's is a place of the shell's (its Applications folder), by its app user model id.</remarks>
    public Task<Bitmap?> GetIconAsync(InstalledApp app, int pixels)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.Path is not null) return images.GetIconAsync(app.Path, pixels);
        ArgumentOutOfRangeException.ThrowIfLessThan(pixels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pixels, IFileImages.LargestSide);
        return app.Id is null ? Task.FromResult<Bitmap?>(null) : images.GetItemIconAsync(@"shell:AppsFolder\" + app.Id, pixels);
    }

    public async Task<DefaultAppChange> MakeDefaultAsync(DefaultAppTarget target)
    {
        dispatcher.VerifyAccess();
        if (executable is null) throw new InvalidOperationException($"The app runs under the dotnet host, so Windows can't open {target} with it.");
        if (!declares(target)) throw new InvalidOperationException($"The app doesn't declare that it opens {target} (CisUrlScheme, CisDocumentType).");
        if (await FindAsync(target).ConfigureAwait(true) is { IsThisApp: true }) return DefaultAppChange.Made;
        if (!registers) throw new InvalidOperationException($"This run leaves the user's shell alone ({WinSystemRun.NoRegistrationVariable}).");
        return WinShell.OpenUrl(WinDefaultPrograms.SettingsPage(owner)) ? DefaultAppChange.LeftToUser : DefaultAppChange.Refused;
    }
}
