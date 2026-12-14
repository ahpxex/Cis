using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// What an element drags when the user drags it (<see cref="Element.DragSource"/>): what other apps and this one read
/// of it, the app's own object for this app's drops, what a drop may do there, and what to do once it is dropped.
/// </summary>
public sealed record DragData
{
    /// <summary>
    /// What the drag carries to any app (text, a link, files, the app's own kinds): what a text editor, the Finder or
    /// another copy of the app reads of it. Null when it carries only <see cref="LocalData"/> and stays within the app.
    /// </summary>
    public ClipboardContent? Content { get; init; }

    /// <summary>The app's own object, as it is, which only this app's drops see (<see cref="DragEventArgs.LocalData"/>): a list's item being moved.</summary>
    public object? LocalData { get; init; }

    /// <summary>What a drop in another app may do: a copy (the default); <see cref="DropEffects.None"/> keeps it within this app.</summary>
    public DropEffects Allowed { get; init; } = DropEffects.Copy;

    /// <summary>What a drop in this app may do: a copy or a move (the default).</summary>
    public DropEffects AllowedWithin { get; init; } = DropEffects.Copy | DropEffects.Move;

    /// <summary>
    /// Called once the drag ended, with what the drop did (<see cref="DropEffects.None"/>: given up or refused); a
    /// <see cref="DropEffects.Move"/> to another place asks the source to take away what moved, unless the drop did it.
    /// </summary>
    public Action<DropEffects>? Completed { get; init; }
}
