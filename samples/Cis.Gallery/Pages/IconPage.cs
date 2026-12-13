using Cis.Platform;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Icons: every one Cis comes with, at the sizes text uses, in the colors around them, and disabled.</summary>
public static class IconPage
{
    private static readonly (string Name, VectorIcon Icon)[] s_icons =
    [
        ("Search", Icons.Search), ("Plus", Icons.Plus), ("Minus", Icons.Minus), ("Close", Icons.Close), ("Check", Icons.Check),
        ("ChevronDown", Icons.ChevronDown), ("ChevronUp", Icons.ChevronUp), ("ChevronLeft", Icons.ChevronLeft),
        ("ChevronRight", Icons.ChevronRight), ("More", Icons.More), ("Menu", Icons.Menu), ("Settings", Icons.Settings),
        ("Trash", Icons.Trash), ("Edit", Icons.Edit), ("Copy", Icons.Copy), ("Flag", Icons.Flag), ("Bookmark", Icons.Bookmark),
        ("Star", Icons.Star), ("Calendar", Icons.Calendar), ("Clock", Icons.Clock), ("Bell", Icons.Bell), ("Lock", Icons.Lock),
        ("Folder", Icons.Folder), ("Document", Icons.Document), ("Home", Icons.Home), ("Person", Icons.Person),
        ("Filter", Icons.Filter), ("Refresh", Icons.Refresh), ("Download", Icons.Download), ("Share", Icons.Share),
        ("Sidebar", Icons.Sidebar), ("Grid", Icons.Grid), ("List", Icons.List), ("Columns", Icons.Columns), ("Info", Icons.Info),
        ("Warning", Icons.Warning), ("Error", Icons.Error), ("Sun", Icons.Sun), ("Moon", Icons.Moon),
    ];

    public static void Build() =>
        Page(GalleryPage.Icon, () =>
        {
            Example($"All {s_icons.Length}", () =>
                Flex(wrap: true, spacing: 4, lineSpacing: 4, content: () =>
                {
                    foreach (var (name, icon) in s_icons)
                    {
                        // A tile per icon, named under it; the tile's name is what a screen reader reads.
                        StackPanel(spacing: 6, width: 84, padding: new Thickness(4, 8), accessibilityRole: AccessibilityRole.Image,
                            accessibilityLabel: name, content: () =>
                            {
                                Icon(icon, size: 20, horizontalAlignment: Alignment.Center);
                                Label(name, fontSize: 11, style: LabelStyle.Secondary, maxLines: 1, horizontalAlignment: Alignment.Center);
                            });
                    }
                }));
            Example("Sizes", () =>
                Variants(() =>
                {
                    // The stroke stays about 1.5 points beside text, and grows with the icon past that.
                    foreach (var size in new float[] { 12, 16, 20, 28, 40 })
                    {
                        Variant($"{size:0} points", () => Icon(Icons.Star, size: size));
                    }
                }));
            Example("Colors and states", () =>
                Variants(() =>
                {
                    Variant("The text color", () => Icon(Icons.Bell, size: 24));
                    Variant("Secondary", () => Icon(Icons.Bell, size: 24, foreground: Themed(t => t.SecondaryForeground)));
                    Variant("Accent", () => Icon(Icons.Bell, size: 24, foreground: Themed(t => t.Accent)));
                    Variant("Error", () => Icon(Icons.Error, size: 24, foreground: Themed(t => t.Error)));
                    Variant("Disabled", () => Icon(Icons.Bell, size: 24, enabled: false));
                }));
            Keyboard(("Tab", "Passes icons by: they can't take the keyboard."));
            ScreenReader("An icon given a name (accessibilityLabel:) reads as an image of that name. One without a name is " +
                "decoration and isn't read; a button showing only an icon is named itself, so its icon needn't be.");
        });
}
