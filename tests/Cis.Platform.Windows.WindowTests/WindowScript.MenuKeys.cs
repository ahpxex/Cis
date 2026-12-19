using System.Runtime.InteropServices;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Alt and F10, which on Windows are the keys of the menus an app draws in its windows (the platform's
/// <see cref="IPlatform.MenuBarInWindows"/>): through the message loop, as the system posts them, a key the handler used
/// with Alt is never a mnemonic for the system (its <c>WM_SYSCHAR</c> goes no further, so no menu is asked for and
/// nothing beeps), Alt or F10 alone opens no menu loop of the system's whether the handler uses it or not, Alt and
/// Space the handler leaves still asks for the window's system menu, and keys let go inside the system's loop go up for
/// the handler as it ends.
/// </summary>
/// <remarks>
/// The window's procedure is wrapped for the step, so what the system sends the window on the keys' account is seen
/// before the backend sees it: the system menu asked for is answered there, as its loop would hold the script.
/// </remarks>
internal sealed partial class WindowScript
{
    private const int VK_F = 0x46;
    private const int VK_F10 = 0x79;
    private const int GWLP_WNDPROC = -4;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const nuint SC_KEYMENU = 0xF100;

    private static nint s_backendProc;
    private static readonly List<string> s_systemMessages = new();

    [UnmanagedCallersOnly]
    private static nint SeeingSystemMessages(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        try
        {
            switch (message)
            {
                case WM_SYSCHAR:
                    s_systemMessages.Add($"WM_SYSCHAR '{(char)wParam}'");
                    break;
                case WM_ENTERMENULOOP:
                    // A menu loop would hold the script: it is ended as it starts, having been seen.
                    s_systemMessages.Add("menu loop");
                    _ = Native.EndMenu();
                    break;
                case WM_SYSCOMMAND when (wParam & 0xFFF0) == SC_KEYMENU:
                    s_systemMessages.Add(lParam == 0 ? "SC_KEYMENU" : $"SC_KEYMENU '{(char)lParam}'");
                    // The system menu a key asks for is the system's to open: that it was asked for is enough.
                    if (lParam != 0) return 0;
                    break;
            }
            return Native.CallWindowProcW(s_backendProc, hwnd, message, wParam, lParam);
        }
        catch (Exception e)
        {
            s_systemMessages.Add($"threw {e.GetType().Name}: {e.Message}");
            return 0;
        }
    }

    private async Task AltAndF10()
    {
        Step("Alt and F10");
        _useKeys = true;
        s_backendProc = Native.SetWindowLongPtrW(Hwnd, GWLP_WNDPROC, SeeingSystemMessagesProc());
        try
        {
            // Alt and F, which the handler uses (a menu's access key).
            var seen = await WithAlt(VK_F, 0x21);
            Check(seen.SequenceEqual(["WM_SYSCHAR 'f'"]), $"Alt and a key the handler used is no mnemonic for the system: {Describe(seen)}");

            // Alt and Space the handler leaves: the window's system menu.
            _useKeys = false;
            seen = await WithAlt(VK_SPACE, 0x39);
            Check(seen.Contains("SC_KEYMENU ' '") && !seen.Contains("menu loop"), $"Alt and Space the handler leaves asks for the system menu: {Describe(seen)}");

            // Alt alone and F10 alone, left by the handler and used by it: no menu loop of the system's either way.
            seen = await Alone(VK_MENU, 0x38);
            Check(!seen.Contains("menu loop"), $"Alt alone the handler leaves opens no menu of the system's: {Describe(seen)}");
            seen = await Alone(VK_F10, 0x44);
            Check(!seen.Contains("menu loop"), $"F10 alone the handler leaves opens no menu of the system's: {Describe(seen)}");
            _useKeys = true;
            seen = await Alone(VK_MENU, 0x38);
            Check(seen.Count == 0, $"Alt alone the handler uses goes no further: {Describe(seen)}");
            seen = await Alone(VK_F10, 0x44);
            Check(seen.Count == 0, $"F10 alone the handler uses goes no further: {Describe(seen)}");

            // Alt let go inside the window menu's loop (Alt and Space open it), whose release the loop takes: as the
            // loop ends the handler is told Alt went up, so nothing holds Alt down for it; a key still down stays down.
            _keys.Clear();
            using (Holding(VK_MENU, VK_LMENU, VK_SHIFT, VK_LSHIFT))
            {
                SendKey(WM_SYSKEYDOWN, VK_MENU, 0x38);
                SendKey(WM_KEYDOWN, VK_SHIFT, 0x2A);
            }
            using (Holding(VK_SHIFT, VK_LSHIFT)) SendMessageW(Hwnd, WM_EXITMENULOOP, 0, 0);
            // (Keys earlier steps sent down alone go up with it: they aren't down either.)
            var ups = _keys.Where(k => k.Kind == KeyEventKind.Up).Select(k => k.Key).ToList();
            Check(ups.Contains(Key.AltLeft) && !ups.Contains(Key.ShiftLeft),
                $"Alt let go in the window menu's loop goes up for the handler as the loop ends, Shift still held doesn't: {string.Join(", ", _keys)}");
            SendKey(WM_KEYUP, VK_SHIFT, 0x2A);
        }
        finally
        {
            _ = Native.SetWindowLongPtrW(Hwnd, GWLP_WNDPROC, s_backendProc);
            _useKeys = true;
        }
    }

    private static unsafe nint SeeingSystemMessagesProc() => (nint)(delegate* unmanaged<nint, uint, nuint, nint, nint>)&SeeingSystemMessages;

    private static string Describe(List<string> messages) => messages.Count == 0 ? "nothing" : string.Join(", ", messages);

    /// <summary>
    /// Posts Alt held with <paramref name="vk"/> pressed and released, as the system posts them (system keys, with the
    /// context bit saying Alt is down), and gives what the window was sent on their account.
    /// </summary>
    private async Task<List<string>> WithAlt(int vk, int scan)
    {
        s_systemMessages.Clear();
        _keys.Clear();
        using (Holding(VK_MENU, VK_LMENU))
        {
            _ = PostMessageW(Hwnd, WM_SYSKEYDOWN, VK_MENU, KeyParam(0x38) | AltContext);
            _ = PostMessageW(Hwnd, WM_SYSKEYDOWN, (nuint)vk, KeyParam(scan) | AltContext);
            // The key's character, which the loop posts as it translates the key, comes before the key's release, as
            // it does from the keyboard (whose keys come after anything posted); posted at once, the release would
            // come first.
            await Until(() => s_systemMessages.Exists(m => m.StartsWith("WM_SYSCHAR", StringComparison.Ordinal)));
            await Delay(TimeSpan.FromMilliseconds(100));
            _ = PostMessageW(Hwnd, WM_SYSKEYUP, (nuint)vk, KeyParam(scan, up: true) | AltContext);
            await Until(() => _keys.Exists(k => k.Kind == KeyEventKind.Up));
        }
        _ = PostMessageW(Hwnd, WM_KEYUP, VK_MENU, KeyParam(0x38, up: true));
        await Until(() => _keys.Count(k => k.Kind == KeyEventKind.Up) == 2);
        await Delay(TimeSpan.FromMilliseconds(100));
        return [.. s_systemMessages];
    }

    /// <summary>Posts <paramref name="vk"/> (Alt or F10, system keys both) pressed and released alone, and gives what the window was sent on their account.</summary>
    private async Task<List<string>> Alone(int vk, int scan)
    {
        s_systemMessages.Clear();
        _keys.Clear();
        var alt = vk == VK_MENU ? AltContext : 0;
        using (vk == VK_MENU ? Holding(VK_MENU, VK_LMENU) : null)
        {
            _ = PostMessageW(Hwnd, WM_SYSKEYDOWN, (nuint)vk, KeyParam(scan) | alt);
            await Until(() => _keys.Count > 0);
        }
        _ = PostMessageW(Hwnd, WM_SYSKEYUP, (nuint)vk, KeyParam(scan, up: true));
        await Until(() => _keys.Exists(k => k.Kind == KeyEventKind.Up));
        await Delay(TimeSpan.FromMilliseconds(100));
        return [.. s_systemMessages];
    }

    /// <summary>A key message's context bit: Alt is down.</summary>
    private const nint AltContext = 1 << 29;
}
