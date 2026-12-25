using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The parts of sound, speech and gamepads that need neither the main thread nor a device: what a rate asked for is to
/// the synthesizer, the outputs as CoreAudio lists them, and a GameController gamepad's elements read into a state.
/// </summary>
public sealed class SoundTests
{
    [Theory]
    // AVSpeechUtteranceMinimumSpeechRate 0, default 0.5, maximum 1; twice as fast is measured, not the maximum.
    [InlineData(1, 0.5f)]
    [InlineData(2, 0.68f)]
    [InlineData(0.5f, 0)]
    public void A_rate_is_placed_on_the_synthesizers_own_scale(float rate, float expected) =>
        Assert.Equal(expected, MacSpeech.SynthesizerRate(rate), 0.001f);

    [Fact]
    public void The_outputs_are_listed_once_each_with_the_default_first()
    {
        var outputs = MacAudioDevices.Outputs;
        Assert.Equal(outputs.Count, outputs.Select(output => output.Id).Distinct().Count());
        Assert.All(outputs, output => Assert.NotEqual("", output.Name));
        Assert.All(outputs.Skip(1), output => Assert.False(output.IsDefault));
    }

    /// <summary>GameController makes gamepads to be set by hand (<c>controllerWithExtendedGamepad</c>), laid out as real ones.</summary>
    [Fact]
    public void A_gamepads_elements_read_as_the_standard_layout()
    {
        using var pool = AutoreleasePool.Push();
        _ = Frameworks.GameControllerHandle;
        var controller = Msg.Send(ObjCRuntime.GetClass("GCController"), Sel.Get("controllerWithExtendedGamepad"));
        var gamepad = Msg.Send(controller, Sel.Get("extendedGamepad"));
        Assert.Equal(default, MacGamepad.Read(gamepad));

        (string Property, GamepadButtons Button)[] buttons =
        [
            ("buttonA", GamepadButtons.South), ("buttonB", GamepadButtons.East), ("buttonX", GamepadButtons.West), ("buttonY", GamepadButtons.North),
            ("leftShoulder", GamepadButtons.LeftShoulder), ("rightShoulder", GamepadButtons.RightShoulder),
            ("buttonMenu", GamepadButtons.Start), ("buttonOptions", GamepadButtons.Select),
            ("leftThumbstickButton", GamepadButtons.LeftStick), ("rightThumbstickButton", GamepadButtons.RightStick),
        ];
        foreach (var (property, button) in buttons)
        {
            var input = Msg.Send(gamepad, Sel.Get(property));
            // Older systems' made-up gamepads leave the optional ones out.
            if (input == 0) continue;
            Msg.SendVoid(input, Sel.Get("setValue:"), 1f);
            Assert.Equal(button, MacGamepad.Read(gamepad).Buttons);
            Msg.SendVoid(input, Sel.Get("setValue:"), 0f);
        }

        Msg.SendVoid(Msg.Send(gamepad, Sel.Get("leftTrigger")), Sel.Get("setValue:"), 0.75f);
        Msg.SendVoid(Msg.Send(gamepad, Sel.Get("rightTrigger")), Sel.Get("setValue:"), 0.25f);
        // GameController's y goes up, an app's down.
        Msg.SendVoid(Msg.Send(gamepad, Sel.Get("leftThumbstick")), Sel.Get("setValueForXAxis:yAxis:"), 0f, 1f);
        Msg.SendVoid(Msg.Send(gamepad, Sel.Get("dpad")), Sel.Get("setValueForXAxis:yAxis:"), -1f, 0f);
        var state = MacGamepad.Read(gamepad);
        Assert.Equal(GamepadButtons.LeftTrigger | GamepadButtons.DPadLeft, state.Buttons);
        Assert.Equal((0.75f, 0.25f), (state.LeftTrigger, state.RightTrigger));
        Assert.Equal(new Point(0, -1), state.LeftStick);
        Assert.Equal(default, state.RightStick);
    }
}
