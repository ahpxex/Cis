namespace Cis.Platform;

/// <summary>What a drag over a view did (<see cref="DragEvent.Kind"/>).</summary>
public enum DragEventKind : byte
{
    /// <summary>It came over the view, or moved (or rested) over it.</summary>
    Over,

    /// <summary>It left the view, or was given up over it, without being dropped there.</summary>
    Leave,

    /// <summary>It was dropped on the view; <see cref="DragEvent.Files"/> holds what it carries.</summary>
    Drop,
}

/// <summary>What a drop does with what is dragged: the source says which it allows, the target which it does.</summary>
[Flags]
public enum DropEffects : byte
{
    None = 0,

    /// <summary>The target makes a copy; the source keeps what it has.</summary>
    Copy = 1 << 0,

    /// <summary>The target refers to it where it is (an alias, a link).</summary>
    Link = 1 << 1,

    /// <summary>The target takes it, and it goes from the source.</summary>
    Move = 1 << 2,
}

/// <summary>
/// A drag of files from another app (or from this one, through the system) over a view. While it is over the view
/// only where it is and what the source allows are known; the files are read once it is dropped (on some systems only
/// then can they be), and handed over in <see cref="Files"/>.
/// </summary>
/// <remarks>
/// Only files on disk are dragged in (file URLs, as the Finder drags them); files an app promises to write once dropped
/// (as Mail and Photos drag theirs) and dragged text or images are not.
/// </remarks>
public readonly struct DragEvent
{
    public DragEvent(DragEventKind kind, Point position, DropEffects allowed, KeyModifiers modifiers, IReadOnlyList<PickedFile>? files = null)
    {
        if (files is { Count: > 0 } && kind != DragEventKind.Drop) throw new ArgumentException("A drag carries its files only once it is dropped.", nameof(files));
        Kind = kind;
        Position = position;
        Allowed = allowed;
        Modifiers = modifiers;
        Files = files ?? [];
    }

    public DragEventKind Kind { get; }

    /// <summary>Where the drag is, in the view's coordinates; for a <see cref="DragEventKind.Leave"/>, where it was last.</summary>
    public Point Position { get; }

    /// <summary>What the source lets a drop do, as the user's modifier keys narrowed it (Option asks for a copy on a Mac).</summary>
    public DropEffects Allowed { get; }

    /// <summary>The modifier keys held.</summary>
    public KeyModifiers Modifiers { get; }

    /// <summary>The files dropped, in the order the source gave them: for a <see cref="DragEventKind.Drop"/>, empty otherwise.</summary>
    public IReadOnlyList<PickedFile> Files { get; }
}
