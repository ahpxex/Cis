namespace Cis.Platform.Windows.Tests;

/// <summary>The user's text size as Windows answers it (<c>UISettings.TextScaleFactor</c>), as views report it.</summary>
public sealed class TextScaleTests
{
    [Fact]
    public void A_factor_windows_answers_is_the_scale_and_one_that_cant_be_a_scale_is_the_standard_size()
    {
        Assert.Equal(1f, WinSettings.TextScaleOf(1));
        Assert.Equal(1.5f, WinSettings.TextScaleOf(1.5));
        Assert.Equal(2.25f, WinSettings.TextScaleOf(2.25));
        Assert.Equal(1f, WinSettings.TextScaleOf(0));
        Assert.Equal(1f, WinSettings.TextScaleOf(-1.5));
        Assert.Equal(1f, WinSettings.TextScaleOf(double.NaN));
        Assert.Equal(1f, WinSettings.TextScaleOf(double.PositiveInfinity));
        // Beyond what a float holds, or too small to be more than zero in one.
        Assert.Equal(1f, WinSettings.TextScaleOf(1e300));
        Assert.Equal(1f, WinSettings.TextScaleOf(1e-300));
    }
}
