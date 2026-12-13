using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The app's Dock icon (<see cref="IAppTile"/>): the badge is the dock tile's <c>badgeLabel</c>, the progress a picture
/// of the app's icon with a bar drawn over its foot shown as the tile's content view, the menu what the application
/// delegate gives AppKit for the Dock (<c>applicationDockMenu:</c>), and attention <c>requestUserAttention:</c>.
/// </summary>
internal sealed unsafe class MacAppTile : IAppTile
{
    private readonly MacPlatform _platform;
    private readonly nint _app;
    private string? _badge;
    private double? _progress;
    // The image view showing the icon with the progress bar, while there is one (+1 reference).
    private nint _progressView;
    // How many of the main screen's pixels wide the bar's filled part was drawn: a change finer than one draws nothing new.
    private long _drawnPixels = -1;

    public MacAppTile(MacPlatform platform, nint app)
    {
        _platform = platform;
        _app = app;
        Menu = new MacMenu(platform, MacMenu.NewNSMenu(""), owned: true);
    }

    private nint DockTile => Msg.Send(_app, Sel.Get("dockTile"));

    public string? Badge
    {
        get => _badge;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            var badge = string.IsNullOrEmpty(value) ? null : value;
            if (_badge == badge) return;
            _badge = badge;
            using var pool = AutoreleasePool.Push();
            Msg.SendVoid(DockTile, Sel.Get("setBadgeLabel:"), badge is null ? 0 : NSString.Create(badge));
        }
    }

    public double? Progress
    {
        get => _progress;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (value is { } v && double.IsNaN(v)) throw new ArgumentException("Progress is a number from 0 to 1, or null for none.", nameof(value));
            var progress = value is { } p ? Math.Clamp(p, 0, 1) : (double?)null;
            if (_progress == progress) return;
            _progress = progress;
            ShowProgress();
        }
    }

    public MacMenu Menu { get; }

    INativeMenu IAppTile.Menu => Menu;

    /// <summary>The Dock's menu for the app: its commands, or none while it has none.</summary>
    public nint DockMenu => Menu.Count > 0 ? Menu.Handle : 0;

    public IDisposable RequestAttention(AttentionRequest request)
    {
        _platform.Dispatcher.VerifyAccess();
        // NSCriticalRequest, NSInformationalRequest.
        var id = Msg.Send(_app, Sel.Get("requestUserAttention:"), request == AttentionRequest.Critical ? 0 : 10);
        return new Attention(this, id);
    }

    private sealed class Attention(MacAppTile tile, nint id) : IDisposable
    {
        private bool _ended;

        public void Dispose()
        {
            if (_ended) return;
            _ended = true;
            // Zero: the app was active, and nothing was asked.
            if (id != 0 && tile._app != 0) Msg.SendVoid(tile._app, Sel.Get("cancelUserAttentionRequest:"), id);
        }
    }

    /// <summary>The app's icon changed (<see cref="MacPlatform.SetApplicationIcon"/>): a progress picture is drawn again over it.</summary>
    public void OnIconChanged()
    {
        if (_progress is null) return;
        // The bar is as wide as it was, the icon under it isn't.
        _drawnPixels = -1;
        ShowProgress();
    }

    /// <summary>
    /// Shows the progress as the tile's content: the app's icon as the Dock draws it, with a rounded bar over its foot,
    /// dark under the part to go and white over the part done; none puts the icon back. The picture is drawn again only
    /// when the filled part's width changes by a pixel of the main screen, so progress told at every piece of a download
    /// draws the Dock icon as often as it looks different.
    /// </summary>
    private void ShowProgress()
    {
        using var pool = AutoreleasePool.Push();
        var tile = DockTile;
        if (_progress is not { } progress)
        {
            Msg.SendVoid(tile, Sel.Get("setContentView:"), 0);
            Msg.SendVoid(tile, Sel.Get("display"));
            if (_progressView != 0) _platform.ReleaseLater(_progressView);
            _progressView = 0;
            _drawnPixels = -1;
            return;
        }
        var size = Msg.SendSize(tile, Sel.Get("size"));
        var height = size.Height * 0.12;
        var track = new CGRect(size.Width * 0.1, size.Height * 0.08, size.Width * 0.8, height);
        var inset = height * 0.18;
        var inner = new CGRect(track.X + inset, track.Y + inset, (track.Width - (2 * inset)) * progress, height - (2 * inset));
        var screen = Msg.Send(ObjCRuntime.GetClass("NSScreen"), Sel.Get("mainScreen"));
        var scale = screen == 0 ? 1 : Msg.SendDouble(screen, Sel.Get("backingScaleFactor"));
        var pixels = (long)Math.Round(inner.Width * scale);
        if (_progressView != 0 && pixels == _drawnPixels) return;
        _drawnPixels = pixels;
        var image = ((delegate* unmanaged<nint, nint, CGSize, nint>)Msg.Handle)(Msg.Send(ObjCRuntime.GetClass("NSImage"), Sel.Get("alloc")),
            Sel.Get("initWithSize:"), size);
        Msg.SendVoid(image, Sel.Get("lockFocus"));
        try
        {
            var icon = Msg.Send(_app, Sel.Get("applicationIconImage"));
            // NSCompositingOperationSourceOver.
            ((delegate* unmanaged<nint, nint, CGRect, CGRect, nuint, double, void>)Msg.Handle)(icon, Sel.Get("drawInRect:fromRect:operation:fraction:"),
                new CGRect(0, 0, size.Width, size.Height), default, 2, 1.0);
            Fill(track, height / 2, 0, 0.6);
            if (inner.Width > 0) Fill(inner, inner.Height / 2, 1, 1);
        }
        finally
        {
            Msg.SendVoid(image, Sel.Get("unlockFocus"));
        }
        if (_progressView == 0)
        {
            _progressView = ObjCRuntime.objc_retain(Msg.Send(ObjCRuntime.GetClass("NSImageView"), Sel.Get("imageViewWithImage:"), image));
            Msg.SendVoid(tile, Sel.Get("setContentView:"), _progressView);
        }
        else
        {
            Msg.SendVoid(_progressView, Sel.Get("setImage:"), image);
        }
        ObjCRuntime.objc_release(image);
        Msg.SendVoid(tile, Sel.Get("display"));
    }

    /// <summary>Fills a rounded rectangle in the image being drawn, in a gray of <paramref name="white"/> at <paramref name="alpha"/>.</summary>
    private static void Fill(CGRect rect, double radius, double white, double alpha)
    {
        var color = ((delegate* unmanaged<nint, nint, double, double, nint>)Msg.Handle)(ObjCRuntime.GetClass("NSColor"), Sel.Get("colorWithWhite:alpha:"),
            white, alpha);
        Msg.SendVoid(color, Sel.Get("setFill"));
        var path = ((delegate* unmanaged<nint, nint, CGRect, double, double, nint>)Msg.Handle)(ObjCRuntime.GetClass("NSBezierPath"),
            Sel.Get("bezierPathWithRoundedRect:xRadius:yRadius:"), rect, radius, radius);
        Msg.SendVoid(path, Sel.Get("fill"));
    }

    /// <summary>The run ended: the badge, the progress and the app's menu come off the Dock.</summary>
    public void Reset()
    {
        using var pool = AutoreleasePool.Push();
        var tile = DockTile;
        Msg.SendVoid(tile, Sel.Get("setBadgeLabel:"), 0);
        Msg.SendVoid(tile, Sel.Get("setContentView:"), 0);
        Msg.SendVoid(tile, Sel.Get("display"));
        if (_progressView != 0) ObjCRuntime.objc_release(_progressView);
        _progressView = 0;
        _badge = null;
        _progress = null;
        _drawnPixels = -1;
        Menu.ReleaseAll();
    }
}

/// <summary>
/// An item at the right of the menu bar (<see cref="IStatusItem"/>): an <c>NSStatusItem</c> of variable length, whose
/// button shows the text and the icon (as a template image) and, while the item's menu is empty, tells the app it was
/// pressed (the application delegate's <c>cisStatusItemPressed:</c>); with entries, the menu is the status item's and
/// opens on a press.
/// </summary>
internal sealed class MacStatusItem : IStatusItem
{
    // NSVariableStatusItemLength.
    private const double VariableLength = -1;

    private readonly MacPlatform _platform;
    private readonly Action? _pressed;
    private nint _item;
    private string _text = "";
    private string _toolTip = "";
    private Bitmap? _icon;
    private float _iconScale = 1;
    private bool _menuShown;

    public MacStatusItem(MacPlatform platform, Action? pressed)
    {
        _platform = platform;
        _pressed = pressed;
        using var pool = AutoreleasePool.Push();
        var bar = Msg.Send(ObjCRuntime.GetClass("NSStatusBar"), Sel.Get("systemStatusBar"));
        // The bar doesn't keep the item: it shows while referenced.
        _item = ObjCRuntime.objc_retain(Msg.Send(bar, Sel.Get("statusItemWithLength:"), VariableLength));
        Button = Msg.Send(_item, Sel.Get("button"));
        Msg.SendVoid(Button, Sel.Get("setTarget:"), platform.DelegateHandle);
        Msg.SendVoid(Button, Sel.Get("setAction:"), Sel.Get("cisStatusItemPressed:"));
        Menu = new MacMenu(platform, MacMenu.NewNSMenu(""), owned: true, changed: OnMenuChanged);
    }

    /// <summary>The <c>NSStatusItem</c> (+1 reference), until the item is disposed.</summary>
    public nint Handle => _item;

    /// <summary>The item's button: the <c>sender</c> of its action.</summary>
    public nint Button { get; private set; }

    public string Text
    {
        get => _text;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _platform.Dispatcher.VerifyAccess();
            ObjectDisposedException.ThrowIf(_item == 0, this);
            if (_text == value) return;
            _text = value;
            using var pool = AutoreleasePool.Push();
            Msg.SendVoid(Button, Sel.Get("setTitle:"), NSString.Create(value));
            UpdateImagePosition();
        }
    }

    public Bitmap? Icon
    {
        get => _icon;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            ObjectDisposedException.ThrowIf(_item == 0, this);
            if (ReferenceEquals(_icon, value)) return;
            _icon = value;
            ShowIcon();
        }
    }

    public float IconScale
    {
        get => _iconScale;
        set
        {
            if (!(value > 0)) throw new ArgumentOutOfRangeException(nameof(value), value, "A scale is positive.");
            _platform.Dispatcher.VerifyAccess();
            if (_iconScale == value) return;
            _iconScale = value;
            ShowIcon();
        }
    }

    public string ToolTip
    {
        get => _toolTip;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _platform.Dispatcher.VerifyAccess();
            ObjectDisposedException.ThrowIf(_item == 0, this);
            if (_toolTip == value) return;
            _toolTip = value;
            using var pool = AutoreleasePool.Push();
            Msg.SendVoid(Button, Sel.Get("setToolTip:"), value.Length == 0 ? 0 : NSString.Create(value));
            Msg.SendVoid(Button, Sel.Get("setAccessibilityLabel:"), value.Length == 0 ? 0 : NSString.Create(value));
        }
    }

    public MacMenu Menu { get; }

    INativeMenu IStatusItem.Menu => Menu;

    private void ShowIcon()
    {
        if (_item == 0) return;
        using var pool = AutoreleasePool.Push();
        if (_icon is not { } icon)
        {
            Msg.SendVoid(Button, Sel.Get("setImage:"), 0);
        }
        else
        {
            var image = Images.CreateNSImage(icon, _iconScale);
            // Drawn in the bar's color, following its light or dark look.
            Msg.SendVoid(image, Sel.Get("setTemplate:"), true);
            Msg.SendVoid(Button, Sel.Get("setImage:"), image);
            ObjCRuntime.objc_release(image);
        }
        UpdateImagePosition();
    }

    private void UpdateImagePosition()
    {
        // NSImageOnly with no words, else NSImageLeft.
        Msg.SendVoid(Button, Sel.Get("setImagePosition:"), _icon is not null && _text.Length == 0 ? 1 : 2);
    }

    /// <summary>The menu gained its first entry or lost its last: a press opens it, or tells the app.</summary>
    private void OnMenuChanged()
    {
        var show = Menu.Count > 0;
        if (show == _menuShown || _item == 0) return;
        _menuShown = show;
        Msg.SendVoid(_item, Sel.Get("setMenu:"), show ? Menu.Handle : 0);
    }

    /// <summary>The user pressed it, its menu being empty.</summary>
    public void OnPressed()
    {
        if (_item != 0 && Menu.Count == 0) _pressed?.Invoke();
    }

    public void Dispose()
    {
        if (_item == 0) return;
        _platform.Dispatcher.VerifyAccess();
        using var pool = AutoreleasePool.Push();
        var bar = Msg.Send(ObjCRuntime.GetClass("NSStatusBar"), Sel.Get("systemStatusBar"));
        Msg.SendVoid(_item, Sel.Get("setMenu:"), 0);
        Msg.SendVoid(bar, Sel.Get("removeStatusItem:"), _item);
        Menu.ReleaseAll();
        _platform.ReleaseLater(_item);
        _item = 0;
        Button = 0;
        _platform.OnStatusItemDisposed(this);
    }
}
