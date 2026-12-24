using Cis.Threading;

namespace Cis.Platform;

/// <summary>
/// What the backends' <see cref="INowPlaying"/> share: what is shown and offered, and what the system asks handed to the
/// app only as the contract says (offered, shown, a play-or-pause key as the one that turns the state around).
/// </summary>
internal abstract class SystemNowPlaying(Dispatcher dispatcher) : INowPlaying
{
    private const MediaCommands All = MediaCommands.Play | MediaCommands.Pause | MediaCommands.Stop | MediaCommands.Next | MediaCommands.Previous | MediaCommands.Seek;

    private long _shownAt;

    /// <summary>What is shown; null for nothing.</summary>
    protected NowPlayingInfo? Info { get; private set; }

    /// <summary>The UI thread's queue.</summary>
    protected Dispatcher Dispatcher { get; } = dispatcher;

    /// <inheritdoc/>
    public MediaCommands Commands
    {
        get;
        set
        {
            Dispatcher.VerifyAccess();
            if ((value & ~All) != 0) throw new ArgumentOutOfRangeException(nameof(value), value, "Not a set of media commands.");
            if (field == value) return;
            field = value;
            // Shown again where it is by now: the system would go back to the position shown before.
            if (Info is { } info) Show(info with { Position = PositionNow });
        }
    }

    /// <inheritdoc/>
    public event Action<MediaCommandRequest>? CommandReceived;

    /// <inheritdoc/>
    public void Show(NowPlayingInfo? info)
    {
        Dispatcher.VerifyAccess();
        info?.Validate();
        if (info is null && Info is null) return;
        Info = info;
        _shownAt = Dispatcher.Time.GetTimestamp();
        Update(info, info is null ? MediaCommands.None : Commands);
    }

    /// <summary>Has the system show <paramref name="info"/> and offer <paramref name="commands"/>; null takes both away.</summary>
    protected abstract void Update(NowPlayingInfo? info, MediaCommands commands);

    /// <summary>Whether the app is asked <paramref name="command"/> now.</summary>
    protected bool Offers(MediaCommands command) => Info is not null && (Commands & command) != 0;

    /// <summary>The system asks <paramref name="command"/>. Any thread: the app is told in posted work, in the order asked.</summary>
    protected void Ask(MediaCommands command, TimeSpan? position = null) => Dispatcher.Post(() => Tell(command, position));

    /// <summary>The system asks to seek by <paramref name="offset"/> from where it plays now. Any thread.</summary>
    protected void AskToMove(TimeSpan offset) => Dispatcher.Post(() => Tell(MediaCommands.Seek, PositionNow + offset));

    /// <summary>A key that both plays and pauses was pressed. Any thread.</summary>
    protected void AskToToggle() => Dispatcher.Post(() =>
        Tell(Info is { State: NowPlayingState.Playing } ? MediaCommands.Pause : MediaCommands.Play, null));

    private void Tell(MediaCommands command, TimeSpan? position)
    {
        if (Info is not { } info || !Offers(command)) return;
        if (command != MediaCommands.Seek)
        {
            CommandReceived?.Invoke(new MediaCommandRequest(command));
            return;
        }
        var to = position ?? TimeSpan.Zero;
        if (to < TimeSpan.Zero) to = TimeSpan.Zero;
        if (info.Duration is { } duration && to > duration) to = duration;
        CommandReceived?.Invoke(new MediaCommandRequest(command, to));
    }

    /// <summary>Where it plays by now, counted on from the position shown as the system does.</summary>
    protected TimeSpan PositionNow
    {
        get
        {
            if (Info is not { } info) return TimeSpan.Zero;
            if (info.State != NowPlayingState.Playing) return info.Position;
            var now = info.Position + (Dispatcher.Time.GetElapsedTime(_shownAt) * info.Rate);
            return info.Duration is { } duration && now > duration ? duration : now;
        }
    }
}
