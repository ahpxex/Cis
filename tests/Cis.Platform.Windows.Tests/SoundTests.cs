using System.Buffers.Binary;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows.Tests;

/// <summary>What reads speech's sound and XInput's gamepads, without either: the window tests' <c>--sound</c> run has the system's.</summary>
public class SoundTests
{
    [Fact]
    public void A_wav_file_of_integers_or_floats_reads_as_samples()
    {
        var (format, samples) = WinSpeech.ReadWave(Wave(1, 1, 22050, 16, [0x00, 0x40, 0x00, 0x80], extra: true));
        Assert.Equal(new AudioFormat(22050, 1), format);
        Assert.Equal([0.5f, -1f], samples);

        (format, samples) = WinSpeech.ReadWave(Wave(3, 2, 48000, 32, [.. BitConverter.GetBytes(0.25f), .. BitConverter.GetBytes(-0.75f), 1, 2, 3]));
        Assert.Equal(new AudioFormat(48000, 2), format);
        // The bytes left over make no frame.
        Assert.Equal([0.25f, -0.75f], samples);
    }

    [Fact]
    public void A_wav_file_whose_length_was_never_written_goes_to_its_end()
    {
        var file = Wave(1, 1, 16000, 16, [0, 0x20]);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(file.Length - 6), uint.MaxValue);
        Assert.Equal([0.25f], WinSpeech.ReadWave(file).Samples);
    }

    [Fact]
    public void What_is_no_wav_file_or_in_another_format_is_refused()
    {
        var file = Wave(1, 1, 16000, 16, [0, 0]);
        for (var length = 0; length < file.Length - 2; length++)
        {
            var cut = file.AsSpan(0, length).ToArray();
            if (length < file.Length - 2 - 8) Assert.Throws<InvalidDataException>(() => WinSpeech.ReadWave(cut));
        }
        Assert.Throws<InvalidDataException>(() => WinSpeech.ReadWave(Wave(1, 1, 16000, 8, [0, 0])));
        Assert.Throws<InvalidDataException>(() => WinSpeech.ReadWave(Wave(1, 6, 48000, 16, [0, 0])));
        Assert.Throws<InvalidDataException>(() => WinSpeech.ReadWave(Wave(0x55, 2, 48000, 16, [0, 0])));
    }

    [Fact]
    public void A_gamepads_state_is_the_standard_layouts_its_sticks_down_positive()
    {
        var state = WinGamepads.StateOf(new XInput.XINPUT_STATE
        {
            wButtons = XInput.A | XInput.Y | XInput.DPadLeft | XInput.Back,
            bLeftTrigger = 255,
            bRightTrigger = 51,
            sThumbLX = short.MaxValue,
            sThumbRY = short.MaxValue,
        });
        Assert.Equal(GamepadButtons.South | GamepadButtons.North | GamepadButtons.DPadLeft | GamepadButtons.Select | GamepadButtons.LeftTrigger, state.Buttons);
        Assert.Equal(new Point(1, 0), state.LeftStick);
        Assert.Equal(new Point(0, -1), state.RightStick);
        Assert.Equal((1f, 0.2f), (state.LeftTrigger, state.RightTrigger));
        Assert.Equal(default, WinGamepads.StateOf(new XInput.XINPUT_STATE { sThumbLX = 2000, sThumbLY = -2000 }));
    }

    private static byte[] Wave(ushort tag, ushort channels, uint rate, ushort bits, byte[] data, bool extra = false)
    {
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        writer.Write("RIFF"u8);
        writer.Write(0u);
        writer.Write("WAVEfmt "u8);
        writer.Write(16u);
        writer.Write(tag);
        writer.Write(channels);
        writer.Write(rate);
        writer.Write(rate * channels * bits / 8);
        writer.Write((ushort)(channels * bits / 8));
        writer.Write(bits);
        if (extra)
        {
            // An odd chunk, padded.
            writer.Write("LIST"u8);
            writer.Write(3u);
            writer.Write([1, 2, 3, 0]);
        }
        writer.Write("data"u8);
        writer.Write((uint)data.Length);
        writer.Write(data);
        writer.Flush();
        return file.ToArray();
    }
}
