namespace Cis.Platform.Linux;

/// <summary>
/// The sizes a window committed whose answers may still be on their way from the compositor, oldest first, and by them
/// whether a size it offers is taken.
/// </summary>
/// <remarks>
/// <para>
/// A compositor may answer each size a window commits with a configure of that size (sway does for a floating window).
/// Once the window has gone on to another size, the compositor's next or its own (<see cref="IPlatformView.TryResize"/>),
/// the answer is stale: taking it would set the window back, its commit answered in turn, and the two sizes would
/// alternate for good. So an offer of a size whose answer is awaited is left, as that answer.
/// </para>
/// <para>
/// It may be meant all the same: the user drags an edge out and back faster than the answers come. So the last offer
/// left is kept, and is the compositor's last word when no answer is awaited any more (<see cref="Settle"/>): the size
/// the window has, or one it then takes. But not while a size of the window's own is awaited: a compositor that sends
/// no answers may be telling the window something else (that it is active) with the size it had before.
/// </para>
/// </remarks>
internal sealed class CommittedSizes
{
    private readonly List<(Size Size, bool IsOwn)> _awaited = [];
    private Size? _left;

    /// <summary>The window committed a size: one it gave itself, or one the compositor offered.</summary>
    public void Add(Size size, bool isOwn)
    {
        _awaited.Add((size, isOwn));
        if (isOwn) _left = null;
    }

    /// <summary>
    /// Whether an offered size is taken, rather than left as an answer. One that comes with another place for the window
    /// (<paramref name="placeChanges"/>: it is maximized, tiled or put in full screen, or no longer) is no answer.
    /// </summary>
    public bool Takes(Size offered, bool placeChanges)
    {
        _left = null;
        if (placeChanges) return true;
        var ownAwaited = false;
        var awaited = false;
        foreach (var (size, isOwn) in _awaited)
        {
            ownAwaited |= isOwn;
            awaited |= size == offered;
        }
        if (awaited && !ownAwaited) _left = offered;
        return !awaited;
    }

    /// <summary>
    /// The answer to the oldest size awaited has come, if one was to. When it was the last, the size the compositor's
    /// last word gives the window, if it was left.
    /// </summary>
    public Size? Settle()
    {
        _awaited.RemoveAt(0);
        if (_awaited.Count > 0) return null;
        var left = _left;
        _left = null;
        return left;
    }
}
