using Cis.Platform;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// The gallery's menu bar: Edit and Window are the platform's, placed where the convention has them, and View switches
/// the theme and steps through the catalogue's pages in order, as the sidebar and its theme control do.
/// </summary>
public static class GalleryMenus
{
    public static void Bar(GalleryState state)
    {
        EditMenu();
        MenuItem("View", submenu: () =>
        {
            MenuItem("Dark Theme", isChecked: state.Dark, shortcut: KeyGesture.Shortcut(Key.D, KeyModifiers.Shift),
                onClick: () => state.Dark.Value = !state.Dark.Peek());
            MenuSeparator();
            MenuItem("Previous Page", shortcut: KeyGesture.Shortcut(Key.BracketLeft), enabled: Bind(() => IndexOf(state) > 0),
                onClick: () => Step(state, -1));
            MenuItem("Next Page", shortcut: KeyGesture.Shortcut(Key.BracketRight), enabled: Bind(() => IndexOf(state) < Catalog.Pages.Count - 1),
                onClick: () => Step(state, 1));
        });
        WindowMenu();
    }

    /// <summary>Where the page shown is in the catalogue.</summary>
    private static int IndexOf(GalleryState state)
    {
        var page = state.Page.Value;
        for (var i = 0; i < Catalog.Pages.Count; i++)
        {
            if (Catalog.Pages[i].Page == page) return i;
        }
        throw new InvalidOperationException($"{page} is not in the catalogue.");
    }

    /// <summary>Shows the page <paramref name="by"/> pages on from the one shown, in the catalogue's order.</summary>
    private static void Step(GalleryState state, int by)
    {
        var index = Math.Clamp(IndexOf(state) + by, 0, Catalog.Pages.Count - 1);
        state.Page.Value = Catalog.Pages[index].Page;
    }
}
