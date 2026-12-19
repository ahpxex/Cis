using Cis.Platform;

namespace Cis.UI;

// The user's settings of how input behaves, as the window's controls follow them.
public partial class Window
{
    /// <summary>
    /// The user's settings of how input behaves, which the window's controls follow: its application's
    /// (<see cref="Application.InputSettings"/>, tracked); for a window opened on a platform without one, the platform's
    /// as they are (<see cref="IPlatform.InputSettings"/>, which the system tells only to an application); before the
    /// window opens, <see cref="InputSettings.Default"/>.
    /// </summary>
    public InputSettings InputSettings => Application?.InputSettings ?? _platform?.InputSettings ?? InputSettings.Default;

    /// <summary><see cref="InputSettings"/>, untracked: for controls reading them as they act, each frame too (allocating nothing).</summary>
    internal InputSettings InputSettingsNow => Application?.InputSettingsNow ?? _platform?.InputSettings ?? InputSettings.Default;

    /// <summary>
    /// The user changed how input behaves: a frame is asked for, so what follows the settings at the start of each
    /// frame (a focused text box's caret, which may have stopped asking for frames when it stopped blinking) takes them.
    /// </summary>
    internal void OnInputSettingsChanged() => Ask("the user's input settings changed");

    /// <summary>
    /// Whether a press made at <paramref name="pressed"/> that is now at <paramref name="now"/> has moved past the user's
    /// drag threshold (<see cref="InputSettings.DragThreshold"/>): further than its width across or its height down, as
    /// the systems' own drag detection takes it.
    /// </summary>
    internal bool IsPastDragThreshold(Point pressed, Point now)
    {
        var threshold = InputSettingsNow.DragThreshold;
        return MathF.Abs(now.X - pressed.X) > threshold.Width || MathF.Abs(now.Y - pressed.Y) > threshold.Height;
    }
}
