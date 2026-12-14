using Cis.Platform.Headless;

namespace Cis.UI.Testing;

/// <summary>How an <see cref="AppSession"/> runs the app: its platform, its window, its clock, its checks and its trace.</summary>
public sealed record AppSessionOptions
{
    /// <summary>
    /// The environment variable that sets <see cref="Trace"/> when a session doesn't: <c>off</c>, <c>on-failure</c> or
    /// <c>always</c>.
    /// </summary>
    public const string TraceVariable = "CIS_TRACE";

    /// <summary>The environment variable that sets where traces go when a session doesn't (<see cref="TraceDirectory"/>).</summary>
    public const string TraceDirectoryVariable = "CIS_TRACE_DIR";

    /// <summary>
    /// The headless platform's options: the appearance, key bindings, scale, start time, fonts, and what it has (menu
    /// bar, notifications, keychain). With no fonts given, the session uses the machine's installed ones; give fonts
    /// (<see cref="HeadlessOptions.Fonts"/>) for screenshots that are the same on every machine. Its frame checks are
    /// set from <see cref="CheckFrames"/>.
    /// </summary>
    public HeadlessOptions Platform { get; init; } = new();

    /// <summary>The size the first window is given, in logical units; as the app or the window says unless given.</summary>
    public Size? Size { get; init; }

    /// <summary>
    /// Files the system asks the app to open as it launches it, as the Finder does with documents of the app's types
    /// (<see cref="HeadlessPlatform.OpenFiles"/>): full paths of things that exist. None unless given.
    /// </summary>
    public IReadOnlyList<string>? OpenFiles { get; init; }

    /// <summary>
    /// Whether launching or opening produces the first frames (and waits for the window to be still): true unless
    /// given. Off for a test of a window before its first frame, which produces them itself (<see cref="AppSession.Frames"/>).
    /// </summary>
    public bool FirstFrames { get; init; } = true;

    /// <summary>
    /// Whether every frame is checked: its damage against a full redraw, the scene before it left alone for the
    /// renderer, every change to the accessibility tree told to the platform. Turn it off only to measure the app's
    /// own cost (time, allocations), as checking takes both and reading the tree makes its nodes.
    /// </summary>
    public bool CheckFrames { get; init; } = true;

    /// <summary>
    /// Whether every frame's layout is audited (<see cref="Window.AuditLayout"/>), failing on problems: as
    /// <see cref="CheckFrames"/> unless given. Turn it off only for a test that means its elements to overflow, and say
    /// why there.
    /// </summary>
    public bool? AuditLayout { get; init; }

    /// <summary>
    /// How the frames a window asks for are produced while the clock is the test's (see <see cref="FramePacing"/>):
    /// at the same moment unless something moves to a target (<see cref="Window.IsTransitioning"/>), when the clock
    /// moves a refresh interval a frame until it arrives; or a refresh interval apart, whatever asks.
    /// </summary>
    public FramePacing Pacing { get; init; } = FramePacing.SameTime;

    /// <summary>The most frames in a row a window may ask for after a step, the clock not running, before the step fails.</summary>
    public int FrameLimit { get; init; } = 20;

    /// <summary>
    /// The most the app's clock moves after a step while the window's frames are paced a refresh interval apart (what
    /// moves to a target arriving, or <see cref="FramePacing.RefreshInterval"/>) before the step fails: ten seconds
    /// unless given.
    /// </summary>
    public TimeSpan MotionLimit { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Whether the app's clock follows real time, so its timers (a pause after typing, a delayed save) fire on their
    /// own while the session waits, as they do in a real window. Otherwise the clock moves only when the test moves it
    /// (<see cref="AppSession.AdvanceTime"/>): what a test sees never depends on how fast the machine is.
    /// </summary>
    public bool RealTime { get; init; }

    /// <summary>
    /// How long, in real time, a step waits for what it needs (a node to act on, an expectation to hold) before it
    /// fails: five seconds unless given, multiplied by <see cref="HeadlessPlatform.WaitScaleVariable"/> on a busy
    /// machine.
    /// </summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// When the session writes its trace: <see cref="TraceVariable"/>, or <see cref="TraceMode.OnFailure"/>, unless
    /// given. Recording a step reads the window's accessibility tree (which makes the window build it) and copies its
    /// pixels, so a session that doesn't check its frames (<see cref="CheckFrames"/>: it measures the window's own
    /// work) records none unless this is given.
    /// </summary>
    public TraceMode? Trace { get; init; }

    /// <summary>
    /// The folder traces are written under, each in a folder of its own: <see cref="TraceDirectoryVariable"/>, or
    /// <c>TestResults/cis-traces</c> in the current directory, unless given.
    /// </summary>
    public string? TraceDirectory { get; init; }

    /// <summary>How many of the last steps keep their screenshot in the trace.</summary>
    public int TraceScreenshots { get; init; } = 10;

    /// <summary>The test's name, which names its trace: the test framework's adapter gives it.</summary>
    public string? Name { get; init; }

    internal bool AuditsLayout => AuditLayout ?? CheckFrames;

    internal TraceMode TraceMode => Trace ?? (!CheckFrames ? TraceMode.Off : Environment.GetEnvironmentVariable(TraceVariable)?.Trim().ToLowerInvariant() switch
    {
        null or "" => TraceMode.OnFailure,
        "off" or "0" or "false" => TraceMode.Off,
        "on-failure" or "onfailure" or "failure" => TraceMode.OnFailure,
        "always" or "on" or "1" or "true" => TraceMode.Always,
        var other => throw new ArgumentException($"{TraceVariable} is off, on-failure or always, not \"{other}\"."),
    });

    internal string TraceRoot => TraceDirectory
        ?? (Environment.GetEnvironmentVariable(TraceDirectoryVariable) is { Length: > 0 } given
            ? given
            : Path.Combine(Environment.CurrentDirectory, "TestResults", "cis-traces"));
}
