using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// Where the control functions put what they make: the region a <see cref="Content"/> block is building into, for the
/// block's duration, on the UI thread.
/// </summary>
/// <remarks>
/// A control function makes its element, adds it at the end of the current region, and builds its own block (if it
/// has one) into a region of its own. Building is single-threaded like the rest of the tree, so the current region is
/// per thread; it is restored however a block ends.
/// </remarks>
internal static class Builder
{
    [ThreadStatic] private static Region? s_target;
    // The element to focus once the outermost block being built ends.
    [ThreadStatic] private static Element? s_focus;

    /// <summary>The region being built into.</summary>
    /// <exception cref="InvalidOperationException">No block is being built.</exception>
    public static Region Target => s_target ?? throw new InvalidOperationException(
        "A control function (Label, StackPanel, ...) was called outside a content block. Call it inside content: () => { ... }, " +
        "or in a function that such a block calls; an event handler that wants other elements shown changes state instead.");

    /// <summary>Runs <paramref name="content"/> with <paramref name="region"/> as the region being built into.</summary>
    /// <remarks>
    /// When the outermost block ends, the element asked to be focused (<see cref="FocusWhenBuilt"/>) gets focus: by
    /// then what it is in is built and in place, and what focus moving away runs (a <c>LostFocus</c> handler) runs
    /// with no block half built. A block that throws focuses nothing.
    /// </remarks>
    public static void Fill(Region region, Content content)
    {
        var previous = s_target;
        s_target = region;
        try
        {
            content();
        }
        catch
        {
            if (previous is null) s_focus = null;
            throw;
        }
        finally
        {
            s_target = previous;
        }
        if (previous is not null || s_focus is not { } focus) return;
        s_focus = null;
        focus.Focus();
    }

    /// <summary>
    /// Focuses <paramref name="element"/> when the outermost block being built ends, if it can take focus then; the
    /// last element asking in a build gets it.
    /// </summary>
    public static void FocusWhenBuilt(Element element) => s_focus = element;

    /// <summary>Whether a block is being built on this thread.</summary>
    public static bool IsBuilding => s_target is not null;

    /// <summary>Adds <paramref name="element"/> at the end of the region being built into.</summary>
    public static T Place<T>(T element)
        where T : Element
    {
        Target.Add(element);
        return element;
    }

    /// <summary>
    /// The theme the children of an element being made are built in: the element's own <paramref name="theme"/>
    /// parameter if it was given one, else the theme of the block making the element.
    /// </summary>
    public static IReadOnlySignal<Theme> ThemeFor(Prop<Theme>? theme) => theme is { } own ? own.ToSignal() : Target.Theme;

    /// <summary>Builds <paramref name="content"/> into a panel's children, in <paramref name="theme"/>.</summary>
    public static void FillPanel(Panel panel, Content content, IReadOnlySignal<Theme> theme) =>
        Fill(new Region(new PanelHost(panel), theme, s_target?.Window, s_target?.Values), content);

    /// <summary>
    /// Builds <paramref name="content"/> into a panel's children, in <paramref name="theme"/>, for <paramref name="window"/>:
    /// a root of its own (a page's), which values provided where it is built don't reach.
    /// </summary>
    public static void FillRoot(Panel panel, Content content, IReadOnlySignal<Theme> theme, Window window) =>
        Fill(new Region(new PanelHost(panel), theme, window, null), content);

    /// <summary>Builds <paramref name="content"/> into a slot that holds one element (a button's content, a window's), in <paramref name="theme"/>.</summary>
    /// <param name="what">What the slot is, for the message when the block makes more than one element: "A button's content".</param>
    /// <param name="window">The window the content is for, when the slot is a window's; else the block's.</param>
    public static void FillSlot(string what, Func<Element?> get, Action<Element> set, Content content, IReadOnlySignal<Theme> theme,
        Window? window = null) =>
        Fill(new Region(new SlotHost(what, get, set), theme, window ?? s_target?.Window, s_target?.Values), content);

    /// <summary>
    /// Builds <paramref name="content"/> in <paramref name="theme"/>, for <paramref name="window"/>, with
    /// <paramref name="values"/> provided, and returns the one element it made (a list's row).
    /// </summary>
    /// <exception cref="InvalidOperationException">It made none, or more than one.</exception>
    public static Element BuildOne(Content content, string what, IReadOnlySignal<Theme> theme, Window? window, ContextValues? values)
    {
        Element? made = null;
        var host = new SlotHost(what, () => made, element => made = element);
        Fill(new Region(host, theme, window, values), content);
        return made ?? throw new InvalidOperationException($"{what} made no element; it has to make exactly one.");
    }
}

/// <summary>What a region puts its elements in: a panel's children, or a slot for one element.</summary>
internal abstract class ChildHost
{
    /// <summary>Where <paramref name="child"/> is among the host's children, or -1 if it isn't one (any more).</summary>
    public abstract int IndexOf(Element child);

    public abstract void Insert(int index, Element child);

    /// <summary>Moves a child to <paramref name="index"/>, keeping whatever places it in the host.</summary>
    public abstract void Move(Element child, int index);
}

internal sealed class PanelHost(Panel panel) : ChildHost
{
    public Panel Panel => panel;

    public override int IndexOf(Element child) => panel.IndexOfChild(child);

    public override void Insert(int index, Element child) => panel.Insert(index, child);

    public override void Move(Element child, int index) => panel.MoveChild(child, index);
}

/// <param name="what">What the slot is, for the message when a block makes two elements.</param>
internal sealed class SlotHost(string what, Func<Element?> get, Action<Element> set) : ChildHost
{
    public override int IndexOf(Element child) => ReferenceEquals(get(), child) ? 0 : -1;

    public override void Insert(int index, Element child)
    {
        if (get() is not null)
        {
            throw new InvalidOperationException($"{what} is one element; put several in a panel (StackPanel, Grid, ...).");
        }
        set(child);
    }

    public override void Move(Element child, int index)
    {
        // A slot's one element is where it has to be.
    }
}

/// <summary>
/// A run of a host's children that a block builds: a panel's whole content, or the part a <c>Show</c> or <c>For</c>
/// keeps up to date within it. Regions nest, and each knows where it starts from the children before it, so a part
/// that becomes empty and then fills again comes back between the same neighbors.
/// </summary>
/// <remarks>
/// <para>
/// Positions are worked out from the host's children as they are, not counted: an element disposed by whatever owns
/// it leaves its region without telling it, and is skipped.
/// </para>
/// <para>
/// A region also carries what its blocks are built in, as context passed down to what they build: the theme, the
/// window, and the values the app provided (<see cref="Markup.Provide{T}"/>). Parts built later (a <c>Show</c>'s branch,
/// a list's row, a popover's panel, a menu) are built in the context of the block they were declared in.
/// </para>
/// </remarks>
internal sealed class Region
{
    private readonly ChildHost _host;
    private readonly Region? _parent;
    // Elements and regions, in order. An element the app moved away or disposed on its own stays listed (and is
    // skipped where it is not in the host) until the block builds again or goes: what a block built is its to dispose.
    private readonly List<object> _items = [];
    // How opaque a transition makes the region's elements, over what the regions around it make them, and whether
    // it is on its way out (inert): a Show's or Switch's branch fading in or out (Presence).
    private float _fade = 1;
    private bool _leaving;

    /// <param name="values">
    /// The values provided to the block the region is built for: the current block's for one built now, the declaring
    /// block's for one built later.
    /// </param>
    public Region(ChildHost host, IReadOnlySignal<Theme> theme, Window? window, ContextValues? values)
    {
        _host = host;
        Theme = theme;
        Window = window;
        Values = values;
    }

    /// <summary>A region at the end of <paramref name="parent"/>, in its context, or with <paramref name="values"/> provided instead.</summary>
    public Region(Region parent, ContextValues? values = null)
    {
        _host = parent._host;
        _parent = parent;
        Theme = parent.Theme;
        Window = parent.Window;
        Values = values ?? parent.Values;
        parent._items.Add(this);
    }

    /// <summary>A region at <paramref name="position"/> among <paramref name="parent"/>'s items, in its context.</summary>
    public Region(Region parent, int position)
    {
        _host = parent._host;
        _parent = parent;
        Theme = parent.Theme;
        Window = parent.Window;
        Values = parent.Values;
        parent._items.Insert(position, this);
    }

    public ChildHost Host => _host;

    /// <summary>The theme the region's blocks are built in.</summary>
    public IReadOnlySignal<Theme> Theme { get; }

    /// <summary>The window the region's blocks are built for, if they are built in one's content.</summary>
    public Window? Window { get; }

    /// <summary>The values provided to the region's blocks, innermost first; null if none.</summary>
    public ContextValues? Values { get; }

    /// <summary>Adds <paramref name="element"/> to the host after this region's other elements.</summary>
    public void Add(Element element)
    {
        // Built into a branch fading in or out, it fades with it.
        var (fade, leaving) = Transitions();
        if (fade < 1) element.TransitionOpacity = fade;
        if (leaving) element.IsInert = true;
        _host.Insert(EndIndex(), element);
        _items.Add(element);
    }

    /// <summary>
    /// Makes the region's elements (and those of the regions in it) <paramref name="fade"/> opaque, over what the
    /// regions around it make them, now and as more are built in it.
    /// </summary>
    public void SetFade(float fade)
    {
        _fade = fade;
        ApplyFade(_parent?.Transitions().Fade ?? 1);
    }

    /// <summary>Makes the region's elements inert (<see cref="Element.IsInert"/>), now and as more are built in it: it is on its way out.</summary>
    public void Leave()
    {
        _leaving = true;
        foreach (var item in _items)
        {
            if (item is Region region) region.Leave();
            else ((Element)item).IsInert = true;
        }
    }

    /// <summary>Forgets <paramref name="region"/>, one of the region's (once its elements were disposed).</summary>
    public void Remove(Region region) => _items.Remove(region);

    private void ApplyFade(float outer)
    {
        var fade = outer * _fade;
        foreach (var item in _items)
        {
            if (item is Region region) region.ApplyFade(fade);
            else ((Element)item).TransitionOpacity = fade;
        }
    }

    /// <summary>How opaque the transitions of this region and those around it make what is built in it, and whether one is on its way out.</summary>
    private (float Fade, bool Leaving) Transitions()
    {
        var fade = 1f;
        var leaving = false;
        for (var region = this; region is not null; region = region._parent)
        {
            fade *= region._fade;
            leaving |= region._leaving;
        }
        return (fade, leaving);
    }

    /// <summary>Forgets the region's elements and regions (once they were disposed).</summary>
    public void Clear() => _items.Clear();

    /// <summary>Forgets <paramref name="count"/> of the region's items from <paramref name="index"/> on (once their elements were disposed).</summary>
    public void RemoveRange(int index, int count) => _items.RemoveRange(index, count);

    /// <summary>
    /// Moves the item at <paramref name="from"/> among the region's items to <paramref name="to"/> (an index after the
    /// move), moving its elements in the host with it.
    /// </summary>
    public void Move(int from, int to)
    {
        var item = _items[from];
        _items.RemoveAt(from);
        _items.Insert(to, item);
        _ = MoveItemTo(item, IndexAfter(to));
    }

    /// <summary>Puts <paramref name="items"/> in the region in this order, moving elements already in the host to match.</summary>
    public void Reorder(IReadOnlyList<Region> items)
    {
        _items.Clear();
        foreach (var item in items) _items.Add(item);
        var index = StartIndex();
        foreach (var item in items) index = item.MoveInto(index);
    }

    /// <summary>Moves the region's elements to the host's children from <paramref name="index"/> on; returns the index after them.</summary>
    private int MoveInto(int index)
    {
        foreach (var item in _items) index = MoveItemTo(item, index);
        return index;
    }

    /// <summary>
    /// Moves an item's elements to the host's children from <paramref name="index"/> on; returns the index after them.
    /// An element before that index (an item moved later in the region) is taken out from before it, so it lands just
    /// before what is at the index now.
    /// </summary>
    private int MoveItemTo(object item, int index)
    {
        if (item is Region region) return region.MoveInto(index);
        var element = (Element)item;
        var at = _host.IndexOf(element);
        if (at < 0) return index;
        if (at < index)
        {
            if (at != index - 1) _host.Move(element, index - 1);
            return index;
        }
        if (at > index) _host.Move(element, index);
        return index + 1;
    }

    /// <summary>Where the region's next element goes: after its last one, or where it starts.</summary>
    private int EndIndex()
    {
        var last = LastIndex();
        return last >= 0 ? last + 1 : StartIndex();
    }

    /// <summary>The index of the region's last element in the host, or -1 if it has none there.</summary>
    private int LastIndex()
    {
        for (var i = _items.Count - 1; i >= 0; i--)
        {
            var index = IndexOfItem(_items[i]);
            if (index >= 0) return index;
        }
        return -1;
    }

    /// <summary>Where the region's first element is, or would go: after the last element before it.</summary>
    private int StartIndex() => _parent is null ? 0 : _parent.IndexAfter(_parent._items.IndexOf(this));

    /// <summary>Where an item at <paramref name="position"/> among the region's items starts: after the last element before it.</summary>
    private int IndexAfter(int position)
    {
        for (var i = position - 1; i >= 0; i--)
        {
            var index = IndexOfItem(_items[i]);
            if (index >= 0) return index + 1;
        }
        return StartIndex();
    }

    private int IndexOfItem(object item) => item is Region region ? region.LastIndex() : _host.IndexOf((Element)item);
}

/// <summary>
/// The values provided to a block (<see cref="Markup.Provide{T}"/>), as a chain from the innermost: short, since each
/// provider adds one link, and shared by every block built in it, so providing costs one link and reading walks a few.
/// </summary>
internal sealed class ContextValues(object context, object? value, ContextValues? outer)
{
    /// <summary>The value provided for <paramref name="context"/> nearest the block, if any was.</summary>
    public static bool TryFind(ContextValues? values, object context, out object? value)
    {
        for (var link = values; link is not null; link = link.Outer)
        {
            if (ReferenceEquals(link.Context, context))
            {
                value = link.Value;
                return true;
            }
        }
        value = null;
        return false;
    }

    public object Context { get; } = context;

    public object? Value { get; } = value;

    public ContextValues? Outer { get; } = outer;
}
