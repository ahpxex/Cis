using System.Collections;

namespace Cis.UI;

/// <summary>
/// An element whose children anyone may add and remove: the base of layout containers. A collection initializer adds
/// children (<c>new StackPanel { a, b }</c>).
/// </summary>
public abstract class Panel : Element, IEnumerable<Element>
{
    /// <summary>Adds <paramref name="child"/> after the other children.</summary>
    /// <exception cref="InvalidOperationException">The child is already in a tree, or is this panel or an ancestor of it.</exception>
    public void Add(Element child) => AddChild(child);

    /// <summary>Inserts <paramref name="child"/> at <paramref name="index"/> among the children.</summary>
    /// <exception cref="InvalidOperationException">The child is already in a tree, or is this panel or an ancestor of it.</exception>
    public void Insert(int index, Element child) => InsertChild(index, child);

    /// <summary>Removes <paramref name="child"/>, without disposing it; returns whether it was a child.</summary>
    public bool Remove(Element child) => RemoveChild(child);

    /// <summary>Removes the child at <paramref name="index"/>, without disposing it.</summary>
    public void RemoveAt(int index) => RemoveChildAt(index);

    /// <summary>Removes every child, without disposing them.</summary>
    public void Clear() => ClearChildren();

    /// <summary>
    /// Moves <paramref name="child"/> to <paramref name="index"/> among the children, keeping what places it in the
    /// panel (its cell in a grid, its factors in a flex panel).
    /// </summary>
    internal virtual void MoveChild(Element child, int index)
    {
        Remove(child);
        Insert(index, child);
    }

    public IEnumerator<Element> GetEnumerator()
    {
        for (var i = 0; i < ChildCount; i++) yield return GetChild(i);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// A panel that draws its children over one another, each placed in the whole content area by its own alignment:
/// a background, border and padding around content, or layers.
/// </summary>
public class Box : Panel
{
    public Box()
    {
    }

    public Box(Element content)
    {
        Add(content);
    }
}
