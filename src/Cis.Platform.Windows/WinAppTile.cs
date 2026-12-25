using Cis.Interop.Windows;
using Cis.Threading;
using static Cis.Interop.Windows.Gdi32;
using static Cis.Interop.Windows.Taskbar;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// The app's taskbar button (<see cref="IAppTile"/>): its progress bar and overlay badge on the button of each of the
/// app's windows (<c>ITaskbarList3</c>, set once Explorer says the window's button exists and again when it makes it
/// anew), its commands as the button's jump list, and its attention as the button flashing.
/// </summary>
/// <remarks>
/// <para>
/// The badge is an overlay icon drawn for it: a red disc with the text in white, at the size of the taskbar's small
/// icons for the window's DPI, the text the screen reader's description. GDI draws the text, as the system draws a
/// Dock badge's on macOS.
/// </para>
/// <para>
/// A jump list's entries are shell links that start a program, not callbacks: each of the app's commands is a link to
/// the app's executable with <see cref="WinSystemRun.TileCommandSwitch"/> and the command's id, which the run Windows
/// starts hands to the running app (<see cref="WinPlatform.HandOverToRunningApp()"/>), whose platform chooses the
/// command if it is still there, shown and enabled. What the list shows is <see cref="ContentOf"/>; hidden and disabled
/// entries are left out, and checks aren't shown, as a jump list has neither. It is written a moment after the last
/// change of the commands (<see cref="WinJumpList"/>, off the UI thread), only by an app with an executable of its own
/// that may write to the shell (<see cref="WinSystemRun.RegisteringExecutable"/>), and deleted when the platform stops,
/// so a pinned button offers nothing of a run that ended; one left by a run that didn't stop as it should is deleted as
/// the next run starts. Several runs of an app share its list: the last to write it has its commands there, and one
/// stopping while another runs asks that one to write it again.
/// </para>
/// </remarks>
internal sealed unsafe class WinAppTile : IAppTile
{
    /// <summary>What a <see cref="WM_COPYDATA"/> carrying a jump list command's id says it is.</summary>
    internal const nuint TileCommandData = 0x43495354; // "CIST"

    private readonly WinPlatform _platform;
    private readonly WinShellMenu _menu;
    private readonly Dictionary<int, nint> _badgeIcons = [];
    private readonly List<Attention> _attention = [];
    private ITaskbarList3* _taskbar;
    private bool _taskbarFailed;
    private string? _badge;
    private double? _progress;
    private int _progressShown = -1;
    private DispatcherTimer? _listTimer;
    private WinJumpList? _jumpList;
    private Task _lastWrite = Task.CompletedTask;
    private bool _stopped;

    internal WinAppTile(WinPlatform platform)
    {
        _platform = platform;
        _menu = new WinShellMenu(platform.Dispatcher, QueueList);
    }

    /// <summary>How many times the taskbar was told the state of a window's button, for the tests: per window, once a button exists.</summary>
    internal int ButtonUpdates { get; private set; }

    /// <summary>The last failure of a call to the taskbar, for the tests and the log; null while none failed (the jump list's: <see cref="WinJumpList.LastFailure"/>).</summary>
    internal string? LastFailure { get; private set; }

    public string? Badge
    {
        get => _badge;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            var badge = string.IsNullOrEmpty(value) ? null : value;
            if (badge == _badge) return;
            _badge = badge;
            DestroyBadgeIcons();
            UpdateButtons();
        }
    }

    public double? Progress
    {
        get => _progress;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (value is { } v && double.IsNaN(v)) throw new ArgumentException("The progress is NaN.", nameof(value));
            var progress = value is { } p ? Math.Clamp(p, 0, 1) : (double?)null;
            if (progress == _progress) return;
            _progress = progress;
            // The taskbar told only when the bar would change: in ten-thousandths, finer than any button draws.
            if (ProgressUnits(progress) == _progressShown) return;
            UpdateButtons();
        }
    }

    public TileProgressState ProgressState
    {
        get;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (field == value) return;
            field = value;
            UpdateButtons();
        }
    }

    public INativeMenu Menu => _menu;

    internal WinShellMenu Commands => _menu;

    public IDisposable RequestAttention(AttentionRequest request)
    {
        _platform.Dispatcher.VerifyAccess();
        var hwnd = _platform.AttentionWindow();
        if (_platform.IsActive || hwnd == 0) return Attention.None;
        var info = new FLASHWINFO
        {
            cbSize = (uint)sizeof(FLASHWINFO),
            hwnd = hwnd,
            // Critical: until the app comes forward; informational: a few flashes, the button then lit until it does.
            dwFlags = request == AttentionRequest.Critical ? FLASHW_TRAY | FLASHW_TIMERNOFG : FLASHW_TRAY,
            uCount = request == AttentionRequest.Critical ? 0u : 3u,
        };
        _ = FlashWindowEx(&info);
        var attention = new Attention(this, hwnd);
        _attention.Add(attention);
        return attention;
    }

    /// <summary>The app came forward: each request for attention ends.</summary>
    internal void OnAppActivated()
    {
        foreach (var attention in _attention.ToArray()) attention.Dispose();
    }

    /// <summary>The window <paramref name="hwnd"/>'s taskbar button exists (anew): it shows the app's progress and badge.</summary>
    internal void OnButtonCreated(nint hwnd) => UpdateButton(hwnd);

    /// <summary>Gives the window <paramref name="hwnd"/> its taskbar button back, or takes it away (<see cref="IPlatformView.TrySetListed"/>).</summary>
    internal void ShowButton(nint hwnd, bool shown)
    {
        if (_stopped) return;
        var taskbar = Taskbar();
        if (taskbar is null) return;
        if (shown) Check(taskbar->AddTab(hwnd), "ITaskbarList::AddTab");
        else Check(taskbar->DeleteTab(hwnd), "ITaskbarList::DeleteTab");
    }

    private void UpdateButtons()
    {
        foreach (var hwnd in _platform.TaskbarButtons.ToArray()) UpdateButton(hwnd);
    }

    private void UpdateButton(nint hwnd)
    {
        if (_stopped) return;
        var taskbar = Taskbar();
        if (taskbar is null) return;
        ButtonUpdates++;
        _progressShown = ProgressUnits(_progress);
        if (ProgressState == TileProgressState.Indeterminate)
        {
            Check(taskbar->SetProgressState(hwnd, TBPF_INDETERMINATE), "ITaskbarList3::SetProgressState");
        }
        else if (_progressShown >= 0)
        {
            Check(taskbar->SetProgressState(hwnd, ProgressState switch
            {
                TileProgressState.Paused => TBPF_PAUSED,
                TileProgressState.Error => TBPF_ERROR,
                _ => TBPF_NORMAL,
            }), "ITaskbarList3::SetProgressState");
            Check(taskbar->SetProgressValue(hwnd, (ulong)_progressShown, 10000), "ITaskbarList3::SetProgressValue");
        }
        else
        {
            Check(taskbar->SetProgressState(hwnd, TBPF_NOPROGRESS), "ITaskbarList3::SetProgressState");
        }
        var icon = _badge is null ? 0 : BadgeIcon(GetSystemMetricsForDpi(SM_CXSMICON, GetDpiForWindow(hwnd)));
        fixed (char* description = _badge)
            Check(taskbar->SetOverlayIcon(hwnd, icon, description), "ITaskbarList3::SetOverlayIcon");
    }

    /// <summary>
    /// Gives the taskbar the thumbnail buttons of the window <paramref name="hwnd"/> (<see cref="WinView"/>'s), added the
    /// first time and changed after; whether it took them.
    /// </summary>
    internal bool SetThumbnailButtons(nint hwnd, THUMBBUTTON* buttons, int count, bool add)
    {
        if (_stopped) return false;
        var taskbar = Taskbar();
        if (taskbar is null) return false;
        var hr = add ? taskbar->ThumbBarAddButtons(hwnd, (uint)count, buttons) : taskbar->ThumbBarUpdateButtons(hwnd, (uint)count, buttons);
        Check(hr, add ? "ITaskbarList3::ThumbBarAddButtons" : "ITaskbarList3::ThumbBarUpdateButtons");
        return hr >= 0;
    }

    /// <summary>The progress in ten-thousandths, as the taskbar is given it; -1 for none.</summary>
    private static int ProgressUnits(double? progress) => progress is { } p ? (int)Math.Round(p * 10000) : -1;

    private ITaskbarList3* Taskbar()
    {
        if (_taskbar is not null || _taskbarFailed) return _taskbar;
        ITaskbarList3* taskbar = null;
        var clsid = CLSID_TaskbarList;
        var iid = ITaskbarList3.IID;
        var hr = Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&taskbar);
        if (hr >= 0) hr = taskbar->HrInit();
        if (hr < 0)
        {
            Com.Release(ref taskbar);
            _taskbarFailed = true;
            Check(hr, "the taskbar (ITaskbarList3)");
            return null;
        }
        _taskbar = taskbar;
        return taskbar;
    }

    private void Check(int hr, string call)
    {
        if (hr < 0) LastFailure = Com.Failure(hr, call).Message;
    }

    /// <summary>The badge's icon, <paramref name="size"/> pixels square, drawn once per size.</summary>
    private nint BadgeIcon(int size)
    {
        if (size <= 0) size = 16;
        if (_badgeIcons.TryGetValue(size, out var icon)) return icon;
        icon = DrawBadge(_badge!, size);
        _badgeIcons[size] = icon;
        return icon;
    }

    private void DestroyBadgeIcons()
    {
        foreach (var icon in _badgeIcons.Values)
        {
            if (icon != 0) _ = DestroyIcon(icon);
        }
        _badgeIcons.Clear();
    }

    /// <summary>
    /// A red disc of <paramref name="size"/> pixels with <paramref name="text"/> in white on it, as an icon with alpha:
    /// the disc's edge and the text anti-aliased (the text's coverage drawn by GDI in white on black, read from a channel),
    /// the text's font made smaller until it fits inside the disc.
    /// </summary>
    internal static nint DrawBadge(string text, int size)
    {
        var header = new BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(BITMAPINFOHEADER),
            biWidth = size,
            biHeight = -size,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = BI_RGB,
        };
        void* textBits;
        var textBitmap = CreateDIBSection(0, &header, DIB_RGB_COLORS, &textBits, 0, 0);
        void* colorBits;
        var color = CreateDIBSection(0, &header, DIB_RGB_COLORS, &colorBits, 0, 0);
        // All zero: the color bitmap's alpha says what shows (a mask's rows are padded to 16 bits).
        var maskBits = new byte[((size + 15) / 16 * 2) * size];
        nint mask;
        fixed (byte* bits = maskBits)
            mask = CreateBitmap(size, size, 1, 1, bits);
        var dc = CreateCompatibleDC(0);
        try
        {
            if (textBitmap == 0 || color == 0 || mask == 0 || dc == 0) return 0;
            var old = SelectObject(dc, textBitmap);
            _ = SetBkMode(dc, TRANSPARENT);
            _ = SetTextColor(dc, 0x00FFFFFF);
            var inner = size * 0.78;
            for (var height = (int)Math.Round(size * 0.72); height >= 6; height--)
            {
                var font = CreateFontW(-height, 0, 0, 0, FW_BOLD, 0, 0, 0, 1, 0, 0, ANTIALIASED_QUALITY, 0, "Segoe UI");
                var oldFont = SelectObject(dc, font);
                Gdi32.Size extent;
                _ = GetTextExtentPoint32W(dc, text, text.Length, &extent);
                if (extent.cx <= inner || height == 6)
                {
                    _ = TextOutW(dc, (size - extent.cx) / 2, (size - extent.cy) / 2, text, text.Length);
                    _ = SelectObject(dc, oldFont);
                    _ = DeleteObject(font);
                    break;
                }
                _ = SelectObject(dc, oldFont);
                _ = DeleteObject(font);
            }
            _ = SelectObject(dc, old);
            Compose(new Span<uint>(textBits, size * size), new Span<uint>(colorBits, size * size), size);
            var info = new ICONINFO { fIcon = 1, hbmMask = mask, hbmColor = color };
            return CreateIconIndirect(&info);
        }
        finally
        {
            if (dc != 0) _ = DeleteDC(dc);
            if (textBitmap != 0) _ = DeleteObject(textBitmap);
            if (color != 0) _ = DeleteObject(color);
            if (mask != 0) _ = DeleteObject(mask);
        }
    }

    /// <summary>The badge's pixels (premultiplied BGRA) from the text's coverage: the disc in red, the text over it in white.</summary>
    internal static void Compose(ReadOnlySpan<uint> text, Span<uint> pixels, int size)
    {
        const double Red = 0xE8 / 255.0, Green = 0x11 / 255.0, Blue = 0x23 / 255.0;
        var center = size / 2.0;
        var radius = size / 2.0;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                // The disc's coverage of the pixel, from its center's distance to the edge.
                var dx = x + 0.5 - center;
                var dy = y + 0.5 - center;
                var disc = Math.Clamp(radius - Math.Sqrt((dx * dx) + (dy * dy)) + 0.5, 0, 1);
                var glyph = (text[(y * size) + x] & 0xFF) / 255.0 * disc;
                var r = (Red * (1 - glyph)) + glyph;
                var g = (Green * (1 - glyph)) + glyph;
                var b = (Blue * (1 - glyph)) + glyph;
                // Straight alpha, as the system reads an icon's pixels.
                pixels[(y * size) + x] = disc <= 0 ? 0 : Pixel(b, g, r, disc);
            }
        }
    }

    private static uint Pixel(double b, double g, double r, double a) =>
        (uint)Math.Round(b * 255) | ((uint)Math.Round(g * 255) << 8) | ((uint)Math.Round(r * 255) << 16) | ((uint)Math.Round(a * 255) << 24);

    /// <summary>How long after the last change of the commands the jump list is written: once, after a burst (a title typed).</summary>
    private static readonly TimeSpan s_listDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>The jump list's writer, made with the first list to write or the stale one to delete.</summary>
    internal WinJumpList? JumpList => _jumpList;

    private void QueueList()
    {
        if (_stopped) return;
        _listTimer ??= _platform.Dispatcher.CreateTimer(WriteQueuedList);
        _listTimer.Start(s_listDelay);
    }

    private void WriteQueuedList()
    {
        if (!_stopped && WinSystemRun.RegisteringExecutable() is { } executable) _lastWrite = WriteList(executable, WinPlatform.AppId);
    }

    /// <summary>
    /// Writes the jump list of the app <paramref name="appId"/> names (null: the process's own) from the commands, its
    /// entries starting <paramref name="executable"/>; deletes it when there are none. The list shows the Recent category
    /// when <paramref name="recent"/> says so, or (null) when the app's documents are filed as recent. The window tests
    /// write one under an id of their own, with the category, which the tests' run (the dotnet host) never files.
    /// </summary>
    internal Task WriteList(string executable, string? appId, bool deleteAny = false, bool? recent = null)
    {
        _jumpList ??= new WinJumpList();
        var content = ContentOf(_menu) with { Recent = recent ?? _platform.RecentDocuments is not null };
        return _jumpList.Write(content, executable, appId, deleteAny);
    }

    /// <summary>The list queued written now; completes once what was asked of the writer is done (for the tests).</summary>
    internal Task FlushList()
    {
        if (_listTimer is { IsScheduled: true } timer)
        {
            timer.Stop();
            WriteQueuedList();
        }
        return _lastWrite;
    }

    /// <summary>
    /// Another run of the app that wrote the jump list stopped: the list is written again from this run's commands
    /// (deleted if it has none), so the button doesn't offer those of a run that ended.
    /// </summary>
    internal void RewriteList()
    {
        if (_stopped || WinSystemRun.RegisteringExecutable() is not { } executable) return;
        _listTimer?.Stop();
        _lastWrite = WriteList(executable, WinPlatform.AppId, deleteAny: true);
    }

    /// <summary>
    /// As the platform starts: deletes the list a run of the app that ended without deleting it left (it failed, it was
    /// killed), unless another run of it is running, whose list it may be.
    /// </summary>
    internal void DeleteStaleList()
    {
        if (WinSystemRun.RegisteringExecutable() is not { } executable || WinPlatform.OtherRuns(executable).Count > 0) return;
        _jumpList ??= new WinJumpList();
        _lastWrite = _jumpList.DeleteAny(WinPlatform.AppId);
    }

    /// <summary>
    /// What the jump list shows of <paramref name="menu"/>: its commands, shown and enabled, as the tasks (with its
    /// separators between them), and each submenu, shown and enabled, as a category of its commands, deeper submenus'
    /// flattened into it.
    /// </summary>
    internal static JumpListContent ContentOf(WinShellMenu menu)
    {
        var tasks = new List<JumpListEntry?>();
        var categories = new List<JumpListCategory>();
        foreach (var item in menu.Items)
        {
            if (!item.IsVisible || !item.IsEnabled) continue;
            switch (item.Kind)
            {
                case NativeMenuItemKind.Command:
                    tasks.Add(new JumpListEntry(item.Text, item.Id, item.ToolTip));
                    break;
                case NativeMenuItemKind.Separator when tasks.Count > 0 && tasks[^1] is not null:
                    tasks.Add(null);
                    break;
                case NativeMenuItemKind.Submenu:
                    var entries = new List<JumpListEntry>();
                    Collect((WinShellMenu)item.Submenu!, entries);
                    if (entries.Count > 0) categories.Add(new JumpListCategory(item.Text, entries));
                    break;
            }
        }
        if (tasks.Count > 0 && tasks[^1] is null) tasks.RemoveAt(tasks.Count - 1);
        return new JumpListContent(tasks, categories);
    }

    private static void Collect(WinShellMenu menu, List<JumpListEntry> entries)
    {
        foreach (var item in menu.Items)
        {
            if (!item.IsVisible || !item.IsEnabled) continue;
            if (item.Kind == NativeMenuItemKind.Command) entries.Add(new JumpListEntry(item.Text, item.Id, item.ToolTip));
            else if (item.Submenu is WinShellMenu submenu) Collect(submenu, entries);
        }
    }

    /// <summary>
    /// The platform stops: the buttons show nothing of the app, requests for attention end, and the jump list goes,
    /// unless another run of the app is running: that one is asked to write it again from its own commands.
    /// </summary>
    internal void Stop()
    {
        if (_stopped) return;
        OnAppActivated();
        _badge = null;
        _progress = null;
        UpdateButtons();
        _stopped = true;
        _listTimer?.Dispose();
        _listTimer = null;
        IReadOnlyList<nint> others = [];
        if (_jumpList is { } jumpList)
        {
            // Its executable is the app's own, as a list the app writes for itself starts it (not the dotnet host).
            var executable = WinSystemRun.ThisExecutable();
            others = executable is not null ? WinPlatform.OtherRuns(executable) : [];
            var wrote = jumpList.IsWritten || _lastWrite is { IsCompleted: false };
            if (others.Count == 0) _ = jumpList.Delete();
            jumpList.Dispose();
            if (!wrote) others = [];
        }
        WinPlatform.AskToRewriteList(others);
        DestroyBadgeIcons();
        Com.Release(ref _taskbar);
    }

    /// <summary>A request for attention: the window's button flashing until disposed or the app comes forward.</summary>
    private sealed class Attention(WinAppTile? tile, nint hwnd) : IDisposable
    {
        public static readonly IDisposable None = new Attention(null, 0);

        private bool _disposed;

        public void Dispose()
        {
            if (_disposed || tile is null) return;
            _disposed = true;
            tile._attention.Remove(this);
            var info = new FLASHWINFO { cbSize = (uint)sizeof(FLASHWINFO), hwnd = hwnd, dwFlags = FLASHW_STOP };
            if (IsWindow(hwnd) != 0) _ = FlashWindowEx(&info);
        }
    }
}
