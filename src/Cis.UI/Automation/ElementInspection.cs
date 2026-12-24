using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Cis.Reactive;

namespace Cis.UI.Automation;

/// <summary>
/// The ids the automation channel gives the elements and windows it reports, so that a later request can name one
/// (<c>"element": 12</c>). An element gets its id the first time it is reported and keeps it while it lives; ids are
/// never used again, so one naming an element that is gone names nothing. Nothing is kept on the elements themselves,
/// and the table holds them weakly: an element the app lets go of is collected as usual. Used on the UI thread.
/// </summary>
internal sealed class AutomationIds
{
    private readonly ConditionalWeakTable<object, StrongBox<long>> _ids = new();
    private readonly Dictionary<long, WeakReference<object>> _byId = new();
    private long _next;
    // When the reverse table is next swept of things collected since: twice its size after the last sweep.
    private int _sweepAt = 1024;

    public long IdOf(object item)
    {
        if (_ids.TryGetValue(item, out var known)) return known.Value;
        var id = ++_next;
        _ids.Add(item, new StrongBox<long>(id));
        if (_byId.Count >= _sweepAt) Sweep();
        _byId[id] = new WeakReference<object>(item);
        return id;
    }

    /// <summary>The element or window with <paramref name="id"/>, if it still lives.</summary>
    public object? Find(long id) => _byId.TryGetValue(id, out var weak) && weak.TryGetTarget(out var item) ? item : null;

    private void Sweep()
    {
        List<long>? dead = null;
        foreach (var (id, weak) in _byId)
        {
            if (!weak.TryGetTarget(out _)) (dead ??= new()).Add(id);
        }
        if (dead is not null)
        {
            foreach (var id in dead) _byId.Remove(id);
        }
        _sweepAt = Math.Max(1024, _byId.Count * 2);
    }
}

/// <summary>Writes elements for the automation channel: the tree (<c>elements</c>) and one element's details (<c>element</c>).</summary>
internal static class ElementInspector
{
    /// <summary>
    /// Writes <paramref name="element"/> and what is in it, down to <paramref name="depth"/> levels (all, if
    /// negative), as a JSON object: id, type, name, bounds in the window, flags, and children (or how many there are,
    /// below the depth). Counts the elements written into <paramref name="count"/>.
    /// </summary>
    public static void WriteTree(Utf8JsonWriter json, Element element, Window window, AutomationIds ids, int depth, ref int count)
    {
        count++;
        json.WriteStartObject();
        json.WriteNumber("id", ids.IdOf(element));
        json.WriteString("type", element.GetType().Name);
        if (NameOf(element) is { } name) json.WriteString("name", name);
        WriteRect(json, "bounds", element.BoundsInWindow);
        json.WriteStartArray("flags");
        foreach (var flag in Flags(element, window)) json.WriteStringValue(flag);
        json.WriteEndArray();
        var children = element.Children;
        if (depth == 0 && children.Length > 0)
        {
            json.WriteNumber("childCount", children.Length);
        }
        else
        {
            json.WriteStartArray("children");
            foreach (var child in children) WriteTree(json, child, window, ids, depth - 1, ref count);
            json.WriteEndArray();
        }
        json.WriteEndObject();
    }

    /// <summary>
    /// What a reader is told an element is: a label's text, else what assistive technology reads it as (a text box's
    /// name, never what it holds).
    /// </summary>
    public static string? NameOf(Element element)
    {
        var said = element is Label label ? label.Text : element.ResolveAccessibilityLabel();
        return string.IsNullOrEmpty(said) ? null : said;
    }

    private static IEnumerable<string> Flags(Element element, Window window)
    {
        if (Toolbar.IsOffered(element)) yield return "put away (in its toolbar's More menu)";
        else if (!element.IsVisible) yield return "hidden";
        if (!element.IsEnabled) yield return "disabled";
        if (ReferenceEquals(window.FocusedElement, element)) yield return "focused";
        if (element.ClipToBounds) yield return "clips";
        if (element.ChildOffset != Cis.Point.Zero) yield return "scrolled";
        if (element.ActsModal) yield return "modal";
        if (element is Label { IsTruncated: true }) yield return "truncated";
        if (element.MayOverflow) yield return "may-overflow";
        if (element.IsAnimating || element.MovesAtTimes) yield return "animating";
    }

    /// <summary>
    /// The innermost shown element drawn at <paramref name="point"/> (in the window's coordinates), the last child
    /// first as drawing puts it on top, whether or not it takes the pointer (a label doesn't): what a developer points
    /// at to inspect. Parts clipped away by what an element is in don't count.
    /// </summary>
    public static Element? ElementAt(Window window, Point point)
    {
        // What the window draws of itself is over everything; the popups over the content, the last opened on top.
        if (window.Chrome is { } chrome && At(chrome, point) is { } own) return own;
        for (var i = window.Popups.Count - 1; i >= 0; i--)
        {
            if (At(window.Popups[i].Content, point) is { } inPopup) return inPopup;
        }
        return window.Content is { } content ? At(content, point) : null;

        static Element? At(Element element, Point point)
        {
            if (!element.IsVisible || !element.VisibleInWindow(element.BoundsInWindow).Contains(point)) return null;
            var children = element.Children;
            for (var i = children.Length - 1; i >= 0; i--)
            {
                if (At(children[i], point) is { } inner) return inner;
            }
            return element;
        }
    }

    /// <summary>Collects what is known about <paramref name="element"/> (see <see cref="ElementDetails"/>).</summary>
    public static ElementDetails Details(Element element, Window window)
    {
        var details = new ElementDetails();
        details.Group(element.GetType().Name);
        element.AddDetails(details);

        details.Group("Layout");
        details.Add("Bounds", ElementDetails.Rect(element.BoundsInWindow));
        var given = element.ArrangedSlot.Offset(element.BoundsInWindow.X - element.Bounds.X, element.BoundsInWindow.Y - element.Bounds.Y);
        details.Add("Given", ElementDetails.Rect(given));
        details.Add("Desired", ElementDetails.Size(element.DesiredSize));
        var wanted = element.WantedSize;
        if (wanted.Width > element.Bounds.Width + 0.01f || wanted.Height > element.Bounds.Height + 0.01f) details.Add("Wants", ElementDetails.Size(wanted));
        details.Add("Width", ElementDetails.Number(element.Width));
        details.Add("Height", ElementDetails.Number(element.Height));
        details.Add("MinWidth", ElementDetails.Number(element.MinWidth));
        details.Add("MaxWidth", ElementDetails.Number(element.MaxWidth));
        details.Add("MinHeight", ElementDetails.Number(element.MinHeight));
        details.Add("MaxHeight", ElementDetails.Number(element.MaxHeight));
        details.Add("Margin", ElementDetails.Thickness(element.Margin));
        details.Add("Padding", ElementDetails.Thickness(element.Padding));
        details.Add("HorizontalAlignment", element.HorizontalAlignment.ToString());
        details.Add("VerticalAlignment", element.VerticalAlignment.ToString());
        if (element.ChildOffset != Cis.Point.Zero) details.Add("Scrolled", ElementDetails.Point(element.ChildOffset));

        details.Group("Look");
        details.Add("Background", ElementDetails.Brush(element.Background));
        details.Add("Foreground", ElementDetails.Brush(element.InheritedForeground));
        details.Add("BorderBrush", ElementDetails.Brush(element.BorderBrush));
        details.Add("BorderWidth", ElementDetails.Number(element.BorderWidth));
        details.Add("CornerRadius", ElementDetails.Corners(element.CornerRadius));
        details.Add("Shadow", element.Shadow is { } shadow
            ? $"{shadow.Color} offset {ElementDetails.Number(shadow.OffsetX)}, {ElementDetails.Number(shadow.OffsetY)} blur {ElementDetails.Number(shadow.Blur)}"
            : "none");
        details.Add("Opacity", ElementDetails.Number(element.Opacity));
        details.Add("ClipToBounds", ElementDetails.Bool(element.ClipToBounds));

        details.Group("State");
        details.Add("Visible", ElementDetails.Bool(element.IsVisible));
        details.Add("Enabled", element.IsEnabled == element.IsEffectivelyEnabled
            ? ElementDetails.Bool(element.IsEnabled)
            : $"{ElementDetails.Bool(element.IsEnabled)}, but not in effect: something it is in is disabled");
        details.Add("Focusable", ElementDetails.Bool(element.Focusable));
        details.Add("Focused", ElementDetails.Bool(ReferenceEquals(window.FocusedElement, element)));
        details.Add("UnderPointer", ElementDetails.Bool(window.IsUnderPointer(element)));
        details.Add("Cursor", element.Cursor?.ToString() ?? "its parent's");
        details.Add("Modal", ElementDetails.Bool(element.ActsModal));
        details.Add("MayOverflow", ElementDetails.Bool(element.MayOverflow));
        details.Add("Animating", ElementDetails.Bool(element.IsAnimating || element.MovesAtTimes));

        details.Group("Accessibility");
        details.Add("Role", element.AccessibilityRole?.ToString() ?? "from its kind");
        details.Add("Label", NameOf(element) is { } name ? ElementDetails.Quote(name) : "none");
        details.Add("Hidden", ElementDetails.Bool(element.IsAccessibilityHidden));
        details.Add("Selected", ElementDetails.Bool(element.IsAccessibilitySelected));
        return details;
    }

    /// <summary>
    /// The element's bindings: the computations it owns (what <see cref="Element.Bind{T}"/> and the parameters given
    /// signals made, and the reactions that follow what measuring and drawing it read), each with what it sets, how
    /// often it ran and how many reactive values it reads.
    /// </summary>
    public static List<(string What, int Runs, int Sources)> Bindings(Element element)
    {
        var bindings = new List<(string, int, int)>();
        Collect(element, bindings);
        return bindings;

        static void Collect(Owner owner, List<(string, int, int)> into)
        {
            foreach (var owned in owner.Owned)
            {
                switch (owned)
                {
                    case Computation computation:
                        into.Add((BindingName(computation.Label), computation.Runs, computation.SourceCount));
                        break;
                    case Element:
                        // An element owned here is reported on its own.
                        break;
                    case Owner nested:
                        Collect(nested, into);
                        break;
                }
            }
        }
    }

    /// <summary>
    /// What a binding sets, from the code that sets it: "Width" from <c>static (e, v) =&gt; e.Width = v</c>; else the
    /// code itself, shortened; "a computation" when nothing named it.
    /// </summary>
    internal static string BindingName(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "a computation";
        var arrow = code.IndexOf("=>", StringComparison.Ordinal);
        if (arrow >= 0)
        {
            var body = code.AsSpan(arrow + 2).Trim();
            var dot = body.IndexOf('.');
            var assign = body.IndexOf('=');
            // "e.Width = v": one member of the parameter, assigned.
            if (dot > 0 && assign > dot && body[(assign + 1)..].TrimStart() is { Length: > 0 } rest && rest[0] != '=')
            {
                var member = body[(dot + 1)..assign].Trim();
                if (member.Length > 0 && IsIdentifier(member)) return member.ToString();
            }
        }
        var line = code.ReplaceLineEndings(" ");
        return line.Length <= 80 ? line : string.Concat(line.AsSpan(0, 79), "…");

        static bool IsIdentifier(ReadOnlySpan<char> text)
        {
            foreach (var c in text)
            {
                if (!char.IsLetterOrDigit(c) && c != '_') return false;
            }
            return !char.IsDigit(text[0]);
        }
    }

    /// <summary>Writes the details and bindings as JSON properties of the object being written.</summary>
    public static void WriteDetails(Utf8JsonWriter json, Element element, Window window, AutomationIds ids)
    {
        json.WriteNumber("id", ids.IdOf(element));
        json.WriteString("type", element.GetType().Name);
        if (NameOf(element) is { } name) json.WriteString("name", name);
        json.WriteString("path", LayoutDescription.PathOf(element));
        if (element.Parent is { } parent)
        {
            json.WriteNumber("parent", ids.IdOf(parent));
        }
        // The root of a popup has no parent: what it is shown beside instead (null for one on the window itself).
        else if (element.HostPopup is { } popup)
        {
            if (popup.Anchor is { } anchor) json.WriteNumber("anchor", ids.IdOf(anchor));
            else json.WriteNull("anchor");
        }
        json.WriteStartArray("children");
        foreach (var child in element.Children) json.WriteNumberValue(ids.IdOf(child));
        json.WriteEndArray();
        WriteRect(json, "bounds", element.BoundsInWindow);
        WriteBox(json, element);
        json.WriteStartArray("properties");
        foreach (var (group, property, value) in Details(element, window).Items)
        {
            json.WriteStartObject();
            json.WriteString("group", group);
            json.WriteString("name", property);
            json.WriteString("value", value);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteStartArray("bindings");
        foreach (var (what, runs, sources) in Bindings(element))
        {
            json.WriteStartObject();
            json.WriteString("sets", what);
            json.WriteNumber("runs", runs);
            json.WriteNumber("reads", sources);
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }

    /// <summary>The details as text, for people and agents: a heading, then each group's properties, then the bindings.</summary>
    public static string DescribeDetails(Element element, Window window, AutomationIds ids)
    {
        var text = new StringBuilder();
        text.Append(LayoutDescription.NameOf(element)).Append(CultureInfo.InvariantCulture, $" #{ids.IdOf(element)}\n");
        text.Append(LayoutDescription.PathOf(element)).Append('\n');
        var group = "";
        foreach (var (g, property, value) in Details(element, window).Items)
        {
            if (g != group)
            {
                group = g;
                text.Append(group).Append('\n');
            }
            text.Append("  ").Append(property).Append(": ").Append(value).Append('\n');
        }
        var bindings = Bindings(element);
        text.Append(CultureInfo.InvariantCulture, $"Bindings ({bindings.Count})\n");
        foreach (var (what, runs, sources) in bindings)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"  {what}: ran {runs} time{(runs == 1 ? "" : "s")}, reads {sources} value{(sources == 1 ? "" : "s")}\n");
        }
        return text.ToString();
    }

    /// <summary>
    /// The element's box as the highlight draws it (<see cref="WindowOverlay.BoxesOf"/>): its margin, border width and
    /// padding as numbers (left, top, right, bottom), and the rectangles in the window they make, with the margin
    /// (<c>"outer"</c>) and within the padding (<c>"content"</c>).
    /// </summary>
    private static void WriteBox(Utf8JsonWriter json, Element element)
    {
        var (outer, _, content) = WindowOverlay.BoxesOf(element);
        json.WriteStartObject("box");
        WriteSides(json, "margin", element.Margin);
        json.WriteNumber("border", Math.Round(element.BorderWidth, 2));
        WriteSides(json, "padding", element.Padding);
        WriteRect(json, "outer", outer);
        WriteRect(json, "content", content);
        json.WriteEndObject();

        static void WriteSides(Utf8JsonWriter json, string name, Thickness sides)
        {
            json.WriteStartArray(name);
            json.WriteNumberValue(Math.Round(sides.Left, 2));
            json.WriteNumberValue(Math.Round(sides.Top, 2));
            json.WriteNumberValue(Math.Round(sides.Right, 2));
            json.WriteNumberValue(Math.Round(sides.Bottom, 2));
            json.WriteEndArray();
        }
    }

    public static void WriteRect(Utf8JsonWriter json, string name, Rect rect)
    {
        json.WriteStartArray(name);
        json.WriteNumberValue(Math.Round(rect.X, 2));
        json.WriteNumberValue(Math.Round(rect.Y, 2));
        json.WriteNumberValue(Math.Round(rect.Width, 2));
        json.WriteNumberValue(Math.Round(rect.Height, 2));
        json.WriteEndArray();
    }
}
