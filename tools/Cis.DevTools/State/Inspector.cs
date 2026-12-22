using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Cis.Reactive;
using Cis.Threading;
using Cis.UI.Automation;

namespace Cis.DevTools;

/// <summary>Where the connection to the app inspected is.</summary>
public enum ConnectionState
{
    /// <summary>Waiting for the app to serve automation at the socket (it may still be starting, or restarting).</summary>
    Connecting,

    /// <summary>Connected: the tree and events come from the app.</summary>
    Connected,
}

/// <summary>A row of the element tree as shown: an element, and whether its children are shown under it.</summary>
public readonly record struct TreeRow(ElementNode Node, bool Expanded);

/// <summary>
/// What DevTools knows of the app it inspects, and what it asks of it: the connection to the app's automation socket,
/// its windows, the element tree of the window inspected, the element selected and its details, the element hovered
/// (highlighted in the app's window), picking, paint flashing, the events log and the frames told of.
/// </summary>
/// <remarks>
/// <para>
/// It lives on DevTools' UI thread and outside its window's content, so a hot reload of DevTools keeps it. Requests go
/// one at a time on one connection (<see cref="AutomationClient"/> pairs each reply with its request); what comes back
/// sets signals on the UI thread, as the continuations of what it awaits run there.
/// </para>
/// <para>
/// Every request names the window inspected (<c>windowId</c>) and asks the app not to wait for its window to settle
/// (<c>settle: 0</c>): an app whose window always animates would otherwise hold each request for the time a settle
/// may take. The tree is fetched again when the app tells it changed, one fetch at a time, at most every
/// <see cref="TreeInterval"/>; ids die with what they named (a hot reload rebuilds the window's content), so the
/// selection and the rows shown open follow the element in the same place.
/// </para>
/// <para>
/// When the connection ends (the app quits, or <c>dotnet watch</c> restarts it), DevTools waits for the app to serve
/// again and starts over: the app's overlay went with the old connection, so paint flashing is turned on again if it
/// was.
/// </para>
/// </remarks>
public sealed class Inspector : IDisposable
{
    /// <summary>How long after fetching the tree it is fetched again at the soonest, however often it changes.</summary>
    public static readonly TimeSpan TreeInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>How many entries the events log keeps.</summary>
    public const int LogCapacity = 500;

    /// <summary>How many levels of the tree show their children when a window's tree first comes.</summary>
    public const int OpenLevels = 6;

    private readonly Dispatcher _dispatcher;
    private readonly CancellationTokenSource _closing = new();
    private readonly Func<DateTimeOffset> _now;
    private AutomationClient? _client;
    // Counts connections, so work begun on one ends quietly when another has taken its place.
    private int _connection;

    private readonly HashSet<long> _expanded = new();
    private readonly Signal<int> _expansion = new(0);
    // Whether the tree of the window inspected has come since it was chosen (rows open by default then).
    private bool _treeCame;

    private bool _fetchingTree;
    private bool _treeAgain;
    private readonly DispatcherTimer _treeTimer;
    private readonly Resource<long?, ElementDetails?> _details;
    private bool _highlighting;
    private int _pick;

    /// <param name="socketPath">The app's automation socket (the path its <c>CIS_AUTOMATION</c> was set to).</param>
    /// <param name="dispatcher">DevTools' UI thread.</param>
    /// <param name="now">The time log entries are stamped with: the dispatcher's clock unless given.</param>
    public Inspector(string socketPath, Dispatcher dispatcher, Func<DateTimeOffset>? now = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(socketPath);
        ArgumentNullException.ThrowIfNull(dispatcher);
        SocketPath = socketPath;
        _dispatcher = dispatcher;
        _now = now ?? dispatcher.Time.GetLocalNow;
        _treeTimer = dispatcher.CreateTimer(() => RequestTree());
        Rows = new Computed<IReadOnlyList<TreeRow>>(ListRows);
        // Fetched for the element selected; fetched again with each tree the app sends (see Adopt).
        _details = new(dispatcher, () => Selected.Value, FetchDetailsAsync, null);
    }

    /// <summary>The app's automation socket.</summary>
    public string SocketPath { get; }

    public Signal<ConnectionState> Connection { get; } = new(ConnectionState.Connecting);

    /// <summary>The app's windows, as last listed.</summary>
    public Signal<IReadOnlyList<TargetWindow>> Windows { get; } = new([]);

    /// <summary>The window inspected; null before the app's windows are known, or when it has none.</summary>
    public Signal<long?> WindowId { get; } = new(null);

    /// <summary>The element tree of the window inspected, as last fetched.</summary>
    public Signal<ElementTree?> Tree { get; } = new(null);

    /// <summary>The tree's rows shown: each element whose ancestors all show their children, in order.</summary>
    public Computed<IReadOnlyList<TreeRow>> Rows { get; }

    /// <summary>The element selected, whose details are shown.</summary>
    public Signal<long?> Selected { get; } = new(null);

    /// <summary>
    /// The details of the element selected, as last fetched (those of the element selected before while another's are
    /// fetched); null while none is selected.
    /// </summary>
    public IReadOnlySignal<ElementDetails?> Details => _details.Latest;

    /// <summary>The element under the pointer in DevTools, highlighted in the app's window.</summary>
    public Signal<long?> Hovered { get; } = new(null);

    /// <summary>The element highlighted in the app's window, as the app last said; it follows <see cref="Hovered"/>.</summary>
    public Signal<long?> Highlighted { get; } = new(null);

    /// <summary>Whether the user is picking an element in the app's window.</summary>
    public Signal<bool> Picking { get; } = new(false);

    /// <summary>Whether the app's window flashes what each frame redraws.</summary>
    public Signal<bool> Flashing { get; } = new(false);

    /// <summary>The events log, the newest first, up to <see cref="LogCapacity"/> entries.</summary>
    public ReactiveList<LogEntry> Log { get; } = new();

    /// <summary>The frames the app told of while <see cref="WatchingFrames"/>.</summary>
    public FrameHistory Frames { get; } = new();

    /// <summary>Whether the app tells of every frame (only while the timeline shows them: it costs the app a little).</summary>
    public Signal<bool> WatchingFrames { get; } = new(false);

    /// <summary>
    /// Whether the app last said it tells of every frame: it follows <see cref="WatchingFrames"/> once the app answered
    /// the subscription, and no frame is told after it says it no longer tells of them (its answer comes in order with
    /// its events).
    /// </summary>
    public Signal<bool> AppTellsFrames { get; } = new(false);

    /// <summary>Why the window inspected asks for frames, as last asked (<see cref="AskFrameReasons"/>).</summary>
    public Signal<string?> FrameReasons { get; } = new(null);

    /// <summary>How many hot reloads the app has had.</summary>
    public Signal<int> Reloads { get; } = new(0);

    /// <summary>The samples of the app's process (CPU, memory, collections, threads, the UI thread's wait), one a second.</summary>
    public ProcessHistory Process { get; } = new();

    /// <summary>What the app wrote to its console.</summary>
    public ConsoleLog Console { get; } = new();

    /// <summary>
    /// Whether the app reports its process and console (a Cis from before they were reported doesn't); true until an
    /// app connected to says it doesn't.
    /// </summary>
    public Signal<bool> AppReportsProcess { get; } = new(true);

    /// <summary>
    /// The app said it quit (it stops serving, not having failed): raised on the UI thread, before the connection ends
    /// and DevTools waits for the app to serve again. Not raised when the app failed, nor when the connection just ends
    /// (the process was killed, or <c>dotnet watch</c> restarts it), nor by an app from before it told of stopping.
    /// </summary>
    public event Action? AppQuit;

    /// <summary>Whether <paramref name="id"/>'s children are shown; reading it tracks the rows open.</summary>
    public bool IsExpanded(long id)
    {
        _ = _expansion.Value;
        return _expanded.Contains(id);
    }

    /// <summary>Connects to the app, and keeps connecting again whenever the connection ends, until disposed.</summary>
    public void Start()
    {
        _dispatcher.VerifyAccess();
        _ = _dispatcher.Observe(RunAsync());
    }

    /// <summary>Inspects another of the app's windows.</summary>
    public void InspectWindow(long id)
    {
        if (WindowId.Peek() == id) return;
        WindowId.Value = id;
        ForgetTree();
        if (Flashing.Peek()) _ = _dispatcher.Observe(SendFlash(true));
        RequestTree();
    }

    /// <summary>Selects an element (null for none), showing the rows its ancestors are in, and fetches its details.</summary>
    public void Select(long? id)
    {
        // Selected again, an element's details are fetched again: they may have changed since.
        if (Selected.Peek() == id) _ = _details.Reload();
        Selected.Value = id;
        if (id is { } shown && Tree.Peek()?.Find(shown) is { } node && Reveal(node)) _expansion.Value++;
    }

    /// <summary>
    /// The elements of the tree whose type or name holds <paramref name="query"/> (case aside), in the tree's order;
    /// none for an empty query. Reading it tracks the tree.
    /// </summary>
    public List<ElementNode> Matches(string query)
    {
        var found = new List<ElementNode>();
        var words = query.Trim();
        if (words.Length == 0 || Tree.Value is not { } tree) return found;
        foreach (var root in tree.Roots) Collect(root);
        return found;

        void Collect(ElementNode node)
        {
            if (node.Type.Contains(words, StringComparison.OrdinalIgnoreCase) ||
                node.Name?.Contains(words, StringComparison.OrdinalIgnoreCase) == true)
            {
                found.Add(node);
            }
            foreach (var child in node.Children) Collect(child);
        }
    }

    /// <summary>
    /// Selects the next element matching <paramref name="query"/> after the one selected (the first, if the selection
    /// doesn't match or <paramref name="fromStart"/>), wrapping round; <paramref name="backward"/> for the one before.
    /// Its rows' ancestors open, and the tree scrolls to it.
    /// </summary>
    public void FindNext(string query, bool fromStart = false, bool backward = false)
    {
        var matches = Reactive.Reactive.Untracked(() => Matches(query));
        if (matches.Count == 0) return;
        var at = fromStart ? -1 : matches.FindIndex(n => n.Id == Selected.Peek());
        var next = at < 0 ? (backward ? matches.Count - 1 : 0) : (at + (backward ? matches.Count - 1 : 1)) % matches.Count;
        Select(matches[next].Id);
    }

    /// <summary>Shows or hides the children of an element's row.</summary>
    public void Expand(long id, bool expanded)
    {
        if (expanded ? _expanded.Add(id) : _expanded.Remove(id)) _expansion.Value++;
    }

    /// <summary>Highlights an element in the app's window (null for none): what the pointer is over in DevTools.</summary>
    public void Hover(long? id)
    {
        Hovered.Value = id;
        if (!_highlighting) _ = _dispatcher.Observe(HighlightAsync());
    }

    /// <summary>Starts picking an element in the app's window, or ends it if under way.</summary>
    public void Pick() => _ = _dispatcher.Observe(PickAsync());

    /// <summary>Turns paint flashing in the app's window on or off.</summary>
    public void Flash(bool on)
    {
        Flashing.Value = on;
        _ = _dispatcher.Observe(SendFlash(on));
    }

    /// <summary>Has the app tell of every frame, or stop telling.</summary>
    public void WatchFrames(bool on)
    {
        if (WatchingFrames.Peek() == on) return;
        WatchingFrames.Value = on;
        _ = _dispatcher.Observe(SubscribeAsync(_connection));
    }

    /// <summary>Empties the events log.</summary>
    public void ClearLog() => Log.Clear();

    /// <summary>Asks why the window inspected asks for frames (<see cref="FrameReasons"/>).</summary>
    public void AskFrameReasons() => _ = _dispatcher.Observe(FrameReasonsAsync());

    public void Dispose()
    {
        _closing.Cancel();
        _treeTimer.Dispose();
        _details.Dispose();
        _client?.Dispose();
        _client = null;
    }

    // ---- The connection ----------------------------------------------------------------------------------------

    private async Task RunAsync()
    {
        string? refused = null;
        while (!_closing.IsCancellationRequested)
        {
            AutomationClient? client;
            try
            {
                client = await AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(2), _closing.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (UnauthorizedAccessException e)
            {
                // Windows: the app runs as an administrator, which DevTools doesn't, and restarting it may change that.
                if (refused != e.Message) Console.Note(_now(), refused = e.Message);
                client = null;
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
            if (client is null) continue;
            refused = null;
            var connection = ++_connection;
            _client = client;
            Connection.Value = ConnectionState.Connected;
            Add(LogKind.Connection, $"Connected to {SocketPath}.");
            await StartAsync(connection);
            try
            {
                while (await client.ReadEventAsync(_closing.Token) is { } received)
                {
                    using var json = JsonDocument.Parse(received.Json);
                    OnEvent(received.Name, json.RootElement);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (_client == client) _client = null;
                client.Dispose();
            }
            // The app quit or restarts: what was asked of it went with the connection.
            Connection.Value = ConnectionState.Connecting;
            Process.Break();
            Console.Note(_now(), "The connection ended; waiting for the app to serve again.");
            Picking.Value = false;
            Highlighted.Value = null;
            Add(LogKind.Connection, "The connection ended; waiting for the app to serve again.");
        }
    }

    private async Task StartAsync(int connection)
    {
        await SubscribeAsync(connection);
        await RefreshWindowsAsync();
        if (connection != _connection) return;
        if (Flashing.Peek()) await SendFlash(true);
        RequestTree();
        if (Hovered.Peek() is not null) _ = _dispatcher.Observe(HighlightAsync());
    }

    private async Task SubscribeAsync(int connection)
    {
        if (connection != _connection || _client is null) return;
        var frames = WatchingFrames.Peek();
        var kinds = frames ? "tree,focus,windows,reload,frames" : "tree,focus,windows,reload";
        var reply = await SendAsync(Request("subscribe", window: false, json => json.WriteString("events", kinds + ",process,console,stopping")));
        // An app from before it told of stopping refuses the lot: the process and the console it may still tell.
        if (reply is { Ok: false } && connection == _connection)
            reply = await SendAsync(Request("subscribe", window: false, json => json.WriteString("events", kinds + ",process,console")));
        if (reply is null || reply.Ok || connection != _connection)
        {
            if (reply is { Ok: true })
            {
                AppReportsProcess.Value = true;
                AppTellsFrames.Value = frames;
            }
            return;
        }
        // An app from before the process and the console were told of refuses those too: the rest it still tells.
        AppReportsProcess.Value = false;
        reply = await SendAsync(Request("subscribe", window: false, json => json.WriteString("events", kinds)));
        if (reply is { Ok: false }) Add(LogKind.Error, $"The app refused the events DevTools asked for: {reply.Error}");
        else if (reply is { Ok: true } && connection == _connection) AppTellsFrames.Value = frames;
    }

    private async Task RefreshWindowsAsync()
    {
        var reply = await SendAsync(Request("windows", window: false));
        if (reply is not { Ok: true }) return;
        using var json = JsonDocument.Parse(reply.Json);
        var windows = TargetWindow.ListIn(json.RootElement);
        Windows.Value = windows;
        if (json.RootElement.TryGetProperty("reloads", out var reloads)) Reloads.Value = reloads.GetInt32();
        if (WindowId.Peek() is { } id && windows.Any(w => w.Id == id)) return;
        var chosen = windows.FirstOrDefault(w => w.HasKeyboard) ?? (windows.Count > 0 ? windows[0] : null);
        WindowId.Value = chosen?.Id;
        ForgetTree();
    }

    private void OnEvent(string name, JsonElement json)
    {
        switch (name)
        {
            case "tree":
                if (json.GetProperty("windowId").GetInt64() == WindowId.Peek()) RequestTree();
                break;
            case "focus":
                Add(LogKind.Focus, json.GetProperty("element").ValueKind == JsonValueKind.Null
                    ? "The keyboard left every element."
                    : $"Focus: {Describe(json)}.");
                if (json.GetProperty("windowId").GetInt64() == WindowId.Peek()) RequestTree();
                break;
            case "windows":
                Add(LogKind.Windows, "A window opened or closed.");
                _ = _dispatcher.Observe(WindowsChangedAsync());
                break;
            case "reload":
                Reloads.Value = json.GetProperty("reloads").GetInt32();
                Add(LogKind.Reload, DescribeReload(json));
                RequestTree();
                break;
            case "pick":
                OnPicked(json);
                break;
            case "frames":
                Frames.Add(json);
                break;
            case "process":
                Process.Add(json, _now());
                break;
            case "console":
                Console.Add(json, _now());
                break;
            case "stopping":
                if (json.GetProperty("failed").GetBoolean())
                {
                    Add(LogKind.Error, "The app failed: what it wrote last is in the console.");
                }
                else
                {
                    Add(LogKind.Connection, "The app quit.");
                    AppQuit?.Invoke();
                }
                break;
            case "dropped":
                Add(LogKind.Connection, $"The app left out {json.GetProperty("count").GetInt64()} events DevTools didn't read in time.");
                RequestTree();
                break;
        }
    }

    private async Task WindowsChangedAsync()
    {
        await RefreshWindowsAsync();
        RequestTree();
    }

    // ---- The tree ----------------------------------------------------------------------------------------------

    private void RequestTree()
    {
        if (_fetchingTree || _treeTimer.IsScheduled)
        {
            _treeAgain = true;
            return;
        }
        _ = _dispatcher.Observe(FetchTreeAsync());
    }

    private async Task FetchTreeAsync()
    {
        _fetchingTree = true;
        try
        {
            _treeAgain = false;
            await FetchTreeOnceAsync();
        }
        finally
        {
            _fetchingTree = false;
        }
        // Asked for again meanwhile (the tree changed, or another window was chosen and this reply was for the last):
        // fetched again, not sooner than the interval. However the fetch ended, or the window chosen would wait for its
        // tree to change before it showed.
        if (_treeAgain) _treeTimer.Start(TreeInterval);
    }

    private async Task FetchTreeOnceAsync()
    {
        if (WindowId.Peek() is not { } window)
        {
            Tree.Value = null;
            return;
        }
        var reply = await SendAsync(Request("elements"));
        // For a window no longer inspected: the one chosen since asked for its own, which comes after this.
        if (reply is null || WindowId.Peek() != window) return;
        // The window closed meanwhile: the windows event that tells of it chooses another.
        if (!reply.Ok) return;
        using var json = JsonDocument.Parse(reply.Json);
        Adopt(ElementTree.Read(window, json.RootElement));
    }

    /// <summary>
    /// Takes a fetched tree in place of the last: rows open and the selection stay on the same elements, or where ids
    /// changed (a hot reload) on the elements in the same places.
    /// </summary>
    private void Adopt(ElementTree tree) => Reactive.Reactive.Batch(tree, AdoptNow);

    // In one batch, so the details are fetched once, for the selection as it ends up (a new one, or the same again).
    private void AdoptNow(ElementTree tree)
    {
        var old = Tree.Peek();
        if (!_treeCame)
        {
            _treeCame = true;
            foreach (var root in tree.Roots) OpenLevelsOf(root);
        }
        else if (old is not null)
        {
            // A popup opened since shows its first levels, as the content did.
            foreach (var root in tree.Roots)
            {
                if (root.IsPopup && old.Find(root.Id) is null) OpenLevelsOf(root);
            }
            foreach (var id in _expanded.ToList())
            {
                if (tree.Find(id) is not null) continue;
                _expanded.Remove(id);
                if (old.Find(id) is { } was && tree.FindByPath(was.Path()) is { } now && now.Type == was.Type) _expanded.Add(now.Id);
            }
        }
        if (Selected.Peek() is { } selected && tree.Find(selected) is null)
        {
            var now = old?.Find(selected) is { } was ? tree.FindByPath(was.Path()) : null;
            Selected.Value = now?.Id;
            if (now is not null) Reveal(now);
        }
        if (Hovered.Peek() is { } hovered && tree.Find(hovered) is null) Hover(null);
        Tree.Value = tree;
        _expansion.Value++;
        // The element selected may have changed with the tree. A fetch under way isn't cancelled: one more follows it,
        // so an app whose tree changes faster than it answers still gets its details shown, one request at a time.
        _ = _details.Reload();
    }

    private void OpenLevelsOf(ElementNode? node)
    {
        if (node is null || node.Depth >= OpenLevels) return;
        _expanded.Add(node.Id);
        foreach (var child in node.Children) OpenLevelsOf(child);
    }

    /// <summary>Shows the rows of the element's ancestors' children; returns whether any was hidden.</summary>
    private bool Reveal(ElementNode node)
    {
        var changed = false;
        for (var parent = node.Parent; parent is not null; parent = parent.Parent) changed |= _expanded.Add(parent.Id);
        return changed;
    }

    private void ForgetTree()
    {
        Tree.Value = null;
        _treeCame = false;
        _expanded.Clear();
        _expansion.Value++;
        Selected.Value = null;
        Hovered.Value = null;
        Highlighted.Value = null;
    }

    private List<TreeRow> ListRows()
    {
        _ = _expansion.Value;
        var rows = new List<TreeRow>();
        if (Tree.Value is { } tree)
        {
            foreach (var root in tree.Roots) Add(root);
        }
        return rows;

        void Add(ElementNode node)
        {
            var open = _expanded.Contains(node.Id);
            rows.Add(new TreeRow(node, open));
            if (!open) return;
            foreach (var child in node.Children) Add(child);
        }
    }

    // ---- The element selected ------------------------------------------------------------------------------------

    private async Task<ElementDetails?> FetchDetailsAsync(long? selected, CancellationToken cancellation)
    {
        if (selected is not { } id) return null;
        var reply = await SendAsync(Request("element", window: true, json => json.WriteNumber("element", id)), cancellation);
        // No connection: the details shown stay until the app answers again.
        if (reply is null) return _details.Latest.Peek();
        // Gone since the tree was fetched: the next tree, which the app tells of, moves the selection.
        if (!reply.Ok) return null;
        using var json = JsonDocument.Parse(reply.Json);
        return ElementDetails.Read(json.RootElement);
    }

    // ---- The overlay in the app's window ---------------------------------------------------------------------------

    // One highlight request at a time: the pointer moving over many rows sends only where it ended up.
    private async Task HighlightAsync()
    {
        _highlighting = true;
        try
        {
            while (_client is not null && Hovered.Peek() != Highlighted.Peek())
            {
                var target = Hovered.Peek();
                var reply = await SendAsync(target is { } id
                    ? Request("highlight", window: true, json => json.WriteNumber("element", id))
                    : Request("highlight", window: true, json => json.WriteBoolean("clear", true)));
                if (reply is null) return;
                // An element gone meanwhile highlights nothing; the tree that comes next drops it.
                Highlighted.Value = reply.Ok ? target : null;
                if (!reply.Ok && Hovered.Peek() == target) return;
            }
        }
        finally
        {
            _highlighting = false;
        }
    }

    private async Task PickAsync()
    {
        if (Picking.Peek())
        {
            Picking.Value = false;
            _ = await SendAsync(Request("pick", window: true, json => json.WriteBoolean("cancel", true)));
            return;
        }
        var reply = await SendAsync(Request("pick"));
        if (reply is not { Ok: true }) return;
        using var json = JsonDocument.Parse(reply.Json);
        _pick = json.RootElement.GetProperty("pick").GetInt32();
        Picking.Value = true;
    }

    private void OnPicked(JsonElement json)
    {
        // The end of a pick before the one under way (ended to start this one) changes nothing.
        if (json.GetProperty("pick").GetInt32() != _pick) return;
        Picking.Value = false;
        if (json.GetProperty("element").ValueKind == JsonValueKind.Null)
        {
            Add(LogKind.Pick, "Picking ended without an element.");
            return;
        }
        Add(LogKind.Pick, $"Picked {Describe(json)}.");
        var windowId = json.GetProperty("windowId").GetInt64();
        if (windowId != WindowId.Peek()) InspectWindow(windowId);
        Select(json.GetProperty("element").GetInt64());
        // The tree fetched since may not have it yet: the next one shows its row.
        RequestTree();
    }

    private async Task SendFlash(bool on)
    {
        _ = await SendAsync(Request("flash", window: true, json => json.WriteBoolean("on", on)));
    }

    private async Task FrameReasonsAsync()
    {
        var reply = await SendAsync(Request("frames"));
        if (reply is null) return;
        FrameReasons.Value = reply.Ok ? reply.Text?.TrimEnd('\n') : reply.Error;
    }

    // ---- Requests ----------------------------------------------------------------------------------------------

    private string Request(string command, bool window = true, Action<Utf8JsonWriter>? more = null)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("command", command);
            if (window && WindowId.Peek() is { } id) json.WriteNumber("windowId", id);
            json.WriteNumber("settle", 0);
            more?.Invoke(json);
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Sends a request on the connection; null if there is none, it ended before the reply came, or the request was
    /// cancelled (its reply, when it comes, is skipped).
    /// </summary>
    private async Task<AutomationReply?> SendAsync(string request, CancellationToken cancellation = default)
    {
        if (_client is not { } client) return null;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token, cancellation);
        try
        {
            return await client.SendAsync(request, cancel.Token);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The connection ended: the loop reading events sees it end and connects again.
            return null;
        }
    }

    // ---- The log -----------------------------------------------------------------------------------------------

    private void Add(LogKind kind, string text)
    {
        // The oldest goes as the newest comes, in one batch: the list showing them moves its rows down one.
        Reactive.Reactive.Batch(() =>
        {
            if (Log.Peek().Count >= LogCapacity) Log.RemoveRange(LogCapacity - 1, Log.Peek().Count - LogCapacity + 1);
            Log.Insert(0, new LogEntry(_now(), kind, text));
        });
    }

    private static string Describe(JsonElement json)
    {
        var type = json.GetProperty("type").GetString();
        var id = json.GetProperty("element").GetInt64();
        return json.TryGetProperty("name", out var name) ? $"{type} \"{name.GetString()}\" #{id}" : $"{type} #{id}";
    }

    /// <summary>
    /// The types a hot reload changed as the user wrote them: a nested type the compiler made (a lambda's closure,
    /// "ReaderView+&lt;&gt;c") stands for the type it is in, and those of its own (a collection's array,
    /// "&lt;&gt;z__ReadOnlyArray") are left out; each once, in the order they came.
    /// </summary>
    public static List<string> SourceTypes(IEnumerable<string> types)
    {
        var written = new List<string>();
        foreach (var type in types)
        {
            var name = type;
            // The compiler's nested types are after a '+' and start with '<'; ours stop at the first of them.
            var nested = name.IndexOf("+<", StringComparison.Ordinal);
            if (nested >= 0) name = name[..nested];
            var simple = name[(name.LastIndexOf('.') + 1)..];
            if (simple.Length == 0 || simple[0] == '<') continue;
            if (!written.Contains(name)) written.Add(name);
        }
        return written;
    }

    private static string DescribeReload(JsonElement json)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Hot reload {json.GetProperty("reloads").GetInt32()}");
        var types = SourceTypes(json.GetProperty("types").EnumerateArray().Select(t => t.GetString() ?? ""));
        if (types.Count > 0) text.Append(": ").Append(string.Join(", ", types));
        foreach (var window in json.GetProperty("windows").EnumerateArray())
        {
            text.Append(window.GetProperty("rebuilt").GetBoolean() ? "; window rebuilt" : "; window kept");
            if (window.TryGetProperty("focusRestored", out var focus)) text.Append(focus.GetBoolean() ? ", focus found" : ", focus lost");
            var scrolls = window.GetProperty("scrollsRestored").GetInt32();
            if (scrolls > 0) text.Append(CultureInfo.InvariantCulture, $", {scrolls} scroll{(scrolls == 1 ? "" : "s")} restored");
            if (window.TryGetProperty("error", out var error)) text.Append(", failed: ").Append(error.GetString());
        }
        return text.Append('.').ToString();
    }
}
