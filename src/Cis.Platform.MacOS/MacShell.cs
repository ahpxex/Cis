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

    public TileProgressState ProgressState
    {
        get => _progressState;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (_progressState == value) return;
            _progressState = value;
            _drawnPixels = -1;
            ShowProgress();
        }
    }

    private TileProgressState _progressState;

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
        if (_progress is null && _progressState != TileProgressState.Indeterminate) return;
        // The bar is as wide as it was, the icon under it isn't.
        _drawnPixels = -1;
        ShowProgress();
    }

    /// <summary>
    /// Shows the progress as the tile's content: the app's icon as the Dock draws it, with a rounded bar over its foot,
    /// dark under the part to go and white over the part done (yellow while paused, red on an error), or three short
    /// pieces along it for a task nobody knows the end of; none puts the icon back. The picture is drawn again only
    /// when the filled part's width changes by a pixel of the main screen, so progress told at every piece of a download
    /// draws the Dock icon as often as it looks different.
    /// </summary>
    private void ShowProgress()
    {
        using var pool = AutoreleasePool.Push();
        var tile = DockTile;
        var indeterminate = _progressState == TileProgressState.Indeterminate;
        if (_progress is null && !indeterminate)
        {
            if (_progressView == 0) return;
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
        var full = track.Width - (2 * inset);
        var inner = new CGRect(track.X + inset, track.Y + inset, indeterminate ? full : full * _progress!.Value, height - (2 * inset));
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
            Fill(track, height / 2, Gray(0, 0.6));
            if (indeterminate)
            {
                var piece = full / 5;
                for (var i = 0; i < 3; i++) Fill(new CGRect(inner.X + (2 * i * piece), inner.Y, piece, inner.Height), inner.Height / 2, Gray(1, 1));
            }
            else if (inner.Width > 0)
            {
                Fill(inner, inner.Height / 2, _progressState switch
                {
                    TileProgressState.Paused => Msg.Send(ObjCRuntime.GetClass("NSColor"), Sel.Get("systemYellowColor")),
                    TileProgressState.Error => Msg.Send(ObjCRuntime.GetClass("NSColor"), Sel.Get("systemRedColor")),
                    _ => Gray(1, 1),
                });
            }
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

    private static nint Gray(double white, double alpha) =>
        ((delegate* unmanaged<nint, nint, double, double, nint>)Msg.Handle)(ObjCRuntime.GetClass("NSColor"), Sel.Get("colorWithWhite:alpha:"), white, alpha);

    /// <summary>Fills a rounded rectangle in the image being drawn, in <paramref name="color"/> (an <c>NSColor</c>).</summary>
    private static void Fill(CGRect rect, double radius, nint color)
    {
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
/// <remarks>
/// Over the button lies a view of the item's own (<see cref="CocoaClasses.StatusView"/>), as the button tells its action
/// neither which mouse button pressed nor of a double click, and takes no drags: it takes the mouse while the app is told
/// of presses, and leaves it to the button, whose menus then open as every other's do, while any press opens the menu.
/// VoiceOver presses the button itself.
/// </remarks>
internal sealed class MacStatusItem : IStatusItem
{
    // NSVariableStatusItemLength.
    private const double VariableLength = -1;

    private readonly MacPlatform _platform;
    private readonly Action<StatusItemPress>? _pressed;
    private readonly MacDropTarget? _dropTarget;
    private nint _view;
    private nint _item;
    private string _text = "";
    private string _toolTip = "";
    private Bitmap? _icon;
    private float _iconScale = 1;
    private bool _menuShown;

    public MacStatusItem(MacPlatform platform, Action<StatusItemPress>? pressed, Func<DragEvent, DropEffects>? dragged)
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
        _view = CocoaClasses.StatusView.CreateInstance(this);
        Msg.SendVoid(_view, Sel.Get("setFrame:"), Msg.SendRect(Button, Sel.Get("bounds")));
        // NSViewWidthSizable | NSViewHeightSizable: the button's size follows what it shows.
        Msg.SendVoid(_view, Sel.Get("setAutoresizingMask:"), 2 | 16);
        Msg.SendVoid(Button, Sel.Get("addSubview:"), _view);
        if (dragged is not null)
        {
            _dropTarget = new MacDropTarget(platform, _view, dragged);
            Msg.SendVoid(_view, Sel.Get("registerForDraggedTypes:"), MacDragging.DraggedTypes(platform.DataTypes));
        }
        Menu = new MacMenu(platform, MacMenu.NewNSMenu(""), owned: true, changed: OnMenuChanged);
    }

    /// <summary>The item's own view over its button (+1 reference), until the item is disposed; for the tests.</summary>
    internal nint View => _view;

    /// <summary>The <c>NSStatusItem</c> (+1 reference), until the item is disposed.</summary>
    public nint Handle => _item;

    internal bool Failed => _platform.Failed;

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
            Msg.SendVoid(_view, Sel.Get("setToolTip:"), value.Length == 0 ? 0 : NSString.Create(value));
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

    public StatusItemMenuPress MenuOpensOn
    {
        get;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            field = value;
            OnMenuChanged();
        }
    }

    public Rect? Bounds
    {
        get
        {
            _platform.Dispatcher.VerifyAccess();
            if (_item == 0) return null;
            using var pool = AutoreleasePool.Push();
            var window = Msg.Send(Button, Sel.Get("window"));
            if (window == 0) return null;
            var inWindow = Msg.SendRect(Button, Sel.Get("convertRect:toView:"), Msg.SendRect(Button, Sel.Get("bounds")), 0);
            var bounds = MacPlatform.OnDesktop(Msg.SendRect(window, Sel.Get("convertRectToScreen:"), inWindow));
            // Off every screen until the system has put it in the bar, and where it (or an app that tidies the bar) keeps
            // the items there is no room for.
            return bounds is { } at && _platform.Screens.Any(screen => screen.Bounds.Contains(new Point(at.X + at.Width / 2, at.Y + at.Height / 2))) ? at : null;
        }
    }

    public bool TakesDrops => true;

    internal MacDropTarget? DropTarget => _item == 0 ? null : _dropTarget;

    /// <summary>The menu gained its first entry or lost its last, or opens on other presses: a press opens it, or tells the app.</summary>
    private void OnMenuChanged()
    {
        var show = Menu.Count > 0 && MenuOpensOn == StatusItemMenuPress.Any;
        if (show == _menuShown || _item == 0) return;
        _menuShown = show;
        Msg.SendVoid(_item, Sel.Get("setMenu:"), show ? Menu.Handle : 0);
    }

    /// <summary>Whether the item's view takes the mouse, for the app to be told of presses, rather than the button to open the menu.</summary>
    internal bool TakesMouse => _item != 0 && !_menuShown;

    /// <summary>The button's action: assistive technology pressed it (the item's view has the mouse), its menu not opening for it.</summary>
    public void OnPressed()
    {
        if (TakesMouse) _pressed?.Invoke(new StatusItemPress(PointerButtons.Primary));
    }

    /// <summary>
    /// A mouse button went down over the item's view (<paramref name="down"/>) or up again: it shows as pressed while down,
    /// and a release over it is a press; the secondary button opens the menu, if there is one, as it goes down.
    /// </summary>
    internal void OnMouse(nint e, PointerButtons button, bool down)
    {
        if (!TakesMouse) return;
        // A Control-click is a secondary click, as it is anywhere on a Mac.
        if (button == PointerButtons.Primary && (down ? (Msg.Send(e, Sel.Get("modifierFlags")) & NS.ModifierControl) != 0 : _controlClick))
        {
            button = PointerButtons.Secondary;
        }
        if (down)
        {
            _controlClick = button == PointerButtons.Secondary;
            if (button == PointerButtons.Secondary && Menu.Count > 0)
            {
                OpenMenu();
                return;
            }
            Msg.SendVoid(Button, Sel.Get("highlight:"), true);
            return;
        }
        var menuOpened = button == PointerButtons.Secondary && Menu.Count > 0;
        if (menuOpened) return;
        Msg.SendVoid(Button, Sel.Get("highlight:"), false);
        var at = EventTranslation.Position(e, _view);
        var bounds = Msg.SendRect(_view, Sel.Get("bounds"));
        if (at.X < 0 || at.Y < 0 || at.X >= bounds.Width || at.Y >= bounds.Height) return;
        var clicks = (int)Msg.Send(e, Sel.Get("clickCount"));
        // A third quick click starts over, as the first of another double click.
        _pressed?.Invoke(new StatusItemPress(button, clicks > 0 && clicks % 2 == 0 ? 2 : 1));
    }

    private bool _controlClick;

    /// <summary>Opens the menu under the item, as AppKit does for a press of one that has it, and returns once it closed.</summary>
    private void OpenMenu()
    {
        var item = _item;
        Msg.SendVoid(item, Sel.Get("setMenu:"), Menu.Handle);
        Msg.SendVoid(Button, Sel.Get("performClick:"), 0);
        // What was chosen may have removed the item.
        if (_item == item) Msg.SendVoid(item, Sel.Get("setMenu:"), _menuShown ? Menu.Handle : 0);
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
        CocoaClasses.StatusView.ClearPeer(_view);
        Msg.SendVoid(_view, Sel.Get("removeFromSuperview"));
        _platform.ReleaseLater(_view);
        _view = 0;
        _platform.ReleaseLater(_item);
        _item = 0;
        Button = 0;
        _platform.OnStatusItemDisposed(this);
    }
}
