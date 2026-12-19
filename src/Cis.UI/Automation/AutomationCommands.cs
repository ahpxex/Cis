using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Cis.Platform;

namespace Cis.UI.Automation;

/// <summary>
/// The commands of <see cref="AutomationServer"/>: each takes a request (a JSON object) and makes its one-line reply.
/// </summary>
/// <remarks>
/// <para>
/// Requests name a <c>"command"</c>; an <c>"id"</c> is echoed in the reply. Most commands act on one window: the one
/// <c>"window"</c> names (its index in <c>windows</c>, or its title) or <c>"windowId"</c> does (the id <c>windows</c> gives it),
/// else the window of the element <c>"element"</c> names, else the window with the keyboard, else the first.
/// Things in a window are found by what assistive technology reads them as: <c>"label"</c> (exactly, or with
/// <c>"match"</c> "prefix" or "contains"), and when the label alone is ambiguous (or instead of it) <c>"role"</c>
/// (<see cref="AccessibilityRole"/>), <c>"value"</c>, <c>"checked"</c>, <c>"selected"</c>, <c>"expanded"</c> (an item of a tree
/// with items under it, showing them or not), <c>"level"</c> (how deep an item of a tree lies, 0 at the top) and
/// <c>"inside"</c> (an object seeking a node the one sought lies under, in the same words, itself perhaps inside another:
/// <c>{"label": "Close", "inside": {"label": "Tip", "role": "Group"}}</c>); or a point, <c>"x"</c> and <c>"y"</c> in
/// logical units from the window's top left; or an element, <c>"element"</c>, by the id <c>elements</c> and <c>element</c>
/// gave it (ids are the channel's own: an element gets one when first reported and keeps it while it lives, and ids are
/// never used again). A node sought that isn't there is refused with those close to it (another case, a role
/// other than the one given, its words valued rather than read as its label), then what the window has; one that is
/// there more than once, with each of them.
/// </para>
/// <para>
/// A request with an argument its command doesn't read is refused, naming those it does: nothing given is dropped
/// unread.
/// </para>
/// <list type="table">
/// <item><term>windows</term><description>The open windows: index, title, size, scale, whether it has the keyboard; with ids in <c>"windows"</c>, and in <c>"reloads"</c> how many hot reloads there were.</description></item>
/// <item><term>elements</term><description>The window's element tree as JSON (<c>"elements"</c>): each element's id, type, name, bounds, flags and children; from <c>element</c> down (else the window's content, and in <c>"popups"</c> its open popups as they opened, each with the id of its <c>"anchor"</c> (null for one on the window itself), whether it <c>"takesFocus"</c> and its tree in <c>"element"</c>), <c>depth</c> levels deep (else all).</description></item>
/// <item><term>element</term><description>One element (<c>element</c>, or the innermost drawn at <c>x</c>, <c>y</c>, whether or not it takes the pointer) in detail, with its <c>"parent"</c> (or for a popup's root its <c>"anchor"</c>, null for one on the window itself): its own properties, layout, look, state, accessibility and bindings, as text and as JSON (<c>"element"</c>). A password field's text is never read out.</description></item>
/// <item><term>highlight</term><description>Draws an element (<c>element</c>, <c>label</c>, or the innermost at <c>x</c>, <c>y</c>) over the window as browser developer tools do: its content, padding and margin, each in its color; <c>clear</c> true (or naming none) takes it away. The overlay isn't part of the window's elements or its accessibility tree, and screenshots leave it out unless asked.</description></item>
/// <item><term>flash</term><description>With <c>on</c> true, flashes the area each frame redraws, fading (paint flashing); false stops.</description></item>
/// <item><term>pick</term><description>Lets the user pick an element in the window: the one under the pointer is highlighted, and a click picks it (the app gets neither the moves nor the click). Replies at once; the element picked comes as a <c>"pick"</c> event on this connection (its id, type and name; null if picking ended without one: Escape, <c>cancel</c> true, another pick, the connection ending). The reply and the event carry the pick's number in <c>"pick"</c>.</description></item>
/// <item><term>subscribe</term><description>Sends <c>events</c> (frames, tree, focus, windows, reload, process, console, stopping, or all; a list or a string separated by commas) on this connection from now on, as lines with <c>"event"</c> between the replies (see <see cref="AutomationEventKinds"/>); again to change them.</description></item>
/// <item><term>unsubscribe</term><description>Sends no more events on this connection.</description></item>
/// <item><term>tree</term><description>The window's accessibility tree, one node a line (<see cref="WindowDriver.DescribeTree()"/>).</description></item>
/// <item><term>layout</term><description>The window's element tree and the layout problems found (<see cref="Window.DescribeLayout"/>).</description></item>
/// <item><term>audit</term><description>Fails, listing them, if the window's layout has problems (<see cref="Window.AuditLayout"/>): a script's check.</description></item>
/// <item><term>find</term><description>Every node sought, one a line, and how many in <c>"count"</c>: by <c>label</c>, <c>role</c> (alone, every node with it), or both; none is refused.</description></item>
/// <item><term>click</term><description>Moves the mouse to a node or point and clicks: <c>button</c> ("primary", "secondary"), <c>count</c> (2 for a double click), <c>modifiers</c> ("Shift+Meta"). A node scrolled away or covered is refused, unless <c>reveal</c> is true: then it is scrolled into view first, as a user would (also for <c>move</c>, <c>scroll</c>, <c>focus</c> and <c>screenshot</c>).</description></item>
/// <item><term>move</term><description>Moves the mouse to a node or point, hovering there.</description></item>
/// <item><term>drag</term><description>Presses at <c>from</c>, moves to <c>to</c> (each a node or point object) in <c>steps</c>, and releases.</description></item>
/// <item><term>scroll</term><description>Scrolls by <c>dx</c>, <c>dy</c> (toward the end: positive is down) in <c>unit</c> ("points" or "lines") with the pointer over a node or point.</description></item>
/// <item><term>focus</term><description>Gives the window the keyboard (<see cref="IViewInput.TakeFocus"/>); <c>press</c> and <c>type</c> do it themselves. Naming a node, an element or a point also moves focus there (to the nearest that takes it) as the keyboard does: its focus ring shows, as after Tab.</description></item>
/// <item><term>press</term><description>Presses and releases <c>key</c>, with modifiers before it: "Enter", "Shift+Tab", "Shortcut+N" (Shortcut is Command on the Mac, Control elsewhere).</description></item>
/// <item><term>type</term><description>Commits <c>text</c> to what has focus, as an input method does.</description></item>
/// <item><term>perform</term><description>Does <c>action</c> (<see cref="AccessibilityActions"/>: Press, Focus, Increment…) on a node, as assistive technology does; SetValue sets it <c>to</c> a value (a field's text, a slider's or splitter's number).</description></item>
/// <item><term>resize</term><description>Gives the window's content <c>width</c> by <c>height</c> logical units.</description></item>
/// <item><term>screenshot</term><description>Writes what the window's renderer drew to the PNG file at <c>path</c> (absolute, its folder made if need be); covered or hidden windows too. Popups on windows of their own are drawn over it where they are, the image reaching as far as they do (transparent around the window there). A highlight or flashing drawn over the window is left out, unless <c>overlay</c> is true. Naming an element (<c>element</c>, <c>label</c>, <c>role</c>) takes only it and <c>pad</c> logical units around it (8), each pixel made <c>zoom</c> by <c>zoom</c> (1 to 8; kept under 2000 pixels a side).</description></item>
/// <item><term>wait</term><description>Waits until a node is there as sought (<c>value</c>: its text, or a slider's number as the tree writes it; <c>checked</c>: true or false), or with <c>gone</c> true until none is; for up to <c>timeout</c> seconds (10). Scripts check what input did with it.</description></item>
/// <item><term>settle</term><description>Waits until the window has shown everything it was told, for up to <c>timeout</c> seconds (5).</description></item>
/// <item><term>close</term><description>Closes the window, as its close button does, once the reply is sent (closing the last window ends the app).</description></item>
/// </list>
/// <para>
/// A command that gives input lets the window settle afterwards (it draws the frames it asks for, even while hidden,
/// until it asks for none but those of an animation), for up to <c>settle</c> seconds (5; 0 not to wait), and says in
/// <c>"settled"</c> whether it did, and in <c>"animating"</c> that something animates. Whatever a command reads, it
/// reads from the window laid out for everything it was told before.
/// </para>
/// </remarks>
internal sealed partial class AutomationCommands : IDisposable
{
    private static readonly TimeSpan s_uiPatience = TimeSpan.FromSeconds(30);

    private readonly Application _app;
    // The ids given to elements and windows reported, used on the UI thread.
    private readonly AutomationIds _ids = new();
    private readonly AutomationEvents _events;
    // Picks started, numbering each so its event is told from another's (on the UI thread).
    private int _picks;

    public AutomationCommands(Application app)
    {
        _app = app;
        _events = new AutomationEvents(app, _ids);
    }

    public void Dispose() => _events.Dispose();

    /// <summary>A connection ended: what it subscribed to ends with it.</summary>
    public void Disconnected(AutomationConnection connection)
    {
        var dispatcher = _app.Dispatcher;
        if (dispatcher.HasShutDown)
        {
            connection.Complete();
            return;
        }
        dispatcher.Post(() =>
        {
            _events.Remove(connection);
            // What it drew over windows, and a pick it started, go with it.
            foreach (var window in _app.Windows.ToArray()) window.ClearOverlay(connection);
        });
    }

    /// <summary>
    /// Runs the request on one line and returns the reply, a JSON object on one line, line break included; and what
    /// to do once the reply is sent, if anything (closing a window, which may end the app).
    /// </summary>
    public async Task<(byte[] Reply, Action? AfterReply)> RunAsync(string line, AutomationConnection connection, CancellationToken cancellation)
    {
        var reply = new Reply();
        try
        {
            using var request = JsonDocument.Parse(line);
            var root = request.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new AutomationException("A request is a JSON object.");
            if (root.TryGetProperty("id", out var id)) reply.Id = id.Clone();
            var command = String(root, "command") ?? throw new AutomationException("The request names no \"command\".");
            await RunAsync(command, root, connection, reply, cancellation).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            reply.Fail($"The request isn't JSON: {ex.Message}");
        }
        catch (AutomationException ex)
        {
            reply.Fail(ex.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The window refused the input (a key it has no key for, a dialog in the way), or went away.
            reply.Fail($"{ex.GetType().Name}: {ex.Message}");
        }
        return (reply.ToJsonLine(), reply.AfterReply);
    }

    // What names a node (and, with x and y, a point or an element): the arguments of every command that aims at one.
    private static readonly string[] s_target = ["label", "match", "role", "value", "checked", "selected", "expanded", "level", "inside", "element", "x", "y"];

    /// <summary>
    /// The arguments each command reads, beside <c>command</c>, <c>id</c>, <c>window</c>, <c>windowId</c> and
    /// <c>settle</c>, which all take (a command that doesn't let the window settle has nothing to wait for). A request with any other is refused rather than run without it: an argument a command doesn't read would
    /// otherwise be dropped in silence, and the client left believing it did what it said (a focus given a label it
    /// never looked at).
    /// </summary>
    private static readonly Dictionary<string, HashSet<string>> s_arguments = new(StringComparer.Ordinal)
    {
        ["windows"] = [],
        ["elements"] = ["element", "depth", "settle"],
        ["element"] = [.. s_target, "settle"],
        ["highlight"] = [.. s_target, "clear"],
        ["flash"] = ["on"],
        ["pick"] = ["cancel", "timeout"],
        ["subscribe"] = ["events"],
        ["unsubscribe"] = [],
        ["tree"] = ["settle"],
        ["layout"] = ["settle"],
        ["audit"] = ["settle"],
        ["find"] = [.. s_target, "settle"],
        ["click"] = [.. s_target, "reveal", "button", "count", "modifiers", "settle"],
        ["move"] = [.. s_target, "reveal", "modifiers", "settle"],
        ["drag"] = ["from", "to", "steps", "modifiers", "settle"],
        ["scroll"] = [.. s_target, "reveal", "unit", "dx", "dy", "modifiers", "settle"],
        ["focus"] = [.. s_target, "reveal", "settle"],
        ["press"] = ["key", "settle"],
        ["type"] = ["text", "settle"],
        ["perform"] = [.. s_target, "action", "to", "settle"],
        ["resize"] = ["width", "height", "settle"],
        ["screenshot"] = ["path", "overlay", "settle", "label", "match", "role", "value", "checked", "selected", "expanded", "level", "inside", "element", "reveal", "pad", "zoom"],
        ["wait"] = [.. s_target, "gone", "timeout"],
        ["settle"] = ["timeout"],
        ["frames"] = [],
        ["close"] = [],
    };

    /// <summary>Refuses a request with an argument its command doesn't read, naming those it does.</summary>
    private static void CheckArguments(string command, JsonElement request)
    {
        if (!s_arguments.TryGetValue(command, out var known)) return;
        foreach (var property in request.EnumerateObject())
        {
            var name = property.Name;
            if (name is "command" or "id" or "window" or "windowId" or "settle" || known.Contains(name)) continue;
            var takes = known.Count == 0 ? "only which window (\"window\" or \"windowId\")" : string.Join(", ", known.Order(StringComparer.Ordinal));
            throw new AutomationException($"\"{command}\" doesn't take \"{name}\". It takes {takes}.");
        }
        CheckInside(request);
    }

    private async Task RunAsync(string command, JsonElement request, AutomationConnection connection, Reply reply, CancellationToken cancellation)
    {
        CheckArguments(command, request);
        switch (command)
        {
            case "subscribe":
                {
                    var kinds = request.TryGetProperty("events", out var events)
                        ? AutomationEvents.Parse(events)
                        : throw new AutomationException("Say which events: \"events\", as [\"frames\", \"tree\"] or \"frames,tree\" (frames, tree, focus, windows, reload, process, console, all).");
                    await Ui(() =>
                    {
                        _events.Subscribe(connection, kinds);
                        return 0;
                    }, cancellation).ConfigureAwait(false);
                    reply.Text = kinds == AutomationEventKinds.None ? "Subscribed to no events." : $"Subscribed to {kinds.ToString().ToLowerInvariant()}: they come as lines with \"event\".";
                    return;
                }
            case "unsubscribe":
                await Ui(() =>
                {
                    _events.Subscribe(connection, AutomationEventKinds.None);
                    return 0;
                }, cancellation).ConfigureAwait(false);
                reply.Text = "Unsubscribed: no more events.";
                return;
            case "windows":
                reply.Text = await Ui(() =>
                {
                    reply.Json("windows", WriteWindows);
                    // How many hot reloads there were: a client waiting for the next one knows whether it already came.
                    reply.Json("reloads", json => json.WriteNumberValue(_app.Reloads));
                    return DescribeWindows();
                }, cancellation).ConfigureAwait(false);
                return;
            case "elements":
                {
                    var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
                    await SettleAsync(window, Seconds(request, "settle", 5), reply, cancellation).ConfigureAwait(false);
                    var depth = Int(request, "depth") ?? -1;
                    await Ui(() =>
                    {
                        var root = Int(request, "element") is not null ? ElementNamed(Current(window), request) : Current(window).Content;
                        var count = 0;
                        reply.Json("elements", json =>
                        {
                            if (root is null) json.WriteNullValue();
                            else ElementInspector.WriteTree(json, root, window, _ids, depth, ref count);
                        });
                        // The whole window's: its open popups too, each a root of its own, as they opened, with the
                        // element it is shown beside.
                        if (Int(request, "element") is null && Current(window).Popups is { Count: > 0 } popups)
                        {
                            reply.Json("popups", json =>
                            {
                                json.WriteStartArray();
                                foreach (var popup in popups)
                                {
                                    json.WriteStartObject();
                                    if (popup.Anchor is { } anchor) json.WriteNumber("anchor", _ids.IdOf(anchor));
                                    else json.WriteNull("anchor");
                                    json.WriteBoolean("takesFocus", popup.TakesFocus);
                                    json.WritePropertyName("element");
                                    ElementInspector.WriteTree(json, popup.Content, window, _ids, depth, ref count);
                                    json.WriteEndObject();
                                }
                                json.WriteEndArray();
                            });
                        }
                        // What the window draws of itself (its buttons, where the system draws none): a root of its own, over the rest.
                        if (Int(request, "element") is null && Current(window).Chrome is { } chrome)
                        {
                            reply.Json("chrome", json => ElementInspector.WriteTree(json, chrome, window, _ids, depth, ref count));
                        }
                        reply.Number("count", count);
                        return 0;
                    }, cancellation).ConfigureAwait(false);
                    return;
                }
            case "element":
                {
                    var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
                    await SettleAsync(window, Seconds(request, "settle", 5), reply, cancellation).ConfigureAwait(false);
                    reply.Text = await Ui(() =>
                    {
                        var element = Double(request, "x") is { } x && Double(request, "y") is { } y && Int(request, "element") is null
                            ? ElementInspector.ElementAt(Current(window), new Point((float)x, (float)y))
                                ?? throw new AutomationException(string.Create(CultureInfo.InvariantCulture, $"Nothing is drawn at ({x:0.##}, {y:0.##})."))
                            : ElementNamed(Current(window), request);
                        reply.Json("element", json =>
                        {
                            json.WriteStartObject();
                            ElementInspector.WriteDetails(json, element, window, _ids);
                            json.WriteEndObject();
                        });
                        return ElementInspector.DescribeDetails(element, window, _ids);
                    }, cancellation).ConfigureAwait(false);
                    return;
                }
            case "highlight":
                {
                    var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
                    reply.Text = await Ui(() =>
                    {
                        var current = Current(window);
                        if (Bool(request, "clear") == true || !Names(request))
                        {
                            current.ChangeOverlay(connection, static overlay => overlay.Highlighted = null);
                            return "Nothing is highlighted.";
                        }
                        var element = ElementTargeted(current, request);
                        current.ChangeOverlay(connection, overlay => overlay.Highlighted = element);
                        return $"Highlighted {LayoutDescription.NameOf(element)} #{_ids.IdOf(element)}: its content, padding and margin over the window, until another is, \"highlight clear=true\", or this connection ends.";
                    }, cancellation).ConfigureAwait(false);
                    return;
                }
            case "flash":
                {
                    var on = Bool(request, "on") ?? throw new AutomationException("Say whether to flash what each frame redraws: \"on\", true or false.");
                    var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
                    await Ui(() =>
                    {
                        Current(window).ChangeOverlay(connection, overlay => overlay.FlashesDamage = on);
                        return 0;
                    }, cancellation).ConfigureAwait(false);
                    reply.Text = on ? "Each frame's redrawn area flashes, until \"flash on=false\" or this connection ends." : "Redrawn areas don't flash.";
                    return;
                }
            case "pick":
                await PickAsync(request, connection, reply, cancellation).ConfigureAwait(false);
                return;
            case "tree":
                {
                    var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
                    await SettleAsync(window, Seconds(request, "settle", 5), reply, cancellation).ConfigureAwait(false);
                    reply.Text = await Ui(() => new WindowDriver(Current(window)).DescribeTree(), cancellation).ConfigureAwait(false);
                    return;
                }
            case "layout":
                {
                    var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
                    await SettleAsync(window, Seconds(request, "settle", 5), reply, cancellation).ConfigureAwait(false);
                    var (text, problems) = await Ui(() => (Current(window).DescribeLayout(), window.AuditLayout().Count), cancellation).ConfigureAwait(false);
                    reply.Text = text;
                    reply.Number("problems", problems);
                    return;
                }
            case "audit":
                {
                    var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
                    await SettleAsync(window, Seconds(request, "settle", 5), reply, cancellation).ConfigureAwait(false);
                    var problems = await Ui(() => Current(window).AuditLayout().Select(p => p.ToString()).ToList(), cancellation).ConfigureAwait(false);
                    if (problems.Count > 0)
                    {
                        var size = await Ui(() => window.Metrics.Size, cancellation).ConfigureAwait(false);
                        throw new AutomationException(string.Create(CultureInfo.InvariantCulture,
                            $"The layout at {size.Width:0.##}×{size.Height:0.##} has {problems.Count} problem{(problems.Count == 1 ? "" : "s")} (\"layout\" shows the tree):\n{string.Join("\n", problems)}"));
                    }
                    reply.Text = "No layout problems.";
                    return;
                }
            case "find":
                {
                    // Every node sought, one a line (a role alone finds all with it); none is refused, with what is close.
                    var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
                    await SettleAsync(window, Seconds(request, "settle", 5), reply, cancellation).ConfigureAwait(false);
                    var (text, count) = await Ui(() =>
                    {
                        var current = Current(window);
                        var query = Query(request, "find");
                        var found = FindNodes(current, request, query, out _, out _);
                        if (found.Count == 0) FindNode(current, request);
                        return (string.Join("\n", found.Select(WindowDriver.DescribeNode)), found.Count);
                    }, cancellation).ConfigureAwait(false);
                    reply.Text = text;
                    reply.Number("count", count);
                    return;
                }
            case "click":
            case "move":
            case "drag":
            case "scroll":
            case "focus":
            case "press":
            case "type":
            case "perform":
            case "resize":
                {
                    var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
                    var settled = window;
                    reply.Text = await Act(command, window, request, cancellation).ConfigureAwait(false);
                    await SettleAsync(settled, Seconds(request, "settle", 5), reply, cancellation).ConfigureAwait(false);
                    return;
                }
            case "screenshot":
                {
                    var path = String(request, "path") ?? throw new AutomationException("Say where to write the image: \"path\".");
                    if (!Path.IsPathFullyQualified(path)) throw new AutomationException($"The image's path must be absolute: '{path}'.");
                    var zoom = Int(request, "zoom") ?? 1;
                    if (zoom is < 1 or > 8) throw new AutomationException("\"zoom\" is a whole number from 1 to 8: how many pixels of the image each of the window's pixels takes.");
                    var pad = Double(request, "pad") ?? 8;
                    if (pad is < 0 or > 1000) throw new AutomationException("\"pad\" is the room around the element, from 0 to 1000 logical units.");
                    var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
                    await SettleAsync(window, Seconds(request, "settle", 5), reply, cancellation).ConfigureAwait(false);
                    // Only an element, with room around it, when one is named: what is to be looked at, at its pixels.
                    var shot = Int(request, "element") is null && String(request, "label") is null && String(request, "role") is null
                        ? ((Rect Area, string What)?)null
                        : await Ui(() =>
                        {
                            var current = Current(window);
                            var element = Revealed(current, request, ElementTargeted(current, request));
                            // In the window, or in a popup on a window of its own, wherever that reaches.
                            var area = element.BoundsInWindow.Inflate((float)pad).Intersect(current.ShownArea);
                            if (area.IsEmpty) throw new AutomationException($"{LayoutDescription.NameOf(element)} is outside the window.");
                            return (area, $"{LayoutDescription.NameOf(element)} #{_ids.IdOf(element)}");
                        }, cancellation).ConfigureAwait(false);
                    if (shot is null && zoom != 1) throw new AutomationException("\"zoom\" enlarges an element's image: name one (\"element\", \"label\" or \"role\").");
                    // The window as the app draws it: what tools draw over it is left out of this frame, unless asked.
                    var hide = Bool(request, "overlay") != true;
                    CapturedFrame frame;
                    Point origin;
                    try
                    {
                        var capture = await Ui(() =>
                        {
                            var current = Current(window);
                            if (hide) current.HideOverlay(true);
                            if (current.View is not IViewCapture) throw new AutomationException("The window's platform doesn't draw frames for automation.");
                            // With the popups on windows of their own over it: what the user sees.
                            return current.CaptureShownAsync();
                        }, cancellation).ConfigureAwait(false);
                        (frame, origin) = await capture.WaitAsync(s_uiPatience, cancellation).ConfigureAwait(false);
                    }
                    finally
                    {
                        if (hide && !_app.Dispatcher.HasShutDown) _app.Dispatcher.Post(() => window.HideOverlay(false));
                    }
                    var note = "";
                    if (shot is { } part)
                    {
                        // No larger than an image a reader takes at its pixels: bigger ones reach it scaled down.
                        var longest = MathF.Max(part.Area.Width, part.Area.Height) * frame.Scale;
                        var fits = Math.Max(1, (int)(MaxImageSide / longest));
                        if (zoom > fits)
                        {
                            note = string.Create(CultureInfo.InvariantCulture, $" (zoom {zoom} would pass {MaxImageSide} pixels: zoomed {fits})");
                            zoom = fits;
                        }
                        frame = Crop(frame, part.Area.Offset(-origin.X, -origin.Y), zoom);
                        note = string.Create(CultureInfo.InvariantCulture,
                            $" of {part.What}, ({part.Area.X:0.#}, {part.Area.Y:0.#}) {part.Area.Width:0.#}×{part.Area.Height:0.#} in the window{(zoom > 1 ? $", zoomed {zoom}" : "")}{note}");
                    }
                    else if (Math.Max(frame.PixelWidth, frame.PixelHeight) > MaxImageSide)
                    {
                        note = $" (over {MaxImageSide} pixels: a reader may get it scaled down; name an element to take part of it)";
                    }
                    if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
                    await File.WriteAllBytesAsync(path, frame.EncodePng(), cancellation).ConfigureAwait(false);
                    reply.Text = string.Create(CultureInfo.InvariantCulture, $"Wrote {path}: {frame.PixelWidth}×{frame.PixelHeight} pixels at scale {frame.Scale:0.##}{note}.");
                    reply.Number("width", frame.PixelWidth);
                    reply.Number("height", frame.PixelHeight);
                    return;
                }
            case "wait":
                await WaitAsync(request, reply, cancellation).ConfigureAwait(false);
                return;
            case "close":
                {
                    // Closing the last window ends the app, and the connection with it: the window closes once the
                    // reply is sent, as work posted to the UI thread.
                    var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
                    var title = await Ui(() => window.Title, cancellation).ConfigureAwait(false);
                    reply.Text = $"Closing \"{title}\": it closes once this reply is sent.";
                    reply.AfterReply = () => _app.Dispatcher.Post(() =>
                    {
                        if (window.IsOpen) window.Close();
                    });
                    return;
                }
            case "settle":
                {
                    var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
                    await SettleAsync(window, Seconds(request, "timeout", 5), reply, cancellation).ConfigureAwait(false);
                    reply.Text = reply.Settled == false
                        ? "The window still asks for frames after the time given.\n" + reply.FrameRequests
                        : reply.Animating ? "Settled; something animates." : "Settled.";
                    return;
                }
            case "frames":
                {
                    // Not drawn first, as other reads are: a frame would answer the requests asked about.
                    reply.Text = await Ui(() => SelectWindow(request).DescribeFrameRequests(), cancellation).ConfigureAwait(false);
                    return;
                }
            default:
                throw new AutomationException(
                    $"There is no command \"{command}\". The commands: windows, elements, element, highlight, flash, pick, subscribe, unsubscribe, tree, layout, audit, find, click, move, drag, scroll, focus, press, type, perform, resize, screenshot, wait, settle, frames, close.");
        }
    }

    /// <summary>
    /// The longest side of an image a screenshot of part of the window is zoomed to at most: a model reading the image
    /// takes up to about this many pixels as they are, and scales larger ones down.
    /// </summary>
    private const int MaxImageSide = 2000;

    /// <summary>
    /// The part of <paramref name="frame"/> under <paramref name="area"/> (logical units in the window), its edges out
    /// to whole pixels, each pixel made <paramref name="zoom"/> by <paramref name="zoom"/> pixels (copied, not blended,
    /// so edges stay as drawn).
    /// </summary>
    private static CapturedFrame Crop(CapturedFrame frame, Rect area, int zoom)
    {
        var scale = frame.Scale;
        var left = Math.Clamp((int)MathF.Floor(area.X * scale), 0, frame.PixelWidth);
        var top = Math.Clamp((int)MathF.Floor(area.Y * scale), 0, frame.PixelHeight);
        var right = Math.Clamp((int)MathF.Ceiling(area.Right * scale), left, frame.PixelWidth);
        var bottom = Math.Clamp((int)MathF.Ceiling(area.Bottom * scale), top, frame.PixelHeight);
        var width = (right - left) * zoom;
        var height = (bottom - top) * zoom;
        var pixels = new byte[width * height * 4];
        var source = frame.Pixels;
        for (var y = 0; y < height; y++)
        {
            var from = (((top + (y / zoom)) * frame.PixelWidth) + left) * 4;
            var to = y * width * 4;
            if (zoom == 1)
            {
                Array.Copy(source, from, pixels, to, width * 4);
                continue;
            }
            for (var x = 0; x < width; x++) Array.Copy(source, from + ((x / zoom) * 4), pixels, to + (x * 4), 4);
        }
        return new CapturedFrame(width, height, scale * zoom, pixels);
    }
}

/// <summary>A request the automation server can't carry out, said to its client.</summary>
internal sealed class AutomationException(string message) : Exception(message);
