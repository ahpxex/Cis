namespace Cis.Platform;

/// <summary>How strongly the app asks for the user's attention (<see cref="IAppTile.RequestAttention"/>).</summary>
public enum AttentionRequest : byte
{
    /// <summary>Something the user may want to look at: on macOS the Dock icon bounces once.</summary>
    Informational,

    /// <summary>Something the user has to deal with: on macOS the Dock icon bounces until the user brings the app forward.</summary>
    Critical,
}

/// <summary>How the progress over the app's icon shows (<see cref="IAppTile.ProgressState"/>).</summary>
public enum TileProgressState : byte
{
    /// <summary>The task goes on.</summary>
    Normal,

    /// <summary>It is paused: the bar is yellow.</summary>
    Paused,

    /// <summary>It stopped on an error: the bar is red.</summary>
    Error,

    /// <summary>It goes on, nobody knows how far: a bar without an amount shows, with or without a <see cref="IAppTile.Progress"/>.</summary>
    Indeterminate,
}

/// <summary>
/// The app's icon where the system shows the running app, and what it shows on it: the Dock on macOS (the taskbar on
/// Windows, the launcher on Linux, the home screen on phones). Called on the UI thread; what the app set there is
/// taken off when the platform stops.
/// </summary>
public interface IAppTile
{
    /// <summary>
    /// A few characters shown over a corner of the icon (on macOS, in a red badge): a count of what waits for the user,
    /// or null for none. Empty is none too.
    /// </summary>
    string? Badge { get; set; }

    /// <summary>
    /// How far a long task of the app is, from 0 to 1, shown as a bar over the icon; null for none (the default).
    /// Values outside 0 to 1 are clamped to it.
    /// </summary>
    /// <exception cref="ArgumentException">The value is NaN.</exception>
    double? Progress { get; set; }

    /// <summary>
    /// How the <see cref="Progress"/> shows; going on normally at first. <see cref="TileProgressState.Paused"/> and
    /// <see cref="TileProgressState.Error"/> color its bar, and show nothing without one. Linux docks know the amount
    /// alone: there every state shows as the normal one, and an indeterminate task without an amount not at all.
    /// </summary>
    TileProgressState ProgressState { get; set; }

    /// <summary>
    /// The app's own commands in the menu of its icon (on macOS, the Dock's menu: a secondary click or a long press on
    /// it), above the system's (Options, Show All Windows, Hide, Quit).
    /// </summary>
    INativeMenu Menu { get; }

    /// <summary>
    /// Asks for the user's attention while the app isn't in front (on macOS, the Dock icon bounces); nothing while it
    /// is. The request ends once the user brings the app forward, or when what this returns is disposed.
    /// </summary>
    IDisposable RequestAttention(AttentionRequest request);
}
