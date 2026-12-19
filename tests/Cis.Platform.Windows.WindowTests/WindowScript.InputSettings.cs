using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// The user's settings of how input behaves (<see cref="IPlatform.InputSettings"/>), as Windows has them: each agrees
/// with what the system answers for it, converted as Windows documents; and a broadcast of a change that changed
/// nothing tells no one. The settings themselves aren't switched: a test doesn't change the user's system.
/// </summary>
internal sealed partial class WindowScript
{
    private unsafe void InputSettingsStep()
    {
        Step("the user's input settings");
        var settings = _platform!.InputSettings;
        var blinkTime = GetCaretBlinkTime();
        Check(blinkTime == Kernel32.INFINITE ? settings.CaretBlink is null : settings.CaretBlink is { } blink && blink.Shown == blink.Hidden
                && blink.Shown == TimeSpan.FromMilliseconds(blinkTime),
            $"the caret blinks as Cursor blink rate says: {settings.CaretBlink}, GetCaretBlinkTime {blinkTime}");
        var (dragWidth, dragHeight) = (GetSystemMetricsForDpi(SM_CXDRAG, USER_DEFAULT_SCREEN_DPI), GetSystemMetricsForDpi(SM_CYDRAG, USER_DEFAULT_SCREEN_DPI));
        var scale = GetDpiForSystem() / (float)USER_DEFAULT_SCREEN_DPI;
        Check(settings.DragThreshold == new Size(dragWidth, dragHeight) && MathF.Abs((dragWidth * scale) - GetSystemMetricsForDpi(SM_CXDRAG, GetDpiForSystem())) < 1,
            $"a drag starts past the drag rectangle at 96 DPI, which the system's DPI scales: {settings.DragThreshold}, {dragWidth} × {dragHeight}, at {GetDpiForSystem()} DPI {GetSystemMetricsForDpi(SM_CXDRAG, GetDpiForSystem())}");
        uint hover = 0, menuDelay = 0, speed = 0;
        int delay = 0, cues = 0;
        _ = SystemParametersInfoW(SPI_GETMOUSEHOVERTIME, 0, &hover, 0);
        _ = SystemParametersInfoW(SPI_GETMENUSHOWDELAY, 0, &menuDelay, 0);
        _ = SystemParametersInfoW(SPI_GETKEYBOARDDELAY, 0, &delay, 0);
        _ = SystemParametersInfoW(SPI_GETKEYBOARDSPEED, 0, &speed, 0);
        _ = SystemParametersInfoW(SPI_GETKEYBOARDCUES, 0, &cues, 0);
        Check(settings.ToolTipDelay == TimeSpan.FromMilliseconds(hover) && settings.SubmenuDelay == TimeSpan.FromMilliseconds(menuDelay),
            $"a tooltip waits the hover time, a submenu the menu show delay: {settings.ToolTipDelay}, {settings.SubmenuDelay}, {hover} ms, {menuDelay} ms");
        Check(settings.RepeatDelay == TimeSpan.FromMilliseconds(250 * (delay + 1)) && settings.RepeatInterval == WinInputSettings.RepeatInterval(speed),
            $"a held button repeats as the keyboard does: {settings.RepeatDelay}, every {settings.RepeatInterval}, delay {delay}, speed {speed}");
        Check(settings.UnderlinesAccessKeys == (cues != 0), $"access keys are always underlined as Underline access keys says: {settings.UnderlinesAccessKeys}, {cues}");

        // As the system broadcasts a change of the keyboard's repeat rate (SPI_SETKEYBOARDSPEED), though nothing changed.
        const uint SetKeyboardSpeed = 0x000B;
        _systemEvents.Clear();
        _ = SendMessageW(((WinPlatform)_platform).HiddenWindow, WM_SETTINGCHANGE, SetKeyboardSpeed, 0);
        Check(!_systemEvents.Contains(SystemEvent.InputSettingsChanged) && _platform.InputSettings == settings,
            $"a broadcast that changed nothing tells no one: {string.Join(", ", _systemEvents)}");
    }
}
