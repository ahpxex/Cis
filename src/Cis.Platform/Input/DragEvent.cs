using Cis.Graphics;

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
/// A drag over a view: from another app, from the file manager, or from this app (<see cref="IPlatformView.StartDrag"/>).
/// While it is over the view only where it is, what the source allows and the kinds it carries are known; what it
/// carries is read once it is dropped (on some systems only then can it be), and handed over in <see cref="Content"/>.
/// </summary>
/// <remarks>
/// A drag over the view comes as often as the pointer moves, so nothing about it is made anew each time: the kinds and
/// the app's types it carries are the drag's own, the same each time.
/// Only files on disk come as files (file URLs, as the Finder drags them); files an app promises to write once dropped
/// (as Mail and Photos drag theirs) don't. The app's own kinds of data come only when registered
/// (<see cref="IPlatform.RegisterDataTypes"/>), or when the drag started in this app.
/// </remarks>
public readonly struct DragEvent
{
    public DragEvent(DragEventKind kind, Point position, DropEffects allowed, KeyModifiers modifiers, ClipboardFormats formats = ClipboardFormats.None,
        IReadOnlyList<string>? dataTypes = null, ClipboardContent? content = null, object? localData = null)
    {
        if (content is not null && kind != DragEventKind.Drop) throw new ArgumentException("A drag carries its content only once it is dropped.", nameof(content));
        Kind = kind;
        Position = position;
        Allowed = allowed;
        Modifiers = modifiers;
        Formats = formats;
        DataTypes = dataTypes ?? [];
        Content = content;
        LocalData = localData;
    }

    /// <summary>A drag of files, as the file manager drags them: <paramref name="paths"/> (full paths) come once dropped.</summary>
    public static DragEvent OfFiles(DragEventKind kind, Point position, DropEffects allowed, KeyModifiers modifiers, IReadOnlyList<string>? paths = null) =>
        new(kind, position, allowed, modifiers, ClipboardFormats.Files, null,
            kind == DragEventKind.Drop ? new ClipboardContent { Files = [.. paths ?? []] } : null);

    public DragEventKind Kind { get; }

    /// <summary>Where the drag is, in the view's coordinates; for a <see cref="DragEventKind.Leave"/>, where it was last.</summary>
    public Point Position { get; }

    /// <summary>What the source lets a drop do, as the user's modifier keys narrowed it (Option asks for a copy on a Mac).</summary>
    public DropEffects Allowed { get; }

    /// <summary>The modifier keys held.</summary>
    public KeyModifiers Modifiers { get; }

    /// <summary>The standard kinds the drag carries, known while it is over the view.</summary>
    public ClipboardFormats Formats { get; }

    /// <summary>The app's own kinds of data the drag carries (<see cref="ClipboardContent.Data"/>), by type identifier.</summary>
    public IReadOnlyList<string> DataTypes { get; }

    /// <summary>What the drag carries: for a <see cref="DragEventKind.Drop"/>, read as it is dropped; null otherwise.</summary>
    public ClipboardContent? Content { get; }

    /// <summary>
    /// The app's own object the drag carries, when it started in this app (<see cref="DragStart.LocalData"/>): as it
    /// moves and when dropped; null for a drag from elsewhere.
    /// </summary>
    public object? LocalData { get; }

    /// <summary>The files dropped, in the order the source gave them: for a <see cref="DragEventKind.Drop"/>, empty otherwise.</summary>
    public IReadOnlyList<PickedFile> Files => Content is { Files.Count: > 0 } content ? [.. content.Files.Select(f => new PickedFile(f))] : [];

    /// <summary>Whether the drag carries data of the app's own <paramref name="type"/>.</summary>
    public bool HasData(string type)
    {
        foreach (var each in DataTypes)
        {
            if (each == type) return true;
        }
        return false;
    }
}

/// <summary>
/// A drag the app starts from a view (<see cref="IPlatformView.StartDrag"/>): what it carries to other apps and to
/// this one, what a drop may do there, and its image.
/// </summary>
public sealed record DragStart
{
    /// <summary>What the drag carries, to any app; null when it carries only <see cref="LocalData"/>, within this one.</summary>
    public ClipboardContent? Content { get; init; }

    /// <summary>
    /// The app's own object, which only drops in this app see (<see cref="DragEvent.LocalData"/>), as it is: a list's
    /// item being moved, say. Null for none.
    /// </summary>
    public object? LocalData { get; init; }

    /// <summary>What a drop in another app may do; <see cref="DropEffects.None"/> keeps the drag within this one.</summary>
    public DropEffects Allowed { get; init; } = DropEffects.Copy;

    /// <summary>What a drop in this app may do.</summary>
    public DropEffects AllowedWithin { get; init; } = DropEffects.Copy | DropEffects.Move;

    /// <summary>
    /// Where the dragged image is as the drag starts, in the view's coordinates (what is dragged, usually): the
    /// pointer keeps its place in it as it moves.
    /// </summary>
    public required Rect ImageBounds { get; init; }

    /// <summary>The image dragged, drawn into <see cref="ImageBounds"/>; null to give it a moment later (<see cref="IDragSession.SetImage"/>).</summary>
    public Bitmap? Image { get; init; }

    /// <summary>Checks the drag carries something, allows something, and has room for its image.</summary>
    /// <exception cref="ArgumentException">It doesn't.</exception>
    public void Validate()
    {
        if (Content is null && LocalData is null) throw new ArgumentException("A drag carries content, or the app's own object, or both.");
        Content?.Validate();
        if (Content is null && Allowed != DropEffects.None) throw new ArgumentException("A drag carrying only the app's own object stays within the app: allow nothing outside it.");
        if ((Allowed | AllowedWithin) == DropEffects.None) throw new ArgumentException("A drag allows a drop to do something somewhere.");
        if (!(ImageBounds.Width > 0 && ImageBounds.Height > 0)) throw new ArgumentException($"The drag's image has an area, not {ImageBounds}.");
    }
}

/// <summary>A drag the app started (<see cref="IPlatformView.StartDrag"/>), until it is dropped or given up.</summary>
public interface IDragSession
{
    /// <summary>
    /// What the drop did, as the target answered: <see cref="DropEffects.None"/> when it was given up or refused (a
    /// <see cref="DropEffects.Move"/> asks the source to take away what moved). Completes in work posted to the UI
    /// thread.
    /// </summary>
    Task<DropEffects> Completion { get; }

    /// <summary>Shows <paramref name="image"/> as what is dragged, in place of what was, at the start's <see cref="DragStart.ImageBounds"/> size.</summary>
    void SetImage(Bitmap image);
}
