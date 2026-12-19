using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    // Shortcuts nobody uses: all four modifiers with a key few keyboards have.
    private const KeyModifiers AllFour = KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Meta;
    private static readonly MenuShortcut s_testShortcut = new(Key.F19, AllFour);
    private static readonly MenuShortcut s_heldElsewhere = new(Key.F18, AllFour);

    /// <summary>
    /// Global shortcuts as Carbon's hot keys: registered and refused (held by the app, by the system's own shortcuts,
    /// by another process holding one exclusively), heard through the handler on the application's event target as
    /// the system sends it (a hot key event made here and sent to that target: pressing the keys for real would reach
    /// the user's apps too), and given up.
    /// </summary>
    private async Task GlobalShortcuts()
    {
        Step("global shortcuts");
        var shortcuts = (MacGlobalShortcuts)_platform!.GlobalShortcuts!;
        var pressed = 0;
        var held = shortcuts.TryRegister(s_testShortcut, () => pressed++, out var status);
        Check(held is not null && status == GlobalShortcutStatus.Registered, $"a shortcut is registered: {status}");
        if (held is null) return;
        Check(shortcuts.TryRegister(s_testShortcut, () => { }, out status) is null && status == GlobalShortcutStatus.TakenByThisApp,
            $"registering it again is refused as the app's: {status}");

        // Pressed: the system sends the hot key event to the application's target, which hands it to the app.
        var id = MacGlobalShortcuts.IdOf(held);
        Check(SendHotKey(MacGlobalShortcuts.Signature, id) == 0 && pressed == 1, $"pressing it calls the app: {pressed} time(s)");
        Check(SendHotKey(0x41424344, id) != 0 && pressed == 1, "another signature's hot key goes on to other handlers");
        held.Dispose();
        held.Dispose();
        Check(SendHotKey(MacGlobalShortcuts.Signature, id) != 0 && pressed == 1, "once given up, it isn't heard");
        held = shortcuts.TryRegister(s_testShortcut, () => pressed++, out status);
        Check(held is not null && status == GlobalShortcutStatus.Registered, $"and can be registered again: {status}");
        held?.Dispose();

        // The system's own: one of those turned on, as the app would name it.
        if (SystemShortcutAsKeys() is { } system)
        {
            Check(shortcuts.TryRegister(system, () => { }, out status) is null && status == GlobalShortcutStatus.TakenBySystem,
                $"the system's {system} is refused as the system's: {status}");
        }
        else
        {
            NotChecked("refusing one of the system's shortcuts: none of those turned on here is a key with Command, Control or Option");
        }

        // Another process holding one as its own.
        await HeldByAnotherProcess(shortcuts);
    }

    /// <summary>Sends a hot key pressed event of <paramref name="signature"/> and <paramref name="id"/> to the application's target.</summary>
    private static unsafe int SendHotKey(uint signature, uint id)
    {
        nint e;
        if (MacCreateEvent(0, MacGlobalShortcuts.EventClassKeyboard, MacGlobalShortcuts.EventHotKeyPressed, 0, 0, &e) != 0) return -1;
        try
        {
            var hotKey = new MacGlobalShortcuts.EventHotKeyID { Signature = signature, Id = id };
            var set = SetEventParameter(e, MacGlobalShortcuts.EventParamDirectObject, MacGlobalShortcuts.TypeEventHotKeyID, (nuint)sizeof(MacGlobalShortcuts.EventHotKeyID), &hotKey);
            return set != 0 ? set : SendEventToEventTarget(e, MacGlobalShortcuts.GetApplicationEventTarget());
        }
        finally
        {
            ReleaseEvent(e);
        }
    }

    /// <summary>One of the system's shortcuts turned on, as a key and modifiers; null when none can be named so.</summary>
    private static MenuShortcut? SystemShortcutAsKeys()
    {
        foreach (var (code, modifiers) in MacGlobalShortcuts.SystemShortcuts())
        {
            var key = KeyCodes.Physical((ushort)code);
            if (key == Key.Unidentified || LayoutKeys.TypesCharacter(key)) continue;
            var keys = new MenuShortcut(key, ModifiersOf(modifiers));
            if (MacGlobalShortcuts.ModifiersOf(keys.Modifiers) != modifiers) continue;
            try
            {
                GlobalShortcutRules.Check(keys);
                return keys;
            }
            catch (ArgumentException)
            {
            }
        }
        return null;
    }

    private static KeyModifiers ModifiersOf(uint carbon) =>
        ((carbon & (1 << 8)) != 0 ? KeyModifiers.Meta : 0) |
        ((carbon & (1 << 9)) != 0 ? KeyModifiers.Shift : 0) |
        ((carbon & (1 << 11)) != 0 ? KeyModifiers.Alt : 0) |
        ((carbon & (1 << 12)) != 0 ? KeyModifiers.Control : 0);

    /// <summary>
    /// Runs this program again to hold <see cref="s_heldElsewhere"/> as its own (<see cref="HoldHotKey"/>): the app
    /// can't register it then, and can once that process gave it up.
    /// </summary>
    private async Task HeldByAnotherProcess(MacGlobalShortcuts shortcuts)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        // Under the dotnet host the program is its first argument.
        if (System.IO.Path.GetFileNameWithoutExtension(Environment.ProcessPath!) == "dotnet") start.ArgumentList.Add(typeof(WindowScript).Assembly.Location);
        start.ArgumentList.Add(HoldHotKeyArgument);
        start.ArgumentList.Add(KeyCodes.CodeOf(s_heldElsewhere.Key).ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(MacGlobalShortcuts.ModifiersOf(s_heldElsewhere.Modifiers).ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var holder = Process.Start(start)!;
        try
        {
            var said = holder.StandardOutput.ReadLineAsync();
            if (await Task.WhenAny(said, Task.Delay(TimeSpan.FromSeconds(20))) != said || await said != "held")
            {
                Check(false, $"another process holds a shortcut: it said {(said.IsCompleted ? said.Result : "nothing in 20 s")}");
                return;
            }
            Check(shortcuts.TryRegister(s_heldElsewhere, () => { }, out var status) is null && status == GlobalShortcutStatus.TakenByAnotherApp,
                $"one another process holds is refused as another app's: {status}");
            holder.StandardInput.Close();
            await holder.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            var held = shortcuts.TryRegister(s_heldElsewhere, () => { }, out status);
            Check(held is not null && status == GlobalShortcutStatus.Registered, $"once that process gave it up, the app registers it: {status}");
            held?.Dispose();
        }
        finally
        {
            if (!holder.HasExited) holder.Kill();
        }
    }

    /// <summary>The argument that has this program hold a hot key for <see cref="HeldByAnotherProcess"/>.</summary>
    internal const string HoldHotKeyArgument = "--hold-hot-key";

    /// <summary>
    /// Holds the hot key <paramref name="code"/> with <paramref name="modifiers"/> as this process's own, says "held",
    /// and gives it up when standard input closes: another app, for the window tests.
    /// </summary>
    internal static unsafe int HoldHotKey(uint code, uint modifiers)
    {
        nint hotKey;
        var id = new MacGlobalShortcuts.EventHotKeyID { Signature = 0x54455354, Id = 1 };
        var result = RegisterEventHotKey(code, modifiers, id, MacGlobalShortcuts.GetApplicationEventTarget(), 1, &hotKey);
        if (result != 0)
        {
            Console.WriteLine($"not held: {result}");
            return 1;
        }
        Console.WriteLine("held");
        _ = Console.In.ReadToEnd();
        _ = UnregisterEventHotKey(hotKey);
        return 0;
    }

    private const string HIToolbox = "/System/Library/Frameworks/Carbon.framework/Frameworks/HIToolbox.framework/HIToolbox";

    // MacCreateEvent is the header's name for it.
    [LibraryImport(HIToolbox, EntryPoint = "CreateEvent")]
    private static unsafe partial int MacCreateEvent(nint allocator, uint eventClass, uint kind, double when, uint attributes, nint* e);

    [LibraryImport(HIToolbox)]
    private static unsafe partial int SetEventParameter(nint e, uint name, uint type, nuint size, void* data);

    [LibraryImport(HIToolbox)]
    private static partial int SendEventToEventTarget(nint e, nint target);

    [LibraryImport(HIToolbox)]
    private static partial void ReleaseEvent(nint e);

    [LibraryImport(HIToolbox)]
    private static unsafe partial int RegisterEventHotKey(uint code, uint modifiers, MacGlobalShortcuts.EventHotKeyID id, nint target, uint options, nint* hotKey);

    [LibraryImport(HIToolbox)]
    private static partial int UnregisterEventHotKey(nint hotKey);
}
