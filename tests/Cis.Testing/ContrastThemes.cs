using Cis.Platform;

namespace Cis.Testing;

/// <summary>
/// The colors of Windows' contrast themes (as <c>GetSysColor</c> gives them while each is on), for tests of what is
/// drawn in a high contrast theme of the system's: Aquatic and High Contrast Black (dark), Desert and High Contrast
/// White (light), Night sky (dark, its button text yellow).
/// </summary>
public static class ContrastThemes
{
    public static HighContrastColors Aquatic { get; } = Parse("#202020", "#FFFFFF", "#8EE3F0", "#263B50", "#75E9FC", "#A6A6A6", "#202020", "#FFFFFF");

    public static HighContrastColors Black { get; } = Parse("#000000", "#FFFFFF", "#1AEBFF", "#000000", "#FFFF00", "#3FF23F", "#000000", "#FFFFFF");

    public static HighContrastColors Desert { get; } = Parse("#FFFAEF", "#3D3D3D", "#903909", "#FFF5E3", "#1C5E75", "#676767", "#FFFAEF", "#202020");

    public static HighContrastColors White { get; } = Parse("#FFFFFF", "#000000", "#37006E", "#FFFFFF", "#00009F", "#600000", "#FFFFFF", "#000000");

    public static HighContrastColors NightSky { get; } = Parse("#000000", "#FFFFFF", "#D6B4FD", "#2B2B2B", "#8080FF", "#A6A6A6", "#000000", "#FFEE32");

    /// <summary>Each theme by its name in Windows' settings.</summary>
    public static IReadOnlyDictionary<string, HighContrastColors> ByName { get; } = new Dictionary<string, HighContrastColors>
    {
        ["Aquatic"] = Aquatic,
        ["Black"] = Black,
        ["Desert"] = Desert,
        ["White"] = White,
        ["Night sky"] = NightSky,
    };

    private static HighContrastColors Parse(string window, string windowText, string highlight, string highlightText, string hotLight, string grayText,
        string buttonFace, string buttonText) =>
        new(Color.Parse(window), Color.Parse(windowText), Color.Parse(highlight), Color.Parse(highlightText), Color.Parse(hotLight), Color.Parse(grayText),
            Color.Parse(buttonFace), Color.Parse(buttonText));
}
