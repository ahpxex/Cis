using Cis.Graphics;

namespace Cis.Platform.Headless;

/// <summary>
/// A drag over a headless view as another app makes one (<see cref="HeadlessView.DragContent"/>,
/// <see cref="HeadlessView.DragFiles"/>): it moves over the view, then is dropped there or leaves. Each step gives the
/// handler's answer, as the system shows it to the user.
/// </summary>
/// <remarks>
/// As the system does, a drag that carries only the app's own kinds of data none of which the app registered
/// (<see cref="IPlatform.RegisterDataTypes"/>) doesn't come to the view at all: each step answers
/// <see cref="DropEffects.None"/> without asking it.
/// </remarks>
public sealed class HeadlessDrag
{
    private readonly HeadlessView _view;
    private readonly ClipboardContent _content;
    private readonly string[] _dataTypes;
    private readonly bool _comes;
    private Point? _at;

    internal HeadlessDrag(HeadlessView view, ClipboardContent content, DropEffects allowed, IReadOnlySet<string> registered)
    {
        _view = view;
        _content = content;
        Allowed = allowed;
        // The views see the kinds the system lets them: the standard ones, and the app's own it registered.
        _dataTypes = [.. content.Data.Keys.Where(registered.Contains)];
        _comes = content.Formats != ClipboardFormats.None || _dataTypes.Length > 0;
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
        if (!_comes) return Effect = DropEffects.None;
        return Effect = _view.SendDrag(new DragEvent(DragEventKind.Over, at, Allowed, modifiers, _content.Formats, _dataTypes));
    }

    /// <summary>Drops it where the drag is; gives what the drop did (<see cref="DropEffects.None"/>: refused).</summary>
    public DropEffects Drop(KeyModifiers modifiers = KeyModifiers.None)
    {
        var at = _at ?? throw new InvalidOperationException("A drag is dropped where it is over the view: move it there first.");
        ThrowIfOver();
        IsOver = true;
        if (!_comes) return Effect = DropEffects.None;
        // What the view reads is what the system lets it: the app's own kinds it didn't register are left out.
        var content = _dataTypes.Length == _content.Data.Count ? _content : _content with { Data = _dataTypes.ToDictionary(t => t, t => _content.Data[t]) };
        return Effect = _view.SendDrag(new DragEvent(DragEventKind.Drop, at, Allowed, modifiers, _content.Formats, _dataTypes, content));
    }

    /// <summary>Takes the drag off the view, or gives it up there, without dropping it.</summary>
    public void Leave()
    {
        ThrowIfOver();
        IsOver = true;
        Effect = DropEffects.None;
        if (_comes && _at is { } at) _view.SendDrag(new DragEvent(DragEventKind.Leave, at, Allowed, KeyModifiers.None, _content.Formats, _dataTypes));
    }

    private void ThrowIfOver()
    {
        if (IsOver) throw new InvalidOperationException("The drag was already dropped or left.");
    }
}

/// <summary>
/// A drag the app started from a headless view (<see cref="IPlatformView.StartDrag"/>), which the test moves as the
/// user would: over the app's views (<see cref="MoveTo"/>, <see cref="Drop"/>), to another app
/// (<see cref="DropElsewhere"/>), or given up (<see cref="Cancel"/>).
/// </summary>
public sealed class HeadlessDragSession : IDragSession
{
    private readonly HeadlessPlatform _platform;
    private readonly TaskCompletionSource<DropEffects> _completion = new();
    private readonly string[] _dataTypes;
    private HeadlessView? _over;
    private Point _at;

    internal HeadlessDragSession(HeadlessPlatform platform, HeadlessView from, DragStart start)
    {
        _platform = platform;
        From = from;
        Start = start;
        Image = start.Image;
        // A drag the app started comes to its views whatever it carries, the app's own kinds and all.
        _dataTypes = start.Content is { } content ? [.. content.Data.Keys] : [];
    }

    /// <summary>The view it started from.</summary>
    public HeadlessView From { get; }

    /// <summary>What the app started.</summary>
    public DragStart Start { get; }

    /// <summary>The image dragged now: the start's, or the last one set (<see cref="SetImage"/>).</summary>
    public Bitmap? Image { get; private set; }

    /// <summary>Whether it was dropped or given up.</summary>
    public bool IsEnded { get; private set; }

    /// <summary>The handler's last answer over a view of the app; <see cref="DropEffects.None"/> elsewhere.</summary>
    public DropEffects Effect { get; private set; }

    public Task<DropEffects> Completion => _completion.Task;

    public void SetImage(Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (!IsEnded) Image = image;
    }

    private ClipboardFormats Formats => Start.Content?.Formats ?? ClipboardFormats.None;

    /// <summary>Moves the drag to <paramref name="at"/> over <paramref name="view"/>, one of the app's (leaving the one it was over); gives what a drop there would do.</summary>
    public DropEffects MoveTo(HeadlessView view, Point at, KeyModifiers modifiers = KeyModifiers.None)
    {
        ArgumentNullException.ThrowIfNull(view);
        ThrowIfEnded();
        if (_over is { } before && before != view && !before.IsClosed) Leave(before);
        _over = view;
        _at = at;
        return Effect = view.SendDrag(new DragEvent(DragEventKind.Over, at, Start.AllowedWithin, modifiers, Formats, _dataTypes, null, Start.LocalData));
    }

    /// <summary>Drops it where it is over a view of the app; gives what the drop did, which the session completes with.</summary>
    public DropEffects Drop(KeyModifiers modifiers = KeyModifiers.None)
    {
        var view = _over ?? throw new InvalidOperationException("The drag is dropped on a view it is over: move it there first (MoveTo).");
        ThrowIfEnded();
        _over = null;
        var effect = view.SendDrag(new DragEvent(DragEventKind.Drop, _at, Start.AllowedWithin, modifiers, Formats, _dataTypes,
            Start.Content ?? new ClipboardContent(), Start.LocalData));
        End(effect);
        return Effect = effect;
    }

    /// <summary>
    /// Drops it in another app, which does <paramref name="effect"/> with it (as a Finder window copies files, or a text
    /// editor takes text): one the drag allows outside the app, or <see cref="DropEffects.None"/> for a refusal.
    /// </summary>
    public void DropElsewhere(DropEffects effect)
    {
        ThrowIfEnded();
        if (effect != DropEffects.None && ((effect & (effect - 1)) != 0 || (effect & Start.Allowed) != effect))
            throw new ArgumentException($"Another app does one thing the drag allows it ({Start.Allowed}), or nothing, not {effect}.", nameof(effect));
        if (_over is { } view && !view.IsClosed) Leave(view);
        _over = null;
        Effect = DropEffects.None;
        End(effect);
    }

    /// <summary>Gives the drag up (Escape, or dropped where nothing takes it).</summary>
    public void Cancel() => DropElsewhere(DropEffects.None);

    // The platform took the pointer from the view the drag started on, and told its handler.
    internal bool PointerTaken { get; set; }

    // The mouse released on the app's views: dropped on the view it is over, or given up when it is over none.
    internal void DropOrCancel(KeyModifiers modifiers)
    {
        if (_over is null) Cancel();
        else Drop(modifiers);
    }

    private void Leave(HeadlessView view) =>
        view.SendDrag(new DragEvent(DragEventKind.Leave, _at, Start.AllowedWithin, KeyModifiers.None, Formats, _dataTypes, null, Start.LocalData));

    private void End(DropEffects effect)
    {
        IsEnded = true;
        _platform.Dispatcher.Post(() => _completion.SetResult(effect));
    }

    private void ThrowIfEnded()
    {
        if (IsEnded) throw new InvalidOperationException("The drag was dropped or given up already.");
    }
}
