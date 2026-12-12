using Cis.Reactive;

namespace Cis.Gallery;

/// <summary>The gallery's pages, in the order the sidebar lists them.</summary>
public enum GalleryPage
{
    Text,
    Buttons,
    Sliders,
    Input,
    Layout,
    Drawing,
    Changes,
    List,
}

/// <summary>
/// What a gallery window shows and what its pages share: the page, the theme, the name typed on the input page, the
/// level set on the sliders page and whether its busy bar sweeps, whether the drawing animates, and the list the
/// changing list's page changes. The window's controls change it, and so may whoever opened the window (a scripted
/// run switching pages and themes).
/// </summary>
/// <remarks>
/// Everything else a page holds (the clicks counted, the boxes ticked) is the page's own: it is made when the page is
/// shown and goes when another page is.
/// </remarks>
public sealed class GalleryState(GalleryPage page = GalleryPage.Text)
{
    /// <summary>The page shown.</summary>
    public Signal<GalleryPage> Page { get; } = new(page);

    /// <summary>Whether the window is in the dark theme.</summary>
    public Signal<bool> Dark { get; } = new(false);

    /// <summary>The name typed on the input page.</summary>
    public Signal<string> Name { get; } = new("");

    /// <summary>The level the sliders page's first slider sets and its first progress bar follows, from 0 to 100.</summary>
    public Signal<double> Level { get; } = new(40);

    /// <summary>Whether the sliders page's busy bar sweeps.</summary>
    public Signal<bool> Busy { get; } = new(true);

    /// <summary>Whether the drawing page's shapes move.</summary>
    public Signal<bool> Animating { get; } = new(true);

    /// <summary>The list the changing list's page changes item by item.</summary>
    public ChangingList Tasks { get; } = new();

    /// <summary>What the sidebar calls a page.</summary>
    public static string TitleOf(GalleryPage page) => page switch
    {
        GalleryPage.Text => "Text",
        GalleryPage.Buttons => "Buttons",
        GalleryPage.Sliders => "Sliders",
        GalleryPage.Input => "Text input",
        GalleryPage.Layout => "Layout",
        GalleryPage.Drawing => "Drawing",
        GalleryPage.Changes => "Changing list",
        GalleryPage.List => "Long list",
        _ => throw new ArgumentOutOfRangeException(nameof(page)),
    };
}
