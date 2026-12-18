using System.Globalization;
using System.Text;

namespace Cis.UI;

/// <summary>What kind of layout fault a <see cref="LayoutProblem"/> is.</summary>
public enum LayoutProblemKind
{
    /// <summary>
    /// The element put children (or room for them) outside itself without clipping them: it is smaller than what it
    /// holds, so they draw over its neighbours and take input meant for them. The element itself is reported, once,
    /// however many children it spills.
    /// </summary>
    ChildrenOutside,

    /// <summary>
    /// The element is larger than the room its parent gave it, because its fixed or least width or height is: it
    /// runs past its slot, over whatever is next to it.
    /// </summary>
    LargerThanSlot,

    /// <summary>
    /// What the element draws inside itself doesn't fit it: text that runs past its right edge (it doesn't wrap, or a
    /// word is wider than the label) or has lines below its bottom, cut off or drawn over what is below.
    /// </summary>
    ContentOverflow,

    /// <summary>
    /// A command in a <see cref="Toolbar"/> (a button, a menu button, a combo box) has nothing naming it: no text, no
    /// accessibility label, no tooltip, as an icon-only button has none of its own. Assistive technology has nothing
    /// to read for it, and the toolbar's "More" menu nothing to list it by when there is no room for it. Give it an
    /// accessibility label (or a tooltip). Reported whether it is shown or put away.
    /// </summary>
    UnnamedCommand,
}

/// <summary>
/// A fault <see cref="Window.AuditLayout"/> found: an element that, as last laid out, reaches outside the room it was
/// given. Rectangles are in the window's coordinates.
/// </summary>
public sealed class LayoutProblem
{
    internal LayoutProblem(Element element, LayoutProblemKind kind, Rect bounds, Rect limit, string detail)
    {
        Element = element;
        Kind = kind;
        Bounds = bounds;
        Limit = limit;
        Path = LayoutDescription.PathOf(element);
        Detail = detail;
    }

    /// <summary>The element at fault: for <see cref="LayoutProblemKind.ChildrenOutside"/>, the one that spilled them.</summary>
    public Element Element { get; }

    public LayoutProblemKind Kind { get; }

    /// <summary>
    /// What reaches out: the children's slots taken together, the element's bounds, or its content, as the kind
    /// says.
    /// </summary>
    public Rect Bounds { get; }

    /// <summary>What it should have kept within: the element's bounds, its slot, or its content area.</summary>
    public Rect Limit { get; }

    /// <summary>Where the element is in the tree, from the window's content down, as <see cref="Window.DescribeLayout"/> names elements.</summary>
    public string Path { get; }

    /// <summary>What is wrong and by how much, in words.</summary>
    public string Detail { get; }

    public override string ToString() => $"{Path}: {Detail}";
}

/// <summary>
/// Finds layout faults in a laid-out tree (see <see cref="LayoutProblemKind"/>), on request: it reads what the last
/// layout left (bounds, the slots elements were arranged in, clips) and adds no work to producing a frame.
/// </summary>
internal static class LayoutAuditor
{
    public static List<LayoutProblem> Audit(Element root, Rect rootSlot, float scale)
    {
        var problems = new List<LayoutProblem>();
        // Edges are rounded to device pixels as elements are arranged, each by up to half a pixel: no more than that
        // is noise.
        var tolerance = 0.5f / scale + 1e-3f;
        Visit(root, rootSlot, Point.Zero, tolerance, problems);
        return problems;
    }

    private static void Visit(Element element, Rect slot, Point origin, float tolerance, List<LayoutProblem> problems)
    {
        // Where the element's parent coordinates sit in the window.
        var bounds = element.Bounds;
        var inWindow = bounds.Offset(origin);
        if (!element.MayOverflow)
        {
            var over = Overhang(bounds, slot, tolerance);
            if (over is { } amount)
            {
                problems.Add(new LayoutProblem(element, LayoutProblemKind.LargerThanSlot, inWindow, slot.Offset(origin),
                    $"is {Size(bounds)} but was given {Size(slot)}, so it runs {Edges(amount)} its slot: its fixed or least size is more than the room there"));
            }
            if (element.AuditedContentSize() is { } drawn)
            {
                var content = element.ContentBounds;
                var reach = new Rect(content.X, content.Y, drawn.Width, drawn.Height);
                if (Overhang(reach, content, tolerance) is { } past)
                {
                    problems.Add(new LayoutProblem(element, LayoutProblemKind.ContentOverflow, reach.Offset(inWindow.Position), content.Offset(inWindow.Position),
                        $"{element.AuditedContentName} needs {Size(reach)} and has {Size(content)}, so it runs {Edges(past)} it{element.AuditedContentAdvice}"));
                }
            }
        }

        if (element is Toolbar toolbar) AuditCommands(toolbar, inWindow, problems);

        var childOrigin = new Point(inWindow.X - element.ChildOffset.X, inWindow.Y - element.ChildOffset.Y);
        var own = new Rect(0, 0, bounds.Width, bounds.Height);
        var spilled = Rect.Empty;
        var spilledCount = 0;
        Element? first = null;
        foreach (var child in element.Children)
        {
            if (!child.IsVisible) continue;
            var childSlot = child.ArrangedSlot;
            if (child.Bounds.Width <= 0 && child.Bounds.Height <= 0 && childSlot.Width <= 0 && childSlot.Height <= 0) continue;
            if (!element.ClipToBounds && !element.MayOverflow && !child.MayOverflow)
            {
                // The room the parent gave the child, scrolled as the child is.
                var given = childSlot.Offset(-element.ChildOffset.X, -element.ChildOffset.Y);
                if (Overhang(given, own, tolerance) is not null)
                {
                    spilled = spilledCount == 0 ? given : spilled.Union(given);
                    first ??= child;
                    spilledCount++;
                }
            }
            Visit(child, childSlot, childOrigin, tolerance, problems);
        }
        if (spilledCount > 0)
        {
            var amount = Overhang(spilled, own, tolerance)!.Value;
            var which = spilledCount == 1 ? $"its child {LayoutDescription.NameOf(first!)}" : $"{spilledCount} of its children, the first {LayoutDescription.NameOf(first!)},";
            problems.Add(new LayoutProblem(element, LayoutProblemKind.ChildrenOutside, spilled.Offset(inWindow.Position), inWindow,
                $"is {Size(bounds)} and puts {which} outside itself, as far as {Edges(amount)} it; it is smaller than what it holds and doesn't clip: give it room, or let its content scroll, wrap or end in an ellipsis"));
        }
    }

    /// <summary>Reports the commands of <paramref name="toolbar"/> with nothing to name them, put away or not.</summary>
    private static void AuditCommands(Toolbar toolbar, Rect inWindow, List<LayoutProblem> problems)
    {
        foreach (var child in toolbar.Items)
        {
            if (!child.WantsVisible || !Toolbar.IsCommand(child)) continue;
            if (!string.IsNullOrEmpty(child.ResolveAccessibilityLabel())) continue;
            var bounds = child.IsVisible ? child.BoundsInWindow : inWindow;
            problems.Add(new LayoutProblem(child, LayoutProblemKind.UnnamedCommand, bounds, inWindow,
                "is a toolbar command with nothing naming it (no text, accessibility label or tooltip): assistive technology has nothing to read for it, " +
                "and the toolbar's More menu nothing to list it by; give it an accessibilityLabel"));
        }
    }

    /// <summary>How far <paramref name="inner"/> runs past each edge of <paramref name="outer"/>, or null if it stays within.</summary>
    private static Thickness? Overhang(Rect inner, Rect outer, float tolerance)
    {
        var left = MathF.Max(0, outer.Left - inner.Left);
        var top = MathF.Max(0, outer.Top - inner.Top);
        var right = MathF.Max(0, inner.Right - outer.Right);
        var bottom = MathF.Max(0, inner.Bottom - outer.Bottom);
        if (left <= tolerance && top <= tolerance && right <= tolerance && bottom <= tolerance) return null;
        return new Thickness(left > tolerance ? left : 0, top > tolerance ? top : 0, right > tolerance ? right : 0, bottom > tolerance ? bottom : 0);
    }

    private static string Edges(Thickness amount)
    {
        var parts = new List<string>(4);
        if (amount.Left > 0) parts.Add($"{Number(amount.Left)} left of");
        if (amount.Top > 0) parts.Add($"{Number(amount.Top)} above");
        if (amount.Right > 0) parts.Add($"{Number(amount.Right)} right of");
        if (amount.Bottom > 0) parts.Add($"{Number(amount.Bottom)} below");
        return string.Join(" and ", parts);
    }

    private static string Size(Rect rect) => $"{Number(rect.Width)}×{Number(rect.Height)}";

    internal static string Number(float value) => MathF.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary>The tree as text (see <see cref="Window.DescribeLayout"/>), and the names elements go by in it.</summary>
internal static class LayoutDescription
{
    private const int MaxText = 60;

    public static string Describe(Window window, Size size, Element? root, IReadOnlyList<Popup> popups, Element? windowButtons, IReadOnlyList<LayoutProblem> problems)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Window {LayoutAuditor.Number(size.Width)}×{LayoutAuditor.Number(size.Height)}");
        if (window.Title is { Length: > 0 } title) text.Append(CultureInfo.InvariantCulture, $" \"{Shorten(title)}\"");
        text.Append('\n');
        var byElement = new Dictionary<Element, List<LayoutProblem>>(ReferenceEqualityComparer.Instance);
        foreach (var problem in problems)
        {
            if (!byElement.TryGetValue(problem.Element, out var list)) byElement[problem.Element] = list = new();
            list.Add(problem);
        }
        var truncated = new List<Label>();
        if (root is not null) Append(text, root, window, byElement, truncated, "", true, true);
        foreach (var popup in popups)
        {
            if (popup.Anchor is { } anchor) text.Append("Popup beside ").Append(PathOf(anchor));
            else text.Append("Popup on the window");
            text.Append(popup.TakesFocus ? ", taking focus" : "");
            // Past the window's edges there, as it may be (its place is in the window's coordinates all the same).
            if (popup.Surface is { } surface) text.Append(", on a window of its own over ").Append(Rectangle(surface.Area));
            text.Append(":\n");
            Append(text, popup.Content, window, byElement, truncated, "", true, true);
        }
        if (windowButtons is not null)
        {
            text.Append("The window's buttons, drawn by the window:\n");
            Append(text, windowButtons, window, byElement, truncated, "", true, true);
        }
        if (truncated.Count > 0)
        {
            // Sometimes meant (a title kept to a line), sometimes not: listed with their whole text to judge.
            text.Append(CultureInfo.InvariantCulture, $"\n{truncated.Count} label{(truncated.Count == 1 ? "" : "s")} cut short with an ellipsis:\n");
            foreach (var label in truncated) text.Append("- ").Append(PathOf(label)).Append(": \"").Append(label.Text.ReplaceLineEndings(" ")).Append("\"\n");
        }
        if (problems.Count > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n{problems.Count} layout problem{(problems.Count == 1 ? "" : "s")}:\n");
            foreach (var problem in problems) text.Append("- ").Append(problem).Append('\n');
        }
        return text.ToString();
    }

    private static void Append(StringBuilder text, Element element, Window window, Dictionary<Element, List<LayoutProblem>> problems,
        List<Label> truncated, string indent, bool last, bool root)
    {
        text.Append(indent);
        if (!root) text.Append(last ? "└ " : "├ ");
        text.Append(NameOf(element));
        if (element.IsVisible)
        {
            var bounds = element.BoundsInWindow;
            text.Append(' ').Append(Rectangle(bounds));
            // What it needs where it got less (it was squeezed), and the room it was given where it took other than that.
            var wanted = element.WantedSize;
            if (wanted.Width > bounds.Width + 0.01f || wanted.Height > bounds.Height + 0.01f)
            {
                text.Append(CultureInfo.InvariantCulture, $" wants {LayoutAuditor.Number(wanted.Width)}×{LayoutAuditor.Number(wanted.Height)}");
            }
            var given = element.ArrangedSlot.Offset(bounds.X - element.Bounds.X, bounds.Y - element.Bounds.Y);
            if (!Near(given.X, bounds.X) || !Near(given.Y, bounds.Y) || !Near(given.Width, bounds.Width) || !Near(given.Height, bounds.Height))
            {
                text.Append(" given ").Append(Rectangle(given));
            }
        }
        if (!element.IsVisible)
        {
            text.Append(" hidden");
        }
        else
        {
            if (element.ClipToBounds) text.Append(" clips");
            if (element.ChildOffset != Point.Zero)
            {
                text.Append(CultureInfo.InvariantCulture, $" scrolled {LayoutAuditor.Number(element.ChildOffset.X)},{LayoutAuditor.Number(element.ChildOffset.Y)}");
            }
            if (!element.IsEnabled) text.Append(" disabled");
            if (ReferenceEquals(window.FocusedElement, element)) text.Append(" focused");
            if (element.ActsModal) text.Append(" modal");
            if (element is Label { IsTruncated: true } cut)
            {
                text.Append(" truncated");
                truncated.Add(cut);
            }
            if (element.MayOverflow) text.Append(" may-overflow");
        }
        text.Append('\n');
        var childIndent = root ? "" : indent + (last ? "  " : "│ ");
        if (problems.TryGetValue(element, out var own))
        {
            foreach (var problem in own) text.Append(childIndent).Append("  !! ").Append(problem.Detail).Append('\n');
        }
        // A hidden element's subtree takes no space and draws nothing: one line says so.
        if (!element.IsVisible) return;
        var children = element.Children;
        for (var i = 0; i < children.Length; i++) Append(text, children[i], window, problems, truncated, childIndent, i == children.Length - 1, false);
    }

    private static string Rectangle(Rect rect) =>
        $"({LayoutAuditor.Number(rect.X)},{LayoutAuditor.Number(rect.Y)} {LayoutAuditor.Number(rect.Width)}×{LayoutAuditor.Number(rect.Height)})";

    private static bool Near(float a, float b) => MathF.Abs(a - b) < 0.01f || (float.IsInfinity(a) && a == b);

    /// <summary>
    /// An element as the description and problems name it: its type, then its text (a label's), or the name assistive
    /// technology reads, quoted.
    /// </summary>
    public static string NameOf(Element element)
    {
        var name = element.GetType().Name;
        var said = element is Label label ? label.Text : element.ResolveAccessibilityLabel();
        return string.IsNullOrEmpty(said) ? name : $"{name} \"{Shorten(said)}\"";
    }

    public static string PathOf(Element element)
    {
        var parts = new List<string>();
        for (var at = element; at is not null; at = at.Parent)
        {
            if (at.Parent is { } parent) parts.Add($"{NameOf(at)}[{IndexIn(parent, at)}]");
            else parts.Add(NameOf(at));
        }
        parts.Reverse();
        return string.Join(" > ", parts);
    }

    private static int IndexIn(Element parent, Element child)
    {
        var children = parent.Children;
        for (var i = 0; i < children.Length; i++)
        {
            if (ReferenceEquals(children[i], child)) return i;
        }
        return -1;
    }

    private static string Shorten(string text)
    {
        var line = text.ReplaceLineEndings(" ");
        return line.Length <= MaxText ? line : string.Concat(line.AsSpan(0, MaxText - 1), "…");
    }
}
