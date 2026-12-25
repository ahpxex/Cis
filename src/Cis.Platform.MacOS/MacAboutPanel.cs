using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// AppKit's standard about panel (<see cref="IAboutPanel"/>): the app's icon, name and version, the credits with the
/// website's link under them, and the copyright line. What the app leaves empty AppKit takes from the bundle.
/// </summary>
/// <remarks>
/// The panel is a window of AppKit's the app never sees by name: the one found on screen after it was ordered front that
/// wasn't there before, kept to close as the run ends.
/// </remarks>
internal sealed class MacAboutPanel(MacPlatform platform, nint app) : IAboutPanel
{
    private nint _panel;

    public AboutInfo Info
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            platform.Dispatcher.VerifyAccess();
            field = value;
        }
    } = new();

    /// <summary>The panel's window once it was shown (retained); 0 before.</summary>
    internal nint Panel => _panel;

    public void Show()
    {
        platform.Dispatcher.VerifyAccess();
        using var pool = AutoreleasePool.Push();
        var before = _panel == 0 ? Windows() : [];
        Msg.SendVoid(app, Sel.Get("orderFrontStandardAboutPanelWithOptions:"), Options(Info));
        if (_panel != 0) return;
        foreach (var window in Windows())
        {
            if (before.Contains(window) || !Msg.SendBool(window, Sel.Get("isVisible"))) continue;
            _panel = ObjCRuntime.objc_retain(window);
            break;
        }
    }

    /// <summary>The run ends: the panel closes.</summary>
    internal void TakeDown()
    {
        if (_panel == 0) return;
        Msg.SendVoid(_panel, Sel.Get("orderOut:"), 0);
        ObjCRuntime.objc_release(_panel);
        _panel = 0;
    }

    private HashSet<nint> Windows()
    {
        var windows = Msg.Send(app, Sel.Get("windows"));
        var count = Msg.Send(windows, Sel.Get("count"));
        var found = new HashSet<nint>();
        for (nint i = 0; i < count; i++) found.Add(Msg.Send(windows, Sel.Get("objectAtIndex:"), i));
        return found;
    }

    /// <summary>The panel's options for <paramref name="info"/>, an autoreleased dictionary with only what the app gives.</summary>
    private static nint Options(AboutInfo info)
    {
        var options = Msg.Send(ObjCRuntime.GetClass("NSMutableDictionary"), Sel.Get("dictionary"));
        if (info.Name.Length > 0) Set(options, AppKitKey("NSAboutPanelOptionApplicationName"), NSString.Create(info.Name));
        if (info.Version.Length > 0)
        {
            Set(options, AppKitKey("NSAboutPanelOptionApplicationVersion"), NSString.Create(info.Version));
            // The app's version alone: the bundle's build number would follow it in brackets.
            Set(options, AppKitKey("NSAboutPanelOptionVersion"), NSString.Create(""));
        }
        // AppKit has no constant for this key, which its documentation gives by its text.
        if (info.Copyright.Length > 0) Set(options, NSString.Create("Copyright"), NSString.Create(info.Copyright));
        if (info.Credits.Length > 0 || info.Website is not null)
        {
            var credits = Credits(info);
            Set(options, AppKitKey("NSAboutPanelOptionCredits"), credits);
            ObjCRuntime.objc_release(credits);
        }
        return options;
    }

    /// <summary>The credits and the link under them, centered, in the small system font and the label color (+1 reference).</summary>
    private static nint Credits(AboutInfo info)
    {
        const nint AlignCenter = 1; // NSTextAlignmentCenter
        var text = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSMutableAttributedString"), Sel.Get("alloc")), Sel.Get("init"));
        var attributes = Msg.Send(ObjCRuntime.GetClass("NSMutableDictionary"), Sel.Get("dictionary"));
        var fontClass = ObjCRuntime.GetClass("NSFont");
        Set(attributes, AppKitKey("NSFontAttributeName"), Msg.Send(fontClass, Sel.Get("systemFontOfSize:"), Msg.SendDouble(fontClass, Sel.Get("smallSystemFontSize"))));
        Set(attributes, AppKitKey("NSForegroundColorAttributeName"), Msg.Send(ObjCRuntime.GetClass("NSColor"), Sel.Get("labelColor")));
        var paragraph = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSMutableParagraphStyle"), Sel.Get("alloc")), Sel.Get("init"));
        Msg.SendVoid(paragraph, Sel.Get("setAlignment:"), AlignCenter);
        Set(attributes, AppKitKey("NSParagraphStyleAttributeName"), paragraph);
        ObjCRuntime.objc_release(paragraph);
        if (info.Credits.Length > 0) Append(text, info.Credits + (info.Website is null ? "" : "\n"), attributes);
        if (info.Website is { } website && Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("URLWithString:"), NSString.Create(website.AbsoluteUri)) is not 0 and var url)
        {
            Set(attributes, AppKitKey("NSLinkAttributeName"), url);
            Append(text, info.WebsiteText, attributes);
        }
        return text;
    }

    private static void Append(nint text, string words, nint attributes)
    {
        var part = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSAttributedString"), Sel.Get("alloc")), Sel.Get("initWithString:attributes:"), NSString.Create(words), attributes);
        Msg.SendVoid(text, Sel.Get("appendAttributedString:"), part);
        ObjCRuntime.objc_release(part);
    }

    private static void Set(nint dictionary, nint key, nint value) => Msg.SendVoid(dictionary, Sel.Get("setObject:forKey:"), value, key);

    private static nint AppKitKey(string name) => Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, name);
}
