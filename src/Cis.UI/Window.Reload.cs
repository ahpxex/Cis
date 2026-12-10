using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

public partial class Window
{
    /// <summary>
    /// The block that builds the window's content, for a window made with <c>Window(content: ...)</c>; null for one
    /// whose content was set some other way, which hot reload leaves as it is.
    /// </summary>
    internal WindowContentBlock? ContentBlock { get; set; }

    /// <summary>
    /// Builds the content again with its block, as code changed under hot reload: what the block's code now says,
    /// with the state that lives outside it. The old content goes first, disposed with what it built (its cleanups
    /// run), as a <c>Switch</c>'s old case goes before the new one is built; the window itself, its theme and its
    /// handlers stay. Each scroller in the same place in the new tree scrolls back where its counterpart was, and the
    /// keyboard goes back to the element in the same place.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The new content is laid out here, not in the next frame: a scroller has nothing to scroll until it is, and a
    /// list builds the rows that hold the places to find only as it is. Scrollers go back outermost first, laid out
    /// after each, so one in a list's row is found once the list has scrolled to it. Done at once, a second reload
    /// before a frame finds everything where the first put it.
    /// </para>
    /// <para>
    /// A block that throws, or content that throws as it is laid out (a list's row), leaves the window showing the
    /// exception in place of its content. Where the keyboard and the scrollers were is kept for the next reload, which,
    /// with the code fixed, puts them back.
    /// </para>
    /// </remarks>
    internal WindowReload Reload()
    {
        if (ContentBlock is not { } block || !IsOpen) return new WindowReload(this, Rebuilt: false, null, 0, 0, null);
        var place = block.PlaceBeforeFailure ?? Place();
        var scrolls = 0;
        try
        {
            block.Build(this);
            // Laid out at once: a list's rows are built as it is, and a row's code that throws fails here too.
            foreach (var (path, offset) in place.Offsets)
            {
                UpdateLayout();
                if (_content is { } content && path.Find(content) is Scroller scroller)
                {
                    scroller.Offset = offset;
                    scrolls++;
                }
            }
            UpdateLayout();
        }
        catch (Exception ex)
        {
            block.ShowFailure(this, ex);
            block.PlaceBeforeFailure = place;
            Ask("its content failed to build");
            return new WindowReload(this, Rebuilt: false, null, 0, 0, ex);
        }
        block.PlaceBeforeFailure = null;

        bool? focusRestored = null;
        if (place.Focus is { } focusPath)
        {
            var element = _content is { } content ? focusPath.Find(content) : null;
            focusRestored = element is not null && CanFocus(element);
            if (focusRestored == true)
            {
                SetFocus(element, place.FocusVisible);
                // Typing in a box when the code changed: the caret stays where it was, not where taking focus puts it.
                if (place.Text is { } text && element is TextBox box && box.Text == text.Content) box.Selection = text.Selection;
            }
        }
        Ask("its content was rebuilt");
        return new WindowReload(this, Rebuilt: true, focusRestored, scrolls, place.Offsets.Count - scrolls, null);
    }

    /// <summary>Where the keyboard is and how far each scroller is scrolled (outermost first), by place in the tree.</summary>
    private WindowPlace Place()
    {
        var offsets = new List<(ElementPath, Point)>();
        if (_content is not { } content) return new WindowPlace(null, false, null, offsets);
        var focus = _focused is { } focused ? ElementPath.Of(focused, content) : null;
        var text = _focused is TextBox box ? new FocusedText(box.Text, box.Selection) : null;
        CollectOffsets(content, content, offsets);
        return new WindowPlace(focus, _focusVisible, text, offsets);
    }

    private static void CollectOffsets(Element element, Element root, List<(ElementPath, Point)> offsets)
    {
        if (element is Scroller { Offset: var offset } && offset != default) offsets.Add((ElementPath.Of(element, root), offset));
        foreach (var child in element.Children) CollectOffsets(child, root, offsets);
    }
}

/// <summary>
/// Where a window's keyboard and scrollers were, by place in its tree, to put them back after a rebuild; and, when the
/// keyboard was in a text box, its text and selection.
/// </summary>
internal sealed record WindowPlace(ElementPath? Focus, bool FocusVisible, FocusedText? Text, IReadOnlyList<(ElementPath Path, Point Offset)> Offsets);

/// <summary>The text of the text box that had the keyboard, and what was selected in it (the caret, if nothing).</summary>
internal sealed record FocusedText(string Content, TextRange Selection);

/// <summary>What rebuilding a window's content did (<see cref="Window.Reload"/>).</summary>
/// <param name="Rebuilt">Whether its content was built again: not for a window with no content block, or whose block threw.</param>
/// <param name="FocusRestored">Whether the keyboard went back to where it was; null if no element had it.</param>
/// <param name="ScrollsRestored">How many scrollers scroll back where they were.</param>
/// <param name="ScrollsLost">How many scrolled ones the new content has nothing in the same place for.</param>
/// <param name="Error">What the block threw, when it did.</param>
internal sealed record WindowReload(Window Window, bool Rebuilt, bool? FocusRestored, int ScrollsRestored, int ScrollsLost, Exception? Error);

/// <summary>What a hot reload did (<see cref="Application.Reload"/>): the how-manyth it was, the types changed, and each window's rebuild.</summary>
internal sealed record ReloadReport(int Number, IReadOnlyList<Type> Types, IReadOnlyList<WindowReload> Windows);

/// <summary>
/// A window's content block, and the owner of what it last built: a child of the window's owner, so it goes when the
/// window closes, and disposed before the next build.
/// </summary>
internal sealed class WindowContentBlock(Owner windowOwner, Content content)
{
    private Owner? _built;

    /// <summary>Where the window's keyboard and scrollers were before a reload failed, for the one that succeeds.</summary>
    public WindowPlace? PlaceBeforeFailure { get; set; }

    /// <summary>
    /// Takes the window's content out and disposes what the last build made, then builds the content into a new owner.
    /// If the block throws, what it made so far goes too, and the window is left with no content.
    /// </summary>
    public void Build(Window window)
    {
        var previous = _built;
        _built = null;
        if (previous is not null)
        {
            window.Content = null;
            previous.Dispose();
        }
        var next = new Owner(windowOwner);
        try
        {
            using (next.Enter())
            {
                Builder.FillSlot("A window's content", () => window.Content, element => window.Content = element, content, window.ThemeSource, window);
            }
        }
        catch
        {
            window.Content = null;
            next.Dispose();
            throw;
        }
        _built = next;
    }

    /// <summary>
    /// Shows what <paramref name="exception"/> says in place of the content the block, or laying out what it built,
    /// failed to make; what was built goes.
    /// </summary>
    public void ShowFailure(Window window, Exception exception)
    {
        var built = _built;
        _built = null;
        window.Content = null;
        built?.Dispose();
        var shown = new Owner(windowOwner);
        using (shown.Enter())
        {
            var title = new Label("This window's content couldn't be built again: its code threw. Fix it and save; the next reload builds it.")
            {
                FontWeight = 600,
                Wrapping = TextWrapping.Wrap,
                Foreground = Color.FromRgb(204, 40, 40),
            };
            var details = new Label(exception.ToString()) { Wrapping = TextWrapping.Wrap };
            var column = new StackPanel(Orientation.Vertical) { Spacing = 12, Padding = new Thickness(24) };
            column.Add(title);
            column.Add(details);
            window.Content = new ScrollView(column);
        }
        _built = shown;
    }
}

/// <summary>
/// Where an element is in a tree, as the same tree built again would have it: from the root, at each level the child's
/// type and its place among its siblings of that type. A change of code that adds or removes elements of other types
/// around an element doesn't lose it.
/// </summary>
internal sealed class ElementPath
{
    private readonly Type _root;
    private readonly (Type Type, int Index)[] _steps;

    private ElementPath(Type root, (Type, int)[] steps)
    {
        _root = root;
        _steps = steps;
    }

    /// <summary>The path to <paramref name="element"/> from <paramref name="root"/>, one of its ancestors (or itself).</summary>
    public static ElementPath Of(Element element, Element root)
    {
        var steps = new List<(Type, int)>();
        for (var e = element; e != root && e.Parent is { } parent; e = parent)
        {
            var type = e.GetType();
            var index = 0;
            foreach (var sibling in parent.Children)
            {
                if (sibling == e) break;
                if (sibling.GetType() == type) index++;
            }
            steps.Add((type, index));
        }
        steps.Reverse();
        return new ElementPath(root.GetType(), steps.ToArray());
    }

    /// <summary>The element at this path from <paramref name="root"/>, if the tree has one there.</summary>
    public Element? Find(Element root)
    {
        if (root.GetType() != _root) return null;
        var element = root;
        foreach (var (type, index) in _steps)
        {
            Element? next = null;
            var seen = 0;
            foreach (var child in element.Children)
            {
                if (child.GetType() != type) continue;
                if (seen++ == index)
                {
                    next = child;
                    break;
                }
            }
            if (next is null) return null;
            element = next;
        }
        return element;
    }
}
