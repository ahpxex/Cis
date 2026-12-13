namespace Cis.Platform.Headless;

/// <summary>
/// A drag of files over a headless view, as another app makes one (<see cref="HeadlessView.DragFiles"/>): it moves over
/// the view, then is dropped there or leaves. Each step gives the handler's answer, as the system shows it to the user.
/// </summary>
public sealed class HeadlessDrag
{
    private readonly HeadlessView _view;
    private readonly PickedFile[] _files;
    private Point? _at;

    internal HeadlessDrag(HeadlessView view, PickedFile[] files, DropEffects allowed)
    {
        _view = view;
        _files = files;
        Allowed = allowed;
    }

    /// <summary>What the source allows a drop to do.</summary>
    public DropEffects Allowed { get; }

    /// <summary>The handler's last answer: what a drop where the drag is would do, or (once dropped) did.</summary>
    public DropEffects Effect { get; private set; }

    /// <summary>Whether it was dropped or left; it does nothing more.</summary>
    public bool IsOver { get; private set; }

    /// <summary>Moves the drag to <paramref name="at"/> over the view (coming over it the first time); gives what a drop there would do.</summary>
    public DropEffects MoveTo(Point at, KeyModifiers modifiers = KeyModifiers.None)
    {
        ThrowIfOver();
        _at = at;
        return Effect = _view.SendDrag(new DragEvent(DragEventKind.Over, at, Allowed, modifiers));
    }

    /// <summary>Drops the files where the drag is; gives what the drop did (<see cref="DropEffects.None"/>: refused).</summary>
    public DropEffects Drop(KeyModifiers modifiers = KeyModifiers.None)
    {
        var at = _at ?? throw new InvalidOperationException("A drag is dropped where it is over the view: move it there first.");
        ThrowIfOver();
        IsOver = true;
        return Effect = _view.SendDrag(new DragEvent(DragEventKind.Drop, at, Allowed, modifiers, _files));
    }

    /// <summary>Takes the drag off the view, or gives it up there, without dropping it.</summary>
    public void Leave()
    {
        ThrowIfOver();
        IsOver = true;
        Effect = DropEffects.None;
        if (_at is { } at) _view.SendDrag(new DragEvent(DragEventKind.Leave, at, Allowed, KeyModifiers.None));
    }

    private void ThrowIfOver()
    {
        if (IsOver) throw new InvalidOperationException("The drag was already dropped or left.");
    }
}
