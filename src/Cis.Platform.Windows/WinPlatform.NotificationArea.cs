using static Cis.Interop.Windows.Taskbar;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

public sealed partial class WinPlatform
{
    /// <summary>The message a notification icon of the app's sends the platform's hidden window (<see cref="WinStatusItem"/>).</summary>
    internal const uint StatusItemMessage = WM_APP + 4;

    private static readonly Lazy<uint> s_taskbarCreated = new(() => RegisterWindowMessageW("TaskbarCreated"));

    private readonly Dictionary<uint, WinStatusItem> _statusItems = [];
    private uint _lastStatusItemId;

    /// <summary>The message Explorer broadcasts once its taskbar exists, again when it starts again (it was restarted).</summary>
    internal static uint TaskbarCreatedMessage => s_taskbarCreated.Value;

    /// <inheritdoc/>
    /// <remarks>True: the taskbar's notification area (<see cref="WinStatusItem"/>).</remarks>
    public bool SupportsStatusItems => true;

    /// <inheritdoc/>
    /// <remarks>
    /// An icon in the taskbar's notification area (<see cref="WinStatusItem"/>), which is Explorer's and takes no drops:
    /// <c>dragged</c> is never called.
    /// </remarks>
    public IStatusItem CreateStatusItem(Action<StatusItemPress>? pressed, Func<DragEvent, DropEffects>? dragged = null)
    {
        Dispatcher.VerifyAccess();
        if (_stopping) throw new InvalidOperationException("The application is shutting down.");
        var item = new WinStatusItem(this, ++_lastStatusItemId, pressed);
        _statusItems.Add(item.Id, item);
        return item;
    }

    /// <summary>The status items, for the window tests.</summary>
    internal IReadOnlyCollection<WinStatusItem> StatusItems => _statusItems.Values;

    internal void OnStatusItemDisposed(WinStatusItem item) => _ = _statusItems.Remove(item.Id);

    /// <summary>
    /// Lets the notification area's messages reach the hidden window when the app runs elevated (Explorer runs at the
    /// user's integrity, below): its icons' clicks, and that the taskbar started again. A click a process of lower
    /// integrity forged does what the user's would: opens the item's menu, which only the user's input can choose from
    /// (that process can't send it any), or runs the app's press of an item without one.
    /// </summary>
    private unsafe void StartNotificationArea()
    {
        _ = ChangeWindowMessageFilterEx(_sink.Handle, StatusItemMessage, MSGFLT_ALLOW, null);
        if (TaskbarCreatedMessage != 0) _ = ChangeWindowMessageFilterEx(_sink.Handle, TaskbarCreatedMessage, MSGFLT_ALLOW, null);
    }

    private void StopNotificationArea()
    {
        foreach (var item in _statusItems.Values.ToArray()) item.Stop();
        _statusItems.Clear();
    }

    /// <summary>
    /// A notification icon's message (version 4): the event in the low word of <paramref name="lParam"/>, the icon's id in
    /// its high word, and where on the desktop in <paramref name="wParam"/> (x in its low word, y in its high, signed).
    /// </summary>
    private void OnStatusItemMessage(nuint wParam, nint lParam)
    {
        if (Failed || !_statusItems.TryGetValue((uint)((ulong)lParam >> 16) & 0xFFFF, out var item)) return;
        item.OnEvent((uint)lParam & 0xFFFF, (short)(wParam & 0xFFFF), (short)((wParam >> 16) & 0xFFFF));
    }

    /// <summary>Explorer started again (it was restarted): the app's icons are added to its notification area again.</summary>
    private void OnTaskbarCreated()
    {
        foreach (var item in _statusItems.Values.ToArray())
        {
            if (Failed) return;
            item.OnTaskbarCreated();
        }
    }

    /// <summary>The user's mode may have changed: the icons are drawn for the taskbar's.</summary>
    private void OnTaskbarThemeChanged()
    {
        foreach (var item in _statusItems.Values.ToArray()) item.OnTaskbarThemeChanged();
        foreach (var view in _views.ToArray()) view.OnTaskbarThemeChanged();
    }
}
