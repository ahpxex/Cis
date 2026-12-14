using Cis.UI;

namespace Cis.Settings;

/// <summary>The pages of settings, as the sidebar lists them.</summary>
public enum Section
{
    General,
    Appearance,
    Notifications,
    Privacy,
}

/// <summary>What each section is called, says, and looks like in the sidebar.</summary>
public static class Sections
{
    public static string TitleOf(Section section) => section switch
    {
        Section.General => "General",
        Section.Appearance => "Appearance",
        Section.Notifications => "Notifications",
        Section.Privacy => "Privacy",
        _ => throw new ArgumentOutOfRangeException(nameof(section), section, null),
    };

    public static string DescriptionOf(Section section) => section switch
    {
        Section.General => "Your name, language, and how the app starts and updates.",
        Section.Appearance => "How the app looks. Changes show at once.",
        Section.Notifications => "What the app tells you, and when it keeps quiet.",
        Section.Privacy => "What the app shares, what it may use, and starting over.",
        _ => throw new ArgumentOutOfRangeException(nameof(section), section, null),
    };

    /// <summary>The color of the section's tile, the same in light and dark as the system's are.</summary>
    public static Color TileOf(Section section) => section switch
    {
        Section.General => Color.FromRgb(142, 142, 147),
        Section.Appearance => Color.FromRgb(88, 86, 214),
        Section.Notifications => Color.FromRgb(240, 64, 56),
        Section.Privacy => Color.FromRgb(10, 122, 250),
        _ => throw new ArgumentOutOfRangeException(nameof(section), section, null),
    };

    /// <summary>The section's icon, drawn in white on its tile.</summary>
    public static VectorIcon IconOf(Section section) => section switch
    {
        Section.General => s_general,
        Section.Appearance => s_appearance,
        Section.Notifications => s_notifications,
        Section.Privacy => s_privacy,
        _ => throw new ArgumentOutOfRangeException(nameof(section), section, null),
    };

    // Three sliders with their knobs.
    private static readonly VectorIcon s_general = new(
        IconPart.Stroke("M2 4H14M2 8H14M2 12H14"),
        IconPart.Fill("M8 4A2 2 0 1 0 12 4A2 2 0 1 0 8 4ZM3 8A2 2 0 1 0 7 8A2 2 0 1 0 3 8ZM9 12A2 2 0 1 0 13 12A2 2 0 1 0 9 12Z"));

    // A circle half filled: light and dark.
    private static readonly VectorIcon s_appearance = new(IconPart.Stroke("M2 8A6 6 0 1 0 14 8A6 6 0 1 0 2 8Z"), IconPart.Fill("M8 2A6 6 0 0 1 8 14Z"));

    // A bell, filled.
    private static readonly VectorIcon s_notifications = new(
        IconPart.Fill("M4 11V7.5C4 4.8 5.8 3 8 3C10.2 3 12 4.8 12 7.5V11L13.2 12.2H2.8ZM6.6 13.8A1.4 1.2 0 1 0 9.4 13.8A1.4 1.2 0 1 0 6.6 13.8Z"));

    // A padlock, its body filled.
    private static readonly VectorIcon s_privacy = new(
        IconPart.Stroke("M5.5 8V5.5A2.5 2.5 0 0 1 10.5 5.5V8"),
        IconPart.Fill("M5.1 7.5H10.9Q12.5 7.5 12.5 9.1V12.9Q12.5 14.5 10.9 14.5H5.1Q3.5 14.5 3.5 12.9V9.1Q3.5 7.5 5.1 7.5Z"));
}
