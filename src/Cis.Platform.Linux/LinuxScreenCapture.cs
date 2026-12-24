using System.Globalization;
using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Threading;
using Microsoft.Win32.SafeHandles;

namespace Cis.Platform.Linux;

/// <summary>
/// Capturing the screens (<see cref="IScreenCapture"/>) through the desktop portal's ScreenCast and PipeWire: listing
/// shows the portal's chooser, where the user picks the screens and windows to share; each is a PipeWire stream of the
/// session that chooser started, read with GStreamer's <c>pipewiresrc</c> on the session's own PipeWire connection
/// (<see cref="ScreenCastStreamCapture"/>), converted to RGBA and made premultiplied on the streaming thread.
/// </summary>
/// <remarks>
/// <para>
/// On Wayland no app may read what another shows: the user chooses what the app sees, in the desktop's own chooser,
/// each time a session starts. So <see cref="GetSourcesAsync"/> asks the user (the chooser shows over the app's active
/// window): it lists what the user chose, displays first (the main one first) then windows in the portal's order, and
/// nothing where the user cancelled. That choice is the user's consent, so <see cref="PermissionKind.ScreenRecording"/>
/// reads granted (<see cref="LinuxPermissions"/>) and nothing is shown before the app lists. Where the desktop offers it,
/// the chooser lets the user pick several at once.
/// </para>
/// <para>
/// The session lives on after the listing, as the user's consent to the sources listed, and the desktop shows that the
/// screen is being shared while it does: until the next listing the user goes through with replaces it (closed once
/// the recordings of its sources end; a listing the user cancels leaves it), the user stops sharing from the desktop's
/// own controls, or the run ends. A source of a session that ended is gone (<see cref="CaptureSourceGoneException"/>);
/// listing again asks the user again.
/// </para>
/// <para>
/// A source is known by its stream's node (<see cref="CaptureSource.Id"/>) in the session it was listed in: a display
/// knows its screen by where the portal says it is (<see cref="IPlatform.Screens"/> where they match, its scale with
/// it); a window has no place on the desktop the portal tells, so its bounds are its size at the origin, its scale the
/// main screen's. The portal says nothing of the app a window is of: its title, app name and identifier are empty, its
/// process 0, and it isn't told apart from the app's own windows (<see cref="CaptureWindow.IsOwn"/> is false, and
/// <c>includeOwnWindows</c> changes nothing: the user picked what is listed).
/// </para>
/// <para>
/// How the pointer shows is the session's, set as it starts: drawn into the pictures where the desktop can, else not
/// shown; <see cref="CaptureOptions.ShowsCursor"/> can't change it for one capture. The pictures come at the stream's
/// own size: where the size asked for is smaller, each is shrunk to fit it by area averaging, its proportions kept, and
/// centered (a window grown during a recording shrinks to fit the frames). A recording's frames come as the source
/// changes (a still screen gives none), no more often than the rate asked for (<see cref="FramePacer"/>), at the
/// stream's times.
/// </para>
/// <para>
/// A recording ends as <see cref="RecordingEndReason.StoppedByUser"/> when the portal closes its session (the user
/// stopped sharing, or the desktop did as what was shared went away: the portal doesn't say which), and as
/// <see cref="RecordingEndReason.SourceClosed"/> when its stream ends while the session lives on. The stream and the
/// session end through different channels (PipeWire, D-Bus): a stream that ends waits a moment
/// (<see cref="s_sessionGrace"/>) for the portal's word before it counts as the source's end.
/// </para>
/// </remarks>
internal sealed class LinuxScreenCapture(LinuxPlatform platform) : IScreenCapture
{
    /// <summary>How long an image or a recording waits for its stream's first picture.</summary>
    private static readonly TimeSpan s_firstFrame = TimeSpan.FromSeconds(5);

    /// <summary>How long a stream that ended waits for the portal to say it closed the session (see the remarks).</summary>
    private static readonly TimeSpan s_sessionGrace = TimeSpan.FromMilliseconds(500);

    private static readonly CaptureSources s_none = new([], []);

    // On the UI thread: the portal on its connection, the sessions whose sources can still be captured (the latest
    // listing's, and replaced ones still recorded), the captures going on, and the run they were started in.
    private Task<ScreenCastPortal?>? _portal;
    private DBusConnection? _connection;
    private CastSession? _current;
    private readonly List<CastSession> _sessions = [];
    private readonly HashSet<CastUse> _uses = [];
    private int _run;

    /// <inheritdoc/>
    /// <remarks>Always: the user's consent is the chooser's (see the remarks).</remarks>
    public bool IsAllowed => platform.PermissionModel.Read(PermissionKind.ScreenRecording) == PermissionStatus.Granted;

    /// <summary>
    /// The source a capture reads a stream from, as a <c>gst-launch</c> description whose first element is named
    /// <c>source</c>: the stream's PipeWire node unless a test sets another (a test pattern), as a machine without a
    /// desktop that casts can't check the captures otherwise. The session's PipeWire connection is opened either way.
    /// </summary>
    internal Func<ScreenCastStream, string>? StreamSource { get; set; }

    private Dispatcher Dispatcher => platform.Dispatcher;

    /// <inheritdoc/>
    /// <remarks>
    /// Shows the portal's chooser (see the remarks): the task completes once the user chose, with what was chosen, or
    /// with nothing where the user cancelled. Fails with <see cref="InvalidOperationException"/> where the portal has no
    /// ScreenCast, or failed.
    /// </remarks>
    public Task<CaptureSources> GetSourcesAsync(bool includeOwnWindows = false)
    {
        Dispatcher.VerifyAccess();
        if (Refusal() is { } refused) return Task.FromException<CaptureSources>(refused);
        return Dispatcher.Complete(ListAsync());
    }

    /// <inheritdoc/>
    public Task<CapturedImage> CaptureAsync(CaptureSource source, CaptureOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        Dispatcher.VerifyAccess();
        if (Refusal() is { } refused) return Task.FromException<CapturedImage>(refused);
        if (Find(source) is not ({ } session, { } stream)) return Task.FromException<CapturedImage>(new CaptureSourceGoneException(source));
        var image = new ImageCapture(this, session, source, options ?? new CaptureOptions());
        return Dispatcher.Complete(image.StartAsync(stream));
    }

    /// <inheritdoc/>
    public Task<ScreenRecording> StartRecordingAsync(CaptureSource source, RecordingOptions? options, Action<ScreenFrame> frameReady, Action<ScreenRecording>? ended = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(frameReady);
        Dispatcher.VerifyAccess();
        if (Refusal() is { } refused) return Task.FromException<ScreenRecording>(refused);
        if (Find(source) is not ({ } session, { } stream)) return Task.FromException<ScreenRecording>(new CaptureSourceGoneException(source));
        var recording = new RecordingCapture(this, session, source, options ?? new RecordingOptions(), frameReady, ended);
        return Dispatcher.Complete(recording.StartAsync(stream));
    }

    private PermissionRequiredException? Refusal() => IsAllowed ? null : new PermissionRequiredException(PermissionKind.ScreenRecording,
        "The user hasn't allowed the app to record the screen.");

    private async Task<CaptureSources> ListAsync()
    {
        var run = _run;
        var portal = await PortalAsync().ConfigureAwait(true)
            ?? throw new InvalidOperationException("The desktop portal has no ScreenCast: nothing on this desktop can be captured.");
        var parent = await platform.Desktop.ActiveParentWindow().ConfigureAwait(true);
        ScreenCastSession? started;
        try
        {
            started = await portal.StartAsync(SourcesAsked(portal.AvailableSources), multiple: true, CursorMode(portal.AvailableCursorModes), parent).ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            throw new InvalidOperationException($"The desktop portal couldn't share the screens: {e.Message}", e);
        }
        if (run != _run)
        {
            started?.Dispose();
            throw new InvalidOperationException("The app's run ended while the user chose what to share.");
        }
        if (started is null) return s_none;
        var listed = SourcesOf(started.Streams, platform.Screens);
        var session = new CastSession(this, started, listed);
        started.Closed += () => OnPortalClosed(session);
        // The portal may have closed it before the handler was there (posted before this went on): its sources are gone.
        if (started.IsClosed) session.HasEnded = true;
        else Replace(session);
        return new CaptureSources(
            [.. listed.Select(l => l.Source).OfType<CaptureDisplay>()],
            [.. listed.Select(l => l.Source).OfType<CaptureWindow>()]);
    }

    /// <summary>The portal on a connection of its own, registered as the app (<see cref="ScreenCastPortal.OpenAsync"/>); null where it has no ScreenCast.</summary>
    private Task<ScreenCastPortal?> PortalAsync() => _portal ??= OpenPortalAsync();

    private async Task<ScreenCastPortal?> OpenPortalAsync()
    {
        var run = _run;
        DBusConnection? connection = null;
        try
        {
            connection = await platform.ConnectSessionBusAsync().ConfigureAwait(true);
            var portal = await ScreenCastPortal.OpenAsync(connection, LinuxApp.Id).ConfigureAwait(true);
            if (run != _run) throw new InvalidOperationException("The app's run ended before the desktop portal answered.");
            _connection = connection;
            return portal;
        }
        catch (Exception e)
        {
            connection?.Dispose();
            if (run == _run) _portal = null;
            if (e is DBusException) throw new InvalidOperationException($"The desktop portal's ScreenCast can't be reached: {e.Message}", e);
            throw;
        }
    }

    /// <summary>What the chooser offers: displays and windows, as far as the portal can cast them.</summary>
    internal static ScreenCastSources SourcesAsked(ScreenCastSources available) =>
        (available & (ScreenCastSources.Monitor | ScreenCastSources.Window)) is var asked and not ScreenCastSources.None ? asked : ScreenCastSources.Monitor;

    /// <summary>How the session shows the pointer: drawn into the pictures where the portal can, else hidden where it says it can, else the portal's default.</summary>
    internal static ScreenCastCursorModes CursorMode(ScreenCastCursorModes available) =>
        (available & ScreenCastCursorModes.Embedded) != 0 ? ScreenCastCursorModes.Embedded
        : (available & ScreenCastCursorModes.Hidden) != 0 ? ScreenCastCursorModes.Hidden
        : ScreenCastCursorModes.None;

    /// <summary>
    /// The sources of a session's <paramref name="streams"/> (see the remarks), displays first (the main one first),
    /// then windows, each in the portal's order; the displays' screens from <paramref name="screens"/>.
    /// </summary>
    internal static IReadOnlyList<(CaptureSource Source, ScreenCastStream Stream)> SourcesOf(IReadOnlyList<ScreenCastStream> streams, IReadOnlyList<Screen> screens)
    {
        var main = screens.FirstOrDefault(s => s.IsMain) ?? (screens.Count > 0 ? screens[0] : null);
        var displays = new List<(CaptureSource, ScreenCastStream)>();
        var windows = new List<(CaptureSource, ScreenCastStream)>();
        foreach (var stream in streams)
        {
            var id = stream.NodeId.ToString(CultureInfo.InvariantCulture);
            var size = stream.Size is (var w, var h) ? new Size(w, h) : (Size?)null;
            if ((stream.SourceType & ScreenCastSources.Window) != 0 && (stream.SourceType & ScreenCastSources.Monitor) == 0)
            {
                windows.Add((new CaptureWindow(id, new Rect(0, 0, size?.Width ?? 0, size?.Height ?? 0), main?.Scale ?? 1, "", "", "", 0, false), stream));
                continue;
            }
            var screen = ScreenOf(stream, screens);
            var bounds = stream.Position is (var x, var y) && size is { } known ? new Rect(x, y, known.Width, known.Height)
                : screen?.Bounds ?? new Rect(0, 0, size?.Width ?? 0, size?.Height ?? 0);
            var display = new CaptureDisplay(id, bounds, screen?.Scale ?? 1, screen?.Id ?? "", screen?.IsMain ?? false);
            if (display.IsMain) displays.Insert(0, (display, stream));
            else displays.Add((display, stream));
        }
        return [.. displays, .. windows];
    }

    /// <summary>
    /// The screen a monitor's stream shows: the one at its place and size; else the only one of its size; else the only
    /// screen there is; else none.
    /// </summary>
    private static Screen? ScreenOf(ScreenCastStream stream, IReadOnlyList<Screen> screens)
    {
        if (stream is { Position: (var x, var y), Size: (var width, var height) })
        {
            foreach (var screen in screens)
            {
                if (screen.Bounds == new Rect(x, y, width, height)) return screen;
            }
        }
        if (stream.Size is (var w, var h))
        {
            var sized = screens.Where(s => s.Bounds.Width == w && s.Bounds.Height == h).ToArray();
            if (sized.Length == 1) return sized[0];
        }
        return screens.Count == 1 ? screens[0] : null;
    }

    /// <summary>The session <paramref name="source"/> was listed in and its stream, while the session lives; null for a source gone.</summary>
    private (CastSession Session, ScreenCastStream Stream)? Find(CaptureSource source)
    {
        for (var i = _sessions.Count - 1; i >= 0; i--)
        {
            if (_sessions[i].Find(source) is { } stream) return (_sessions[i], stream);
        }
        return null;
    }

    /// <summary>The latest listing's session takes the place of the one before, which is closed once nothing captures its sources.</summary>
    private void Replace(CastSession session)
    {
        if (_current is { } old)
        {
            old.IsReplaced = true;
            CloseIfUnused(old);
        }
        _current = session;
        _sessions.Add(session);
    }

    private void CloseIfUnused(CastSession session)
    {
        if (!session.IsReplaced || session.Users.Count > 0) return;
        _sessions.Remove(session);
        session.Portal.Dispose();
    }

    /// <summary>The portal closed a session (the user stopped sharing, or what was shared went away): its sources are gone, its captures end.</summary>
    private void OnPortalClosed(CastSession session)
    {
        session.HasEnded = true;
        _sessions.Remove(session);
        if (_current == session) _current = null;
        foreach (var use in session.Users.ToArray()) use.SessionClosed();
    }

    /// <summary>
    /// The platform's run ended, the app told it is exiting: recordings going on stop without telling the app, images
    /// and recordings still starting stop (their tasks never complete, as nothing runs on the UI thread now), the
    /// sessions close, and the portal's connection with them. On the UI thread.
    /// </summary>
    internal void EndWithRun()
    {
        _run++;
        foreach (var use in _uses.ToArray()) use.EndWithRun();
        _uses.Clear();
        foreach (var session in _sessions) session.Portal.Dispose();
        _sessions.Clear();
        _current = null;
        _portal = null;
        _connection?.Dispose();
        _connection = null;
    }

    /// <summary>A session the user's choice started, with the sources listed of its streams, and the captures of them going on.</summary>
    private sealed class CastSession(LinuxScreenCapture owner, ScreenCastSession portal, IReadOnlyList<(CaptureSource Source, ScreenCastStream Stream)> listed)
    {
        public LinuxScreenCapture Owner { get; } = owner;

        public ScreenCastSession Portal { get; } = portal;

        /// <summary>The captures of its sources going on: it is closed only once none is left.</summary>
        public HashSet<CastUse> Users { get; } = [];

        /// <summary>Whether a later listing took its place: it closes once nothing captures its sources.</summary>
        public bool IsReplaced { get; set; }

        /// <summary>Whether the portal closed it: its sources are gone.</summary>
        public bool HasEnded { get; set; }

        /// <summary>The stream of <paramref name="source"/> as this session listed it (the same source, not only its node); null for none.</summary>
        public ScreenCastStream? Find(CaptureSource source)
        {
            if (HasEnded) return null;
            foreach (var (listedSource, stream) in listed)
            {
                if (listedSource == source) return stream;
            }
            return null;
        }

        public void Release(CastUse use)
        {
            if (Users.Remove(use)) Owner.CloseIfUnused(this);
        }
    }

    /// <summary>
    /// A capture of a source going on: its stream read with <see cref="ScreenCastStreamCapture"/> on the session's
    /// PipeWire connection, the session kept for it until it is closed (on the UI thread).
    /// </summary>
    private abstract class CastUse(CastSession session, CaptureSource source) : IScreenCastConsumer, IDisposable
    {
        private ScreenCastStreamCapture? _stream;
        private PipeWireNodes? _node;
        private Timer? _firstFrame;
        private bool _closed;
        // Done as it is closed.
        private readonly TaskCompletionSource _closing = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected LinuxScreenCapture Owner => Session.Owner;

        protected CastSession Session { get; } = session;

        protected CaptureSource Source { get; } = source;

        protected bool IsClosed => _closed;

        /// <summary>
        /// Opens the session's PipeWire connection and has the stream's pictures come, called on the UI thread; from when
        /// it starts them it waits <see cref="s_firstFrame"/> for the first (<see cref="NoFirstFrame"/>). Done, too, once
        /// it is closed meanwhile, though the stream may still be starting: it is let go of as it has.
        /// </summary>
        protected async Task OpenAsync(ScreenCastStream stream)
        {
            var run = Owner._run;
            Owner._uses.Add(this);
            Session.Users.Add(this);
            try
            {
                // Followed on a connection of its own, first, so that it can't go in between: from 1.2 with
                // WirePlumber 0.5, pipewiresrc says nothing as its node goes.
                if (Owner.StreamSource is null)
                {
                    _node = PipeWireNodes.Open(await OpenRemoteAsync(run).ConfigureAwait(true), node => node.Id == stream.NodeId,
                        LinuxPlatform.ReportFailure, _ => OnEnded(null));
                }
                var remote = await OpenRemoteAsync(run).ConfigureAwait(true);
                var description = Owner.StreamSource?.Invoke(stream) ?? ScreenCastStreamCapture.PipeWireSource(remote, stream.NodeId);
                var starting = Task.Run(() => ScreenCastStreamCapture.Start(description, remote, this));
                _firstFrame = new Timer(_ => Owner.Dispatcher.Post(() =>
                {
                    if (!_closed) NoFirstFrame();
                }), null, s_firstFrame, Timeout.InfiniteTimeSpan);
                await Task.WhenAny(starting, _closing.Task).ConfigureAwait(true);
                if (_closed) _ = starting.ContinueWith(static started => started.Result.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
                else _stream = await starting.ConfigureAwait(true);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private async Task<SafeFileHandle> OpenRemoteAsync(int run)
        {
            SafeFileHandle remote;
            try
            {
                remote = await Session.Portal.OpenPipeWireRemoteAsync().ConfigureAwait(true);
            }
            catch (Exception e) when (e is DBusException or ObjectDisposedException)
            {
                throw Session.HasEnded ? new CaptureSourceGoneException(Source)
                    : new InvalidOperationException($"The desktop portal couldn't open the screen cast's PipeWire connection: {e.Message}", e);
            }
            if (!_closed && run == Owner._run && !Session.HasEnded) return remote;
            remote.Dispose();
            throw Session.HasEnded ? new CaptureSourceGoneException(Source) : new InvalidOperationException("The app's run ended before the capture started.");
        }

        /// <summary>No picture came in <see cref="s_firstFrame"/>: the capture fails; on the UI thread.</summary>
        protected abstract void NoFirstFrame();

        public abstract void OnPicture(in ScreenCastPicture picture);

        public void OnEnded(string? failure) => Owner.Dispatcher.Post(() =>
        {
            if (!_closed) StreamEnded(failure);
        });

        /// <summary>The stream ended (see <see cref="IScreenCastConsumer.OnEnded"/>); on the UI thread, while open.</summary>
        protected abstract void StreamEnded(string? failure);

        /// <summary>The portal closed the session; on the UI thread, while open.</summary>
        public abstract void SessionClosed();

        /// <summary>The run ended; on the UI thread.</summary>
        public abstract void EndWithRun();

        /// <summary>Stops the stream and lets go of the session; on the UI thread. Again does nothing.</summary>
        public void Dispose()
        {
            if (_closed) return;
            _closed = true;
            _closing.SetResult();
            Closing();
            _firstFrame?.Dispose();
            _firstFrame = null;
            _stream?.Dispose();
            _stream = null;
            _node?.Dispose();
            _node = null;
            Owner._uses.Remove(this);
            Session.Release(this);
        }

        /// <summary>What the capture lets go of besides its stream, as it closes; on the UI thread.</summary>
        protected virtual void Closing()
        {
        }

        /// <summary>The failure of a stream that ended before its first picture: the source gone, or GStreamer's.</summary>
        protected Exception EndedBeforeFirstFrame(string? failure) => failure is null || Session.HasEnded
            ? new CaptureSourceGoneException(Source)
            : new InvalidOperationException($"The screen cast's stream failed: {failure}");

        protected InvalidOperationException NoFrameFailure() => new(
            $"The desktop sent no picture of the {(Source.Kind == CaptureSourceKind.Display ? "display" : "window")} in {s_firstFrame.TotalSeconds:0} s.");
    }

    /// <summary>One image of a source: its stream's first picture, then the stream closed.</summary>
    private sealed class ImageCapture(LinuxScreenCapture owner, CastSession session, CaptureSource source, CaptureOptions options) : CastUse(session, source)
    {
        private readonly TaskCompletionSource<CapturedImage> _done = new();
        private int _answered;

        public async Task<CapturedImage> StartAsync(ScreenCastStream stream)
        {
            await OpenAsync(stream).ConfigureAwait(true);
            return await _done.Task.ConfigureAwait(true);
        }

        /// <summary>The first picture, on the streaming thread: made into the image, at the size asked for.</summary>
        public override void OnPicture(in ScreenCastPicture picture)
        {
            if (Interlocked.Exchange(ref _answered, 1) != 0) return;
            var (width, height) = BitmapScaler.Fit(picture.Width, picture.Height, options.MaxWidth ?? picture.Width, options.MaxHeight ?? picture.Height);
            var bitmap = Bitmap.Create(width, height, (picture, width, height), static (pixels, state) => state.picture.WriteFitted(pixels, state.width, state.height));
            var image = new CapturedImage(bitmap, new Size(picture.Width / Source.Scale, picture.Height / Source.Scale));
            owner.Dispatcher.Post(() => Answer(image, null));
        }

        protected override void NoFirstFrame() => Fail(NoFrameFailure());

        protected override void StreamEnded(string? failure) => Fail(EndedBeforeFirstFrame(failure));

        public override void SessionClosed() => Fail(new CaptureSourceGoneException(Source));

        public override void EndWithRun() => Dispose();

        /// <summary>Fails unless the first picture came already (its image is on its way to the UI thread); on the UI thread.</summary>
        private void Fail(Exception failure)
        {
            if (Interlocked.Exchange(ref _answered, 1) != 0) return;
            Answer(null, failure);
        }

        /// <summary>Closes the stream and completes the task with the image or the failure; on the UI thread.</summary>
        private void Answer(CapturedImage? image, Exception? failure)
        {
            if (IsClosed) return;
            Dispose();
            if (image is not null) _done.TrySetResult(image);
            else _done.TrySetException(failure!);
        }
    }

    /// <summary>
    /// A recording of a source: made at its stream's first picture (whose size the frames fit), handed to the app on the
    /// UI thread before that picture is; its pictures from then on written into its frames.
    /// </summary>
    private sealed class RecordingCapture(LinuxScreenCapture owner, CastSession session, CaptureSource source, RecordingOptions options,
        Action<ScreenFrame> frameReady, Action<ScreenRecording>? ended) : CastUse(session, source)
    {
        private readonly TaskCompletionSource<ScreenRecording> _started = new();
        private LinuxScreenRecording? _recording;
        private Timer? _grace;
        private int _run;

        public async Task<ScreenRecording> StartAsync(ScreenCastStream stream)
        {
            _run = owner._run;
            await OpenAsync(stream).ConfigureAwait(true);
            return await _started.Task.ConfigureAwait(true);
        }

        /// <summary>A picture, on the streaming thread: the first makes the recording; each is written into its frames.</summary>
        public override void OnPicture(in ScreenCastPicture picture)
        {
            var recording = Volatile.Read(ref _recording);
            if (recording is null)
            {
                var (width, height) = BitmapScaler.Fit(picture.Width, picture.Height, options.MaxWidth ?? picture.Width, options.MaxHeight ?? picture.Height);
                recording = new LinuxScreenRecording(Source, width, height, new Size(picture.Width / Source.Scale, picture.Height / Source.Scale),
                    owner.Dispatcher, frameReady, ended, options.FramesPerSecond, Dispose);
                Volatile.Write(ref _recording, recording);
                // Before the first frame is handed over (and before the recording's end, which is posted too): the app
                // has the recording first, unless the run ended meanwhile.
                owner.Dispatcher.Post(() =>
                {
                    if (_run == owner._run) _started.TrySetResult(recording);
                });
            }
            recording.Write(picture);
        }

        protected override void NoFirstFrame()
        {
            if (Volatile.Read(ref _recording) is not null) return;
            Fail(NoFrameFailure());
        }

        protected override void StreamEnded(string? failure)
        {
            if (Volatile.Read(ref _recording) is not { } recording)
            {
                Fail(EndedBeforeFirstFrame(failure));
                return;
            }
            if (failure is not null)
            {
                recording.EndWith(RecordingEndReason.Failed, failure);
                return;
            }
            if (Session.HasEnded)
            {
                recording.EndWith(RecordingEndReason.StoppedByUser);
                return;
            }
            // The portal may yet say it closed the session (see the remarks): the source's end only if it doesn't. Its
            // node and its stream may both tell.
            _grace ??= new Timer(_ => recording.EndWith(RecordingEndReason.SourceClosed), null, s_sessionGrace, Timeout.InfiniteTimeSpan);
        }

        public override void SessionClosed()
        {
            if (Volatile.Read(ref _recording) is { } recording) recording.EndWith(RecordingEndReason.StoppedByUser);
            else Fail(new CaptureSourceGoneException(Source));
        }

        public override void EndWithRun()
        {
            // The pictures stop first, so no recording is made after this.
            Dispose();
            Volatile.Read(ref _recording)?.EndUntold();
        }

        private void Fail(Exception failure)
        {
            Dispose();
            _started.TrySetException(failure);
        }

        /// <summary>The grace's wait stops too: the recording ended.</summary>
        protected override void Closing()
        {
            _grace?.Dispose();
            _grace = null;
        }
    }
}
