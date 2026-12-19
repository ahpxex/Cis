using Cis.Interop.Windows;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The user's settings of how input behaves as Windows answers them (<see cref="WinInputSettings"/>): converted as
/// Windows documents them, and what it doesn't answer kept as Cis's own.
/// </summary>
public sealed class InputSettingsTests
{
    [Fact]
    public void The_caret_blinks_the_blink_time_shown_and_hidden_and_not_at_all_for_infinite()
    {
        Assert.Equal(new CaretBlink(TimeSpan.FromMilliseconds(530), TimeSpan.FromMilliseconds(530)), WinInputSettings.CaretBlink(530));
        Assert.Equal(new CaretBlink(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(200)), WinInputSettings.CaretBlink(200));
        Assert.Null(WinInputSettings.CaretBlink(Kernel32.INFINITE));
        // 0 is GetCaretBlinkTime's failure.
        Assert.Equal(InputSettings.Default.CaretBlink, WinInputSettings.CaretBlink(0));
    }

    [Fact]
    public void The_keyboards_delay_is_a_quarter_second_a_step_and_its_speed_two_and_a_half_to_thirty_repeats_a_second()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(250), WinInputSettings.RepeatDelay(0));
        Assert.Equal(TimeSpan.FromMilliseconds(500), WinInputSettings.RepeatDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(1), WinInputSettings.RepeatDelay(3));
        Assert.Equal(TimeSpan.FromSeconds(1), WinInputSettings.RepeatDelay(7));
        Assert.Equal(TimeSpan.FromSeconds(1 / 2.5), WinInputSettings.RepeatInterval(0));
        Assert.Equal(TimeSpan.FromSeconds(1 / 30.0), WinInputSettings.RepeatInterval(31));
        Assert.Equal(TimeSpan.FromSeconds(1 / 30.0), WinInputSettings.RepeatInterval(40));
        for (var speed = 1u; speed <= 31; speed++) Assert.True(WinInputSettings.RepeatInterval(speed) < WinInputSettings.RepeatInterval(speed - 1));
    }

    [Fact]
    public void Each_answer_becomes_its_setting_and_what_isnt_answered_keeps_cis_own()
    {
        var settings = WinInputSettings.Convert(400, 6, 5, 300, 100, 2, 31, keyboardCues: true);
        Assert.Equal(new CaretBlink(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(400)), settings.CaretBlink);
        Assert.Equal(new Size(6, 5), settings.DragThreshold);
        Assert.Equal(TimeSpan.FromMilliseconds(300), settings.ToolTipDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(100), settings.SubmenuDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(750), settings.RepeatDelay);
        Assert.Equal(TimeSpan.FromSeconds(1 / 30.0), settings.RepeatInterval);
        Assert.True(settings.UnderlinesAccessKeys);

        Assert.Equal(InputSettings.Default, WinInputSettings.Convert(0, 0, 0, null, null, null, null, keyboardCues: false));
    }

    [Fact]
    public void Read_answers_the_systems_settings()
    {
        var settings = WinInputSettings.Read();
        Assert.Equal(WinInputSettings.CaretBlink(User32.GetCaretBlinkTime()), settings.CaretBlink);
        Assert.True(settings.DragThreshold.Width >= 1 && settings.DragThreshold.Height >= 1);
    }
}
