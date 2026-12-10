using System.Buffers;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;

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

    All = Frames | Tree | Focus | Windows | Reload,
}

/// <summary>
/// One client's connection, as the events sent to it see it: what it subscribed to, and a queue of event lines that
/// the server writes to it off the UI thread. The queue is bounded: a client that doesn't keep up loses the oldest
/// events, and is told how many before the next one it gets.
/// </summary>
internal sealed class AutomationConnection
{
    private const int Capacity = 256;
    private readonly Channel<byte[]> _events;
    private long _dropped;
    // An event read after some were lost, sent after the note that says so: only the one reader touches it.
    private byte[]? _held;

    public AutomationConnection()
    {
        _events = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ => Interlocked.Increment(ref _dropped));
    }

    /// <summary>What it subscribed to; read and written under the hub's lock.</summary>
    public AutomationEventKinds Kinds { get; set; }

    /// <summary>Queues an event line (with its line break), without waiting.</summary>
    public void Post(byte[] line) => _events.Writer.TryWrite(line);

    /// <summary>The next line to write: a note of events lost, if some were, else the next event.</summary>
    /// <remarks>One reader at a time (the connection's sender).</remarks>
    public async ValueTask<byte[]> NextAsync(CancellationToken cancellation)
    {
        if (_held is { } held)
        {
            _held = null;
            return held;
        }
        var line = await _events.Reader.ReadAsync(cancellation).ConfigureAwait(false);
        var dropped = Interlocked.Exchange(ref _dropped, 0);
        if (dropped == 0) return line;
        // The lost ones came before this one: say so first, then send it, ahead of the events queued after it.
        _held = line;
        return AutomationEvents.Line("dropped", json => json.WriteNumber("count", dropped));
    }

    /// <summary>No more events: the connection ended.</summary>
    public void Complete() => _events.Writer.TryComplete();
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
/// With no connection subscribed, the app has no watcher: producing a frame does nothing for the hub.
/// </para>
/// </remarks>
internal sealed class AutomationEvents : IDisposable
{
    private const int FrameBuffer = 512;
    private static readonly TimeSpan s_batchInterval = TimeSpan.FromMilliseconds(100);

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
    // On the UI thread: the structure version each window last showed.
    private readonly Dictionary<Window, int> _seen = new(ReferenceEqualityComparer.Instance);

    public AutomationEvents(Application app, AutomationIds ids)
    {
        _app = app;
        _ids = ids;
        _watcher = new Watcher(this);
    }

    /// <summary>Sets what <paramref name="connection"/> is subscribed to (none, to unsubscribe). On the UI thread.</summary>
    public void Subscribe(AutomationConnection connection, AutomationEventKinds kinds)
    {
        bool any;
        lock (_lock)
        {
            connection.Kinds = kinds;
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
            }
        }
        if (any && _app.Watcher is null)
        {
            // What the windows show now is where changes are counted from.
            _seen.Clear();
            foreach (var window in _app.Windows) _seen[window] = window.ListingVersion;
        }
        _app.Watcher = any ? _watcher : null;
    }

    /// <summary>The server stops: no more events, and the app is watched no longer. On any thread.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _batches?.Dispose();
            _batches = null;
            foreach (var connection in _subscribers) connection.Complete();
            _subscribers.Clear();
        }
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
        Send(AutomationEventKinds.Windows, Line("windows", static _ => { }));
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

    /// <summary>Sends the frames noted since the last batch to the connections subscribed to frames. On the timer's thread.</summary>
    private void SendFrames()
    {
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
                "all" => AutomationEventKinds.All,
                _ => throw Unknown(name),
            };
        }
        return kinds;

        static AutomationException Unknown(string name) =>
            new($"There is no event \"{name}\": frames, tree, focus, windows, reload, or all.");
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
