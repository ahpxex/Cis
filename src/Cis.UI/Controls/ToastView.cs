using Cis.Graphics;
using Cis.Platform;
using Cis.Threading;

namespace Cis.UI;

/// <summary>
/// How a window shows a <see cref="Toast"/>: a card on the theme's surface, edged in its border color and casting the
/// popover's shadow, holding the icon for its style, its message, its action button and a button that dismisses it. It
/// keeps the toast's time, stopped while the user is on it.
/// </summary>
internal sealed class ToastView : Flex
{
    /// <summary>The widest a toast is.</summary>
    public const float WidestToast = 420;

    /// <summary>The narrowest a toast is, room allowing, so a word or two doesn't make a sliver.</summary>
    public const float NarrowestToast = 240;

    private readonly Window _window;
    private readonly DispatcherTimer _timer;
    private readonly Button _dismiss;
    private readonly Button? _action;
    private bool _pointerOn;

    public ToastView(Toast toast, Window window)
    {
        Toast = toast;
        _window = window;
        Orientation = Orientation.Horizontal;
        AlignItems = Alignment.Center;
        Spacing = 10;
        AccessibilityLabel = toast.Message;
        if (StyleIcon(toast.Style) is { } icon) Add(new Tinted(toast.Style) { new Icon { Source = icon, Size = 16 } });
        // The card is named by it: read once, as the group's name.
        var message = new Label(toast.Message) { Wrapping = TextWrapping.Wrap, MaxLines = 3, IsAccessibilityHidden = true };
        Add(message);
        SetGrow(message, 1);
        SetShrink(message, 1);
        if (toast.HasAction)
        {
            _action = new ActionButton(toast.ActionText!) { Style = ButtonStyle.Borderless, FocusOnPress = false, Padding = new Thickness(8, 4) };
            _action.Click += () => _window.TakeToastAction(Toast);
            Watch(_action);
            Add(_action);
            // The message wraps for want of room, not what can be done about it.
            SetShrink(_action, 0);
        }
        _dismiss = new Button(new Secondary { new Icon { Source = Icons.Close, Size = 10 } })
        {
            Style = ButtonStyle.Plain,
            FocusOnPress = false,
            Padding = new Thickness(5),
            CornerRadius = new CornerRadius(10),
            AccessibilityLabel = "Dismiss",
        };
        _dismiss.Click += () => _window.CloseToast(Toast, ToastCloseReason.Dismissed);
        Watch(_dismiss);
        Add(_dismiss);
        PointerEnter += () =>
        {
            _pointerOn = true;
            UpdateTimer();
        };
        PointerLeave += () =>
        {
            _pointerOn = false;
            UpdateTimer();
        };
        _timer = window.Dispatcher.CreateTimer(TimedOut);
    }

    /// <summary>The toast it shows.</summary>
    public Toast Toast { get; }

    /// <summary>Whether its time is running: shown, and nothing holds it.</summary>
    public bool IsTiming => _timer.IsScheduled;

    private static VectorIcon? StyleIcon(NoticeStyle style) => style switch
    {
        NoticeStyle.Success => Icons.Check,
        NoticeStyle.Warning => Icons.Warning,
        NoticeStyle.Error => Icons.Error,
        _ => null,
    };

    private void Watch(Button button)
    {
        button.GotFocus += UpdateTimer;
        button.LostFocus += UpdateTimer;
    }

    /// <summary>Whether focus is on something in it.</summary>
    private bool HasFocusWithin
    {
        get
        {
            for (var each = _window.FocusedElement; each is not null; each = each.Parent)
            {
                if (each == this) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Starts its time over if nothing holds it any more, or stops it while something does: the pointer on it, focus in
    /// it, the window in the background; for one with an action, assistive technology reading the window.
    /// </summary>
    public void UpdateTimer()
    {
        if (IsDisposed || !Toast.IsShowing) return;
        var duration = Toast.ShownFor;
        var held = duration == Timeout.InfiniteTimeSpan || _pointerOn || HasFocusWithin || !_window.HasFocus
            || (Toast.HasAction && _window.IsAccessibilityActive);
        if (held) _timer.Stop();
        else if (!_timer.IsScheduled) _timer.Start(duration);
    }

    private void TimedOut()
    {
        // Assistive technology may have started reading since it started: one with an action stays for it.
        if (Toast.HasAction && _window.IsAccessibilityActive) return;
        _window.CloseToast(Toast, ToastCloseReason.TimedOut);
    }

    /// <summary>It has left the stack: its time stops for good.</summary>
    public void Retire() => _timer.Stop();

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || e.Modifiers != KeyModifiers.None) return;
        e.Handled = true;
        _window.CloseToast(Toast, ToastCloseReason.Dismissed);
    }

    protected override Thickness DefaultPadding => new(14, 8, 8, 8);

    protected override BoxShadow? DefaultShadow => Theme.PopupShadow;

    protected override CornerRadius DefaultCornerRadius => new(Theme.CardCornerRadius);

    private protected override float DefaultBorderWidth => 1;

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Group;

    /// <summary>A press anywhere on the card is on it, between its parts too: it doesn't fall through to what is behind.</summary>
    protected internal override bool HitTestCore(Point point) => true;

    protected override void OnRender(DrawingContext context)
    {
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        context.FillRectangle(bounds, Theme.Surface, CornerRadius);
        context.DrawBorder(bounds, DefaultBorderWidth, Theme.Border, CornerRadius);
        base.OnRender(context);
    }

    protected override void OnDisposed()
    {
        _timer.Dispose();
        // Disposed by someone else's hand while showing: its toast closes, once the tree is done changing.
        if (Toast.IsShowing && _window.IsOpen)
        {
            var (window, toast) = (_window, Toast);
            window.Dispatcher.Post(() => window.CloseToast(toast, ToastCloseReason.Closed));
        }
        base.OnDisposed();
    }

    /// <summary>The style's icon, in its color.</summary>
    private sealed class Tinted(NoticeStyle style) : Box
    {
        protected internal override Brush? ContentForeground => style switch
        {
            NoticeStyle.Success => Theme.Success,
            NoticeStyle.Warning => Theme.Warning,
            _ => Theme.Error,
        };
    }

    /// <summary>The dismiss button's cross, in the secondary color.</summary>
    private sealed class Secondary : Box
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.SecondaryForeground;
    }

    /// <summary>The action's words, in the accent color while it can be pressed.</summary>
    private sealed class ActionButton(string text) : Button(text)
    {
        protected internal override Brush? ContentForeground => base.ContentForeground ?? (IsEffectivelyEnabled ? Theme.Accent : null);
    }
}

/// <summary>
/// The toasts a window shows, in a column at its foot, the newest nearest it: each as wide as the widest of them, from
/// <see cref="ToastView.NarrowestToast"/> to <see cref="ToastView.WidestToast"/>, and an inset short of the window's sides.
/// </summary>
internal sealed class ToastStack : Element
{
    /// <summary>The space between the toasts, and between them and the window's sides and foot.</summary>
    public const float Gap = 8;

    /// <summary>The space between the toasts and the window's sides.</summary>
    public const float Inset = 16;

    public int Count => ChildCount;

    public ToastView this[int index] => (ToastView)GetChild(index);

    public void Add(ToastView view) => AddChild(view);

    public void Remove(ToastView view) => RemoveChild(view);

    protected override Size MeasureOverride(Size available)
    {
        var widest = MathF.Max(0, MathF.Min(ToastView.WidestToast, available.Width - (2 * Inset)));
        var width = MathF.Min(ToastView.NarrowestToast, widest);
        for (var i = 0; i < ChildCount; i++)
        {
            var child = GetChild(i);
            child.Measure(new Size(widest, float.PositiveInfinity));
            width = MathF.Max(width, MathF.Min(child.DesiredSize.Width, widest));
        }
        // Each as wide as the widest: measured again at that width, so a message folds as it will be drawn.
        var height = 0f;
        for (var i = 0; i < ChildCount; i++)
        {
            var child = GetChild(i);
            child.Measure(new Size(width, float.PositiveInfinity));
            height += child.DesiredSize.Height + (i > 0 ? Gap : 0);
        }
        return new Size(width, height);
    }

    protected override void ArrangeOverride(Rect content)
    {
        var y = content.Y;
        for (var i = 0; i < ChildCount; i++)
        {
            var child = GetChild(i);
            var height = child.DesiredSize.Height;
            child.Arrange(new Rect(content.X, y, content.Width, height));
            y += height + Gap;
        }
    }
}
