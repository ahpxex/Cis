using System.Buffers;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Cis.Platform;

namespace Cis.UI.Automation;

/// <summary>The kinds of event a connection can subscribe to (<c>subscribe</c>).</summary>
[Flags]
internal enum AutomationEventKinds
{
    None = 0,

    /// <summary>
    /// The frames the app's windows produced, in batches (<c>{"event": "frames", "frames": [...]}</c>, at most ten a
    /// second): each frame's window, number, the time it is for, how long each part of producing it took, and what it
    /// redrew.
    /// </summary>
    Frames = 1,

    /// <summary>
    /// What <c>elements</c> lists of a window changed (<c>{"event": "tree", "windowId": 3}</c>): elements joined or left,
    /// a label's text or an accessibility label changed (a list's row showing another item), an element was shown,
    /// hidden, enabled or disabled; told with the frame that shows it. Bounds and other things layout or animation
    /// change aren't told.
    /// </summary>
    Tree = 2,

    /// <summary>The keyboard focus moved to another element, or none (<c>{"event": "focus", "windowId": 3, "element": 12}</c>).</summary>
    Focus = 4,

    /// <summary>A window opened or closed (<c>{"event": "windows"}</c>): <c>windows</c> lists them.</summary>
    Windows = 8,

    /// <summary>
    /// Hot reload rebuilt the app (<c>{"event": "reload", "reloads": 2, "types": [...], "windows": [...]}</c>): the
    /// types whose code changed, and for each window whether its content was built again, whether the keyboard and the
    /// scrollers went back where they were, and the error if its block threw.
    /// </summary>
    Reload = 16,

    /// <summary>
    /// The app's process, once a second (<c>{"event": "process", "cpu": 12.5, "resident": ..., ...}</c>): the processor
    /// it used since the last one (percent of one core), its resident memory, the managed heap, the bytes it allocated
    /// (less what sampling allocated) and the collections and pauses since, its threads, the longest that work posted
    /// to the UI thread waited (probed ten times a second), and each window's frames a second and GPU memory. Measured
    /// off the UI thread, so a stuck one still reports.
    /// </summary>
    Process = 32,

    /// <summary>
    /// What the app wrote to its console (<c>{"event": "console", "lines": [{"time": ..., "stream": "out", "text": ...}]}</c>),
    /// in batches (at most ten a second). The first batch after subscribing holds the last lines written before it
    /// (<c>"backlog": true</c>). Only what goes through <see cref="System.Console"/>: see <see cref="ConsoleCapture"/>.
    /// </summary>
    Console = 64,

    /// <summary>
    /// The server stops (<c>{"event": "stopping", "failed": false}</c>), the last event a connection gets: the app quit,
    /// or whoever started the server stopped it; or the app failed (<c>"failed": true</c>), after the console lines that
    /// tell of it. A client that goes when the app goes tells the two apart: a failure is worth staying to read. A
    /// connection that ends without it ended some other way (the process was killed, say, or restarted by
    /// <c>dotnet watch</c>).
    /// </summary>
    Stopping = 128,

    All = Frames | Tree | Focus | Windows | Reload | Process | Console | Stopping,
}

/// <summary>
/// One client's connection, as the events sent to it see it: what it subscribed to, and a queue of event lines that
/// the server writes to it off the UI thread. The queue is bounded: a client that doesn't keep up loses the oldest
/// events, and is told how many before the next one it gets.
/// </summary>
/// <remarks>
/// The connection counts the events queued and those written (or lost), so a reply can wait for the events queued
/// before it (<see cref="CaughtUpAsync"/>): a client then hears what a command caused before the command's reply, and
/// no event of a kind it unsubscribed from after the reply saying so.
/// </remarks>
internal sealed class AutomationConnection
{
    private const int Capacity = 256;
    private readonly Channel<byte[]> _events;
    private long _dropped;
    // An event read after some were lost, sent after the note that says so: only the one reader touches it.
    private byte[]? _held;
    // Events queued, and events written or lost: every one queued is one or the other in the end.
    private long _queued;
    private long _gone;
    // Replies waiting for the events queued before them, each with how many had been queued; under the lock.
    private readonly List<(long Queued, TaskCompletionSource Done)> _waiting = [];
    private bool _completed;

    public AutomationConnection()
    {
        _events = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ =>
            {
                Interlocked.Increment(ref _dropped);
                Gone();
            });
    }

    /// <summary>What it subscribed to; read and written under the hub's lock.</summary>
    public AutomationEventKinds Kinds { get; set; }

    /// <summary>Queues an event line (with its line break), without waiting.</summary>
    public void Post(byte[] line)
    {
        Interlocked.Increment(ref _queued);
        // The connection ended: it is gone as it comes.
        if (!_events.Writer.TryWrite(line)) Gone();
    }

    /// <summary>The next line to write, and whether it is an event (rather than a note of events lost, which comes first if some were).</summary>
    /// <remarks>One reader at a time (the connection's sender), which calls <see cref="Written"/> after writing an event.</remarks>
    public async ValueTask<(byte[] Line, bool IsEvent)> NextAsync(CancellationToken cancellation)
    {
        if (_held is { } held)
        {
            _held = null;
            return (held, true);
        }
        var line = await _events.Reader.ReadAsync(cancellation).ConfigureAwait(false);
        var dropped = Interlocked.Exchange(ref _dropped, 0);
        if (dropped == 0) return (line, true);
        // The lost ones came before this one: say so first, then send it, ahead of the events queued after it.
        _held = line;
        return (AutomationEvents.Line("dropped", json => json.WriteNumber("count", dropped)), false);
    }

    /// <summary>An event <see cref="NextAsync"/> gave was written.</summary>
    public void Written() => Gone();

    /// <summary>
    /// Completes once every event queued so far was written (or lost, or the connection ended): a reply written then
    /// comes after them.
    /// </summary>
    public Task CaughtUpAsync()
    {
        lock (_waiting)
        {
            var queued = Interlocked.Read(ref _queued);
            if (_completed || Interlocked.Read(ref _gone) >= queued) return Task.CompletedTask;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiting.Add((queued, done));
            return done.Task;
        }
    }

    /// <summary>No more events: the connection ended, and nothing waits for them.</summary>
    public void Complete()
    {
        _events.Writer.TryComplete();
        lock (_waiting)
        {
            _completed = true;
            foreach (var (_, done) in _waiting) done.TrySetResult();
            _waiting.Clear();
        }
    }

    private void Gone()
    {
        var gone = Interlocked.Increment(ref _gone);
        lock (_waiting)
        {
            for (var i = _waiting.Count - 1; i >= 0; i--)
            {
                if (_waiting[i].Queued > gone) continue;
                _waiting[i].Done.TrySetResult();
                _waiting.RemoveAt(i);
            }
        }
    }
}

/// <summary>
/// The events of <see cref="AutomationServer"/>: it watches the app (as its <see cref="IAppWatcher"/>) only while a
/// connection is subscribed, and sends each subscribed connection the events it asked for.
/// </summary>
/// <remarks>
/// <para>
/// The UI thread never waits on a client: what a frame tells the hub is noted (a frame's numbers go into a buffer
/// kept for the purpose; a tree or focus change becomes a line queued to the connections), and frames are sent in
/// batches from a timer thread. If more frames come between batches than the buffer holds, the batch says how many
/// were left out.
/// </para>
/// <para>
/// With no connection subscribed, the app has no watcher: producing a frame does nothing for the hub. The one thing
/// it does while nobody listens is keep the last <see cref="ConsoleBacklog"/> lines the app wrote to its console (from
/// when the server started), so a client that comes later sees what came before it.
/// </para>
/// </remarks>
internal sealed class AutomationEvents : IDisposable
{
    private const int FrameBuffer = 512;

    /// <summary>How many lines the app wrote to its console are kept for a client that subscribes later.</summary>
    public const int ConsoleBacklog = 500;

    /// <summary>The most lines a console batch holds; lines past it are left out and counted.</summary>
    private const int ConsoleBatch = 500;

    private static readonly TimeSpan s_batchInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan s_sampleInterval = TimeSpan.FromSeconds(1);

    private readonly Application _app;
    private readonly AutomationIds _ids;
    private readonly Watcher _watcher;
    private readonly Lock _lock = new();
    // The connections subscribed to something, and the frames noted since the last batch: under the lock.
    private readonly List<AutomationConnection> _subscribers = new();
    private readonly FrameRecord[] _frames = new FrameRecord[FrameBuffer];
    private int _frameCount;
    private long _framesLeftOut;
    private Timer? _batches;
    // The console lines kept, and those written since the last batch, and how many of those didn't fit: under the lock.
    private readonly Queue<ConsoleLine> _consoleKept = new();
    private readonly List<ConsoleLine> _consolePending = new();
    private long _consoleLeftOut;
    private readonly IDisposable _console;
    // The process's sampler and its timer, while a connection is subscribed to the process; the open windows' views,
    // as the UI thread last listed them, for the timer's thread to read: under the lock.
    private ProcessSampler? _sampler;
    private Timer? _sampling;
    private (long Id, IPlatformView View)[] _views = [];
    private bool _disposed;
    // Whether the app failed (told on whichever thread the platform tells it on, read when stopping).
    private volatile bool _failed;
    // On the UI thread: the structure version each window last showed.
    private readonly Dictionary<Window, int> _seen = new(ReferenceEqualityComparer.Instance);

    public AutomationEvents(Application app, AutomationIds ids)
    {
        _app = app;
        _ids = ids;
        _watcher = new Watcher(this);
        _console = ConsoleCapture.Listen(OnConsoleLine);
        _onFailed = OnFailed;
        _app.Failed += _onFailed;
    }

    private readonly Action<Exception> _onFailed;

    /// <summary>The most lines of an exception's report that go to the console.</summary>
    private const int FailureLines = 200;

    /// <summary>Sets what <paramref name="connection"/> is subscribed to (none, to unsubscribe). On the UI thread.</summary>
    public void Subscribe(AutomationConnection connection, AutomationEventKinds kinds)
    {
        bool any;
        lock (_lock)
        {
            var had = connection.Kinds;
            connection.Kinds = kinds;
            // The lines written before: first, under the lock, so no batch comes ahead of them.
            if ((kinds & ~had & AutomationEventKinds.Console) != 0) connection.Post(ConsoleLines(_consoleKept.ToArray(), 0, backlog: true));
            var listed = _subscribers.Contains(connection);
            if (kinds == AutomationEventKinds.None && listed) _subscribers.Remove(connection);
            else if (kinds != AutomationEventKinds.None && !listed) _subscribers.Add(connection);
            any = _subscribers.Count > 0;
            if (any && _batches is null)
            {
                _batches = new Timer(static hub => ((AutomationEvents)hub!).SendFrames(), this, s_batchInterval, s_batchInterval);
            }
            else if (!any && _batches is not null)
            {
                _batches.Dispose();
                _batches = null;
                _frameCount = 0;
                _framesLeftOut = 0;
                _consolePending.Clear();
                _consoleLeftOut = 0;
            }
            var sampling = _subscribers.Any(c => (c.Kinds & AutomationEventKinds.Process) != 0);
            if (sampling && _sampling is null)
            {
                _sampler = new ProcessSampler(_app.Dispatcher);
                _sampler.Probe();
                _sampling = new Timer(static hub => ((AutomationEvents)hub!).SendSample(), this, s_sampleInterval, s_sampleInterval);
            }
            else if (!sampling && _sampling is not null)
            {
                _sampling.Dispose();
                _sampling = null;
                _sampler!.Dispose();
                _sampler = null;
            }
        }
        if (any && _app.Watcher is null)
        {
            // What the windows show now is where changes are counted from.
            _seen.Clear();
            foreach (var window in _app.Windows) _seen[window] = window.ListingVersion;
        }
        _app.Watcher = any ? _watcher : null;
        if (any) ListViews();
    }

    /// <summary>
    /// The server stops: what was noted and not yet sent goes to the connections (their queues end with it, so each is
    /// written out before its connection closes), no more events, and the app is watched no longer. On any thread.
    /// </summary>
    public void Dispose()
    {
        _app.Failed -= _onFailed;
        SendFrames();
        var stopping = Line("stopping", json => json.WriteBoolean("failed", _failed));
        lock (_lock)
        {
            _disposed = true;
            // After what was noted (SendFrames sent it, under this lock's order), before each queue ends.
            foreach (var connection in _subscribers)
            {
                if ((connection.Kinds & AutomationEventKinds.Stopping) != 0) connection.Post(stopping);
            }
            _batches?.Dispose();
            _batches = null;
            _sampling?.Dispose();
            _sampling = null;
            _sampler?.Dispose();
            _sampler = null;
            foreach (var connection in _subscribers) connection.Complete();
            _subscribers.Clear();
        }
        // Outside the lock: a thread writing to the console holds the writer's lock and then wants this one.
        _console.Dispose();
        var dispatcher = _app.Dispatcher;
        if (!dispatcher.HasShutDown)
        {
            dispatcher.Post(() =>
            {
                if (ReferenceEquals(_app.Watcher, _watcher)) _app.Watcher = null;
            });
        }
    }

    /// <summary>A connection ended: it gets no more events. On the UI thread.</summary>
    public void Remove(AutomationConnection connection)
    {
        Subscribe(connection, AutomationEventKinds.None);
        connection.Complete();
    }

    private void OnFrame(Window window, in FrameReport report)
    {
        var windowId = _ids.IdOf(window);
        lock (_lock)
        {
            if (_frameCount < FrameBuffer) _frames[_frameCount++] = new FrameRecord(windowId, report);
            else _framesLeftOut++;
        }
        // Elements join, leave and change between frames; the frame that shows the change tells of it, once.
        if (_seen.TryGetValue(window, out var seen) && seen == report.ListingVersion) return;
        _seen[window] = report.ListingVersion;
        Send(AutomationEventKinds.Tree, Line("tree", json => json.WriteNumber("windowId", windowId)));
    }

    private void OnFocusChanged(Window window)
    {
        // Told as it moves: a move needn't redraw anything (an element with no look for focus), so no frame tells it.
        var windowId = _ids.IdOf(window);
        var focused = window.FocusedElement;
        var elementId = focused is null ? 0 : _ids.IdOf(focused);
        Send(AutomationEventKinds.Focus, Line("focus", json =>
        {
            json.WriteNumber("windowId", windowId);
            if (focused is null)
            {
                json.WriteNull("element");
                return;
            }
            json.WriteNumber("element", elementId);
            json.WriteString("type", focused.GetType().Name);
            if (ElementInspector.NameOf(focused) is { } name) json.WriteString("name", name);
        }));
    }

    private void OnWindowsChanged()
    {
        // A closed window's last state goes with it.
        foreach (var window in _seen.Keys.Where(w => !w.IsOpen).ToList()) _seen.Remove(window);
        ListViews();
        Send(AutomationEventKinds.Windows, Line("windows", static _ => { }));
    }

    /// <summary>Notes the open windows' views for the sampler, which reads them off the UI thread. On the UI thread.</summary>
    private void ListViews()
    {
        var views = new List<(long, IPlatformView)>();
        foreach (var window in _app.Windows)
        {
            if (window.View is { } view) views.Add((_ids.IdOf(window), view));
        }
        lock (_lock) _views = views.ToArray();
    }

    /// <summary>A line the app wrote to its console: kept, and sent with the next batch. On the thread that wrote it.</summary>
    private void OnConsoleLine(ConsoleLine line)
    {
        lock (_lock)
        {
            if (_disposed) return;
            if (_consoleKept.Count == ConsoleBacklog) _consoleKept.Dequeue();
            _consoleKept.Enqueue(line);
            if (_subscribers.Count == 0) return;
            if (_consolePending.Count < ConsoleBatch) _consolePending.Add(line);
            else _consoleLeftOut++;
        }
    }

    /// <summary>
    /// The app failed: its exception goes to the console's lines, on standard error, at once. The runtime writes its own
    /// report as the process dies, past <see cref="Console"/>, where the capture can't see it; and the app is about to
    /// stop serving, so this doesn't wait for the next batch.
    /// </summary>
    private void OnFailed(Exception exception)
    {
        _failed = true;
        string report;
        try
        {
            report = exception.ToString();
        }
        catch (Exception)
        {
            // Its message or stack trace threw: the type is all there is.
            report = exception.GetType().FullName ?? "An exception";
        }
        var now = DateTimeOffset.UtcNow;
        var lines = report.Split('\n');
        var count = Math.Min(lines.Length, FailureLines);
        for (var i = 0; i < count; i++)
        {
            var text = lines[i].TrimEnd('\r');
            if (text.Length > ConsoleCapture.MaxLine) text = text[..ConsoleCapture.MaxLine] + " […]";
            OnConsoleLine(new ConsoleLine(now, ConsoleStream.Error, i == 0 ? "The app failed: " + text : text));
        }
        if (lines.Length > count) OnConsoleLine(new ConsoleLine(now, ConsoleStream.Error, $"[… {lines.Length - count} more lines]"));
        SendFrames();
    }

    /// <summary>Sends the connections subscribed to the process a sample of it. On the sampling timer's thread.</summary>
    private void SendSample()
    {
        ProcessSampler? sampler;
        (long, IPlatformView)[] views;
        lock (_lock)
        {
            sampler = _sampler;
            views = _views;
        }
        if (sampler?.Sample(views) is { } line) Send(AutomationEventKinds.Process, line);
    }

    private void Send(AutomationEventKinds kind, byte[] line)
    {
        lock (_lock)
        {
            foreach (var connection in _subscribers)
            {
                if ((connection.Kinds & kind) != 0) connection.Post(line);
            }
        }
    }

    private void OnReloaded(ReloadReport report)
    {
        Send(AutomationEventKinds.Reload, Line("reload", json =>
        {
            json.WriteNumber("reloads", report.Number);
            json.WriteStartArray("types");
            foreach (var type in report.Types) json.WriteStringValue(type.FullName ?? type.Name);
            json.WriteEndArray();
            json.WriteStartArray("windows");
            foreach (var window in report.Windows)
            {
                json.WriteStartObject();
                json.WriteNumber("windowId", _ids.IdOf(window.Window));
                json.WriteBoolean("rebuilt", window.Rebuilt);
                if (window.FocusRestored is { } focus) json.WriteBoolean("focusRestored", focus);
                json.WriteNumber("scrollsRestored", window.ScrollsRestored);
                json.WriteNumber("scrollsLost", window.ScrollsLost);
                if (window.Error is { } error) json.WriteString("error", $"{error.GetType().Name}: {error.Message}");
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }));
    }

    /// <summary>
    /// Sends what was noted since the last batch (console lines, frames) to the connections subscribed to them. On the
    /// timer's thread, or wherever a failure is told or the server stops.
    /// </summary>
    private void SendFrames()
    {
        // The timer's batches, a failure told and the server stopping may come at once: one batch at a time, in order.
        lock (_sending) SendBatch();
    }

    private readonly Lock _sending = new();

    private void SendBatch()
    {
        // The UI thread is probed at this pace, so that a stall shorter than the time between samples shows in them.
        ProcessSampler? sampler;
        lock (_lock) sampler = _sampler;
        sampler?.Probe();
        // Text that has waited for a line break long enough is told as it is, into this batch.
        ConsoleCapture.TellWaiting();
        ConsoleLine[]? console = null;
        long consoleLeftOut;
        lock (_lock)
        {
            if (_consolePending.Count > 0 || _consoleLeftOut > 0)
            {
                console = _consolePending.ToArray();
                _consolePending.Clear();
            }
            consoleLeftOut = _consoleLeftOut;
            _consoleLeftOut = 0;
        }
        if (console is not null) Send(AutomationEventKinds.Console, ConsoleLines(console, consoleLeftOut, backlog: false));

        FrameRecord[] frames;
        long leftOut;
        lock (_lock)
        {
            if (_frameCount == 0 && _framesLeftOut == 0) return;
            frames = _frames.AsSpan(0, _frameCount).ToArray();
            leftOut = _framesLeftOut;
            _frameCount = 0;
            _framesLeftOut = 0;
        }
        var line = Line("frames", json =>
        {
            json.WriteStartArray("frames");
            foreach (var frame in frames) frame.Write(json);
            json.WriteEndArray();
            if (leftOut > 0) json.WriteNumber("leftOut", leftOut);
        });
        Send(AutomationEventKinds.Frames, line);
    }

    /// <summary>A <c>console</c> event: lines the app wrote, and how many more were left out of the batch.</summary>
    private static byte[] ConsoleLines(ConsoleLine[] lines, long leftOut, bool backlog) => Line("console", json =>
    {
        if (backlog) json.WriteBoolean("backlog", true);
        json.WriteStartArray("lines");
        foreach (var line in lines)
        {
            json.WriteStartObject();
            json.WriteNumber("time", line.Time.ToUnixTimeMilliseconds());
            json.WriteString("stream", line.Stream == ConsoleStream.Error ? "error" : "out");
            json.WriteString("text", line.Text);
            if (line.Partial) json.WriteBoolean("partial", true);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        if (leftOut > 0) json.WriteNumber("leftOut", leftOut);
    });

    /// <summary>An event line: <c>{"event": name, ...}</c> and a line break.</summary>
    public static byte[] Line(string name, Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("event", name);
            write(json);
            json.WriteEndObject();
        }
        buffer.Write("\n"u8);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Reads <c>subscribe</c>'s <c>events</c>: a list of names, or one string of them separated by commas.</summary>
    public static AutomationEventKinds Parse(JsonElement events)
    {
        var names = events.ValueKind switch
        {
            JsonValueKind.Array => events.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : throw Unknown(e.ToString())),
            JsonValueKind.String => events.GetString()!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            _ => throw new AutomationException("\"events\" is a list of event names, or a string of them separated by commas."),
        };
        var kinds = AutomationEventKinds.None;
        foreach (var name in names)
        {
            kinds |= name switch
            {
                "frames" => AutomationEventKinds.Frames,
                "tree" => AutomationEventKinds.Tree,
                "focus" => AutomationEventKinds.Focus,
                "windows" => AutomationEventKinds.Windows,
                "reload" => AutomationEventKinds.Reload,
                "process" => AutomationEventKinds.Process,
                "console" => AutomationEventKinds.Console,
                "stopping" => AutomationEventKinds.Stopping,
                "all" => AutomationEventKinds.All,
                _ => throw Unknown(name),
            };
        }
        return kinds;

        static AutomationException Unknown(string name) =>
            new($"There is no event \"{name}\": frames, tree, focus, windows, reload, process, console, stopping, or all.");
    }

    /// <summary>A frame as noted on the UI thread: numbers only, written out on the timer's thread.</summary>
    private readonly record struct FrameRecord(long WindowId, FrameReport Report)
    {
        public void Write(Utf8JsonWriter json)
        {
            json.WriteStartObject();
            json.WriteNumber("windowId", WindowId);
            json.WriteNumber("frame", Report.Frame);
            json.WriteNumber("time", Math.Round(Report.TargetTime.TotalMilliseconds, 3));
            // Milliseconds each part took: before layout (animations, per-frame handlers), layout, composition.
            var layoutStart = Report.LayoutStart == 0 ? Report.Start : Report.LayoutStart;
            json.WriteNumber("before", Milliseconds(Report.Start, layoutStart));
            json.WriteNumber("layout", Milliseconds(layoutStart, Report.ComposeStart));
            json.WriteNumber("compose", Milliseconds(Report.ComposeStart, Report.End));
            json.WriteNumber("total", Milliseconds(Report.Start, Report.End));
            if (Report.Damage is { } damage) ElementInspector.WriteRect(json, "damage", damage);
            json.WriteEndObject();
        }

        private static double Milliseconds(long from, long to) => Math.Round(Stopwatch.GetElapsedTime(from, to).TotalMilliseconds, 3);
    }

    private sealed class Watcher(AutomationEvents hub) : IAppWatcher
    {
        public void OnFrame(Window window, in FrameReport report) => hub.OnFrame(window, report);

        public void OnFocusChanged(Window window) => hub.OnFocusChanged(window);

        public void OnWindowsChanged() => hub.OnWindowsChanged();

        public void OnReloaded(ReloadReport report) => hub.OnReloaded(report);
    }
}
