using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Global shortcuts (<see cref="IGlobalShortcuts"/>) as Carbon's hot keys: <c>RegisterEventHotKey</c>, held as the
/// app's own (<c>kEventHotKeyExclusive</c>), heard by a handler on the application's event target, which AppKit's
/// event loop dispatches to. The system's own shortcuts (<c>CopySymbolicHotKeys</c>) are refused before registering,
/// as Carbon would take them too while the system kept answering them.
/// </summary>
/// <remarks>Constants are from the SDK's HIToolbox headers (CarbonEvents.h, CarbonEventsCore.h, Events.h).</remarks>
internal sealed unsafe partial class MacGlobalShortcuts : IGlobalShortcuts
{
    private const string HIToolbox = "/System/Library/Frameworks/Carbon.framework/Frameworks/HIToolbox.framework/HIToolbox";

    /// <summary>The signature of the app's hot key ids: <c>'Cis '</c>.</summary>
    internal const uint Signature = 0x43697320;

    // CarbonEvents.h, CarbonEventsCore.h.
    internal const uint EventClassKeyboard = 0x6B657962; // 'keyb'
    internal const uint EventHotKeyPressed = 5;
    internal const uint EventParamDirectObject = 0x2D2D2D2D; // '----'
    internal const uint TypeEventHotKeyID = 0x686B6964; // 'hkid'
    private const uint EventHotKeyExclusive = 1 << 0;
    private const int EventNotHandledErr = -9874;
    private const int EventHotKeyExistsErr = -9878;
    private const int EventHotKeyInvalidErr = -9879;

    // Events.h: the modifiers of a hot key, and those a symbolic hot key is compared by (it carries others, the
    // function key's among them).
    private const uint CmdKey = 1 << 8;
    private const uint ShiftKey = 1 << 9;
    private const uint OptionKey = 1 << 11;
    private const uint ControlKey = 1 << 12;
    private const uint ModifierKeys = CmdKey | ShiftKey | OptionKey | ControlKey;

    private readonly MacPlatform _platform;
    private readonly Dictionary<uint, Registration> _registrations = [];
    private GCHandle _self;
    private nint _handler;
    private uint _lastId;

    internal MacGlobalShortcuts(MacPlatform platform) => _platform = platform;

    public IGlobalShortcut? TryRegister(MenuShortcut shortcut, Action pressed, out GlobalShortcutStatus status, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(pressed);
        GlobalShortcutRules.Check(shortcut);
        _platform.Dispatcher.VerifyAccess();
        uint code;
        using (AutoreleasePool.Push()) code = SyntheticEvents.CodeInLayout(shortcut.Key);
        var modifiers = ModifiersOf(shortcut.Modifiers);
        foreach (var held in _registrations.Values)
        {
            if (held.Code == code && held.Modifiers == modifiers)
            {
                status = GlobalShortcutStatus.TakenByThisApp;
                return null;
            }
        }
        if (SystemHolds(code, modifiers))
        {
            status = GlobalShortcutStatus.TakenBySystem;
            return null;
        }
        Listen();
        var id = new EventHotKeyID { Signature = Signature, Id = ++_lastId };
        nint hotKey;
        var result = RegisterEventHotKey(code, modifiers, id, GetApplicationEventTarget(), EventHotKeyExclusive, &hotKey);
        switch (result)
        {
            case 0:
                break;
            case EventHotKeyExistsErr:
                status = GlobalShortcutStatus.TakenByAnotherApp;
                return null;
            case EventHotKeyInvalidErr:
                throw new ArgumentException($"macOS takes no hot key of {shortcut.Key} with {shortcut.Modifiers}.", nameof(shortcut));
            default:
                throw new InvalidOperationException($"macOS didn't register the hot key (OSStatus {result}).");
        }
        var registration = new Registration(this, shortcut, pressed, id.Id, code, modifiers, hotKey);
        _registrations.Add(id.Id, registration);
        status = GlobalShortcutStatus.Registered;
        return registration;
    }

    /// <summary>The hot key id <paramref name="shortcut"/>, one of this app's, is registered with: the tests send its events.</summary>
    internal static uint IdOf(IGlobalShortcut shortcut) => ((Registration)shortcut).Id;

    /// <summary>The Carbon modifiers of <paramref name="modifiers"/>.</summary>
    internal static uint ModifiersOf(KeyModifiers modifiers) =>
        ((modifiers & KeyModifiers.Meta) != 0 ? CmdKey : 0) |
        ((modifiers & KeyModifiers.Shift) != 0 ? ShiftKey : 0) |
        ((modifiers & KeyModifiers.Alt) != 0 ? OptionKey : 0) |
        ((modifiers & KeyModifiers.Control) != 0 ? ControlKey : 0);

    /// <summary>
    /// Whether one of the system's shortcuts, turned on, is the key <paramref name="code"/> with
    /// <paramref name="modifiers"/> (the Keyboard settings' Keyboard Shortcuts: Spotlight, input sources, screenshots,
    /// Mission Control...). A function key's is compared without the function modifier the system keeps with it.
    /// </summary>
    internal static bool SystemHolds(uint code, uint modifiers) => SystemShortcuts().Contains((code, modifiers));

    /// <summary>The system's shortcuts turned on, as Carbon has them: the key code and the modifier keys.</summary>
    internal static List<(uint Code, uint Modifiers)> SystemShortcuts()
    {
        var found = new List<(uint, uint)>();
        nint array;
        if (CopySymbolicHotKeys(&array) != 0 || array == 0) return found;
        var codeKey = CoreFoundation.CreateString("kHISymbolicHotKeyCode");
        var modifiersKey = CoreFoundation.CreateString("kHISymbolicHotKeyModifiers");
        var enabledKey = CoreFoundation.CreateString("kHISymbolicHotKeyEnabled");
        try
        {
            var count = CoreFoundation.CFArrayGetCount(array);
            for (nint i = 0; i < count; i++)
            {
                var entry = CoreFoundation.CFArrayGetValueAtIndex(array, i);
                var enabled = CFDictionaryGetValue(entry, enabledKey);
                if (enabled == 0 || Native.CFBooleanGetValue(enabled) == 0) continue;
                if (Number(CFDictionaryGetValue(entry, codeKey)) is { } code && Number(CFDictionaryGetValue(entry, modifiersKey)) is { } modifiers)
                    found.Add((code, modifiers & ModifierKeys));
            }
            return found;
        }
        finally
        {
            CoreFoundation.CFRelease(codeKey);
            CoreFoundation.CFRelease(modifiersKey);
            CoreFoundation.CFRelease(enabledKey);
            CoreFoundation.CFRelease(array);
        }
    }

    /// <summary>The value of a <c>CFNumber</c> as an unsigned integer; null for none or another type.</summary>
    private static uint? Number(nint number)
    {
        if (number == 0 || CoreFoundation.CFGetTypeID(number) != CoreFoundation.CFNumberGetTypeID()) return null;
        long value;
        // kCFNumberSInt64Type.
        return CoreFoundation.CFNumberGetValue(number, 4, &value) != 0 && value is >= 0 and <= uint.MaxValue ? (uint)value : null;
    }

    /// <summary>Installs the handler of the app's hot keys on the application's event target, once.</summary>
    private void Listen()
    {
        if (_handler != 0) return;
        _self = GCHandle.Alloc(this);
        var type = new EventTypeSpec { EventClass = EventClassKeyboard, EventKind = EventHotKeyPressed };
        nint handler;
        var result = InstallEventHandler(GetApplicationEventTarget(), &OnHotKey, 1, &type, GCHandle.ToIntPtr(_self), &handler);
        if (result != 0)
        {
            _self.Free();
            throw new InvalidOperationException($"macOS didn't take the app's hot key handler (OSStatus {result}).");
        }
        _handler = handler;
    }

    /// <summary>A hot key was pressed: the app's (by its signature) is told; any other goes on to other handlers.</summary>
    [UnmanagedCallersOnly]
    private static int OnHotKey(nint callRef, nint e, nint userData)
    {
        try
        {
            EventHotKeyID id;
            if (GetEventParameter(e, EventParamDirectObject, TypeEventHotKeyID, null, (nuint)sizeof(EventHotKeyID), null, &id) != 0 || id.Signature != Signature)
                return EventNotHandledErr;
            if (GCHandle.FromIntPtr(userData).Target is not MacGlobalShortcuts shortcuts) return EventNotHandledErr;
            return shortcuts.Pressed(id.Id) ? 0 : EventNotHandledErr;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    /// <summary>Tells the app its shortcut <paramref name="id"/> was pressed; false for one it no longer holds.</summary>
    private bool Pressed(uint id)
    {
        if (!_registrations.TryGetValue(id, out var registration)) return false;
        if (!_platform.Failed) registration.Pressed();
        return true;
    }

    /// <summary>Gives up every shortcut the app holds and the handler, as the run ends.</summary>
    internal void ReleaseAll()
    {
        foreach (var registration in _registrations.Values.ToArray()) registration.Dispose();
        if (_handler != 0)
        {
            _ = RemoveEventHandler(_handler);
            _handler = 0;
            _self.Free();
        }
    }

    private sealed class Registration(MacGlobalShortcuts owner, MenuShortcut shortcut, Action pressed, uint id, uint code, uint modifiers, nint hotKey) : IGlobalShortcut
    {
        private bool _disposed;

        public MenuShortcut Shortcut => shortcut;

        public Action Pressed => pressed;

        // The system takes no shortcut back that it gave.
        public event Action? Ended
        {
            add { }
            remove { }
        }

        public uint Id => id;

        public uint Code => code;

        public uint Modifiers => modifiers;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            owner._registrations.Remove(id);
            _ = UnregisterEventHotKey(hotKey);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EventHotKeyID
    {
        public uint Signature;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTypeSpec
    {
        public uint EventClass;
        public uint EventKind;
    }

    [LibraryImport(HIToolbox)]
    internal static partial nint GetApplicationEventTarget();

    [LibraryImport(HIToolbox)]
    private static partial int RegisterEventHotKey(uint code, uint modifiers, EventHotKeyID id, nint target, uint options, nint* hotKey);

    [LibraryImport(HIToolbox)]
    private static partial int UnregisterEventHotKey(nint hotKey);

    [LibraryImport(HIToolbox)]
    private static partial int InstallEventHandler(nint target, delegate* unmanaged<nint, nint, nint, int> handler, nuint typeCount, EventTypeSpec* types, nint userData, nint* handlerRef);

    [LibraryImport(HIToolbox)]
    private static partial int RemoveEventHandler(nint handlerRef);

    [LibraryImport(HIToolbox)]
    internal static partial int GetEventParameter(nint e, uint name, uint desiredType, uint* actualType, nuint bufferSize, nuint* actualSize, void* data);

    [LibraryImport(HIToolbox)]
    private static partial int CopySymbolicHotKeys(nint* array);

    [LibraryImport(Frameworks.CoreFoundation)]
    private static partial nint CFDictionaryGetValue(nint dictionary, nint key);
}
