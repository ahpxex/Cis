using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// The view's accessibility: the window answers UI Automation's <c>WM_GETOBJECT</c> with the root of the handler's
/// tree, made by the <see cref="UiaBridge"/>.
/// </summary>
/// <remarks>
/// The bridge exists from the first such question on: until a client asks, the handler's notices are dropped and
/// nothing is made, so a window no screen reader or automation tool reads pays nothing. Other object ids (MSAA's
/// client and window objects) are left to <c>DefWindowProc</c>, which answers them from UI Automation's root through
/// its MSAA proxy.
/// </remarks>
internal sealed unsafe partial class WinView
{
    private UiaBridge? _accessibility;

    /// <summary>The bridge, made on UI Automation's first question; null before it.</summary>
    internal UiaBridge? AccessibilityBridge => _accessibility;

    /// <summary>The handler's tree, or null.</summary>
    internal IAccessibilityTree? AccessibilityTree => _handler.Accessibility;

    /// <summary>Whether the view's providers answer: the view open and the app not failed.</summary>
    internal bool IsAccessible => !_closed && !_platform.Failed;

    /// <summary>Whether the window has Windows' keyboard focus.</summary>
    internal bool HasKeyboard => _keyboard;

    /// <summary>The view's content in its own logical coordinates.</summary>
    internal Rect ContentRect
    {
        get
        {
            RECT client;
            _ = GetClientRect(Handle, &client);
            var scale = Scale;
            return new Rect(0, 0, client.Width / scale, client.Height / scale);
        }
    }

    /// <summary>A rectangle in the view's logical coordinates on the screen, in physical pixels, as UI Automation reads bounds.</summary>
    internal UIAutomation.UiaRect ToScreen(Rect rect)
    {
        var origin = new POINT();
        _ = ClientToScreen(Handle, &origin);
        var scale = Scale;
        return new UIAutomation.UiaRect
        {
            Left = origin.X + (rect.X * (double)scale),
            Top = origin.Y + (rect.Y * (double)scale),
            Width = rect.Width * (double)scale,
            Height = rect.Height * (double)scale,
        };
    }

    /// <summary>A point on the screen, in physical pixels, in the view's logical coordinates.</summary>
    internal Point FromScreen(double x, double y)
    {
        var origin = new POINT();
        _ = ClientToScreen(Handle, &origin);
        var scale = Scale;
        return new Point((float)((x - origin.X) / scale), (float)((y - origin.Y) / scale));
    }

    public void NotifyAccessibilityChanged(IAccessibilityNode? node, AccessibilityChanges changes)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        _accessibility?.Notify(node, changes);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A notification event of the window's root (<c>UiaRaiseNotificationEvent</c>), which Narrator and NVDA read out:
    /// an assertive one interrupting what they read, a polite one after it. Dropped until a client asked for the
    /// window's root, as the tree's notices are, and where Windows has no notifications (before Windows 10 1709).
    /// </remarks>
    public void Announce(string message, AnnouncementPriority priority)
    {
        ArgumentNullException.ThrowIfNull(message);
        ObjectDisposedException.ThrowIf(_closed, this);
        if (message.Length == 0) return;
        _accessibility?.Announce(message, priority);
    }

    /// <summary>Handles UI Automation's messages: the root asked for, and calls carried over from its threads.</summary>
    private bool HandleAccessibility(uint message, nuint wParam, nint lParam, out nint result)
    {
        result = 0;
        switch (message)
        {
            // The object id is a 32-bit value, which a 64-bit lParam carries sign-extended or not.
            case WM_GETOBJECT when (int)lParam == UIAutomation.UiaRootObjectId:
                if (_closed || _platform.Failed) return false;
                _accessibility ??= new UiaBridge(this, _platform.Dispatcher);
                result = _accessibility.ReturnRoot(Handle, wParam, lParam);
                return true;
            case UiaBridge.HopMessage:
                _accessibility?.RunHop(wParam);
                return true;
            default:
                return false;
        }
    }

    /// <summary>The window is being destroyed: every provider answers that it is gone, and UI Automation lets go of the root.</summary>
    private void EndAccessibility()
    {
        _accessibility?.Close();
        _accessibility = null;
    }
}
