using System.Globalization;
using System.Text;
using System.Text.Json;
using Cis.Platform;

namespace Cis.UI.Automation;

// Windows and nodes: finding the window, element or accessibility node a command means, and where to act on it.
internal sealed partial class AutomationCommands
{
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
}
