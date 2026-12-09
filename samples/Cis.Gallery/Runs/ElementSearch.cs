using Cis.UI;

namespace Cis.Gallery;

/// <summary>Finds what the gallery's pages made: how a scripted run or a test reaches the list or the clock of the page shown.</summary>
public static class ElementSearch
{
    /// <summary>The first element of type <typeparamref name="T"/> in the window's tree, depth first.</summary>
    /// <exception cref="InvalidOperationException">There is none.</exception>
    public static T Find<T>(Window window)
        where T : Element =>
        TryFind<T>(window) ?? throw new InvalidOperationException($"The window shows no {typeof(T).Name}.");

    /// <summary>The first element of type <typeparamref name="T"/> in the window's tree, depth first, or null.</summary>
    public static T? TryFind<T>(Window window)
        where T : Element =>
        window.Content is { } content ? Find<T>(content) : null;

    private static T? Find<T>(Element element)
        where T : Element
    {
        if (element is T found) return found;
        for (var i = 0; i < element.ChildCount; i++)
        {
            if (Find<T>(element.GetChild(i)) is { } inChild) return inChild;
        }
        return null;
    }
}
