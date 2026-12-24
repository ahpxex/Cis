using Cis.Threading;

namespace Cis.Platform;

/// <summary>
/// What the backends' gamepads share: states reported from any thread are taken over on the UI thread, in order, each
/// raising <see cref="Changed"/>. A state still waiting whose buttons are the same as the next one's is skipped, so a
/// UI thread that was busy misses no press and doesn't work through every step a stick made meanwhile.
/// </summary>
internal abstract class SystemGamepad : IGamepad
{
    private readonly Dispatcher _dispatcher;
    private readonly Action _take;
    private readonly Lock _lock = new();
    private readonly Queue<GamepadState> _waiting = new();
    private GamepadState _reported;
    private GamepadState _last;
    private bool _inFront = true;
    private bool _posted;

    protected SystemGamepad(Dispatcher dispatcher, string name)
    {
        _dispatcher = dispatcher;
        Name = name;
        _take = Take;
    }

    /// <inheritdoc/>
    public string Name { get; }

    /// <inheritdoc/>
    public bool IsConnected { get; private set; } = true;

    /// <inheritdoc/>
    public GamepadState State { get; private set; }

    /// <inheritdoc/>
    public event Action? Changed;

    /// <inheritdoc/>
    public abstract bool CanRumble { get; }

    /// <inheritdoc/>
    public void Rumble(float low, float high, TimeSpan duration)
    {
        if (!(low is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(low), low, "A rumble's strength is from 0 to 1.");
        if (!(high is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(high), high, "A rumble's strength is from 0 to 1.");
        if (duration < TimeSpan.Zero || duration > TimeSpan.FromSeconds(10)) throw new ArgumentOutOfRangeException(nameof(duration), duration, "A rumble lasts up to ten seconds.");
        _dispatcher.VerifyAccess();
        if (IsConnected && CanRumble) StartRumble(low, high, duration);
    }

    /// <summary>Has the motors run as said, checked; both strengths zero stops them.</summary>
    protected abstract void StartRumble(float low, float high, TimeSpan duration);

    /// <summary>The gamepad is at <paramref name="state"/> now. Any thread, one at a time.</summary>
    internal void Report(in GamepadState state)
    {
        lock (_lock)
        {
            _reported = state;
            if (_inFront) Pass(state);
        }
    }

    /// <summary>
    /// Whether the app is in front, for the systems that give gamepads to those behind too: in the background it reads as
    /// at rest, and what is held shows again once in front. On the UI thread; true at first.
    /// </summary>
    internal void SetInFront(bool inFront)
    {
        lock (_lock)
        {
            if (_inFront == inFront) return;
            _inFront = inFront;
            Pass(inFront ? _reported : default);
        }
    }

    // Under the lock.
    private void Pass(in GamepadState state)
    {
        if (state == _last) return;
        // The one waiting last is the previous state passed on: a stick's step between two others.
        if (_waiting.Count > 0 && _last.Buttons == state.Buttons) Replace(state);
        else _waiting.Enqueue(state);
        _last = state;
        if (_posted) return;
        _posted = true;
        _dispatcher.Post(_take);
    }

    /// <summary>It is gone: at rest, and told so. On the UI thread.</summary>
    internal void Disconnect()
    {
        if (!IsConnected) return;
        IsConnected = false;
        lock (_lock) _waiting.Clear();
        if (State == default) return;
        State = default;
        Changed?.Invoke();
    }

    // Takes the last one waiting out for this one. A press then a stick's step keeps the press: its buttons are the same.
    private void Replace(in GamepadState state)
    {
        for (var i = _waiting.Count - 1; i > 0; i--) _waiting.Enqueue(_waiting.Dequeue());
        _ = _waiting.Dequeue();
        _waiting.Enqueue(state);
    }

    private void Take()
    {
        lock (_lock) _posted = false;
        while (true)
        {
            lock (_lock)
            {
                if (!IsConnected || !_waiting.TryDequeue(out var state)) return;
                if (state == State) continue;
                State = state;
            }
            Changed?.Invoke();
        }
    }
}

/// <summary>The backends' list of gamepads, kept on the UI thread.</summary>
internal sealed class SystemGamepadList<T> where T : SystemGamepad
{
    private readonly List<T> _connected = [];

    public IReadOnlyList<T> Connected => _connected;

    public event Action<IGamepad>? ConnectionChanged;

    public void Add(T gamepad)
    {
        _connected.Add(gamepad);
        ConnectionChanged?.Invoke(gamepad);
    }

    public void Remove(T gamepad)
    {
        if (!_connected.Remove(gamepad)) return;
        gamepad.Disconnect();
        ConnectionChanged?.Invoke(gamepad);
    }
}
