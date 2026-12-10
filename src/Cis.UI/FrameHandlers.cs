namespace Cis.UI;

/// <summary>
/// The handlers of a window event raised every frame (<see cref="Window.Rendering"/>, <see cref="Window.LayoutUpdated"/>),
/// in arrays that are kept: adding or removing one allocates nothing once they have grown to the most there have been.
/// A multicast delegate is made anew for every change while it has another handler, and controls come and go from these
/// events as they start and stop animating (pages sliding, a caret blinking), frame after frame.
/// </summary>
/// <remarks>
/// It behaves as an event's delegate does: handlers run in the order they were added; removing one takes the last added
/// that is equal to it; and a raise runs the handlers there were when it started, so one added or removed by a handler
/// takes effect from the next raise. A handler that throws stops the raise there.
/// </remarks>
internal sealed class FrameHandlers<THandler>
    where THandler : Delegate
{
    private THandler[] _handlers = [];
    private int _count;
    // The handlers a raise runs, copied as it starts.
    private THandler[] _raising = [];
    private bool _isRaising;

    public bool IsEmpty => _count == 0;

    /// <summary>The handlers there are, in the order they run.</summary>
    public ReadOnlySpan<THandler> Handlers => _handlers.AsSpan(0, _count);

    public void Add(THandler? handler)
    {
        if (handler is null) return;
        if (_count == _handlers.Length) Array.Resize(ref _handlers, Math.Max(4, _count * 2));
        _handlers[_count++] = handler;
    }

    public void Remove(THandler? handler)
    {
        if (handler is null) return;
        for (var i = _count - 1; i >= 0; i--)
        {
            if (!_handlers[i].Equals(handler)) continue;
            Array.Copy(_handlers, i + 1, _handlers, i, _count - i - 1);
            _handlers[--_count] = null!;
            return;
        }
    }

    /// <summary>Calls each handler there is now with <paramref name="argument"/>, through <paramref name="invoke"/>.</summary>
    public void Raise<TArgument>(TArgument argument, Action<THandler, TArgument> invoke)
    {
        if (_isRaising) throw new InvalidOperationException("A frame event was raised again from one of its own handlers.");
        var count = _count;
        if (count == 0) return;
        if (_raising.Length < count) _raising = new THandler[_handlers.Length];
        Array.Copy(_handlers, _raising, count);
        _isRaising = true;
        try
        {
            for (var i = 0; i < count; i++) invoke(_raising[i], argument);
        }
        finally
        {
            _isRaising = false;
            // Not kept alive by the copy once removed.
            Array.Clear(_raising, 0, count);
        }
    }
}
