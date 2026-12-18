using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Global shortcuts as Windows' hot keys: one held is pressed through the system's input (the keys go to no other app,
/// as the app holds them) and by its message, once each; held already by the app, by another holder of the keys, or by
/// the system (the Windows key's shortcuts Explorer holds, F12), it isn't held again, and given up it is free again.
/// </summary>
internal sealed partial class WindowScript
{
    private async Task GlobalShortcuts()
    {
        Step("global shortcuts");
        var platform = (WinPlatform)_platform!;
        var shortcuts = platform.GlobalShortcuts;
        var shortcut = new MenuShortcut(Key.K, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift);
        var presses = 0;
        var held = shortcuts.TryRegister(shortcut, () => presses++, out var status);
        Check(held is not null && status == GlobalShortcutStatus.Registered, $"Control+Alt+Shift+K is held: {status}");
        if (held is null)
        {
            NotChecked("pressing a global shortcut: Control+Alt+Shift+K is held by another app here");
            return;
        }
        try
        {
            Check(shortcuts.TryRegister(shortcut, () => { }, out var again) is null && again == GlobalShortcutStatus.TakenByThisApp, $"held again, it is the app's already: {again}");
            const ushort Control = 0x11, Alt = 0x12, Shift = 0x10, K = 0x4B;
            Check(Native.KeysPressed(Control, Alt, Shift, K), "the keys went into the input stream");
            await Until(() => presses > 0);
            Check(presses == 1, $"pressed with the keyboard, its action ran once: {presses}");
            _ = SendMessageW(platform.HiddenWindow, WM_HOTKEY, (nuint)WinGlobalShortcuts.IdOf(held), 0);
            Check(presses == 2, $"and once for Windows' message: {presses}");

            // Held by another: the keys registered to the UI thread itself, apart from the platform.
            var other = new MenuShortcut(Key.J, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift);
            if (RegisterHotKey(0, 0xB000, MOD_CONTROL | MOD_ALT | MOD_SHIFT, 0x4A) != 0)
            {
                try
                {
                    Check(shortcuts.TryRegister(other, () => { }, out var taken) is null && taken == GlobalShortcutStatus.TakenByAnotherApp,
                        $"keys another holds aren't held: {taken}");
                }
                finally
                {
                    _ = UnregisterHotKey(0, 0xB000);
                }
            }
            else
            {
                NotChecked("keys held by another: Control+Alt+Shift+J couldn't be held here to try");
            }

            var explorer = shortcuts.TryRegister(new MenuShortcut(Key.E, KeyModifiers.Meta), () => { }, out var system);
            if (explorer is null)
            {
                Check(system == GlobalShortcutStatus.TakenBySystem, $"Win+E, Explorer's, is the system's: {system}");
            }
            else
            {
                explorer.Dispose();
                NotChecked("the system's shortcuts: Win+E was free here (no Explorer)");
            }
            Check(shortcuts.TryRegister(new MenuShortcut(Key.F12, KeyModifiers.None), () => { }, out var debugger) is null && debugger == GlobalShortcutStatus.TakenBySystem,
                $"F12 is the system's, kept for the debugger: {debugger}");
            var refused = false;
            try
            {
                _ = shortcuts.TryRegister(new MenuShortcut(Key.K, KeyModifiers.Shift), () => { }, out _);
            }
            catch (ArgumentException)
            {
                refused = true;
            }
            Check(refused, "Shift+K can't be a global shortcut: the key types in every app");

            var id = WinGlobalShortcuts.IdOf(held);
            held.Dispose();
            held.Dispose();
            _ = SendMessageW(platform.HiddenWindow, WM_HOTKEY, (nuint)id, 0);
            Check(presses == 2, $"given up, its message runs nothing: {presses}");
            using var free = shortcuts.TryRegister(shortcut, () => { }, out var freed);
            Check(free is not null && freed == GlobalShortcutStatus.Registered, $"and the keys are free to hold again: {freed}");
        }
        finally
        {
            held.Dispose();
        }
    }
}
