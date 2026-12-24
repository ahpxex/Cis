using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Which apps Launch Services opens files and links with (<see cref="IDefaultApps"/>), through <c>NSWorkspace</c>, whose
/// answers come from its database at once.
/// </summary>
/// <remarks>
/// Making this app the default is for its bundle, as Launch Services knows it: macOS asks the user itself where it wants
/// their word (the browser, the mail app), and does the rest unasked.
/// </remarks>
internal sealed class MacDefaultApps(MacPlatform platform) : IDefaultApps
{
    public bool CanFind => true;

    public Task<InstalledApp?> FindForFileAsync(string path)
    {
        IFileImages.Check(path, 1);
        platform.Dispatcher.VerifyAccess();
        if (!System.IO.Path.Exists(path)) return Task.FromResult<InstalledApp?>(null);
        using var pool = AutoreleasePool.Push();
        return Task.FromResult(AppAt(Msg.Send(Workspace, Sel.Get("URLForApplicationToOpenURL:"), MacPlatform.FileUrl(path)), MacUpdateInstaller.RunningBundle()));
    }

    public Task<InstalledApp?> FindAsync(DefaultAppTarget target)
    {
        platform.Dispatcher.VerifyAccess();
        return Task.FromResult(Find(target, MacUpdateInstaller.RunningBundle()));
    }

    internal static InstalledApp? Find(DefaultAppTarget target, string? runningBundle)
    {
        using var pool = AutoreleasePool.Push();
        return AppAt(target.IsScheme
            ? Msg.Send(Workspace, Sel.Get("URLForApplicationToOpenURL:"), SchemeUrl(target.Name))
            : Msg.Send(Workspace, Sel.Get("URLForApplicationToOpenContentType:"), ContentType(target.Name)), runningBundle);
    }

    public Task<Bitmap?> GetIconAsync(InstalledApp app, int pixels)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Path is null ? Task.FromResult<Bitmap?>(null) : platform.FileImages.GetIconAsync(app.Path, pixels);
    }

    public async Task<DefaultAppChange> MakeDefaultAsync(DefaultAppTarget target)
    {
        platform.Dispatcher.VerifyAccess();
        if (MacUpdateInstaller.RunningBundle() is not { } bundle) throw new InvalidOperationException($"The app doesn't run from an app bundle, so macOS can't open {target} with it.");
        if (!Opens(target, bundle)) throw new InvalidOperationException($"The app doesn't declare that it opens {target} (CisUrlScheme, CisDocumentType).");
        if (Find(target, bundle) is { IsThisApp: true }) return DefaultAppChange.Made;
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Ask(target, bundle, done);
        _ = await platform.Dispatcher.Complete(done.Task).ConfigureAwait(true);
        // The answer tells of an error where the user kept the other app, but not always: what opens it now is what counts.
        return Find(target, bundle) is { IsThisApp: true } ? DefaultAppChange.Made : DefaultAppChange.Refused;
    }

    private static unsafe void Ask(DefaultAppTarget target, string bundle, TaskCompletionSource<string?> done)
    {
        using var pool = AutoreleasePool.Push();
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, void>)&Changed, done);
        try
        {
            if (target.IsScheme) Msg.SendVoid(Workspace, Sel.Get("setDefaultApplicationAtURL:toOpenURLsWithScheme:completionHandler:"), MacPlatform.FileUrl(bundle), NSString.Create(target.Name), block);
            else Msg.SendVoid(Workspace, Sel.Get("setDefaultApplicationAtURL:toOpenContentType:completionHandler:"), MacPlatform.FileUrl(bundle), ContentType(target.Name), block);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
    }

    [UnmanagedCallersOnly]
    private static void Changed(nint block, nint error)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            ((TaskCompletionSource<string?>)EscapingBlock.GetTarget(block)).TrySetResult(error == 0 ? null : NSString.ToManaged(Msg.Send(error, Sel.Get("localizedDescription"))));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    /// <summary>Whether the app at <paramref name="bundle"/> is among those that say they open <paramref name="target"/>.</summary>
    internal static bool Opens(DefaultAppTarget target, string bundle)
    {
        using var pool = AutoreleasePool.Push();
        var apps = target.IsScheme
            ? Msg.Send(Workspace, Sel.Get("URLsForApplicationsToOpenURL:"), SchemeUrl(target.Name))
            : Msg.Send(Workspace, Sel.Get("URLsForApplicationsToOpenContentType:"), ContentType(target.Name));
        for (nint i = 0, count = apps == 0 ? 0 : Msg.Send(apps, Sel.Get("count")); i < count; i++)
        {
            if (MacFilePanel.PathOf(Msg.Send(apps, Sel.Get("objectAtIndex:"), i)) is { } path && Same(path, bundle)) return true;
        }
        return false;
    }

    private static nint Workspace => Msg.Send(ObjCRuntime.GetClass("NSWorkspace"), Sel.Get("sharedWorkspace"));

    // Launch Services goes by the scheme alone, but reads it from a URL.
    private static nint SchemeUrl(string scheme) => Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("URLWithString:"), NSString.Create(scheme + "://x"));

    private static nint ContentType(string extension)
    {
        Frameworks.EnsureUniformTypeIdentifiersLoaded();
        return Msg.Send(ObjCRuntime.GetClass("UTType"), Sel.Get("typeWithFilenameExtension:"), NSString.Create(extension));
    }

    /// <summary>The app whose bundle is at <paramref name="url"/> (an <c>NSURL</c>); null for 0.</summary>
    private static InstalledApp? AppAt(nint url, string? runningBundle)
    {
        if (url == 0 || MacFilePanel.PathOf(url) is not { } path) return null;
        var name = NSString.ToManaged(Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSFileManager"), Sel.Get("defaultManager")), Sel.Get("displayNameAtPath:"), NSString.Create(path)));
        // The Finder shows an app's extension only to a user who asked for all of them.
        if (name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        var bundle = Msg.Send(ObjCRuntime.GetClass("NSBundle"), Sel.Get("bundleWithURL:"), url);
        var id = bundle == 0 ? 0 : Msg.Send(bundle, Sel.Get("bundleIdentifier"));
        return new InstalledApp(name, path, id == 0 ? null : NSString.ToManaged(id), runningBundle is not null && Same(path, runningBundle));
    }

    private static bool Same(string a, string b) => string.Equals(System.IO.Path.TrimEndingDirectorySeparator(a), System.IO.Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
}
