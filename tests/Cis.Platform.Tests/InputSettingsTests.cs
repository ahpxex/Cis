namespace Cis.Platform.Tests;

/// <summary>The user's settings of how input behaves (<see cref="InputSettings"/>): Cis's own by default, and only settings that can be.</summary>
public sealed class InputSettingsTests
{
    [Fact]
    public void The_defaults_are_cis_own()
    {
        var settings = InputSettings.Default;
        Assert.Equal(new CaretBlink(TimeSpan.FromMilliseconds(530), TimeSpan.FromMilliseconds(530)), settings.CaretBlink);
        Assert.Equal(TimeSpan.FromMilliseconds(1060), settings.CaretBlink!.Value.Period);
        Assert.Equal(new Size(4, 4), settings.DragThreshold);
        Assert.Equal(TimeSpan.FromMilliseconds(600), settings.ToolTipDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(250), settings.SubmenuDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(400), settings.RepeatDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(60), settings.RepeatInterval);
        Assert.False(settings.UnderlinesAccessKeys);
        Assert.Equal(settings, new InputSettings());
    }

    [Fact]
    public void Times_and_distances_that_cant_be_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CaretBlink(TimeSpan.Zero, TimeSpan.FromMilliseconds(500)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CaretBlink(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => InputSettings.Default with { CaretBlink = default(CaretBlink) });
        Assert.Throws<ArgumentOutOfRangeException>(() => InputSettings.Default with { DragThreshold = new Size(-1, 4) });
        Assert.Throws<ArgumentOutOfRangeException>(() => InputSettings.Default with { DragThreshold = new Size(4, float.NaN) });
        Assert.Throws<ArgumentOutOfRangeException>(() => InputSettings.Default with { ToolTipDelay = TimeSpan.FromMilliseconds(-1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => InputSettings.Default with { SubmenuDelay = TimeSpan.FromMilliseconds(-1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => InputSettings.Default with { RepeatDelay = TimeSpan.FromMilliseconds(-1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => InputSettings.Default with { RepeatInterval = TimeSpan.Zero });
        // No delay, no distance and no blink are settings.
        var immediate = InputSettings.Default with { CaretBlink = null, DragThreshold = Size.Zero, ToolTipDelay = TimeSpan.Zero, RepeatDelay = TimeSpan.Zero };
        Assert.Null(immediate.CaretBlink);
        Assert.Equal(Size.Zero, immediate.DragThreshold);
    }
}
