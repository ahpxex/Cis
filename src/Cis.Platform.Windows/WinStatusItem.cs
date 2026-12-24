using Cis.Graphics;
using Cis.Interop.Windows;
using Microsoft.Win32;
using static Cis.Interop.Windows.NotifyIcon;
using static Cis.Interop.Windows.Taskbar;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// A status item as an icon in the taskbar's notification area (<c>Shell_NotifyIconW</c>, version 4): its icon, its
/// tooltip, and a click on it, which opens its menu while that has entries (<see cref="WinStatusMenu"/>) and otherwise
/// tells the app.
/// </summary>
/// <remarks>
/// <para>
/// The notification area shows icons, not words: the item's text goes in its tooltip, after the tooltip given
/// (<c>Due Today: 5</c>), or as it when none is given; an item with neither is the app's name. The icon is drawn as
/// a template, in the color of the taskbar's own icons (white on a dark taskbar, black on a light one, as the user's
/// Windows mode has it, again when that changes), scaled to the size of the notification area's icons for the system's
/// DPI; an item without one shows the app's executable's.
/// </para>
/// <para>
/// A left click, the keyboard's Space or Enter on the icon, and a right click or the menu key all press it: its menu
/// opens where the click was (or at the icon), or the app is told; a middle click is told too, and so is the second of a
/// double click, as it goes down: the shell's word of its release is dropped then. When Explorer starts again (it was restarted) the
/// icons are added again.
/// </para>
/// </remarks>
internal sealed unsafe class WinStatusItem : IStatusItem
{
    private readonly WinPlatform _platform;
    private readonly Action<StatusItemPress>? _pressed;
    private readonly WinShellMenu _menu;
    private string _text = "";
    private string _toolTip = "";
    private Bitmap? _icon;
    private float _iconScale = 1;
    private nint _hicon;
    private bool _ownsIcon;
    private bool _added;
    private bool _disposed;
    private bool? _lightTaskbar;
    private WinStatusMenu? _open;
    // The second click of a double click was told as it went down.
    private bool _doubleClicked;

    internal WinStatusItem(WinPlatform platform, uint id, Action<StatusItemPress>? pressed)
    {
        _platform = platform;
        Id = id;
        _pressed = pressed;
        _menu = new WinShellMenu(platform.Dispatcher, static () => { });
        Show();
    }

    /// <summary>The icon's id among the app's, with the platform's hidden window.</summary>
    internal uint Id { get; }

    /// <summary>Whether the shell took the icon (it is in the notification area), for the tests.</summary>
    internal bool IsShown => _added;

    /// <summary>The tooltip the icon was given last, for the tests.</summary>
    internal string ToolTipShown { get; private set; } = "";

    /// <summary>Whether the last the shell was told of the icon has it show the tooltip, for the tests.</summary>
    internal bool ShowsToolTip { get; private set; }

    /// <summary>How many times the icon was drawn, for the tests: once, then on each change of the icon or the taskbar's mode.</summary>
    internal int IconsDrawn { get; private set; }

    /// <summary>The menu open now, for the tests; null while none is.</summary>
    internal WinStatusMenu? OpenMenu => _open;

    public string Text
    {
        get => _text;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            value ??= "";
            if (value == _text) return;
            _text = value;
            Update(NIF_TIP);
        }
    }

    public Bitmap? Icon
    {
        get => _icon;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (ReferenceEquals(value, _icon)) return;
            _icon = value;
            DrawIcon();
            Update(NIF_ICON);
        }
    }

    public float IconScale
    {
        get => _iconScale;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            // The icon is scaled to the notification area's size whatever it was drawn at.
            _iconScale = value > 0 ? value : 1;
        }
    }

    public string ToolTip
    {
        get => _toolTip;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            value ??= "";
            if (value == _toolTip) return;
            _toolTip = value;
            Update(NIF_TIP);
        }
    }

    public INativeMenu Menu => _menu;

    public StatusItemMenuPress MenuOpensOn
    {
        get;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            field = value;
        }
    }

    public Rect? Bounds
    {
        get
        {
            _platform.Dispatcher.VerifyAccess();
            if (_disposed || !_added) return null;
            var icon = new NOTIFYICONIDENTIFIER { cbSize = (uint)sizeof(NOTIFYICONIDENTIFIER), hWnd = _platform.SinkHandle, uID = Id };
            RECT rect;
            if (Shell_NotifyIconGetRect(&icon, &rect) < 0) return null;
            var center = new POINT { X = (rect.Left + rect.Right) / 2, Y = (rect.Top + rect.Bottom) / 2 };
            return WinScreens.ToLogical(rect, WinScreens.ScaleOf(WinScreens.DpiOf(MonitorFromPoint(center, MONITOR_DEFAULTTONEAREST))));
        }
    }

    public bool TakesDrops => false;

    internal WinShellMenu Commands => _menu;

    /// <summary>The tooltip from the text and the tooltip given (see the remarks), at most the 127 characters the shell keeps.</summary>
    internal static string ToolTipOf(string toolTip, string text, string appName)
    {
        var tip = toolTip.Length == 0 ? text
            : text.Length == 0 || text == toolTip ? toolTip
            : $"{toolTip}: {text}";
        if (tip.Length == 0) tip = appName;
        return tip.Length <= 127 ? tip : string.Concat(tip.AsSpan(0, 126), "…");
    }

    /// <summary>The icon in the notification area, and its messages asked for in version 4.</summary>
    private void Show()
    {
        if (_hicon == 0) DrawIcon();
        var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        // One left by an Explorer that is gone already (it restarted) is replaced.
        var delete = Data(0);
        _ = Shell_NotifyIconW(NIM_DELETE, &delete);
        _added = Shell_NotifyIconW(NIM_ADD, &data) != 0;
        if (!_added) return;
        data.uVersion = NOTIFYICON_VERSION_4;
        _ = Shell_NotifyIconW(NIM_SETVERSION, &data);
    }

    private void Update(uint flags)
    {
        if (_disposed) return;
        if (!_added)
        {
            Show();
            return;
        }
        var data = Data(flags);
        _added = Shell_NotifyIconW(NIM_MODIFY, &data) != 0;
    }

    /// <summary>
    /// What the shell is told of the icon: <paramref name="flags"/> says which of it, and always that the tooltip shows,
    /// as a change that doesn't say so (a new icon alone) turns it off.
    /// </summary>
    private NOTIFYICONDATAW Data(uint flags)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = _platform.SinkHandle,
            uID = Id,
            uFlags = flags | NIF_SHOWTIP,
            uCallbackMessage = WinPlatform.StatusItemMessage,
            hIcon = _hicon,
        };
        ShowsToolTip = (data.uFlags & NIF_SHOWTIP) != 0;
        if ((flags & NIF_TIP) != 0)
        {
            ToolTipShown = ToolTipOf(_toolTip, _text, WinPlatform.Identity.Name);
            ToolTipShown.AsSpan().CopyTo(new Span<char>(data.szTip, 127));
        }
        return data;
    }

    /// <summary>Draws the icon for the notification area (see the remarks), replacing the one it had.</summary>
    private void DrawIcon()
    {
        var old = _hicon;
        var ownedOld = _ownsIcon;
        _lightTaskbar = TaskbarIsLight;
        var size = GetSystemMetricsForDpi(SM_CXSMICON, GetDpiForSystem());
        if (size <= 0) size = 16;
        if (_icon is { Width: > 0, Height: > 0 } icon)
        {
            _hicon = TemplateIcon(icon, size, _lightTaskbar.Value);
            _ownsIcon = _hicon != 0;
        }
        else
        {
            nint small = 0;
            if (Environment.ProcessPath is { } path) _ = ExtractIconExW(path, 0, null, &small, 1);
            _ownsIcon = small != 0;
            _hicon = small != 0 ? small : LoadIconW(0, IDI_APPLICATION);
        }
        IconsDrawn++;
        if (old != 0 && ownedOld) _ = DestroyIcon(old);
    }

    /// <summary>Whether the taskbar is light (the user's Windows mode, <c>SystemUsesLightTheme</c>); dark where the setting is missing, as Windows 10's was.</summary>
    internal static bool TaskbarIsLight
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int light && light != 0;
        }
    }

    /// <summary>
    /// <paramref name="template"/>'s coverage (its alpha) as an icon <paramref name="size"/> pixels square, in black for
    /// a light taskbar and white for a dark one, fitted and centered, shrunk by area averaging or grown bilinearly.
    /// </summary>
    internal static nint TemplateIcon(Bitmap template, int size, bool lightTaskbar)
    {
        var coverage = Coverage(template, size);
        var color = lightTaskbar ? 0u : 255u;
        var header = new Gdi32.BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(Gdi32.BITMAPINFOHEADER),
            biWidth = size,
            biHeight = -size,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = Gdi32.BI_RGB,
        };
        void* bits;
        var bitmap = Gdi32.CreateDIBSection(0, &header, Gdi32.DIB_RGB_COLORS, &bits, 0, 0);
        var maskBits = new byte[(size + 15) / 16 * 2 * size];
        nint mask;
        fixed (byte* zero = maskBits)
            mask = Gdi32.CreateBitmap(size, size, 1, 1, zero);
        try
        {
            if (bitmap == 0 || mask == 0) return 0;
            var pixels = new Span<uint>(bits, size * size);
            // Straight alpha, as the system reads an icon's pixels: the color wherever the template covers.
            for (var i = 0; i < pixels.Length; i++)
            {
                uint alpha = coverage[i];
                pixels[i] = alpha == 0 ? 0 : color | (color << 8) | (color << 16) | (alpha << 24);
            }
            var info = new ICONINFO { fIcon = 1, hbmMask = mask, hbmColor = bitmap };
            return CreateIconIndirect(&info);
        }
        finally
        {
            if (bitmap != 0) _ = Gdi32.DeleteObject(bitmap);
            if (mask != 0) _ = Gdi32.DeleteObject(mask);
        }
    }

    /// <summary><paramref name="template"/>'s alpha fitted into a <paramref name="size"/>-pixel square, centered (<see cref="BitmapScaler.FitAlpha"/>).</summary>
    internal static byte[] Coverage(Bitmap template, int size) => BitmapScaler.FitAlpha(template, size);

    /// <summary>
    /// The icon's message: a click, the keyboard choosing it, or its menu asked for, at (<paramref name="x"/>,
    /// <paramref name="y"/>) on the desktop in physical pixels.
    /// </summary>
    internal void OnEvent(uint kind, int x, int y)
    {
        if (_disposed) return;
        switch (kind)
        {
            case WM_LBUTTONDOWN:
                _doubleClicked = false;
                break;
            case WM_LBUTTONDBLCLK:
                _doubleClicked = true;
                Press(x, y, new StatusItemPress(PointerButtons.Primary, 2));
                break;
            case NIN_SELECT when _doubleClicked:
                break;
            case NIN_SELECT or NIN_KEYSELECT:
                Press(x, y, new StatusItemPress(PointerButtons.Primary));
                break;
            case WM_CONTEXTMENU:
                Press(x, y, new StatusItemPress(PointerButtons.Secondary));
                break;
            case WM_MBUTTONUP:
                // As the taskbar's own icons, whose menus a middle click doesn't open.
                if (_open is null && (MenuOpensOn == StatusItemMenuPress.Secondary || !WinStatusMenu.HasEntries(_menu))) _pressed?.Invoke(new StatusItemPress(PointerButtons.Middle));
                break;
        }
    }

    /// <summary>
    /// Presses the item at (<paramref name="x"/>, <paramref name="y"/>): opens its menu while it has entries and
    /// <paramref name="press"/> opens it (<see cref="MenuOpensOn"/>), else tells the app.
    /// </summary>
    internal void Press(int x, int y, StatusItemPress press)
    {
        if (_disposed || _open is not null) return;
        if ((MenuOpensOn == StatusItemMenuPress.Any || press.Button == PointerButtons.Secondary) && WinStatusMenu.Open(_menu, x, y, _platform.Dispatcher, Closed) is { } menu)
        {
            _open = menu;
            return;
        }
        _pressed?.Invoke(press);
    }

    private void Closed(WinShellMenuItem? chosen)
    {
        _open = null;
        if (!_disposed && !_platform.Failed) chosen?.Choose();
    }

    /// <summary>Explorer started again: the icon is added to its notification area.</summary>
    internal void OnTaskbarCreated()
    {
        if (_disposed) return;
        _added = false;
        // Drawn again too: the system's DPI may have changed with it.
        DrawIcon();
        Show();
    }

    /// <summary>The user's mode may have changed: the icon is drawn again if the taskbar's did.</summary>
    internal void OnTaskbarThemeChanged()
    {
        if (_disposed || _icon is null || TaskbarIsLight == _lightTaskbar) return;
        DrawIcon();
        Update(NIF_ICON);
    }

    public void Dispose() => Remove(waitForMenu: false);

    /// <summary>The platform stops: the item goes, and its menu if open, waited for (its thread is the process's until it closes).</summary>
    internal void Stop() => Remove(waitForMenu: true);

    private void Remove(bool waitForMenu)
    {
        if (_disposed) return;
        _platform.Dispatcher.VerifyAccess();
        _disposed = true;
        _open?.Close(waitForMenu);
        _open = null;
        var data = Data(0);
        _ = Shell_NotifyIconW(NIM_DELETE, &data);
        _added = false;
        if (_hicon != 0 && _ownsIcon) _ = DestroyIcon(_hicon);
        _hicon = 0;
        _platform.OnStatusItemDisposed(this);
    }
}
