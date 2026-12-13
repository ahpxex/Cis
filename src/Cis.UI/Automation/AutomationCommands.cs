using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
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
/// with items under it, showing them or not) and <c>"level"</c> (how deep an item of a tree lies, 0 at the top); or a point, <c>"x"</c> and <c>"y"</c> in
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
/// <item><term>perform</term><description>Does <c>action</c> (<see cref="AccessibilityActions"/>: Press, Focus, Increment…) on a node, as assistive technology does.</description></item>
/// <item><term>resize</term><description>Gives the window's content <c>width</c> by <c>height</c> logical units.</description></item>
/// <item><term>screenshot</term><description>Writes what the window's renderer drew to the PNG file at <c>path</c> (absolute, its folder made if need be); covered or hidden windows too. A highlight or flashing drawn over the window is left out, unless <c>overlay</c> is true. Naming an element (<c>element</c>, <c>label</c>, <c>role</c>) takes only it and <c>pad</c> logical units around it (8), each pixel made <c>zoom</c> by <c>zoom</c> (1 to 8; kept under 2000 pixels a side).</description></item>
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
internal sealed class AutomationCommands : IDisposable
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
    private static readonly string[] s_target = ["label", "match", "role", "value", "checked", "selected", "expanded", "level", "element", "x", "y"];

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
        ["perform"] = [.. s_target, "action", "settle"],
        ["resize"] = ["width", "height", "settle"],
        ["screenshot"] = ["path", "overlay", "settle", "label", "match", "role", "value", "checked", "selected", "expanded", "level", "element", "reveal", "pad", "zoom"],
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
                        var query = NodeQuery.From(request, "find");
                        var found = FindNodes(current, query, out _, out _);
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
                            var size = current.Metrics.Size;
                            var area = element.BoundsInWindow.Inflate((float)pad).Intersect(new Rect(0, 0, size.Width, size.Height));
                            if (area.IsEmpty) throw new AutomationException($"{LayoutDescription.NameOf(element)} is outside the window.");
                            return (area, $"{LayoutDescription.NameOf(element)} #{_ids.IdOf(element)}");
                        }, cancellation).ConfigureAwait(false);
                    if (shot is null && zoom != 1) throw new AutomationException("\"zoom\" enlarges an element's image: name one (\"element\", \"label\" or \"role\").");
                    // The window as the app draws it: what tools draw over it is left out of this frame, unless asked.
                    var hide = Bool(request, "overlay") != true;
                    CapturedFrame frame;
                    try
                    {
                        var capture = await Ui(() =>
                        {
                            var current = Current(window);
                            if (hide) current.HideOverlay(true);
                            return Capture(current).CaptureAsync();
                        }, cancellation).ConfigureAwait(false);
                        frame = await capture.WaitAsync(s_uiPatience, cancellation).ConfigureAwait(false);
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
                        frame = Crop(frame, part.Area, zoom);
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

    // ---- Acting --------------------------------------------------------------------------------------------

    /// <summary>Gives a command's input to <paramref name="window"/>, on the UI thread, and says what it did.</summary>
    private Task<string> Act(string command, Window window, JsonElement request, CancellationToken cancellation) => command switch
    {
        "perform" => Perform(window, request, cancellation),
        _ => Ui(() =>
        {
            var driver = new WindowDriver(Current(window));
            switch (command)
            {
                case "click":
                    {
                        var (point, what) = Target(window, request);
                        var button = String(request, "button") switch
                        {
                            null or "primary" or "left" => PointerButtons.Primary,
                            "secondary" or "right" => PointerButtons.Secondary,
                            var other => throw new AutomationException($"A mouse has a \"primary\" and a \"secondary\" button, not \"{other}\"."),
                        };
                        var count = Int(request, "count") ?? 1;
                        if (count is not (1 or 2)) throw new AutomationException("A click is single (count 1) or double (count 2).");
                        var modifiers = Modifiers(window, String(request, "modifiers"));
                        driver.MoveTo(point, modifiers);
                        for (var i = 1; i <= count && window.IsOpen; i++)
                        {
                            driver.Down(point, button, modifiers, i);
                            if (window.IsOpen) driver.Up(point, button, modifiers, i);
                        }
                        return $"Clicked{(count == 2 ? " twice" : "")} {what}.";
                    }
                case "move":
                    {
                        var (point, what) = Target(window, request);
                        driver.MoveTo(point, Modifiers(window, String(request, "modifiers")));
                        return $"Moved the mouse to {what}.";
                    }
                case "drag":
                    {
                        var (from, fromWhat) = Target(window, Object(request, "from"));
                        var (to, toWhat) = Target(window, Object(request, "to"));
                        driver.Drag(from, to, Int(request, "steps") ?? 8, Modifiers(window, String(request, "modifiers")));
                        return $"Dragged from {fromWhat} to {toWhat}.";
                    }
                case "scroll":
                    {
                        var (point, what) = Target(window, request);
                        var unit = String(request, "unit") switch
                        {
                            null or "points" => ScrollUnit.Logical,
                            "lines" => ScrollUnit.Line,
                            var other => throw new AutomationException($"A scroll is in \"points\" or \"lines\", not \"{other}\"."),
                        };
                        var dx = (float)(Double(request, "dx") ?? 0);
                        var dy = (float)(Double(request, "dy") ?? 0);
                        driver.Scroll(point, dx, dy, unit, Modifiers(window, String(request, "modifiers")));
                        return string.Create(CultureInfo.InvariantCulture, $"Scrolled by ({dx:0.##}, {dy:0.##}) {(unit == ScrollUnit.Line ? "lines" : "points")} over {what}.");
                    }
                case "focus":
                    {
                        var keyboard = TakeKeyboard(window);
                        if (!Names(request)) return $"The window has the keyboard ({keyboard}).";
                        // What it names, or the nearest around it that takes focus (a label in a button: the button).
                        var named = Revealed(window, request, ElementTargeted(window, request));
                        var element = named;
                        while (element is not null && !window.CanFocus(element)) element = element.Parent;
                        if (element is null)
                        {
                            throw new AutomationException($"Neither {LayoutDescription.NameOf(named)} nor anything around it can take focus now (focusable, enabled, shown, inside the dialog showing).");
                        }
                        if (!window.FocusAsKeyboard(element))
                        {
                            throw new AutomationException($"{LayoutDescription.NameOf(element)} took focus, but what that ran moved it on: {(window.FocusedElement is { } f ? LayoutDescription.NameOf(f) : "nothing")} has it.");
                        }
                        return $"Focused {LayoutDescription.NameOf(element)} #{_ids.IdOf(element)} as the keyboard does: its focus shows.";
                    }
                case "press":
                    {
                        var spec = String(request, "key") ?? throw new AutomationException("Say which key to press: \"key\", as \"Enter\" or \"Shortcut+S\".");
                        var (key, modifiers) = ParseKey(window, spec);
                        TakeKeyboard(window);
                        var used = driver.Press(key, modifiers);
                        return used ? $"Pressed {spec}." : $"Pressed {spec}; nothing used it.";
                    }
                case "type":
                    {
                        var text = String(request, "text") ?? throw new AutomationException("Say what to type: \"text\".");
                        TakeKeyboard(window);
                        if (!window.IsTextInputActive)
                        {
                            throw new AutomationException(
                                $"Nothing that takes text has the keyboard: click or focus a text box first. It has: {(driver.Focused() is { } f ? WindowDriver.DescribeNode(f) : "nothing")}.");
                        }
                        driver.Type(text);
                        return $"Typed {text.Length} characters.";
                    }
                case "resize":
                    {
                        var width = Double(request, "width") ?? throw new AutomationException("Say the size: \"width\" and \"height\".");
                        var height = Double(request, "height") ?? throw new AutomationException("Say the size: \"width\" and \"height\".");
                        if (width < 1 || height < 1) throw new AutomationException("A window is at least 1 by 1.");
                        if (window.View?.TryResize(new Size((float)width, (float)height)) != true) return "The platform doesn't resize windows.";
                        var size = window.Metrics.Size;
                        return string.Create(CultureInfo.InvariantCulture, $"The window is {size.Width:0.##}×{size.Height:0.##}.");
                    }
                default:
                    throw new UnreachableException();
            }
        }, cancellation),
    };

    /// <summary>
    /// Does an accessibility action on a node. That runs the app's code directly, not as input the platform delivers:
    /// what it throws is answered to the client, and then thrown on the UI thread, where it takes the platform's
    /// failure path as it would from the platform's own call.
    /// </summary>
    private Task<string> Perform(Window window, JsonElement request, CancellationToken cancellation)
    {
        var name = String(request, "action") ?? throw new AutomationException("Say which action: \"action\", as \"Press\" or \"Increment\".");
        if (!Enum.TryParse<AccessibilityActions>(name, ignoreCase: true, out var action) || action == AccessibilityActions.None ||
            !Enum.IsDefined(action))
        {
            throw new AutomationException($"There is no action \"{name}\": {string.Join(", ", Enum.GetNames<AccessibilityActions>().Skip(1))}.");
        }
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _app.Dispatcher.Post(() =>
        {
            IAccessibilityNode node;
            try
            {
                node = FindNode(Current(window), request);
                if ((node.Actions & action) == 0)
                    throw new AutomationException($"{WindowDriver.DescribeNode(node)} doesn't take {action}.");
            }
            catch (Exception ex)
            {
                result.TrySetException(ex);
                return;
            }
            bool done;
            try
            {
                done = node.Perform(action);
            }
            catch (Exception ex)
            {
                result.TrySetException(new AutomationException($"The app threw {ex.GetType().Name} doing {action}: {ex.Message}"));
                ExceptionDispatchInfo.Throw(ex);
                return;
            }
            result.TrySetResult(done ? $"Did {action} on {WindowDriver.DescribeNode(node)}." : $"{action} did nothing on {WindowDriver.DescribeNode(node)}.");
        });
        return result.Task.WaitAsync(s_uiPatience, cancellation);
    }

    private static InputFocus TakeKeyboard(Window window) =>
        window.View is IViewInput input
            ? input.TakeFocus()
            : throw new AutomationException("The window's platform doesn't take input for automation.");

    // ---- Waiting -------------------------------------------------------------------------------------------

    private async Task WaitAsync(JsonElement request, Reply reply, CancellationToken cancellation)
    {
        var query = NodeQuery.From(request, "wait for");
        var gone = Bool(request, "gone") ?? false;
        var timeout = Seconds(request, "timeout", 10);
        var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            await SettleAsync(window, timeout - clock.Elapsed, reply, cancellation).ConfigureAwait(false);
            var found = await Ui(() => window.IsOpen
                    ? new WindowDriver(Current(window)).FindAll().Where(query.Accepts).Select(WindowDriver.DescribeNode).ToList()
                    : [],
                cancellation).ConfigureAwait(false);
            if (gone ? found.Count == 0 : found.Count > 0)
            {
                reply.Text = gone ? $"Nothing is {query.Sought}." : string.Join("\n", found);
                return;
            }
            if (clock.Elapsed >= timeout)
            {
                var tree = await Ui(() => window.IsOpen ? new WindowDriver(Current(window)).DescribeTree() : "(the window closed)", cancellation).ConfigureAwait(false);
                throw new AutomationException(string.Create(CultureInfo.InvariantCulture,
                    $"After {timeout.TotalSeconds:0.#} s, {(gone ? "something is still" : "nothing is")} {query.Sought}. The window has:\n{tree}"));
            }
            await Task.Delay(50, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// What a request seeks in the accessibility tree: a node read as <c>label</c> (exactly, or as <c>match</c> says:
    /// "prefix" or "contains"), with <c>role</c>, reading as <c>value</c> (its text, or a slider's number as the tree
    /// writes it), and checked or selected or not as <c>checked</c> and <c>selected</c> say; each but the label only if
    /// given.
    /// </summary>
    private sealed class NodeQuery
    {
        private readonly string? _label;
        private readonly string _match;
        private readonly AccessibilityRole? _role;
        private readonly string? _value;
        private readonly bool? _checked;
        private readonly bool? _selected;
        private readonly bool? _expanded;
        private readonly int? _level;

        private NodeQuery(string? label, string match, AccessibilityRole? role, string? value, bool? isChecked, bool? selected, bool? expanded, int? level)
        {
            _selected = selected;
            _expanded = expanded;
            _level = level;
            _label = label;
            _match = match;
            _role = role;
            _value = value;
            _checked = isChecked;
        }

        public static NodeQuery From(JsonElement request, string verb)
        {
            var label = String(request, "label");
            var role = Role(request);
            if (label is null && role is null) throw new AutomationException($"Say what to {verb}: a \"label\", a \"role\", or both.");
            var match = String(request, "match") ?? "exact";
            if (match is not ("exact" or "prefix" or "contains"))
                throw new AutomationException($"A label matches \"exact\", \"prefix\" or \"contains\", not \"{match}\".");
            return new NodeQuery(label, match, role, String(request, "value"), Bool(request, "checked"), Bool(request, "selected"),
                Bool(request, "expanded"), Int(request, "level"));
        }

        public bool Accepts(IAccessibilityNode node) => RoleMatches(node) && LabelMatches(node) && Differs(node) is null;

        private bool RoleMatches(IAccessibilityNode node) => _role is not { } role || node.Role == role;

        private bool LabelMatches(IAccessibilityNode node)
        {
            if (_label is null) return true;
            var label = node.Label ?? "";
            return _match switch
            {
                "prefix" => label.StartsWith(_label, StringComparison.Ordinal),
                "contains" => label.Contains(_label, StringComparison.Ordinal),
                _ => label == _label,
            };
        }

        /// <summary>How <paramref name="node"/> differs from the state sought (value, checked, selected, expanded, level), or null if it doesn't.</summary>
        private string? Differs(IAccessibilityNode node)
        {
            if (_checked is { } c && ((node.States & AccessibilityStates.Checked) != 0) != c) return c ? "not checked" : "checked";
            if (_selected is { } chosen && ((node.States & AccessibilityStates.Selected) != 0) != chosen) return chosen ? "not selected" : "selected";
            // Expanded or collapsed: only an item with items under it is either.
            if (_expanded is { } open)
            {
                if ((node.States & AccessibilityStates.Expandable) == 0) return "not expandable";
                if (((node.States & AccessibilityStates.Expanded) != 0) != open) return open ? "collapsed" : "expanded";
            }
            if (_level is { } level && node.Level != level) return string.Create(CultureInfo.InvariantCulture, $"at level {node.Level}, not {level}");
            if (_value is null || node.Value == _value) return null;
            if (node.Range is { } range && range.Value.ToString("0.###", CultureInfo.InvariantCulture) == _value) return null;
            var shown = node.Range is { } r ? r.Value.ToString("0.###", CultureInfo.InvariantCulture) : node.Value ?? "";
            return $"valued \"{shown}\", not \"{_value}\"";
        }

        /// <summary>
        /// The nodes close to what is sought, when none is it, each described with how it differs: read as sought but
        /// in another state or with another role; or, by its label, read as it but for case, valued as it (a combo box
        /// shows its choice, but is read as its own name), with it in its label, or with its label part of it. At most
        /// eight.
        /// </summary>
        public List<string> Near(IEnumerable<IAccessibilityNode> nodes)
        {
            var near = new List<string>();
            foreach (var node in nodes)
            {
                var why = Why(node);
                if (why is null) continue;
                near.Add($"{WindowDriver.DescribeNode(node)}: {why}");
                if (near.Count == 8) break;
            }
            return near;
        }

        private string? Why(IAccessibilityNode node)
        {
            if (LabelMatches(node))
            {
                // A role alone matches every node's label: only the role's own nodes are close.
                if (!RoleMatches(node)) return _label is null ? null : $"role {node.Role}, not {_role}";
                return Differs(node);
            }
            if (_label is not { Length: > 0 } sought || !RoleMatches(node)) return null;
            var label = node.Label ?? "";
            return label.Equals(sought, StringComparison.OrdinalIgnoreCase) ? "the label but for case"
                : node.Value == sought ? $"valued \"{sought}\": find it by its label, or add value=\"{sought}\" to a role"
                : _match != "contains" && label.Length > 0 && label.Contains(sought, StringComparison.OrdinalIgnoreCase) ? "has it in its label (match=contains)"
                : label.Length >= 3 && sought.Contains(label, StringComparison.OrdinalIgnoreCase) ? "its label is part of it"
                : null;
        }

        /// <summary>What is sought, in words: "read as "Save" with role Button".</summary>
        public string Sought
        {
            get
            {
                var text = new StringBuilder();
                if (_label is not null)
                {
                    text.Append("read as ");
                    text.Append(_match switch { "prefix" => "starting with ", "contains" => "containing ", _ => "" });
                    text.Append('"').Append(_label).Append('"');
                    if (_role is { } r) text.Append(" with role ").Append(r);
                }
                else
                {
                    text.Append("with role ").Append(_role);
                }
                if (_value is not null) text.Append(" valued \"").Append(_value).Append('"');
                if (_checked is { } c) text.Append(c ? ", checked" : ", not checked");
                if (_selected is { } chosen) text.Append(chosen ? ", selected" : ", not selected");
                if (_expanded is { } open) text.Append(open ? ", expanded" : ", collapsed");
                if (_level is { } level) text.Append(CultureInfo.InvariantCulture, $", at level {level}");
                return text.ToString();
            }
        }
    }

    /// <summary>
    /// Lets the window show everything it was told: draws a frame whenever it asks for one (even while hidden) and
    /// lets the app's posted work run between, until three checks in a row find it asking for none, or asking only
    /// because something animates (which asks for every frame); or for up to <paramref name="timeout"/>.
    /// </summary>
    private async Task SettleAsync(Window window, TimeSpan timeout, Reply reply, CancellationToken cancellation)
    {
        if (timeout <= TimeSpan.Zero) return;
        var clock = Stopwatch.StartNew();
        var quiet = 0;
        while (clock.Elapsed < timeout)
        {
            var state = await Ui(() =>
            {
                if (!window.IsOpen) return (Closed: true, Busy: false, Animating: false);
                var requested = window.IsFrameRequested;
                var animating = window.IsAnimating;
                if (requested) Capture(window).DrawFrame();
                // What animates for good doesn't keep it from settling; an animation moving to a target does, until it
                // arrives, even beside one that animates for good.
                return (Closed: false, Busy: requested && (!animating || window.IsTransitioning), Animating: animating);
            }, cancellation).ConfigureAwait(false);
            if (state.Closed)
            {
                reply.Settled = true;
                return;
            }
            reply.Animating = state.Animating;
            quiet = state.Busy ? 0 : quiet + 1;
            if (quiet == 3)
            {
                reply.Settled = true;
                return;
            }
            // Work the app posted, or a reply from another thread, may still ask for a frame.
            await Task.Delay(15, cancellation).ConfigureAwait(false);
        }
        reply.Settled = false;
        reply.FrameRequests = await Ui(() => window.IsOpen ? window.DescribeFrameRequests() : null, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// <paramref name="window"/>, laid out for what it was told last: a frame it asks for is drawn first, so what is
    /// read from it is current even right after input, or while something animates. Call on the UI thread.
    /// </summary>
    private static Window Current(Window window)
    {
        if (!window.IsOpen) throw new AutomationException("The window closed.");
        if (window.IsFrameRequested) Capture(window).DrawFrame();
        if (!window.IsOpen) throw new AutomationException("The window closed.");
        return window;
    }

    private static IViewCapture Capture(Window window) =>
        window.View as IViewCapture ?? throw new AutomationException("The window's platform doesn't draw frames for automation.");

    /// <summary>Runs <paramref name="func"/> on the UI thread.</summary>
    private Task<T> Ui<T>(Func<T> func, CancellationToken cancellation)
    {
        var dispatcher = _app.Dispatcher;
        if (dispatcher.HasShutDown) throw new AutomationException("The app stopped.");
        return dispatcher.InvokeAsync(func).WaitAsync(s_uiPatience, cancellation);
    }

    // ---- Windows and nodes -----------------------------------------------------------------------------------

    private string DescribeWindows()
    {
        var text = new StringBuilder();
        var windows = _app.Windows;
        if (windows.Count == 0) return "No windows are open.";
        for (var i = 0; i < windows.Count; i++)
        {
            var window = windows[i];
            var size = window.Metrics.Size;
            var focus = window.View is IViewInput input ? input.Focus : InputFocus.None;
            text.Append(CultureInfo.InvariantCulture, $"{i}: \"{window.Title}\" {size.Width:0.##}×{size.Height:0.##} at scale {window.Scale:0.##}");
            text.Append(focus switch
            {
                InputFocus.Platform => ", has the keyboard",
                InputFocus.Held => ", holds the keyboard for automation",
                _ => "",
            });
            text.Append('\n');
        }
        if (_app.Reloads > 0) text.Append(CultureInfo.InvariantCulture, $"Hot reloads so far: {_app.Reloads}.\n");
        return text.ToString();
    }

    private Window SelectWindow(JsonElement request)
    {
        var windows = _app.Windows;
        if (windows.Count == 0) throw new AutomationException("No windows are open.");
        if (Int(request, "windowId") is { } windowId)
        {
            return _ids.Find(windowId) is Window { IsOpen: true } byId && windows.Contains(byId)
                ? byId
                : throw new AutomationException($"No open window has id {windowId}:\n{DescribeWindows()}");
        }
        if (!request.TryGetProperty("window", out _) && Int(request, "element") is { } elementId)
        {
            return _ids.Find(elementId) is Element { Window: { IsOpen: true } owner } && windows.Contains(owner)
                ? owner
                : throw new AutomationException($"No element in an open window has id {elementId}: it is gone, or no id like it was given. \"elements\" lists them.");
        }
        if (request.TryGetProperty("window", out var which))
        {
            if (which.ValueKind == JsonValueKind.Number && which.TryGetInt32(out var index))
            {
                return index >= 0 && index < windows.Count
                    ? windows[index]
                    : throw new AutomationException($"There is no window {index}; there are {windows.Count}:\n{DescribeWindows()}");
            }
            if (which.ValueKind == JsonValueKind.String)
            {
                var title = which.GetString();
                var matching = windows.Where(w => w.Title == title).ToList();
                return matching.Count == 1
                    ? matching[0]
                    : throw new AutomationException($"{(matching.Count == 0 ? "No" : matching.Count.ToString(CultureInfo.InvariantCulture))} windows are titled \"{title}\":\n{DescribeWindows()}");
            }
            throw new AutomationException("\"window\" is an index or a title.");
        }
        return windows.FirstOrDefault(w => w.View is IViewInput { Focus: not InputFocus.None }) ?? windows[0];
    }

    /// <summary>Whether the request names an element or a point: an id, a label, or x and y.</summary>
    private static bool Names(JsonElement request) =>
        Int(request, "element") is not null || String(request, "label") is not null || String(request, "role") is not null ||
        (Double(request, "x") is not null && Double(request, "y") is not null);

    /// <summary>The element a request names: by id, by the label of its node, or the innermost drawn at a point.</summary>
    private Element ElementTargeted(Window window, JsonElement request)
    {
        if (Int(request, "element") is not null) return ElementNamed(window, request);
        if (String(request, "label") is not null || String(request, "role") is not null)
        {
            return FindNode(window, request) is ElementAccessibilityNode { Element: { } element }
                ? element
                : throw new AutomationException("That node is part of an element, not one itself (a link in a text, say): name the element by its id from \"elements\".");
        }
        if (Double(request, "x") is { } x && Double(request, "y") is { } y)
        {
            return ElementInspector.ElementAt(window, new Point((float)x, (float)y))
                ?? throw new AutomationException(string.Create(CultureInfo.InvariantCulture, $"Nothing is drawn at ({x:0.##}, {y:0.##})."));
        }
        throw new AutomationException("Say which element: an \"element\" id, a \"label\" (and \"role\"), or \"x\" and \"y\".");
    }

    /// <summary>
    /// Lets the user pick an element in a window, or with <c>cancel</c> ends picking: replies at once, and the element
    /// clicked comes later as a <c>"pick"</c> event on this connection, which keeps serving requests meanwhile (null
    /// when picking ends without one: Escape, a cancel, another pick, the window closing, the connection ending). The
    /// reply and the event carry the pick's number (<c>"pick"</c>), since an event ending one pick may come after the
    /// reply starting the next.
    /// </summary>
    private async Task PickAsync(JsonElement request, AutomationConnection connection, Reply reply, CancellationToken cancellation)
    {
        var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
        if (Bool(request, "cancel") == true)
        {
            reply.Text = await Ui(() =>
            {
                if (window.Overlay is not { IsPicking: true } overlay || overlay.Owner != connection) return "This connection isn't picking in the window.";
                window.ChangeOverlay(connection, static overlay => overlay.EndPicking(null));
                return "Picking ended.";
            }, cancellation).ConfigureAwait(false);
            return;
        }
        var (text, number) = await Ui(() =>
        {
            var current = Current(window);
            var number = ++_picks;
            current.ChangeOverlay(connection, overlay => overlay.StartPicking(element => connection.Post(AutomationEvents.Line("pick", json =>
            {
                json.WriteNumber("pick", number);
                json.WriteNumber("windowId", _ids.IdOf(current));
                if (element is null)
                {
                    json.WriteNull("element");
                    return;
                }
                json.WriteNumber("element", _ids.IdOf(element));
                json.WriteString("type", element.GetType().Name);
                if (ElementInspector.NameOf(element) is { } name) json.WriteString("name", name);
            }))));
            return ($"Picking in \"{current.Title}\": the element under the pointer is highlighted, and the one clicked comes as a \"pick\" event on this connection (Escape, or \"pick cancel=true\", ends it with none).", number);
        }, cancellation).ConfigureAwait(false);
        reply.Text = text;
        reply.Number("pick", number);
    }

    /// <summary>The element <c>"element"</c> names by its id, which must be in <paramref name="window"/>.</summary>
    private Element ElementNamed(Window window, JsonElement request)
    {
        var id = Int(request, "element") ?? throw new AutomationException("Say which element: \"element\", an id \"elements\" gave.");
        return _ids.Find(id) switch
        {
            Element element when ReferenceEquals(element.Window, window) => element,
            Element { Window: not null } => throw new AutomationException($"Element {id} is in another window."),
            _ => throw new AutomationException($"No element in the window has id {id}: it is gone, or no id like it was given. \"elements\" lists them."),
        };
    }

    /// <summary>
    /// The point at the middle of what of <paramref name="element"/> is visible, which must take the pointer there
    /// itself or through what it holds: one scrolled away, hidden or covered is refused, as a node is.
    /// </summary>
    private static Point PointOn(Window window, Element element, bool revealed = false)
    {
        var bounds = element.BoundsInWindow;
        var visible = element.VisibleInWindow(bounds);
        if (Toolbar.IsOffered(element))
        {
            throw new AutomationException($"{LayoutDescription.NameOf(element)} is put away for want of room: its toolbar offers it in its More menu. Choose it there, or make the window wider.");
        }
        if (!element.IsVisible || visible.IsEmpty)
        {
            throw new AutomationException($"{LayoutDescription.NameOf(element)} is not shown: it is hidden or scrolled out of sight.{(revealed ? "" : " Bring it into view first (reveal=true scrolls it there).")}");
        }
        var center = visible.Center;
        var there = window.HitTest(center);
        for (var at = there; at is not null; at = at.Parent)
        {
            if (ReferenceEquals(at, element)) return center;
        }
        throw new AutomationException(string.Create(CultureInfo.InvariantCulture,
            $"{LayoutDescription.NameOf(element)} is not what takes the pointer at its middle, ({center.X:0.#}, {center.Y:0.#}): {(there is null ? "nothing does" : $"{LayoutDescription.NameOf(there)} does")}. It is covered, or doesn't take the pointer."));
    }

    private void WriteWindows(Utf8JsonWriter json)
    {
        json.WriteStartArray();
        var windows = _app.Windows;
        for (var i = 0; i < windows.Count; i++)
        {
            var window = windows[i];
            var size = window.Metrics.Size;
            json.WriteStartObject();
            json.WriteNumber("id", _ids.IdOf(window));
            json.WriteNumber("index", i);
            json.WriteString("title", window.Title);
            json.WriteNumber("width", Math.Round(size.Width, 2));
            json.WriteNumber("height", Math.Round(size.Height, 2));
            json.WriteNumber("scale", window.Scale);
            json.WriteBoolean("keyboard", window.View is IViewInput { Focus: not InputFocus.None });
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }

    /// <summary>
    /// The one node a request names. None, or more than one, is refused: for none, with the nodes close to it and
    /// then what the window has; for several, with each of them and how to tell them apart.
    /// </summary>
    private static IAccessibilityNode FindNode(Window window, JsonElement request)
    {
        var query = NodeQuery.From(request, "find");
        var found = FindNodes(window, query, out var driver, out var nodes);
        if (found.Count == 1) return found[0];
        if (found.Count > 1)
        {
            var count = found.Count.ToString(CultureInfo.InvariantCulture);
            throw new AutomationException(
                $"{count} nodes in the window are {query.Sought}:\n  {string.Join("\n  ", found.Select(WindowDriver.DescribeNode))}\n" +
                "Tell them apart with role, value, checked, selected, expanded or level, or name one by its element id (\"elements\" lists them).");
        }
        var near = query.Near(nodes);
        throw new AutomationException(
            $"Nothing in the window is {query.Sought}.{(near.Count > 0 ? $"\nClose to it:\n  {string.Join("\n  ", near)}" : "")}\nThe window has:\n{driver.DescribeTree()}");
    }

    private static List<IAccessibilityNode> FindNodes(Window window, NodeQuery query, out WindowDriver driver, out List<IAccessibilityNode> nodes)
    {
        driver = new WindowDriver(window);
        nodes = driver.Nodes();
        return nodes.Where(query.Accepts).ToList();
    }

    /// <summary>
    /// <paramref name="element"/>, scrolled into view first (and the window laid out for it) when the request says
    /// <c>reveal</c> true, as a user scrolls to what they want before pressing it. Without it, what is scrolled away is
    /// refused, so that a script checks it can be reached as it is.
    /// </summary>
    private static Element Revealed(Window window, JsonElement request, Element element)
    {
        if (Bool(request, "reveal") != true) return element;
        Window.ShowInScrollers(element);
        Current(window);
        return element;
    }

    /// <summary>The node a request names, scrolled into view first when it says <c>reveal</c> true (see <see cref="Revealed"/>).</summary>
    private static IAccessibilityNode RevealedNode(Window window, JsonElement request)
    {
        var node = FindNode(window, request);
        if (Bool(request, "reveal") != true || (node.Actions & AccessibilityActions.ScrollIntoView) == 0) return node;
        node.Perform(AccessibilityActions.ScrollIntoView);
        Current(window);
        // Found again: scrolling may have built the rows around it anew.
        return FindNode(window, request);
    }

    /// <summary>The point a request aims at: the middle of a node it names, or its point.</summary>
    private (Point Point, string What) Target(Window window, JsonElement target)
    {
        if (Int(target, "element") is not null)
        {
            var element = Revealed(window, target, ElementNamed(window, target));
            return (PointOn(window, element, Bool(target, "reveal") == true), $"{LayoutDescription.NameOf(element)} #{_ids.IdOf(element)}");
        }
        if (String(target, "label") is not null || String(target, "role") is not null)
        {
            var node = RevealedNode(window, target);
            try
            {
                return (new WindowDriver(window).PointOn(node), WindowDriver.DescribeNode(node));
            }
            catch (InvalidOperationException ex)
            {
                // Refused as scrolled away or covered: say how a script gets past that, as a user would.
                var hint = Bool(target, "reveal") != true && (node.Actions & AccessibilityActions.ScrollIntoView) != 0
                    ? " (Add reveal=true to scroll it into view first.)"
                    : "";
                throw new AutomationException(ex.Message + hint);
            }
        }
        if (Double(target, "x") is { } x && Double(target, "y") is { } y)
        {
            return (new Point((float)x, (float)y), string.Create(CultureInfo.InvariantCulture, $"({x:0.##}, {y:0.##})"));
        }
        throw new AutomationException("Say where: a \"label\" (and \"role\"), an \"element\", or \"x\" and \"y\".");
    }

    private static AccessibilityRole? Role(JsonElement request)
    {
        if (String(request, "role") is not { } name) return null;
        return Enum.TryParse<AccessibilityRole>(name, ignoreCase: true, out var role) && Enum.IsDefined(role)
            ? role
            : throw new AutomationException($"There is no role \"{name}\": {string.Join(", ", Enum.GetNames<AccessibilityRole>())}.");
    }

    // ---- Keys ------------------------------------------------------------------------------------------------

    /// <summary>A key with its modifiers, written as "Shift+Tab", "Shortcut+S", "Enter", "a".</summary>
    private static (Key Key, KeyModifiers Modifiers) ParseKey(Window window, string spec)
    {
        var parts = spec.Split('+', StringSplitOptions.TrimEntries);
        // "Shortcut++" is the Plus key... spelled out as "Equal" with Shift on most layouts; a lone "+" is no key name.
        if (parts.Any(p => p.Length == 0)) throw new AutomationException($"\"{spec}\" isn't a key: write keys as \"Shift+Tab\".");
        var modifiers = KeyModifiers.None;
        for (var i = 0; i < parts.Length - 1; i++) modifiers |= Modifier(window, parts[i]) ?? throw new AutomationException($"\"{parts[i]}\" isn't a modifier: Shift, Control, Alt (Option), Meta (Command), or Shortcut.");
        return (KeyNamed(parts[^1]), modifiers);
    }

    private static KeyModifiers Modifiers(Window window, string? spec)
    {
        if (spec is null) return KeyModifiers.None;
        var modifiers = KeyModifiers.None;
        foreach (var part in spec.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            modifiers |= Modifier(window, part) ?? throw new AutomationException($"\"{part}\" isn't a modifier: Shift, Control, Alt (Option), Meta (Command), or Shortcut.");
        }
        return modifiers;
    }

    private static KeyModifiers? Modifier(Window window, string name) => name.ToLowerInvariant() switch
    {
        "shift" => KeyModifiers.Shift,
        "control" or "ctrl" => KeyModifiers.Control,
        "alt" or "option" or "opt" => KeyModifiers.Alt,
        "meta" or "command" or "cmd" => KeyModifiers.Meta,
        "shortcut" => window.KeyBindings.ShortcutModifier(),
        _ => null,
    };

    private static Key KeyNamed(string name)
    {
        if (name.Length == 1)
        {
            var c = char.ToUpperInvariant(name[0]);
            if (c is >= 'A' and <= 'Z') return (Key)((int)Key.A + (c - 'A'));
            if (c is >= '0' and <= '9') return (Key)((int)Key.Digit0 + (c - '0'));
        }
        var alias = name.ToLowerInvariant() switch
        {
            "return" => Key.Enter,
            "esc" => Key.Escape,
            "up" => Key.ArrowUp,
            "down" => Key.ArrowDown,
            "left" => Key.ArrowLeft,
            "right" => Key.ArrowRight,
            "del" or "forwarddelete" => Key.Delete,
            "pgup" => Key.PageUp,
            "pgdn" => Key.PageDown,
            _ => (Key?)null,
        };
        if (alias is { } aliased) return aliased;
        return Enum.TryParse<Key>(name, ignoreCase: true, out var key) && Enum.IsDefined(key) && key != Key.Unidentified
            ? key
            : throw new AutomationException($"There is no key \"{name}\": name it as Cis.Platform.Key does (Enter, Tab, ArrowUp, PageDown, F5, A, Digit1, Comma…).");
    }

    // ---- Reading requests ------------------------------------------------------------------------------------

    private static string? String(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null => null,
            _ => throw new AutomationException($"\"{name}\" is a string."),
        } : null;

    private static double? Double(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.Null => null,
            _ => throw new AutomationException($"\"{name}\" is a number."),
        } : null;

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var n) => n,
            JsonValueKind.Null => null,
            _ => throw new AutomationException($"\"{name}\" is a whole number."),
        } : null;

    private static bool? Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            _ => throw new AutomationException($"\"{name}\" is true or false."),
        } : null;

    private static JsonElement Object(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : throw new AutomationException($"\"{name}\" is an object: a \"label\" (and \"role\"), an \"element\", or \"x\" and \"y\".");

    private static TimeSpan Seconds(JsonElement e, string name, double fallback)
    {
        var seconds = Double(e, name) ?? fallback;
        if (seconds < 0 || seconds > 600) throw new AutomationException($"\"{name}\" is a number of seconds from 0 to 600.");
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>A reply being made: its fields, written as one JSON line.</summary>
    private sealed class Reply
    {
        private readonly List<(string Name, double Value)> _numbers = new();
        private readonly List<(string Name, byte[] Json)> _json = new();
        private string? _error;

        public JsonElement? Id { get; set; }
        public string? Text { get; set; }
        public bool? Settled { get; set; }
        public bool Animating { get; set; }
        // Why the window kept asking for frames, when it didn't settle.
        public string? FrameRequests { get; set; }
        public Action? AfterReply { get; set; }

        public void Number(string name, double value) => _numbers.Add((name, value));

        /// <summary>Adds a field whose value <paramref name="write"/> writes now (on the UI thread, where what it reads lives).</summary>
        public void Json(string name, Action<Utf8JsonWriter> write)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer)) write(json);
            _json.Add((name, buffer.WrittenSpan.ToArray()));
        }

        public void Fail(string error) => _error = error;

        public byte[] ToJsonLine()
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                if (Id is { } id)
                {
                    json.WritePropertyName("id");
                    id.WriteTo(json);
                }
                json.WriteBoolean("ok", _error is null);
                if (_error is not null)
                {
                    json.WriteString("error", _error);
                }
                else
                {
                    if (Text is not null) json.WriteString("text", Text);
                    foreach (var (name, value) in _numbers) json.WriteNumber(name, value);
                    foreach (var (name, value) in _json)
                    {
                        json.WritePropertyName(name);
                        json.WriteRawValue(value, skipInputValidation: true);
                    }
                }
                if (Settled is { } settled) json.WriteBoolean("settled", settled);
                if (Animating) json.WriteBoolean("animating", true);
                if (FrameRequests is not null) json.WriteString("frames", FrameRequests);
                json.WriteEndObject();
            }
            buffer.Write("\n"u8);
            return buffer.WrittenSpan.ToArray();
        }
    }
}

/// <summary>A request the automation server can't carry out, said to its client.</summary>
internal sealed class AutomationException(string message) : Exception(message);
