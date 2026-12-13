using Cis.UI;

namespace Cis.Gallery;

/// <summary>
/// Finds what the gallery's pages made: how a scripted run or a test reaches the list or the clock of the page shown.
/// It looks in the page shown only (<see cref="GalleryWindow.PageOf"/>), not in the sidebar.
/// </summary>
public static class ElementSearch
{
    /// <summary>The first element of type <typeparamref name="T"/> in the page shown, depth first.</summary>
    /// <exception cref="InvalidOperationException">There is none.</exception>
    public static T Find<T>(Window window)
        where T : Element =>
        TryFind<T>(window) ?? throw new InvalidOperationException($"The window shows no {typeof(T).Name}.");

    /// <summary>The first element of type <typeparamref name="T"/> in the page shown, depth first, or null.</summary>
    public static T? TryFind<T>(Window window)
        where T : Element =>
        GalleryWindow.PageOf(window) is { } page ? Find<T>(page) : null;

    /// <summary>The first element in the page shown whose accessibility label is <paramref name="label"/>, depth first, or null.</summary>
    public static Element? TryFindLabeled(Window window, string label) =>
        GalleryWindow.PageOf(window) is { } page ? FindLabeled(page, label) : null;

    private static Element? FindLabeled(Element element, string label)
    {
        if (element.AccessibilityLabel == label) return element;
        for (var i = 0; i < element.ChildCount; i++)
        {
            if (FindLabeled(element.GetChild(i), label) is { } inChild) return inChild;
        }
        return null;
    }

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
