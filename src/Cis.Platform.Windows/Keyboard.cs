using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>Keys the app presses in the user's place, for what the system offers only by its shortcut.</summary>
internal static unsafe class Keyboard
{
    // Left and right Shift, Control, Alt and Windows, which a shortcut that asked for this may still hold down.
    private static ReadOnlySpan<int> Modifiers => [0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C];

    /// <summary>
    /// Presses <paramref name="modifier"/> and <paramref name="key"/> and lets them go, in one piece the user's own keys
    /// don't come between, any modifier held now let go before; false where the system took none of it.
    /// </summary>
    public static bool Send(int modifier, int key)
    {
        var inputs = stackalloc KEY_INPUT[Modifiers.Length + 4];
        var count = 0;
        foreach (var held in Modifiers)
        {
            if ((GetAsyncKeyState(held) & 0x8000) != 0) inputs[count++] = Key(held, KEYEVENTF_KEYUP);
        }
        inputs[count++] = Key(modifier, 0);
        inputs[count++] = Key(key, 0);
        inputs[count++] = Key(key, KEYEVENTF_KEYUP);
        inputs[count++] = Key(modifier, KEYEVENTF_KEYUP);
        return SendInput((uint)count, inputs, sizeof(KEY_INPUT)) == count;
    }

    private static KEY_INPUT Key(int key, uint flags) => new() { type = INPUT_KEYBOARD, wVk = (ushort)key, dwFlags = flags };
}
