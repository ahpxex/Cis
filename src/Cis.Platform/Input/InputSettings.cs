namespace Cis.Platform;

/// <summary>
/// The user's settings of how input behaves, which controls follow rather than times and distances of their own
/// (<see cref="IPlatform.InputSettings"/>): how the caret blinks, how far a press moves before it drags, how long the
/// pointer rests before a tooltip shows or a submenu opens, how a held key or button repeats, and whether access keys
/// are always underlined. Times are <see cref="TimeSpan"/>s, distances logical units.
/// </summary>
/// <remarks>
/// <para>
/// One value for the whole system, not one for each view: the distances are the system's at its standard density (on
/// Windows, the metric at 96 DPI, which <c>GetSystemMetricsForDpi</c> scales for each monitor by exactly its scale),
/// so in logical units they are the same on every screen.
/// </para>
/// <para>
/// <see cref="Default"/>'s values are Cis's own, which a platform reports for what its system has no setting of;
/// <see cref="IPlatform.InputSettings"/> says, for each platform, which it reads and from where.
/// </para>
/// </remarks>
public sealed record InputSettings
{
    private CaretBlink? _caretBlink = new(TimeSpan.FromMilliseconds(530), TimeSpan.FromMilliseconds(530));
    private Size _dragThreshold = new(4, 4);
    private TimeSpan _toolTipDelay = TimeSpan.FromMilliseconds(600);
    private TimeSpan _submenuDelay = TimeSpan.FromMilliseconds(250);
    private TimeSpan _repeatDelay = TimeSpan.FromMilliseconds(400);
    private TimeSpan _repeatInterval = TimeSpan.FromMilliseconds(60);

    /// <summary>
    /// Cis's own settings: a caret shown and hidden for 530 milliseconds each (Windows' default), a drag after 4 points
    /// either way, a tooltip after 600 milliseconds, a submenu after 250, a held button repeating after 400 and then
    /// every 60, access keys underlined only while the keyboard uses them.
    /// </summary>
    public static InputSettings Default { get; } = new();

    /// <summary>How the caret of a text box blinks; null when it doesn't blink, but shows steadily.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A blink whose times aren't more than zero (the struct's default).</exception>
    public CaretBlink? CaretBlink
    {
        get => _caretBlink;
        init => _caretBlink = value is not { } blink || (blink.Shown > TimeSpan.Zero && blink.Hidden > TimeSpan.Zero)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "A caret that blinks shows and hides for some time each.");
    }

    /// <summary>
    /// How far a press may move with its button held, in logical units across and down, before it is a drag rather than
    /// a click: a drag starts once it moved further than <see cref="Size.Width"/> across or <see cref="Size.Height"/>
    /// down from where it was made. Neither negative.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A negative or non-finite distance.</exception>
    public Size DragThreshold
    {
        get => _dragThreshold;
        init
        {
            if (!(float.IsFinite(value.Width) && value.Width >= 0 && float.IsFinite(value.Height) && value.Height >= 0))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A drag threshold is a finite distance, not negative, each way.");
            }
            _dragThreshold = value;
        }
    }

    /// <summary>How long the pointer rests on an element before its tooltip shows. Not negative.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A negative time.</exception>
    public TimeSpan ToolTipDelay
    {
        get => _toolTipDelay;
        init => _toolTipDelay = NotNegative(value);
    }

    /// <summary>How long the pointer rests on a menu item before its submenu opens, or another's closes. Not negative.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A negative time.</exception>
    public TimeSpan SubmenuDelay
    {
        get => _submenuDelay;
        init => _submenuDelay = NotNegative(value);
    }

    /// <summary>
    /// How long a key, or a button that repeats (a number box's stepper), is held before it repeats: the system's key
    /// repeat delay. Not negative.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A negative time.</exception>
    public TimeSpan RepeatDelay
    {
        get => _repeatDelay;
        init => _repeatDelay = NotNegative(value);
    }

    /// <summary>How long between the repeats of a key or a button held down: the system's key repeat rate. More than zero.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A time not more than zero.</exception>
    public TimeSpan RepeatInterval
    {
        get => _repeatInterval;
        init => _repeatInterval = value > TimeSpan.Zero
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Repeats come some time apart.");
    }

    /// <summary>
    /// Whether access keys (the letters of a menu bar's titles that Alt and the letter open) are always underlined, as
    /// the user asked for (on Windows, Underline access keys); otherwise they are underlined only while the keyboard
    /// uses them (Alt held, the keyboard at the menu bar).
    /// </summary>
    public bool UnderlinesAccessKeys { get; init; }

    /// <summary>
    /// Whether the middle button pastes the primary selection (<see cref="IPlatform.PrimarySelection"/>) where it is
    /// clicked; says nothing where there is none. On GNOME the user's setting, off by default since GNOME 50.
    /// </summary>
    public bool PastesPrimarySelection { get; init; } = true;

    private static TimeSpan NotNegative(TimeSpan value) => value >= TimeSpan.Zero
        ? value
        : throw new ArgumentOutOfRangeException(nameof(value), value, "A delay isn't negative.");
}

/// <summary>How a caret blinks (<see cref="InputSettings.CaretBlink"/>): shown for a while, then hidden for a while, over and over.</summary>
public readonly record struct CaretBlink
{
    /// <param name="shown">How long the caret shows in each blink; more than zero.</param>
    /// <param name="hidden">How long it then hides; more than zero.</param>
    /// <exception cref="ArgumentOutOfRangeException">A time not more than zero.</exception>
    public CaretBlink(TimeSpan shown, TimeSpan hidden)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(shown, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(hidden, TimeSpan.Zero);
        Shown = shown;
        Hidden = hidden;
    }

    /// <summary>How long the caret shows in each blink, starting with it showing.</summary>
    public TimeSpan Shown { get; }

    /// <summary>How long the caret then hides.</summary>
    public TimeSpan Hidden { get; }

    /// <summary>One whole blink: shown and then hidden.</summary>
    public TimeSpan Period => Shown + Hidden;
}
