using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;
using Cis.Threading;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// An application's accessibility bridge on a private bus, with the desktop played by <see cref="AtspiDesktop"/>,
/// assistive technology by <see cref="AtClient"/>, and the application by fake windows and nodes on a UI thread of the
/// test's own.
/// </summary>
internal sealed class AtspiRig : IAsyncDisposable
{
    private AtspiRig(PrivateBus bus, UiThread ui, AtspiDesktop? desktop, DBusConnection sessionBus, AtClient client, AtspiMode mode)
    {
        Bus = bus;
        Ui = ui;
        Desktop = desktop;
        SessionBus = sessionBus;
        Client = client;
        Window = new FakeWindow("Notes");
        App.WindowList.Add(Window);
        Bridge = new AtspiBridge(sessionBus, App, ui.Dispatcher, (message, exception) => Logged.Add((message, exception)), mode);
    }

    public PrivateBus Bus { get; }

    public UiThread Ui { get; }

    /// <summary>The launcher and registry, or null for a session without them (until <see cref="StartDesktopAsync"/>).</summary>
    public AtspiDesktop? Desktop { get; private set; }

    /// <summary>The application's session bus connection, delivering on its UI thread.</summary>
    public DBusConnection SessionBus { get; }

    public AtClient Client { get; }

    public FakeApp App { get; } = new();

    public FakeWindow Window { get; }

    public AtspiBridge Bridge { get; }

    /// <summary>What the bridge logged.</summary>
    public Recorder<(string Message, Exception Exception)> Logged { get; } = new();

    /// <summary>The application's name on the accessibility bus, once it embedded.</summary>
    public string AppName { get; private set; } = "";

    /// <summary>The application's root.</summary>
    public AtRef Root => new(AppName, Atspi.RootPath);

    /// <summary>
    /// Starts a rig: a bus, the desktop (unless <paramref name="desktop"/> is false) and the application, its bridge
    /// started in <paramref name="mode"/>; when it is expected to embed, waits until it has. Skips without a bus.
    /// </summary>
    public static async Task<AtspiRig> StartAsync(AtspiMode mode = AtspiMode.On, bool desktop = true, bool enabled = true, bool saysEvents = true)
    {
        // The desktop's own accessibility bus, if the tests run in a session that has one, isn't the rig's.
        Environment.SetEnvironmentVariable(Atspi.BusAddressVariable, null);
        var bus = new PrivateBus();
        try
        {
            bus.Require();
            var ui = new UiThread();
            var fakeDesktop = desktop ? await AtspiDesktop.StartAsync(bus, enabled, saysEvents: saysEvents) : null;
            var sessionBus = await bus.ConnectAsync(new DispatcherSynchronizationContext(ui.Dispatcher)).Within();
            var client = await AtClient.ConnectAsync(bus);
            var rig = new AtspiRig(bus, ui, fakeDesktop, sessionBus, client, mode);
            await rig.OnUi(rig.Bridge.Start);
            if (desktop && mode != AtspiMode.Off && (enabled || mode == AtspiMode.On)) await rig.WaitEmbeddedAsync();
            return rig;
        }
        catch
        {
            bus.Dispose();
            throw;
        }
    }

    /// <summary>Starts the desktop later, as a session's launcher starting after the application.</summary>
    public async Task StartDesktopAsync(bool enabled)
    {
        Desktop = await AtspiDesktop.StartAsync(Bus, enabled);
    }

    /// <summary>Waits until the application embedded in the desktop (again, when it embedded before).</summary>
    public async Task WaitEmbeddedAsync(int times = 1)
    {
        var embeds = 0;
        var embed = await Desktop!.Calls.WaitAsync(call => call.Member == "Embed" && ++embeds == times);
        AppName = embed.Name;
        // The Id the registry set has been read once the application answers.
        await Client.SyncAsync(AppName);
    }

    /// <summary>Whether the bridge serves the application, as read on its UI thread.</summary>
    public Task<bool> IsServingAsync() => OnUi(() => Bridge.IsServing);

    /// <summary>Has the desktop tell the application that <see cref="Client"/> listens for each of <paramref name="events"/>, and waits until it heard.</summary>
    public async Task ListenAsync(params string[] events)
    {
        foreach (var @event in events) Desktop!.Listen(Client.Name, @event);
        // The registry's signals and then its ping reach the application's UI thread in order.
        await Desktop!.Connection.CallAsync(DBusMessageWriter.MethodCall(AppName, "/", DBusConnection.PeerInterface, "Ping")).Within();
    }

    /// <summary>Waits until everything the application did is done and the events it sent have arrived.</summary>
    public Task SyncAsync() => Client.SyncAsync(AppName);

    /// <summary>Runs <paramref name="action"/> on the application's UI thread.</summary>
    public Task OnUi(Action action) => Ui.Dispatcher.InvokeAsync(action).Within();

    public Task<T> OnUi<T>(Func<T> func) => Ui.Dispatcher.InvokeAsync(func).Within();

    /// <summary>Has the application tell the bridge what changed in its window, as the view passes the handler's notices on.</summary>
    public Task NotifyAsync(IAccessibilityNode? node, AccessibilityChanges changes) => OnUi(() => Bridge.Notify(Window, node, changes));

    /// <summary>The window's frame, as assistive technology finds it under the root.</summary>
    public async Task<AtRef> FrameAsync(int index = 0) => (await Client.ChildrenAsync(Root))[index];

    public async ValueTask DisposeAsync()
    {
        await OnUi(Bridge.Stop);
        Client.Dispose();
        SessionBus.Dispose();
        Desktop?.Dispose();
        Ui.Dispose();
        Bus.Dispose();
    }
}

/// <summary>A UI thread of the test's own: a dispatcher run on its thread, with it as the thread's synchronization context.</summary>
internal sealed class UiThread : IDisposable
{
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _stopping;
    private Dispatcher? _dispatcher;

    public UiThread()
    {
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            var dispatcher = new Dispatcher(() => _wake.Set());
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.UnhandledException += (_, e) =>
            {
                Failures.Add(e.Exception);
                e.Handled = true;
            };
            _dispatcher = dispatcher;
            ready.Set();
            while (!_stopping)
            {
                dispatcher.RunPending();
                _wake.WaitOne();
            }
        })
        { IsBackground = true, Name = "Test UI thread" };
        _thread.Start();
        ready.Wait();
    }

    public Dispatcher Dispatcher => _dispatcher!;

    /// <summary>What failed on the thread, as the application's bugs do.</summary>
    public Recorder<Exception> Failures { get; } = new();

    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        _thread.Join();
        _wake.Dispose();
    }
}

/// <summary>The application as the bridge reads it.</summary>
internal sealed class FakeApp : IAtspiApplication
{
    public string Name { get; set; } = "Notes";

    public List<IAtspiWindow> WindowList { get; } = [];

    public IReadOnlyList<IAtspiWindow> Windows => WindowList;

    public IClipboard? Clipboard { get; set; }

    public bool IsRunning { get; set; } = true;
}

/// <summary>A window as the bridge reads it: 400 by 300, shown, with the keyboard, its tree of fake nodes.</summary>
internal sealed class FakeWindow(string title) : IAtspiWindow
{
    public bool IsOpen { get; set; } = true;

    public string Title { get; set; } = title;

    public Size Size { get; set; } = new(400, 300);

    public bool IsShown { get; set; } = true;

    public bool IsActive { get; set; } = true;

    public bool IsResizable { get; set; } = true;

    public FakeTree FakeTree { get; } = new();

    public IAccessibilityTree? Tree => FakeTree;
}

internal sealed class FakeTree : IAccessibilityTree
{
    public List<FakeNode> Top { get; } = [];

    public Func<Point, FakeNode?> At { get; set; } = _ => null;

    public FakeNode? FocusedNode { get; set; }

    /// <summary>How many times the top of the tree was read.</summary>
    public int Reads { get; private set; }

    public FakeNode Add(FakeNode node)
    {
        Top.Add(node);
        return node;
    }

    public void GetChildren(List<IAccessibilityNode> children)
    {
        Reads++;
        children.AddRange(Top);
    }

    public IAccessibilityNode? NodeAt(Point point) => At(point);

    public IAccessibilityNode? Focused => FocusedNode;
}

internal sealed class FakeNode(AccessibilityRole role, string? label = null) : IAccessibilityNode
{
    public bool IsAlive { get; set; } = true;
    public AccessibilityRole Role { get; set; } = role;
    public string? Label { get; set; } = label;
    public string? Help { get; set; }
    public string? Value { get; set; }
    public AccessibilityStates States { get; set; }
    public AccessibilityActions Actions { get; set; }
    public Rect Bounds { get; set; } = new(10, 10, 100, 20);
    public IAccessibilityNode? Parent { get; private set; }
    public List<FakeNode> Children { get; } = [];
    public int ItemIndex { get; set; } = -1;
    public int ItemCount { get; set; } = -1;
    public int Level { get; set; } = -1;
    public int ColumnIndex { get; set; } = -1;
    public int ColumnCount { get; set; } = -1;
    public AccessibilitySortDirection SortDirection { get; set; }
    public AccessibilityRange? Range { get; set; }
    public IAccessibilityText? Text { get; set; }

    /// <summary>What the node does when an action is performed; by default, records it if the node offers it.</summary>
    public Func<AccessibilityActions, bool>? OnPerform { get; set; }

    public List<AccessibilityActions> Performed { get; } = [];

    /// <summary>The values set (strings and numbers), in order; a string set also becomes the text's.</summary>
    public List<object> Set { get; } = [];

    public FakeNode Add(FakeNode child)
    {
        child.Parent = this;
        Children.Add(child);
        return child;
    }

    public void GetChildren(List<IAccessibilityNode> children) => children.AddRange(Children);

    public bool Perform(AccessibilityActions action)
    {
        if (OnPerform is not null) return OnPerform(action);
        if ((Actions & action) == 0) return false;
        Performed.Add(action);
        return true;
    }

    public bool SetValue(string value)
    {
        if ((Actions & AccessibilityActions.SetValue) == 0) return false;
        Set.Add(value);
        if (Text is FakeText text) text.Content = value;
        return true;
    }

    public bool SetValue(double value)
    {
        if ((Actions & AccessibilityActions.SetValue) == 0) return false;
        Set.Add(value);
        if (Range is { } range) Range = range with { Value = value };
        return true;
    }
}

/// <summary>Text laid out on lines split at '\n', each UTF-16 unit 10 wide and each line 20 tall, from (0, 0).</summary>
internal sealed class FakeText(string text) : IAccessibilityText
{
    public string Content { get; set; } = text;

    public int Length => Content.Length;

    public TextRange Selection { get; set; }

    public string GetText(TextRange range) => Content[range.Start..range.End];

    public Rect GetBounds(TextRange range)
    {
        var line = GetLineAt(range.Start);
        var column = range.Start - GetLine(line).Start;
        return new Rect(column * 10, line * 20, range.Length * 10, 20);
    }

    public int GetLineAt(int offset) => Content[..offset].Count(c => c == '\n');

    public TextRange GetLine(int line)
    {
        var start = 0;
        for (var i = 0; i < line; i++) start = Content.IndexOf('\n', start) + 1;
        var end = Content.IndexOf('\n', start);
        return new TextRange(start, end < 0 ? Content.Length : end + 1);
    }

    /// <summary>Words are runs of letters, or of spaces, or a character of anything else (a pair's two units together).</summary>
    public TextRange GetWord(int offset)
    {
        if (offset >= Content.Length) return new TextRange(Content.Length, Content.Length);
        static int Kind(char c) => char.IsLetterOrDigit(c) ? 0 : char.IsWhiteSpace(c) ? 1 : 2;
        var kind = Kind(Content[offset]);
        if (kind == 2)
        {
            if (char.IsLowSurrogate(Content[offset]) && offset > 0) offset--;
            return new TextRange(offset, offset + (char.IsSurrogatePair(Content, offset) ? 2 : 1));
        }
        var start = offset;
        while (start > 0 && Kind(Content[start - 1]) == kind) start--;
        var end = offset + 1;
        while (end < Content.Length && Kind(Content[end]) == kind) end++;
        return new TextRange(start, end);
    }

    public int? GetOffsetAt(Point point)
    {
        var line = GetLine((int)(point.Y / 20));
        return Math.Min(line.Start + (int)(point.X / 10), line.End);
    }

    public void SetSelection(TextRange selection) => Selection = selection;
}
