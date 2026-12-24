using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// What the app plays, shown by the system outside its windows (Control Center on macOS, the media controls on Windows, the
/// desktop's on Linux), and the media keys asking things of it (<see cref="Application.NowPlaying"/>,
/// <see cref="INowPlaying"/>). A <see cref="MediaPlayer"/> is shown and driven with <see cref="Follow"/>; something else that
/// plays with <see cref="Show"/> and <see cref="CommandReceived"/>. Used on the UI thread.
/// </summary>
/// <remarks>Where the platform has no such controls (<see cref="IsSupported"/> false) showing does nothing.</remarks>
public sealed class NowPlayingCenter
{
    private readonly Application _app;
    private INowPlaying? _listened;
    private Following? _following;

    internal NowPlayingCenter(Application app) => _app = app;

    /// <summary>Whether the system shows what an app plays; false before launch.</summary>
    public bool IsSupported => Platform is not null;

    /// <summary>The user asked something through the system's controls (one of <see cref="Commands"/>): do it, and show the change.</summary>
    public event Action<MediaCommandRequest>? CommandReceived;

    /// <summary>What the app does when asked, which the system offers; none at first. <see cref="Follow"/> sets its own.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public MediaCommands Commands
    {
        get => Platform?.Commands ?? MediaCommands.None;
        set
        {
            _ = _app.Platform;
            if (Listen() is { } platform) platform.Commands = value;
        }
    }

    /// <summary>
    /// Shows <paramref name="info"/> in place of what was shown (a player followed among it, which is no longer); null takes it
    /// away. Shown again as something changes, not as time goes by.
    /// </summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    /// <exception cref="ArgumentException">The information isn't valid (<see cref="NowPlayingInfo.Validate"/>).</exception>
    public void Show(NowPlayingInfo? info)
    {
        _ = _app.Platform;
        info?.Validate();
        _following?.End();
        Listen()?.Show(info);
    }

    /// <summary>
    /// Shows what <paramref name="player"/> plays for as long as it has something open, and has the system's controls play,
    /// pause, stop and seek it: <c>app.NowPlaying.Follow(player, () => new() { Title = track.Title.Value, Artwork = cover },
    /// next: NextTrack, previous: PreviousTrack)</c>. In place of what was shown or followed before.
    /// </summary>
    /// <param name="player">The player; its state, position, duration and rate are shown as they are.</param>
    /// <param name="details">What it plays: the title, artist, album and artwork, called again as the signals it reads change.</param>
    /// <param name="next">Goes to the next track; without it the system offers none.</param>
    /// <param name="previous">Goes to the previous track; without it the system offers none.</param>
    /// <returns>Disposed, it takes what is shown away.</returns>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public IDisposable Follow(MediaPlayer player, Func<NowPlayingInfo> details, Action? next = null, Action? previous = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(details);
        _ = _app.Platform;
        _following?.End();
        _following = new Following(this, player, details, next, previous);
        return new FollowingToken(_following);
    }

    /// <summary>The app exits.</summary>
    internal void End()
    {
        _following?.End();
        _listened?.Show(null);
    }

    private INowPlaying? Platform => _app.LaunchedPlatform?.NowPlaying;

    private INowPlaying? Listen()
    {
        if (_listened is not null || Platform is not { } platform) return _listened;
        _listened = platform;
        platform.CommandReceived += Received;
        return platform;
    }

    private void Received(MediaCommandRequest request)
    {
        if (_following is { } following) following.Do(request);
        else CommandReceived?.Invoke(request);
    }

    private sealed class FollowingToken(Following following) : IDisposable
    {
        public void Dispose() => following.End();
    }

    private sealed class Following
    {
        private readonly NowPlayingCenter _center;
        private readonly MediaPlayer _player;
        private readonly Action? _next;
        private readonly Action? _previous;
        private readonly Action _stop;

        public Following(NowPlayingCenter center, MediaPlayer player, Func<NowPlayingInfo> details, Action? next, Action? previous)
        {
            _center = center;
            _player = player;
            _next = next;
            _previous = previous;
            _center.Commands = MediaCommands.Play | MediaCommands.Pause | MediaCommands.Stop | MediaCommands.Seek
                | (next is null ? 0 : MediaCommands.Next) | (previous is null ? 0 : MediaCommands.Previous);
            var owner = new Owner(null);
            _stop = owner.Dispose;
            owner.Run(() => _ = new Effect(() =>
            {
                _ = player.Turns.Value;
                var state = player.State.Value;
                var info = state is MediaState.Idle or MediaState.Failed ? null : details() with
                {
                    State = state switch
                    {
                        MediaState.Playing => NowPlayingState.Playing,
                        MediaState.Paused or MediaState.Ready or MediaState.Loading => NowPlayingState.Paused,
                        _ => NowPlayingState.Stopped,
                    },
                    Duration = player.Duration.Value is { } duration && duration > TimeSpan.Zero ? duration : null,
                    Position = player.Position.Peek(),
                    Rate = player.Rate,
                };
                _center.Listen()?.Show(info);
            }));
        }

        public void Do(MediaCommandRequest request)
        {
            switch (request.Command)
            {
                case MediaCommands.Play:
                    _player.Play();
                    break;
                case MediaCommands.Pause:
                    _player.Pause();
                    break;
                case MediaCommands.Stop:
                    _player.Pause();
                    _player.Seek(TimeSpan.Zero);
                    break;
                case MediaCommands.Seek:
                    _player.Seek(request.Position ?? TimeSpan.Zero);
                    break;
                case MediaCommands.Next:
                    _next?.Invoke();
                    break;
                case MediaCommands.Previous:
                    _previous?.Invoke();
                    break;
            }
        }

        public void End()
        {
            if (!ReferenceEquals(_center._following, this)) return;
            _center._following = null;
            _stop();
            _center._listened?.Commands = MediaCommands.None;
            _center._listened?.Show(null);
        }
    }
}
