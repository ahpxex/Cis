using Cis.UI;

namespace Cis.Books;

/// <summary>
/// The app's colors. Those that depend on the theme are methods of it, for <c>Themed</c>:
/// <c>foreground: Themed(Palette.Secondary)</c>.
/// </summary>
public static class Palette
{
    /// <summary>Text that tells of something gone wrong: the system's red.</summary>
    public static readonly Color Problem = Color.FromRgb(255, 59, 48);

    public static Color Secondary(Theme theme) => theme.SecondaryForeground;
}
