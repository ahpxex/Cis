namespace Cis.Platform.Linux;

/// <summary>What the <see cref="AtspiBridge"/> needs of the application: its name, its windows and the clipboard.</summary>
internal interface IAtspiApplication
{
    /// <summary>The application's name, as assistive technology lists it among the desktop's.</summary>
    string Name { get; }

    /// <summary>The open windows, in the order they opened.</summary>
    IReadOnlyList<IAtspiWindow> Windows { get; }

    /// <summary>The clipboard text is copied to and pasted from on assistive technology's behalf; null when there is none.</summary>
    IClipboard? Clipboard { get; }

    /// <summary>Whether the application runs: once it failed, nothing of it is read or told.</summary>
    bool IsRunning { get; }
}

/// <summary>What the <see cref="AtspiBridge"/> needs of a window: its title, size, state and the handler's tree.</summary>
internal interface IAtspiWindow
{
    /// <summary>Whether the window is still open; a closed one is gone for assistive technology.</summary>
    bool IsOpen { get; }

    string Title { get; }

    /// <summary>The window's content size, in logical units: its accessible nodes' bounds are within it.</summary>
    Size Size { get; }

    /// <summary>Whether the window is on the screen: mapped, not hidden.</summary>
    bool IsShown { get; }

    /// <summary>Whether the window has the keyboard, so the node focused in it has the user's focus.</summary>
    bool IsActive { get; }

    /// <summary>Whether the user can resize the window.</summary>
    bool IsResizable { get; }

    /// <summary>The handler's tree, or null.</summary>
    IAccessibilityTree? Tree { get; }
}
