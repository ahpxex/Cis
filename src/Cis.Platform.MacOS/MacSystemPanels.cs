using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// A panel of AppKit's shared by the app (the color panel, the font panel), whose changes come to the application
/// delegate as an action, and whose closing it observes (<c>NSWindowWillCloseNotification</c> of the panel alone).
/// </summary>
internal abstract class MacSystemPanel<T>
{
    private Action<T>? _changed;
    private Action? _closed;
    private bool _observing;

    private protected MacSystemPanel(MacPlatform platform) => Platform = platform;

    private protected MacPlatform Platform { get; }

    public bool IsOpen { get; private set; }

    /// <summary>The panel's window.</summary>
    private protected abstract nint Panel { get; }

    private protected void Open(Action<T> changed, Action? closed, Action setUp)
    {
        ArgumentNullException.ThrowIfNull(changed);
        Platform.Dispatcher.VerifyAccess();
        // Shown for another: the one before hears the panel is no longer its; nothing is told while it is set up.
        var before = _closed;
        _changed = null;
        _closed = null;
        setUp();
        _changed = changed;
        _closed = closed;
        if (!_observing)
        {
            Msg.SendVoid(NotificationCenter, Sel.Get("addObserver:selector:name:object:"), Platform.DelegateHandle, Sel.Get("cisPanelWillClose:"),
                Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSWindowWillCloseNotification"), Panel);
            _observing = true;
        }
        IsOpen = true;
        before?.Invoke();
    }

    public void Close()
    {
        Platform.Dispatcher.VerifyAccess();
        if (!IsOpen) return;
        // Tells OnWillClose, which ends it.
        Msg.SendVoid(Panel, Sel.Get("close"));
        OnWillClose();
    }

    /// <summary>The panel told its value changed: the caller hears the value, read now.</summary>
    internal void OnChanged()
    {
        if (_changed is { } changed) changed(Read());
    }

    private protected abstract T Read();

    /// <summary>The panel is closing (the user, or <see cref="Close"/>): the caller hears it, and nothing more.</summary>
    internal void OnWillClose()
    {
        if (!IsOpen) return;
        IsOpen = false;
        var closed = _closed;
        _changed = null;
        _closed = null;
        Forget();
        closed?.Invoke();
    }

    /// <summary>Stops observing the panel and lets go of what the caller set: as it closes, and as the run ends.</summary>
    internal virtual void Forget()
    {
        if (!_observing) return;
        Msg.SendVoid(NotificationCenter, Sel.Get("removeObserver:name:object:"), Platform.DelegateHandle,
            Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSWindowWillCloseNotification"), Panel);
        _observing = false;
    }

    /// <summary>The run ends: the panel closes, the caller told nothing.</summary>
    internal void TakeDown()
    {
        _changed = null;
        _closed = null;
        if (IsOpen) Msg.SendVoid(Panel, Sel.Get("orderOut:"), 0);
        IsOpen = false;
        Forget();
    }

    private static nint NotificationCenter => Msg.Send(ObjCRuntime.GetClass("NSNotificationCenter"), Sel.Get("defaultCenter"));
}

/// <summary>
/// The color panel (<see cref="IColorPanel"/>): the shared <c>NSColorPanel</c>, continuous, its action
/// <c>cisColorChanged:</c> sent to the application delegate; colors read in sRGB.
/// </summary>
internal sealed class MacColorPanel(MacPlatform platform) : MacSystemPanel<Color>(platform), IColorPanel
{
    private bool _showsAlpha;

    private protected override nint Panel => Msg.Send(ObjCRuntime.GetClass("NSColorPanel"), Sel.Get("sharedColorPanel"));

    public void Show(Color color, bool showsAlpha, Action<Color> changed, Action? closed = null)
    {
        Open(changed, closed, () =>
        {
            using var pool = AutoreleasePool.Push();
            var panel = Panel;
            _showsAlpha = showsAlpha;
            Msg.SendVoid(panel, Sel.Get("setShowsAlpha:"), showsAlpha);
            Msg.SendVoid(panel, Sel.Get("setColor:"), Msg.Send(ObjCRuntime.GetClass("NSColor"), Sel.Get("colorWithSRGBRed:green:blue:alpha:"),
                (double)color.R, (double)color.G, (double)color.B, showsAlpha ? (double)color.A : 1.0));
            Msg.SendVoid(panel, Sel.Get("setContinuous:"), true);
            Msg.SendVoid(panel, Sel.Get("setTarget:"), Platform.DelegateHandle);
            Msg.SendVoid(panel, Sel.Get("setAction:"), Sel.Get("cisColorChanged:"));
            Msg.SendVoid(panel, Sel.Get("orderFront:"), 0);
        });
    }

    private protected override Color Read()
    {
        using var pool = AutoreleasePool.Push();
        var srgb = Msg.Send(Msg.Send(Panel, Sel.Get("color")), Sel.Get("colorUsingColorSpace:"),
            Msg.Send(ObjCRuntime.GetClass("NSColorSpace"), Sel.Get("sRGBColorSpace")));
        // A color with no sRGB form (a pattern) reads as black.
        if (srgb == 0) return Color.FromRgb(0, 0, 0);
        static float Unit(double value) => (float)Math.Clamp(value, 0, 1);
        return new Color(Unit(Msg.SendDouble(srgb, Sel.Get("redComponent"))), Unit(Msg.SendDouble(srgb, Sel.Get("greenComponent"))),
            Unit(Msg.SendDouble(srgb, Sel.Get("blueComponent"))), _showsAlpha ? Unit(Msg.SendDouble(srgb, Sel.Get("alphaComponent"))) : 1);
    }

    internal override void Forget()
    {
        base.Forget();
        var panel = Panel;
        Msg.SendVoid(panel, Sel.Get("setTarget:"), 0);
        Msg.SendVoid(panel, Sel.Get("setAction:"), 0);
    }
}

/// <summary>
/// The font panel (<see cref="IFontPanel"/>): the shared <c>NSFontManager</c>'s, its target the application delegate,
/// which hears <c>changeFont:</c> and asks the manager to convert the font it gave into the user's pick.
/// </summary>
internal sealed class MacFontPanel(MacPlatform platform) : MacSystemPanel<FontChoice>(platform), IFontPanel
{
    // NSFontManager's weights run 0 to 15, 5 regular and 9 bold; CSS's 100 to 900 (NSFontManager.h's table).
    private static readonly int[] s_appKitWeights = [2, 3, 4, 5, 6, 8, 9, 10, 12];
    private const nint ItalicMask = 1;

    // The font the panel shows (+1 reference), which the manager converts.
    private nint _font;

    private static nint Manager => Msg.Send(ObjCRuntime.GetClass("NSFontManager"), Sel.Get("sharedFontManager"));

    private protected override nint Panel => Msg.Send(Manager, Sel.Get("fontPanel:"), true);

    public void Show(FontChoice font, Action<FontChoice> changed, Action? closed = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(font.Family, nameof(font));
        Open(changed, closed, () =>
        {
            using var pool = AutoreleasePool.Push();
            var manager = Manager;
            var size = font.Size > 0 ? font.Size : 13;
            var weight = s_appKitWeights[Math.Clamp((font.Weight + 50) / 100, 1, 9) - 1];
            var nsFont = Msg.Send(manager, Sel.Get("fontWithFamily:traits:weight:size:"), NSString.Create(font.Family), font.Italic ? ItalicMask : 0, weight, (double)size);
            // A family the system doesn't have: the panel starts on the system's font at that size.
            if (nsFont == 0) nsFont = Msg.Send(ObjCRuntime.GetClass("NSFont"), Sel.Get("systemFontOfSize:"), (double)size);
            Keep(nsFont);
            Msg.SendVoid(manager, Sel.Get("setTarget:"), Platform.DelegateHandle);
            Msg.SendVoid(manager, Sel.Get("setSelectedFont:isMultiple:"), nsFont, false);
            Msg.SendVoid(manager, Sel.Get("orderFrontFontPanel:"), 0);
        });
    }

    private void Keep(nint font)
    {
        if (font != 0) ObjCRuntime.objc_retain(font);
        if (_font != 0) ObjCRuntime.objc_release(_font);
        _font = font;
    }

    private protected override FontChoice Read()
    {
        using var pool = AutoreleasePool.Push();
        var manager = Manager;
        var font = Msg.Send(manager, Sel.Get("convertFont:"), _font);
        if (font == 0) font = _font;
        Keep(font);
        var appKitWeight = (int)Msg.Send(manager, Sel.Get("weightOfFont:"), font);
        var nearest = 0;
        for (var i = 1; i < s_appKitWeights.Length; i++)
        {
            if (Math.Abs(s_appKitWeights[i] - appKitWeight) < Math.Abs(s_appKitWeights[nearest] - appKitWeight)) nearest = i;
        }
        var italic = (Msg.Send(manager, Sel.Get("traitsOfFont:"), font) & ItalicMask) != 0;
        return new FontChoice(NSString.ToManaged(Msg.Send(font, Sel.Get("familyName"))), (nearest + 1) * 100, italic,
            (float)Msg.SendDouble(font, Sel.Get("pointSize")));
    }

    internal override void Forget()
    {
        base.Forget();
        Msg.SendVoid(Manager, Sel.Get("setTarget:"), 0);
        Keep(0);
    }
}
