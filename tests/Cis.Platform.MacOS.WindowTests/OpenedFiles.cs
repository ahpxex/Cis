using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// Files and links the system asks the app to open (the Finder, the Dock icon, another app opening a link of the
    /// app's scheme): the application delegate takes them, as LaunchServices hands them over
    /// (<c>application:openURLs:</c>, called here as AppKit calls it), and the app hears of the files, then the links;
    /// the process's own arguments are never taken for files to open.
    /// </summary>
    private void OpenedFiles()
    {
        Step("files and links opened from outside");
        using var pool = AutoreleasePool.Push();
        var defaults = Msg.Send(ObjCRuntime.GetClass("NSUserDefaults"), Sel.Get("standardUserDefaults"));
        var treat = Msg.Send(defaults, Sel.Get("objectForKey:"), NSString.Create("NSTreatUnknownArgumentsAsOpen"));
        Check(treat != 0 && !Msg.SendBool(treat, Sel.Get("boolValue")), "AppKit is told not to take the process's arguments for documents to open");
        // This process was started with its assembly's path among its arguments.
        Check(_opened.Count == 0, $"the process's arguments asked the app to open nothing: {Describe(_opened)}");

        var app = Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication"));
        var appDelegate = Msg.Send(app, Sel.Get("delegate"));
        Check(Msg.SendBool(appDelegate, Sel.Get("respondsToSelector:"), Sel.Get("application:openURLs:")), "the application delegate takes URLs to open");

        var urls = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        Msg.SendVoid(urls, Sel.Get("addObject:"), FileUrl("/tmp/Emma.epub"));
        Msg.SendVoid(urls, Sel.Get("addObject:"), Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("URLWithString:"), NSString.Create("https://example.org/book.epub")));
        Msg.SendVoid(urls, Sel.Get("addObject:"), FileUrl("/tmp/Books 中文"));
        Msg.SendVoid(appDelegate, Sel.Get("application:openURLs:"), app, urls);
        Check(_opened.Count == 2 && _opened[0].SequenceEqual(["/tmp/Emma.epub", "/tmp/Books 中文"]) && _opened[1].SequenceEqual(["link https://example.org/book.epub"]),
            $"the app is told the files, in order, then the link: {Describe(_opened)}");
        _opened.Clear();

        // Links of the app's scheme, as another app opens them: as .NET reads them (an empty path is "/"), query and escapes kept.
        var links = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        Msg.SendVoid(links, Sel.Get("addObject:"), Link("cis-test://open?title=Milk%20%26%20eggs"));
        Msg.SendVoid(links, Sel.Get("addObject:"), Link("cis-test://show/today"));
        Msg.SendVoid(appDelegate, Sel.Get("application:openURLs:"), app, links);
        Check(_opened.Count == 1 && _opened[0].SequenceEqual(["link cis-test://open/?title=Milk%20%26%20eggs", "link cis-test://show/today"]),
            $"the app is told the links, in order: {Describe(_opened)}");
        _opened.Clear();
        // A process outside a bundle declares no scheme: the system sends it no links.
        Check(_platform!.UrlSchemes.Count == 0, $"no URL schemes are declared outside a bundle: {string.Join(", ", _platform.UrlSchemes)}");

        Step("secrets");
        // The user's secrets are the keychain's (tried in a keychain of their own by Cis.Platform.MacOS.Tests: not the
        // user's, here).
        Check(_platform!.Secrets is MacSecretStore, $"the platform keeps secrets in the keychain: {_platform.Secrets}");

        static nint Link(string text) => Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("URLWithString:"), NSString.Create(text));

        static nint FileUrl(string path) => Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("fileURLWithPath:"), NSString.Create(path));
    }

    private static string Describe(List<string[]> opened) =>
        opened.Count == 0 ? "none" : string.Join("; ", opened.Select(files => string.Join(", ", files)));
}
