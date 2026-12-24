using Cis.Threading;

namespace Cis.Platform.Headless;

/// <summary>
/// What the app shows as playing (<see cref="INowPlaying"/>), kept for the test to read, and the system's media controls,
/// pressed by the test (<see cref="Press"/>, <see cref="PressPlayPause"/>).
/// </summary>
public sealed class HeadlessNowPlaying : INowPlaying
{
    private readonly Model _model;

    internal HeadlessNowPlaying(Dispatcher dispatcher) => _model = new Model(dispatcher);

    /// <summary>What the system shows now; null for nothing.</summary>
    public NowPlayingInfo? Shown => _model.Current;

    /// <summary>Where the system shows it is by now: counted on from the position shown while it plays.</summary>
    public TimeSpan Position => _model.Position;

    /// <summary>What the system offers now: <see cref="Commands"/> while something is shown.</summary>
    public MediaCommands Offered { get => _model.Offered; }

    /// <summary>How many times the app showed something, or took it away.</summary>
    public int ShowCount => _model.Updates;

    /// <inheritdoc/>
    public MediaCommands Commands { get => _model.Commands; set => _model.Commands = value; }

    /// <inheritdoc/>
    public event Action<MediaCommandRequest>? CommandReceived
    {
        add => _model.CommandReceived += value;
        remove => _model.CommandReceived -= value;
    }

    /// <inheritdoc/>
    public void Show(NowPlayingInfo? info) => _model.Show(info);

    /// <summary>The user presses the control for <paramref name="command"/>; for a seek, drags to <paramref name="position"/>. The app is told in posted work.</summary>
    /// <exception cref="InvalidOperationException">The control isn't offered.</exception>
    public void Press(MediaCommands command, TimeSpan? position = null)
    {
        if (!System.Numerics.BitOperations.IsPow2((uint)command)) throw new ArgumentException("One control is pressed at a time.", nameof(command));
        if ((Offered & command) == 0) throw new InvalidOperationException($"The system offers no {command} now: {(Shown is null ? "nothing is shown" : $"the app does {Commands}")}.");
        _model.Press(command, position);
    }

    /// <summary>The user presses the keyboard's play-or-pause key: nothing happens where neither fits, as with the real key.</summary>
    public void PressPlayPause() => _model.PressPlayPause();

    private sealed class Model(Dispatcher dispatcher) : SystemNowPlaying(dispatcher)
    {
        public NowPlayingInfo? Current => Info;

        public TimeSpan Position => PositionNow;

        public MediaCommands Offered { get; private set; }

        public int Updates { get; private set; }

        public void Press(MediaCommands command, TimeSpan? position) => Ask(command, position);

        public void PressPlayPause() => AskToToggle();

        protected override void Update(NowPlayingInfo? info, MediaCommands commands)
        {
            Offered = commands;
            Updates++;
        }
    }
}
