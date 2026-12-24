namespace Cis.Platform.Tests;

/// <summary>A gamepad's state as an app is given it: the dead zone taken out of the sticks, triggers that are buttons too.</summary>
public sealed class GamepadStateTests
{
    [Fact]
    public void A_stick_near_its_middle_is_at_rest_and_goes_evenly_from_there_to_the_rim()
    {
        Assert.Equal(default, GamepadState.Stick(0.1f, -0.1f));
        Assert.Equal(default, GamepadState.Stick(GamepadState.DeadZone, 0));
        Assert.Equal(default, GamepadState.Stick(float.NaN, 0));
        var half = (1 + GamepadState.DeadZone) / 2;
        Assert.Equal(0.5f, GamepadState.Stick(half, 0).X, 1e-5f);
        Assert.Equal(-0.5f, GamepadState.Stick(0, -half).Y, 1e-5f);
        Assert.Equal(new Point(1, 0), GamepadState.Stick(1, 0));
    }

    [Fact]
    public void A_stick_in_a_corner_reads_no_farther_than_the_rim()
    {
        var corner = GamepadState.Stick(1, 1);
        Assert.Equal(1, MathF.Sqrt((corner.X * corner.X) + (corner.Y * corner.Y)), 1e-5f);
        Assert.Equal(corner.X, corner.Y);
    }

    [Fact]
    public void A_trigger_pressed_past_half_is_a_button_too()
    {
        var state = new GamepadState { Buttons = GamepadButtons.South | GamepadButtons.RightTrigger }.WithTriggers(0.6f, 0.5f);
        Assert.Equal(GamepadButtons.South | GamepadButtons.LeftTrigger, state.Buttons);
        Assert.Equal((0.6f, 0.5f), (state.LeftTrigger, state.RightTrigger));
        Assert.True(state.IsDown(GamepadButtons.South | GamepadButtons.LeftTrigger));
        Assert.False(state.IsDown(GamepadButtons.South | GamepadButtons.North));
        Assert.Equal((0, 1), (state.WithTriggers(-1, 2).LeftTrigger, state.WithTriggers(-1, 2).RightTrigger));
    }
}
