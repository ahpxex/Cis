using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// The user's settings of how input behaves (<see cref="InputSettings"/>), read where Windows keeps them: the caret's
/// blink rate (<c>GetCaretBlinkTime</c>), the drag rectangle (<c>SM_CXDRAG</c>, <c>SM_CYDRAG</c>), the hover time
/// (<c>SPI_GETMOUSEHOVERTIME</c>), the menu show delay (<c>SPI_GETMENUSHOWDELAY</c>), the keyboard's repeat delay and
/// rate (<c>SPI_GETKEYBOARDDELAY</c>, <c>SPI_GETKEYBOARDSPEED</c>) and Underline access keys
/// (<c>SPI_GETKEYBOARDCUES</c>).
/// </summary>
/// <remarks>
/// <para>
/// A tooltip waits the hover time, as WPF's do (<c>ToolTipService.InitialShowDelay</c>); the common controls' tooltips
/// wait the double-click time instead, but the hover time is the setting that says how long a resting pointer takes to
/// hover. The drag rectangle is read at 96 DPI (<c>GetSystemMetricsForDpi</c>, which scales it for a monitor by exactly
/// the monitor's scale), so it is in logical units the same on every monitor.
/// </para>
/// <para>
/// What can't be read keeps <see cref="InputSettings.Default"/>'s value. The conversions are apart from the reading, so
/// that they can be tested on their own.
/// </para>
/// </remarks>
internal static unsafe class WinInputSettings
{
    /// <summary>Reads the settings as they are now; on the UI thread or any other.</summary>
    public static InputSettings Read()
    {
        uint hover = 0, menuDelay = 0, speed = 0;
        int delay = 0, cues = 0;
        return Convert(
            GetCaretBlinkTime(),
            GetSystemMetricsForDpi(SM_CXDRAG, USER_DEFAULT_SCREEN_DPI),
            GetSystemMetricsForDpi(SM_CYDRAG, USER_DEFAULT_SCREEN_DPI),
            SystemParametersInfoW(SPI_GETMOUSEHOVERTIME, 0, &hover, 0) != 0 ? hover : null,
            SystemParametersInfoW(SPI_GETMENUSHOWDELAY, 0, &menuDelay, 0) != 0 ? menuDelay : null,
            SystemParametersInfoW(SPI_GETKEYBOARDDELAY, 0, &delay, 0) != 0 ? delay : null,
            SystemParametersInfoW(SPI_GETKEYBOARDSPEED, 0, &speed, 0) != 0 ? speed : null,
            SystemParametersInfoW(SPI_GETKEYBOARDCUES, 0, &cues, 0) != 0 && cues != 0);
    }

    /// <summary>
    /// The settings from what Windows answered: each null (or, for the caret and the drag rectangle, 0) where it
    /// answered nothing, which keeps <see cref="InputSettings.Default"/>'s value.
    /// </summary>
    internal static InputSettings Convert(
        uint caretBlinkTime, int dragWidth, int dragHeight, uint? hoverTime, uint? menuShowDelay, int? keyboardDelay, uint? keyboardSpeed, bool keyboardCues)
    {
        var defaults = InputSettings.Default;
        return new InputSettings
        {
            CaretBlink = CaretBlink(caretBlinkTime),
            // Each is at least 1 where the system has it (0 is the failure), the pixels either side the pointer moves in.
            DragThreshold = dragWidth > 0 && dragHeight > 0 ? new Size(dragWidth, dragHeight) : defaults.DragThreshold,
            ToolTipDelay = hoverTime is { } hover ? TimeSpan.FromMilliseconds(hover) : defaults.ToolTipDelay,
            SubmenuDelay = menuShowDelay is { } menu ? TimeSpan.FromMilliseconds(menu) : defaults.SubmenuDelay,
            RepeatDelay = keyboardDelay is { } delay ? RepeatDelay(delay) : defaults.RepeatDelay,
            RepeatInterval = keyboardSpeed is { } speed ? RepeatInterval(speed) : defaults.RepeatInterval,
            UnderlinesAccessKeys = keyboardCues,
        };
    }

    /// <summary>
    /// The caret's blink from <c>GetCaretBlinkTime</c>: shown and hidden that many milliseconds each; none for
    /// <c>INFINITE</c> (Cursor blink rate None); <see cref="InputSettings.Default"/>'s for 0, its failure.
    /// </summary>
    internal static CaretBlink? CaretBlink(uint milliseconds) => milliseconds switch
    {
        Kernel32.INFINITE => null,
        0 => InputSettings.Default.CaretBlink,
        _ => new CaretBlink(TimeSpan.FromMilliseconds(milliseconds), TimeSpan.FromMilliseconds(milliseconds)),
    };

    /// <summary>
    /// The repeat delay of the keyboard's setting 0 to 3: "0 (approximately 250 ms delay) through 3 (approximately 1
    /// second delay)", so a quarter of a second for each step, as the Keyboard settings show it.
    /// </summary>
    internal static TimeSpan RepeatDelay(int setting) => TimeSpan.FromMilliseconds(250 * (Math.Clamp(setting, 0, 3) + 1));

    /// <summary>
    /// The time between repeats of the keyboard's rate 0 to 31: "0 (approximately 2.5 repetitions per second) through
    /// 31 (approximately 30 repetitions per second)", taken as evenly spaced in between (Windows documents no curve).
    /// </summary>
    internal static TimeSpan RepeatInterval(uint setting)
    {
        var perSecond = 2.5 + (Math.Min(setting, 31u) * (30 - 2.5) / 31);
        return TimeSpan.FromSeconds(1 / perSecond);
    }
}
