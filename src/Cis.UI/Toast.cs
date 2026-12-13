namespace Cis.UI;

/// <summary>
/// A short notice shown at the foot of a window for a while, as "Saved" or "Moved to Trash · Undo":
/// <see cref="Window.ShowToast(Toast)"/> shows one. It is about the window rather than anything in it, so it stays
/// whatever becomes of the window's content, and goes by itself after a while unless the user is on it.
/// </summary>
/// <remarks>
/// <para>
/// It is what to say, not an element: the window draws it as a card on the theme's surface with an icon for its
/// <see cref="Style"/>, its <see cref="Message"/> (up to three lines), a button for its <see cref="Action"/> if it has
/// one, and a button that dismisses it. The newest is nearest the window's foot; up to
/// <see cref="Window.MaxShownToasts"/> show at once, and the others wait their turn, their time starting once they show.
/// </para>
/// <para>
/// It doesn't take focus, so whatever the user is doing goes on; Tab reaches it after the content, and Escape on it
/// dismisses it, focus going back where it came from. Its time stops while the pointer is on it, while focus is in it
/// and while the window is in the background, and starts over once they end. One with an action doesn't go by itself
/// while assistive technology reads the window, as the user may need longer to reach it. When it shows, assistive
/// technology reads its message out (<see cref="Window.Announce"/>): at once for an error, else once it has read
/// what it is reading.
/// </para>
/// <para>
/// A toast is shown once: it is made for the occasion, and closes once. Its members are for the UI thread.
/// </para>
/// </remarks>
public sealed class Toast
{
    /// <summary>How long a toast with no action shows unless given a <see cref="Duration"/>.</summary>
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(5);

    /// <summary>How long a toast with an action shows unless given a <see cref="Duration"/>: long enough to reach the action.</summary>
    public static readonly TimeSpan DefaultActionDuration = TimeSpan.FromSeconds(10);

    private readonly TimeSpan? _duration;

    /// <param name="message">What it says: a few words, up to three lines.</param>
    public Toast(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Message = message;
    }

    /// <summary>What it says.</summary>
    public string Message { get; }

    /// <summary>What kind of notice it is, which picks its icon: <see cref="ToastStyle.Neutral"/> by default, which has none.</summary>
    public ToastStyle Style { get; init; }

    /// <summary>The words on the button for its <see cref="Action"/> ("Undo"); null for no button.</summary>
    public string? ActionText { get; init; }

    /// <summary>What its action button does, once the toast has closed; it shows a button only with <see cref="ActionText"/>.</summary>
    public Action? Action { get; init; }

    /// <summary>
    /// How long it shows, its time stopping while the user is on it (see <see cref="Toast"/>): null (the default) for
    /// <see cref="DefaultDuration"/>, or <see cref="DefaultActionDuration"/> with an action;
    /// <see cref="Timeout.InfiniteTimeSpan"/> to show until it is dismissed or closed.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">It is zero or less, and not infinite.</exception>
    public TimeSpan? Duration
    {
        get => _duration;
        init
        {
            if (value is { } span && span <= TimeSpan.Zero && span != Timeout.InfiniteTimeSpan)
            {
                throw new ArgumentOutOfRangeException(nameof(value), span, "A toast's duration is more than zero, or infinite.");
            }
            _duration = value;
        }
    }

    /// <summary>Whether it has a button for an action: both <see cref="ActionText"/> and <see cref="Action"/>.</summary>
    public bool HasAction => ActionText is not null && Action is not null;

    /// <summary>How long it shows, its default filled in; <see cref="Timeout.InfiniteTimeSpan"/> for until dismissed.</summary>
    internal TimeSpan ShownFor => _duration ?? (HasAction ? DefaultActionDuration : DefaultDuration);

    /// <summary>The window it was shown in; null until it is.</summary>
    public Window? Window { get; private set; }

    /// <summary>Whether it is on screen now: shown, not waiting its turn, and not closed.</summary>
    public bool IsShowing { get; internal set; }

    /// <summary>Whether it has closed: it went by itself, was dismissed, its action was taken, or it was closed.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>
    /// Raised once, when it has closed, with what closed it: after focus went back where it came from and, for
    /// <see cref="ToastCloseReason.ActionTaken"/>, after its <see cref="Action"/> ran.
    /// </summary>
    public event Action<ToastCloseReason>? Closed;

    /// <summary>Closes it, shown or waiting its turn; nothing once it has closed or before it is shown.</summary>
    public void Close() => Window?.CloseToast(this, ToastCloseReason.Closed);

    /// <summary>It was given to <paramref name="window"/> to show.</summary>
    internal void OnShown(Window window) => Window = window;

    /// <summary>Marks it closed, and tells why.</summary>
    internal void OnClosed(ToastCloseReason reason)
    {
        IsShowing = false;
        IsClosed = true;
        Closed?.Invoke(reason);
    }

    public override string ToString() => $"Toast \"{Message}\"";
}

/// <summary>What kind of notice a <see cref="Toast"/> is, which picks its icon and its color.</summary>
public enum ToastStyle
{
    /// <summary>Something happened ("Copied"): no icon.</summary>
    Neutral,

    /// <summary>Something was done ("Saved"): a check in the theme's <see cref="Theme.Success"/> color.</summary>
    Success,

    /// <summary>Something needs a look ("Low on space"): a warning sign in the theme's <see cref="Theme.Warning"/> color.</summary>
    Warning,

    /// <summary>
    /// Something went wrong ("Couldn't save"): an error sign in the theme's <see cref="Theme.Error"/> color, read out at
    /// once by assistive technology.
    /// </summary>
    Error,
}

/// <summary>What closed a <see cref="Toast"/>.</summary>
public enum ToastCloseReason
{
    /// <summary>Its time ran out.</summary>
    TimedOut,

    /// <summary>The user dismissed it: its close button, or Escape on it.</summary>
    Dismissed,

    /// <summary>The user pressed its action button; the action ran.</summary>
    ActionTaken,

    /// <summary>The app closed it (<see cref="Toast.Close"/>).</summary>
    Closed,

    /// <summary>Its window closed.</summary>
    WindowClosed,
}
