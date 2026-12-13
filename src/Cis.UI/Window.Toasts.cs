using Cis.Platform;

namespace Cis.UI;

/// <summary>Toasts (<see cref="Toast"/>): short notices at the window's foot, in a popup on the window itself.</summary>
/// <remarks>
/// The toasts shown are the children of one stack, the element of a popup with no anchor placed at the window's foot,
/// which covers only the toasts (a press between them reaches the content). The popup opens with the first toast and
/// closes with the last; the stack is kept for the next.
/// </remarks>
public partial class Window
{
    /// <summary>The most toasts shown at once; more wait their turn.</summary>
    public const int MaxShownToasts = 3;

    /// <summary>The space between the toasts and the window's foot.</summary>
    private const float ToastsAboveFoot = 16;

    private readonly List<Toast> _shownToasts = new();
    private readonly List<Toast> _waitingToasts = new();
    private ToastStack? _toastStack;
    private Popup? _toastPopup;

    /// <summary>The toasts on screen, the oldest first (the newest nearest the foot); not those waiting their turn.</summary>
    public IReadOnlyList<Toast> Toasts => _shownToasts;

    /// <summary>
    /// Shows <paramref name="toast"/> at the window's foot, under the toasts already there, or once there is room for
    /// it (see <see cref="Toast"/>).
    /// </summary>
    /// <returns>The toast, to close it early or follow it.</returns>
    /// <exception cref="InvalidOperationException">The window isn't open, or the toast was shown before.</exception>
    public Toast ShowToast(Toast toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        if (!IsOpen) throw new InvalidOperationException("The window isn't open, so it can't show a toast.");
        if (toast.Window is not null) throw new InvalidOperationException("A toast is shown once; make another to show it again.");
        toast.OnShown(this);
        if (_shownToasts.Count >= MaxShownToasts) _waitingToasts.Add(toast);
        else Present(toast);
        return toast;
    }

    /// <summary>Shows a toast saying <paramref name="message"/>, as <see cref="ShowToast(Toast)"/> does.</summary>
    public Toast ShowToast(string message, NoticeStyle style = NoticeStyle.Neutral) => ShowToast(new Toast(message) { Style = style });

    /// <summary>Puts <paramref name="toast"/> on screen, under the others, and has its message read out.</summary>
    private void Present(Toast toast)
    {
        // One disposed (with its popup's element, by someone else's hand) is made again.
        var stack = _toastStack is { IsDisposed: false } kept ? kept : _toastStack = new ToastStack();
        var view = new ToastView(toast, this);
        toast.IsShowing = true;
        _shownToasts.Add(toast);
        stack.Add(view);
        if (_toastPopup is not { IsOpen: true })
        {
            var popup = ShowPopupCore(stack, null, PopupPlacement.Below, takesFocus: false, lightDismiss: false, matchAnchorWidth: false,
                holdsAnchorFocus: false, PopupAlignment.Center, anchorRect: null, gap: ToastsAboveFoot, offset: 0, passesThrough: false,
                coversOnlyWhatIsHit: true);
            popup.Closed += reason => OnToastPopupClosed(popup, reason);
            _toastPopup = popup;
        }
        view.UpdateTimer();
        Announce(toast.Message, toast.Style == NoticeStyle.Error ? AnnouncementPriority.Assertive : AnnouncementPriority.Polite);
    }

    /// <summary>
    /// Closes <paramref name="toast"/>, shown or waiting, for <paramref name="reason"/>: takes it off screen, gives focus
    /// back where it came from if it was in it, shows the next waiting in its place, runs its action if that closed it,
    /// then tells it.
    /// </summary>
    internal void CloseToast(Toast toast, ToastCloseReason reason)
    {
        if (toast.Window != this || toast.IsClosed) return;
        if (_waitingToasts.Remove(toast))
        {
            toast.OnClosed(reason);
            return;
        }
        if (!_shownToasts.Remove(toast)) return;
        toast.IsShowing = false;
        var popup = _toastPopup;
        // Its card, unless someone else's hand disposed it (or the stack) already.
        if (ViewOf(toast) is { } view)
        {
            view.Retire();
            var before = popup?.FocusBefore;
            var focusReturns = before is not null && reason != ToastCloseReason.WindowClosed && _focused is { } focused && IsWithin(focused, view);
            var focusVisible = _focusVisible;
            _toastStack!.Remove(view);
            // Not now: this may be its own button's click.
            Dispatcher.Post(view.Dispose);
            if (focusReturns) ReturnFocus(before!, focusVisible);
        }
        if (reason != ToastCloseReason.WindowClosed)
        {
            while (_waitingToasts.Count > 0 && _shownToasts.Count < MaxShownToasts && IsOpen)
            {
                var next = _waitingToasts[0];
                _waitingToasts.RemoveAt(0);
                Present(next);
            }
        }
        if (_shownToasts.Count == 0 && popup is { IsOpen: true }) ClosePopup(popup, PopupCloseReason.Closed);
        if (reason == ToastCloseReason.ActionTaken) toast.Action?.Invoke();
        toast.OnClosed(reason);
    }

    /// <summary>The card showing <paramref name="toast"/>; null for none.</summary>
    private ToastView? ViewOf(Toast toast)
    {
        if (_toastStack is not { } stack) return null;
        for (var i = 0; i < stack.Count; i++)
        {
            if (stack[i].Toast == toast) return stack[i];
        }
        return null;
    }

    /// <summary>The user pressed <paramref name="toast"/>'s action button: it closes, then its action runs.</summary>
    internal void TakeToastAction(Toast toast) => CloseToast(toast, ToastCloseReason.ActionTaken);

    /// <summary>
    /// The toasts' popup closed: with the last toast, as it should; else with the window, or by someone else's hand, and
    /// every toast closes with it.
    /// </summary>
    private void OnToastPopupClosed(Popup popup, PopupCloseReason reason)
    {
        if (_toastPopup == popup) _toastPopup = null;
        var why = reason == PopupCloseReason.WindowClosed ? ToastCloseReason.WindowClosed : ToastCloseReason.Closed;
        while (_waitingToasts.Count > 0) CloseToast(_waitingToasts[^1], why);
        while (_shownToasts.Count > 0) CloseToast(_shownToasts[^1], why);
        if ((reason == PopupCloseReason.WindowClosed || _toastStack?.IsDisposed == true) && _toastStack is { } stack)
        {
            _toastStack = null;
            stack.Dispose();
        }
    }

    /// <summary>The window got or lost the keyboard: the toasts' time stops while it is in the background.</summary>
    private void UpdateToastTimers()
    {
        if (_toastStack is not { } stack) return;
        for (var i = 0; i < stack.Count; i++) stack[i].UpdateTimer();
    }
}
