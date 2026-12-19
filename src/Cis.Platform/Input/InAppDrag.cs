using Cis.Graphics;
using Cis.Threading;

namespace Cis.Platform;

/// <summary>
/// A drag the app started from automation's mouse (a press or move sent through <see cref="IViewInput.SendMouse"/>),
/// which the system's drag can't run: the system's follows the user's own pointer and button, so it would drop at
/// once wherever the user's pointer is, perhaps in another app. This one follows automation's mouse within the app,
/// as a drag runs on the Headless platform: over the app's views as moves are sent to them, dropped where the primary
/// button is released (a leave and nothing where the last answer there was nothing), given up with Escape or when the
/// app stops.
/// </summary>
/// <remarks>
/// What the views hear is what they hear of a drag the app started that the system runs: what it allows within the
/// app, narrowed by the keys held as the platform's convention has it; all its kinds (the app's own unregistered ones
/// too); its local object; and dropped, its content. The backend tells it where automation's mouse goes, inside the
/// view's own input callbacks, and stops sending it anything once it ended.
/// </remarks>
internal sealed class InAppDrag : IDragSession
{
    private readonly Dispatcher _dispatcher;
    private readonly Func<DropEffects, KeyModifiers, DropEffects> _narrow;
    private readonly TaskCompletionSource<DropEffects> _completion = new();
    private readonly string[] _dataTypes;
    private IViewHandler? _over;
    private Point _at;
    private DropEffects _answer;

    /// <param name="dispatcher">The UI thread's, which the app hears the drag ended on.</param>
    /// <param name="start">What the app started.</param>
    /// <param name="narrow">What a drop may do of what the drag allows within the app, with these keys held (the platform's convention).</param>
    public InAppDrag(Dispatcher dispatcher, DragStart start, Func<DropEffects, KeyModifiers, DropEffects> narrow)
    {
        _dispatcher = dispatcher;
        _narrow = narrow;
        Start = start;
        Image = start.Image;
        _dataTypes = start.Content is { } content ? [.. content.Data.Keys] : [];
    }

    public DragStart Start { get; }

    /// <summary>The image dragged now: the start's, or the last one set. Nothing shows it: automation's mouse has no cursor on the screen.</summary>
    public Bitmap? Image { get; private set; }

    /// <summary>Whether it was dropped or given up.</summary>
    public bool IsEnded { get; private set; }

    public Task<DropEffects> Completion => _completion.Task;

    public void SetImage(Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (!IsEnded) Image = image;
    }

    private ClipboardFormats Formats => Start.Content?.Formats ?? ClipboardFormats.None;

    /// <summary>Moves it to <paramref name="at"/> over <paramref name="view"/>'s handler, leaving the view it was over.</summary>
    public void MoveTo(IViewHandler view, Point at, KeyModifiers modifiers)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (IsEnded) return;
        if (_over is { } before && before != view) Leave(before);
        _over = view;
        _at = at;
        var allowed = _narrow(Start.AllowedWithin, modifiers);
        _answer = OneOf(view.OnDrag(new DragEvent(DragEventKind.Over, at, allowed, modifiers, Formats, _dataTypes, null, Start.LocalData)) & allowed);
    }

    /// <summary>
    /// The primary button was released at <paramref name="at"/> over <paramref name="view"/>: dropped there, unless
    /// the last answer there was nothing, which is a leave, as the system has it.
    /// </summary>
    public void Release(IViewHandler view, Point at, KeyModifiers modifiers)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (IsEnded) return;
        if (_over != view || _at != at) MoveTo(view, at, modifiers);
        if (_answer == DropEffects.None)
        {
            Cancel();
            return;
        }
        _over = null;
        var allowed = _narrow(Start.AllowedWithin, modifiers);
        var effect = OneOf(view.OnDrag(new DragEvent(DragEventKind.Drop, at, allowed, modifiers, Formats, _dataTypes, Start.Content ?? new ClipboardContent(),
            Start.LocalData)) & allowed);
        End(effect);
    }

    /// <summary>Gives it up: the view it is over hears it leave, and it did nothing.</summary>
    public void Cancel()
    {
        if (IsEnded) return;
        if (_over is { } view)
        {
            _over = null;
            Leave(view);
        }
        End(DropEffects.None);
    }

    /// <summary><paramref name="view"/> closed: it hears nothing more of the drag, which goes on.</summary>
    public void Closed(IViewHandler view)
    {
        if (_over == view) _over = null;
    }

    private void Leave(IViewHandler view) =>
        _ = view.OnDrag(new DragEvent(DragEventKind.Leave, _at, DropEffects.None, KeyModifiers.None, Formats, _dataTypes, null, Start.LocalData));

    private void End(DropEffects effect)
    {
        IsEnded = true;
        _over = null;
        _dispatcher.Post(() => _completion.TrySetResult(effect));
    }

    /// <summary>One effect of those answered: a copy before a move before a link.</summary>
    private static DropEffects OneOf(DropEffects effects) =>
        (effects & DropEffects.Copy) != 0 ? DropEffects.Copy : (effects & DropEffects.Move) != 0 ? DropEffects.Move : effects & DropEffects.Link;
}
